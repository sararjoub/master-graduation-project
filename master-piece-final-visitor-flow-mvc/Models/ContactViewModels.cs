namespace SkillsSwap.Models;

public sealed class ContactSubmissionViewModel
{
    public Guid SubmissionId { get; set; }
    public string? FullName { get; set; }
    public string? Email { get; set; }
    public ContactCategory? Category { get; set; }
    public string? Subject { get; set; }
    public string? Message { get; set; }
    public string? Website { get; set; }
}

public sealed class ContactMessageFilters
{
    public string? Search { get; set; }
    public ContactCategory? Category { get; set; }
    public ContactStatus? Status { get; set; }
    public DateOnly? Date { get; set; }
    public bool Oldest { get; set; }
    public int Page { get; set; } = 1;
}

public sealed record ContactCounts(int Total, int Unread, int InProgress, int Resolved);
public sealed record ContactMessageRow(Guid Id, string FullName, string Email, bool IsMemberSubmission,
    ContactCategory Category, string Subject, DateTime CreatedAtUtc, ContactStatus Status, bool IsUnread);
public sealed record ContactInbox(ContactMessageFilters Filters, ContactCounts Counts, IReadOnlyList<ContactMessageRow> Rows, AdminPage Page);
public sealed record ContactMessageDetails(ContactMessageRow Summary, string Message, string? InternalAdminNotes,
    DateTime? ReadAtUtc, DateTime? UpdatedAtUtc, DateTime? ResolvedAtUtc, string Version);

public sealed class ContactMessageUpdate
{
    public ContactStatus? Status { get; set; }
    public string? Notes { get; set; }
    public string? Version { get; set; }
}

public static class ContactDisplay
{
    public static string Category(ContactCategory category, bool ar) => category switch
    {
        ContactCategory.GeneralInquiry => ar ? "استفسار عام" : "General Inquiry",
        ContactCategory.Feedback => ar ? "ملاحظات" : "Feedback",
        ContactCategory.Suggestion => ar ? "اقتراح" : "Suggestion",
        ContactCategory.TechnicalIssue => ar ? "مشكلة تقنية" : "Technical Issue",
        ContactCategory.ReportProblem => ar ? "الإبلاغ عن مشكلة" : "Report a Problem",
        ContactCategory.Membership => ar ? "العضوية وبلس" : "Membership & Plus",
        _ => ar ? "أخرى" : "Other"
    };

    public static string Status(ContactStatus status, bool ar) => status switch
    {
        ContactStatus.New => ar ? "جديدة" : "New",
        ContactStatus.InProgress => ar ? "قيد المتابعة" : "In Progress",
        ContactStatus.Resolved => ar ? "تم الحل" : "Resolved",
        ContactStatus.Read => ar ? "مقروءة" : "Read",
        ContactStatus.Archived => ar ? "مؤرشفة" : "Archived",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}
