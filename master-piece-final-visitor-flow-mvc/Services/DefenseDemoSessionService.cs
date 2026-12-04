using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class DefenseDemoSessionService(ApplicationDbContext db, DefenseDemoMode mode,
    PeerSessionService locks, TimeProvider clock)
{
    public async Task<string?> AdvanceAsync(long id, Guid actor, bool settle, CancellationToken ct)
    {
        if (!mode.Allows(db)) return null;
        var target = db.Set<ExpertBooking>().Where(b => b.Id == id && b.PolicyVersion == DefenseDemoMode.BookingPolicy &&
            b.Session.LearningRequest.IsExpertBooking && b.Session.LearningRequest.TeacherId == actor);
        var requestId = await target.Select(b => (long?)b.Session.LearningRequestId).SingleOrDefaultAsync(ct);
        if (requestId is null) return null;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await locks.LockAsync($"SkillSwap:Request:{requestId}", ct)) return "The booking is being updated. Try again.";
        var booking = await target.Include(b => b.Session).ThenInclude(s => s.LearningRequest).SingleAsync(ct);
        var session = booking.Session;
        var request = session.LearningRequest;
        if (request.Status != RequestStatus.Accepted || request.EndedAtUtc != null ||
            await locks.EligibleParticipants(request).CountAsync(ct) != 2) return null;
        var now = clock.GetUtcNow();
        if (settle)
        {
            if (session.Status != SessionStatus.Completed || session.Notes != DefenseDemoMode.EarlyCompletionNote)
                return "End the demonstration session before settling its simulated earnings.";
            if (await db.Set<ExpertDispute>().AnyAsync(d => d.ExpertBookingId == id, ct))
                return "This booking requires administrator review.";
            var earning = await db.Set<ExpertEarning>().SingleOrDefaultAsync(e => e.ExpertBookingId == id, ct);
            if (earning is null || earning.Amount != 2.50m || earning.Currency != "USD") return null;
            if (earning.State != ExpertEarningState.Pending) return "The demonstration earnings have already been settled.";
            earning.State = ExpertEarningState.Earned;
            earning.SettledAtUtc = now;
        }
        else
        {
            if (session.Status == SessionStatus.Completed && session.Notes == DefenseDemoMode.EarlyCompletionNote)
                return "The demonstration session has already ended.";
            if (session.Status != SessionStatus.Scheduled || now < session.StartsAt ||
                now >= session.StartsAt.AddMinutes(session.DurationMinutes) || session.MeetingProviderId is null)
                return "This action requires an active demonstration meeting.";
            var accessCount = await db.Set<ExpertAttendanceIndicator>().CountAsync(a => a.ExpertBookingId == id &&
                a.Kind == ExpertAttendanceKind.Access && a.Source == ExpertAttendanceSource.Server, ct);
            if (accessCount != 2) return "Start the meeting and have the learner join before ending the demonstration.";
            session.Status = SessionStatus.Completed;
            session.CompletedAtUtc = now;
            session.Notes = DefenseDemoMode.EarlyCompletionNote;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return settle ? "Simulated demonstration earnings recorded. Attendance was not verified." :
            "Demonstration ended early. The learner can now submit a review.";
    }
}
