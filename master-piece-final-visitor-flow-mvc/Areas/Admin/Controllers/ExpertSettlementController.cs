using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Policy = ExpertReviewRequirement.Policy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExpertSettlementController(ExpertSettlementService settlement, ApplicationDbContext db, TimeProvider clock) : Controller
{
    [HttpGet("/Admin/admin-html/expert-settlement.html")]
    public async Task<IActionResult> Index(long? bookingId, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        ViewData["SettlementNow"] = clock.GetUtcNow();
        var rows = await settlement.ReviewQueueAsync(bookingId, ct);
        if (bookingId.HasValue)
        {
            if (rows.Count == 0) return NotFound();
            ViewData["SettlementEvidence"] = await db.Set<ExpertAttendanceIndicator>().AsNoTracking()
                .Where(a => a.ExpertBookingId == bookingId.Value).OrderBy(a => a.ReceivedAtUtc).ToListAsync(ct);
            ViewData["ExpertParticipant"] = await db.Set<ExpertBooking>().Where(b => b.Id == bookingId.Value)
                .Select(b => b.Session.LearningRequest.TeacherId).SingleAsync(ct);
        }
        return View("~/Views/Admin/ExpertSettlement.cshtml", rows);
    }

    [HttpPost("/Admin/expert-settlement/{id:long}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(long id, string? decision, string? reason, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var admin)) return Forbid();
        var feedback = await settlement.ResolveAsync(id, admin, decision, reason, ct);
        if (feedback is null) return NotFound();
        TempData["ExpertSettlementFeedback"] = feedback;
        return RedirectToAction(nameof(Index), new { bookingId = id });
    }
}
