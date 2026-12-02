using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SkillsSwap.Services;
using SkillsSwap.Models;
using SkillsSwap.Security;

namespace SkillsSwap.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Policy = ExpertReviewRequirement.Policy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExpertApplicationsController(ExpertAdminQueries queries, ExpertAdminReview review,
    ExpertDocumentService documents, ILogger<ExpertApplicationsController> logger) : Controller
{
    [HttpGet("/Admin/admin-html/expert-applications.html")]
    public async Task<IActionResult> Index([FromQuery] ExpertAdminFilter filter, CancellationToken ct) =>
        View("~/Views/Admin/ExpertApplications.cshtml", await queries.ListAsync(filter, ct));

    [HttpGet("/Admin/admin-html/expert-application.html")]
    public async Task<IActionResult> Details(int id, int? revision, CancellationToken ct) =>
        await queries.DetailsAsync(id, revision, ct) is { } model ? View("~/Views/Admin/ExpertApplicationDetails.cshtml", model) : NotFound();

    [HttpPost("/Admin/expert-applications/decision"),ValidateAntiForgeryToken]
    public Task<IActionResult> Decide(int id, ExpertReviewInput input, CancellationToken ct) => ApplyDecision(id, input, false, ct);

    [HttpPost("/Admin/expert-applications/revoke"), ValidateAntiForgeryToken]
    public Task<IActionResult> Revoke(int id, ExpertReviewInput input, CancellationToken ct) => ApplyDecision(id, input, true, ct);

    [HttpGet("/Admin/expert-applications/documents/{id:guid}")]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var file = await documents.OpenAsync(id, User, ct);
        logger.LogInformation("Expert document review access {DocumentId} by {ReviewerId}: {Allowed}",
            id, ExpertMemberWorkflow.MemberId(User), file is not null);
        if (file is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }

    private async Task<IActionResult> ApplyDecision(int id, ExpertReviewInput input, bool revoke, CancellationToken ct)
    {
        var result = ModelState.IsValid ? await review.DecideAsync(User, id, input, revoke, ct) : ExpertReviewResult.Invalid;
        if (result == ExpertReviewResult.NotFound) return NotFound();
        TempData[result == ExpertReviewResult.Saved ? "ExpertReviewSuccess" : "ExpertReviewError"] = result switch
        {
            ExpertReviewResult.Saved => "The decision was recorded.",
            ExpertReviewResult.Conflict => "The application changed. Review the current revision before deciding again.",
            ExpertReviewResult.DocumentsUnavailable => "Approval requires a complete current revision with all required PDFs validated, scanned and available.",
            ExpertReviewResult.Invalid => "Check the decision, confirmation and reason. Required reasons must be 10 to 1,500 characters.",
            _ => "The decision could not be confirmed. Reload the application before trying again."
        };
        return RedirectToAction(nameof(Details), new { id });
    }
}
