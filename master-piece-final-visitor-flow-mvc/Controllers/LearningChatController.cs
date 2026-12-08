using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[Authorize(Policy = SecurityPolicies.CompleteProfile)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LearningChatController(ApplicationDbContext db, PeerSessionService sessions,
    IAuthorizationService authorization, TimeProvider clock, ChatPdfStorage? pdf = null) : Controller
{
    private bool AllowPdf => pdf?.Allows(HttpContext) == true;
    private const int PageSize = 40;
    private Guid Actor => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private IQueryable<LearningRequest> Conversations => User.IsInRole("Admin")
        ? db.LearningRequests.Where(_ => false)
        : db.LearningRequests.AsNoTracking().Where(r => r.Status == RequestStatus.Accepted &&
            (r.TeacherId == Actor || r.LearnerId == Actor) &&
            (!r.IsExpertBooking || db.Set<ExpertBooking>().Any(b => b.Session.LearningRequestId == r.Id &&
                b.LearnerId == r.LearnerId)));

    [HttpGet("/chat.html")]
    public async Task<IActionResult> Index(long? requestId, CancellationToken ct)
    {
        var selected = requestId.HasValue ? await FindAsync(requestId.Value, ct) : null;
        if (requestId.HasValue && selected is null) return NotFound();
        var rows = await Conversations.Select(r => new
            {
                r.Id,
                r.IsExpertBooking,
                SessionStartsAt = db.Set<ExpertBooking>().Where(b => r.IsExpertBooking &&
                    b.Session.LearningRequestId == r.Id && b.LearnerId == r.LearnerId)
                    .OrderBy(b => b.Id).Select(b => (DateTimeOffset?)b.Session.StartsAt).FirstOrDefault(),
                Skill = r.Skill.NameEn,
                Partner = Actor == r.TeacherId ? r.Learner.FullName : r.Teacher.FullName,
                ProfileImage = Actor == r.TeacherId ? r.Learner.ProfileImageUrl : r.Teacher.ProfileImageUrl,
                LastBody = db.Messages.Where(m => m.LearningRequestId == r.Id)
                    .OrderByDescending(m => m.SentAtUtc).ThenByDescending(m => m.Id)
                    .Select(m => m.Body).FirstOrDefault(),
                LastAt = db.Messages.Where(m => m.LearningRequestId == r.Id).Max(m => (DateTime?)m.SentAtUtc),
                Unread = db.Messages.Count(m => m.LearningRequestId == r.Id && m.SenderId != Actor && m.ReadAtUtc == null)
            })
            .OrderByDescending(r => r.LastAt).ThenByDescending(r => r.Id)
            .Select(r => new ChatConversation(r.Id, r.Skill, r.Partner, r.ProfileImage, r.LastBody, r.LastAt, r.Unread, r.IsExpertBooking, r.SessionStartsAt))
            .ToListAsync(ct);
        var canSend = selected is not null && await CanSendAsync(selected, ct);
        var conversations = rows.Select(row => row with
        {
            ProfileImage = SkillDiscoveryService.SafePublicImageUrl(row.ProfileImage)
        }).ToList();
        return View("~/Views/Sessions/Chat.cshtml", new LearningChatPage(conversations, requestId, canSend, AllowPdf));
    }

    [HttpGet("/chat/{id:long}/messages")]
    public async Task<IActionResult> Messages(long id, long? after, long? before, CancellationToken ct)
    {
        var request = await FindAsync(id, ct);
        if (request is null) return NotFound();
        if (after.HasValue && before.HasValue) return BadRequest();
        var messages = db.Messages.AsNoTracking().Where(m => m.LearningRequestId == id);
        if ((after ?? before) is long anchor)
        {
            var pivot = await messages.Where(m => m.Id == anchor).Select(m => new { m.SentAtUtc }).SingleOrDefaultAsync(ct);
            if (pivot is null) return BadRequest();
            messages = after.HasValue
                ? messages.Where(m => m.SentAtUtc > pivot.SentAtUtc || m.SentAtUtc == pivot.SentAtUtc && m.Id > anchor)
                : messages.Where(m => m.SentAtUtc < pivot.SentAtUtc || m.SentAtUtc == pivot.SentAtUtc && m.Id < anchor);
        }
        var rows = await (after.HasValue ? messages.OrderBy(m => m.SentAtUtc).ThenBy(m => m.Id)
                : messages.OrderByDescending(m => m.SentAtUtc).ThenByDescending(m => m.Id))
            .Take(PageSize + 1).Select(m => new ChatMessage(m.Id, m.Body, m.SentAtUtc, m.SenderId == Actor,
                m.SenderId != Actor && m.ReadAtUtc == null)).ToListAsync(ct);
        var more = rows.Count > PageSize;
        if (more) rows.RemoveAt(PageSize);
        if (!after.HasValue) rows.Reverse();
        if (AllowPdf && rows.Count > 0)
        {
            var ids = rows.Select(row => row.Id).ToArray();
            var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-ChatPdfStorage.RetentionDays);
            var attachments = await db.Set<ChatAttachment>().AsNoTracking()
                .Where(a => ids.Contains(a.MessageId) && a.UploadedAtUtc > cutoff)
                .Select(a => new { a.MessageId, a.FileName, a.SizeBytes }).ToDictionaryAsync(a => a.MessageId, ct);
            rows = rows.Select(row => attachments.TryGetValue(row.Id, out var a)
                ? row with { Pdf = new ChatPdf(a.FileName, a.SizeBytes, $"/chat/{id}/pdf/{row.Id}") }
                : row).ToList();
        }
        var canSend = await CanSendAsync(request, ct);
        return Json(new { messages = rows, more, canSend, archived = request.Archived });
    }

    [HttpPost("/chat/{id:long}/messages"), ValidateAntiForgeryToken, EnableRateLimiting("learning-chat-send")]
    [RequestSizeLimit(ChatPdfStorage.MaxRequestBytes), RequestFormLimits(MultipartBodyLengthLimit = ChatPdfStorage.MaxFileBytes)]
    public async Task<IActionResult> Send(long id, string? body, CancellationToken ct, IFormFile? attachment = null)
    {
        var access = await FindAsync(id, ct);
        if (access is null) return NotFound();
        if (!ModelState.IsValid) return BadRequest("The message or attachment could not be read.");
        if (Request.HasFormContentType && Request.Form.Files.Count != (attachment is null ? 0 : 1))
            return BadRequest("Select at most one PDF.");
        if (body?.Length > 4000 || (attachment is null && !ValidBody(body)))
            return BadRequest("Enter a message of 1 to 4000 characters or attach a PDF.");
        if (attachment is not null && !AllowPdf) return Forbid();
        if (attachment is not null && !await CanSendAsync(access, ct))
            return Conflict("This conversation is read-only.");

        ChatAttachment? staged = null;
        var commitAttempted = false;
        try
        {
            if (attachment is not null) staged = await pdf!.StageAsync(attachment, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await sessions.LockAsync($"SkillSwap:Request:{id}", ct)) return StatusCode(503);
            var request = await FindAsync(id, ct);
            if (request is null) return NotFound();
            if (!await CanSendAsync(request, ct)) return Conflict("This conversation is read-only.");
            var now = clock.GetUtcNow().UtcDateTime;
            if (staged is not null)
            {
                if (!await sessions.LockAsync($"SkillSwap:ChatPdfQuota:{Actor:D}", ct)) return StatusCode(503);
                now = clock.GetUtcNow().UtcDateTime;
                var (start, end) = JordanTime.DayBoundsUtc(now);
                var used = await db.Set<ChatAttachment>().Where(a => a.Message.SenderId == Actor &&
                        a.UploadedAtUtc >= start && a.UploadedAtUtc < end)
                    .SumAsync(a => (long)a.SizeBytes, ct);
                if (used + staged.SizeBytes > ChatPdfStorage.DailyBytes)
                    return StatusCode(StatusCodes.Status429TooManyRequests, "The daily PDF limit is 50 MiB per Jordan calendar day.");
                if (!await sessions.LockAsync(ChatPdfStorage.FileLock(staged.StorageKey), ct)) return StatusCode(503);
                using var stagedFile = pdf!.Open(staged);
                if (stagedFile is null) return StatusCode(503, "The staged PDF could not be read.");
                var current = await FindAsync(id, ct);
                if (current is null) return NotFound();
                if (!await CanSendAsync(current, ct)) return Conflict("This conversation is read-only.");
                staged.UploadedAtUtc = now;
            }

            var last = await db.Messages.Where(m => m.LearningRequestId == id).MaxAsync(m => (DateTime?)m.SentAtUtc, ct);
            var message = new Message { LearningRequestId = id, SenderId = Actor, Body = body?.Trim() ?? "",
                SentAtUtc = last.HasValue && last.Value > now ? DateTime.SpecifyKind(last.Value, DateTimeKind.Utc) : now };
            db.Messages.Add(message);
            if (staged is not null)
            {
                staged.Message = message;
                db.Add(staged);
            }
            await db.SaveChangesAsync(ct);
            commitAttempted = true;
            await transaction.CommitAsync(ct);
            var display = staged is null ? null : new ChatPdf(staged.FileName, staged.SizeBytes, $"/chat/{id}/pdf/{message.Id}");
            return Json(new ChatMessage(message.Id, message.Body, message.SentAtUtc, true, false, display));
        }
        catch (InvalidDataException ex) when (attachment is not null)
        {
            return BadRequest(ex.Message);
        }
        catch (Exception ex) when (attachment is not null && ex is IOException or UnauthorizedAccessException or DbUpdateException or SqlException)
        {
            return StatusCode(503, "The PDF could not be saved. Check the conversation before trying again.");
        }
        finally
        {
            if (staged is not null && !commitAttempted) pdf!.TryDelete(staged.StorageKey);
        }
    }

    [HttpGet("/chat/{id:long}/pdf/{messageId:long}")]
    public async Task<IActionResult> Download(long id, long messageId, CancellationToken ct)
    {
        if (!AllowPdf || await FindAsync(id, ct) is null) return NotFound();
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-ChatPdfStorage.RetentionDays);
        var attachment = await db.Set<ChatAttachment>().AsNoTracking().SingleOrDefaultAsync(a =>
            a.MessageId == messageId && a.Message.LearningRequestId == id && a.UploadedAtUtc > cutoff, ct);
        if (attachment is null || pdf!.Open(attachment) is not { } stream) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(stream, "application/pdf", attachment.FileName);
    }

    [HttpPost("/chat/{id:long}/read"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Read(long id, [FromForm] long[] ids, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is null) return NotFound();
        if (ids.Length is < 1 or > PageSize) return BadRequest();
        await db.Messages.Where(m => m.LearningRequestId == id && m.SenderId != Actor &&
                m.ReadAtUtc == null && ids.Contains(m.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.ReadAtUtc, clock.GetUtcNow().UtcDateTime), ct);
        return NoContent();
    }

    [HttpGet("/chat/unread")]
    public async Task<IActionResult> Unread(CancellationToken ct)
    {
        var conversations = Conversations;
        return Json(await db.Messages.CountAsync(m => conversations.Any(r => r.Id == m.LearningRequestId) &&
            m.SenderId != Actor && m.ReadAtUtc == null, ct));
    }

    public static bool ValidBody(string? body) => body is { Length: <= 4000 } && !string.IsNullOrWhiteSpace(body);

    private async Task<bool> CanSendAsync(ChatAccess access, CancellationToken ct) =>
        !access.Archived && await sessions.EligibleParticipants(access.Request).CountAsync(ct) == 2;

    private async Task<ChatAccess?> FindAsync(long id, CancellationToken ct)
    {
        var request = await Conversations.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (request is null || !await sessions.EligibleParticipants(request).ContainsAsync(Actor, ct))
            return null;
        if (!request.IsExpertBooking)
            return (await authorization.AuthorizeAsync(User, request, RequestOperation.View)).Succeeded
                ? new ChatAccess(request, request.EndedAtUtc.HasValue) : null;

        var booking = await db.Set<ExpertBooking>().AsNoTracking()
            .Where(b => b.Session.LearningRequestId == id && b.LearnerId == request.LearnerId)
            .Select(b => new { b.ConfirmedAtUtc, b.Session.StartsAt, b.Session.DurationMinutes, b.Session.Status })
            .SingleOrDefaultAsync(ct);
        if (booking is null) return null;
        var now = clock.GetUtcNow();
        var archived = booking.Status is not (SessionStatus.Scheduled or SessionStatus.Completed) ||
            request.EndedAtUtc.HasValue || now < booking.ConfirmedAtUtc ||
            now >= booking.StartsAt.AddMinutes(booking.DurationMinutes).AddHours(24);
        return new ChatAccess(request, archived);
    }

    private sealed record ChatAccess(LearningRequest Request, bool Archived);
}
