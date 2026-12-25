using System.Linq.Expressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ContactMessagesService(ApplicationDbContext db, TimeProvider clock)
{
    public enum SaveResult { Saved, Conflict, Missing }

    private static readonly Expression<Func<ContactMessage, ContactMessageRow>> Summary = entry =>
        new(entry.Id, entry.FullName, entry.Email, entry.IsMemberSubmission, entry.Category, entry.Subject,
            entry.CreatedAtUtc, entry.Status, entry.Status == ContactStatus.New);

    public async Task<SaveResult> SubmitAsync(ContactMessage message, CancellationToken ct)
    {
        message.CreatedAtUtc = clock.GetUtcNow().UtcDateTime;
        db.ContactMessages.Add(message);
        try
        {
            await db.SaveWithNotificationsAsync(ct);
            return SaveResult.Saved;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            db.Entry(message).State = EntityState.Detached;
            var previous = await db.ContactMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == message.Id, ct);
            return previous is not null && previous.UserId == message.UserId &&
                previous.IsMemberSubmission == message.IsMemberSubmission && previous.FullName == message.FullName &&
                previous.Email == message.Email && previous.Category == message.Category &&
                previous.Subject == message.Subject && previous.Message == message.Message
                ? SaveResult.Saved : SaveResult.Conflict;
        }
    }

    public async Task<int?> TryGetUnreadCountAsync(CancellationToken ct)
    {
        try
        {
            return await db.ContactMessages.CountAsync(x => x.Status == ContactStatus.New, ct);
        }
        catch (SqlException)
        {
            // Keep existing administration navigation available during a contact storage outage.
            return null;
        }
    }

    public async Task<ContactInbox> GetInboxAsync(ContactMessageFilters filters, CancellationToken ct)
    {
        var all = db.ContactMessages.AsNoTracking();
        var counts = await all.GroupBy(_ => 1).Select(g => new ContactCounts(
            g.Count(), g.Count(x => x.Status == ContactStatus.New), g.Count(x => x.Status == ContactStatus.InProgress),
            g.Count(x => x.Status == ContactStatus.Resolved))).SingleOrDefaultAsync(ct) ?? new(0, 0, 0, 0);

        var query = all;
        if (filters.Search is { Length: > 0 } search)
            query = query.Where(x => x.FullName.Contains(search) || x.Email.Contains(search) || x.Subject.Contains(search));
        if (filters.Category is { } category) query = query.Where(x => x.Category == category);
        query = filters.Status is { } status
            ? query.Where(x => x.Status == status)
            : query.Where(x => x.Status != ContactStatus.Archived);
        if (filters.Date is { } day)
        {
            var start = JordanTime.DayStartUtc(day.ToDateTime(TimeOnly.MinValue));
            var end = JordanTime.DayStartUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue));
            query = query.Where(x => x.CreatedAtUtc >= start && x.CreatedAtUtc < end);
        }

        var total = await query.CountAsync(ct);
        var page = AdminPage.For(filters.Page, total);
        var ordered = filters.Oldest ? query.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id)
            : query.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id);
        var rows = await ordered.Skip(page.Offset).Take(AdminPage.Size).Select(Summary).ToListAsync(ct);
        return new(filters, counts, rows, page);
    }

    public async Task<ContactMessageDetails?> GetDetailsAsync(Guid id, CancellationToken ct)
    {
        var entry = await db.ContactMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (entry is null) return null;
        return new(new(entry.Id, entry.FullName, entry.Email, entry.IsMemberSubmission, entry.Category, entry.Subject,
            entry.CreatedAtUtc, entry.Status, entry.Status == ContactStatus.New), entry.Message, entry.InternalAdminNotes,
            entry.ReadAtUtc, entry.UpdatedAtUtc, entry.ResolvedAtUtc, Convert.ToBase64String(entry.Version));
    }

    public async Task<SaveResult> UpdateAsync(Guid id, ContactStatus status, string? notes, byte[] version, CancellationToken ct)
    {
        var entry = await db.ContactMessages.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (entry is null) return SaveResult.Missing;
        if (!entry.Version.AsSpan().SequenceEqual(version)) return SaveResult.Conflict;

        var now = clock.GetUtcNow().UtcDateTime;
        entry.ReadAtUtc = status == ContactStatus.New ? null : entry.ReadAtUtc ?? now;
        entry.UpdatedAtUtc = now;
        entry.Status = status;
        entry.InternalAdminNotes = notes;
        entry.ResolvedAtUtc = status switch
        {
            ContactStatus.Resolved => entry.ResolvedAtUtc ?? now,
            ContactStatus.Archived => entry.ResolvedAtUtc,
            _ => null
        };

        try
        {
            await db.SaveChangesAsync(ct);
            return SaveResult.Saved;
        }
        catch (DbUpdateConcurrencyException)
        {
            return SaveResult.Conflict;
        }
    }
}
