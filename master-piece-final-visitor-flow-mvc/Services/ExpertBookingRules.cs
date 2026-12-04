using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public static class ExpertBookingRules
{
    internal static readonly TimeSpan MinimumNotice = TimeSpan.FromHours(2);
    internal static readonly TimeSpan BookingHorizon = TimeSpan.FromDays(30);

    public static bool FitsAllocation(DateTimeOffset start, int duration, ExpertCreditAllocation allocation) =>
        duration > 0 && start.UtcDateTime >= allocation.StartsAtUtc &&
        start.UtcDateTime.AddMinutes(duration) <= allocation.EndsAtUtc;

    public static bool IsDisputeWindowOpen(DateTimeOffset scheduledEnd, DateTimeOffset now) =>
        now >= scheduledEnd && now < scheduledEnd.AddHours(24);

    public static bool IsBookableTime(DateTimeOffset start, DateTimeOffset now) =>
        start >= now + MinimumNotice && start <= now + BookingHorizon;

    public static bool IsSameConfirmation(ExpertBooking booking, Guid learner, Guid expert, int skill,
        DateTimeOffset start, string policyVersion) =>
        booking.LearnerId == learner && booking.Session.LearningRequest.TeacherId == expert &&
        booking.Session.LearningRequest.SkillId == skill && booking.Session.StartsAt == start &&
        booking.PolicyVersion == policyVersion;

    public static Task<bool> HasConflictAsync(ApplicationDbContext db, Guid learner, Guid teacher,
        DateTimeOffset start, int duration, long excludedSession, CancellationToken ct) =>
        Conflicts(db, learner, teacher, start, start.AddMinutes(duration), excludedSession).AnyAsync(ct);

    internal static IQueryable<LearningSession> Conflicts(ApplicationDbContext db, Guid learner, Guid teacher,
        DateTimeOffset start, DateTimeOffset end, long excludedSession) =>
        db.LearningSessions.Where(session => session.Id != excludedSession &&
            session.Status == SessionStatus.Scheduled && session.StartsAt < end &&
            start < session.StartsAt.AddMinutes(session.DurationMinutes) &&
            (session.LearningRequest.LearnerId == learner || session.LearningRequest.TeacherId == learner ||
             session.LearningRequest.LearnerId == teacher || session.LearningRequest.TeacherId == teacher));
}

public static class ExpertAvailabilityRules
{
    public static bool IsValid(IReadOnlyCollection<ExpertAvailability> windows)
    {
        if (windows.Count == 0) return true;
        var zone = windows.First().TimeZoneId;
        if (FindZone(zone) is null || windows.Any(window => window.TimeZoneId != zone ||
            !Enum.IsDefined(window.DayOfWeek) || window.StartsAt >= window.EndsAt))
            return false;

        foreach (var day in windows.GroupBy(window => window.DayOfWeek))
        {
            var previousEnd = TimeOnly.MinValue;
            foreach (var window in day.OrderBy(window => window.StartsAt))
            {
                if (window.StartsAt < previousEnd) return false;
                previousEnd = window.EndsAt;
            }
        }
        return true;
    }

    public static bool TryToUtc(string zoneId, DateOnly day, TimeOnly time, out DateTimeOffset utc)
    {
        utc = default;
        var zone = FindZone(zoneId);
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone is null || zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return false;
        utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
        return true;
    }

    private static TimeZoneInfo? FindZone(string zoneId) =>
        !string.IsNullOrWhiteSpace(zoneId) && zoneId.Length <= 60 &&
        TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone) ? zone : null;
}
