using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Policy = AdminAccountRequirement.Policy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ContactMessagesController(ContactMessagesService messages, DefenseDemoMode demo,
    ILogger<ContactMessagesController> logger) : Controller
{
    private const string Inbox = "~/Views/Admin/ContactMessages.cshtml";
    private const string Detail = "~/Views/Admin/ContactMessageDetails.cshtml";

    [HttpGet("/Admin/admin-html/contact-messages.html")]
    public async Task<IActionResult> Index(ContactMessageFilters filters, CancellationToken ct)
    {
        if (demo.Enabled) return NotFound();
        if (!ModelState.IsValid || filters.Search is { Length: > 120 } ||
            filters.Category is { } category && !Enum.IsDefined(category) ||
            filters.Status is { } status && !Enum.IsDefined(status) ||
            filters.Date is { Year: < 1900 or > 9998 }) return BadRequest();
        filters.Search = filters.Search?.Trim();

        try { return View(Inbox, await messages.GetInboxAsync(filters, ct)); }
        catch (SqlException exception) { return Unavailable(exception); }
    }

    [HttpGet("/Admin/admin-html/contact-message.html")]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        if (demo.Enabled) return NotFound();
        try
        {
            var entry = await messages.GetDetailsAsync(id, ct);
            return entry is null ? NotFound() : View(Detail, entry);
        }
        catch (SqlException exception) { return Unavailable(exception); }
    }

    [HttpPost("/Admin/admin-html/contact-message.html"), ValidateAntiForgeryToken, RequestSizeLimit(32 * 1024)]
    public async Task<IActionResult> Update(Guid id, ContactMessageUpdate input, CancellationToken ct)
    {
        if (demo.Enabled) return NotFound();
        var version = new byte[8];
        var notes = input.Notes?.Trim();
        if (!ModelState.IsValid || input.Status is not { } status || !Enum.IsDefined(status) ||
            notes is { Length: > 2000 } || notes?.Contains('\0') == true ||
            input.Version is not { Length: 12 } || !Convert.TryFromBase64String(input.Version, version, out var size) ||
            size != version.Length)
        {
            TempData["ContactAdminResult"] = "invalid";
            return Back(id);
        }
        try
        {
            var result = await messages.UpdateAsync(id, status, string.IsNullOrEmpty(notes) ? null : notes, version, ct);
            if (result == ContactMessagesService.SaveResult.Missing) return NotFound();
            TempData["ContactAdminResult"] = result == ContactMessagesService.SaveResult.Conflict ? "conflict" : "saved";
            return Back(id);
        }
        catch (Exception exception) when (exception is DbUpdateException or SqlException)
        {
            return Unavailable(exception);
        }
    }

    private IActionResult Back(Guid id) => RedirectToAction(nameof(Details), new
    {
        id, lang = Request.Query["lang"].ToString(), theme = Request.Query["theme"].ToString(),
        wave = Request.Query["wave"].ToString()
    });

    private IActionResult Unavailable(Exception exception)
    {
        logger.LogWarning("Admin contact messages are unavailable ({ErrorType}).", exception.GetType().Name);
        Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return View(Inbox, null);
    }
}
