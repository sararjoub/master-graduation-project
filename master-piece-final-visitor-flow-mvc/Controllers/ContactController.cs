using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ContactController(ContactMessagesService messages, UserManager<ApplicationUser> users,
    DefenseDemoMode demo, ILogger<ContactController> logger) : Controller
{
    public const string RatePolicy = "contact-submission";
    private const string Received = "ContactMessageReceived";
    private static readonly EmailAddressAttribute EmailValidator = new();

    [HttpGet("/contact.html")]
    public async Task<IActionResult> Index()
    {
        if (demo.Enabled) return NotFound();
        var input = new ContactSubmissionViewModel { SubmissionId = Guid.NewGuid() };
        if (User.Identity?.IsAuthenticated == true)
        {
            var member = await GetMemberAsync();
            if (member is null) return Forbid();
            input.FullName = CaptureName(member.FullName);
            input.Email = member.Email;
            ViewData["ContactMember"] = true;
        }
        ViewData["ContactReceived"] = TempData[Received] is true;
        return View(input);
    }

    [HttpPost("/contact.html"), ValidateAntiForgeryToken, RequestSizeLimit(48 * 1024)]
    [EnableRateLimiting(RatePolicy)]
    public async Task<IActionResult> Submit(ContactSubmissionViewModel input, CancellationToken ct)
    {
        if (demo.Enabled) return NotFound();
        ApplicationUser? member = null;
        if (User.Identity?.IsAuthenticated == true)
        {
            member = await GetMemberAsync();
            if (member is null) return Forbid();
            ViewData["ContactMember"] = true;
            ModelState.Remove(nameof(input.FullName));
            ModelState.Remove(nameof(input.Email));
        }

        input.FullName = (member is null ? input.FullName : CaptureName(member.FullName))?.Trim();
        input.Email = (member is null ? input.Email : member.Email)?.Trim();
        input.Subject = input.Subject?.Trim();
        input.Message = input.Message?.Trim();

        CheckText(nameof(input.FullName), input.FullName, 100);
        CheckText(nameof(input.Email), input.Email, 254);
        if (!EmailValidator.IsValid(input.Email))
            Error(nameof(input.Email), "Enter a valid email address.", "أدخل بريدًا إلكترونيًا صالحًا.");
        CheckText(nameof(input.Subject), input.Subject, 150);
        CheckText(nameof(input.Message), input.Message, 3000);

        if (input.Category is not { } category || !Enum.IsDefined(category) || ModelState[nameof(input.Category)]?.Errors.Count > 0)
        {
            ModelState.Remove(nameof(input.Category));
            Error(nameof(input.Category), "Choose one of the listed categories.", "اختر إحدى الفئات الموجودة في القائمة.");
        }

        if (input.SubmissionId == Guid.Empty || !string.IsNullOrEmpty(input.Website))
        {
            ModelState.Remove(nameof(input.SubmissionId));
            input.SubmissionId = Guid.NewGuid();
            Error("", "Try submitting the form again.", "جرّب إرسال النموذج مرة أخرى.");
        }
        if (!ModelState.IsValid) return View("Index", input);

        var entry = new ContactMessage
        {
            Id = input.SubmissionId, UserId = member?.Id, IsMemberSubmission = member is not null,
            FullName = input.FullName!, Email = input.Email!, Category = input.Category!.Value,
            Subject = input.Subject!, Message = input.Message!
        };
        try
        {
            if (await messages.SubmitAsync(entry, ct) == ContactMessagesService.SaveResult.Saved)
            {
                TempData[Received] = true;
                return RedirectToAction(nameof(Index), new
                {
                    lang = Request.Query["lang"].ToString(), theme = Request.Query["theme"].ToString(),
                    wave = Request.Query["wave"].ToString()
                });
            }
            ModelState.Remove(nameof(input.SubmissionId));
            input.SubmissionId = Guid.NewGuid();
            Error("", "This form was already used. Review your message and try again.", "استُخدم هذا النموذج سابقًا. راجع رسالتك وحاول مرة أخرى.");
            Response.StatusCode = StatusCodes.Status409Conflict;
        }
        catch (Exception exception) when (exception is DbUpdateException or SqlException)
        {
            logger.LogWarning("A contact submission could not be saved ({ErrorType}).", exception.GetType().Name);
            Error("", "Your message could not be saved. Please try again later.", "تعذّر حفظ رسالتك. حاول مرة أخرى لاحقًا.");
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
        return View("Index", input);
    }

    private async Task<ApplicationUser?> GetMemberAsync()
    {
        if (!User.IsInRole("Member") || User.IsInRole("Admin")) return null;
        var member = await users.GetUserAsync(User);
        return member is { Status: AccountStatus.Active, EmailConfirmed: true } ? member : null;
    }

    private static string CaptureName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length <= 100) return trimmed;
        return trimmed[..(char.IsHighSurrogate(trimmed[99]) ? 99 : 100)].TrimEnd();
    }

    private void CheckText(string field, string? text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text))
            Error(field, "This field is required.", "هذا الحقل مطلوب.");
        else if (text.Length > limit || text.Contains('\0'))
            Error(field, $"Enter valid text of at most {limit} characters.", $"أدخل نصًا صالحًا لا يتجاوز {limit} حرفًا.");
    }

    private void Error(string field, string english, string arabic) =>
        ModelState.AddModelError(field, Request.Query["lang"] == "ar" ? arabic : english);
}
