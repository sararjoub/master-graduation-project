using System.ComponentModel.DataAnnotations;

namespace SkillsSwap.Models;

public sealed class ExpertApplicationInput
{
    [Range(1, int.MaxValue)] public int SkillId { get; set; }
    [Required, StringLength(3000)] public string? Experience { get; set; }
    [Required, StringLength(2000)] public string? TeachingApproach { get; set; }
    [StringLength(500)] public string? PortfolioUrl { get; set; }
    [StringLength(500)] public string? WorkSampleUrl { get; set; }
    [StringLength(12)] public string? Version { get; set; }
}

public sealed record ExpertSkillOption(int Id, string Name, int CategoryId, string Category, int SubCategoryId,
    string SubCategory, int? ApplicationId, ExpertApplicationStatus? Status);
public sealed record ExpertApplicationForm(ExpertApplicationInput Input, IReadOnlyList<ExpertSkillOption> Skills,
    bool HasPlus, bool DocumentsAvailable, int? RevisionOf, bool EmailConfirmed, bool ProfileComplete, bool TrustedLocal = false)
{
    public bool HadPlus { get; init; }
}
public sealed record ExpertApplicationSummary(int Id, int SkillId, string Skill, string Category, string SubCategory,
    ExpertApplicationStatus Status, DateTime SubmittedAtUtc, DateTime? LatestDecisionAtUtc, int? RevisionNumber);
public sealed record ExpertRevisionSummary(int Number, DateTime Timestamp, string Experience, string TeachingApproach,
    string? PortfolioUrl, string? WorkSampleUrl, List<ExpertDocumentSummary> Documents);
public sealed record ExpertDocumentSummary(Guid Id, string Name, ExpertDocumentType Type, long SizeBytes,
    ExpertDocumentStatus Status, DateTime? DeletedAtUtc, DateTime? RetainUntilUtc)
{
    public bool FileAvailable { get; init; }
    public bool LocalOnly { get; init; }
}
public sealed record ExpertTimelineItem(ExpertApplicationEventType Type, DateTime Timestamp, string? Reason);
public sealed record ExpertApplicationDetails(ExpertApplicationSummary Summary, string? Feedback, string Version,
    bool HasPlus, bool HasEligibleSkill, bool DocumentsAvailable, string Experience, string TeachingApproach,
    List<ExpertRevisionSummary> Revisions, List<ExpertTimelineItem> Timeline);
