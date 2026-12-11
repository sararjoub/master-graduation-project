using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[Authorize(Policy = SecurityPolicies.CompleteProfile)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("subscription-payment/paypal")]
public sealed class PayPalCheckoutController(PayPalCheckoutService checkout, IOptions<PayPalSandboxOptions> options,
    TimeProvider clock) : Controller
{
    private Guid MemberId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost("start"), EnableRateLimiting("subscription-payment")]
    public async Task<IActionResult> Start(BillingPeriod period, CancellationToken ct)
    {
        if (!options.Value.IsAvailable(Request)) return NotFound();
        if (User.IsInRole("Admin")) return Forbid();
        if (!ModelState.IsValid || !Enum.IsDefined(period)) return BadRequest();
        var attempt = await checkout.StartAsync(MemberId, period, ct);
        if (attempt.Redirect is not null) return Redirect(attempt.Redirect);
        return attempt.Reference is null ? StatusCode(503) : GoToPayment(attempt.Reference);
    }

    [HttpGet("return")]
    [HttpGet("cancel")]
    [HttpGet("")]
    public async Task<IActionResult> Payment(string reference, string? token, bool checkedStatus, CancellationToken ct)
    {
        if (!options.Value.IsAvailable(Request)) return NotFound();
        if (User.IsInRole("Admin")) return Forbid();
        var attempt = await checkout.FindAsync(MemberId, reference, ct, includeAllocations: true);
        if (attempt is null || (token is not null && token != attempt.OrderId)) return NotFound();
        ViewData["Expired"] = SubscriptionPayments.QuoteExpired(attempt.Payment, clock.GetUtcNow().UtcDateTime);
        ViewData["BuyerReturned"] = Request.Path.Value?.EndsWith("/return", StringComparison.OrdinalIgnoreCase) == true;
        ViewData["BuyerCancelled"] = Request.Path.Value?.EndsWith("/cancel", StringComparison.OrdinalIgnoreCase) == true;
        ViewData["CheckedStatus"] = checkedStatus;
        return View("~/Views/Membership/PayPalPayment.cshtml", attempt);
    }

    [HttpPost("capture"), EnableRateLimiting("subscription-payment")]
    public Task<IActionResult> Capture(string reference, CancellationToken ct) =>
        UpdateAsync(reference, checkout.CaptureAsync, ct);

    [HttpPost("check"), EnableRateLimiting("subscription-payment")]
    public Task<IActionResult> Check(string reference, CancellationToken ct) =>
        UpdateAsync(reference, checkout.ReconcileAsync, ct);

    [HttpPost("cancel"), EnableRateLimiting("subscription-payment")]
    public Task<IActionResult> Cancel(string reference, CancellationToken ct) =>
        UpdateAsync(reference, checkout.CancelAsync, ct);

    private async Task<IActionResult> UpdateAsync(string reference,
        Func<Guid, string, CancellationToken, Task<bool>> operation, CancellationToken ct)
    {
        if (!options.Value.IsAvailable(Request)) return NotFound();
        if (User.IsInRole("Admin")) return Forbid();
        try
        {
            return await operation(MemberId, reference, ct) ? GoToPayment(reference, true) : NotFound();
        }
        catch (DbUpdateException)
        {
            // The durable attempt can be checked again without issuing another capture.
            return GoToPayment(reference, true);
        }
    }

    private IActionResult GoToPayment(string reference, bool checkedStatus = false) =>
        LocalRedirect(QueryString.Create(new Dictionary<string, string?>
        {
            ["reference"] = reference, ["checkedStatus"] = checkedStatus ? "true" : null,
            ["lang"] = Request.Query["lang"] == "ar" ? "ar" : "en",
            ["theme"] = Request.Query["theme"] == "dark" ? "dark" : "light"
        }).ToUriComponent().Insert(0, "/subscription-payment/paypal"));
}

