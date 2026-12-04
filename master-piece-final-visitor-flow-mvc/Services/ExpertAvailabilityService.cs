using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public enum AvailabilityResult { Saved, Forbidden, Missing, Stale, Invalid }

public sealed class ExpertAvailabilityService(ApplicationDbContext db, ExpertEligibilityService eligibility,
    PeerSessionService locks)
{
    private IQueryable<ExpertAvailability> Owned(Guid expert) => db.ExpertAvailabilities.Where(w => w.ExpertId == expert);

    public async Task<ExpertAvailabilityPage?> ReadAsync(Guid expert, int? editId, CancellationToken ct)
    {
        var windows = await Owned(expert).AsNoTracking().OrderBy(w => w.DayOfWeek).ThenBy(w => w.StartsAt).ToListAsync(ct);
        var selected = windows.SingleOrDefault(w => w.Id == editId);
        if (editId.HasValue && selected is null) return null;
        var version = Version(windows);
        return new(windows, version, new ExpertAvailabilityInput
        {
            WindowId = selected?.Id, Version = version,
            TimeZoneId = windows.FirstOrDefault()?.TimeZoneId ?? "Asia/Amman",
            Day = selected?.DayOfWeek,
            Start = selected?.StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "",
            End = selected?.EndsAt.ToString("HH:mm", CultureInfo.InvariantCulture) ?? ""
        });
    }

    public Task<AvailabilityResult> SaveAsync(Guid expert, ExpertAvailabilityInput input, CancellationToken ct)
    {
        if (input.Day is not { } day ||
            !TimeOnly.TryParseExact(input.Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(input.End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            return Task.FromResult(AvailabilityResult.Invalid);

        return ChangeAsync(expert, input.WindowId, input.Version, new ExpertAvailability
        {
            ExpertId = expert, DayOfWeek = day, StartsAt = start, EndsAt = end, TimeZoneId = input.TimeZoneId
        }, ct);
    }

    public Task<AvailabilityResult> RemoveAsync(Guid expert, int id, string version, CancellationToken ct) =>
        ChangeAsync(expert, id, version, null, ct);

    private async Task<AvailabilityResult> ChangeAsync(Guid expert, int? id, string version, ExpertAvailability? replacement,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (!await locks.LockAsync($"SkillSwap:Schedule:{expert:D}", ct)) return AvailabilityResult.Stale;
            if (!await eligibility.CanProvideAnyAsync(expert, ct)) return AvailabilityResult.Forbidden;
            var windows = await Owned(expert).AsNoTracking().ToListAsync(ct);
            if (id.HasValue && !windows.Any(w => w.Id == id)) return AvailabilityResult.Missing;
            if (!string.Equals(version, Version(windows), StringComparison.Ordinal)) return AvailabilityResult.Stale;

            if (replacement is null)
            {
                await Owned(expert).Where(w => w.Id == id).ExecuteDeleteAsync(ct);
            }
            else
            {
                var remaining = windows.Where(w => w.Id != id).ToList();
                foreach (var window in remaining) window.TimeZoneId = replacement.TimeZoneId;
                remaining.Add(replacement);
                if (!ExpertAvailabilityRules.IsValid(remaining)) return AvailabilityResult.Invalid;

                // The database enforces a single time zone per expert. Change all rows in one statement.
                if (windows.Any(w => w.TimeZoneId != replacement.TimeZoneId))
                    await Owned(expert).ExecuteUpdateAsync(set => set.SetProperty(w => w.TimeZoneId, replacement.TimeZoneId), ct);

                if (id.HasValue)
                    await Owned(expert).Where(w => w.Id == id).ExecuteUpdateAsync(set => set
                        .SetProperty(w => w.DayOfWeek, replacement.DayOfWeek)
                        .SetProperty(w => w.StartsAt, replacement.StartsAt)
                        .SetProperty(w => w.EndsAt, replacement.EndsAt), ct);
                else
                {
                    db.ExpertAvailabilities.Add(replacement);
                    await db.SaveChangesAsync(ct);
                }
            }
            await tx.CommitAsync(ct);
            return AvailabilityResult.Saved;
        }
        catch (Exception ex) when (ex.GetBaseException() is SqlException { Number: 1205 or 1222 or 2601 or 2627 or 51016 })
        {
            db.ChangeTracker.Clear();
            return AvailabilityResult.Stale;
        }
    }

    private static string Version(IEnumerable<ExpertAvailability> windows) =>
        Convert.ToHexString(SHA256.HashData(windows.OrderBy(w => w.Id).SelectMany(w => w.RowVersion).ToArray()));
}
