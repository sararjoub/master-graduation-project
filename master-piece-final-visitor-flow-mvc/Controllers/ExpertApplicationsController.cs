using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

// Runs before antiforgery reads a multipart form. The service independently enforces this boundary.
public sealed class RequireExpertUploadAttribute : Attribute, IAsyncAuthorizationFilter, IOrderedFilter
{
    public int Order => -1000;
    public const string UnavailableMessage = "Document submission is temporarily unavailable. Your existing applications remain accessible.";
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (ExpertMemberWorkflow.MemberId(http.User) is not Guid member ||
            !await http.RequestServices.GetRequiredService<ExpertMemberQueries>().CanOpenFormAsync(member, http.RequestAborted))
        {
            context.Result = new LocalRedirectResult("/ExpertApplications/Apply");
            return;
        }

        if (!context.HttpContext.RequestServices.GetRequiredService<IExpertUploadReadiness>().IsAvailable)
            context.Result = new ContentResult { StatusCode = StatusCodes.Status503ServiceUnavailable, Content = UnavailableMessage };
    }
}

[Authorize(Policy = SecurityPolicies.CompleteProfile)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExpertApplicationsController(ExpertMemberQueries queries, ExpertMemberWorkflow workflow,
    ExpertDocumentService documents) : Controller
{
    private Guid Owner => ExpertMemberWorkflow.MemberId(User)!.Value;

    [HttpGet("/apply-expert.html")]
    public async Task<IActionResult> Apply(int? skillId, CancellationToken ct)
    {
        var model = (await queries.FormAsync(Owner, null, null, ct))!;
        if (skillId.HasValue && model.Skills.Any(s => s.Id == skillId)) model.Input.SkillId = skillId.Value;
        return View("Apply", model);
    }

    [HttpGet("/my-expert-applications.html")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await queries.ListAsync(Owner, ct));

    [HttpGet("/expert-applications/{id:int}")]
    public async Task<IActionResult> Details(int id, CancellationToken ct) =>
        await queries.DetailsAsync(Owner, id, ct) is { } model ? View(model) : NotFound();

    [HttpGet("/expert-applications/{id:int}/resubmit")]
    public async Task<IActionResult> Resubmit(int id, CancellationToken ct)
    {
        var model = await queries.FormAsync(Owner, id, null, ct);
        if (model is null) return NotFound();
        if (!model.HasPlus || model.Skills.Count == 0) return View("Apply", model);
        var option = model.Skills.SingleOrDefault(s => s.Id == model.Input.SkillId);
        if (option is null || !ExpertApplicationRules.CanTransition(option.Status, ExpertApplicationEventType.Resubmitted, null))
            return RedirectToAction(nameof(Details), new { id });
        return View("Apply", model);
    }

    [HttpPost("/apply-expert.html"), ValidateAntiForgeryToken, RequireExpertUpload]
    [EnableRateLimiting("expert-member-write")]
    [RequestSizeLimit(ExpertDocumentOptions.MaxMultipartBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ExpertDocumentOptions.MaxMultipartBytes)]
    public async Task<IActionResult> Submit(ExpertApplicationInput input, IFormFile? cv, List<IFormFile> evidence,
        CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            // Reject extra file parts rather than silently ignoring them.
            var form = await Request.ReadFormAsync(ct);
            if (cv is null || evidence.Count is < 1 or > 3 || form.Files.Count != evidence.Count + 1)
                ModelState.AddModelError(string.Empty, "Select one CV and one to three evidence PDFs.");
            else
            {
                var files = new List<ExpertDocumentUpload> { Upload(cv, ExpertDocumentType.Cv) };
                files.AddRange(evidence.Select(file => Upload(file, ExpertDocumentType.Qualification)));
                var result = await workflow.SubmitAsync(User, input, files, ct);
                if (result.Status == ExpertWriteStatus.Saved)
                {
                    TempData["ExpertMessage"] = "Your application was submitted for review.";
                    return RedirectToAction(nameof(Details), new { id = result.ApplicationId });
                }
                if (result.Status == ExpertWriteStatus.Conflict)
                {
                    TempData["ExpertMessage"] = "The application changed. Review its current status before trying again.";
                    return result.ApplicationId.HasValue ? RedirectToAction(nameof(Details), new { id = result.ApplicationId }) :
                        RedirectToAction(nameof(Index));
                }
                ModelState.AddModelError(string.Empty, result.Status switch
                {
                    ExpertWriteStatus.Unavailable when result.Failure == ExpertSubmissionFailure.Storage =>
                        $"Private document storage is temporarily unavailable. Select the PDFs again when you retry. Reference: {result.StorageCode}.",
                    ExpertWriteStatus.Unavailable when result.Failure == ExpertSubmissionFailure.Persistence =>
                        "We could not confirm that your application was saved. Check My expert applications before retrying.",
                    ExpertWriteStatus.Unavailable => RequireExpertUploadAttribute.UnavailableMessage,
                    ExpertWriteStatus.Ineligible => "An active Plus membership and an eligible teaching skill are required.",
                    _ => result.ValidationMessage ?? "Check the required text, links and PDF requirements, then select your files again."
                });
            }
        }
        var formModel = (await queries.FormAsync(Owner, null, input, ct))!;
        return View("Apply", formModel);
    }

    [HttpPost("/expert-applications/{id:int}/withdraw"), ValidateAntiForgeryToken]
    [EnableRateLimiting("expert-member-write")]
    public async Task<IActionResult> Withdraw(int id, string? version, CancellationToken ct)
    {
        var result = await workflow.WithdrawAsync(User, id, version, ct);
        if (result.Status == ExpertWriteStatus.NotFound) return NotFound();
        TempData["ExpertMessage"] = result.Status == ExpertWriteStatus.Saved
            ? "Application withdrawn." : "The application changed. Review its current status.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet("/expert-applications/documents/{id:guid}")]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var download = await documents.OpenAsync(id, User, ct, ownerOnly: true);
        if (download is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        return File(download.Content, download.ContentType, download.FileName);
    }

    private static ExpertDocumentUpload Upload(IFormFile file, ExpertDocumentType type) =>
        new(type, file.FileName, file.ContentType, file.OpenReadStream);
}
