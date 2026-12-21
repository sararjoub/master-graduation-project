using System.ComponentModel.DataAnnotations;

namespace SkillsSwap.Models;

public sealed record AdminProfileViewModel(string Name, string? Email, string? Location, string? Bio,
    AccountStatus Status, bool EmailConfirmed, DateTime CreatedAtUtc);

public sealed record AdminKpiDisplay(string Value, string Label, string Icon, bool Linked = false,
    decimal? AnimatedValue = null, int DecimalPlaces = 0);

public sealed class AdminUsersViewModel
{
    public string Search { get; init; } = string.Empty;
    public string Filter { get; init; } = "all";
    public int Page { get; init; }
    public int PageCount { get; init; }
    public int TotalUsers { get; init; }
    public int VerifiedUsers { get; init; }
    public int SuspendedUsers { get; init; }
    public int ExpertUsers { get; init; }
    public IReadOnlyList<AdminUserRowViewModel> Users { get; init; } = [];
}

public sealed record AdminUserRowViewModel(Guid Id, string FullName, string Email, bool EmailConfirmed,
    AccountStatus Status, bool IsProfileComplete, bool IsExpert, DateTime CreatedAtUtc);

public sealed class AdminUserDetailsViewModel
{
    public IReadOnlyList<AdminStatusHistoryRow> StatusHistory { get; init; } = [];
    public bool HasOlderHistory { get; init; }
    public long? HistoryCursor { get; init; }
    public Guid Id { get; init; }
    public string FullName { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string? Location { get; init; }
    public string? Bio { get; init; }
    public bool EmailConfirmed { get; init; }
    public bool IsProfileComplete { get; init; }
    public AccountStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public int CompletedSessions { get; init; }
    public int PendingRequests { get; init; }
    public int Reviews { get; init; }
    public double? Rating { get; init; }
    public IReadOnlyList<string> TeachSkills { get; init; } = [];
    public IReadOnlyList<string> LearnSkills { get; init; } = [];
    public IReadOnlyList<string> ExpertSkills { get; init; } = [];
}

public sealed record AdminStatusHistoryRow(long Id, AccountStatus Previous, AccountStatus Current,
    string Reason, string Administrator, DateTime ChangedAtUtc);

public sealed class AdminUserStatusFormViewModel
{
    public Guid Id { get; set; }
    [Required] public AccountStatus? Status { get; set; }
    [Required, StringLength(128)] public string Version { get; set; } = string.Empty;
    [Required, StringLength(1000, MinimumLength = 10)] public string Reason { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
}
