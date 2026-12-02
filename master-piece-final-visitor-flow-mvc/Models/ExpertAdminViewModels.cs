using System.ComponentModel.DataAnnotations;

namespace SkillsSwap.Models;

public sealed class ExpertReviewInput
{
    public ExpertApplicationEventType? Decision { get; set; }
    public int? RevisionNumber { get; set; }
    [StringLength(12)] public string? Version { get; set; }
    [StringLength(1500)] public string? Reason { get; set; }
    public bool ConfirmRevocation { get; set; }
}

public sealed class ExpertAdminFilter
{
    public string? Search { get; set; }
    public int? SkillId { get; set; }
    public int? CategoryId { get; set; }
    public int? SubCategoryId { get; set; }
    public ExpertApplicationStatus? Status { get; set; }
    public bool Oldest { get; set; }
    public int Page { get; set; } = 1;
}

public sealed record ExpertAdminOption(int Id, string Name);
public sealed record ExpertAdminRow(ExpertApplicationSummary Summary, string Name, string Email, bool HasPlus);
public sealed record ExpertAdminList(ExpertAdminFilter Filter, List<ExpertAdminRow> Rows,
    Dictionary<ExpertApplicationStatus, int> Counts, List<ExpertAdminOption> Skills,
    List<ExpertAdminOption> Categories, List<ExpertAdminOption> SubCategories, int TotalPages);
public sealed record ExpertAdminEvent(ExpertApplicationEventType Type, DateTime Time, string Actor, int? Revision, string? Reason);
public sealed record ExpertAdminDetails(ExpertApplicationDetails Application, string Name, string Email,
    AccountStatus AccountStatus, bool EmailConfirmed, bool ProfileComplete,
    ExpertRevisionSummary? Selected, List<ExpertAdminEvent> Events);
