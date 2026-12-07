using Microsoft.AspNetCore.Authorization;
using SkillsSwap.Security;
 using Microsoft.AspNetCore.Mvc; using SkillsSwap.Services;
namespace SkillsSwap.Areas.Admin.Controllers;
[Area("Admin"),Authorize(Policy = AdminAccountRequirement.Policy)]
public sealed class DashboardController(AdminOperationsService operations):Controller
{
    [HttpGet("/Admin/admin-html/dashboard.html")] public async Task<IActionResult> Index()=>View("~/Views/Admin/Dashboard.cshtml",await operations.GetDashboardAsync());
}
