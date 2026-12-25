using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class NotificationInbox(ApplicationDbContext db, TimeProvider clock)
{
    public const int PageSize = 20;

    private IQueryable<PlatformNotification> Owned(Guid recipient, NotificationAudience audience) =>
        db.PlatformNotifications.Where(item => item.RecipientId == recipient && item.Audience == audience);

    public Task<int> UnreadAsync(Guid recipient, NotificationAudience audience, CancellationToken ct) =>
        Owned(recipient, audience).CountAsync(item => item.ReadAtUtc == null, ct);

    public async Task<IReadOnlyList<NotificationRow>> ListAsync(Guid recipient, NotificationAudience audience,
        bool unread, NotificationKind? kind, bool ar, int skip, int take, CancellationToken ct)
    {
        var items = Owned(recipient, audience).AsNoTracking();
        if (unread) items = items.Where(item => item.ReadAtUtc == null);
        if (kind is { } type) items = items.Where(item => item.Kind == type);
        var rows = await items.OrderByDescending(item => item.CreatedAtUtc).ThenByDescending(item => item.Id)
            .Skip(skip).Take(take).ToListAsync(ct);
        var ids = rows.Where(item => item.SkillId.HasValue).Select(item => item.SkillId!.Value).Distinct().ToArray();
        var names = await db.Skills.AsNoTracking().Where(skill => ids.Contains(skill.Id))
            .ToDictionaryAsync(skill => skill.Id, skill => ar && skill.NameAr != null && skill.NameAr != ""
                ? skill.NameAr : skill.NameEn, ct);
        return rows.Select(item => NotificationText.Row(item, ar,
            item.SkillId is int skillId ? names.GetValueOrDefault(skillId) : null)).ToArray();
    }

    public Task<NotificationKind[]> TypesAsync(Guid recipient, NotificationAudience audience, CancellationToken ct) =>
        Owned(recipient, audience).Select(item => item.Kind).Distinct().OrderBy(kind => kind).ToArrayAsync(ct);

    public async Task<string?> OpenAsync(Guid recipient, NotificationAudience audience, long id, CancellationToken ct)
    {
        var item = await Owned(recipient, audience).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        if (item is null) return null;
        await MarkAsync(recipient, audience, id, ct);
        return NotificationText.Destination(item);
    }

    public async Task<bool> MarkAsync(Guid recipient, NotificationAudience audience, long? id, CancellationToken ct)
    {
        var items = Owned(recipient, audience);
        if (id is long notificationId) items = items.Where(item => item.Id == notificationId);
        var now = clock.GetUtcNow();
        var updated = await items.Where(item => item.ReadAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAtUtc,
                item => item.CreatedAtUtc > now ? item.CreatedAtUtc : now), ct);
        return id is null || updated > 0 || await items.AnyAsync(ct);
    }
}
