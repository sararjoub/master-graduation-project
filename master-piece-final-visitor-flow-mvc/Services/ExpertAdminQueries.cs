using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ExpertAdminQueries(ApplicationDbContext db, ExpertMemberQueries memberQueries, TimeProvider clock)
{
    private const int PageSize = 15;

    public async Task<ExpertAdminList> ListAsync(ExpertAdminFilter filter, CancellationToken ct)
    {
        var all = db.ExpertApplications.AsNoTracking();
        var counts = await all.GroupBy(a => a.Status).Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Status, g => g.Count, ct);
        var skills = await all.Select(a => new ExpertAdminOption(a.SkillId, a.Skill.NameEn)).Distinct().ToListAsync(ct);
        var categories = await all.Select(a => new ExpertAdminOption(a.Skill.SubCategory.CategoryId, a.Skill.SubCategory.Category.NameEn)).Distinct().ToListAsync(ct);
        var subcategories = await all.Select(a => new ExpertAdminOption(a.Skill.SubCategoryId, a.Skill.SubCategory.NameEn)).Distinct().ToListAsync(ct);
        filter.Search = filter.Search?.Trim();
        if (filter.Search?.Length > 150) filter.Search = filter.Search[..150];
        var query = all;
        if (!string.IsNullOrEmpty(filter.Search))
            query = query.Where(a => a.User.FullName.Contains(filter.Search) ||
                (a.User.Email != null && a.User.Email.Contains(filter.Search)) || a.Skill.NameEn.Contains(filter.Search));
        if (filter.SkillId.HasValue) query = query.Where(a => a.SkillId == filter.SkillId);
        if (filter.CategoryId.HasValue) query = query.Where(a => a.Skill.SubCategory.CategoryId == filter.CategoryId);
        if (filter.SubCategoryId.HasValue) query = query.Where(a => a.Skill.SubCategoryId == filter.SubCategoryId);
        if (filter.Status.HasValue) query = query.Where(a => a.Status == filter.Status);

        var pages = Math.Max(1, (int)Math.Ceiling(await query.CountAsync(ct) / (double)PageSize));
        filter.Page = Math.Clamp(filter.Page, 1, pages);
        var ordered = filter.Oldest ? query.OrderBy(a => a.SubmittedAtUtc).ThenBy(a => a.Id) :
            query.OrderByDescending(a => a.SubmittedAtUtc).ThenByDescending(a => a.Id);
        var active = PlusEntitlement.Active(db, clock.GetUtcNow().UtcDateTime);
        var rows = await ordered.Skip((filter.Page - 1) * PageSize).Take(PageSize)
            .Select(a => new ExpertAdminRow(new ExpertApplicationSummary(a.Id, a.SkillId, a.Skill.NameEn,
                a.Skill.SubCategory.Category.NameEn, a.Skill.SubCategory.NameEn, a.Status, a.SubmittedAtUtc,
                db.ExpertApplicationEvents.Where(e => e.ExpertApplicationId == a.Id &&
                    e.Type != ExpertApplicationEventType.Submitted && e.Type != ExpertApplicationEventType.Resubmitted)
                    .Max(e => (DateTime?)e.CreatedAtUtc) ?? a.ReviewedAtUtc, a.CurrentRevisionNumber),
                a.User.FullName, a.User.Email ?? "", active.Any(s => s.UserId == a.UserId))).ToListAsync(ct);
        return new(filter, rows, counts, skills.OrderBy(x => x.Name).ToList(),
            categories.OrderBy(x => x.Name).ToList(), subcategories.OrderBy(x => x.Name).ToList(), pages);
    }

    public async Task<ExpertAdminDetails?> DetailsAsync(int id, int? revision, CancellationToken ct)
    {
        var applicant = await db.ExpertApplications.AsNoTracking().Where(a => a.Id == id)
            .Select(a => new { a.UserId, a.User.FullName, a.User.Email, a.User.Status, a.User.EmailConfirmed, a.User.IsProfileComplete })
            .SingleOrDefaultAsync(ct);
        if (applicant is null) return null;
        var details = await memberQueries.DetailsAsync(applicant.UserId, id, ct);
        if (details is null) return null;
        var selected = details.Revisions.SingleOrDefault(r => r.Number == (revision ?? details.Summary.RevisionNumber));
        if (revision.HasValue && selected is null) return null;
        var events = await db.ExpertApplicationEvents.AsNoTracking().Where(e => e.ExpertApplicationId == id)
            .OrderByDescending(e => e.CreatedAtUtc).ThenByDescending(e => e.Id)
            .Select(e => new ExpertAdminEvent(e.Type, e.CreatedAtUtc,
                db.Users.Where(u => u.Id == e.ActorUserId).Select(u => u.FullName).FirstOrDefault() ?? "Account unavailable",
                db.ExpertApplicationRevisions.Where(r => r.Id == e.RevisionId && r.ExpertApplicationId == id)
                    .Select(r => (int?)r.RevisionNumber).FirstOrDefault(), e.Reason)).ToListAsync(ct);
        return new(details, applicant.FullName, applicant.Email ?? "", applicant.Status, applicant.EmailConfirmed,
            applicant.IsProfileComplete, selected, events);
    }
}
