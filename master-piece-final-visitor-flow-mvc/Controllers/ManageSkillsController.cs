using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[Authorize(Policy = SecurityPolicies.CompleteProfile)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ManageSkillsController(ApplicationDbContext db, TimeProvider clock) : Controller
{
    private Guid Owner => ExpertMemberWorkflow.MemberId(User)!.Value;

    [HttpGet("/my-skills.html")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var rows = await db.UserSkills.AsNoTracking().Where(x => x.UserId == Owner)
            .OrderBy(x => x.Skill.NameEn)
            .Select(x => new MemberSkillRow(x.SkillId, x.Skill.NameEn, x.Skill.SubCategory.Category.NameEn,
                x.Skill.SubCategory.NameEn, x.Intent, x.Level, x.Experience, x.AddedAtUtc)).ToListAsync(ct);
        var catalogue = await db.Skills.AsNoTracking().Where(x => x.Status == PublicationStatus.Published &&
                x.SubCategory.IsActive && x.SubCategory.Category.IsActive)
            .OrderBy(x => x.SubCategory.Category.NameEn).ThenBy(x => x.SubCategory.NameEn).ThenBy(x => x.NameEn)
            .Select(x => new MemberSkillOption(x.Id, x.NameEn, x.SubCategory.CategoryId, x.SubCategory.Category.NameEn,
                x.SubCategoryId, x.SubCategory.NameEn)).ToListAsync(ct);
        return View("~/Views/Skills/MySkills.cshtml", new ManageSkillsPage(rows, catalogue));
    }

    [HttpPost("/my-skills/change"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Change(MemberSkillChange input, CancellationToken ct)
    {
        var validIntent = Enum.IsDefined(input.Intent) && input.Intent is SkillIntent.Teach or SkillIntent.Learn;
        var section = validIntent && input.Intent == SkillIntent.Teach ? "teach-skills" : "learn-skills";
        IActionResult Result(string message, bool success = false)
        {
            TempData[success ? "SkillsSuccess" : "SkillsError"] = message;
            return RedirectToAction(nameof(Index), null, null, section);
        }
        if (!ModelState.IsValid || !validIntent || !Enum.IsDefined(input.Level) ||
            input.Operation is not ("add" or "edit" or "remove"))
            return Result("Check the skill, level and experience. Experience can contain up to 1,000 characters.");

        var owner = Owner;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var row = await db.UserSkills.FromSqlInterpolated($"""
                SELECT * FROM dbo.UserSkills WITH (UPDLOCK,HOLDLOCK)
                WHERE UserId={owner} AND SkillId={input.SkillId} AND Intent={(int)input.Intent}
                """).SingleOrDefaultAsync(ct);
            if (input.Operation != "remove" && !await db.Skills.AnyAsync(x => x.Id == input.SkillId &&
                x.Status == PublicationStatus.Published && x.SubCategory.IsActive && x.SubCategory.Category.IsActive, ct))
                return Result("This skill is unavailable. Choose a published skill from the catalogue.");
            if (input.Operation == "add")
            {
                if (row is not null) return Result("This skill is already in your list.");
                row = new UserSkill { UserId = owner, SkillId = input.SkillId, Intent = input.Intent,
                    AddedAtUtc = clock.GetUtcNow().UtcDateTime };
                db.UserSkills.Add(row);
            }
            else if (row is null)
                return NotFound();
            else if (input.Version != MemberSkillRow.GetVersion(row.Level, row.Experience, row.AddedAtUtc))
                return Result("This skill was changed. Review the current details before trying again.");

            if (input.Operation == "remove") db.UserSkills.Remove(row);
            else
            {
                row.Level = input.Level;
                row.Experience = string.IsNullOrWhiteSpace(input.Experience) ? null : input.Experience.Trim();
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result(input.Operation == "remove" ? "Skill removed." : "Skill saved.", true);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException ||
            ex.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 })
        {
            return Result("The skill list changed. Review the current list before trying again.");
        }
    }
}
