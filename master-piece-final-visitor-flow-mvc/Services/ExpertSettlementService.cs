using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed record ExpertEarningRow(long BookingId, string Skill, string Learner, string Expert,
    DateTimeOffset StartsAt, int Duration, SessionStatus SessionStatus, bool IsDemo, decimal Amount, ExpertEarningState State,
    string? DisputeReason, ExpertDisputeDecision? Decision, string? DecisionReason);

public sealed record ExpertEarningsPage(decimal Earned, decimal Pending, List<ExpertEarningRow> History);

public sealed class ExpertSettlementService(ApplicationDbContext db, PeerSessionService locks,
    ExpertBookingLedger ledger, IOptions<VideoMeetingOptions> meetingOptions, TimeProvider clock)
{
    internal const int LeaveGraceMinutes = 5;

    private IQueryable<ExpertEarning> Earnings => db.Set<ExpertEarning>();
    private IQueryable<ExpertDispute> Disputes => db.Set<ExpertDispute>();

    public async Task<ExpertEarningsPage> ForExpertAsync(Guid expert, CancellationToken ct)
    {
        var query = Earnings.AsNoTracking().Where(e => e.Booking.Session.LearningRequest.TeacherId == expert);
        var totals = await query.GroupBy(e => e.State)
            .Select(g => new { State = g.Key, Total = g.Sum(e => e.Amount) }).ToDictionaryAsync(x => x.State, x => x.Total, ct);
        return new(totals.GetValueOrDefault(ExpertEarningState.Earned), totals.GetValueOrDefault(ExpertEarningState.Pending),
            await Rows(query.OrderByDescending(e => e.Booking.Session.StartsAt).ThenByDescending(e => e.ExpertBookingId).Take(50)).ToListAsync(ct));
    }

    public Task<List<ExpertEarningRow>> ReviewQueueAsync(long? bookingId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return Rows(Earnings.AsNoTracking().Where(e => e.Booking.PolicyVersion != DefenseDemoMode.BookingPolicy && (bookingId.HasValue ? e.ExpertBookingId == bookingId.Value : e.State == ExpertEarningState.Pending))
            .OrderBy(e => e.Booking.Session.StartsAt > now).ThenBy(e => e.Booking.Session.StartsAt)
            .ThenBy(e => e.ExpertBookingId).Take(100)).ToListAsync(ct);
    }

    private IQueryable<ExpertEarningRow> Rows(IQueryable<ExpertEarning> query) =>
        from e in query
        join d in Disputes.AsNoTracking() on e.ExpertBookingId equals d.ExpertBookingId into disputes
        from d in disputes.DefaultIfEmpty()
        let s = e.Booking.Session
        select new ExpertEarningRow(e.ExpertBookingId, s.LearningRequest.Skill.NameEn, s.LearningRequest.Learner.FullName,
            s.LearningRequest.Teacher.FullName, s.StartsAt, s.DurationMinutes, s.Status, e.Booking.PolicyVersion == DefenseDemoMode.BookingPolicy, e.Amount, e.State,
            d.Reason, (ExpertDisputeDecision?)d.Decision, d.DecisionReason);

    private IQueryable<ExpertEarning> Booking(long id) => Earnings
        .Include(e => e.Booking).ThenInclude(b => b.Session).ThenInclude(s => s.LearningRequest)
        .Where(e => e.ExpertBookingId == id && e.Booking.Session.LearningRequest.IsExpertBooking);

    private async Task<bool> LockAsync(long id, CancellationToken ct)
    {
        var request = await Booking(id).Select(e => (long?)e.Booking.Session.LearningRequestId).SingleOrDefaultAsync(ct);
        return request.HasValue && await locks.LockAsync($"SkillSwap:Request:{request}", ct);
    }

    public async Task<string?> DisputeAsync(long id, Guid learner, string? reason, CancellationToken ct)
    {
        if (!await Booking(id).AnyAsync(e => e.Booking.LearnerId == learner && e.Booking.PolicyVersion != DefenseDemoMode.BookingPolicy, ct)) return null;
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 1500)
            return "Enter a reason of up to 1,500 characters.";
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(id, ct)) return "The booking is being updated. Try again.";
        var earning = await Booking(id).SingleAsync(ct);
        var session = earning.Booking.Session;
        var now = clock.GetUtcNow();
        if (earning.State != ExpertEarningState.Pending ||
            session.Status is not (SessionStatus.Scheduled or SessionStatus.Completed) ||
            !ExpertBookingRules.IsDisputeWindowOpen(session.StartsAt.AddMinutes(session.DurationMinutes), now))
            return "A dispute can be opened within 24 hours after the scheduled end.";
        if (await Disputes.AnyAsync(d => d.ExpertBookingId == id, ct))
            return "A dispute already exists for this booking.";
        db.Add(new ExpertDispute { ExpertBookingId = id, LearnerSubmitterId = learner, SubmittedAtUtc = now, Reason = reason });
        await db.SaveWithNotificationsAsync(ct);
        await transaction.CommitAsync(ct);
        return "Your dispute was submitted for administrator review.";
    }

    public async Task<string?> ResolveAsync(long id, Guid administrator, string? action, string? reason, CancellationToken ct)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 1500) return "Enter a reason of up to 1,500 characters.";
        if (!await Booking(id).AnyAsync(e => e.Booking.PolicyVersion != DefenseDemoMode.BookingPolicy, ct)) return null;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(id, ct)) return "The booking is being updated. Try again.";
        var earning = await Booking(id).SingleAsync(ct);
        var session = earning.Booking.Session;
        var now = clock.GetUtcNow();
        var dispute = await Disputes.SingleOrDefaultAsync(d => d.ExpertBookingId == id, ct);
        if (earning.State != ExpertEarningState.Pending || (dispute is not null && dispute.Decision != ExpertDisputeDecision.Pending))
            return "This booking has already been settled.";

        if (action == "cancel")
        {
            if (dispute is not null || session.Status != SessionStatus.Scheduled || now >= session.StartsAt || reason.Length > 500)
                return "Exceptional expert cancellation requires a future session and a reason of up to 500 characters.";
            session.Status = SessionStatus.Cancelled;
            session.CancelledByUserId = administrator;
            session.CancelledAtUtc = now;
            session.CancellationReason = reason;
            db.Add(new ExpertDispute { ExpertBookingId = id, OpenedByAdministratorId = administrator, SubmittedAtUtc = now, Reason = reason });
            await db.SaveWithNotificationsAsync(ct);
            await transaction.CommitAsync(ct);
            return "Exceptional expert cancellation recorded. Resolve the pending earning after the dispute window.";
        }

        if (now < session.StartsAt.AddMinutes(session.DurationMinutes).AddHours(24) ||
            session.Status is not (SessionStatus.Completed or SessionStatus.Cancelled))
            return "Settlement is available after the session and its 24-hour dispute window end.";

        var decision = action switch
        {
            "earn" when session.Status == SessionStatus.Completed => ExpertDisputeDecision.ExpertFulfilled,
            "absent" when session.Status == SessionStatus.Completed || IsExceptionalCancellation(session, dispute) => ExpertDisputeDecision.ExpertAbsent,
            "void" when !IsExceptionalCancellation(session, dispute) => ExpertDisputeDecision.TechnicalFailure,
            _ => ExpertDisputeDecision.Pending
        };
        if (decision == ExpertDisputeDecision.Pending) return "Choose an available decision for this session.";

        if (dispute is null)
        {
            dispute = new ExpertDispute { ExpertBookingId = id, OpenedByAdministratorId = administrator, SubmittedAtUtc = now, Reason = reason };
            db.Add(dispute);
        }
        dispute.Decision = decision;
        dispute.DecisionReason = reason;
        dispute.ReviewedByAdministratorId = administrator;
        dispute.DecidedAtUtc = now;
        if (decision == ExpertDisputeDecision.ExpertAbsent)
        {
            await db.SaveWithNotificationsAsync(ct);
            if (!await ledger.TryResolveFailedBookingAsync(id, earning.Booking.LearnerId, ct))
                return "The decision and credit update could not be recorded. Try again.";
        }
        else
        {
            earning.State = decision == ExpertDisputeDecision.ExpertFulfilled ? ExpertEarningState.Earned : ExpertEarningState.Voided;
            earning.SettledAtUtc = now;
            await db.SaveWithNotificationsAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return "Settlement decision recorded.";
    }

    private static bool IsExceptionalCancellation(LearningSession session, ExpertDispute? dispute) =>
        session.Status == SessionStatus.Cancelled && dispute?.OpenedByAdministratorId is Guid administrator &&
        session.CancelledByUserId == administrator;

    public async Task SweepAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        long cursor = 0;
        while (true)
        {
            var candidates = await Earnings.AsNoTracking().Where(e => e.ExpertBookingId > cursor &&
                    e.State == ExpertEarningState.Pending && e.Booking.PolicyVersion != DefenseDemoMode.BookingPolicy && e.Booking.Session.Status == SessionStatus.Completed &&
                    e.Booking.Session.StartsAt.AddMinutes(e.Booking.Session.DurationMinutes).AddHours(24) <= now &&
                    !Disputes.Any(d => d.ExpertBookingId == e.ExpertBookingId))
                .OrderBy(e => e.ExpertBookingId).Select(e => e.ExpertBookingId).Take(100).ToListAsync(ct);
            if (candidates.Count == 0) return;
            foreach (var id in candidates) await TryAutoSettleAsync(id, ct);
            cursor = candidates[^1];
        }
    }

    public async Task<bool> TryAutoSettleAsync(long id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(id, ct)) return false;
        var earning = await Booking(id).AsNoTracking().SingleAsync(ct);
        var session = earning.Booking.Session;
        var now = clock.GetUtcNow();
        if (earning.Booking.PolicyVersion == DefenseDemoMode.BookingPolicy || earning.State != ExpertEarningState.Pending || session.Status != SessionStatus.Completed ||
            session.CompletedAtUtc is null || session.DurationMinutes != 40 || now < session.StartsAt.AddMinutes(40).AddHours(24) ||
            await Disputes.AnyAsync(d => d.ExpertBookingId == id, ct)) return false;

        var indicators = await db.Set<ExpertAttendanceIndicator>().AsNoTracking().Where(a => a.ExpertBookingId == id).ToListAsync(ct);
        var starts = session.StartsAt;
        var opens = starts.AddMinutes(-meetingOptions.Value.OpeningMinutes);
        var ends = starts.AddMinutes(40);
        DateTimeOffset? Event(Guid participant, ExpertAttendanceKind kind, ExpertAttendanceSource source) =>
            indicators.SingleOrDefault(a => a.ParticipantId == participant && a.Kind == kind && a.Source == source)?.ReceivedAtUtc;
        bool Consistent(Guid participant, bool requireCommitment)
        {
            var access = Event(participant, ExpertAttendanceKind.Access, ExpertAttendanceSource.Server);
            var join = Event(participant, ExpertAttendanceKind.Joined, ExpertAttendanceSource.Client);
            var left = Event(participant, ExpertAttendanceKind.Left, ExpertAttendanceSource.Client);
            if (join is null) return !requireCommitment && left is null;
            if (access is null || access < opens || access > join || join >= ends ||
                (left.HasValue && (left < join || left >= ends.AddMinutes(LeaveGraceMinutes)))) return false;
            var inSessionJoin = join.Value < starts ? starts : join.Value;
            return !requireCommitment || (left.HasValue && left.Value - inSessionJoin >= TimeSpan.FromMinutes(5));
        }

        if (!Consistent(session.LearningRequest.TeacherId, true) || !Consistent(earning.Booking.LearnerId, false)) return false;
        var changed = await Earnings.Where(e => e.ExpertBookingId == id && e.State == ExpertEarningState.Pending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.State, ExpertEarningState.Earned)
                .SetProperty(e => e.SettledAtUtc, now), ct);
        await transaction.CommitAsync(ct);
        return changed == 1;
    }
}
