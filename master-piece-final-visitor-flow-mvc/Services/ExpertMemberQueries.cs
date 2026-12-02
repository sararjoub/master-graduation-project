using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ExpertMemberQueries(ApplicationDbContext db, PlusEntitlement plus, IExpertUploadReadiness readiness,
    ExpertDocumentStorage storage, LocalExpertDocuments? localDocuments = null)
{
    public async Task<bool> CanOpenFormAsync(Guid owner, CancellationToken ct) =>
        await plus.HasAccessAsync(owner, ct) && await TeachSkills(owner).AnyAsync(ct);

    public async Task<ExpertApplicationForm?> FormAsync(Guid owner, int? existingId, ExpertApplicationInput? posted,
        CancellationToken ct)
    {
        var skills = await TeachSkills(owner).OrderBy(s => s.SubCategory.Category.NameEn)
            .ThenBy(s => s.SubCategory.NameEn).ThenBy(s => s.NameEn)
            .Select(s => new { s.Id, Name = s.NameEn, s.SubCategoryId, SubCategory = s.SubCategory.NameEn,
                s.SubCategory.CategoryId, Category = s.SubCategory.Category.NameEn }).ToListAsync(ct);
        var applications = await db.ExpertApplications.AsNoTracking().Where(a => a.UserId == owner)
            .Select(a => new { a.Id, a.SkillId, a.Status, a.RowVersion,
                Experience = a.CurrentRevision != null ? a.CurrentRevision.Experience : a.Experience,
                TeachingApproach = a.CurrentRevision != null ? a.CurrentRevision.TeachingApproach : a.TeachingApproach,
                PortfolioUrl = a.CurrentRevision != null ? a.CurrentRevision.PortfolioUrl : a.PortfolioUrl,
                SampleUrl = a.CurrentRevision != null ? a.CurrentRevision.SampleUrl : a.SampleUrl }).ToListAsync(ct);
        var current = applications.SingleOrDefault(a => a.Id == existingId);
        if (existingId.HasValue && current is null) return null;
        var input = posted ?? (current is null ? new ExpertApplicationInput() : new ExpertApplicationInput
        {
            SkillId = current.SkillId, Experience = current.Experience, TeachingApproach = current.TeachingApproach,
            PortfolioUrl = current.PortfolioUrl, WorkSampleUrl = current.SampleUrl, Version = Convert.ToBase64String(current.RowVersion)
        });
        var bySkill = applications.ToDictionary(a => a.SkillId);
        var options = skills.Select(s => new ExpertSkillOption(s.Id, s.Name, s.CategoryId, s.Category, s.SubCategoryId,
            s.SubCategory, bySkill.GetValueOrDefault(s.Id)?.Id, bySkill.GetValueOrDefault(s.Id)?.Status)).ToList();
        var account = await db.Users.AsNoTracking().Where(u => u.Id == owner)
            .Select(u => new { u.EmailConfirmed, u.IsProfileComplete }).SingleAsync(ct);
        var hasPlus = await plus.HasAccessAsync(owner, ct);
        var hadPlus = !hasPlus && await plus.HasExpiredAccessAsync(owner, ct);
        return new(input, options, hasPlus, readiness.IsAvailable, existingId,
            account.EmailConfirmed, account.IsProfileComplete, localDocuments?.IsAvailable == true) { HadPlus = hadPlus };
    }

    public Task<List<ExpertApplicationSummary>> ListAsync(Guid owner, CancellationToken ct) =>
        Summaries(Applications(owner).OrderByDescending(a => a.SubmittedAtUtc).ThenByDescending(a => a.Id)).ToListAsync(ct);

    private IQueryable<ExpertApplication> Applications(Guid owner) =>
        db.ExpertApplications.AsNoTracking().Where(a => a.UserId == owner);

    private IQueryable<ExpertApplicationSummary> Summaries(IQueryable<ExpertApplication> applications) =>
        applications.Select(a => new ExpertApplicationSummary(a.Id, a.SkillId, a.Skill.NameEn, a.Skill.SubCategory.Category.NameEn,
                a.Skill.SubCategory.NameEn, a.Status, a.SubmittedAtUtc,
                db.ExpertApplicationEvents.Where(e => e.ExpertApplicationId == a.Id &&
                    e.Type != ExpertApplicationEventType.Submitted && e.Type != ExpertApplicationEventType.Resubmitted)
                    .Max(e => (DateTime?)e.CreatedAtUtc) ?? a.ReviewedAtUtc, a.CurrentRevisionNumber));

    public async Task<ExpertApplicationDetails?> DetailsAsync(Guid owner, int id, CancellationToken ct)
    {
        var summary = await Summaries(Applications(owner).Where(a => a.Id == id)).SingleOrDefaultAsync(ct);
        if (summary is null) return null;
        var application = await db.ExpertApplications.AsNoTracking().Where(a => a.Id == id && a.UserId == owner)
            .Select(a => new { a.AdminReason, a.RowVersion, a.Experience, a.TeachingApproach }).SingleAsync(ct);
        var revisions = await db.ExpertApplicationRevisions.AsNoTracking()
            .Where(r => r.ExpertApplicationId == id && r.Application.UserId == owner)
            .OrderByDescending(r => r.RevisionNumber)
            .Select(r => new ExpertRevisionSummary(r.RevisionNumber, r.SubmittedAtUtc, r.Experience, r.TeachingApproach,
                r.PortfolioUrl, r.SampleUrl, db.ExpertApplicationDocuments.Where(d => d.RevisionId == r.Id)
                    .OrderBy(d => d.Type).ThenBy(d => d.Id)
                    .Select(d => new ExpertDocumentSummary(d.Id, d.DisplayFileName, d.Type, d.SizeBytes, d.Status,
                        d.DeletedAtUtc, d.RetainUntilUtc)).ToList())).ToListAsync(ct);
        if (revisions.Count != 0)
        {
            var local = localDocuments?.IsAvailable == true;
            var keys = await db.ExpertApplicationDocuments.AsNoTracking()
                .Where(d => d.Revision.ExpertApplicationId == id && d.Revision.Application.UserId == owner)
                .ToDictionaryAsync(d => d.Id, d => d.StorageKey, ct);
            foreach (var revision in revisions)
                for (var index = 0; index < revision.Documents.Count; index++)
                {
                    var document = revision.Documents[index];
                    if (keys.TryGetValue(document.Id, out var key))
                        revision.Documents[index] = document with
                        {
                            LocalOnly = key.StartsWith(LocalExpertDocuments.KeyPrefix, StringComparison.Ordinal),
                            FileAvailable = document.DeletedAtUtc is null &&
                                LocalExpertDocuments.CanReview(document.Status, key, local) &&
                                storage.IsAvailable(key, document.SizeBytes)
                        };
                }
        }
        var timeline = await db.ExpertApplicationEvents.AsNoTracking().Where(e => e.ExpertApplicationId == id)
            .OrderByDescending(e => e.CreatedAtUtc).ThenByDescending(e => e.Id)
            .Select(e => new ExpertTimelineItem(e.Type, e.CreatedAtUtc, e.Reason)).ToListAsync(ct);
        var feedback = summary.Status is ExpertApplicationStatus.NeedsInformation or ExpertApplicationStatus.Rejected or ExpertApplicationStatus.Revoked
            ? application.AdminReason ?? timeline.FirstOrDefault(e => e.Type.ToString() == summary.Status.ToString())?.Reason : null;
        return new(summary, feedback, Convert.ToBase64String(application.RowVersion), await plus.HasAccessAsync(owner, ct),
            await TeachSkills(owner).AnyAsync(s => s.Id == summary.SkillId, ct), readiness.IsAvailable,
            application.Experience, application.TeachingApproach, revisions, timeline);
    }

    private IQueryable<Skill> TeachSkills(Guid owner) => db.UserSkills.AsNoTracking()
        .Where(s => s.UserId == owner && s.Intent == SkillIntent.Teach && s.Skill.Status == PublicationStatus.Published &&
            s.Skill.SubCategory.IsActive && s.Skill.SubCategory.Category.IsActive).Select(s => s.Skill);
}
