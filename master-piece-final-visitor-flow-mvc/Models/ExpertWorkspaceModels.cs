namespace SkillsSwap.Models;

public sealed record ExpertWorkspaceSkill(int ApplicationId, string Skill, string Category, string SubCategory,
    ExpertApplicationStatus Status, DateTime? ApprovedAtUtc, bool Eligible, bool VerifiedRevision, bool TeachSkill, bool CatalogueActive);

public sealed record ExpertWorkspaceModel(bool HasPlus, List<ExpertWorkspaceSkill> Skills)
{
    public ExpertAvailabilityPage? Availability { get; init; }

    public int ApprovedCount => Skills.Count(s => s.Status == ExpertApplicationStatus.Approved);
    public int EligibleCount => Skills.Count(s => s.Eligible);
}

public sealed record VerifiedExpertProfile(string SkillSlug, DiscoveryPersonViewModel Person, bool LearnerHasPlus, int ExpertReviewCount = 0, double? ExpertRating = null);
