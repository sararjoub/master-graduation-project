using Microsoft.AspNetCore.Authorization;
using SkillsSwap.Security;
 using Microsoft.AspNetCore.Mvc; using SkillsSwap.Models; using SkillsSwap.Services;
namespace SkillsSwap.Areas.Admin.Controllers;
[Area("Admin"),Authorize(Policy = AdminAccountRequirement.Policy)]
public sealed class MembershipController(AdminOperationsService operations):Controller
{
    [HttpGet("/Admin/admin-html/plans.html")] public async Task<IActionResult> Plans()=>View("~/Views/Admin/Plans.cshtml",await operations.GetPlansAsync());
    [HttpPost("/Admin/plans/save"),ValidateAntiForgeryToken] public async Task<IActionResult> SavePlan(AdminPlanFormViewModel model){if(!ModelState.IsValid || !await operations.SavePlanAsync(model)){TempData["AdminMessage"]="Enter valid monthly and yearly Plus prices with at most two decimal places.";return RedirectToAction(nameof(Plans));}TempData["AdminMessage"]="Plan updated.";return RedirectToAction(nameof(Plans));}
    [HttpGet("/Admin/admin-html/manage-subscriptions.html")] public async Task<IActionResult> Subscriptions(string? search,SubscriptionStatus? status,int? id,int page=1)=>View("~/Views/Admin/ManageSubscriptions.cshtml",await operations.GetSubscriptionsAsync(search,status,id,page));
    [HttpPost("/Admin/subscriptions/cancel"),ValidateAntiForgeryToken] public async Task<IActionResult> Cancel(int id){if(!await operations.CancelSubscriptionAsync(id))return NotFound();TempData["AdminMessage"]="Subscription cancelled; its financial history was preserved.";return RedirectToAction(nameof(Subscriptions));}
    [HttpGet("/Admin/admin-html/transactions.html")] public async Task<IActionResult> Transactions(string? search,PaymentStatus? status,long? id,int page=1)=>View("~/Views/Admin/Transactions.cshtml",await operations.GetPaymentsAsync(search,status,id,page));
}
