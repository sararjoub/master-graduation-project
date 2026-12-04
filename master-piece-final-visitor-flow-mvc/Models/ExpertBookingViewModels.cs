namespace SkillsSwap.Models;

public sealed class ExpertBookingInput
{
    public Guid ExpertId { get; set; }
    public int SkillId { get; set; }
    public DateTimeOffset? Start { get; set; }
    public Guid ConfirmationKey { get; set; }
    public bool AcceptPolicy { get; set; }
    public bool DemoImmediate { get; set; }
}

public sealed record ExpertBookingPage(Guid ExpertId, int SkillId, string Expert, string Skill, bool HasPlus,
    int Remaining, IReadOnlyList<ExpertBookingSlot> Slots, ExpertBookingSlot? Selected, Guid ConfirmationKey, bool CanBookDemo = false);

public sealed record ExpertSessionDisplay(long BookingId, string Skill, string Expert, string Learner,
    DateTimeOffset StartsAt, int DurationMinutes, SessionStatus Status, long SessionId, bool IsExpert, bool HasRoom, bool Reviewed, ExpertDisputeDecision? DisputeDecision, bool IsDemo = false, bool DemoEndedEarly = false, bool DemoSettled = false, long RequestId = 0);

public sealed record ExpertBookingReceipt(ExpertSessionDisplay Session, int Remaining);
public sealed record ExpertBookingResult(long? Id, string? Error);
