using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using System.Security.Claims;

namespace SkillsSwap.Services;

public enum ExpertReviewResult { Saved, NotFound, Invalid, Conflict, DocumentsUnavailable, Unavailable }

public sealed class ExpertAdminReview(ApplicationDbContext db, ExpertDocumentStorage storage,
    IAuthorizationService authorization, TimeProvider clock, ILogger<ExpertAdminReview> logger, LocalExpertDocuments? localDocuments = null)
{
    public async Task<ExpertReviewResult> DecideAsync(ClaimsPrincipal actor, int id, ExpertReviewInput input,
        bool revoke, CancellationToken ct)
    {
        if (ExpertMemberWorkflow.MemberId(actor) is not Guid reviewer ||
            !(await authorization.AuthorizeAsync(actor, ExpertReviewRequirement.Policy)).Succeeded)
            return ExpertReviewResult.NotFound;

        var action = revoke ? ExpertApplicationEventType.Revoked : input.Decision;
        var reason = input.Reason?.Trim();
        if ((!revoke && action is not (ExpertApplicationEventType.Approved or ExpertApplicationEventType.Rejected or ExpertApplicationEventType.NeedsInformation)) ||
            (revoke && !input.ConfirmRevocation) || reason?.Length > 1500 ||
            input.RevisionNumber is not > 0 || string.IsNullOrEmpty(input.Version))
            return ExpertReviewResult.Invalid;

        var openedFiles = new List<FileStream>();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!(await authorization.AuthorizeAsync(actor, ExpertReviewRequirement.Policy)).Succeeded)
                return ExpertReviewResult.NotFound;
            var application = await db.ExpertApplications.FromSqlInterpolated($"""
                SELECT * FROM dbo.ExpertApplications WITH (UPDLOCK, HOLDLOCK) WHERE Id = {id}
                """).SingleOrDefaultAsync(ct);
            if (application is null) return ExpertReviewResult.NotFound;
            if (application.CurrentRevisionNumber != input.RevisionNumber ||
                Convert.ToBase64String(application.RowVersion) != input.Version)
                return ExpertReviewResult.Conflict;

            var decision = action!.Value;
            if (ExpertApplicationRules.RequiresReason(decision) && !ExpertApplicationRules.ValidReason(reason))
                return ExpertReviewResult.Invalid;
            if (!ExpertApplicationRules.CanTransition(application.Status, decision, reason))
                return ExpertReviewResult.Conflict;
            var revision = await db.ExpertApplicationRevisions.AsNoTracking().SingleAsync(
                r => r.ExpertApplicationId == id && r.RevisionNumber == input.RevisionNumber, ct);
            if (decision == ExpertApplicationEventType.Approved)
            {
                if (!ExpertApplicationRules.ValidSubmission(revision.Experience, revision.TeachingApproach, revision.PortfolioUrl, revision.SampleUrl))
                    return ExpertReviewResult.DocumentsUnavailable;
                var required = await db.ExpertApplicationDocuments.Where(d => d.RevisionId == revision.Id).ToListAsync(ct);
                if (required.Count is < 2 or > 4 || required.Count(d => d.Type == ExpertDocumentType.Cv) != 1 ||
                    required.Any(d => d.Type is not (ExpertDocumentType.Cv or ExpertDocumentType.Qualification) ||
                        !LocalExpertDocuments.CanReview(d.Status, d.StorageKey, localDocuments?.IsAvailable == true) ||
                        d.DeletedAtUtc.HasValue || d.ContentType != "application/pdf" ||
                        d.SizeBytes is <= 0 or > ExpertDocumentOptions.MaxDocumentBytes))
                    return ExpertReviewResult.DocumentsUnavailable;
                foreach (var document in required)
                {
                    try
                    {
                        var file = new FileStream(storage.Resolve(document.StorageKey), FileMode.Open, FileAccess.Read, FileShare.Read);
                        openedFiles.Add(file);
                        if (file.Length != document.SizeBytes) return ExpertReviewResult.DocumentsUnavailable;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    { return ExpertReviewResult.DocumentsUnavailable; }
                    document.RetainUntilUtc = null;
                }
            }

            var next = decision switch
            {
                ExpertApplicationEventType.Approved => ExpertApplicationStatus.Approved,
                ExpertApplicationEventType.Rejected => ExpertApplicationStatus.Rejected,
                ExpertApplicationEventType.NeedsInformation => ExpertApplicationStatus.NeedsInformation,
                _ => ExpertApplicationStatus.Revoked
            };
            var now = clock.GetUtcNow().UtcDateTime;
            var deadline = ExpertDocumentService.RetentionDeadline(next, now);
            if (deadline.HasValue)
            {
                var documents = await db.ExpertApplicationDocuments.Where(d => d.Revision.ExpertApplicationId == id &&
                    d.DeletedAtUtc == null && (d.RetainUntilUtc == null || d.RetainUntilUtc > deadline)).ToListAsync(ct);
                foreach (var document in documents) document.RetainUntilUtc = deadline;
            }

            db.ExpertApplicationEvents.Add(new ExpertApplicationEvent
            {
                ExpertApplicationId = id, RevisionId = revision.Id, ActorUserId = reviewer, Type = decision,
                PreviousStatus = application.Status, NewStatus = next, CreatedAtUtc = now,
                Reason = string.IsNullOrEmpty(reason) ? null : reason
            });
            application.Status = next;
            application.AdminReason = string.IsNullOrEmpty(reason) ? null : reason;
            application.ReviewedByUserId = reviewer;
            application.ReviewedAtUtc = now;
            await db.SaveWithNotificationsAsync(ct);
            await transaction.CommitAsync(ct);
            return ExpertReviewResult.Saved;
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException ||
            ex.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 })
        { return ExpertReviewResult.Conflict; }
        catch (Exception ex) when (ex is DbUpdateException || ex.GetBaseException() is SqlException)
        {
            logger.LogWarning("Expert review persistence failed for application {ApplicationId}.", id);
            return ExpertReviewResult.Unavailable;
        }
        finally
        {
            foreach (var file in openedFiles) file.Dispose();
        }
    }
}
