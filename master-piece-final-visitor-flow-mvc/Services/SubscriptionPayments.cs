using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public interface IPaymentGateway
{
    bool Enabled { get; }
    string Provider { get; }
    PaymentStatus Process(SimulatedOutcome outcome);
}

public sealed class SimulatedPaymentGateway(IHostEnvironment environment, IConfiguration configuration) : IPaymentGateway
{
    public bool Enabled => (environment.IsDevelopment() || environment.IsEnvironment("Demonstration")) &&
        configuration.GetValue<bool>("Payments:EnableSimulation");
    public const string ProviderName = "SkillSwap Simulation";
    public string Provider => ProviderName;
    public PaymentStatus Process(SimulatedOutcome outcome)
    {
        if (!Enabled) throw new InvalidOperationException("Simulated payments are disabled.");
        return outcome switch
        {
            SimulatedOutcome.Success => PaymentStatus.Paid,
            SimulatedOutcome.Failure => PaymentStatus.Failed,
            SimulatedOutcome.Cancel => PaymentStatus.Cancelled,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
    }
}

public sealed class SubscriptionPayments(ApplicationDbContext db, TimeProvider clock,
    IPaymentGateway gateway, PeerSessionService locks,
    Microsoft.Extensions.Options.IOptions<PayPalSandboxOptions>? paypal = null)
{
    public bool Enabled => gateway.Enabled && paypal?.Value.Enabled != true;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public Task<Plan?> PlusAsync(CancellationToken ct) => db.Plans.AsNoTracking()
        .SingleOrDefaultAsync(p => p.Code == SubscriptionTerms.Plus && p.IsActive, ct);

    internal Task<DateTime?> TailAsync(Guid user, DateTime now, CancellationToken ct) =>
        PlusEntitlement.Verified(db).Where(s => s.UserId == user && s.Status == SubscriptionStatus.Active && s.EndsAtUtc > now)
            .MaxAsync(s => (DateTime?)s.EndsAtUtc, ct);

    public async Task<CheckoutPage?> CheckoutAsync(Guid user, BillingPeriod period, CancellationToken ct)
    {
        if (!Enum.IsDefined(period)) return null;
        var plus = await PlusAsync(ct);
        if (plus is null) return null;
        var now = Now;
        var start = await TailAsync(user, now, ct) ?? now;
        return new(plus, period, start, SubscriptionTerms.End(start, period), Enabled);
    }

    public async Task<Payment?> QuoteAsync(Guid user, BillingPeriod period, CancellationToken ct)
    {
        if (!Enabled || await HasUnresolvedPayPalAsync(user, ct)) return null;
        var payment = await BuildQuoteAsync(user, period, gateway.Provider, ct);
        if (payment is null) return null;
        db.Payments.Add(payment);
        await db.SaveChangesAsync(ct);
        return payment;
    }

    internal async Task<Payment?> BuildQuoteAsync(Guid user, BillingPeriod period, string provider, CancellationToken ct)
    {
        var checkout = await CheckoutAsync(user, period, ct);
        if (checkout is null) return null;
        var plan = checkout.Plan;
        var payment = new Payment
        {
            Subscription = new Subscription
            {
                UserId = user, PlanId = plan.Id, Status = SubscriptionStatus.Pending,
                StartsAtUtc = checkout.StartsAt, EndsAtUtc = checkout.EndsAt, BillingPeriod = period,
                PurchasedMonthlyCredits = plan.MonthlyExpertCredits,
                PurchasedExpertSessionMinutes = plan.ExpertSessionMinutes
            },
            Provider = provider,
            ProviderReference = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
            Amount = period == BillingPeriod.Yearly ? plan.YearlyPrice : plan.MonthlyPrice,
            Currency = SubscriptionTerms.Currency, Status = PaymentStatus.Pending, CreatedAtUtc = Now
        };
        return payment.Amount > 0 ? payment : null;
    }

    public Task<Payment?> FindAsync(Guid user, string reference, CancellationToken ct) =>
        db.Payments.AsNoTracking().Include(p => p.Subscription).ThenInclude(s => s.Plan)
            .SingleOrDefaultAsync(p => p.Subscription.UserId == user && p.Provider == gateway.Provider &&
                p.ProviderReference == reference, ct);

    public async Task<bool> ProcessAsync(Guid user, string reference, SimulatedOutcome choice, CancellationToken ct)
    {
        if (!Enabled || !Enum.IsDefined(choice)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await locks.LockAsync($"SkillSwap:Subscription:{user:D}", ct)) return false;
        var payment = await db.Payments.Include(p => p.Subscription)
            .SingleOrDefaultAsync(p => p.Subscription.UserId == user && p.Provider == gateway.Provider &&
                p.ProviderReference == reference, ct);
        if (payment is null) return false;
        if (payment.Status != PaymentStatus.Pending) return true;
        if (choice == SimulatedOutcome.Success && await HasUnresolvedPayPalAsync(user, ct)) return false;
        var now = Now;
        var sub = payment.Subscription;
        if (sub.Status != SubscriptionStatus.Pending || sub.BillingPeriod is null ||
            !Enum.IsDefined(sub.BillingPeriod.Value) || payment.Amount <= 0 ||
            payment.Currency != SubscriptionTerms.Currency) return false;
        var tail = await TailAsync(user, now, ct);
        payment.Status = QuoteStale(payment, now, tail) ? PaymentStatus.Cancelled : gateway.Process(choice);
        if (payment.Status == PaymentStatus.Paid) Activate(sub, tail ?? now, now);
        else sub.Status = SubscriptionStatus.Cancelled;
        await db.SaveWithNotificationsAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    internal static bool QuoteExpired(Payment payment, DateTime now) => now >= payment.CreatedAtUtc.AddMinutes(15);

    internal static bool QuoteStale(Payment payment, DateTime now, DateTime? tail) =>
        QuoteExpired(payment, now) || (tail is { } end && end != payment.Subscription.StartsAtUtc) ||
        (tail is null && payment.Subscription.StartsAtUtc > now);

    // Simulation must still work on databases where the optional integration has not been deployed.
    private async Task<bool> HasUnresolvedPayPalAsync(Guid user, CancellationToken ct)
    {
        var installed = await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.PayPalCheckoutAttempts', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]")
            .SingleAsync(ct) == 1;
        return installed && await db.Set<PayPalCheckoutAttempt>().AnyAsync(a => a.UserId == user && a.ResolvedAtUtc == null, ct);
    }

    internal void Activate(Subscription sub, DateTime start, DateTime now)
    {
        sub.StartsAtUtc = start;
        sub.EndsAtUtc = SubscriptionTerms.End(start, sub.BillingPeriod!.Value);
        sub.Status = SubscriptionStatus.Active;
        Allocate(sub, now);
    }

    private void Allocate(Subscription sub, DateTime now)
    {
        var loaded = sub.CreditAllocations.Select(c => c.StartsAtUtc).ToHashSet();
        foreach (var (start, end) in SubscriptionTerms.CreditPeriods(sub.StartsAtUtc, sub.EndsAtUtc, now))
        {
            if (!loaded.Add(start)) continue;
            var credits = SubscriptionTerms.CreditsForPeriod(sub, end);
            sub.CreditAllocations.Add(new ExpertCreditAllocation
            {
                StartsAtUtc = start, EndsAtUtc = end, Allocated = credits,
                Remaining = credits
            });
        }
    }

    public async Task RefreshAsync(Guid user, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await locks.LockAsync($"SkillSwap:Subscription:{user:D}", ct)) return;
        var now = Now;
        var terms = await PlusEntitlement.Verified(db).Where(s => s.UserId == user && s.BillingPeriod != null &&
                s.StartsAtUtc <= now && s.Status == SubscriptionStatus.Active)
            .Include(s => s.CreditAllocations).ToListAsync(ct);
        foreach (var sub in terms)
        {
            Allocate(sub, now);
            if (sub.EndsAtUtc <= now) sub.Status = SubscriptionStatus.Expired;
        }
        await db.SaveWithNotificationsAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<MembershipPage> PageAsync(Guid? user, BillingPeriod period, CancellationToken ct)
    {
        var plus = await PlusAsync(ct);
        var now = Now;
        if (user is null) return new(plus, null, null, null, [], period, now, Enabled);
        var current = await PlusEntitlement.Active(db, now).AsNoTracking().Where(s => s.UserId == user)
            .OrderByDescending(s => s.EndsAtUtc).FirstOrDefaultAsync(ct);
        var latest = await PlusEntitlement.Verified(db).AsNoTracking().Where(s => s.UserId == user)
            .OrderByDescending(s => s.EndsAtUtc).FirstOrDefaultAsync(ct);
        var credit = current is null ? null : await db.Set<ExpertCreditAllocation>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.SubscriptionId == current.Id && c.StartsAtUtc <= now && now < c.EndsAtUtc, ct);
        var recent = await db.Payments.AsNoTracking().Include(p => p.Subscription).Where(p => p.Subscription.UserId == user)
            .OrderByDescending(p => p.Id).Take(50).ToListAsync(ct);
        var future = await PlusEntitlement.Verified(db).AsNoTracking()
            .Where(s => s.UserId == user && s.Status == SubscriptionStatus.Active && s.StartsAtUtc > now)
            .OrderBy(s => s.StartsAtUtc).ToListAsync(ct);
        return new(plus, current, latest, credit, recent, period, now, Enabled) { Future = future };
    }
}
