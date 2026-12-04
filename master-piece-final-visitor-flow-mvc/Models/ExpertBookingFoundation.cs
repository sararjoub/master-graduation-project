using System.ComponentModel.DataAnnotations;

namespace SkillsSwap.Models;

public enum ExpertCreditMovementKind { LaunchAdjustment, Deduction, Restoration }
public enum ExpertEarningState { Pending, Earned, Voided }
public enum ExpertAttendanceKind { Access, Joined, Left }
public enum ExpertAttendanceSource { Server, Client, Administrator }
public enum ExpertDisputeDecision { Pending, ExpertFulfilled, ExpertAbsent, TechnicalFailure }

public sealed class ExpertBooking
{
    public long Id { get; init; }
    public long LearningSessionId { get; init; }
    public LearningSession Session { get; init; } = null!;
    public long ApprovalEventId { get; init; }
    public ExpertApplicationEvent ApprovalEvent { get; init; } = null!;
    public Guid LearnerId { get; init; }
    public Guid ConfirmationKey { get; init; }
    public DateTimeOffset ConfirmedAtUtc { get; init; }
    [MaxLength(40)] public string PolicyVersion { get; init; } = "";
    public int SubscriptionId { get; init; }
    public DateTime AllocationStartsAtUtc { get; init; }
    public ExpertCreditAllocation Allocation { get; init; } = null!;
    public byte[] RowVersion { get; init; } = null!;
}

public sealed class ExpertCreditMovement
{
    public long Id { get; init; }
    public long? ExpertBookingId { get; init; }
    public ExpertBooking? Booking { get; init; }
    public int SubscriptionId { get; init; }
    public DateTime AllocationStartsAtUtc { get; init; }
    public ExpertCreditAllocation Allocation { get; init; } = null!;
    public ExpertCreditMovementKind Kind { get; init; }
    public int Quantity { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

public sealed class ExpertEarning
{
    public long ExpertBookingId { get; init; }
    public ExpertBooking Booking { get; init; } = null!;
    public decimal Amount { get; init; }
    [MaxLength(3)] public string Currency { get; init; } = SubscriptionTerms.Currency;
    public ExpertEarningState State { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? SettledAtUtc { get; set; }
    public byte[] RowVersion { get; init; } = null!;
}

public sealed class ExpertAttendanceIndicator
{
    public long ExpertBookingId { get; init; }
    public ExpertBooking Booking { get; init; } = null!;
    public Guid ParticipantId { get; init; }
    public ExpertAttendanceKind Kind { get; init; }
    public ExpertAttendanceSource Source { get; init; }
    public DateTimeOffset ReceivedAtUtc { get; init; }
}

public sealed class ExpertDispute
{
    public long ExpertBookingId { get; init; }
    public ExpertBooking Booking { get; init; } = null!;
    public Guid? LearnerSubmitterId { get; init; }
    public Guid? OpenedByAdministratorId { get; init; }
    public DateTimeOffset SubmittedAtUtc { get; init; }
    [MaxLength(1500)] public string Reason { get; init; } = "";
    public ExpertDisputeDecision Decision { get; set; }
    [MaxLength(1500)] public string? DecisionReason { get; set; }
    public Guid? ReviewedByAdministratorId { get; set; }
    public DateTimeOffset? DecidedAtUtc { get; set; }
    public byte[] RowVersion { get; init; } = null!;
}

public sealed class ExpertBookingOptions
{
    public decimal IncludedCompensation { get; set; } = 2.50m;
}
