using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ExpertBookingService(ApplicationDbContext db, ExpertEligibilityService eligibility,
    ExpertSlotService slots, PlusEntitlement plus, PeerSessionService locks, ExpertBookingLedger ledger,
    TimeProvider clock, ILogger<ExpertBookingService> logger, DefenseDemoMode? demo = null)
{
    private const string PolicyVersion = "expert-08d-v1";
    private const string SlotUnavailable = "That time is no longer available, or you do not have an available credit.";

    public async Task<ExpertBookingPage?> PreviewAsync(Guid learner, Guid expert, int skillId, DateTimeOffset? start,
        CancellationToken ct)
    {
        if (learner == expert) return null;
        if (!await plus.HasAccessAsync(learner, ct))
            return new(expert, skillId, "", "", false, 0, [], null, Guid.Empty);
        if (!await eligibility.CanProvideAsync(expert, skillId, ct)) return null;
        var profile = await db.ExpertApplications.AsNoTracking().Where(a => a.UserId == expert && a.SkillId == skillId)
            .Select(a => new { Expert = a.User.FullName, Skill = a.Skill.NameEn }).SingleOrDefaultAsync(ct);
        if (profile is null) return null;
        var now = clock.GetUtcNow();
        var credit = await slots.CurrentCreditAsync(learner, now, ct);
        var available = credit is { Allocation.Remaining: > 0 } ? await slots.AvailableAsync(learner, expert, skillId, ct) : [];
        var canBookDemo = demo?.Allows(db) == true && credit is { Allocation.Remaining: > 0 } &&
            ExpertBookingRules.FitsAllocation(now, credit.Duration, credit.Allocation) &&
            await slots.CanBookImmediatelyAsync(learner, expert, now, credit.Duration, ct);
        return new(expert, skillId, profile.Expert, profile.Skill, true, credit?.Allocation.Remaining ?? 0,
            available, available.FirstOrDefault(s => s.StartsAtUtc == start), Guid.NewGuid(), canBookDemo);
    }

    public async Task<ExpertBookingResult> ConfirmAsync(Guid learner, ExpertBookingInput input, CancellationToken ct)
    {
        var immediate = input.DemoImmediate;
        if (immediate && demo?.Allows(db) != true)
            return new(null, "Demonstration bookings are disabled.");
        if (learner == input.ExpertId || input.ExpertId == Guid.Empty || input.SkillId <= 0 ||
            input.ConfirmationKey == Guid.Empty || (!immediate && input.Start is null) || !input.AcceptPolicy)
            return new(null, "Choose a time and acknowledge the booking policy.");
        var policy = immediate ? DefenseDemoMode.BookingPolicy : PolicyVersion;

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            foreach (var participant in new[] { learner, input.ExpertId }.Order())
                if (!await locks.LockAsync($"SkillSwap:Schedule:{participant:D}", ct)) return Busy();
            if (!await locks.LockAsync($"SkillSwap:Subscription:{learner:D}", ct)) return Busy();

            var existing = await db.Set<ExpertBooking>().AsNoTracking().Include(b => b.Session).ThenInclude(s => s.LearningRequest)
                .SingleOrDefaultAsync(b => b.LearnerId == learner && b.ConfirmationKey == input.ConfirmationKey, ct);
            if (existing is not null)
                return ExpertBookingRules.IsSameConfirmation(existing, learner, input.ExpertId, input.SkillId, immediate ? existing.Session.StartsAt : input.Start!.Value, policy)
                    ? new(existing.Id, null) : new(null, "This confirmation was already used for a different booking.");

            var now = clock.GetUtcNow();
            var credit = await slots.CurrentCreditAsync(learner, now, ct);
            var start = immediate ? now : input.Start!.Value.ToUniversalTime();
            if (credit is null || credit.Allocation.Remaining <= 0 || (!immediate && !ExpertBookingRules.IsBookableTime(start, now)) ||
                !ExpertBookingRules.FitsAllocation(start, credit.Duration, credit.Allocation))
                return new(null, SlotUnavailable);
            var approval = await eligibility.CurrentApprovalAsync(input.ExpertId, input.SkillId, ct);
            if (approval is null) return new(null, "This expert is no longer available for that skill.");
            var available = immediate
                ? await slots.CanBookImmediatelyAsync(learner, input.ExpertId, start, credit.Duration, ct)
                : (await slots.AvailableAsync(learner, input.ExpertId, input.SkillId, ct)).Any(s => s.StartsAtUtc == start);
            if (!available) return new(null, SlotUnavailable);

            var booking = new ExpertBooking
            {
                LearnerId = learner, ApprovalEventId = approval.Value, ConfirmationKey = input.ConfirmationKey,
                PolicyVersion = policy, ConfirmedAtUtc = now, SubscriptionId = credit.Allocation.SubscriptionId,
                AllocationStartsAtUtc = credit.Allocation.StartsAtUtc,
                Session = new LearningSession
                {
                    StartsAt = start, DurationMinutes = credit.Duration, CreatedAtUtc = now,
                    LearningRequest = new LearningRequest
                    {
                        LearnerId = learner, TeacherId = input.ExpertId, SkillId = input.SkillId, IsExpertBooking = true,
                        Status = RequestStatus.Accepted, CreatedAtUtc = now.UtcDateTime, RespondedAtUtc = now.UtcDateTime
                    }
                }
            };
            db.Add(booking);
            await db.SaveWithNotificationsAsync(ct);
            if (!await ledger.TryRecordNewBookingAsync(booking.Id, learner, ct)) return new(null, SlotUnavailable);
            await transaction.CommitAsync(ct);
            return new(booking.Id, null);
        }
        catch (Exception ex) when (ex is DbUpdateException or SqlException)
        {
            logger.LogWarning("Expert booking confirmation failed ({ErrorType}).", ex.GetType().Name);
            return Busy();
        }
    }

    public Task<List<ExpertSessionDisplay>> ListAsync(Guid member, CancellationToken ct) =>
        Project(Sessions(member).OrderByDescending(b => b.Session.StartsAt).ThenByDescending(b => b.Id).Take(20), member).ToListAsync(ct);

    public async Task<ExpertBookingReceipt?> ReceiptAsync(Guid member, long id, CancellationToken ct)
    {
        var row = await Project(Sessions(member).Where(b => b.Id == id && b.LearnerId == member), member).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var remaining = await db.Set<ExpertBooking>().Where(b => b.Id == id && b.LearnerId == member)
            .Select(b => (int?)b.Allocation.Remaining).SingleOrDefaultAsync(ct);
        return remaining.HasValue ? new(row, remaining.Value) : null;
    }

    public async Task<string?> ReviewAsync(Guid learner, long id, int rating, string? comment, CancellationToken ct)
    {
        var booking = await Sessions(learner).Where(b => b.Id == id && b.LearnerId == learner)
            .Select(b => new { b.LearningSessionId, b.Session.LearningRequestId, b.Session.LearningRequest.TeacherId })
            .SingleOrDefaultAsync(ct);
        if (booking is null) return null;
        if (rating is < 1 or > 5 || comment?.Length > 1500)
            return "Enter a rating from 1 to 5 and a comment of up to 1,500 characters.";

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await locks.LockAsync($"SkillSwap:Request:{booking.LearningRequestId}", ct))
            return "The session is being updated. Try again.";
        if (!await db.LearningSessions.AnyAsync(s => s.Id == booking.LearningSessionId &&
            s.Status == SessionStatus.Completed && s.CompletedAtUtc != null, ct))
            return "Review is available after the session completes.";
        if (await db.Reviews.AnyAsync(r => r.LearningSessionId == booking.LearningSessionId, ct))
            return "A review has already been submitted.";

        db.Reviews.Add(new Review
        {
            LearningSessionId = booking.LearningSessionId, ReviewerId = learner, ReviewedUserId = booking.TeacherId,
            Rating = (byte)rating, Comment = comment?.Trim(), CreatedAtUtc = clock.GetUtcNow().UtcDateTime
        });
        await db.SaveWithNotificationsAsync(ct);
        await transaction.CommitAsync(ct);
        return "Your expert session review was submitted.";
    }

    private IQueryable<ExpertBooking> Sessions(Guid member) =>
        db.Set<ExpertBooking>().AsNoTracking().Where(b => b.Session.LearningRequest.IsExpertBooking &&
            (b.LearnerId == member || b.Session.LearningRequest.TeacherId == member));

    private IQueryable<ExpertSessionDisplay> Project(IQueryable<ExpertBooking> bookings, Guid member) =>
        bookings.Select(b => new ExpertSessionDisplay(b.Id, b.Session.LearningRequest.Skill.NameEn,
                b.Session.LearningRequest.Teacher.FullName, b.Session.LearningRequest.Learner.FullName,
                b.Session.StartsAt, b.Session.DurationMinutes, b.Session.Status, b.LearningSessionId,
                b.Session.LearningRequest.TeacherId == member, b.Session.MeetingProviderId != null,
                                db.Reviews.Any(r => r.LearningSessionId == b.LearningSessionId),
                db.Set<ExpertDispute>().Where(d => d.ExpertBookingId == b.Id && d.LearnerSubmitterId == member)
                                        .Select(d => (ExpertDisputeDecision?)d.Decision).SingleOrDefault(),
                b.PolicyVersion == DefenseDemoMode.BookingPolicy, b.Session.Notes == DefenseDemoMode.EarlyCompletionNote,
                db.Set<ExpertEarning>().Any(e => e.ExpertBookingId == b.Id && e.State == ExpertEarningState.Earned), b.Session.LearningRequestId));

    private static ExpertBookingResult Busy() =>
        new(null, "We could not confirm the booking. Check My Sessions before trying again.");
}
