using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class PayPalCheckoutService(ApplicationDbContext db, SubscriptionPayments subscriptions,
    PeerSessionService locks, TimeProvider clock, PayPalSandboxClient client, IOptions<PayPalSandboxOptions> options)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private IQueryable<PayPalCheckoutAttempt> Owned(Guid user) => db.Set<PayPalCheckoutAttempt>()
        .Include(a => a.Payment).ThenInclude(p => p.Subscription).ThenInclude(s => s.Plan)
        .Where(a => a.UserId == user && a.Payment.Subscription.UserId == user &&
            a.Payment.Provider == PayPalSandboxOptions.ProviderName);

    public Task<PayPalCheckoutAttempt?> FindAsync(Guid user, string reference, CancellationToken ct, bool includeAllocations = false)
    {
        var query = Owned(user).AsNoTracking();
        if (includeAllocations)
            query = query.Include(a => a.Payment.Subscription.CreditAllocations);
        return query.SingleOrDefaultAsync(a => a.Payment.ProviderReference == reference, ct);
    }

    public async Task<(string? Reference, string? Redirect)> StartAsync(Guid user, BillingPeriod period, CancellationToken ct)
    {
        PayPalCheckoutAttempt attempt;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await LockAsync(user, ct) || !await IsEligibleAsync(user, ct)) return (null, null);
            var open = await Owned(user).SingleOrDefaultAsync(a => a.ResolvedAtUtc == null, ct);
            if (open is null)
            {
                var payment = await subscriptions.BuildQuoteAsync(user, period, PayPalSandboxOptions.ProviderName, ct);
                if (payment is null) return (null, null);
                open = new PayPalCheckoutAttempt { UserId = user, Payment = payment };
                db.Add(open);
                await db.SaveChangesAsync(ct);
            }
            if (open.OrderId is null && open.Evidence == PayPalEvidence.None &&
                !SubscriptionPayments.QuoteExpired(open.Payment, Now))
            {
                // If this process stops during Create, the same order request must be recovered.
                open.Evidence = PayPalEvidence.Pending;
                await db.SaveChangesAsync(ct);
            }
            attempt = open;
            await tx.CommitAsync(ct);
        }
        var reference = attempt.Payment.ProviderReference;
        if (attempt.OrderId is not null || attempt.State != PayPalCheckoutState.AwaitingApproval ||
            SubscriptionPayments.QuoteExpired(attempt.Payment, Now))
            return (reference, null);

        // A lost create response can only be retried with the same request identifier and snapshot.
        var order = await client.CreateAsync(reference, attempt.Payment.Amount, attempt.CreateRequestId, ct);
        if (order is null || !PayPalSandboxClient.IsProviderId(order.Id)) return (reference, null);
        var approval = PayPalSandboxClient.ApprovalUrl(order);

        db.ChangeTracker.Clear();
        await using var save = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(user, ct)) return (reference, null);
        var current = await Owned(user).SingleAsync(a => a.PaymentId == attempt.PaymentId, ct);
        if (current.State != PayPalCheckoutState.AwaitingApproval || (current.OrderId is not null && current.OrderId != order.Id))
            return (reference, null);
        if (await db.Set<PayPalCheckoutAttempt>().AnyAsync(a => a.OrderId == order.Id && a.PaymentId != current.PaymentId, ct))
            return (reference, null);
        current.OrderId = order.Id;
        current.Evidence = PayPalEvidence.None;
        current.ApprovalUrl = approval ?? current.ApprovalUrl;
        await db.SaveChangesAsync(ct);
        await save.CommitAsync(ct);
        return (reference, !SubscriptionPayments.QuoteExpired(current.Payment, Now) ? approval : null);
    }

    public async Task<bool> CaptureAsync(Guid user, string reference, CancellationToken ct)
    {
        var candidate = await FindAsync(user, reference, ct);
        if (candidate is null) return false;
        if (candidate.State != PayPalCheckoutState.AwaitingApproval || candidate.OrderId is not { } orderId ||
            candidate.Evidence == PayPalEvidence.Unverified || SubscriptionPayments.QuoteExpired(candidate.Payment, Now))
            return true;

        var order = await client.ReadAsync(orderId, ct);
        if (order is null || !Matches(candidate, order))
            return true;
        if (order.Units![0].Payments?.Captures is { Length: > 0 })
        {
            // A capture discovered before local authorization cannot grant access or be discarded.
            await using var review = await db.Database.BeginTransactionAsync(ct);
            if (!await LockAsync(user, ct)) return true;
            var current = await Owned(user).SingleAsync(a => a.PaymentId == candidate.PaymentId, ct);
            if (current.State == PayPalCheckoutState.AwaitingApproval)
            {
                current.Evidence = PayPalEvidence.Unverified;
                await db.SaveWithNotificationsAsync(ct);
                await review.CommitAsync(ct);
            }
            return true;
        }
        if (order.Status != "APPROVED")
            return true;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await LockAsync(user, ct)) return true;
            var attempt = await Owned(user).SingleAsync(a => a.PaymentId == candidate.PaymentId, ct);
            var now = Now;
            if (attempt.State != PayPalCheckoutState.AwaitingApproval || attempt.OrderId != orderId ||
                attempt.Evidence == PayPalEvidence.Unverified || !ValidQuote(attempt.Payment) || !await IsEligibleAsync(user, ct))
                return true;

            var tail = await subscriptions.TailAsync(user, now, ct);
            if (SubscriptionPayments.QuoteStale(attempt.Payment, now, tail)) return true;
            attempt.State = PayPalCheckoutState.CaptureAuthorized;
            attempt.CaptureAuthorizedAtUtc = now;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // Once authorized, no second POST is sent, even after a browser or network timeout.
        var response = await client.CaptureAsync(orderId, candidate.CaptureRequestId, ct);
        var captured = response.Order;
        if (captured is null || !Matches(candidate, captured))
            captured = await client.ReadAsync(orderId, ct);
        if (captured is not null)
        {
            db.ChangeTracker.Clear();
            await RecordAsync(user, reference, captured, ct, response.Declined);
        }
        return true;
    }

    public async Task<bool> ReconcileAsync(Guid user, string reference, CancellationToken ct)
    {
        var attempt = await FindAsync(user, reference, ct);
        if (attempt is null) return false;
        if (attempt.ResolvedAtUtc is null && attempt.CaptureAuthorizedAtUtc is not null && attempt.OrderId is { } orderId &&
            await client.ReadAsync(orderId, ct) is { } order)
            await RecordAsync(user, reference, order, ct);
        return true;
    }

    public async Task<bool> CancelAsync(Guid user, string reference, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(user, ct)) return false;
        var attempt = await Owned(user).SingleOrDefaultAsync(a => a.Payment.ProviderReference == reference, ct);
        if (attempt is null) return false;
        if (attempt.State != PayPalCheckoutState.AwaitingApproval || !ValidQuote(attempt.Payment) ||
            attempt.Evidence == PayPalEvidence.Unverified || (attempt.OrderId is null && attempt.Evidence == PayPalEvidence.Pending))
            return true;
        Resolve(attempt, PaymentStatus.Cancelled, Now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task RecordAsync(Guid user, string reference, PayPalOrder order, CancellationToken ct, bool declined = false)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(user, ct)) return;
        var attempt = await Owned(user).SingleAsync(a => a.Payment.ProviderReference == reference, ct);
        if (attempt.ResolvedAtUtc is not null || attempt.CaptureAuthorizedAtUtc is not DateTime authorization) return;
        var now = Now;

        var captures = Matches(attempt, order) ? order.Units![0].Payments?.Captures ?? [] : null;
        if (captures is null || captures.Length > 1)
        {
            Review(attempt, PayPalEvidence.Unverified);
        }
        else if (captures is [{ } capture])
        {
            if (!PayPalSandboxClient.IsProviderId(capture.Id) || !ExactAmount(capture.Amount, attempt.Payment) ||
                (attempt.CaptureId is not null && attempt.CaptureId != capture.Id) ||
                await db.Set<PayPalCheckoutAttempt>().AnyAsync(a => a.CaptureId == capture.Id && a.PaymentId != attempt.PaymentId, ct))
            {
                Review(attempt, PayPalEvidence.Unverified);
            }
            else
            {
                attempt.CaptureId = capture.Id;
                if (capture.Status == "COMPLETED" && capture.FinalCapture && order.Status == "COMPLETED")
                {
                    attempt.Evidence = PayPalEvidence.Completed;
                    if (!ValidQuote(attempt.Payment) || authorization < attempt.Payment.CreatedAtUtc ||
                        SubscriptionPayments.QuoteExpired(attempt.Payment, authorization) || !await IsEligibleAsync(user, ct))
                        Review(attempt, PayPalEvidence.Completed);
                    else
                    {
                        var tail = await subscriptions.TailAsync(user, now, ct);
                        subscriptions.Activate(attempt.Payment.Subscription, tail ?? now, now);
                        Resolve(attempt, PaymentStatus.Paid, now);
                    }
                }
                else if (attempt.Evidence != PayPalEvidence.Completed)
                {
                    if (capture.Status is "DECLINED" or "FAILED" && ValidQuote(attempt.Payment))
                    {
                        attempt.Evidence = PayPalEvidence.Declined;
                        Resolve(attempt, PaymentStatus.Failed, now);
                    }
                    else if (capture.Status == "PENDING")
                        attempt.Evidence = PayPalEvidence.Pending;
                    else
                        Review(attempt, PayPalEvidence.Unverified);
                }
            }
        }
        else if (declined && order.Status == "APPROVED" && attempt.CaptureId is null && ValidQuote(attempt.Payment))
        {
            attempt.Evidence = PayPalEvidence.Declined;
            Resolve(attempt, PaymentStatus.Failed, now);
        }
        else if (order.Status == "VOIDED" && attempt.CaptureId is null && ValidQuote(attempt.Payment))
            Resolve(attempt, PaymentStatus.Cancelled, now);
        else
            return;

        await db.SaveWithNotificationsAsync(ct);
        await tx.CommitAsync(ct);
    }

    private Task<bool> LockAsync(Guid user, CancellationToken ct) => locks.LockAsync($"SkillSwap:Subscription:{user:D}", ct);

    private Task<bool> IsEligibleAsync(Guid user, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Id == user && u.Status == AccountStatus.Active && u.EmailConfirmed && u.IsProfileComplete &&
            db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.NormalizedName == "MEMBER")) &&
            !db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.NormalizedName == "ADMIN")), ct);

    private bool Matches(PayPalCheckoutAttempt attempt, PayPalOrder order) =>
        order.Id == attempt.OrderId && order.Intent == "CAPTURE" && order.Units is [{ } unit] &&
        unit.Reference == attempt.Payment.ProviderReference && unit.Payee?.MerchantId == options.Value.MerchantId &&
        ExactAmount(unit.Amount, attempt.Payment);

    private static bool ExactAmount(PayPalAmount? amount, Payment payment) =>
        amount?.Currency == SubscriptionTerms.Currency && payment.Currency == SubscriptionTerms.Currency &&
        decimal.TryParse(amount.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) &&
        value > 0 && value == payment.Amount;

    private static bool ValidQuote(Payment payment) => payment.Status == PaymentStatus.Pending &&
        payment.Subscription.Status == SubscriptionStatus.Pending && payment.Subscription.Plan.Code == SubscriptionTerms.Plus &&
        payment.Subscription.BillingPeriod is BillingPeriod.Monthly or BillingPeriod.Yearly &&
        payment.Amount > 0 && payment.Currency == SubscriptionTerms.Currency;

    private static void Review(PayPalCheckoutAttempt attempt, PayPalEvidence evidence)
    {
        attempt.State = PayPalCheckoutState.ManualReview;
        if (attempt.Evidence != PayPalEvidence.Completed) attempt.Evidence = evidence;
    }

    private static void Resolve(PayPalCheckoutAttempt attempt, PaymentStatus status, DateTime now)
    {
        attempt.Payment.Status = status;
        if (status != PaymentStatus.Paid) attempt.Payment.Subscription.Status = SubscriptionStatus.Cancelled;
        attempt.State = PayPalCheckoutState.Resolved;
        attempt.ResolvedAtUtc = now;
    }
}

