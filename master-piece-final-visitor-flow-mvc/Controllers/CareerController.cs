using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[Authorize(Policy = SecurityPolicies.CompleteProfile)]
public class CareerController(AcademicPathGenerationService generation) : Controller
{
    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static string Language(string? lang) => lang == "ar" ? "ar" : "en";

    [HttpGet("/AI.html")]
    public IActionResult Assistant(string? lang, string? theme, string? wave) =>
        RedirectToAction(nameof(CareerPathSetup), new { lang, theme, wave });

    [HttpGet("/career-path.html")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CareerPath(string? lang, long? completed, CancellationToken ct)
    {
        var timeline = await generation.TimelineAsync(UserId, Language(lang), ct, completed);
        return completed.HasValue && timeline.Path is null ? NotFound() : View(timeline);
    }

    [HttpPost("/career-path/complete"), ValidateAntiForgeryToken]
    [RequestFormLimits(ValueCountLimit = 8, ValueLengthLimit = 1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Complete(long id, bool confirmed, string? lang, string? theme, string? wave,
        CancellationToken ct)
    {
        if (!ModelState.IsValid || id <= 0) return BadRequest();
        if (!confirmed)
        {
            TempData["AcademicProgressError"] = "confirm";
            return RedirectToAction(nameof(CareerPath), new { lang, theme, wave });
        }

        var result = await generation.CompleteStageAsync(UserId, id, ct);
        if (result.Error == "missing") return NotFound();
        if (result.Error is not null) TempData["AcademicProgressError"] = result.Error;
        if (result.Changed) TempData["AcademicCompletedStage"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return RedirectToAction(nameof(CareerPath), new { completed = result.CompletedPathId, lang, theme, wave });
    }

    [HttpGet("/learning-journey.html")]
    public IActionResult LearningJourney(string? lang, string? theme, string? wave) =>
        RedirectToAction(generation.Enabled && !generation.AcceptanceEnabled ? nameof(CareerPathSetup) : nameof(CareerPath),
            new { lang, theme, wave });

    [HttpGet("/career-path/start/{id:long}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> StartLearning(long id, string? lang, string? theme, string? wave, CancellationToken ct)
    {
        var stage = await generation.StartStageAsync(UserId, id, ct);
        if (stage.Slug is null) return NotFound();
        if (stage.RequiresPlus) return RedirectToAction("SkillDetails", "Skills", new { slug = stage.Slug, lang, theme, wave });
        return RedirectToAction("SkillPartners", "Skills", new { skillSlug = stage.Slug, lang, theme, wave });
    }

    [HttpGet("/learning-paths.html")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Saved(long? id, long? before, CancellationToken ct)
    {
        if (!generation.AcceptanceEnabled) return NotFound();
        var history = await generation.SavedAsync(UserId, id, before, ct);
        return history is null ? NotFound() : View(history);
    }

    [HttpPost("/career-path/accept"), ValidateAntiForgeryToken, EnableRateLimiting("academic-path-acceptance")]
    [RequestFormLimits(ValueCountLimit = 10, ValueLengthLimit = 1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Accept(Guid id, long? expectedActiveId, bool confirmReplacement,
        string? lang, string? theme, string? wave, CancellationToken ct)
    {
        if (!generation.AcceptanceEnabled) return NotFound();
        if (!ModelState.IsValid || id == Guid.Empty) return BadRequest();
        var result = await generation.AcceptAsync(UserId, id, expectedActiveId, confirmReplacement, ct);
        if (result.PathId.HasValue)
        {
            TempData["AcademicPathSaved"] = true;
            return RedirectToAction(nameof(CareerPath), new { lang, theme, wave });
        }

        TempData["AcademicAcceptanceError"] = result.Error;
        return RedirectToAction(nameof(CareerPathPreview), new { id, lang, theme, wave });
    }

    [HttpGet("/career-path-preview.html")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CareerPathPreview(Guid? id, string? lang, string? theme, string? wave, CancellationToken ct)
    {
        if (id is Guid key && await generation.PreviewAsync(UserId, key, ct) is { } preview) return View(preview);
        if (id.HasValue) TempData["AcademicPathError"] = "missing";
        return RedirectToAction(nameof(CareerPathSetup), new { lang, theme, wave });
    }

    [HttpGet("/career-path-setup.html")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CareerPathSetup(Guid? edit, string? lang, bool broaden, CancellationToken ct)
    {
        var preview = edit is Guid key ? await generation.PreviewAsync(UserId, key, ct) : null;
        var error = edit.HasValue && preview is null ? "missing" : TempData["AcademicPathError"] as string;
        var input = preview?.Data.Input ?? new();
        if (broaden && preview is not null) input.SubCategoryId = null;
        return View(await generation.SetupAsync(input, Language(lang), error, ct));
    }

    [HttpPost("/career-path/generate"), ValidateAntiForgeryToken, EnableRateLimiting("academic-path-generation")]
    [RequestFormLimits(ValueCountLimit = 30, ValueLengthLimit = 1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Generate([FromForm] AcademicPathInput input, string? lang, string? theme,
        string? wave, CancellationToken ct)
    {
        lang = Language(lang);
        if (!ModelState.IsValid || input.Level is not SkillLevel level || !Enum.IsDefined(level))
            return View(nameof(CareerPathSetup), await generation.SetupAsync(input, lang, "input", ct));
        var result = await generation.GenerateAsync(UserId, input, lang, ct);
        if (result.Id is Guid id) return RedirectToAction(nameof(CareerPathPreview), new { id, lang, theme, wave });
        return View(nameof(CareerPathSetup), await generation.SetupAsync(input, lang, result.Error, ct));
    }

    [HttpPost("/career-path/regenerate"), ValidateAntiForgeryToken, EnableRateLimiting("academic-path-generation")]
    [RequestFormLimits(ValueCountLimit = 8, ValueLengthLimit = 1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Regenerate(Guid id, string? lang, string? theme, string? wave, CancellationToken ct)
    {
        var preview = await generation.PreviewAsync(UserId, id, ct);
        if (preview is null)
        {
            TempData["AcademicPathError"] = "missing";
            return RedirectToAction(nameof(CareerPathSetup), new { lang, theme, wave });
        }

        return await Generate(preview.Data.Input, lang ?? preview.Data.Lang, theme, wave, ct);
    }
}
