using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public abstract class NotificationsControllerBase(NotificationInbox inbox, NotificationSettings settings) : Controller
{
    protected abstract NotificationAudience Audience { get; }
    private bool IsAdmin => Audience == NotificationAudience.Admin;
    private Guid Actor => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
    private string Root => IsAdmin ? "/Admin/Notifications" : "/Notifications";
    private string Language => Request.Query["lang"] == "ar" ? "ar" : "en";
    private string Theme => Request.Query["theme"] == "dark" ? "dark" : "light";
    private string Wave => Request.Query["wave"] == "off" ? "off" : "on";
    private bool Available => settings.Enabled && Actor != Guid.Empty && (IsAdmin || !User.IsInRole("Admin"));

    [HttpGet("Index")]
    public async Task<IActionResult> Index(bool unread, NotificationKind? kind, int page = 1, CancellationToken ct = default)
    {
        if (!Available) return NotFound();
        page = Math.Clamp(page, 1, 10000);
        var ar = Language == "ar";
        if (kind is { } filter && !Enum.IsDefined(filter)) kind = null;
        var entries = await inbox.ListAsync(Actor, Audience, unread, kind, ar,
            (page - 1) * NotificationInbox.PageSize, NotificationInbox.PageSize + 1, ct);
        var types = IsAdmin ? await inbox.TypesAsync(Actor, Audience, ct) : [];
        return View("~/Views/Notifications/Index.cshtml", new NotificationPage(Root, Language, Theme, Wave, IsAdmin,
            unread, kind, page, entries.Count > NotificationInbox.PageSize,
            entries.Take(NotificationInbox.PageSize).ToArray(), types.Select(t => (t, NotificationText.Title(t, ar))).ToArray()));
    }

    [HttpGet("Feed")]
    public async Task<IActionResult> Feed(bool unread, bool countOnly, CancellationToken ct)
    {
        if (!Available) return NotFound();
        IReadOnlyList<NotificationRow> entries = countOnly ? [] :
            await inbox.ListAsync(Actor, Audience, unread, null, Language == "ar", 0, 8, ct);
        return Json(new
        {
            count = await inbox.UnreadAsync(Actor, Audience, ct),
            entries = entries.Select(row => new
            {
                id = row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                row.Title, row.Description, row.Icon, row.CreatedAtUtc, row.Unread
            })
        });
    }

    [HttpPost("Open"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Open(long id, CancellationToken ct)
    {
        if (!Available) return NotFound();
        var destination = await inbox.OpenAsync(Actor, Audience, id, ct);
        return destination is null ? NotFound() : LocalRedirect(
            NotificationText.WithPreferences(destination, Language, Theme, Wave));
    }

    [HttpPost("Read"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Read(long id, bool inline, bool unread, NotificationKind? kind, int page, CancellationToken ct)
    {
        if (!Available || !await inbox.MarkAsync(Actor, Audience, id, ct)) return NotFound();
        return inline ? NoContent() : Back(unread, kind, page);
    }

    [HttpPost("ReadAll"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ReadAll(bool inline, bool unread, NotificationKind? kind, int page, CancellationToken ct)
    {
        if (!Available) return NotFound();
        await inbox.MarkAsync(Actor, Audience, null, ct);
        return inline ? NoContent() : Back(unread, kind, page);
    }

    private IActionResult Back(bool unread, NotificationKind? kind, int page) => RedirectToAction(nameof(Index),
        new { unread, kind, page, lang = Language, theme = Theme, wave = Wave });
}

[Route("/Notifications"), Authorize(Policy = SecurityPolicies.ActiveMember)]
public sealed class NotificationsController(NotificationInbox inbox, NotificationSettings settings)
    : NotificationsControllerBase(inbox, settings)
{
    protected override NotificationAudience Audience => NotificationAudience.Member;
}

[Area("Admin"), Route("/Admin/Notifications"), Authorize(Policy = AdminAccountRequirement.Policy)]
public sealed class AdminNotificationsController(NotificationInbox inbox, NotificationSettings settings)
    : NotificationsControllerBase(inbox, settings)
{
    protected override NotificationAudience Audience => NotificationAudience.Admin;
}
