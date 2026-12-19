using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SkillsSwap.Services;
using SkillsSwap.Security;

namespace SkillsSwap.Controllers;

[Authorize(Policy = SecurityPolicies.ActiveMember, Roles = "Member")]
[EnableRateLimiting("gemini-live")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GeminiLiveController(DefenseDemoMode defenseDemo) : Controller
{
    [HttpPost("/ai-chatbot/live/ticket"), ValidateAntiForgeryToken]
    public IActionResult Ticket([FromForm] bool captions, [FromForm] bool consent)
    {
        var live = GetLive();
        if (live is null) return NotFound();
        if (!consent || !live.AllowsOrigin(Request)) return BadRequest();

        var ticket = live.IssueTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, captions);
        return ticket is null ? StatusCode(429) : Json(new { ticket });
    }

    [Route("/ai-chatbot/live/socket")]
    public async Task<IActionResult> Connect()
    {
        var live = GetLive();
        if (live is null) return NotFound();
        if (!live.AllowsOrigin(Request) || !HttpContext.WebSockets.IsWebSocketRequest)
            return BadRequest();

        var protocols = HttpContext.WebSockets.WebSocketRequestedProtocols;
        if (protocols.Count != 2 || protocols[0] != "skillswap.live" ||
            !live.ConsumeTicket(protocols[1], User.FindFirstValue(ClaimTypes.NameIdentifier)!, out var captions))
            return StatusCode(403);

        var lease = live.TryStart();
        if (lease.Error is { } error)
        {
            using var rejected = await HttpContext.WebSockets.AcceptWebSocketAsync("skillswap.live");
            await GeminiLiveService.CloseAsync(rejected, error);
            return new EmptyResult();
        }

        using (lease)
        {
            var knowledge = HttpContext.RequestServices.GetRequiredService<ChatbotPlatformKnowledge>();
            var context = await knowledge.ForLiveAsync(Request, HttpContext.RequestAborted);
            using var socket = await HttpContext.WebSockets.AcceptWebSocketAsync("skillswap.live");
            await live.RunAsync(socket, captions, context, knowledge.SearchPublicCatalogueAsync, HttpContext.RequestAborted);
        }

        return new EmptyResult();
    }

    private GeminiLiveService? GetLive()
    {
        if (defenseDemo.Enabled || User.IsInRole("Admin") ||
            string.IsNullOrEmpty(User.FindFirstValue(ClaimTypes.NameIdentifier)))
            return null;

        var live = HttpContext.RequestServices.GetService<GeminiLiveService>();
        return live?.Available == true ? live : null;
    }
}
