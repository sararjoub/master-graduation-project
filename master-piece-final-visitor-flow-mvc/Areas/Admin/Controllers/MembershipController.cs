using Microsoft.AspNetCore.Authorization;
using SkillsSwap.Security;
 using Microsoft.AspNetCore.Mvc; using SkillsSwap.Models; using SkillsSwap.Services;
namespace SkillsSwap.Areas.Admin.Controllers;
[Area("Admin"),Authorize(Policy = AdminAccountRequirement.Policy)]
public sealed class MembershipController(AdminOperationsService operations):Controller
{
    [HttpGet("/Admin/admin-html/plans.html")]
    public IActionResult Plans() => RedirectToMembershipPlans();
    [HttpPost("/Admin/plans/save"), ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePlan(AdminPlanFormViewModel model)
    {
        if (!ModelState.IsValid || !await operations.SavePlanAsync(model))
        {
            TempData["AdminPlanMessage"] = "Enter valid monthly and yearly Plus prices with at most two decimal places.";
            return RedirectToMembershipPlans();
        }

        TempData["AdminPlanMessage"] = "Plan updated.";
        return RedirectToMembershipPlans();
    }
    [HttpGet("/Admin/admin-html/manage-subscriptions.html")]
    public async Task<IActionResult> Subscriptions(string? search, SubscriptionStatus? status, int? id, int page = 1)
    {
        var subscriptions = await operations.GetSubscriptionsAsync(search, status, id, page);
        var plans = await operations.GetPlansAsync();
        return View("~/Views/Admin/ManageSubscriptions.cshtml", new AdminSubscriptionsPage(subscriptions, plans));
    }

    private RedirectToActionResult RedirectToMembershipPlans() =>
        RedirectToAction(nameof(Subscriptions), null, new
        {
            lang = Request.Query["lang"].FirstOrDefault(),
            theme = Request.Query["theme"].FirstOrDefault(),
            wave = Request.Query["wave"].FirstOrDefault()
        }, "membership-plans");
    [HttpPost("/Admin/subscriptions/cancel"),ValidateAntiForgeryToken] public async Task<IActionResult> Cancel(int id){if(!await operations.CancelSubscriptionAsync(id))return NotFound();TempData["AdminMessage"]="Subscription cancelled; its financial history was preserved.";return RedirectToAction(nameof(Subscriptions));}
    [HttpGet("/Admin/admin-html/transactions.html")] public async Task<IActionResult> Transactions(string? search,PaymentStatus? status,long? id,int page=1)=>View("~/Views/Admin/Transactions.cshtml",await operations.GetPaymentsAsync(search,status,id,page));
}
