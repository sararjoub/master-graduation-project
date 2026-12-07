using Microsoft.AspNetCore.Authorization;
using SkillsSwap.Security;
 using Microsoft.AspNetCore.Mvc; using SkillsSwap.Services;
namespace SkillsSwap.Areas.Admin.Controllers;
[Area("Admin"),Authorize(Policy = AdminAccountRequirement.Policy)]
public sealed class InsightsController(AdminOperationsService operations):Controller
{
    [HttpGet("/Admin/admin-html/manage-reviews.html")] public async Task<IActionResult> Reviews(bool? expert, int page = 1)=>View("~/Views/Admin/ManageReviews.cshtml",await operations.GetReviewsAsync(expert, page));
    [HttpGet("/Admin/admin-html/reports.html")] public async Task<IActionResult> Analytics()=>View("~/Views/Admin/Reports.cshtml",await operations.GetAnalyticsAsync(Request.Query["lang"] == "ar"));
}
