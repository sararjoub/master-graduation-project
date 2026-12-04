using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

[Authorize(Policy = SecurityPolicies.CompleteProfile)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class VideoMeetingController(ApplicationDbContext db, PeerSessionService sessions,
    IAuthorizationService authorization, IOptions<VideoMeetingOptions> options, TimeProvider clock) : Controller
{
    private Guid Actor => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) ? actor : Guid.Empty;

    [HttpPost("/meetings/{id:long}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Open(long id, CancellationToken ct)
    {
        var requestId = await db.LearningSessions.Where(s => s.Id == id)
            .Select(s => (long?)s.LearningRequestId).SingleOrDefaultAsync(ct);
        if (requestId is null) return NotFound();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await sessions.LockAsync($"SkillSwap:Request:{requestId}", ct)) return StatusCode(503);
        var session = await FindAsync(id, ct);
        if (session is null) return NotFound();
        if (!CanOpen(session))
            return session.LearningRequest.IsExpertBooking ? Redirect("/sessions.html#expert-sessions") :
                RedirectToAction("SessionDetails", "Sessions", new { id });
        var bookingId = session.LearningRequest.IsExpertBooking ? await BookingIdAsync(id, ct) : null;
        if (bookingId.HasValue && Actor != session.LearningRequest.TeacherId && session.MeetingProviderId is null)
            return Redirect("/sessions.html#expert-sessions");

        if (session.MeetingProviderId is null)
        {
            session.MeetingProviderId = "skillswap-jitsi-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }
        if (bookingId is long booking)
            await RecordAsync(booking, ExpertAttendanceKind.Access, ExpertAttendanceSource.Server, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpGet("/meetings/{id:long}")]
    public async Task<IActionResult> Index(long id, CancellationToken ct)
    {
        var session = await FindAsync(id, ct);
        if (session is null) return NotFound();
        var request = session.LearningRequest;
        var name = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var displayName = Guid.TryParse(name, out var actor) && request.TeacherId == actor
            ? request.Teacher.FullName : request.Learner.FullName;
        var availability = Availability(session);
        var expert = request.IsExpertBooking;
        var room = CanOpen(session) ? session.MeetingProviderId : null;
        if (expert && room is not null && await BookingIdAsync(id, ct) is long booking &&
            !await HasAccessAsync(booking, ct)) room = null;
        return View("~/Views/Sessions/ZoomMeeting.cshtml", new VideoMeetingPage(session.Id, session.Title ?? request.Skill.NameEn, request.Skill.NameEn,
            request.Teacher.FullName, request.Learner.FullName, session.StartsAt, session.DurationMinutes,
            displayName, room, options.Value.Domain, availability) { IsExpert = expert });
    }

    private async Task<LearningSession?> FindAsync(long id, CancellationToken ct)
    {
        var session = await db.LearningSessions.Include(s => s.LearningRequest).ThenInclude(r => r.Teacher)
            .Include(s => s.LearningRequest).ThenInclude(r => r.Learner)
            .Include(s => s.LearningRequest).ThenInclude(r => r.Skill)
            .SingleOrDefaultAsync(s => s.Id == id && s.LearningRequest.Status == RequestStatus.Accepted, ct);
        if (session is null) return null;
        var eligible = sessions.EligibleParticipants(session.LearningRequest);
        if (!session.LearningRequest.IsExpertBooking)
            return (await authorization.AuthorizeAsync(User, session.LearningRequest, RequestOperation.View)).Succeeded &&
                await eligible.ContainsAsync(Actor, ct) ? session : null;
        if (Actor != session.LearningRequest.TeacherId && Actor != session.LearningRequest.LearnerId)
            return null;
        var participants = await eligible.ToListAsync(ct);
        return participants.Count == 2 && participants.Contains(Actor) && await BookingIdAsync(id, ct) is not null
            ? session : null;
    }

    [HttpPost("/meetings/{id:long}/attendance"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Attendance(long id, string? kind, CancellationToken ct)
    {
        var indicator = kind switch
        {
            "joined" => ExpertAttendanceKind.Joined,
            "left" => ExpertAttendanceKind.Left,
            _ => (ExpertAttendanceKind?)null
        };
        if (indicator is null) return BadRequest();
        var target = await db.LearningSessions.Where(s => s.Id == id && s.LearningRequest.IsExpertBooking)
            .Select(s => (long?)s.LearningRequestId).SingleOrDefaultAsync(ct);
        if (target is null) return NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await sessions.LockAsync($"SkillSwap:Request:{target}", ct)) return StatusCode(503);
        var session = await FindAsync(id, ct);
        if (session is null) return NotFound();
        if (session.MeetingProviderId is null ||
            await BookingIdAsync(id, ct) is not long booking || !await HasAccessAsync(booking, ct))
            return Conflict();
        if (!CanOpen(session))
        {
            var end = session.StartsAt.AddMinutes(session.DurationMinutes);
            var now = clock.GetUtcNow();
            if (indicator != ExpertAttendanceKind.Left ||
                session.Status is not (SessionStatus.Scheduled or SessionStatus.Completed) ||
                now < end || now >= end.AddMinutes(ExpertSettlementService.LeaveGraceMinutes) ||
                !await db.Set<ExpertAttendanceIndicator>().AnyAsync(i => i.ExpertBookingId == booking &&
                    i.ParticipantId == Actor && i.Kind == ExpertAttendanceKind.Joined &&
                    i.Source == ExpertAttendanceSource.Client, ct))
                return Conflict();
        }

        await RecordAsync(booking, indicator.Value, ExpertAttendanceSource.Client, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    private Task<long?> BookingIdAsync(long session, CancellationToken ct) =>
        db.Set<ExpertBooking>().Where(b => b.LearningSessionId == session).Select(b => (long?)b.Id).SingleOrDefaultAsync(ct);

    private Task<bool> HasAccessAsync(long booking, CancellationToken ct) =>
        db.Set<ExpertAttendanceIndicator>().AnyAsync(i => i.ExpertBookingId == booking && i.ParticipantId == Actor &&
            i.Source == ExpertAttendanceSource.Server && i.Kind == ExpertAttendanceKind.Access, ct);

    private async Task RecordAsync(long booking, ExpertAttendanceKind kind, ExpertAttendanceSource source, CancellationToken ct)
    {
        if (await db.Set<ExpertAttendanceIndicator>().AnyAsync(i => i.ExpertBookingId == booking &&
            i.ParticipantId == Actor && i.Kind == kind && i.Source == source, ct)) return;
        db.Add(new ExpertAttendanceIndicator { ExpertBookingId = booking, ParticipantId = Actor, Kind = kind,
            Source = source, ReceivedAtUtc = clock.GetUtcNow() });
    }

    private bool CanOpen(LearningSession session) => Availability(session) == "Meeting is available.";

    private string Availability(LearningSession session) =>
        options.Value.Availability(session.Status, session.LearningRequest.EndedAtUtc is null,
            session.StartsAt, session.DurationMinutes, clock.GetUtcNow(), session.MeetingProviderId, session.MeetingJoinUrl);
}
