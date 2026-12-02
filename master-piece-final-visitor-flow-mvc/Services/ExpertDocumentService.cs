using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;

namespace SkillsSwap.Services;

public sealed record ExpertDocumentDownload(Stream Content, string FileName, string ContentType);

public sealed class ExpertDocumentService(ApplicationDbContext db, ExpertDocumentStorage storage,
    IAuthorizationService authorization, TimeProvider clock, ILogger<ExpertDocumentService> logger, LocalExpertDocuments? localDocuments = null)
{
    public static DateTime? RetentionDeadline(ExpertApplicationStatus status, DateTime decisionUtc) =>
        status is ExpertApplicationStatus.Rejected or ExpertApplicationStatus.Withdrawn or ExpertApplicationStatus.Revoked
            ? decisionUtc.AddDays(90) : null;

    public static bool CanAccess(ExpertApplicationDocument document, Guid ownerId, Guid actorId,
        bool authorizedReviewer, bool eligibleMember, bool local = false) =>
        LocalExpertDocuments.CanReview(document.Status, document.StorageKey, local) && document.DeletedAtUtc is null &&
        (authorizedReviewer || ownerId == actorId && eligibleMember);

    public async Task<ExpertDocumentDownload?> OpenAsync(Guid id, ClaimsPrincipal actor, CancellationToken ct = default,
        bool ownerOnly = false)
    {
        if (actor.Identity?.IsAuthenticated != true ||
            !Guid.TryParse(actor.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
            return null;
        var resource = await db.ExpertApplicationDocuments.AsNoTracking()
            .Where(d => d.Id == id).Select(d => new { Document = d, OwnerId = d.Revision.Application.UserId })
            .SingleOrDefaultAsync(ct);
        if (resource is null) return null;
        var reviewer = !ownerOnly && (await authorization.AuthorizeAsync(actor, ExpertReviewRequirement.Policy)).Succeeded;
        var eligibleMember = resource.OwnerId == actorId &&
            (await authorization.AuthorizeAsync(actor, SecurityPolicies.CompleteProfile)).Succeeded;
        if (!CanAccess(resource.Document, resource.OwnerId, actorId, reviewer, eligibleMember, localDocuments?.IsAvailable == true)) return null;
        try
        {
            var stream = new FileStream(storage.Resolve(resource.Document.StorageKey), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length == resource.Document.SizeBytes)
                return new ExpertDocumentDownload(stream, resource.Document.DisplayFileName, resource.Document.ContentType);
            await stream.DisposeAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return null;
    }

    // The caller commits the revision, metadata and lifecycle event in this same transaction.
    public async Task VerifyStagedFilesAsync(IReadOnlyList<ExpertApplicationDocument> documents, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Attaching staged files requires a serializable transaction.");
        var cutoff = clock.GetUtcNow().UtcDateTime.AddHours(-24);
        foreach (var document in documents.OrderBy(d => d.StorageKey, StringComparer.Ordinal))
        {
            if (document.CreatedAtUtc <= cutoff ||
                await StorageKeyExistsWithLockAsync(document.StorageKey, ct) ||
                !File.Exists(storage.Resolve(document.StorageKey)))
                throw new InvalidDataException("The staged document has expired or is unavailable.");
        }
    }

    // Maintenance only. The configured private root must belong exclusively to this database.
    public async Task CleanupAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var path in Directory.EnumerateFiles(storage.Root(), "*.pdf"))
        {
            ct.ThrowIfCancellationRequested();
            var key = Path.GetFileNameWithoutExtension(path);
            if (key.Length != 64 || !key.All(Uri.IsHexDigit) || key != key.ToUpperInvariant() ||
                File.GetLastWriteTimeUtc(path) > now.AddHours(-24)) continue;
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!await StorageKeyExistsWithLockAsync(key, ct))
                Delete(key);
            await transaction.CommitAsync(ct);
        }

        var dueIds = await db.ExpertApplicationDocuments.AsNoTracking()
            .Where(d => d.DeletedAtUtc == null && d.RetainUntilUtc <= now).Select(d => d.Id).ToListAsync(ct);
        foreach (var id in dueIds)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var document = await db.ExpertApplicationDocuments.Include(d => d.Revision).ThenInclude(r => r.Application)
                .SingleAsync(d => d.Id == id, ct);
            var application = document.Revision.Application;
            var isCurrent = document.Revision.RevisionNumber == application.CurrentRevisionNumber;
            if (document.DeletedAtUtc is null && document.RetainUntilUtc <= now &&
                (!isCurrent || RetentionDeadline(application.Status, now).HasValue) && Delete(document.StorageKey))
            {
                document.DeletedAtUtc = now;
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            db.Entry(document).State = EntityState.Detached;
            db.Entry(document.Revision).State = EntityState.Detached;
            db.Entry(application).State = EntityState.Detached;
        }
    }

    private async Task<bool> StorageKeyExistsWithLockAsync(string key, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM dbo.ExpertApplicationDocuments
            WITH (UPDLOCK, HOLDLOCK, INDEX(IX_ExpertApplicationDocuments_StorageKey))
            WHERE StorageKey = {key}
            """).ToListAsync(ct);
        return rows.Count != 0;
    }

    private bool Delete(string key)
    {
        try { File.Delete(storage.Resolve(key)); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logger.LogWarning("Private document cleanup failed. The file is eligible for retry.");
            return false;
        }
    }
}
