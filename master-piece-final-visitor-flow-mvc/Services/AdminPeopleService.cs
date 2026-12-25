using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using SkillsSwap.Security;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class AdminPeopleService(ApplicationDbContext db, UserManager<ApplicationUser> userManager,
    PeerSessionService locks, TimeProvider clock, ILogger<AdminPeopleService> logger)
{
    private const int PageSize = 8;

    public async Task<AdminUsersViewModel> GetUsersAsync(string? search, string? filter, int page)
    {
        search = search?.Trim() ?? string.Empty;
        filter = (filter ?? "all").ToLowerInvariant();
        var adminRoleId = await db.Roles.Where(x => x.Name == "Admin").Select(x => (Guid?)x.Id).SingleOrDefaultAsync();
        var adminIds = adminRoleId.HasValue ? db.UserRoles.Where(x => x.RoleId == adminRoleId).Select(x => x.UserId) : db.UserRoles.Where(_ => false).Select(x => x.UserId);
        var members = db.Users.AsNoTracking().Where(x => !adminIds.Contains(x.Id));
        var approvedExperts = db.ExpertApplications.Where(x => x.Status == ExpertApplicationStatus.Approved).Select(x => x.UserId);

        var total = await members.CountAsync();
        var verified = await members.CountAsync(x => x.EmailConfirmed);
        var suspended = await members.CountAsync(x => x.Status == AccountStatus.Suspended);
        var experts = await members.CountAsync(x => approvedExperts.Contains(x.Id));

        if (search.Length > 0) members = members.Where(x => x.FullName.Contains(search) || (x.Email != null && x.Email.Contains(search)));
        members = filter switch
        {
            "active" => members.Where(x => x.Status == AccountStatus.Active),
            "suspended" => members.Where(x => x.Status == AccountStatus.Suspended),
            "unverified" => members.Where(x => !x.EmailConfirmed),
            "incomplete" => members.Where(x => !x.IsProfileComplete),
            "experts" => members.Where(x => approvedExperts.Contains(x.Id)),
            _ => members
        };

        var count = await members.CountAsync();
        var pages = Math.Max(1, (int)Math.Ceiling(count / (double)PageSize));
        page = Math.Clamp(page, 1, pages);
        var rows = await members.OrderByDescending(x => x.CreatedAtUtc).Skip((page - 1) * PageSize).Take(PageSize)
            .Select(x => new AdminUserRowViewModel(x.Id, x.FullName, x.Email ?? string.Empty, x.EmailConfirmed,
                x.Status, x.IsProfileComplete, approvedExperts.Contains(x.Id), x.CreatedAtUtc)).ToListAsync();

        return new AdminUsersViewModel { Search=search, Filter=filter, Page=page, PageCount=pages,
            TotalUsers=total, VerifiedUsers=verified, SuspendedUsers=suspended, ExpertUsers=experts, Users=rows };
    }

    public async Task<AdminUserDetailsViewModel?> GetUserAsync(Guid id, long? before = null)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (user is null || await userManager.IsInRoleAsync(user, "Admin")) return null;
        var skills = await db.UserSkills.AsNoTracking().Where(x => x.UserId == id)
            .Select(x => new { x.Intent, x.Skill.NameEn }).ToListAsync();
        var ratings = db.Reviews.AsNoTracking().Where(x => x.ReviewedUserId == id);
        const int historyPageSize = 20;
        var history = await db.MemberAccountStatusHistory.AsNoTracking()
            .Where(entry => entry.MemberId == id && (before == null || entry.Id < before))
            .OrderByDescending(entry => entry.Id).Take(historyPageSize + 1)
            .Select(entry => new AdminStatusHistoryRow(entry.Id, entry.PreviousStatus, entry.NewStatus, entry.Reason,
                entry.Administrator.FullName == "" ? (entry.Administrator.Email ?? "Administrator") : entry.Administrator.FullName,
                entry.ChangedAtUtc)).ToListAsync();
        return new AdminUserDetailsViewModel
        {
            StatusHistory = history.Take(historyPageSize).ToList(),
            HasOlderHistory = history.Count > historyPageSize,
            HistoryCursor = before,
            Id=user.Id, FullName=user.FullName, Email=user.Email ?? string.Empty, Location=user.Location, Bio=user.Bio,
            EmailConfirmed=user.EmailConfirmed, IsProfileComplete=user.IsProfileComplete, Status=user.Status, CreatedAtUtc=user.CreatedAtUtc,
            CompletedSessions=await db.LearningSessions.CountAsync(x => x.Status==SessionStatus.Completed && (x.LearningRequest.LearnerId==id || x.LearningRequest.TeacherId==id)),
            PendingRequests=await db.LearningRequests.CountAsync(x => x.Status==RequestStatus.Pending && (x.LearnerId==id || x.TeacherId==id)),
            Reviews=await ratings.CountAsync(), Rating=await ratings.AnyAsync() ? await ratings.AverageAsync(x => (double)x.Rating) : null,
            TeachSkills=skills.Where(x=>x.Intent==SkillIntent.Teach).Select(x=>x.NameEn).ToList(),
            LearnSkills=skills.Where(x=>x.Intent==SkillIntent.Learn).Select(x=>x.NameEn).ToList(),
            ExpertSkills=await db.ExpertApplications.AsNoTracking().Where(x=>x.UserId==id && x.Status==ExpertApplicationStatus.Approved).Select(x=>x.Skill.NameEn).ToListAsync()
        };
    }

    public async Task<AdminUserStatusFormViewModel?> GetStatusFormAsync(Guid id)
    {
        var user=await db.Users.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id);
        if(user is null || await userManager.IsInRoleAsync(user,"Admin")) return null;
        return new AdminUserStatusFormViewModel { Id=user.Id, FullName=user.FullName, Email=user.Email ?? string.Empty, Status = user.Status, Version = user.ConcurrencyStamp ?? "none" };
    }

    public async Task<AdminStatusChange> ChangeStatusAsync(Guid administrator, AdminUserStatusFormViewModel model, CancellationToken ct)
    {
        var reason = model.Reason?.Trim();
        if (model.Status is not { } next || !Enum.IsDefined(next) ||
            reason is null || reason.Length is < 10 or > 1000 || string.IsNullOrWhiteSpace(model.Version))
            return AdminStatusChange.Invalid;

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            if (!await locks.LockAsync($"SkillSwap:MemberStatus:{model.Id:D}", ct)) return AdminStatusChange.Conflict;
            if (!await AdminAccountRequirement.IsEligibleAsync(db, administrator)) return AdminStatusChange.Forbidden;

            var member = await db.Users.SingleOrDefaultAsync(user => user.Id == model.Id &&
                db.UserRoles.Any(membership => membership.UserId == user.Id &&
                    db.Roles.Any(role => role.Id == membership.RoleId && role.NormalizedName == "MEMBER")) &&
                !db.UserRoles.Any(membership => membership.UserId == user.Id &&
                    db.Roles.Any(role => role.Id == membership.RoleId && role.NormalizedName == "ADMIN")), ct);
            if (member is null) return AdminStatusChange.Missing;
            if (member.Status == next) return AdminStatusChange.Unchanged;
            if (!string.Equals(member.ConcurrencyStamp ?? "none", model.Version, StringComparison.Ordinal))
                return AdminStatusChange.Conflict;

            db.MemberAccountStatusHistory.Add(new MemberAccountStatusHistory
            {
                MemberId = member.Id,
                AdministratorId = administrator,
                PreviousStatus = member.Status,
                NewStatus = next,
                Reason = reason,
                ChangedAtUtc = clock.GetUtcNow().UtcDateTime
            });
            member.Status = next;
            member.SecurityStamp = Guid.NewGuid().ToString("D");
            member.ConcurrencyStamp = Guid.NewGuid().ToString("D");

            await db.SaveWithNotificationsAsync(ct);
            await transaction.CommitAsync(ct);
            return AdminStatusChange.Saved;
        }
        catch (DbUpdateConcurrencyException)
        {
            return AdminStatusChange.Conflict;
        }
        catch (Exception ex) when (ex is DbUpdateException or SqlException)
        {
            logger.LogWarning("Member account status transaction failed ({ExceptionType}).", ex.GetType().Name);
            return AdminStatusChange.Failed;
        }
    }
}

public enum AdminStatusChange { Saved, Unchanged, Invalid, Forbidden, Missing, Conflict, Failed }
