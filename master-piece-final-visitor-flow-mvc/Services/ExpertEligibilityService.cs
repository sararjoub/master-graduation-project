using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class ExpertEligibilityService(ApplicationDbContext db, TimeProvider clock, LocalExpertDocuments? localDocuments = null)
{
    // Composable so each discovery/profile query evaluates current entitlement and proof in SQL.
    internal static IQueryable<ExpertApplication> Eligible(ApplicationDbContext db, DateTime now, bool local = false)
    {
        var paid = PlusEntitlement.Active(db, now);
        return Verified(db, local).Where(a =>
            a.User.Status == AccountStatus.Active && a.User.EmailConfirmed && a.User.IsProfileComplete &&
            db.UserRoles.Any(r => r.UserId == a.UserId && db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "MEMBER")) &&
            !db.UserRoles.Any(r => r.UserId == a.UserId && db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "ADMIN")) &&
            paid.Any(s => s.UserId == a.UserId) &&
            a.Skill.Status == PublicationStatus.Published && a.Skill.SubCategory.IsActive && a.Skill.SubCategory.Category.IsActive &&
            db.UserSkills.Any(s => s.UserId == a.UserId && s.SkillId == a.SkillId && s.Intent == SkillIntent.Teach));
    }

    private static IQueryable<ExpertApplication> Verified(ApplicationDbContext db, bool local) =>
        db.ExpertApplications.AsNoTracking().Where(a => a.Status == ExpertApplicationStatus.Approved &&
            a.CurrentRevision != null && a.CurrentRevision.SubmittedByUserId == a.UserId &&
            a.CurrentRevision.Experience.Trim() != "" && a.CurrentRevision.TeachingApproach.Trim() != "" &&
            db.ExpertApplicationEvents.Any(e => e.ExpertApplicationId == a.Id && e.RevisionId == a.CurrentRevision.Id &&
                e.Type == ExpertApplicationEventType.Approved && e.NewStatus == ExpertApplicationStatus.Approved) &&
            !db.ExpertApplicationEvents.Any(e => e.ExpertApplicationId == a.Id && e.RevisionId == a.CurrentRevision.Id &&
                e.Type == ExpertApplicationEventType.Revoked) &&
            db.ExpertApplicationDocuments.Count(d => d.RevisionId == a.CurrentRevision.Id && d.Type == ExpertDocumentType.Cv) == 1 &&
            db.ExpertApplicationDocuments.Count(d => d.RevisionId == a.CurrentRevision.Id && d.Type == ExpertDocumentType.Qualification) >= 1 &&
            db.ExpertApplicationDocuments.Count(d => d.RevisionId == a.CurrentRevision.Id && d.Type == ExpertDocumentType.Qualification) <= 3 &&
            !db.ExpertApplicationDocuments.Any(d => d.RevisionId == a.CurrentRevision.Id &&
                (d.DeletedAtUtc != null || (d.StorageKey.StartsWith(LocalExpertDocuments.KeyPrefix)
                    ? !local || d.Status != ExpertDocumentStatus.ScanUnavailable
                    : d.Status != ExpertDocumentStatus.Clean))));

    public Task<bool> CanProvideAsync(Guid expert, int skillId, CancellationToken ct = default) =>
        Eligible(db, clock.GetUtcNow().UtcDateTime, localDocuments?.IsAvailable == true)
            .AnyAsync(a => a.UserId == expert && a.SkillId == skillId, ct);

    internal Task<long?> CurrentApprovalAsync(Guid expert, int skillId, CancellationToken ct) =>
        Eligible(db, clock.GetUtcNow().UtcDateTime, localDocuments?.IsAvailable == true)
            .Where(a => a.UserId == expert && a.SkillId == skillId)
            .SelectMany(a => db.ExpertApplicationEvents.Where(e => e.ExpertApplicationId == a.Id &&
                e.RevisionId == a.CurrentRevision!.Id && e.Type == ExpertApplicationEventType.Approved &&
                e.NewStatus == ExpertApplicationStatus.Approved))
            .OrderByDescending(e => e.Id).Select(e => (long?)e.Id).FirstOrDefaultAsync(ct);

    public Task<bool> CanProvideAnyAsync(Guid expert, CancellationToken ct) =>
        Eligible(db, clock.GetUtcNow().UtcDateTime, localDocuments?.IsAvailable == true)
            .AnyAsync(a => a.UserId == expert, ct);

    public Task<bool> HasQualificationAsync(Guid member, CancellationToken ct) =>
        db.ExpertApplications.AnyAsync(a => a.UserId == member && a.Status == ExpertApplicationStatus.Approved, ct);

    public async Task<ExpertWorkspaceModel> WorkspaceAsync(Guid member, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var plus = await PlusEntitlement.Active(db, now).AnyAsync(s => s.UserId == member, ct);
        var local = localDocuments?.IsAvailable == true;
        var eligible = Eligible(db, now, local).Where(a => a.UserId == member).Select(a => a.Id);
        var verified = Verified(db, local).Where(a => a.UserId == member).Select(a => a.Id);
        var items = await db.ExpertApplications.AsNoTracking().Where(a => a.UserId == member &&
                (a.Status == ExpertApplicationStatus.Approved || a.Status == ExpertApplicationStatus.Revoked))
            .OrderBy(a => a.Status).ThenBy(a => a.Skill.NameEn)
            .Select(a => new ExpertWorkspaceSkill(a.Id, a.Skill.NameEn, a.Skill.SubCategory.Category.NameEn,
                a.Skill.SubCategory.NameEn, a.Status,
                db.ExpertApplicationEvents.Where(e => e.ExpertApplicationId == a.Id && e.Type == ExpertApplicationEventType.Approved)
                    .Max(e => (DateTime?)e.CreatedAtUtc) ?? (a.Status == ExpertApplicationStatus.Approved ? a.ReviewedAtUtc : null),
                eligible.Contains(a.Id), verified.Contains(a.Id),
                db.UserSkills.Any(s => s.UserId == a.UserId && s.SkillId == a.SkillId && s.Intent == SkillIntent.Teach),
                a.Skill.Status == PublicationStatus.Published && a.Skill.SubCategory.IsActive && a.Skill.SubCategory.Category.IsActive))
            .ToListAsync(ct);
        return new ExpertWorkspaceModel(plus, items);
    }
}
