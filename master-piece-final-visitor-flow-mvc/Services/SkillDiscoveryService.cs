using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed partial class SkillDiscoveryService(ApplicationDbContext db, TimeProvider? clock = null, LocalExpertDocuments? localDocuments = null)
{
    public const int PageSize = 8;

    public async Task<SkillDiscoveryViewModel?> DiscoverAsync(
        string skillSlug, Guid currentUserId, SkillDiscoveryQuery query, CancellationToken cancellationToken = default)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var activePlus = PlusEntitlement.Active(db, now);
        var skill = await db.Skills.AsNoTracking()
            .Where(x => x.Slug == skillSlug && x.Status == PublicationStatus.Published &&
                        x.SubCategory.IsActive && x.SubCategory.Category.IsActive &&
                        (x.AccessTier == AccessTier.Free || activePlus.Any(s => s.UserId == currentUserId)))
            .Select(x => new
            {
                x.Id, Name = x.NameEn, x.NameAr, x.Slug, x.AccessTier,
                CategoryName = x.SubCategory.Category.NameEn, CategoryNameAr = x.SubCategory.Category.NameAr,
                CategorySlug = x.SubCategory.Category.Slug,
                SubCategoryName = x.SubCategory.NameEn, SubCategoryNameAr = x.SubCategory.NameAr,
                SubCategorySlug = x.SubCategory.Slug
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (skill is null) return null;

        var memberRoleId = await db.Roles.AsNoTracking()
            .Where(x => x.NormalizedName == "MEMBER").Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (!memberRoleId.HasValue)
            return CreateEmpty(skill.Id, skill.Name, skill.Slug, skill.CategoryName, skill.CategorySlug,
                skill.SubCategoryName, skill.SubCategorySlug, skill.AccessTier, query);

        var eligibleMemberIds = db.UserRoles.AsNoTracking()
            .Where(x => x.RoleId == memberRoleId.Value).Select(x => x.UserId);
        var adminRoleIds = db.Roles.AsNoTracking().Where(x => x.NormalizedName == "ADMIN").Select(x => x.Id);
        var administrativeUserIds = db.UserRoles.AsNoTracking()
            .Where(x => adminRoleIds.Contains(x.RoleId)).Select(x => x.UserId);

        var basePartners = db.UserSkills.AsNoTracking().Where(x =>
            x.SkillId == skill.Id && x.Intent == SkillIntent.Teach && x.UserId != currentUserId &&
            eligibleMemberIds.Contains(x.UserId) && !administrativeUserIds.Contains(x.UserId) &&
            x.User.Status == AccountStatus.Active &&
            x.User.EmailConfirmed && x.User.IsProfileComplete);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            basePartners = basePartners.Where(x => x.User.FullName.Contains(search));
        }
        if (query.Level.HasValue)
            basePartners = basePartners.Where(x => x.Level == query.Level.Value);

        var validReviews = db.Reviews.AsNoTracking().ValidPeerReviews();
        var completedSessions = db.LearningSessions.AsNoTracking().PeerCompletions();
        var partnerRows = basePartners.Select(x => new DiscoveryPersonViewModel
        {
            UserId = x.UserId,
            SkillId = x.SkillId,
            PendingPeerRequestId = db.LearningRequests.Where(r => r.LearnerId == currentUserId &&
                r.TeacherId == x.UserId && r.SkillId == x.SkillId && !r.IsExpertBooking &&
                r.EndedAtUtc == null && r.Status == RequestStatus.Pending).Select(r => (long?)r.Id).FirstOrDefault(),
            AcceptedRelationshipId = db.LearningRequests.Where(r => r.LearnerId == currentUserId &&
                r.TeacherId == x.UserId && r.SkillId == x.SkillId && !r.IsExpertBooking &&
                r.EndedAtUtc == null && r.Status == RequestStatus.Accepted).Select(r => (long?)r.Id).FirstOrDefault(),
            DisplayName = x.User.FullName,
            ProfileImageUrl = x.User.ProfileImageUrl,
            Biography = x.User.Bio,
            SkillName = x.Skill.NameEn, SkillNameAr = x.Skill.NameAr,
            TeachingLevel = x.Level,
            Experience = x.Experience,
            AddedAtUtc = x.AddedAtUtc,
            ReviewCount = validReviews.Count(r => r.ReviewedUserId == x.UserId &&
                r.LearningSession.LearningRequest.SkillId == skill.Id),
            Rating = validReviews.Where(r => r.ReviewedUserId == x.UserId &&
                    r.LearningSession.LearningRequest.SkillId == skill.Id)
                .Select(r => (double?)r.Rating).Average(),
            CompletedTeachingSessions = completedSessions.Count(s => s.LearningRequest.TeacherId == x.UserId &&
                s.LearningRequest.SkillId == skill.Id)
        });

        partnerRows = query.Sort switch
        {
            DiscoverySort.Name => partnerRows.OrderBy(x => x.DisplayName).ThenBy(x => x.UserId),
            DiscoverySort.Rating => partnerRows.OrderByDescending(x => x.Rating.HasValue)
                .ThenByDescending(x => x.Rating).ThenBy(x => x.DisplayName),
            _ => partnerRows.OrderByDescending(x => x.AddedAtUtc).ThenBy(x => x.DisplayName)
        };

        var partnerCount = await partnerRows.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(partnerCount / (double)PageSize));
        var page = Math.Clamp(query.Page, 1, totalPages);
        var partners = await partnerRows.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(cancellationToken);
        foreach (var partner in partners)
        {
            partner.Initials = NameFormatting.Initials(partner.DisplayName);
            partner.ProfileImageUrl = SafePublicImageUrl(partner.ProfileImageUrl);
        }

        var approvedExpertIds = ExpertEligibilityService.Eligible(db, now, localDocuments?.IsAvailable == true).Where(x => x.SkillId == skill.Id)
            .Select(x => x.UserId);
        var expertRows = basePartners.Where(x => approvedExpertIds.Contains(x.UserId))
            .Select(x => new DiscoveryPersonViewModel
            {
                UserId = x.UserId,
                SkillId = x.SkillId,
                DisplayName = x.User.FullName,
                ProfileImageUrl = x.User.ProfileImageUrl,
                Biography = x.User.Bio,
                SkillName = x.Skill.NameEn, SkillNameAr = x.Skill.NameAr,
                TeachingLevel = x.Level,
                Experience = x.Experience,
                ReviewCount = validReviews.Count(r => r.ReviewedUserId == x.UserId &&
                    r.LearningSession.LearningRequest.SkillId == skill.Id),
                Rating = validReviews.Where(r => r.ReviewedUserId == x.UserId &&
                        r.LearningSession.LearningRequest.SkillId == skill.Id)
                    .Select(r => (double?)r.Rating).Average(),
                CompletedTeachingSessions = completedSessions.Count(s => s.LearningRequest.TeacherId == x.UserId &&
                    s.LearningRequest.SkillId == skill.Id),
                IsVerifiedExpert = true
            });
        var expertCount = await expertRows.CountAsync(cancellationToken);
        var experts = await expertRows.OrderByDescending(x => x.Rating.HasValue).ThenByDescending(x => x.Rating)
            .ThenBy(x => x.DisplayName).ThenBy(x => x.UserId).Take(PageSize).ToListAsync(cancellationToken);
        foreach (var expert in experts)
        {
            expert.Initials = NameFormatting.Initials(expert.DisplayName);
            expert.ProfileImageUrl = SafePublicImageUrl(expert.ProfileImageUrl);
        }

        var related = await db.Skills.AsNoTracking()
            .Where(x => x.Id != skill.Id && x.Status == PublicationStatus.Published &&
                        x.SubCategory.Slug == skill.SubCategorySlug && x.SubCategory.IsActive &&
                        x.SubCategory.Category.IsActive)
            .OrderBy(x => x.NameEn).Take(4)
            .Select(x => new RelatedSkillViewModel(x.NameEn, x.Slug, x.NameAr)).ToListAsync(cancellationToken);

        return new SkillDiscoveryViewModel
        {
            SkillId = skill.Id, SkillName = skill.Name, SkillNameAr = skill.NameAr,
            CategoryNameAr = skill.CategoryNameAr, SubCategoryNameAr = skill.SubCategoryNameAr, SkillSlug = skill.Slug, AccessTier = skill.AccessTier,
            CategoryName = skill.CategoryName, CategorySlug = skill.CategorySlug,
            SubCategoryName = skill.SubCategoryName, SubCategorySlug = skill.SubCategorySlug,
            Search = query.Search?.Trim(), Level = query.Level, Sort = query.Sort,
            Partners = partners, Experts = experts, PartnerCount = partnerCount, ExpertCount = expertCount,
            RelatedSkills = related, Page = page, TotalPages = totalPages
        };
    }

    public async Task<VerifiedExpertProfile?> ExpertProfileAsync(Guid viewer, Guid expert, int skillId, CancellationToken ct)
    {
        if (viewer == expert) return null;
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var learnerPlus = await PlusEntitlement.Active(db, now).AnyAsync(s => s.UserId == viewer, ct);
        var eligible = ExpertEligibilityService.Eligible(db, now, localDocuments?.IsAvailable == true);
        var result = await db.UserSkills.AsNoTracking()
            .Where(s => s.SkillId == skillId && s.UserId == expert && s.Intent == SkillIntent.Teach &&
                (s.Skill.AccessTier == AccessTier.Free || learnerPlus) &&
                eligible.Any(a => a.SkillId == s.SkillId && a.UserId == s.UserId))
            .Select(s => new VerifiedExpertProfile(s.Skill.Slug, new DiscoveryPersonViewModel
            {
                UserId = s.UserId, SkillId = s.SkillId, SkillName = s.Skill.NameEn,
                DisplayName = s.User.FullName, ProfileImageUrl = s.User.ProfileImageUrl,
                Biography = s.User.Bio, Experience = s.Experience, TeachingLevel = s.Level, IsVerifiedExpert = true
            }, learnerPlus)).SingleOrDefaultAsync(ct);
        if (result is null) return null;
        result.Person.Initials = NameFormatting.Initials(result.Person.DisplayName);
        result.Person.ProfileImageUrl = SafePublicImageUrl(result.Person.ProfileImageUrl);
        var ratings = await db.Set<ExpertBooking>().AsNoTracking()
            .Where(b => b.Session.LearningRequest.TeacherId == expert && b.Session.LearningRequest.SkillId == skillId &&
                b.Session.Status == SessionStatus.Completed && b.Session.CompletedAtUtc != null)
            .Join(db.Reviews, b => b.LearningSessionId, r => r.LearningSessionId, (b, r) => r)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Average = g.Average(r => (double)r.Rating) })
            .SingleOrDefaultAsync(ct);
        return ratings is null ? result : result with { ExpertReviewCount = ratings.Count, ExpertRating = ratings.Average };
    }

    private static SkillDiscoveryViewModel CreateEmpty(int id, string name, string slug, string category,
        string categorySlug, string subCategory, string subCategorySlug, AccessTier accessTier, SkillDiscoveryQuery query) => new()
    {
        SkillId = id, SkillName = name, SkillSlug = slug, CategoryName = category, AccessTier = accessTier,
        CategorySlug = categorySlug, SubCategoryName = subCategory, SubCategorySlug = subCategorySlug,
        Search = query.Search, Level = query.Level, Sort = query.Sort, Page = 1, TotalPages = 1
    };

    internal static string? SafePublicImageUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.StartsWith('/') && !value.StartsWith("//")) return value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.AbsoluteUri
            : null;
    }
}
