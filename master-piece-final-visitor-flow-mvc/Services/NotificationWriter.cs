using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using Kind = SkillsSwap.Models.NotificationKind;

namespace SkillsSwap.Services;

internal sealed record NotificationEvent(Kind Kind, string Key, long? RelatedId = null,
    Guid? RelatedGuid = null, int? SkillId = null, DateTimeOffset? OccursAt = null);

internal sealed class NotificationWriter(ApplicationDbContext db)
{
    internal static IQueryable<ApplicationUser> Eligible(ApplicationDbContext database, string role) =>
        database.Users.Where(user => user.Status == AccountStatus.Active && user.EmailConfirmed &&
            database.UserRoles.Any(membership => membership.UserId == user.Id &&
                database.Roles.Any(r => r.Id == membership.RoleId && r.NormalizedName == role)) &&
            (role != "MEMBER" || !database.UserRoles.Any(membership => membership.UserId == user.Id &&
                database.Roles.Any(r => r.Id == membership.RoleId && r.NormalizedName == "ADMIN"))));

    internal async Task MemberAsync(Guid member, NotificationEvent item, CancellationToken ct)
    {
        if (await Eligible(db, "MEMBER").AnyAsync(user => user.Id == member, ct))
            await AddAsync([member], NotificationAudience.Member, item, ct);
    }

    internal async Task AdminsAsync(NotificationEvent item, CancellationToken ct)
    {
        var admins = await Eligible(db, "ADMIN").Select(user => user.Id).ToArrayAsync(ct);
        await AddAsync(admins, NotificationAudience.Admin, item, ct);
    }

    private async Task AddAsync(Guid[] recipients, NotificationAudience audience, NotificationEvent item, CancellationToken ct)
    {
        if (recipients.Length == 0) return;
        var existing = await db.PlatformNotifications.AsNoTracking().Where(row => row.Audience == audience &&
                row.Kind == item.Kind && row.EventKey == item.Key && recipients.Contains(row.RecipientId))
            .Select(row => row.RecipientId).ToListAsync(ct);
        var added = db.PlatformNotifications.Local.Where(row =>
                row.Audience == audience && row.Kind == item.Kind && row.EventKey == item.Key)
            .Select(row => row.RecipientId);
        var now = db.NotificationClock.GetUtcNow();
        foreach (var recipient in recipients.Except(existing).Except(added))
            db.PlatformNotifications.Add(new PlatformNotification
            {
                RecipientId = recipient, Audience = audience, Kind = item.Kind, EventKey = item.Key,
                RelatedId = item.RelatedId, RelatedGuid = item.RelatedGuid, SkillId = item.SkillId,
                OccursAtUtc = item.OccursAt, CreatedAtUtc = now
            });
    }
}
