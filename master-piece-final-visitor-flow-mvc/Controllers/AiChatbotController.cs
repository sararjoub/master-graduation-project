using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

public sealed class AiChatbotController(DefenseDemoMode defenseDemo) : Controller
{
    [HttpPost("/ai-chatbot/reply"), AllowAnonymous, ValidateAntiForgeryToken]
    [EnableRateLimiting("gemini-chatbot"), RequestSizeLimit(64 * 1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Reply([FromBody] ChatbotRequest? request, CancellationToken cancellationToken)
    {
        if (defenseDemo.Enabled) return NotFound();
        if (User.Identity?.IsAuthenticated == true && (!User.IsInRole("Member") || User.IsInRole("Admin")))
            return StatusCode(403);
        if (!ModelState.IsValid) return BadRequest(new ChatbotResult(Error: "invalid"));

        var chatbot = HttpContext.RequestServices.GetRequiredService<GeminiChatbotService>();
        var knowledge = HttpContext.RequestServices.GetRequiredService<ChatbotPlatformKnowledge>();
        var result = await chatbot.ReplyAsync(request,
            (question, language, token) => knowledge.ForTextAsync(Request, question, language, token), cancellationToken);
        return result.Error switch
        {
            null => Ok(result),
            "invalid" or "sensitive" => BadRequest(result),
            "restricted" => StatusCode(403, result),
            "rate" or "quota" => StatusCode(429, result),
            "timeout" => StatusCode(504, result),
            _ => StatusCode(503, result)
        };
    }
}

