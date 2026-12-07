using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using SkillsSwap.Security;

using Microsoft.AspNetCore.Mvc;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Policy = AdminAccountRequirement.Policy)]
public sealed class UsersController(AdminPeopleService people) : Controller
{
    [HttpGet("/Admin/admin-html/manage-users.html")]
    public async Task<IActionResult> Index(string? search,string? filter,int page=1) => View("~/Views/Admin/ManageUsers.cshtml",await people.GetUsersAsync(search,filter,page));

    [HttpGet("/Admin/admin-html/user-details.html")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Details(Guid id, long? before) { var model=await people.GetUserAsync(id, before); return model is null ? NotFound() : View("~/Views/Admin/UserDetails.cshtml",model); }

    [HttpGet("/Admin/admin-html/edit-user.html")]
    public async Task<IActionResult> Edit(Guid id) { var model=await people.GetStatusFormAsync(id); return model is null ? NotFound() : View("~/Views/Admin/EditUser.cshtml",model); }

    [HttpPost("/Admin/users/status"), ValidateAntiForgeryToken]
    [RequestFormLimits(ValueCountLimit = 10, ValueLengthLimit = 1200)]
    public async Task<IActionResult> ChangeStatus(AdminUserStatusFormViewModel model, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var administrator)) return Forbid();
        var result = ModelState.IsValid
            ? await people.ChangeStatusAsync(administrator, model, ct)
            : AdminStatusChange.Invalid;
        if (result == AdminStatusChange.Forbidden) return Forbid();
        if (result == AdminStatusChange.Missing) return NotFound();
        if (result is AdminStatusChange.Saved or AdminStatusChange.Unchanged)
        {
            TempData["AdminMessage"] = result == AdminStatusChange.Saved ? "Account status updated." : "The account already has this status.";
            return RedirectToAction(nameof(Details), new { id = model.Id });
        }

        var current = await people.GetStatusFormAsync(model.Id);
        if (current is null) return NotFound();
        current.Reason = model.Reason;
        ModelState.Remove(nameof(model.Version));
        if (result == AdminStatusChange.Invalid)
            ModelState.AddModelError(string.Empty, "Choose a valid status and provide a reason of 10 to 1000 characters.");
        else
        {
            ModelState.Remove(nameof(model.Status));
            ModelState.AddModelError(string.Empty, result == AdminStatusChange.Conflict
                ? "The account changed while you were editing. Review its current status and try again."
                : "The status change could not be saved. No changes were recorded.");
        }
        Response.StatusCode = result == AdminStatusChange.Conflict ? StatusCodes.Status409Conflict
            : result == AdminStatusChange.Failed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest;
        return View("~/Views/Admin/EditUser.cshtml", current);
    }
}
