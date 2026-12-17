using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

public sealed class PayPalIsolatedFactAttribute : FactAttribute
{
    public PayPalIsolatedFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SKILLSWAP_PHASE13B1_SQL") != "1" ||
            Environment.GetEnvironmentVariable("SKILLSWAP_14H2_PAYPAL_SQL") != "1")
            Skip = "Requires the migrated isolated Phase 13B.1 database and local HTTPS port 7186.";
    }
}

public sealed partial class ExpertMemberWorkflowTests
{
    private const string PayPalRoute = "/subscription-payment/paypal";
    private const string PayPalCheckout = "/subscription-checkout.html";

    [PayPalIsolatedFact]
    public async Task Phase14H2_PayPal_only_checkout_validates_ownership_and_extends_paid_access_once()
    {
        var clock = new ExpertSessionClock { Now = new DateTimeOffset(2030, 1, 20, 12, 0, 0, TimeSpan.Zero) };
        await using var fixture = await Fixture.CreateAsync(ready: false, localMode: true, clock: clock);
        var wire = new PayPalWire();
        await using var host = PayPalHost(fixture, wire, enabled: true);
        using var startup = host.CreateClient();
        using var member = PayPalBrowser(fixture.Other);
        using var stranger = PayPalBrowser(fixture.OwnerId);
        using var visitor = PayPalBrowser();
        using var admin = PayPalBrowser(fixture.ReviewerId, admin: true);

        var page = await member.GetStringAsync(PayPalCheckout);
        Assert.Contains("Pay with PayPal", page);
        Assert.Contains("Checkout progress", page);
        Assert.Contains("data-paypal-busy", page);
        Assert.Contains("Sandbox checkout.", page);
        Assert.Contains("PayPal account", page);
        Assert.Contains("Debit or credit card", page);
        Assert.Contains("Illustrative test card", page);
        Assert.Contains("https://developer.paypal.com/credit-card-number-generator", page);
        Assert.Contains("/images/payments/visa.svg", page);
        Assert.Contains("/images/payments/mastercard.svg", page);
        Assert.Equal(1, page.Split("action=\"/subscription-payment/paypal/start?", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("name=\"cardNumber\"", page);
        Assert.DoesNotContain("name=\"cvv\"", page);
        var yearlyCheckout = await member.GetStringAsync(PayPalCheckout + "?period=Yearly&lang=ar&theme=dark");
        Assert.Contains("value=\"Yearly\"", yearlyCheckout);
        Assert.Contains("الدفع عبر PayPal", WebUtility.HtmlDecode(yearlyCheckout));
        Assert.DoesNotContain("Continue to simulation", page);
        Assert.DoesNotContain("Are payments simulated?", await member.GetStringAsync("/pricing.html"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync(PayPalRoute + "/start", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(PayPalRoute + "?reference=not-owned")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.PostAsync(PayPalRoute + "/start", new FormUrlEncodedContent([]))).StatusCode);
        var token = Field(page, "__RequestVerificationToken");
        Assert.Equal(HttpStatusCode.NotFound, (await PayPalPost(member, "/subscription-checkout/quote", token, ("period", "Monthly"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PayPalPost(member, "/subscription-payment/process", token, ("outcome", "Success"))).StatusCode);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.Where(u => u.Id == fixture.OwnerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsProfileComplete, false));
        var incomplete = await PayPalPost(stranger, PayPalRoute + "/start", token, ("period", "Monthly"));
        Assert.Equal(HttpStatusCode.Redirect, incomplete.StatusCode);
        Assert.Equal("/profile-setup.html", incomplete.Headers.Location?.OriginalString);
        await db.Users.Where(u => u.Id == fixture.OwnerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsProfileComplete, true));

        if (Environment.GetEnvironmentVariable("SKILLSWAP_14H2_BROWSER_SCRIPT") is { Length: > 0 })
            await CaptureExpertAsync(member, PayPalCheckout, "", "PayPalOnly", "SKILLSWAP_14H2_BROWSER_SCRIPT");

        var savedPrice = await db.Plans.Where(p => p.Code == "PLUS").Select(p => p.MonthlyPrice).SingleAsync();
        try
        {
            var responses = await Task.WhenAll(
                PayPalPost(member, PayPalRoute + "/start", token, ("period", "Monthly")),
                PayPalPost(member, PayPalRoute + "/start", token, ("period", "Monthly")));
            Assert.Contains(responses, r => r.Headers.Location?.Host == "www.sandbox.paypal.com");
            var monthly = await PayPalAttempt(db, fixture.Other);
            Assert.Single(wire.Orders);
            Assert.Equal(savedPrice, monthly.Payment.Amount);
            Assert.Equal(savedPrice, wire.Orders[monthly.OrderId!].Amount);
            Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(PayPalRoute + "?reference=" + monthly.Payment.ProviderReference)).StatusCode);
            var strangerToken = Field(await stranger.GetStringAsync(PayPalCheckout), "__RequestVerificationToken");
            Assert.Equal(HttpStatusCode.NotFound, (await PayPalPost(stranger, PayPalRoute + "/capture", strangerToken,
                ("reference", monthly.Payment.ProviderReference))).StatusCode);
            var buyerReturn = await member.GetStringAsync(PayPalRoute + "/return?reference=" +
                monthly.Payment.ProviderReference + "&token=" + monthly.OrderId + "&lang=ar&theme=dark");
            var capturePath = PayPalRoute + "/capture?lang=ar&theme=dark";
            Assert.Contains($"action=\"{WebUtility.HtmlEncode(capturePath)}\"", buyerReturn);
            Assert.Contains($"action=\"{PayPalRoute}/cancel?lang=ar&amp;theme=dark\"", buyerReturn);
            Assert.Contains("href=\"/subscription.html?lang=ar&amp;theme=dark\"", buyerReturn);
            var returnToken = Field(buyerReturn, "__RequestVerificationToken");
            Assert.Equal(0, wire.Captures);
            await db.Plans.Where(p => p.Code == "PLUS").ExecuteUpdateAsync(s => s.SetProperty(p => p.MonthlyPrice, savedPrice + 1));
            var both = await Task.WhenAll(
                PayPalPost(member, capturePath, returnToken, ("reference", monthly.Payment.ProviderReference)),
                PayPalPost(member, capturePath, returnToken, ("reference", monthly.Payment.ProviderReference)));
            Assert.All(both, response => Assert.Equal(HttpStatusCode.Redirect, response.StatusCode));
            var paid = await PayPalAttempt(db, fixture.Other);
            Assert.Equal(1, wire.Captures);
            Assert.Equal(PaymentStatus.Paid, paid.Payment.Status);
            Assert.Equal(savedPrice, paid.Payment.Amount);
            Assert.Equal(4, Assert.Single(paid.Payment.Subscription.CreditAllocations).Allocated);
            Assert.Equal(40, paid.Payment.Subscription.PurchasedExpertSessionMinutes);
            var receiptRoute = PayPalRoute + "?reference=" + paid.Payment.ProviderReference;
            var receipt = await member.GetStringAsync(receiptRoute);
            Assert.Contains("Payment receipt", receipt);
            Assert.Contains("data-paypal-allocated>4</dd>", receipt);
            Assert.Contains(paid.CaptureId!, receipt);
            Assert.Contains("PayPal Sandbox", receipt);
            Assert.DoesNotContain("paypal-card-art", receipt);
            Assert.DoesNotContain("/images/payments/visa.svg", receipt);
            if (Environment.GetEnvironmentVariable("SKILLSWAP_14H2_BROWSER_SCRIPT") is { Length: > 0 })
                await CaptureExpertAsync(member, receiptRoute, "", "PayPalReceipt", "SKILLSWAP_14H2_BROWSER_SCRIPT");
            Assert.True(await scope.ServiceProvider.GetRequiredService<PlusEntitlement>().HasAccessAsync(fixture.Other));

            await PayPalPost(member, PayPalRoute + "/start", token, ("period", "Yearly"));
            var annual = await PayPalAttempt(db, fixture.Other);
            await PayPalPost(member, PayPalRoute + "/capture", token, ("reference", annual.Payment.ProviderReference));
            annual = await PayPalAttempt(db, fixture.Other);
            Assert.Equal(PaymentStatus.Paid, annual.Payment.Status);
            Assert.Equal(paid.Payment.Subscription.EndsAtUtc, annual.Payment.Subscription.StartsAtUtc);
            Assert.Equal(annual.Payment.Subscription.StartsAtUtc.AddYears(1), annual.Payment.Subscription.EndsAtUtc);
            Assert.Empty(annual.Payment.Subscription.CreditAllocations);
            var renewalReceipt = await member.GetStringAsync(PayPalRoute + "?reference=" + annual.Payment.ProviderReference);
            Assert.Contains("data-paypal-allocated>0</dd>", renewalReceipt);
            Assert.Contains("No credits have been allocated", renewalReceipt);
            clock.Now = new DateTimeOffset(annual.Payment.Subscription.StartsAtUtc.AddMonths(1), TimeSpan.Zero);
            await scope.ServiceProvider.GetRequiredService<SubscriptionPayments>().RefreshAsync(fixture.Other, default);
            annual = await PayPalAttempt(db, fixture.Other);
            Assert.Equal(2, annual.Payment.Subscription.CreditAllocations.Count);
            Assert.All(annual.Payment.Subscription.CreditAllocations, allocation => Assert.Equal(4, allocation.Allocated));
            Assert.False(annual.Payment.Subscription.AutoRenew);
        }
        finally
        {
            await db.Plans.Where(p => p.Code == "PLUS").ExecuteUpdateAsync(s => s.SetProperty(p => p.MonthlyPrice, savedPrice));
        }
    }

    [PayPalIsolatedFact]
    public async Task Phase14H2_PayPal_pending_recovery_expiration_and_simulation_fallback()
    {
        var clock = new ExpertSessionClock();
        await using var fixture = await Fixture.CreateAsync(ready: false, localMode: true, clock: clock);
        var wire = new PayPalWire();
        var failure = new PayPalWriteFailure();

        string priorSimulation;
        await using (var off = PayPalHost(fixture, wire, enabled: false))
        {
            using var start = off.CreateClient();
            using var member = PayPalBrowser(fixture.Other);
            var page = await member.GetStringAsync(PayPalCheckout);
            Assert.DoesNotContain("Pay with PayPal", page);
            Assert.Contains("Continue to simulation", page);
            var token = Field(page, "__RequestVerificationToken");
            Assert.Equal(HttpStatusCode.NotFound, (await PayPalPost(member, PayPalRoute + "/start", token, ("period", "Monthly"))).StatusCode);
            var first = await PayPalPost(member, "/subscription-checkout/quote", token, ("period", "Monthly"));
            priorSimulation = first.Headers.Location!.OriginalString.Split("reference=")[1];
        }

        await using (var on = PayPalHost(fixture, wire, enabled: true, failure))
        {
            using var start = on.CreateClient();
            using var member = PayPalBrowser(fixture.Other);
            using var scope = on.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var token = Field(await member.GetStringAsync(PayPalCheckout), "__RequestVerificationToken");

            async Task<PayPalCheckoutAttempt> NewAttempt() {
                Assert.Equal(HttpStatusCode.Redirect, (await PayPalPost(member, PayPalRoute + "/start", token, ("period", "Monthly"))).StatusCode);
                return await PayPalAttempt(db, fixture.Other);
            }
            async Task Update(string action, PayPalCheckoutAttempt attempt) =>
                Assert.Equal(HttpStatusCode.Redirect, (await PayPalPost(member, PayPalRoute + "/" + action, token,
                    ("reference", attempt.Payment.ProviderReference))).StatusCode);

            using (var another = PayPalBrowser(fixture.OwnerId))
            {
                var otherToken = Field(await another.GetStringAsync(PayPalCheckout), "__RequestVerificationToken");
                wire.DropNextCreateResponse = true;
                await PayPalPost(another, PayPalRoute + "/start", otherToken, ("period", "Monthly"));
                var lost = await PayPalAttempt(db, fixture.OwnerId);
                Assert.Null(lost.OrderId);
                Assert.Equal(PayPalEvidence.Pending, lost.Evidence);
                await PayPalPost(another, PayPalRoute + "/cancel", otherToken, ("reference", lost.Payment.ProviderReference));
                Assert.Null((await PayPalAttempt(db, fixture.OwnerId)).ResolvedAtUtc);
                var remoteOrders = wire.Orders.Count;
                await PayPalPost(another, PayPalRoute + "/start", otherToken, ("period", "Yearly"));
                var recovered = await PayPalAttempt(db, fixture.OwnerId);
                Assert.Equal(remoteOrders, wire.Orders.Count);
                Assert.Equal(lost.PaymentId, recovered.PaymentId);
                Assert.NotNull(recovered.OrderId);
                Assert.Equal(BillingPeriod.Monthly, recovered.Payment.Subscription.BillingPeriod);
                await PayPalPost(another, PayPalRoute + "/cancel", otherToken, ("reference", recovered.Payment.ProviderReference));
            }

            var expired = await NewAttempt();
            clock.Now = clock.Now.AddMinutes(16);
            await Update("capture", expired);
            Assert.Equal(0, wire.Captures);
            using var cancelledGet = await member.GetAsync(PayPalRoute + "/cancel?reference=" + expired.Payment.ProviderReference);
            Assert.Equal(HttpStatusCode.OK, cancelledGet.StatusCode);
            var expiredPage = await cancelledGet.Content.ReadAsStringAsync();
            Assert.Contains("Quote expired", expiredPage);
            Assert.DoesNotContain("/subscription-payment/paypal/capture?", expiredPage);
            Assert.Equal(PaymentStatus.Pending, (await PayPalAttempt(db, fixture.Other)).Payment.Status);
            await Update("cancel", expired);
            Assert.Equal(PaymentStatus.Cancelled, (await PayPalAttempt(db, fixture.Other)).Payment.Status);
            var cancelledPage = await member.GetStringAsync(PayPalRoute + "?reference=" + expired.Payment.ProviderReference);
            Assert.Contains("Checkout cancelled", cancelledPage);
            Assert.DoesNotContain("Payment receipt", cancelledPage);

            foreach (var field in new[] { "merchant", "currency", "amount", "reference" })
            {
                var declinedBefore = wire.Captures;
                var bad = await NewAttempt();
                wire.Orders[bad.OrderId!].Mismatch = field;
                await Update("capture", bad);
                Assert.Equal(declinedBefore, wire.Captures);
                Assert.Equal(PaymentStatus.Pending, (await PayPalAttempt(db, fixture.Other)).Payment.Status);
                await Update("cancel", bad);
            }

            var decline = await NewAttempt();
            wire.Orders[decline.OrderId!].CaptureStatus = "DECLINED";
            await Update("capture", decline);
            Assert.Equal(PaymentStatus.Failed, (await PayPalAttempt(db, fixture.Other)).Payment.Status);
            var declinedPage = await member.GetStringAsync(PayPalRoute + "?reference=" + decline.Payment.ProviderReference);
            Assert.Contains("Payment declined", declinedPage);
            Assert.DoesNotContain("Payment receipt", declinedPage);

            var instrument = await NewAttempt();
            wire.Orders[instrument.OrderId!].DeclineRequest = true;
            await Update("capture", instrument);
            Assert.Equal(PaymentStatus.Failed, (await PayPalAttempt(db, fixture.Other)).Payment.Status);

            using var other = PayPalBrowser(fixture.OwnerId);
            var unsolicitedToken = Field(await other.GetStringAsync(PayPalCheckout), "__RequestVerificationToken");
            await PayPalPost(other, PayPalRoute + "/start", unsolicitedToken, ("period", "Monthly"));
            var unsolicited = await PayPalAttempt(db, fixture.OwnerId);
            wire.Orders[unsolicited.OrderId!].Captured = true;
            await PayPalPost(other, PayPalRoute + "/capture", unsolicitedToken, ("reference", unsolicited.Payment.ProviderReference));
            await PayPalPost(other, PayPalRoute + "/cancel", unsolicitedToken, ("reference", unsolicited.Payment.ProviderReference));
            var held = await PayPalAttempt(db, fixture.OwnerId);
            Assert.Equal(PayPalEvidence.Unverified, held.Evidence);
            Assert.Null(held.ResolvedAtUtc);
            Assert.Null(held.CaptureAuthorizedAtUtc);
            // Remove only the synthetic order and fixture payment so the owner can exercise simulation below.
            await db.Payments.Where(p => p.Id == unsolicited.PaymentId).ExecuteDeleteAsync();
        }

        await using (var on = PayPalHost(fixture, wire, enabled: true, failure))
        {
            using var start = on.CreateClient();
            using var member = PayPalBrowser(fixture.Other);
            using var scope = on.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var token = Field(await member.GetStringAsync(PayPalCheckout), "__RequestVerificationToken");
            async Task<PayPalCheckoutAttempt> NewAttempt()
            {
                Assert.Equal(HttpStatusCode.Redirect, (await PayPalPost(member, PayPalRoute + "/start", token, ("period", "Monthly"))).StatusCode);
                return await PayPalAttempt(db, fixture.Other);
            }
            async Task Update(string action, PayPalCheckoutAttempt attempt) =>
                Assert.Equal(HttpStatusCode.Redirect, (await PayPalPost(member, PayPalRoute + "/" + action, token,
                    ("reference", attempt.Payment.ProviderReference))).StatusCode);

            var late = await NewAttempt();
            var lateOrder = wire.Orders[late.OrderId!];
            lateOrder.DropCaptureResponse = true;
            lateOrder.CaptureStatus = "PENDING";
            await Update("capture", late);
            var pending = await PayPalAttempt(db, fixture.Other);
            Assert.Equal(PayPalCheckoutState.CaptureAuthorized, pending.State);
            Assert.Equal(PayPalEvidence.Pending, pending.Evidence);
            var calls = wire.Captures;
            await Update("check", late);
            await Update("capture", late);
            Assert.Equal(calls, wire.Captures);
            await Update("cancel", late);
            Assert.Null((await PayPalAttempt(db, fixture.Other)).ResolvedAtUtc);
            var pendingPage = await member.GetStringAsync(PayPalRoute + "?reference=" + late.Payment.ProviderReference);
            Assert.Contains("Waiting for payment confirmation", pendingPage);
            Assert.DoesNotContain("Payment receipt", pendingPage);
            Assert.Contains("Check PayPal status", pendingPage);
            if (Environment.GetEnvironmentVariable("SKILLSWAP_14H4C_VISUAL_DIR") is { Length: > 0 })
                await CaptureExpertAsync(member, PayPalRoute + "?reference=" + late.Payment.ProviderReference,
                    "", "PayPalPending", "SKILLSWAP_14H2_BROWSER_SCRIPT");

            lateOrder.CaptureStatus = "COMPLETED";
            lateOrder.BadCaptureAmount = true;
            await Update("check", late);
            Assert.Equal(PayPalCheckoutState.ManualReview, (await PayPalAttempt(db, fixture.Other)).State);
            lateOrder.BadCaptureAmount = false;
            var manualReviewPage = await member.GetStringAsync(PayPalRoute + "?reference=" + late.Payment.ProviderReference);
            Assert.Contains("Pending manual review", manualReviewPage);
            Assert.Contains("Check PayPal status", manualReviewPage);
            Assert.DoesNotContain("Payment receipt", manualReviewPage);
            clock.Now = clock.Now.AddMinutes(16);
            failure.Enabled = true;
            await Update("check", late);
            Assert.Equal(PaymentStatus.Pending, (await PayPalAttempt(db, fixture.Other)).Payment.Status);
            Assert.False(await scope.ServiceProvider.GetRequiredService<PlusEntitlement>().HasAccessAsync(fixture.Other));
            await db.Users.Where(u => u.Id == fixture.Other).ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, AccountStatus.Suspended));
            // Exercise a state change after the request has already passed MVC eligibility.
            await using (var reviewScope = on.Services.CreateAsyncScope())
            {
                var service = reviewScope.ServiceProvider.GetRequiredService<PayPalCheckoutService>();
                Assert.True(await service.ReconcileAsync(fixture.Other, late.Payment.ProviderReference, default));
            }
            var review = await PayPalAttempt(db, fixture.Other);
            Assert.Equal(PayPalCheckoutState.ManualReview, review.State);
            Assert.Equal(PayPalEvidence.Completed, review.Evidence);
            Assert.NotNull(review.CaptureId);
            await db.Users.Where(u => u.Id == fixture.Other).ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, AccountStatus.Active));
            await Update("check", late);
            Assert.Equal(PaymentStatus.Paid, (await PayPalAttempt(db, fixture.Other)).Payment.Status);
            Assert.Equal(clock.Now.UtcDateTime, (await PayPalAttempt(db, fixture.Other)).Payment.Subscription.StartsAtUtc);

            var unresolved = await NewAttempt();
            var uncertain = wire.Orders[unresolved.OrderId!];
            uncertain.CaptureStatus = "PENDING";
            await Update("capture", unresolved);
        }

        await using (var off = PayPalHost(fixture, wire, enabled: false))
        {
            using var start = off.CreateClient();
            using var member = PayPalBrowser(fixture.Other);
            var token = Field(await member.GetStringAsync(PayPalCheckout), "__RequestVerificationToken");
            Assert.Equal(HttpStatusCode.BadRequest, (await PayPalPost(member, "/subscription-payment/process", token,
                ("reference", priorSimulation), ("outcome", "Success"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PayPalPost(member, "/subscription-checkout/quote", token,
                ("period", "Monthly"))).StatusCode);
            using var cleanMember = PayPalBrowser(fixture.OwnerId);
            var cleanToken = Field(await cleanMember.GetStringAsync(PayPalCheckout), "__RequestVerificationToken");
            var quote = await PayPalPost(cleanMember, "/subscription-checkout/quote", cleanToken, ("period", "Monthly"));
            Assert.Equal(HttpStatusCode.Redirect, quote.StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await PayPalPost(cleanMember, "/subscription-payment/process", cleanToken,
                ("reference", quote.Headers.Location!.OriginalString.Split("reference=")[1]), ("outcome", "Success"))).StatusCode);
        }
    }

    private static WebApplicationFactory<Program> PayPalHost(Fixture fixture, PayPalWire wire, bool enabled,
        PayPalWriteFailure? failure = null)
    {
        var host = fixture.Host.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Payments:EnableSimulation"] = "true", ["Payments:PayPalSandbox:Enabled"] = enabled.ToString(),
                ["Payments:PayPalSandbox:ClientId"] = "fake-client", ["Payments:PayPalSandbox:ClientSecret"] = "fake-secret",
                ["Payments:PayPalSandbox:MerchantId"] = "MOCKMERCHANT", ["Logging:LogLevel:Default"] = "Warning"
            }));
            builder.ConfigureTestServices(services =>
            {
                // The controlled payment clock must not drive background jobs for other isolated fixtures.
                services.RemoveAll<IHostedService>();
                services.AddScoped(sp => new PayPalSandboxClient(new HttpClient(wire, disposeHandler: false)
                    { BaseAddress = PayPalSandboxOptions.Api }, sp.GetRequiredService<IOptions<PayPalSandboxOptions>>()));
                if (failure is not null)
                    services.AddDbContext<ApplicationDbContext>(options => options.AddInterceptors(failure));
            });
        });
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 7186, listen => listen.UseHttps()));
        return host;
    }

    private static HttpClient PayPalBrowser(Guid? member = null, bool admin = false)
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        }) { BaseAddress = new Uri(PayPalSandboxOptions.Origin) };
        if (member is Guid user) client.DefaultRequestHeaders.Add(admin ? "X-Synthetic-Admin" : "X-Synthetic-Member", user.ToString());
        return client;
    }

    private static Task<HttpResponseMessage> PayPalPost(HttpClient browser, string path, string token,
        params (string Name, string Value)[] values) => browser.PostAsync(path, new FormUrlEncodedContent(
        values.Select(v => KeyValuePair.Create(v.Name, v.Value)).Append(KeyValuePair.Create("__RequestVerificationToken", token))));

    private static Task<PayPalCheckoutAttempt> PayPalAttempt(ApplicationDbContext db, Guid member) =>
        db.Set<PayPalCheckoutAttempt>().AsNoTracking().Include(a => a.Payment).ThenInclude(p => p.Subscription)
            .ThenInclude(s => s.CreditAllocations).Where(a => a.UserId == member)
            .OrderByDescending(a => a.PaymentId).FirstAsync();

    private sealed class PayPalWriteFailure : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result,
            CancellationToken cancellationToken = default)
        {
            if (Enabled && data.Context!.ChangeTracker.Entries<PayPalCheckoutAttempt>().Any(a =>
                a.Entity.State == PayPalCheckoutState.Resolved && a.Entity.Evidence == PayPalEvidence.Completed))
            {
                Enabled = false;
                throw new DbUpdateException("Synthetic PayPal commit failure.");
            }
            return base.SavedChangesAsync(data, result, cancellationToken);
        }
    }

    private sealed class PayPalWire : HttpMessageHandler
    {
        public ConcurrentDictionary<string, MockOrder> Orders { get; } = new();
        private readonly ConcurrentDictionary<string, string> createIds = new();
        public bool DropNextCreateResponse { get; set; }
        private int captures;
        public int Captures => captures;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("api-m.sandbox.paypal.com", request.RequestUri!.Host);
            var path = request.RequestUri.AbsolutePath;
            if (path == "/v1/oauth2/token")
                return Reply(new { access_token = "synthetic-only" });
            if (path == "/v2/checkout/orders")
            {
                var key = request.Headers.GetValues("PayPal-Request-Id").Single();
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var unit = body.RootElement.GetProperty("purchase_units")[0];
                var reference = unit.GetProperty("custom_id").GetString()!;
                var value = unit.GetProperty("amount").GetProperty("value").GetString()!;
                var id = createIds.GetOrAdd(key, _ => "ORDER" + Guid.NewGuid().ToString("N"));
                var created = Orders.GetOrAdd(id, _ => new MockOrder(id, reference, value));
                if (DropNextCreateResponse)
                {
                    DropNextCreateResponse = false;
                    throw new HttpRequestException("Synthetic lost order creation response.");
                }
                return Render(created, created: true);
            }
            var order = Orders[path.Split('/')[4]];
            if (request.Method == HttpMethod.Post)
            {
                Assert.EndsWith("/capture", path);
                Assert.True(Guid.TryParse(request.Headers.GetValues("PayPal-Request-Id").Single(), out _));
                Interlocked.Increment(ref captures);
                if (order.DeclineRequest)
                    return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                    {
                        Content = JsonContent.Create(new { name = "UNPROCESSABLE_ENTITY",
                            details = new[] { new { issue = "INSTRUMENT_DECLINED" } } })
                    };
                order.Captured = true;
                if (order.DropCaptureResponse) throw new HttpRequestException("Synthetic timeout after provider handled capture.");
            }
            return Render(order);
        }

        private static HttpResponseMessage Render(MockOrder o, bool created = false) => Reply(new
        {
            id = o.Id, intent = "CAPTURE",
            status = created ? "PAYER_ACTION_REQUIRED" : o.Captured ? "COMPLETED" : "APPROVED",
            links = new[] { new { rel = "payer-action", href = "https://www.sandbox.paypal.com/checkoutnow?token=" + o.Id } },
            purchase_units = new[] { new {
                custom_id = o.Mismatch == "reference" ? "foreign" : o.Reference,
                payee = new { merchant_id = o.Mismatch == "merchant" ? "OTHER" : "MOCKMERCHANT" },
                amount = new { currency_code = o.Mismatch == "currency" ? "EUR" : "USD", value = o.Mismatch == "amount" ? "0.99" : o.Value },
                payments = new { captures = o.Captured ? new[] { new { id = "CAPTURE"+o.Id, status = o.CaptureStatus,
                    amount = new { currency_code = "USD", value = o.BadCaptureAmount ? "0.01" : o.Value }, final_capture = true } } : null }
            } }
        });
        private static HttpResponseMessage Reply(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }

    private sealed class MockOrder(string id, string reference, string value)
    {
        public string Id { get; } = id;
        public string Reference { get; } = reference;
        public string Value { get; } = value;
        public decimal Amount => decimal.Parse(Value, System.Globalization.CultureInfo.InvariantCulture);
        public string? Mismatch { get; set; }
        public string CaptureStatus { get; set; } = "COMPLETED";
        public bool Captured { get; set; }
        public bool DeclineRequest { get; set; }
        public bool BadCaptureAmount { get; set; }
        public bool DropCaptureResponse { get; set; }
    }
}

