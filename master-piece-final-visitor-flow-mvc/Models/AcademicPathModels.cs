using System.ComponentModel.DataAnnotations;

namespace SkillsSwap.Models;

public sealed class AcademicPathInput
{
    [Range(1, int.MaxValue)] public int CategoryId { get; set; }
    [Range(1, int.MaxValue)] public int? SubCategoryId { get; set; }
    [Required] public SkillLevel? Level { get; set; }
    [Required, Range(1, 40)] public int? WeeklyHours { get; set; }
    [StringLength(240)] public string? Goal { get; set; }
    [MaxLength(12)] public int[] KnownSkillIds { get; set; } = [];
}

public sealed class AcademicPathGeneration
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
    public string? Payload { get; set; }
}

public sealed class AcademicPathOptions
{
    public bool Enabled { get; set; }
    public bool AcceptanceEnabled { get; set; }
    public int DailyLimit { get; set; } = 5;
    public int TimeoutSeconds { get; set; } = 90;
}

public sealed record AcademicOption(int Id, string Name, int CategoryId = 0, string? Slug = null);
public sealed record AcademicSetup(AcademicPathInput Input, bool Enabled, string Lang,
    IReadOnlyList<AcademicOption> Categories, IReadOnlyList<AcademicOption> SubCategories,
    IReadOnlyList<AcademicOption> KnownSkills, string? Error = null);
public sealed record AcademicCandidate(int Id, string Name, string Description, SkillLevel Level, AccessTier Tier,
    int Teachers, int Experts, string? CanonicalName = null);
public sealed record AcademicStage(int SkillId, string Outcome);
public sealed record AcademicModelResult(string Title, List<AcademicStage> Stages, bool UnsupportedGoal = false);
public sealed record AcademicPreviewData(AcademicPathInput Input, string Lang, AcademicModelResult Path, bool SkillBoundOutcomes = false);
public sealed record AcademicPreviewStage(int SkillId, string Name, string Slug, AccessTier Tier, int Teachers, int Experts, string Outcome,
    string? Readiness = null);
public sealed record AcademicPreviewPage(Guid Id, AcademicPreviewData Data, IReadOnlyList<AcademicPreviewStage> Stages,
    bool CanAccept = false, long? ActivePathId = null, long? AcceptedPathId = null);
public sealed record AcademicSavedPathSummary(long Id, string Title, DateTime CreatedAtUtc, DateTime? ArchivedAtUtc,
    CareerPathStatus Status = CareerPathStatus.Active, DateTime? CompletedAtUtc = null);
public sealed record AcademicSavedStage(long Id, int Order, string Title, string Outcome, AccessTier Tier, string? SkillSlug,
    AccessTier CurrentTier, ProgressStatus Status, DateTime? CompletedAtUtc)
{
    public bool CanStart => Status is ProgressStatus.Available or ProgressStatus.InProgress;
}
public sealed record AcademicSavedPath(AcademicSavedPathSummary Summary, CareerPathStatus Status,
    string Level, int WeeklyHours, IReadOnlyList<AcademicSavedStage> Stages, string Goal, string? CataloguePreferencesJson)
{
    public int CompletedCount => Stages.Count(s => s.Status == ProgressStatus.Completed);
    public int Percentage => PercentageFor(CompletedCount);
    public int PercentageFor(int count) => Stages.Count == 0 ? 0 : (int)Math.Round(100d * count / Stages.Count);
}
public sealed record AcademicPathHistory(AcademicSavedPath? Path, IReadOnlyList<AcademicSavedPathSummary> Archived, long? Next);
public sealed record AcademicTimeline(AcademicSavedPath? Path, bool CanGenerate, bool CanViewArchive, bool HasPlus = false,
    string? Category = null, string? SubCategory = null, IReadOnlyList<string>? KnownSkills = null);
