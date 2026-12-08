using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed partial class SkillDiscoveryService
{
    public async Task<GeneralDiscoveryPage> BrowseAsync(Guid viewer, SkillDiscoveryQuery filter, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var hasPlus = await PlusEntitlement.Active(db, now).AnyAsync(s => s.UserId == viewer, ct);
        var available = db.Skills.AsNoTracking().Where(s => s.Status == PublicationStatus.Published &&
            s.SubCategory.IsActive && s.SubCategory.Category.IsActive && (hasPlus || s.AccessTier == AccessTier.Free));
        var categories = await available.Select(s => new DiscoveryFilterOption(s.SubCategory.CategoryId, s.SubCategory.Category.NameEn, s.SubCategory.Category.NameAr))
            .Distinct().ToListAsync(ct);
        var categorySkills = filter.CategoryId.HasValue ? available.Where(s => s.SubCategory.CategoryId == filter.CategoryId) : available;
        var options = await categorySkills.OrderBy(s => s.NameEn).Select(s => new DiscoveryFilterOption(s.Id, s.NameEn, s.NameAr)).ToListAsync(ct);
        var filtered = filter.SkillId.HasValue ? categorySkills.Where(s => s.Id == filter.SkillId) : categorySkills;
        var members = db.UserRoles.Where(r => db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "MEMBER")).Select(r => r.UserId);
        var administrators = db.UserRoles.Where(r => db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "ADMIN")).Select(r => r.UserId);
        var teaching = db.UserSkills.AsNoTracking().Where(t => t.Intent == SkillIntent.Teach && t.UserId != viewer &&
            filtered.Any(s => s.Id == t.SkillId) && members.Contains(t.UserId) && !administrators.Contains(t.UserId) &&
            t.User.Status == AccountStatus.Active && t.User.EmailConfirmed && t.User.IsProfileComplete);
        if (filter.Level.HasValue) teaching = teaching.Where(t => t.Level == filter.Level);
        var search = filter.Search?.Trim();
        if (search is { Length: > 150 }) search = search[..150];
        filter.Search = search;
        if (!string.IsNullOrWhiteSpace(search))
            teaching = teaching.Where(t => t.User.FullName.Contains(search) || t.Skill.NameEn.Contains(search) || t.Skill.NameAr.Contains(search));
        var eligible = ExpertEligibilityService.Eligible(db, now, localDocuments?.IsAvailable == true);
        var verified = teaching.Where(t => eligible.Any(a => a.UserId == t.UserId && a.SkillId == t.SkillId));
        var partners = await SectionAsync(teaching, filter.Page, false);
        var experts = await SectionAsync(verified, filter.ExpertPage, true);
        return new(filter, categories.OrderBy(c => c.Name).ToList(), options, partners, experts);

        async Task<DiscoverySection> SectionAsync(IQueryable<UserSkill> rows, int page, bool expert)
        {
            var grouped = rows.GroupBy(t => new { t.UserId, t.User.FullName, t.User.ProfileImageUrl, t.User.Bio })
                .Select(g => new { g.Key, Added = g.Max(t => t.AddedAtUtc) });
            var reviews = db.Reviews.AsNoTracking().ValidPeerReviews()
                .Where(r => rows.Any(t => t.UserId == r.ReviewedUserId && t.SkillId == r.LearningSession.LearningRequest.SkillId));
            var ranked = grouped.Select(g => new
            {
                g.Key, g.Added,
                Rating = reviews.Where(r => r.ReviewedUserId == g.Key.UserId).Select(r => (double?)r.Rating).Average(),
                Reviews = reviews.Count(r => r.ReviewedUserId == g.Key.UserId)
            });
            var count = await grouped.CountAsync(ct);
            var pages = Math.Max(1, (int)Math.Ceiling(count / (double)PageSize));
            page = Math.Clamp(page, 1, pages);
            var ordered = filter.Sort switch
            {
                DiscoverySort.Rating => ranked.OrderByDescending(r => r.Rating).ThenBy(r => r.Key.FullName),
                DiscoverySort.Name => ranked.OrderBy(r => r.Key.FullName),
                _ => ranked.OrderByDescending(r => r.Added).ThenBy(r => r.Key.FullName)
            };
            var people = await ordered.ThenBy(r => r.Key.UserId).Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);
            var ids = people.Select(p => p.Key.UserId).ToArray();
            var skills = await rows.Where(t => ids.Contains(t.UserId)).OrderBy(t => t.Skill.NameEn)
                .Select(t => new { t.UserId, Skill = new DiscoveryTeachingSkill(t.SkillId, t.Skill.NameEn, t.Skill.Slug, t.Level, t.Skill.NameAr) })
                .ToListAsync(ct);
            var skillsByUser = skills.ToLookup(t => t.UserId, t => t.Skill);
            return new(count, page, pages, people.Select(p => new DiscoveryPersonViewModel
            {
                UserId = p.Key.UserId, DisplayName = p.Key.FullName, Biography = p.Key.Bio, IsVerifiedExpert = expert,
                ProfileImageUrl = SafePublicImageUrl(p.Key.ProfileImageUrl), Initials = NameFormatting.Initials(p.Key.FullName),
                Rating = p.Rating, ReviewCount = p.Reviews, TeachingSkills = skillsByUser[p.Key.UserId].ToArray()
            }).ToList());
        }
    }
}
