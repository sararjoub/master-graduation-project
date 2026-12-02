using System.ComponentModel.DataAnnotations;

namespace SkillsSwap.Models;

public enum ExpertDocumentType { Cv, Qualification }
public enum ExpertDocumentStatus { Pending, Clean, Rejected, ScanUnavailable }
public enum ExpertApplicationEventType { Submitted, Resubmitted, NeedsInformation, Approved, Rejected, Withdrawn, Revoked }

public sealed class ExpertApplicationRevision
{
    public long Id { get; init; }
    public int ExpertApplicationId { get; init; }
    public ExpertApplication Application { get; init; } = null!;
    public int RevisionNumber { get; init; }
    [MaxLength(3000)] public required string Experience { get; init; }
    [MaxLength(2000)] public required string TeachingApproach { get; init; }
    [MaxLength(500)] public string? PortfolioUrl { get; init; }
    [MaxLength(500)] public string? SampleUrl { get; init; }
    public Guid SubmittedByUserId { get; init; }
    public DateTime SubmittedAtUtc { get; init; }
}

public sealed class ExpertApplicationDocument
{
    public Guid Id { get; init; }
    public long RevisionId { get; set; }
    public ExpertApplicationRevision Revision { get; init; } = null!;
    public ExpertDocumentType Type { get; init; }
    [MaxLength(64)] public required string StorageKey { get; init; }
    [MaxLength(180)] public required string DisplayFileName { get; init; }
    public long SizeBytes { get; init; }
    [MaxLength(64)] public string ContentType { get; init; } = "application/pdf";
    public ExpertDocumentStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? RetainUntilUtc { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
}

public sealed class ExpertApplicationEvent
{
    public long Id { get; init; }
    public int ExpertApplicationId { get; init; }
    public long? RevisionId { get; init; }
    public ExpertApplicationEventType Type { get; init; }
    public ExpertApplicationStatus? PreviousStatus { get; init; }
    public ExpertApplicationStatus NewStatus { get; init; }
    public Guid ActorUserId { get; init; }
    [MaxLength(1500)] public string? Reason { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}
