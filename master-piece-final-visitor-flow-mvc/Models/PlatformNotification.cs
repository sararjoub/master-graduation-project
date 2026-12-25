namespace SkillsSwap.Models;

public enum NotificationAudience { Member = 1, Admin = 2 }

public enum NotificationKind
{
    RequestReceived = 1, RequestAccepted, RequestDeclined, RequestCancelled, RelationshipEnded,
    SessionRequested, SessionScheduled, SessionRescheduled, SessionCancelled, SessionReminder, MeetingReady,
    SessionCompleted, ReviewReady, ReviewReceived, ExpertBookingConfirmed, ExpertBookingCancelled,
    ExpertBookingCompleted, ExpertReviewReady, ExpertSessionReminder,
    ExpertSubmitted, ExpertApproved, ExpertRejected, ExpertNeedsInformation, ExpertWithdrawn, ExpertRevoked,
    PlusActivated, PlusRenewed, PlusExpiring, PlusExpired, PlusCancelled, PaymentFailed,
    RegistrationCompleted, ExpertReviewPending, ContactReceived, AdminPlusPayment, AdminPaymentIssue,
    ExpertDisputeOpened, ExpertDisputeResolved, AccountReinstated, ExpertReviewReceived
}

public sealed class PlatformNotification
{
    public long Id { get; init; }
    public Guid RecipientId { get; init; }
    public NotificationAudience Audience { get; init; }
    public NotificationKind Kind { get; init; }
    public required string EventKey { get; init; }
    public long? RelatedId { get; init; }
    public Guid? RelatedGuid { get; init; }
    public int? SkillId { get; init; }
    public DateTimeOffset? OccursAtUtc { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? ReadAtUtc { get; set; }
}

// Kept off until the additive schema has been deployed.
public sealed class NotificationSettings(bool enabled)
{
    public bool Enabled { get; private set; } = enabled;
    internal void DisableUntilRestart() => Enabled = false;
}

