using System.ComponentModel.DataAnnotations;
namespace SkillsSwap.Models;

public sealed record AdminMetrics(int Members, int PublishedSkills, int EligibleExperts, int PaidPlus,
    int ActivePaths, int CompletedPaths, int ArchivedPaths, int Sessions, int CompletedSessions, decimal SimulatedRevenue);
public sealed record AdminDashboardViewModel(AdminMetrics Metrics, int PendingExpertApplications, int IncompleteProfiles,
    IReadOnlyList<AdminRecentMemberViewModel> RecentMembers, IReadOnlyList<AdminRecentExpertApplicationViewModel> RecentExpertApplications,
    AdminDashboardCharts Charts);
public sealed record AdminDashboardCharts(IReadOnlyList<AdminTrendPoint> Activity, IReadOnlyList<AdminTrendPoint> Revenue,
    IReadOnlyList<AdminSessionSeries> Sessions, int BasicMembers, int PlusMembers, IReadOnlyList<AdminSkillDemand> Skills);
public sealed record AdminTrendPoint(DateTime Day, decimal Value);
public sealed record AdminTrend(string Heading, string Caption, string Unit, IReadOnlyList<AdminTrendPoint> Points);
public sealed record AdminSessionSeries(bool Expert, int Scheduled, int Completed, int Other);
public sealed record AdminSkillDemand(string English, string Arabic, int Count);
public sealed record AdminDonut(string Heading, string Caption, IReadOnlyList<AdminChartSlice> Slices);
public sealed record AdminChartSlice(string Label, int Count, string Tone);

public sealed record AdminPage(int Number = 1, int Total = 0)
{
    public const int Size = 20;
    public int Pages => Math.Max(1, (int)Math.Ceiling(Total / (double)Size));
    public int Offset => (Number - 1) * Size;
    public static AdminPage For(int number, int total) => new(Math.Clamp(number, 1, new AdminPage(1, total).Pages), total);
}
public sealed record AdminRecentMemberViewModel(Guid Id,string Name,string Email,DateTime Joined,bool Verified);
public sealed record AdminRecentExpertApplicationViewModel(int Id,string Member,string Skill,ExpertApplicationStatus Status,DateTime Submitted);

public sealed class AdminPlansViewModel { public IReadOnlyList<AdminPlanViewModel> Plans { get; init; }=[]; }
public sealed record AdminPlanViewModel(int Id,string Code,string Name,decimal MonthlyPrice,decimal YearlyPrice,int MonthlyExpertCredits,bool IsActive,int Subscribers, decimal AdditionalExpertPrice, int ExpertSessionMinutes, decimal ExpertSharePercent);
public sealed class AdminPlanFormViewModel
{
    public int Id { get; set; }
    [Range(typeof(decimal), "0.01", "100000")] public decimal MonthlyPrice { get; set; }
    [Range(typeof(decimal), "0.01", "100000")] public decimal YearlyPrice { get; set; }
}
public sealed record AdminSubscriptionsPage(AdminSubscriptionsViewModel Subscriptions, AdminPlansViewModel Plans);

public sealed class AdminSubscriptionsViewModel
{
    public AdminPage Page { get; init; } = new();
    public int Active { get; init; } public int PastDue { get; init; } public int Cancelled { get; init; }
    public IReadOnlyList<AdminSubscriptionRowViewModel> Subscriptions { get; init; }=[];
}
public sealed record AdminSubscriptionRowViewModel(int Id,string UserName,string Email,string Plan,SubscriptionStatus Status,DateTime Starts,DateTime Ends,bool AutoRenew);
public sealed class AdminPaymentsViewModel
{
    public AdminPage Page { get; init; } = new();
    public decimal PaidTotal { get; init; } public int PaidCount { get; init; } public int FailedCount { get; init; }
    public IReadOnlyList<AdminPaymentRowViewModel> Payments { get; init; }=[];
}
public sealed record AdminPaymentRowViewModel(long Id,string UserName,string Email,string Plan,string Provider,string Reference,decimal Amount,string Currency,PaymentStatus Status,DateTime CreatedAtUtc);
public sealed class AdminReviewsViewModel
{
    public AdminPage Page { get; init; } = new();
    public int Total { get; init; } public int Positive { get; init; } public int Neutral { get; init; } public int Critical { get; init; }
    public double? Average { get; init; } public IReadOnlyList<AdminReviewRowViewModel> Reviews { get; init; }=[];
}
public sealed record AdminReviewRowViewModel(long Id,string Reviewer,string ReviewedUser,string Skill,byte Rating,string? Comment,DateTime CreatedAtUtc, bool Expert);
public sealed record AdminAnalyticsViewModel(AdminMetrics Metrics, int PeerReviews, int ExpertReviews,
    IReadOnlyList<AdminSkillPopularityViewModel> PopularSkills);
public sealed record AdminSkillPopularityViewModel(string Skill,int Learners,int Teachers,int Requests);
