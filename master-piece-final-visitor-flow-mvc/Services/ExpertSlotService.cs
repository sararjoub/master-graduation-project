using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ExpertSlotService(ApplicationDbContext db, ExpertEligibilityService eligibility, TimeProvider clock)
{
    public async Task<IReadOnlyList<ExpertBookingSlot>> AvailableAsync(Guid learner, Guid expert, int skillId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (learner == expert || !await eligibility.CanProvideAsync(expert, skillId, ct)) return [];

        if (!await LearnerEligibleAsync(learner, ct)) return [];

        var current = await CurrentCreditAsync(learner, now, ct);
        if (current is null || current.Allocation.Remaining <= 0 || current.Duration is <= 0 or > 180) return [];

        var earliest = now + ExpertBookingRules.MinimumNotice;
        var latest = now + ExpertBookingRules.BookingHorizon;
        var allocationEnd = new DateTimeOffset(current.Allocation.EndsAtUtc, TimeSpan.Zero);
        var lastStart = allocationEnd.AddMinutes(-current.Duration);
        if (lastStart < latest) latest = lastStart;
        if (earliest > latest) return [];

        var windows = await db.ExpertAvailabilities.AsNoTracking().Where(w => w.ExpertId == expert).ToListAsync(ct);
        if (windows.Count == 0 || !ExpertAvailabilityRules.IsValid(windows) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(windows[0].TimeZoneId, out var zone)) return [];
        var busy = await ExpertBookingRules.Conflicts(db, learner, expert, earliest, latest.AddMinutes(current.Duration), 0)
            .Select(s => new ExpertBookingSlot(s.StartsAt, s.StartsAt.AddMinutes(s.DurationMinutes))).ToListAsync(ct);

        var startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(earliest, zone).DateTime);
        var endDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(latest, zone).DateTime);
        var duration = TimeSpan.FromMinutes(current.Duration);
        var slots = new List<ExpertBookingSlot>();
        for (var day = startDate; day <= endDate; day = day.AddDays(1))
        foreach (var window in windows.Where(w => w.DayOfWeek == day.DayOfWeek))
        {
            var windowEnd = window.EndsAt.ToTimeSpan();
            for (var local = window.StartsAt.ToTimeSpan(); local + duration <= windowEnd; local += duration)
            {
                if (!ExpertAvailabilityRules.TryToUtc(window.TimeZoneId, day, TimeOnly.FromTimeSpan(local), out var start) ||
                    !ExpertAvailabilityRules.TryToUtc(window.TimeZoneId, day, TimeOnly.FromTimeSpan(local + duration), out var end) ||
                    end - start != duration || start < earliest || start > latest ||
                    busy.Any(s => s.StartsAtUtc < end && start < s.EndsAtUtc)) continue;
                slots.Add(new(start, end));
            }
        }

        return slots.OrderBy(s => s.StartsAtUtc).ToList();
    }

    internal async Task<bool> CanBookImmediatelyAsync(Guid learner, Guid expert, DateTimeOffset start, int duration,
        CancellationToken ct)
    {
        if (duration != 40 || !await LearnerEligibleAsync(learner, ct)) return false;
        var windows = await db.ExpertAvailabilities.AsNoTracking().Where(w => w.ExpertId == expert).ToListAsync(ct);
        if (windows.Count == 0 || !ExpertAvailabilityRules.IsValid(windows) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(windows[0].TimeZoneId, out var zone)) return false;

        var local = TimeZoneInfo.ConvertTime(start, zone);
        var day = DateOnly.FromDateTime(local.DateTime);
        var localEnd = TimeZoneInfo.ConvertTime(start.AddMinutes(duration), zone);
        if (zone.IsAmbiguousTime(local.DateTime) || zone.IsAmbiguousTime(localEnd.DateTime)) return false;
        var withinHours = windows.Any(w => w.DayOfWeek == local.DayOfWeek &&
            ExpertAvailabilityRules.TryToUtc(w.TimeZoneId, day, w.StartsAt, out var opens) &&
            ExpertAvailabilityRules.TryToUtc(w.TimeZoneId, day, w.EndsAt, out var closes) &&
            opens <= start && start.AddMinutes(duration) <= closes);
        return withinHours && !await ExpertBookingRules.HasConflictAsync(db, learner, expert, start, duration, 0, ct);
    }

    private Task<bool> LearnerEligibleAsync(Guid learner, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Id == learner && u.Status == AccountStatus.Active && u.EmailConfirmed && u.IsProfileComplete &&
            db.UserRoles.Any(r => r.UserId == learner && db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "MEMBER")) &&
            !db.UserRoles.Any(r => r.UserId == learner && db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "ADMIN")), ct);

    internal async Task<ExpertCreditPeriod?> CurrentCreditAsync(Guid learner, DateTimeOffset now, CancellationToken ct)
    {
        var activePlus = PlusEntitlement.Active(db, now.UtcDateTime).Where(s => s.UserId == learner);
        return await db.Set<ExpertCreditAllocation>().AsNoTracking()
            .Where(c => c.StartsAtUtc <= now.UtcDateTime && now.UtcDateTime < c.EndsAtUtc &&
                activePlus.Any(s => s.Id == c.SubscriptionId))
            .OrderBy(c => c.EndsAtUtc).ThenBy(c => c.SubscriptionId)
            .Select(c => new ExpertCreditPeriod(c, c.Subscription.Plan.ExpertSessionMinutes)).FirstOrDefaultAsync(ct);
    }

    internal sealed record ExpertCreditPeriod(ExpertCreditAllocation Allocation, int Duration);
}
