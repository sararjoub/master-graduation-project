using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Security;

public sealed class AdminAccountRequirement : IAuthorizationRequirement
{
    public const string Policy = "ActiveConfirmedAdmin";

    internal static Task<bool> IsEligibleAsync(ApplicationDbContext db, Guid userId) =>
        db.Users.AsNoTracking().AnyAsync(user => user.Id == userId &&
            user.Status == AccountStatus.Active && user.EmailConfirmed &&
            db.UserRoles.Any(membership => membership.UserId == user.Id &&
                db.Roles.Any(role => role.Id == membership.RoleId && role.NormalizedName == "ADMIN")));
}

public sealed class AdminAccountAuthorization(ApplicationDbContext db) : AuthorizationHandler<AdminAccountRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminAccountRequirement requirement)
    {
        if (context.User.IsInRole("Admin") &&
            Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
            await AdminAccountRequirement.IsEligibleAsync(db, id))
            context.Succeed(requirement);
    }
}
