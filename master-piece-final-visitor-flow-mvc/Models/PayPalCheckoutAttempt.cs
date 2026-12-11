namespace SkillsSwap.Models;

public enum PayPalCheckoutState { AwaitingApproval, CaptureAuthorized, ManualReview, Resolved }
public enum PayPalEvidence { None, Pending, Completed, Declined, Unverified }

public sealed class PayPalCheckoutAttempt
{
    public long PaymentId { get; set; }
    public Payment Payment { get; set; } = null!;
    public Guid UserId { get; set; }
    public string? OrderId { get; set; }
    public string? CaptureId { get; set; }
    public string? ApprovalUrl { get; set; }
    public Guid CreateRequestId { get; set; } = Guid.NewGuid();
    public Guid CaptureRequestId { get; set; } = Guid.NewGuid();
    public PayPalCheckoutState State { get; set; }
    public PayPalEvidence Evidence { get; set; }
    public DateTime? CaptureAuthorizedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
}

