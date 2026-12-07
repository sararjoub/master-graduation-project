namespace SkillsSwap.Models;

public sealed class MemberAccountStatusHistory
{
    public long Id { get; init; }
    public Guid MemberId { get; init; }
    public ApplicationUser Member { get; init; } = null!;
    public Guid AdministratorId { get; init; }
    public ApplicationUser Administrator { get; init; } = null!;
    public AccountStatus PreviousStatus { get; init; }
    public AccountStatus NewStatus { get; init; }
    public string Reason { get; init; } = string.Empty;
    public DateTime ChangedAtUtc { get; init; }
}
