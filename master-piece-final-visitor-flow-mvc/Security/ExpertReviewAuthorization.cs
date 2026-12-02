using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Security;

public sealed class ExpertReviewRequirement : IAuthorizationRequirement
{
    public const string Policy = "ReviewExpertApplications";
}

public sealed class ExpertReviewAuthorization(ApplicationDbContext db) : AuthorizationHandler<ExpertReviewRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ExpertReviewRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true && context.User.IsInRole("Admin") &&
            Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
            await db.Users.AsNoTracking().AnyAsync(u => u.Id == id && u.Status == AccountStatus.Active && u.EmailConfirmed))
            context.Succeed(requirement);
    }
}
