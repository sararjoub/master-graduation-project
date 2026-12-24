using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[Authorize(Policy = SecurityPolicies.CompleteProfile)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExpertBookingsController(ExpertBookingService bookings) : Controller
{
    private Guid MemberId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    [HttpGet("/expert-booking.html")]
    public async Task<IActionResult> Choose(Guid? expertId, int? skillId, DateTimeOffset? start, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        if (!expertId.HasValue && !skillId.HasValue) return View("~/Views/Sessions/ExpertBooking.cshtml");
        if (!expertId.HasValue || !skillId.HasValue) return NotFound();
        var page = await bookings.PreviewAsync(MemberId, expertId.Value, skillId.Value, start, ct);
        if (page is null) return NotFound();
        if (start.HasValue && page.Selected is null) ViewData["BookingError"] = "That time is no longer available.";
        return View("~/Views/Sessions/ExpertBooking.cshtml", page);
    }

    [HttpPost("/expert-booking/confirm"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(ExpertBookingInput input, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var result = await bookings.ConfirmAsync(MemberId, input, ct);
        if (result.Id is long id)
            return RedirectToAction(nameof(Confirmed), new { id });
        TempData["ExpertBookingError"] = result.Error;
        return RedirectToAction(nameof(Choose), new { expertId = input.ExpertId, skillId = input.SkillId, start = input.Start?.ToString("O") });
    }

    [HttpPost("/expert-booking/{id:long}/review"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(long id, int rating, string? comment, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var feedback = await bookings.ReviewAsync(MemberId, id, rating, comment, ct);
        if (feedback is null) return NotFound();
        TempData["ExpertReviewFeedback"] = feedback;
        return Redirect("/Sessions/Sessions#expert-sessions");
    }

    [HttpPost("/expert-booking/{id:long}/dispute"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Dispute(long id, string? reason,
        [FromServices] ExpertSettlementService settlement, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var feedback = await settlement.DisputeAsync(id, MemberId, reason, ct);
        if (feedback is null) return NotFound();
        TempData["ExpertDisputeFeedback"] = feedback;
        return Redirect("/Sessions/Sessions#expert-sessions");
    }

    [HttpPost("/expert-booking/{id:long}/demo-advance"), ValidateAntiForgeryToken]
    public async Task<IActionResult> DemoAdvance(long id, string? step,
        [FromServices] DefenseDemoSessionService demonstration, CancellationToken ct)
    {
        if (step is not ("end" or "settle")) return BadRequest();
        var feedback = await demonstration.AdvanceAsync(id, MemberId, step == "settle", ct);
        if (feedback is null) return NotFound();
        TempData["DefenseDemoFeedback"] = feedback;
        return Redirect("/Sessions/Sessions#expert-sessions");
    }

    [HttpGet("/expert-booking/confirmed/{id:long}")]
    public async Task<IActionResult> Confirmed(long id, CancellationToken ct)
    {
        var receipt = await bookings.ReceiptAsync(MemberId, id, ct);
        return receipt is null ? NotFound() : View("~/Views/Sessions/ExpertBookingConfirmed.cshtml", receipt);
    }
}
