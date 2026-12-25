using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
namespace SkillsSwap.Services;

public sealed class AdminOperationsService(ApplicationDbContext db, TimeProvider clock, PeerSessionService locks, LocalExpertDocuments? localDocuments = null)
{
    private IQueryable<ApplicationUser> Members => db.Users.AsNoTracking().Where(user =>
        db.UserRoles.Any(link => link.UserId == user.Id && db.Roles.Any(role => role.Id == link.RoleId && role.NormalizedName == "MEMBER")) &&
        !db.UserRoles.Any(link => link.UserId == user.Id && db.Roles.Any(role => role.Id == link.RoleId && role.NormalizedName == "ADMIN")));

    private IQueryable<Skill> PublishedSkills => db.Skills.AsNoTracking().Where(skill =>
        skill.Status == PublicationStatus.Published && skill.SubCategory.IsActive && skill.SubCategory.Category.IsActive);

    private IQueryable<Payment> SimulatedPayments => db.Payments.AsNoTracking()
        .Where(payment => payment.Provider == SimulatedPaymentGateway.ProviderName && payment.Currency == SubscriptionTerms.Currency);

    private async Task<AdminMetrics> GetMetricsAsync()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var paths = await db.CareerPaths.AsNoTracking().GroupBy(p => p.Status)
            .Select(group => new { State = group.Key, Count = group.Count() }).ToDictionaryAsync(x => x.State, x => x.Count);
        var sessions = await db.LearningSessions.AsNoTracking().GroupBy(s => s.Status)
            .Select(group => new { State = group.Key, Count = group.Count() }).ToDictionaryAsync(x => x.State, x => x.Count);
        return new(await Members.CountAsync(), await PublishedSkills.CountAsync(),
            await ExpertEligibilityService.Eligible(db, now, localDocuments?.IsAvailable == true).Select(x => x.UserId).Distinct().CountAsync(),
            await PlusEntitlement.Active(db, now).Select(x => x.UserId).Distinct().CountAsync(),
            paths.GetValueOrDefault(CareerPathStatus.Active), paths.GetValueOrDefault(CareerPathStatus.Completed),
            paths.GetValueOrDefault(CareerPathStatus.Archived), sessions.Values.Sum(), sessions.GetValueOrDefault(SessionStatus.Completed),
            await SimulatedPayments.Where(p => p.Status == PaymentStatus.Paid).SumAsync(p => (decimal?)p.Amount) ?? 0);
    }

    public async Task<AdminDashboardViewModel> GetDashboardAsync() => new(
        await GetMetricsAsync(),
        await db.ExpertApplications.CountAsync(x => x.Status == ExpertApplicationStatus.UnderReview),
        await Members.CountAsync(x => !x.IsProfileComplete),
        await Members.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Take(5)
            .Select(x => new AdminRecentMemberViewModel(x.Id, x.FullName, "", x.CreatedAtUtc, x.EmailConfirmed)).ToListAsync(),
        await db.ExpertApplications.AsNoTracking().OrderByDescending(x => x.SubmittedAtUtc).ThenByDescending(x => x.Id).Take(5)
            .Select(x => new AdminRecentExpertApplicationViewModel(x.Id, x.User.FullName, x.Skill.NameEn, x.Status, x.SubmittedAtUtc)).ToListAsync(),
        await GetDashboardChartsAsync());

    private async Task<AdminDashboardCharts> GetDashboardChartsAsync()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var firstDay = JordanTime.Local(now).Date.AddDays(-29);
        var start = JordanTime.DayStartUtc(firstDay);
        var (_, end) = JordanTime.DayBoundsUtc(now);
        var from = new DateTimeOffset(start);
        var until = new DateTimeOffset(end);
        var signups = await Members.Where(u => u.CreatedAtUtc >= start && u.CreatedAtUtc < end)
            .GroupBy(u => EF.Functions.AtTimeZone(EF.Functions.AtTimeZone(u.CreatedAtUtc, "UTC"), JordanTime.WindowsId).Date).Select(g => new { Day = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Day, g => g.Count);
        var requests = await db.LearningRequests.AsNoTracking()
            .Where(r => !r.IsExpertBooking && r.CreatedAtUtc >= start && r.CreatedAtUtc < end)
            .GroupBy(r => EF.Functions.AtTimeZone(EF.Functions.AtTimeZone(r.CreatedAtUtc, "UTC"), JordanTime.WindowsId).Date).Select(g => new { Day = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Day, g => g.Count);
        var bookingDays = await db.Set<ExpertBooking>().AsNoTracking()
            .Where(b => b.PolicyVersion != DefenseDemoMode.BookingPolicy && b.ConfirmedAtUtc >= from && b.ConfirmedAtUtc < until)
            .GroupBy(b => EF.Functions.AtTimeZone(b.ConfirmedAtUtc, JordanTime.WindowsId).Date)
            .Select(g => new { Day = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Day, g => g.Count);
        var revenue = await SimulatedPayments.Where(p => p.Status == PaymentStatus.Paid &&
                p.CreatedAtUtc >= start && p.CreatedAtUtc < end)
            .GroupBy(p => EF.Functions.AtTimeZone(EF.Functions.AtTimeZone(p.CreatedAtUtc, "UTC"), JordanTime.WindowsId).Date).Select(g => new { Day = g.Key, Amount = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(g => g.Day, g => g.Amount);
        var days = Enumerable.Range(0, 30).Select(i => firstDay.AddDays(i)).ToArray();

        var sessionCounts = await db.LearningSessions.AsNoTracking().Where(s => s.StartsAt >= from && s.StartsAt < until)
            .GroupBy(s => new { s.LearningRequest.IsExpertBooking, s.Status })
            .Select(g => new { g.Key.IsExpertBooking, g.Key.Status, Count = g.Count() }).ToListAsync();
        var series = new[] { false, true }.Select(expert => new AdminSessionSeries(expert,
            sessionCounts.Where(s => s.IsExpertBooking == expert && s.Status == SessionStatus.Scheduled).Sum(s => s.Count),
            sessionCounts.Where(s => s.IsExpertBooking == expert && s.Status == SessionStatus.Completed).Sum(s => s.Count),
            sessionCounts.Where(s => s.IsExpertBooking == expert && s.Status != SessionStatus.Scheduled && s.Status != SessionStatus.Completed).Sum(s => s.Count))).ToArray();

        var currentPlus = PlusEntitlement.Active(db, now).Select(s => s.UserId);
        var activeMembers = await Members.Where(u => u.Status == AccountStatus.Active).CountAsync();
        var activePlus = await Members.Where(u => u.Status == AccountStatus.Active && currentPlus.Contains(u.Id)).CountAsync();
        var skillDemand = await db.LearningRequests.AsNoTracking()
            .Where(r => !r.IsExpertBooking && r.CreatedAtUtc >= start && r.CreatedAtUtc < end)
            .GroupBy(r => new { r.SkillId, r.Skill.NameEn, r.Skill.NameAr })
            .Select(g => new { g.Key.SkillId, g.Key.NameEn, g.Key.NameAr, Count = g.Count() })
            .OrderByDescending(g => g.Count).ThenBy(g => g.SkillId).Take(5)
            .Select(g => new AdminSkillDemand(g.NameEn, g.NameAr, g.Count)).ToListAsync();

        return new(days.Select(day => new AdminTrendPoint(day, signups.GetValueOrDefault(day)
                + requests.GetValueOrDefault(day) + bookingDays.GetValueOrDefault(day))).ToArray(),
            days.Select(day => new AdminTrendPoint(day, revenue.GetValueOrDefault(day))).ToArray(),
            series, Math.Max(0, activeMembers - activePlus), activePlus, skillDemand);
    }


    public async Task<AdminPlansViewModel> GetPlansAsync()
    {
        var active = PlusEntitlement.Active(db, clock.GetUtcNow().UtcDateTime);
        return new() { Plans = await db.Plans.AsNoTracking().OrderBy(p => p.Id)
            .Select(p => new AdminPlanViewModel(p.Id, p.Code, p.Name, p.MonthlyPrice, p.YearlyPrice,
                p.MonthlyExpertCredits, p.IsActive, active.Where(s => s.PlanId == p.Id).Select(s => s.UserId).Distinct().Count(),
                p.AdditionalExpertPrice, p.ExpertSessionMinutes, p.ExpertSharePercent)).ToListAsync() };
    }
    public async Task<bool> SavePlanAsync(AdminPlanFormViewModel model)
    {
        if (!ValidPrice(model.MonthlyPrice) || !ValidPrice(model.YearlyPrice)) return false;
        var plan = await db.Plans.SingleOrDefaultAsync(p => p.Id == model.Id && p.Code == SubscriptionTerms.Plus);
        if (plan is null) return false;
        plan.MonthlyPrice = model.MonthlyPrice;
        plan.YearlyPrice = model.YearlyPrice;
        await db.SaveChangesAsync();
        return true;
    }

    private static bool ValidPrice(decimal price) =>
        price is >= 0.01m and <= 100000m && decimal.Round(price, 2) == price;

    public async Task<AdminSubscriptionsViewModel> GetSubscriptionsAsync(string? search, SubscriptionStatus? status, int? id, int page = 1)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var active = PlusEntitlement.Active(db, now);
        var rows = db.Subscriptions.AsNoTracking().Where(s => id == null || s.Id == id);
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(s => s.User.FullName.Contains(search) || (s.User.Email ?? "").Contains(search));
        var projected = rows.Select(s => new
        {
            s.Id, s.User.FullName, s.User.Email, s.Plan.Name, s.StartsAtUtc, s.EndsAtUtc, s.AutoRenew,
            Effective = s.Status == SubscriptionStatus.Active && s.EndsAtUtc <= now ? SubscriptionStatus.Expired :
                s.Status == SubscriptionStatus.Active && (s.StartsAtUtc > now || !active.Any(a => a.Id == s.Id))
                    ? SubscriptionStatus.Pending : s.Status
        });
        if (status.HasValue) projected = projected.Where(s => s.Effective == status.Value);
        var pagination = AdminPage.For(page, await projected.CountAsync());
        return new()
        {
            Active = await active.Select(s => s.UserId).Distinct().CountAsync(),
            PastDue = await db.Subscriptions.CountAsync(s => s.Status == SubscriptionStatus.PastDue),
            Cancelled = await db.Subscriptions.CountAsync(s => s.Status == SubscriptionStatus.Cancelled),
            Page = pagination,
            Subscriptions = await projected.OrderByDescending(x => x.Id).Skip(pagination.Offset).Take(AdminPage.Size)
                .Select(s => new AdminSubscriptionRowViewModel(s.Id, s.FullName, s.Email ?? "", s.Name,
                    s.Effective, s.StartsAtUtc, s.EndsAtUtc, s.AutoRenew)).ToListAsync()
        };
    }
    public async Task<bool> CancelSubscriptionAsync(int id)
    {
        var user = await db.Subscriptions.Where(s => s.Id == id).Select(s => (Guid?)s.UserId).SingleOrDefaultAsync();
        if (user is null) return false;
        await using var tx = await db.Database.BeginTransactionAsync();
        if (!await locks.LockAsync($"SkillSwap:Subscription:{user:D}", default)) return false;
        var item=await db.Subscriptions.FindAsync(id); if(item is null)return false;
        if(item.Status is SubscriptionStatus.Cancelled or SubscriptionStatus.Expired)return true;
        if (item.Status == SubscriptionStatus.Pending) return false;
        item.Status=SubscriptionStatus.Cancelled; item.AutoRenew=false; await db.SaveWithNotificationsAsync();
        await tx.CommitAsync();
        return true;
    }
    public async Task<AdminPaymentsViewModel> GetPaymentsAsync(string? search, PaymentStatus? status, long? id, int page = 1)
    {
        var rows = db.Payments.AsNoTracking().Where(p => id == null || p.Id == id);
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(p => p.ProviderReference.Contains(search) || p.Subscription.User.FullName.Contains(search)
                || (p.Subscription.User.Email ?? "").Contains(search));
        if (status.HasValue) rows = rows.Where(p => p.Status == status.Value);
        var pagination = AdminPage.For(page, await rows.CountAsync());
        return new()
        {
            PaidTotal = await SimulatedPayments.Where(x => x.Status == PaymentStatus.Paid)
                .SumAsync(x => (decimal?)x.Amount) ?? 0,
            PaidCount = await SimulatedPayments.CountAsync(x => x.Status == PaymentStatus.Paid),
            FailedCount = await SimulatedPayments.CountAsync(x => x.Status == PaymentStatus.Failed),
            Page = pagination,
            Payments = await rows.OrderByDescending(x => x.Id).Skip(pagination.Offset).Take(AdminPage.Size).Select(x => new AdminPaymentRowViewModel(
                x.Id,x.Subscription.User.FullName,x.Subscription.User.Email ?? "",x.Subscription.Plan.Name,x.Provider,
                x.ProviderReference,x.Amount,x.Currency,x.Status,x.CreatedAtUtc)).ToListAsync()
        };
    }
    public async Task<AdminOperationsPage> GetOperationsAsync(AdminOperationKind kind, string? search, int? status, int page, CancellationToken ct)
    {
        var requests = db.LearningRequests.AsNoTracking().Where(r => !r.IsExpertBooking);
        var peer = db.LearningSessions.AsNoTracking().Where(s => !s.LearningRequest.IsExpertBooking);
        var bookings = db.Set<ExpertBooking>().AsNoTracking().Where(b => b.PolicyVersion != DefenseDemoMode.BookingPolicy);
        var requestRows = requests.Select(r => new { r.Id, Learner = r.Learner.FullName, Teacher = r.Teacher.FullName,
            SkillEn = r.Skill.NameEn, SkillAr = r.Skill.NameAr, Status = (int)r.Status, Date = (DateTimeOffset)r.CreatedAtUtc, Duration = (int?)null });
        var peerRows = peer.Select(s => new { s.Id, Learner = s.LearningRequest.Learner.FullName, Teacher = s.LearningRequest.Teacher.FullName,
            SkillEn = s.LearningRequest.Skill.NameEn, SkillAr = s.LearningRequest.Skill.NameAr, Status = (int)s.Status, Date = s.StartsAt, Duration = (int?)s.DurationMinutes });
        var bookingRows = bookings.Select(b => new { b.Id, Learner = b.Session.LearningRequest.Learner.FullName, Teacher = b.Session.LearningRequest.Teacher.FullName,
            SkillEn = b.Session.LearningRequest.Skill.NameEn, SkillAr = b.Session.LearningRequest.Skill.NameAr,
            Status = (int)b.Session.Status, Date = b.Session.StartsAt, Duration = (int?)b.Session.DurationMinutes });
        var rows = kind switch
        {
            AdminOperationKind.PeerSessions => peerRows,
            AdminOperationKind.ExpertBookings => bookingRows,
            _ => requestRows
        };
        var term = search?.Trim() ?? "";
        term = term[..Math.Min(term.Length, 120)];
        if (term.Length > 0)
        {
            var id = long.TryParse(term, out var parsed) ? parsed : -1;
            rows = rows.Where(r => r.Id == id || r.Learner.Contains(term) || r.Teacher.Contains(term) ||
                r.SkillEn.Contains(term) || r.SkillAr.Contains(term));
        }
        if (status.HasValue) rows = rows.Where(r => r.Status == status.Value);
        var pagination = AdminPage.For(page, await rows.CountAsync(ct));
        return new(kind, term, status, pagination, await requests.CountAsync(ct), await peer.CountAsync(ct),
            await bookings.CountAsync(ct), await rows.OrderByDescending(r => r.Date).ThenByDescending(r => r.Id)
                .Skip(pagination.Offset).Take(AdminPage.Size).Select(r => new AdminOperationRow(r.Id, r.Learner, r.Teacher,
                    r.SkillEn, r.SkillAr, r.Status, r.Date, r.Duration)).ToListAsync(ct));
    }

    public async Task<AdminReviewsViewModel> GetReviewsAsync(bool? expert = null, int page = 1)
    {
        var reviews = db.Reviews.AsNoTracking();
        if (expert.HasValue) reviews = reviews.Where(r => r.LearningSession.LearningRequest.IsExpertBooking == expert.Value);
        var counts = await reviews.GroupBy(r => r.Rating).Select(g => new { Rating = g.Key, Count = g.Count() }).ToListAsync();
        var total = counts.Sum(x => x.Count);
        var pagination = AdminPage.For(page, total);
        return new()
        {
            Page = pagination, Total = total,
            Positive = counts.Where(x => x.Rating >= 4).Sum(x => x.Count),
            Neutral = counts.Where(x => x.Rating == 3).Sum(x => x.Count),
            Critical = counts.Where(x => x.Rating <= 2).Sum(x => x.Count),
            Average = total == 0 ? null : counts.Sum(x => (long)x.Rating * x.Count) / (double)total,
            Reviews = await reviews.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
                .Skip(pagination.Offset).Take(AdminPage.Size).Select(x => new AdminReviewRowViewModel(x.Id,
                    db.Users.Where(u => u.Id == x.ReviewerId).Select(u => u.FullName).FirstOrDefault() ?? "Member",
                    db.Users.Where(u => u.Id == x.ReviewedUserId).Select(u => u.FullName).FirstOrDefault() ?? "Member",
                    x.LearningSession.LearningRequest.Skill.NameEn, x.Rating, x.Comment, x.CreatedAtUtc,
                    x.LearningSession.LearningRequest.IsExpertBooking)).ToListAsync()
        };
    }

    public async Task<AdminAnalyticsViewModel> GetAnalyticsAsync(bool arabic = false)
    {
        var reviews = await db.Reviews.AsNoTracking().GroupBy(x => x.LearningSession.LearningRequest.IsExpertBooking)
            .Select(g => new { Expert = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Expert, g => g.Count);
        var demand = await PublishedSkills.Select(skill => new
            {
                Skill = arabic ? skill.NameAr : skill.NameEn,
                Learners = db.UserSkills.Count(u => u.SkillId == skill.Id && u.Intent == SkillIntent.Learn),
                Teachers = db.UserSkills.Count(u => u.SkillId == skill.Id && u.Intent == SkillIntent.Teach),
                Requests = db.LearningRequests.Count(r => r.SkillId == skill.Id && !r.IsExpertBooking)
            })
            .Where(x => x.Requests > 0 || x.Learners > 0 || x.Teachers > 0)
            .OrderByDescending(x => x.Requests).ThenByDescending(x => x.Learners).ThenBy(x => x.Skill).Take(8)
            .Select(x => new AdminSkillPopularityViewModel(x.Skill, x.Learners, x.Teachers, x.Requests)).ToListAsync();
        return new(await GetMetricsAsync(), reviews.GetValueOrDefault(false), reviews.GetValueOrDefault(true), demand);
    }
}
