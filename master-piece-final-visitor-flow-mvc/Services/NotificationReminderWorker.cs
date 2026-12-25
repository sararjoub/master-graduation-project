using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;
using Kind = SkillsSwap.Models.NotificationKind;

namespace SkillsSwap.Services;

internal sealed class NotificationReminderWorker(IServiceScopeFactory scopes, TimeProvider clock,
    IOptions<VideoMeetingOptions> meetings, NotificationSettings settings, ILogger<NotificationReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    if (db.NotificationsEnabled)
                        await SweepAsync(db, scope.ServiceProvider.GetRequiredService<PeerSessionService>(), stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Notification reminders postponed ({ErrorType}).", ex.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    internal async Task SweepAsync(ApplicationDbContext db, PeerSessionService locks, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await locks.LockAsync("SkillSwap:NotificationReminders", ct)) return;
        var writer = new NotificationWriter(db);
        var now = clock.GetUtcNow();
        var reminderUntil = now.AddMinutes(Math.Max(30, meetings.Value.OpeningMinutes));
        var earliest = now.AddMinutes(-120);
        long cursor = 0;
        while (true)
        {
            var sessions = await db.LearningSessions.AsNoTracking().Include(s => s.LearningRequest)
                .Where(s => s.Id > cursor && s.Status == SessionStatus.Scheduled && s.StartsAt >= earliest &&
                    s.StartsAt <= reminderUntil && s.LearningRequest.Status == RequestStatus.Accepted && s.LearningRequest.EndedAtUtc == null)
                .OrderBy(s => s.Id).Take(100).ToListAsync(ct);
            if (sessions.Count == 0) break;
            foreach (var session in sessions)
            {
                var request = session.LearningRequest;
                var revision = await db.SessionScheduleHistory.Where(h => h.LearningSessionId == session.Id)
                    .MaxAsync(h => (long?)h.Id, ct) ?? 0;
                var key = $"{session.Id}:{revision}:{session.StartsAt.UtcTicks}";
                if (session.StartsAt > now && session.StartsAt <= now.AddMinutes(30))
                {
                    var item = NotificationWorkflow.SessionEvent(
                        request.IsExpertBooking ? Kind.ExpertSessionReminder : Kind.SessionReminder, session, request.SkillId, key);
                    await writer.MemberAsync(request.LearnerId, item, ct);
                    await writer.MemberAsync(request.TeacherId, item, ct);
                }
                if (meetings.Value.Availability(session.Status, true, session.StartsAt, session.DurationMinutes, now,
                        session.MeetingProviderId, session.MeetingJoinUrl) == "Meeting is available." &&
                    (!request.IsExpertBooking || await locks.EligibleParticipants(request).CountAsync(ct) == 2))
                {
                    var item = NotificationWorkflow.SessionEvent(Kind.MeetingReady, session, request.SkillId, key);
                    await writer.MemberAsync(request.LearnerId, item, ct);
                    await writer.MemberAsync(request.TeacherId, item, ct);
                }
            }
            await db.SaveChangesAsync(ct);
            cursor = sessions[^1].Id;
        }

        var utc = now.UtcDateTime;
        var renewals = PlusEntitlement.Verified(db);
        var ending = await PlusEntitlement.Active(db, utc)
            .Where(s => s.EndsAtUtc <= utc.AddDays(3) &&
                !renewals.Any(next => next.UserId == s.UserId && next.Id != s.Id &&
                    next.Status == SubscriptionStatus.Active && next.StartsAtUtc <= s.EndsAtUtc && next.EndsAtUtc > s.EndsAtUtc))
            .Select(s => new { s.Id, s.UserId, s.EndsAtUtc }).ToListAsync(ct);
        foreach (var subscription in ending)
            await writer.MemberAsync(subscription.UserId, new(Kind.PlusExpiring, subscription.Id.ToString(), subscription.Id,
                OccursAt: new DateTimeOffset(DateTime.SpecifyKind(subscription.EndsAtUtc, DateTimeKind.Utc))), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
