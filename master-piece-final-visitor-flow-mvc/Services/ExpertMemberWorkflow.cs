using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;

namespace SkillsSwap.Services;

// Registered from code only. Changing this requires verified scanning and PDF process isolation.
public interface IExpertUploadReadiness { bool IsAvailable { get; } }
public sealed class DisabledExpertUploadReadiness : IExpertUploadReadiness { public bool IsAvailable => false; }

public enum ExpertWriteStatus { Saved, Unavailable, Ineligible, Invalid, Conflict, NotFound }
public enum ExpertSubmissionFailure { None, Storage, Persistence }
public sealed record ExpertWriteResult(ExpertWriteStatus Status, int? ApplicationId = null,
    ExpertSubmissionFailure Failure = ExpertSubmissionFailure.None, string? ValidationMessage = null, string? StorageCode = null);

public sealed class ExpertMemberWorkflow(ApplicationDbContext db, ExpertApplicationRules rules,
    ExpertDocumentStorage storage, ExpertDocumentService documents, IExpertUploadReadiness readiness,
    IAuthorizationService authorization, TimeProvider clock, ILogger<ExpertMemberWorkflow> logger,
    LocalExpertDocuments? localDocuments = null)
{
    public async Task<ExpertWriteResult> SubmitAsync(ClaimsPrincipal actor, ExpertApplicationInput input,
        IReadOnlyList<ExpertDocumentUpload> uploads, CancellationToken ct)
    {
        if (!readiness.IsAvailable) return new(ExpertWriteStatus.Unavailable);
        if (!ExpertApplicationRules.ValidSubmission(input.Experience, input.TeachingApproach, input.PortfolioUrl, input.WorkSampleUrl))
            return new(ExpertWriteStatus.Invalid);
        if (MemberId(actor) is not Guid owner || !await rules.CanSubmitAsync(actor, input.SkillId, ct))
            return new(ExpertWriteStatus.Ineligible);
        var previous = await db.ExpertApplications.AsNoTracking().Where(a => a.UserId == owner && a.SkillId == input.SkillId)
            .Select(a => new { a.Id, a.Status, a.RowVersion }).SingleOrDefaultAsync(ct);
        if (previous is not null && (!ExpertApplicationRules.CanTransition(previous.Status, ExpertApplicationEventType.Resubmitted, null) ||
            !MatchesVersion(previous.RowVersion, input.Version)))
            return new(ExpertWriteStatus.Conflict, previous.Id);
        if (previous is null && !string.IsNullOrEmpty(input.Version)) return new(ExpertWriteStatus.Conflict);

        IReadOnlyList<ExpertApplicationDocument> staged;
        var local = localDocuments?.IsAvailable == true;
        try { staged = await storage.StageAsync(uploads, ct, trustedLocal: local); }
        catch (InvalidDataException ex)
        {
            var message = ex.Message switch
            {
                "Only PDF documents are accepted." or
                "The document upload exceeds the allowed size." or
                "The PDF signature is invalid." or
                "The PDF is incomplete." or
                "The PDF is encrypted or exceeds the supported page count." or
                "The PDF is too complex." or
                "The PDF cannot be read or is unsupported." => ex.Message,
                "The PDF contains active content." => "This PDF contains interactive content that is not allowed. Export a static PDF and select the files again.",
                _ => "Check that all selected files are valid PDFs."
            };
            return new(ExpertWriteStatus.Invalid, ValidationMessage: message);
        }
        catch (ExpertStorageException ex)
        {
            var cause = ex.InnerException ?? ex;
            logger.LogWarning("Expert submission staging failed ({StorageCode}, {ErrorType}, {ErrorCode}).",
                ex.Code, cause.GetType().Name, cause.HResult);
            return new(ExpertWriteStatus.Unavailable, Failure: ExpertSubmissionFailure.Storage, StorageCode: ex.Code);
        }

        var committed = false;
        var commitAttempted = false;
        try
        {
            if (staged.Any(d => !LocalExpertDocuments.CanReview(d.Status, d.StorageKey, local)))
                return new(staged.Any(d => d.Status == ExpertDocumentStatus.Rejected)
                    ? ExpertWriteStatus.Invalid : ExpertWriteStatus.Unavailable);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!await rules.CanSubmitAsync(actor, input.SkillId, ct)) return new(ExpertWriteStatus.Ineligible);
            var application = await db.ExpertApplications.FromSqlInterpolated($"""
                SELECT * FROM dbo.ExpertApplications WITH (UPDLOCK, HOLDLOCK, INDEX(IX_ExpertApplications_UserId_SkillId))
                WHERE UserId = {owner} AND SkillId = {input.SkillId}
                """).SingleOrDefaultAsync(ct);
            if ((application is null) != (previous is null) ||
                application is not null && (!MatchesVersion(application.RowVersion, input.Version) ||
                !ExpertApplicationRules.CanTransition(application.Status, ExpertApplicationEventType.Resubmitted, null)))
                return new(ExpertWriteStatus.Conflict, application?.Id);

            await documents.VerifyStagedFilesAsync(staged, ct);
            var now = clock.GetUtcNow().UtcDateTime;
            var previousStatus = application?.Status;
            if (application is null)
            {
                application = new ExpertApplication { UserId = owner, SkillId = input.SkillId, SubmittedAtUtc = now };
                db.ExpertApplications.Add(application);
                await db.SaveChangesAsync(ct);
            }

            var revision = new ExpertApplicationRevision
            {
                ExpertApplicationId = application.Id,
                RevisionNumber = (await db.ExpertApplicationRevisions.Where(r => r.ExpertApplicationId == application.Id)
                    .MaxAsync(r => (int?)r.RevisionNumber, ct) ?? 0) + 1,
                Experience = input.Experience!, TeachingApproach = input.TeachingApproach!,
                PortfolioUrl = Optional(input.PortfolioUrl), SampleUrl = Optional(input.WorkSampleUrl),
                SubmittedByUserId = owner, SubmittedAtUtc = now
            };
            db.ExpertApplicationRevisions.Add(revision);
            await db.SaveChangesAsync(ct);
            foreach (var document in staged) document.RevisionId = revision.Id;
            db.ExpertApplicationDocuments.AddRange(staged);
            application.CurrentRevisionNumber = revision.RevisionNumber;
            application.Status = ExpertApplicationStatus.UnderReview;
            application.SubmittedAtUtc = now;
            application.Experience = revision.Experience;
            application.TeachingApproach = revision.TeachingApproach;
            application.PortfolioUrl = revision.PortfolioUrl;
            application.SampleUrl = revision.SampleUrl;
            application.AdminReason = null;
            application.ReviewedAtUtc = null;
            application.ReviewedByUserId = null;
            db.ExpertApplicationEvents.Add(new ExpertApplicationEvent
            {
                ExpertApplicationId = application.Id, RevisionId = revision.Id,
                Type = previousStatus is null ? ExpertApplicationEventType.Submitted : ExpertApplicationEventType.Resubmitted,
                PreviousStatus = previousStatus, NewStatus = application.Status, ActorUserId = owner, CreatedAtUtc = now
            });
            await db.SaveWithNotificationsAsync(ct);
            commitAttempted = true;
            await transaction.CommitAsync(ct);
            committed = true;
            return new(ExpertWriteStatus.Saved, application.Id);
        }
        catch (Exception ex) when (IsConflict(ex)) { return new(ExpertWriteStatus.Conflict); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or DbUpdateException or SqlException)
        {
            var failure = ex.GetBaseException();
            logger.LogWarning("Expert submission persistence failed ({ErrorType}, {ErrorCode}).",
                failure.GetType().Name, failure is SqlException sql ? sql.Number : failure.HResult);
            return new(ExpertWriteStatus.Unavailable, Failure: ExpertSubmissionFailure.Persistence);
        }
        finally
        {
            if (!committed)
            {
                db.ChangeTracker.Clear();
                // An ambiguous commit may have persisted the references. Let SQL-aware cleanup decide.
                if (!commitAttempted) storage.Discard(staged);
            }
        }
    }

    public async Task<ExpertWriteResult> WithdrawAsync(ClaimsPrincipal actor, int id, string? version, CancellationToken ct)
    {
        if (MemberId(actor) is not Guid owner ||
            !(await authorization.AuthorizeAsync(actor, SecurityPolicies.CompleteProfile)).Succeeded)
            return new(ExpertWriteStatus.NotFound);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!(await authorization.AuthorizeAsync(actor, SecurityPolicies.CompleteProfile)).Succeeded)
                return new(ExpertWriteStatus.NotFound);
            var application = await db.ExpertApplications.Include(a => a.CurrentRevision)
                .SingleOrDefaultAsync(a => a.Id == id && a.UserId == owner, ct);
            if (application is null) return new(ExpertWriteStatus.NotFound);
            if (!MatchesVersion(application.RowVersion, version) ||
                !ExpertApplicationRules.CanTransition(application.Status, ExpertApplicationEventType.Withdrawn, null))
                return new(ExpertWriteStatus.Conflict, id);
            var now = clock.GetUtcNow().UtcDateTime;
            var deadline = ExpertDocumentService.RetentionDeadline(ExpertApplicationStatus.Withdrawn, now);
            var retained = await db.ExpertApplicationDocuments.Where(d => d.Revision.ExpertApplicationId == id &&
                d.DeletedAtUtc == null && d.RetainUntilUtc == null).ToListAsync(ct);
            foreach (var document in retained) document.RetainUntilUtc = deadline;
            db.ExpertApplicationEvents.Add(new ExpertApplicationEvent
            {
                ExpertApplicationId = id, RevisionId = application.CurrentRevision?.Id,
                PreviousStatus = application.Status, NewStatus = ExpertApplicationStatus.Withdrawn,
                Type = ExpertApplicationEventType.Withdrawn, ActorUserId = owner, CreatedAtUtc = now
            });
            application.Status = ExpertApplicationStatus.Withdrawn;
            await db.SaveWithNotificationsAsync(ct);
            await transaction.CommitAsync(ct);
            return new(ExpertWriteStatus.Saved, id);
        }
        catch (Exception ex) when (IsConflict(ex)) { return new(ExpertWriteStatus.Conflict, id); }
    }

    public static Guid? MemberId(ClaimsPrincipal actor) => actor.Identity?.IsAuthenticated == true &&
        Guid.TryParse(actor.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static bool MatchesVersion(byte[] rowVersion, string? version) =>
        string.Equals(Convert.ToBase64String(rowVersion), version, StringComparison.Ordinal);

    private static bool IsConflict(Exception ex) => ex is DbUpdateConcurrencyException ||
        ex.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 };
}
