using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;

namespace SkillsSwap.Services;

public sealed class ExpertApplicationRules(ApplicationDbContext db, PlusEntitlement plus, IAuthorizationService authorization)
{
    public async Task<bool> CanSubmitAsync(ClaimsPrincipal actor, int skillId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(actor.FindFirstValue(ClaimTypes.NameIdentifier), out var member) ||
            !(await authorization.AuthorizeAsync(actor, SecurityPolicies.CompleteProfile)).Succeeded ||
            !await plus.HasAccessAsync(member, ct))
            return false;

        return await db.UserSkills.AnyAsync(x => x.UserId == member && x.SkillId == skillId && x.Intent == SkillIntent.Teach &&
            x.Skill.Status == PublicationStatus.Published && x.Skill.SubCategory.IsActive && x.Skill.SubCategory.Category.IsActive, ct);
    }

    public static bool ValidSubmission(string? experience, string? teachingApproach, string? portfolio, string? sample) =>
        !string.IsNullOrWhiteSpace(experience) && experience.Length <= 3000 &&
        !string.IsNullOrWhiteSpace(teachingApproach) && teachingApproach.Length <= 2000 &&
        ValidLink(portfolio) && ValidLink(sample);

    private static bool ValidLink(string? link) => string.IsNullOrWhiteSpace(link) ||
        link.Length <= 500 && Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);

    public static bool CanTransition(ExpertApplicationStatus? current, ExpertApplicationEventType action, string? reason) =>
        action switch
        {
            ExpertApplicationEventType.Submitted => current is null,
            ExpertApplicationEventType.Resubmitted => current is ExpertApplicationStatus.NeedsInformation or
                ExpertApplicationStatus.Rejected or ExpertApplicationStatus.Withdrawn or ExpertApplicationStatus.Revoked,
            ExpertApplicationEventType.Approved => current == ExpertApplicationStatus.UnderReview,
            ExpertApplicationEventType.Rejected or ExpertApplicationEventType.NeedsInformation =>
                current == ExpertApplicationStatus.UnderReview && ValidReason(reason),
            ExpertApplicationEventType.Withdrawn => current is ExpertApplicationStatus.UnderReview or ExpertApplicationStatus.NeedsInformation,
            ExpertApplicationEventType.Revoked => current == ExpertApplicationStatus.Approved && ValidReason(reason),
            _ => false
        };

    public static bool RequiresReason(ExpertApplicationEventType action) => action is ExpertApplicationEventType.Rejected or
        ExpertApplicationEventType.NeedsInformation or ExpertApplicationEventType.Revoked;

    public static bool ValidReason(string? reason) => reason?.Trim().Length is >= 10 and <= 1500;
}
