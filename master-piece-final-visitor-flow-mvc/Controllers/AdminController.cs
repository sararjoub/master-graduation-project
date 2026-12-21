using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using System.Security.Claims;

namespace SkillsSwap.Controllers;

[Authorize(Policy = AdminAccountRequirement.Policy)]
public class AdminController(ApplicationDbContext db) : Controller
{
    [AllowAnonymous]
    [HttpGet("/Admin/admin-html/admin-login.html")]
    public IActionResult AdminLogin()
    {
        return Redirect("/login.html");
    }

    [HttpGet("/Admin/admin-html/admin-profile.html")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> AdminProfile(CancellationToken ct)
    {
        var id = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var profile = await db.Users.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new AdminProfileViewModel(u.FullName, u.Email, u.Location, u.Bio, u.Status, u.EmailConfirmed, u.CreatedAtUtc)).SingleOrDefaultAsync(ct);
        return profile is null ? NotFound() : View(profile);
    }

    [HttpGet("/Admin/admin-html/skill-saved.html")]
    public IActionResult SkillSaved() => Redirect("/Admin/admin-html/manage-skills.html");

}
