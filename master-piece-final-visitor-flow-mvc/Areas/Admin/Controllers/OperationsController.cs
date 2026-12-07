using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Policy = AdminAccountRequirement.Policy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OperationsController(AdminOperationsService operations) : Controller
{
    [HttpGet("/Admin/admin-html/operations.html")]
    public async Task<IActionResult> Index(AdminOperationKind kind, string? search, int? status, int page = 1, CancellationToken ct = default)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(kind) || (status is int value && !(kind == AdminOperationKind.Requests
            ? Enum.IsDefined((RequestStatus)value) : Enum.IsDefined((SessionStatus)value)))) return BadRequest();
        return View("~/Views/Admin/Operations.cshtml", await operations.GetOperationsAsync(kind, search, status, page, ct));
    }
}
