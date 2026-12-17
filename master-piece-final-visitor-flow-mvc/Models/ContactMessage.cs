namespace SkillsSwap.Models;

public enum ContactCategory { GeneralInquiry = 1, Feedback, Suggestion, TechnicalIssue, ReportProblem, Membership, Other }
public enum ContactStatus { New = 0, InProgress = 1, Resolved = 2, Read = 3, Archived = 4 }

public sealed class ContactMessage
{
    public Guid Id { get; set; }
    public Guid? UserId { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public bool IsMemberSubmission { get; set; }
    public ContactCategory Category { get; set; }
    public string Subject { get; set; } = "";
    public string Message { get; set; } = "";
    public ContactStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ReadAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public string? InternalAdminNotes { get; set; }
    public byte[] Version { get; set; } = [];
}
