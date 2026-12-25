using Microsoft.AspNetCore.Identity;
using SkillsSwap.Services.Email;
using System.Net;
using System.Net.Http.Json;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PdfSharp.Pdf;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

[CollectionDefinition("SQL Server integration serial", DisableParallelization = true)]
public sealed class SqlServerIntegrationSerialCollection { }

public sealed class AcademicPathSqlFactAttribute : FactAttribute
{
    public AcademicPathSqlFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SKILLSWAP_PHASE10C_SQL") != "1")
            Skip = "Requires the dedicated Phase 10C SQL Server test database.";
    }
}

public sealed class AcademicAcceptanceSqlFactAttribute : FactAttribute
{
    public AcademicAcceptanceSqlFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SKILLSWAP_PHASE10D_SQL") != "1")
            Skip = "Requires the dedicated Phase 10D SQL Server test database.";
    }
}

[Collection("SQL Server integration serial")]
public sealed partial class ExpertMemberWorkflowTests
{
    private const string Connection = "Server=localhost;Database=SkillsSwap_Phase07B_Integration;Integrated Security=True;TrustServerCertificate=True";


    [SqlServerExpertFoundationFact]
    public async Task Phase14D_guest_discovery_requires_auth_and_member_navigation_is_shared()
    {
        var capture = Environment.GetEnvironmentVariable("SKILLSWAP_14D_BROWSER_SCRIPT") is { Length: > 0 };
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: capture);
        using var guest = fixture.Visitor();
        using var basic = fixture.Client(fixture.Other);
        using var plus = fixture.Client();
        var slug = await fixture.SlugAsync(fixture.Skill);
        var details = "/skill-details.html?slug=" + slug;
        var discover = "/skill-partners.html?skillSlug=" + slug;
        Assert.Contains("Browse All Categories", await guest.GetStringAsync("/categories.html"));
        Assert.Contains("href=\"" + discover + "\"", await guest.GetStringAsync(details));
        foreach (var path in new[] { discover, "/skill-partners.html", "/expert-profile.html",
            "/exchange-request.html", "/expert-booking.html", "/career-path/start/1" })
        {
            using var denied = await guest.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
        foreach (var client in new[] { basic, plus })
        {
            var html = await client.GetStringAsync(discover + "&lang=ar");
            Assert.Matches("""<title[^>]*>Learn [^<]+</title>""", html);
            Assert.Contains("data-title-ar=", html);
            foreach (var path in new[] { "/home.html", "/dashboard.html", "/categories.html", "/profile.html",
                "/career-path.html", "/sessions.html", "/subscription.html", discover })
            {
                var page = await client.GetStringAsync(path);
                var nav = Regex.Match(page, """<div class="navbar-links">([\s\S]*?)</div>""").Groups[1].Value;
                Assert.Equal(new[] { "Dashboard", "Categories", "Career Path", "Find Partners" },
                    Regex.Matches(nav, """>([^<]+)</a>""").Select(m => m.Groups[1].Value.Trim()).ToArray());
                Assert.Contains("id=\"avatarBtn\"", page);
                Assert.Contains("id=\"siteLogoutForm\"", page);
            }
        }
        var home = await guest.GetStringAsync("/home.html");
        foreach (var (key, glyph) in new[] { ("education","🎓"), ("technology","💻"), ("handmade","🎨"),
            ("entertainment","🎬"), ("business","💼"), ("health","❤️") })
            Assert.Matches("data-category=\"" + key + "\"[^>]*>\\s*<div class=\"cat-icon\">" +
                Regex.Escape(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(glyph)), home);
        if (capture) await CaptureExpertAsync(basic, discover, details, "Discovery", "SKILLSWAP_14D_BROWSER_SCRIPT");
    }

    [SqlServerExpertFoundationFact]
    public async Task Expert_upload_gate_rejects_ineligible_requests_before_reading_multipart()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true);
        using var basic = fixture.Client(fixture.Other);
        using var plus = fixture.Client();
        var basicPage = await basic.GetStringAsync("/apply-expert.html");
        Assert.Contains("Upgrade to Plus", basicPage);
        Assert.DoesNotContain("data-expert-form", basicPage);
        using var malformed = new StringContent("invalid multipart without a boundary");
        malformed.Headers.ContentType = new MediaTypeHeaderValue("multipart/form-data");
        using var blocked = await basic.PostAsync("/apply-expert.html", malformed);
        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        var eligible = await plus.GetStringAsync("/apply-expert.html");
        Assert.Contains("data-expert-form", eligible);
        await fixture.ExpirePlusAsync();
        using var expiredPost = await Submit(plus, fixture.Skill, eligible);
        Assert.Equal(HttpStatusCode.Redirect, expiredPost.StatusCode);
        Assert.Equal("/apply-expert.html", expiredPost.Headers.Location?.OriginalString);
        var expired = await plus.GetStringAsync("/apply-expert.html");
        Assert.Contains("Renew Plus", expired);
        Assert.DoesNotContain("data-expert-form", expired);
        Assert.False(fixture.Scanner.Called);
        Assert.Equal(0, await fixture.ApplicationCountAsync());
        await fixture.RestorePlusAsync();
        Assert.Contains("data-expert-form", await plus.GetStringAsync("/apply-expert.html"));
        await fixture.RenewWithNewPaymentAsync(forLearner: true);
        var needsSkill = await basic.GetStringAsync("/apply-expert.html");
        Assert.Contains("Add a Teach Skill", needsSkill);
        Assert.DoesNotContain("data-expert-form", needsSkill);
    }

    [SqlServerExpertFoundationFact]
    public async Task HTTP_enforces_eligibility_ownership_antiforgery_rate_limit_and_fail_closed_gate()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: BrowserRequested);
        using var visitor = fixture.Visitor();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/apply-expert.html")).StatusCode);
        using var client = fixture.Client();
        var page = await client.GetStringAsync("/apply-expert.html");
        Assert.Contains("Plus active", page);
        Assert.Contains("Document submission is temporarily unavailable", page);
        Assert.Contains("My Expert Applications", page);
        if (BrowserRequested) await RunBrowserAsync(client, "", "");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/expert-applications/2147483647")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/expert-applications/1/withdraw", new StringContent(""))).StatusCode);
        using var invalidMultipart = new StringContent("intentionally malformed multipart");
        invalidMultipart.Headers.ContentType = new MediaTypeHeaderValue("multipart/form-data");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync("/apply-expert.html", invalidMultipart)).StatusCode);
        Assert.False(fixture.Scanner.Called);
        HttpStatusCode status = 0;
        for (var i = 0; i < 8; i++)
            status = (await client.PostAsync("/apply-expert.html", new StringContent(""))).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Contains("No applications yet", await client.GetStringAsync("/my-expert-applications.html"));
        await fixture.ApplyEligibilityCasesAsync();
    }

    [SqlServerExpertFoundationFact]
    public async Task Synthetic_HTTP_submission_revisions_withdrawal_and_download_use_existing_SQL_foundation()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: BrowserRequested);
        using var client = fixture.Client();
        var form = await client.GetStringAsync("/apply-expert.html");
        var first = await Submit(client, fixture.Skill, form);
        Assert.True(first.StatusCode == HttpStatusCode.Redirect,
            $"Submission returned {first.StatusCode} at {first.RequestMessage?.RequestUri}: " +
            Regex.Match(await first.Content.ReadAsStringAsync(), """<div[^>]*expert-validation[^>]*>(.*?)</div>""",
                RegexOptions.Singleline).Groups[1].Value);
        var path = first.Headers.Location!.OriginalString;
        var details = await client.GetStringAsync(path);
        Assert.Contains("Under review", details);
        Assert.Contains("&lt;script&gt;", details);
        Assert.DoesNotContain("<script>alert(1)</script>", details);
        Assert.Contains("Revision 1", details);
        if (BrowserRequested) await RunBrowserAsync(client, path, Directory.EnumerateFiles(fixture.Root).First());
        var filePath = Regex.Match(details, """href="(/expert-applications/documents/[0-9a-f-]+)" """.TrimEnd()).Groups[1].Value;
        Assert.NotEmpty(filePath);
        using var other = fixture.Client(fixture.Other);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(filePath)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Submit(client, fixture.Skill, form)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Submit(client, fixture.SecondSkill, form)).StatusCode);
        Assert.Equal(2, await fixture.ApplicationCountAsync());

        foreach (var state in new[] { ExpertApplicationStatus.NeedsInformation, ExpertApplicationStatus.Rejected,
            ExpertApplicationStatus.Revoked })
        {
            await fixture.SetStatusAsync(state);
            var resubmit = await client.GetStringAsync(path + "/resubmit");
            Assert.Contains("Previously submitted documents stay", resubmit);
            Assert.Contains("Sample experience", resubmit);
            var next = await Submit(client, fixture.Skill, resubmit, Field(resubmit, "Version"));
            Assert.Equal(HttpStatusCode.Redirect, next.StatusCode);
            Assert.Equal(path, next.Headers.Location?.OriginalString);
        }
        await fixture.SetStatusAsync(ExpertApplicationStatus.Approved);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(path + "/resubmit")).StatusCode);
        await fixture.SetStatusAsync(ExpertApplicationStatus.UnderReview);
        details = await client.GetStringAsync(path);
        Assert.Contains("Revision 4", details);
        await fixture.ExpirePlusAsync();
        using var download = await client.GetAsync(filePath);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(download.Headers.CacheControl?.NoStore);
        Assert.Contains("nosniff", download.Headers.GetValues("X-Content-Type-Options"));
        var withdrawn = await client.PostAsync(path + "/withdraw", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Field(details, "__RequestVerificationToken"),
            ["version"] = Field(details, "version")
        }));
        Assert.Equal(HttpStatusCode.Redirect, withdrawn.StatusCode);
        Assert.Contains("Withdrawn", await client.GetStringAsync(path));
        Assert.Equal(8, await fixture.WithdrawnDocumentsAsync());
        await fixture.RestorePlusAsync();
        var withdrawnForm = await client.GetStringAsync(path + "/resubmit");
        Assert.Equal(HttpStatusCode.Redirect, (await Submit(client, fixture.Skill, withdrawnForm, Field(withdrawnForm, "Version"))).StatusCode);
        Assert.Contains("Revision 5", await client.GetStringAsync(path));
        await fixture.SuspendOwnerAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(filePath)).StatusCode);
    }

    [SqlServerExpertFoundationFact]
    public async Task Concurrent_first_and_revision_submissions_preserve_uniqueness_and_failed_scans_leave_no_rows()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true);
        fixture.Scanner.Result = ExpertDocumentStatus.ScanUnavailable;
        var failed = await fixture.SubmitDirectAsync();
        Assert.Equal(ExpertWriteStatus.Unavailable, failed.Status);
        Assert.Equal(0, await fixture.ApplicationCountAsync());
        Assert.Empty(Directory.EnumerateFiles(fixture.Root));
        fixture.Scanner.Result = ExpertDocumentStatus.Clean;
        fixture.Failure.FailRevision = true;
        Assert.Equal(ExpertWriteStatus.Unavailable, (await fixture.SubmitDirectAsync()).Status);
        Assert.Equal(0, await fixture.ApplicationCountAsync());
        Assert.Empty(Directory.EnumerateFiles(fixture.Root));
        var first = await Task.WhenAll(fixture.SubmitDirectAsync(), fixture.SubmitDirectAsync());
        Assert.Single(first, r => r.Status == ExpertWriteStatus.Saved);
        Assert.Single(first, r => r.Status == ExpertWriteStatus.Conflict);
        await fixture.SetStatusAsync(ExpertApplicationStatus.NeedsInformation);
        var version = await fixture.VersionAsync();
        var next = await Task.WhenAll(fixture.SubmitDirectAsync(version), fixture.SubmitDirectAsync(version));
        Assert.Single(next, r => r.Status == ExpertWriteStatus.Saved);
        Assert.Single(next, r => r.Status == ExpertWriteStatus.Conflict);
        Assert.Equal(1, await fixture.ApplicationCountAsync());
        Assert.Equal(4, Directory.EnumerateFiles(fixture.Root).Count());
        version = await fixture.VersionAsync();
        var withdrawal = fixture.WithdrawDirectAsync(version);
        var decision = fixture.CompetingDecisionAsync(version);
        await Task.WhenAll(withdrawal, decision);
        Assert.Equal(1, (withdrawal.Result.Status == ExpertWriteStatus.Saved ? 1 : 0) + decision.Result);
        await fixture.SetStatusAsync(ExpertApplicationStatus.Approved);
        Assert.Equal(ExpertWriteStatus.Conflict, (await fixture.WithdrawDirectAsync(version)).Status);
        Assert.Equal(ExpertWriteStatus.Conflict, (await fixture.WithdrawDirectAsync(await fixture.VersionAsync())).Status);
    }

    [NotificationSqlFact]
    public async Task Expert_submission_decisions_and_booking_create_scoped_notifications()
    {
        var clock = new ExpertSessionClock();
        await using var fixture = await Fixture.CreateAsync(ready: true, clock: clock, notifications: true);
        using var expert = fixture.Client();
        using var admin = fixture.AdminClient();

        var submitted = await fixture.SubmitDirectAsync();
        Assert.Equal(ExpertWriteStatus.Saved, submitted.Status);
        var applicationId = submitted.ApplicationId!.Value;
        var review = $"/Admin/ExpertApplications/Details?id={applicationId}";
        await Decide(admin, applicationId, await admin.GetStringAsync(review), "NeedsInformation", "Please update the qualification evidence.");
        Assert.Equal(ExpertWriteStatus.Saved, (await fixture.SubmitDirectAsync(await fixture.VersionAsync())).Status);
        await Decide(admin, applicationId, await admin.GetStringAsync(review), "Approved", null);

        var day = DateTime.UtcNow.Date.AddDays(1);
        await fixture.PrepareBookingTestAsync(day, jordanSchedule: true);
        using var scope = fixture.Host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ExpertBookingService>();
        var request = new ExpertBookingInput { ExpertId = fixture.OwnerId, SkillId = fixture.Skill,
            Start = new DateTimeOffset(day.AddHours(9)), ConfirmationKey = Guid.NewGuid(), AcceptPolicy = true };
        var booking = await service.ConfirmAsync(fixture.Other, request, default);
        Assert.NotNull(booking.Id);
        Assert.Equal(booking.Id, (await service.ConfirmAsync(fixture.Other, request, default)).Id);

        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var applicant = await db.PlatformNotifications.AsNoTracking().Where(n =>
            n.RecipientId == fixture.OwnerId && n.SkillId == fixture.Skill).ToListAsync();
        Assert.Equal(2, applicant.Count(n => n.Kind == NotificationKind.ExpertSubmitted));
        Assert.Single(applicant, n => n.Kind == NotificationKind.ExpertNeedsInformation);
        Assert.Single(applicant, n => n.Kind == NotificationKind.ExpertApproved);
        Assert.Single(applicant, n => n.Kind == NotificationKind.ExpertBookingConfirmed);
        Assert.Equal(2, await db.PlatformNotifications.CountAsync(n => n.RecipientId == fixture.ReviewerId &&
            n.Kind == NotificationKind.ExpertReviewPending && n.RelatedId == applicationId));
        Assert.Equal(1, await db.PlatformNotifications.CountAsync(n => n.RecipientId == fixture.Other &&
            n.Kind == NotificationKind.ExpertBookingConfirmed));
        var text = await new NotificationInbox(db, clock).ListAsync(fixture.OwnerId, NotificationAudience.Member,
            false, NotificationKind.ExpertNeedsInformation, false, 0, 20, default);
        Assert.DoesNotContain("qualification evidence", Assert.Single(text).Description);
    }

    [SqlServerExpertFoundationFact]
    public async Task Admin_HTTP_reviews_current_revision_and_owner_sees_audited_decisions()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: BrowserRequested);
        using var visitor = fixture.Visitor();
        using var member = fixture.Client();
        using var admin = fixture.AdminClient();
        const string list = "/Admin/admin-html/expert-applications.html";
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(list)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(list)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(list)).StatusCode);
        Assert.Contains("No applications match these filters", await admin.GetStringAsync(list + "?Search=never-a-fixture"));
        var first = await fixture.SubmitDirectAsync();
        Assert.Equal(ExpertWriteStatus.Saved, first.Status);
        var id = first.ApplicationId!.Value;
        var path = $"/Admin/admin-html/expert-application.html?id={id}";
        var ownerPath = $"/expert-applications/{id}";
        Assert.Contains("Synthetic expert candidate", await admin.GetStringAsync(list + "?Search=Synthetic+expert"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path + "&revision=999")).StatusCode);
        var html = await admin.GetStringAsync(path);
        Assert.Contains("Revision 1", html);
        Assert.Contains("Current", html);
        if (BrowserRequested) await RunBrowserAsync(admin, path, "", admin: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/Admin/expert-applications/decision?id=" + id, new StringContent(""))).StatusCode);
        var docs = Regex.Match(html, """href="(/Admin/expert-applications/documents/[0-9a-f-]+)""").Groups[1].Value;
        Assert.NotEmpty(docs);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(docs)).StatusCode);
        using var download = await admin.GetAsync(docs);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(download.Headers.CacheControl?.NoStore);
        Assert.Contains("nosniff", download.Headers.GetValues("X-Content-Type-Options"));
        Assert.DoesNotContain(fixture.Root, html);
        var documentId = Guid.Parse(docs.Split('/')[^1]);
        foreach (var (scan, deleted) in new[] { (ExpertDocumentStatus.ScanUnavailable, false),
            (ExpertDocumentStatus.Pending, false), (ExpertDocumentStatus.Rejected, false), (ExpertDocumentStatus.Clean, true) })
        {
            await fixture.OverrideDocumentAsync(documentId, scan, deleted);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(docs)).StatusCode);
            var blocked = await DecisionFeedback(admin, id, path, html, "Approved", null);
            Assert.Contains("all required PDFs validated, scanned and available", blocked);
        }
        await fixture.OverrideDocumentAsync(documentId, ExpertDocumentStatus.Clean, false);

        await Decide(admin, id, html, "Rejected", "short");
        Assert.Contains("1,500 characters", await admin.GetStringAsync(path));
        await Decide(admin, id, html, "NeedsInformation", "Please provide more qualification evidence.");
        Assert.Contains("Please provide more qualification evidence.", await member.GetStringAsync(ownerPath));
        Assert.Equal(0, await fixture.WithdrawnDocumentsAsync());
        var next = await fixture.SubmitDirectAsync(await fixture.VersionAsync());
        Assert.Equal(ExpertWriteStatus.Saved, next.Status);
        Assert.Contains("The application changed", await DecisionFeedback(admin, id, path, html, "Approved", null));
        Assert.DoesNotContain("Review actions", await admin.GetStringAsync(path + "&revision=1"));
        var latest = await admin.GetStringAsync(path);
        await Decide(admin, id, latest, "Rejected", "Insufficient professional practice.");
        Assert.Contains("Insufficient professional practice.", await member.GetStringAsync(ownerPath));
        Assert.Equal(4, await fixture.WithdrawnDocumentsAsync());
        Assert.Equal(ExpertWriteStatus.Saved, (await fixture.SubmitDirectAsync(await fixture.VersionAsync())).Status);
        var ready = await admin.GetStringAsync(path);
        await fixture.ExpirePlusAsync();
        await Decide(admin, id, ready, "Approved", "Reviewed professional qualification.");
        Assert.Contains("Expert service eligibility is inactive", await member.GetStringAsync(ownerPath));
        Assert.Equal(4, await fixture.WithdrawnDocumentsAsync());
        var approved = await admin.GetStringAsync(path);
        Assert.Contains("Synthetic reviewer", approved);
        // A confirmation is required even if the request was manually constructed.
        await Decide(admin, id, approved, "Revoked", "Qualification no longer applies.", revoke: true, confirm: false);
        Assert.Contains("Check the decision", await admin.GetStringAsync(path));
        await Decide(admin, id, approved, "Revoked", "Qualification no longer applies.", revoke: true);
        Assert.Contains("Qualification no longer applies.", await member.GetStringAsync(ownerPath));
        Assert.Equal(6, await fixture.WithdrawnDocumentsAsync());
        await fixture.RestorePlusAsync();
        Assert.Equal(ExpertWriteStatus.Saved, (await fixture.SubmitDirectAsync(await fixture.VersionAsync())).Status);
        Assert.Contains("Under review", await member.GetStringAsync(ownerPath));
        await fixture.SuspendReviewerAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(docs)).StatusCode);
    }

    [SqlServerExpertFoundationFact]
    public async Task Admin_SQL_conflicts_missing_document_and_injected_failure_preserve_review_integrity()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true);
        var saved = await fixture.SubmitDirectAsync();
        var id = saved.ApplicationId!.Value;
        var version = await fixture.VersionAsync();
        var file = Directory.EnumerateFiles(fixture.Root).First();
        File.Move(file, file + ".hold");
        try { Assert.Equal(ExpertReviewResult.DocumentsUnavailable, await fixture.AdminDecisionAsync(id, version, ExpertApplicationEventType.Approved)); }
        finally { File.Move(file + ".hold", file); }
        fixture.Failure.FailDecision = true;
        Assert.Equal(ExpertReviewResult.Unavailable, await fixture.AdminDecisionAsync(id, version, ExpertApplicationEventType.Rejected));
        Assert.Equal(version, await fixture.VersionAsync());
        Assert.Equal(0, await fixture.WithdrawnDocumentsAsync());
        var decisions = await Task.WhenAll(fixture.AdminDecisionAsync(id, version, ExpertApplicationEventType.Approved),
            fixture.AdminDecisionAsync(id, version, ExpertApplicationEventType.Rejected, secondReviewer: true));
        Assert.Single(decisions, x => x == ExpertReviewResult.Saved);
        Assert.Single(decisions, x => x == ExpertReviewResult.Conflict);
        Assert.Equal(1, await fixture.AuditDecisionCountAsync());
    }

    [SqlServerExpertFoundationFact]
    public async Task Admin_search_and_pagination_are_bounded_and_preserve_filters()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false);
        await fixture.SeedPaginationAsync();
        using var admin = fixture.AdminClient();
        var url = "/Admin/admin-html/expert-applications.html?Search=Synthetic+expert+candidate&Status=UnderReview&Oldest=true";
        var first = await admin.GetStringAsync(url);
        Assert.Contains("Page 1 of 2", first);
        Assert.Equal(15, Regex.Matches(first, ">View details</a>").Count);
        var next = Regex.Match(first, """href="([^"]+)"[^>]*>Next</a>""");
        Assert.True(next.Success);
        var second = await admin.GetStringAsync(WebUtility.HtmlDecode(next.Groups[1].Value));
        Assert.Contains("Page 2 of 2", second);
        Assert.Single(Regex.Matches(second, ">View details</a>"));
    }

    [SqlServerExpertFoundationFact]
    public async Task Approval_competing_with_member_withdrawal_and_concurrent_revocations_have_one_winner()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true);
        var application = await fixture.SubmitDirectAsync();
        var id = application.ApplicationId!.Value;
        var version = await fixture.VersionAsync();
        var review = fixture.AdminDecisionAsync(id, version, ExpertApplicationEventType.Approved);
        var withdrawal = fixture.WithdrawDirectAsync(version);
        await Task.WhenAll(review, withdrawal);
        Assert.Equal(1, (review.Result == ExpertReviewResult.Saved ? 1 : 0) +
            (withdrawal.Result.Status == ExpertWriteStatus.Saved ? 1 : 0));
        var revision = 1;
        if (withdrawal.Result.Status == ExpertWriteStatus.Saved)
        {
            Assert.Equal(ExpertWriteStatus.Saved, (await fixture.SubmitDirectAsync(await fixture.VersionAsync())).Status);
            revision = 2;
            Assert.Equal(ExpertReviewResult.Saved, await fixture.AdminDecisionAsync(id, await fixture.VersionAsync(),
                ExpertApplicationEventType.Approved, revision: revision));
        }
        version = await fixture.VersionAsync();
        var result = await Task.WhenAll(fixture.AdminDecisionAsync(id, version, ExpertApplicationEventType.Revoked, revision: revision),
            fixture.AdminDecisionAsync(id, version, ExpertApplicationEventType.Revoked, secondReviewer: true, revision: revision));
        Assert.Single(result, value => value == ExpertReviewResult.Saved);
        Assert.Single(result, value => value == ExpertReviewResult.Conflict);
        Assert.Equal(2, await fixture.AuditDecisionCountAsync());
        Assert.Equal(revision * 2, await fixture.WithdrawnDocumentsAsync());
        Assert.Equal(revision * 2, Directory.EnumerateFiles(fixture.Root).Count());
    }

    private static async Task Decide(HttpClient client, int id, string html, string decision, string? reason,
        bool revoke = false, bool confirm = true)
    {
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Field(html, "__RequestVerificationToken"),
            ["Decision"] = decision, ["Reason"] = reason ?? "", ["ConfirmRevocation"] = confirm.ToString(),
            ["RevisionNumber"] = Field(html, "RevisionNumber"), ["Version"] = Field(html, "Version"),
            ["ReviewedByUserId"] = Guid.Empty.ToString()
        };
        var verb = revoke ? "revoke" : "decision";
        var response = await client.PostAsync($"/Admin/expert-applications/{verb}?id={id}", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [SqlServerExpertFoundationFact]
    public async Task Expert_weekly_availability_persists_and_slots_exclude_existing_commitments()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true);
        using var expert = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        using var admin = fixture.AdminClient();
        using var visitor = fixture.Visitor();
        var sent = await Submit(expert, fixture.Skill, await expert.GetStringAsync("/apply-expert.html"));
        var application = int.Parse(sent.Headers.Location!.OriginalString.Split('/')[^1]);
        var adminReview = $"/Admin/admin-html/expert-application.html?id={application}";
        await Decide(admin, application, await admin.GetStringAsync(adminReview), "Approved", null);

        const string workspace = "/expert-workspace.html";
        const string save = "/expert-workspace/availability";
        var day = DateTime.UtcNow.Date.AddDays(1);
        var page = await expert.GetStringAsync(workspace);
        Assert.Contains("No available periods yet", page);

        Task<HttpResponseMessage> Save(HttpClient client, string html, string start, string end, int? id = null, string zone = "Asia/Amman")
        {
            var fields = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Field(html, "__RequestVerificationToken"),
                ["Version"] = client == expert ? Field(html, "Version") : "foreign",
                ["TimeZoneId"] = zone, ["Day"] = day.DayOfWeek.ToString(), ["Start"] = start, ["End"] = end
            };
            if (id.HasValue) fields["WindowId"] = id.Value.ToString();
            return client.PostAsync(save, new FormUrlEncodedContent(fields));
        }

        using var missingToken = await expert.PostAsync(save, new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        using var ineligible = await Save(learner, await learner.GetStringAsync(workspace), "12:00", "14:40");
        Assert.Equal(HttpStatusCode.Forbidden, ineligible.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync(save, new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Save(expert, page, "12:00", "14:40")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Save(expert, page, "13:00", "14:00")).StatusCode); // Stale token.
        var rows = await fixture.AvailabilityAsync();
        using var wrongZone = await Save(expert, await expert.GetStringAsync(workspace), "16:00", "17:00", zone: "UTC");
        Assert.Contains("Enter valid Jordan times", await wrongZone.Content.ReadAsStringAsync());
        Assert.Single(await fixture.AvailabilityAsync());
        var row = Assert.Single(rows);
        var edit = workspace + $"?availabilityId={row.Id}";
        Assert.Contains("12:00", await expert.GetStringAsync(workspace));
        Assert.Equal(HttpStatusCode.Forbidden, (await Save(learner, await learner.GetStringAsync(workspace), "12:00", "14:40", row.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await expert.GetAsync(workspace + "?availabilityId=2147483647")).StatusCode);

        page = await expert.GetStringAsync(workspace);
        var overlap = await Save(expert, page, "13:00", "14:00");
        Assert.Contains("Periods cannot overlap", await overlap.Content.ReadAsStringAsync());
        var reversed = await Save(expert, page, "12:30", "11:45");
        Assert.Contains("Periods cannot overlap", await reversed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await Save(expert, page, "14:40", "15:40")).StatusCode);

        await fixture.PrepareAvailabilitySlotsAsync(day);
        var slots = await fixture.AvailableSlotsAsync(new DateTimeOffset(day.AddHours(7).AddMinutes(40)));
        var slot = Assert.Single(slots);
        Assert.Equal(new DateTimeOffset(day.AddHours(9).AddMinutes(40)), slot.StartsAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(40), slot.EndsAtUtc - slot.StartsAtUtc);
        await fixture.ExtendAvailabilityAllocationAsync(day.AddDays(40));
        var horizonNow = new DateTimeOffset(day.AddHours(9));
        var expanded = await fixture.AvailableSlotsAsync(horizonNow);
        Assert.Contains(expanded, s => s.StartsAtUtc.Date == day.AddDays(28));
        Assert.All(expanded, s => Assert.InRange(s.StartsAtUtc, horizonNow.AddHours(2), horizonNow.AddDays(30)));
        Assert.DoesNotContain(expanded, s => s.StartsAtUtc.Date == day.AddDays(35));

        var editPage = await expert.GetStringAsync(edit);
        Assert.Contains("Edit period", editPage);
        Assert.Equal(HttpStatusCode.Redirect, (await Save(expert, editPage, "11:40", "14:40", row.Id, "Asia/Amman")).StatusCode);
        Assert.Contains("11:40", await expert.GetStringAsync(workspace));
        var schedule = await fixture.AvailabilityAsync();
        Assert.Equal(TimeOnly.Parse("11:40"), schedule.Single(w => w.Id == row.Id).StartsAt);
        Assert.All(schedule, w => Assert.Equal("Asia/Amman", w.TimeZoneId));
        var remove = await expert.PostAsync($"{save}/{row.Id}/remove", new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["__RequestVerificationToken"] = Field(editPage, "__RequestVerificationToken"),
            ["version"] = Field(await expert.GetStringAsync(workspace), "Version")
        }));
        Assert.Equal(HttpStatusCode.Redirect, remove.StatusCode);
        Assert.Single(await fixture.AvailabilityAsync());
        Assert.Equal(new[] { day.AddHours(10).AddMinutes(20), day.AddHours(11) }, await fixture.CommitmentTimesAsync());
    }


    [SqlServerExpertFoundationFact]
    public async Task Expert_booking_confirms_once_preserves_credit_and_is_visible_only_to_participants()
    {
        var clock = new ExpertSessionClock();
        await using var fixture = await Fixture.CreateAsync(ready: true, clock: clock);
        using var expert = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        using var admin = fixture.AdminClient();
        using var visitor = fixture.Visitor();
        var form = await expert.GetStringAsync("/apply-expert.html");
        var submitted = await Submit(expert, fixture.Skill, form);
        var applicationId = int.Parse(submitted.Headers.Location!.OriginalString.Split('/')[^1]);
        var review = $"/Admin/admin-html/expert-application.html?id={applicationId}";
        await Decide(admin, applicationId, await admin.GetStringAsync(review), "Approved", null);
        var profile = $"/expert-profile.html?expertId={fixture.OwnerId}&skillId={fixture.Skill}";
        var choose = $"/expert-booking.html?expertId={fixture.OwnerId}&skillId={fixture.Skill}";
        Assert.Contains("View Plus plans", await learner.GetStringAsync(profile));
        var upgrade = await learner.GetStringAsync(choose);
        Assert.Contains("Plus membership required", upgrade);
        Assert.DoesNotContain("Synthetic expert candidate", upgrade);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(choose)).StatusCode);
        var day = DateTime.UtcNow.Date.AddDays(1);
        using (var scope = fixture.Host.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ExpertBookingService>();
            var denied = await service.ConfirmAsync(fixture.Other, new ExpertBookingInput
            {
                ExpertId = fixture.OwnerId, SkillId = fixture.Skill, Start = new DateTimeOffset(day.AddHours(9)),
                ConfirmationKey = Guid.NewGuid(), AcceptPolicy = true
            }, default);
            Assert.Null(denied.Id);
        }
        await fixture.PrepareBookingTestAsync(day, jordanSchedule: true);
        Assert.Contains("View available times", await learner.GetStringAsync(profile));

        var start = new DateTimeOffset(day.AddHours(9));
        var alternative = start.AddMinutes(40);
        string At(DateTimeOffset when) => choose + "&start=" + Uri.EscapeDataString(when.ToString("O"));
        var checkout = await learner.GetStringAsync(At(start));
        Assert.Contains("Confirm your session", checkout);
        Assert.Contains("cannot cancel or reschedule", checkout);
        var token = Field(checkout, "__RequestVerificationToken");
        Task<HttpResponseMessage> Confirm(Guid key, DateTimeOffset when, bool accept = true) =>
            learner.PostAsync("/expert-booking/confirm", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["ExpertId"] = fixture.OwnerId.ToString(),
                ["SkillId"] = fixture.Skill.ToString(), ["Start"] = when.ToString("O"),
                ["ConfirmationKey"] = key.ToString(), ["AcceptPolicy"] = accept.ToString()
            }));
        static bool Confirmed(HttpResponseMessage response) =>
            response.Headers.Location?.OriginalString.StartsWith("/expert-booking/confirmed/", StringComparison.Ordinal) == true;

        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), day.AddHours(10).AddMinutes(20)))); // Peer conflict.
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), day.AddHours(11)))); // Expert conflict.
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), start.AddMinutes(1))));
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), day.AddHours(11).AddMinutes(40)))); // Ends beyond allocation.
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), start.AddDays(35))));
        var bookingTime = clock.Now;
        clock.Now = start.AddHours(-2).AddTicks(1);
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), start))); // Below minimum notice.
        clock.Now = bookingTime;
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), start, accept: false)));
        fixture.Failure.FailEarning = true;
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), start)));
        await fixture.AssertBookingEffectsAsync(expected: false);

        var keys = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var times = new[] { start, alternative };
        var responses = await Task.WhenAll(Confirm(keys[0], times[0]), Confirm(keys[1], times[1]));
        var winner = Assert.Single(responses, Confirmed);
        var index = Array.IndexOf(responses, winner);
        var receipt = winner.Headers.Location!.OriginalString;
        Assert.Equal(receipt, (await Confirm(keys[index], times[index])).Headers.Location?.OriginalString);
        Assert.False(Confirmed(await Confirm(keys[index], times[1 - index])));
        Assert.False(Confirmed(await Confirm(Guid.NewGuid(), times[1 - index])));
        var saved = await fixture.AssertBookingEffectsAsync(expected: true);
        Assert.Contains("Expert booking confirmed", await learner.GetStringAsync(receipt));
        Assert.Equal(HttpStatusCode.NotFound, (await expert.GetAsync(receipt)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(receipt)).StatusCode);

        var sessions = await learner.GetStringAsync("/sessions.html");
        Assert.Contains("Expert Sessions", sessions);
        Assert.Contains("Expert Sessions", await expert.GetStringAsync("/sessions.html"));
        Assert.Contains("Confirmed", sessions);
        Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync($"/session-details.html?id={saved.Session}")).StatusCode);
        var meeting = $"/meetings/{saved.Session}";
        Assert.Contains("Video access opens", await learner.GetStringAsync(meeting));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(meeting)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(meeting)).StatusCode);
        var peerChange = await learner.PostAsync("/sessions/change", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["requestId"] = saved.Request.ToString(),
            ["sessionId"] = saved.Session.ToString(), ["action"] = "cancel"
        }));
        Assert.Equal(HttpStatusCode.NotFound, peerChange.StatusCode);
        await fixture.EndBookingEligibilityAsync();
        var expertToken = Field(form, "__RequestVerificationToken");
        var reviewAction = receipt.Replace("/confirmed/", "/") + "/review";
        var chat = $"/chat/{saved.Request}/messages";
        using var outsider = fixture.Client(await fixture.CreateChatOutsiderAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(chat)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(chat)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(chat)).StatusCode);
        Assert.Contains($"requestId={saved.Request}", sessions);
        Assert.Contains("Expert Sessions", await expert.GetStringAsync($"/chat.html?requestId={saved.Request}"));
        Assert.Equal("0", await expert.GetStringAsync("/chat/unread"));

        Task<HttpResponseMessage> SendChat(HttpClient client, string csrf, string body) =>
            client.PostAsync(chat, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrf, ["body"] = body
            }));
        var message = await SendChat(learner, token, "Question before the expert session");
        Assert.Equal(HttpStatusCode.OK, message.StatusCode);
        var messageId = (await message.Content.ReadFromJsonAsync<ChatMessage>())!.Id;
        Assert.Equal("1", await expert.GetStringAsync("/chat/unread"));
        Assert.Equal("0", await outsider.GetStringAsync("/chat/unread"));
        Assert.Contains("Question before the expert session", await expert.GetStringAsync(chat));
        Assert.Equal(HttpStatusCode.NoContent, (await expert.PostAsync($"/chat/{saved.Request}/read",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = expertToken, ["ids"] = messageId.ToString()
            }))).StatusCode);
        Assert.Equal("0", await expert.GetStringAsync("/chat/unread"));
        Task<HttpResponseMessage> Post(HttpClient client, string url, string csrf, string? kind = null) =>
            client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrf, ["kind"] = kind ?? "", ["rating"] = "5"
            }));

        Assert.Equal("/sessions.html#expert-sessions", (await Post(expert, meeting, expertToken)).Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(expert, reviewAction, expertToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(learner, reviewAction, token)).StatusCode);
        Assert.Contains("Review is available after the session completes", await learner.GetStringAsync("/sessions.html"));
        clock.Now = times[index].AddMinutes(-10);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(learner, meeting + "/attendance", token, "joined")).StatusCode);
        Assert.Contains("Start Session", await expert.GetStringAsync("/sessions.html"));
        Assert.Contains("Waiting for the expert", await learner.GetStringAsync("/sessions.html"));
        Assert.Equal("/sessions.html#expert-sessions", (await Post(learner, meeting, token)).Headers.Location?.OriginalString);
        Assert.Equal(meeting, (await Post(expert, meeting, expertToken)).Headers.Location?.OriginalString);
        Assert.DoesNotContain("data-room=", await learner.GetStringAsync(meeting));
        Assert.Equal(meeting, (await Post(learner, meeting, token)).Headers.Location?.OriginalString);
        Assert.Contains("data-room=", await expert.GetStringAsync(meeting));
        Assert.Contains("data-room=", await learner.GetStringAsync(meeting));
        Assert.Equal(HttpStatusCode.NoContent, (await Post(expert, meeting + "/attendance", expertToken, "joined")).StatusCode);
        foreach (var kind in new[] { "joined", "joined", "left" })
            Assert.Equal(HttpStatusCode.NoContent, (await Post(learner, meeting + "/attendance", token, kind)).StatusCode);

        using var finalScope = fixture.Host.Services.CreateScope();
        var completion = finalScope.ServiceProvider.GetRequiredService<PeerSessionService>();
        Assert.False(await completion.CompleteDueSessionAsync(saved.Request, saved.Session, default, expert: true));
        clock.Now = times[index].AddMinutes(40);
        Assert.DoesNotContain("data-room=", await learner.GetStringAsync(meeting));
        var db = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        using (var worker = new SessionCompletionWorker(fixture.Host.Services.GetRequiredService<IServiceScopeFactory>(),
            clock, Options.Create(new SessionCompletionOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionCompletionWorker>.Instance))
        {
            await worker.StartAsync(default);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!await db.LearningSessions.AnyAsync(s => s.Id == saved.Session && s.Status == SessionStatus.Completed, timeout.Token))
                    await Task.Delay(25, timeout.Token);
            }
            finally
            {
                await worker.StopAsync(default);
            }
        }
        Assert.False(await completion.CompleteDueSessionAsync(saved.Request, saved.Session, default, expert: true));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(expert, meeting + "/attendance", expertToken, "joined")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(expert, meeting + "/attendance", expertToken, "left")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(learner, reviewAction, token)).StatusCode);
        Assert.Contains("Review submitted", await learner.GetStringAsync("/sessions.html"));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(learner, reviewAction, token)).StatusCode);
        Assert.Contains("A review has already been submitted", await learner.GetStringAsync("/sessions.html"));

        var indicators = await db.Set<ExpertAttendanceIndicator>().AsNoTracking()
            .Where(a => a.Booking.Session.Id == saved.Session).ToListAsync();
        Assert.Equal(2, indicators.Count(a => a.Source == ExpertAttendanceSource.Server && a.Kind == ExpertAttendanceKind.Access));
        Assert.Equal(2, indicators.Count(a => a.Source == ExpertAttendanceSource.Client && a.ParticipantId == fixture.Other));
        Assert.Equal(6, indicators.Count);
        var completed = await db.LearningSessions.AsNoTracking().SingleAsync(s => s.Id == saved.Session);
        Assert.Equal(clock.Now, completed.CompletedAtUtc);
        Assert.Null(completed.TeacherCompletedAtUtc);
        Assert.Null(completed.LearnerCompletedAtUtc);
        Assert.Equal(ExpertEarningState.Pending, await db.Set<ExpertEarning>()
            .Where(e => e.Booking.LearningSessionId == saved.Session).Select(e => e.State).SingleAsync());
        Assert.Equal(1, await db.Reviews.CountAsync(r => r.LearningSessionId == saved.Session));
        clock.Now = times[index].AddMinutes(40).AddHours(24).AddTicks(-1);
        Assert.Equal(HttpStatusCode.OK, (await SendChat(expert, expertToken, "Follow-up before the cutoff")).StatusCode);
        clock.Now = clock.Now.AddTicks(1);
        Assert.Equal(HttpStatusCode.Conflict, (await SendChat(expert, expertToken, "Too late")).StatusCode);
        var archived = await learner.GetStringAsync(chat);
        Assert.Contains("\"archived\":true", archived);
        Assert.Contains("Follow-up before the cutoff", archived);
        await fixture.SuspendOwnerAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await expert.GetAsync(chat)).StatusCode);
    }

    [SqlServerExpertFoundationFact]
    public async Task Expert_settlement_enforces_window_and_resolves_disputes_atomically()
    {
        var clock = new ExpertSessionClock();
        await using var fixture = await Fixture.CreateAsync(ready: true, clock: clock);
        using var expert = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        using var admin = fixture.AdminClient();
        var submitted = await Submit(expert, fixture.Skill, await expert.GetStringAsync("/apply-expert.html"));
        var applicationId = int.Parse(submitted.Headers.Location!.OriginalString.Split('/')[^1]);
        await Decide(admin, applicationId, await admin.GetStringAsync($"/Admin/admin-html/expert-application.html?id={applicationId}"),
            "Approved", null);

        var day = clock.Now.UtcDateTime.Date.AddDays(1);
        await fixture.PrepareBookingTestAsync(day);
        await fixture.ExtendAvailabilityAllocationAsync(day.AddDays(5));
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Set<ExpertCreditAllocation>().Where(c => c.Subscription.UserId == fixture.Other)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Remaining, 4));
        await db.Set<ExpertAvailability>().Where(w => w.ExpertId == fixture.OwnerId)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.EndsAt, new TimeOnly(13, 0)));
        db.Set<ExpertAvailability>().Add(new ExpertAvailability { ExpertId = fixture.OwnerId,
            DayOfWeek = day.AddDays(1).DayOfWeek, TimeZoneId = "UTC", StartsAt = new(9, 0), EndsAt = new(10, 0) });
        await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<ExpertBookingService>();
        var bookings = new List<ExpertBooking>();
        foreach (var start in new[] { day.AddHours(9), day.AddHours(9).AddMinutes(40), day.AddHours(11).AddMinutes(40), day.AddDays(1).AddHours(9) })
        {
            var result = await service.ConfirmAsync(fixture.Other, new ExpertBookingInput { ExpertId = fixture.OwnerId,
                SkillId = fixture.Skill, Start = start, ConfirmationKey = Guid.NewGuid(), AcceptPolicy = true }, default);
            Assert.True(result.Id.HasValue, result.Error);
            bookings.Add(await db.Set<ExpertBooking>().AsNoTracking().Include(b => b.Session).SingleAsync(b => b.Id == result.Id));
        }
        var (earned, disputed, insufficient, cancelled) = (bookings[0], bookings[1], bookings[2], bookings[3]);
        var settlement = scope.ServiceProvider.GetRequiredService<ExpertSettlementService>();
        var adminPage = "/Admin/admin-html/expert-settlement.html";
        Assert.Equal(HttpStatusCode.Forbidden, (await learner.GetAsync(adminPage)).StatusCode);
        Assert.Contains("Expert settlement", await admin.GetStringAsync(adminPage));
        var adminToken = Field(await admin.GetStringAsync(adminPage + "?bookingId=" + cancelled.Id), "__RequestVerificationToken");
        var learnerToken = Field(await learner.GetStringAsync("/sessions.html"), "__RequestVerificationToken");
        Task<HttpResponseMessage> AdminDecision(long id, string decision, string reason = "Synthetic review decision") => admin.PostAsync($"/Admin/expert-settlement/{id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = adminToken,
                ["decision"] = decision, ["reason"] = reason }));
        Task<HttpResponseMessage> Dispute(long id) => learner.PostAsync($"/expert-booking/{id}/dispute",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = learnerToken, ["reason"] = "Expert was absent" }));

        var cancelledChat = $"/chat/{cancelled.Session.LearningRequestId}/messages";
        var chatForm = new Dictionary<string, string> { ["__RequestVerificationToken"] = learnerToken, ["body"] = "Before cancellation" };
        Assert.Equal(HttpStatusCode.OK, (await learner.PostAsync(cancelledChat, new FormUrlEncodedContent(chatForm))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(cancelled.Id, "cancel", " ")).StatusCode);
        Assert.Equal(SessionStatus.Scheduled, await db.LearningSessions.Where(s => s.Id == cancelled.LearningSessionId).Select(s => s.Status).SingleAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(cancelled.Id, "cancel")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await learner.PostAsync(cancelledChat, new FormUrlEncodedContent(chatForm))).StatusCode);
        var cancelledHistory = await learner.GetStringAsync(cancelledChat);
        Assert.Contains("\"archived\":true", cancelledHistory);
        Assert.Contains("Before cancellation", cancelledHistory);
        Assert.Equal(SessionStatus.Cancelled, await db.LearningSessions.Where(s => s.Id == cancelled.LearningSessionId).Select(s => s.Status).SingleAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await Dispute(disputed.Id)).StatusCode);
        Assert.Contains("within 24 hours after the scheduled end", await learner.GetStringAsync("/sessions.html"));
        void Signal(ExpertBooking b, ExpertAttendanceKind kind, ExpertAttendanceSource source, int minute) =>
            db.Add(new ExpertAttendanceIndicator { ExpertBookingId = b.Id, ParticipantId = fixture.OwnerId, Kind = kind,
                Source = source, ReceivedAtUtc = b.Session.StartsAt.AddMinutes(minute) });
        foreach (var b in new[] { earned, disputed })
        {
            Signal(b, ExpertAttendanceKind.Access, ExpertAttendanceSource.Server, -4);
            Signal(b, ExpertAttendanceKind.Joined, ExpertAttendanceSource.Client, 1);
            Signal(b, ExpertAttendanceKind.Left, ExpertAttendanceSource.Client, 10);
        }
        Signal(insufficient, ExpertAttendanceKind.Joined, ExpertAttendanceSource.Client, 1);
        Signal(insufficient, ExpertAttendanceKind.Left, ExpertAttendanceSource.Client, 20);
        await db.SaveChangesAsync();
        clock.Now = insufficient.Session.StartsAt.AddMinutes(40);
        var complete = scope.ServiceProvider.GetRequiredService<PeerSessionService>();
        foreach (var b in new[] { earned, disputed, insufficient })
            Assert.True(await complete.CompleteDueSessionAsync(b.Session.LearningRequestId, b.LearningSessionId, default, expert: true));
        Assert.Equal(HttpStatusCode.Redirect, (await Dispute(disputed.Id)).StatusCode);
        Assert.Contains("Dispute under review", await learner.GetStringAsync("/sessions.html"));
        Assert.Equal(HttpStatusCode.Redirect, (await Dispute(disputed.Id)).StatusCode);
        Assert.Contains("already exists", await learner.GetStringAsync("/sessions.html"));
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(disputed.Id, "absent")).StatusCode);
        Assert.Contains("after the session and its 24-hour dispute window end", await admin.GetStringAsync(adminPage + "?bookingId=" + disputed.Id));

        clock.Now = earned.Session.StartsAt.AddMinutes(40).AddHours(24).AddTicks(-1);
        Assert.False(await settlement.TryAutoSettleAsync(earned.Id, default));
        clock.Now = earned.Session.StartsAt.AddMinutes(40).AddHours(24);
        async Task<bool> Settle()
        {
            using var request = fixture.Host.Services.CreateScope();
            return await request.ServiceProvider.GetRequiredService<ExpertSettlementService>().TryAutoSettleAsync(earned.Id, default);
        }
        Assert.Single(await Task.WhenAll(Settle(), Settle()), saved => saved);
        clock.Now = cancelled.Session.StartsAt.AddMinutes(40).AddHours(24);
        Assert.False(await settlement.TryAutoSettleAsync(disputed.Id, default));
        Assert.False(await settlement.TryAutoSettleAsync(insufficient.Id, default));
        Signal(insufficient, ExpertAttendanceKind.Access, ExpertAttendanceSource.Server, 5);
        await db.SaveChangesAsync();
        Assert.False(await settlement.TryAutoSettleAsync(insufficient.Id, default));
        Assert.Equal(HttpStatusCode.Redirect, (await Dispute(insufficient.Id)).StatusCode);
        Assert.Contains("within 24 hours after the scheduled end", await learner.GetStringAsync("/sessions.html"));
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(disputed.Id, "absent")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(disputed.Id, "absent")).StatusCode);
        var originalAllocationEnd = await db.Set<ExpertCreditAllocation>().Where(c => c.Subscription.UserId == fixture.Other)
            .Select(c => c.EndsAtUtc).SingleAsync();
        clock.Now = new DateTimeOffset(originalAllocationEnd, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(cancelled.Id, "absent")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(cancelled.Id, "absent")).StatusCode);

        var states = await db.Set<ExpertEarning>().AsNoTracking().Where(e => e.Booking.LearnerId == fixture.Other)
            .ToDictionaryAsync(e => e.ExpertBookingId, e => e.State);
        Assert.Equal(ExpertEarningState.Earned, states[earned.Id]);
        Assert.Equal(ExpertEarningState.Pending, states[insufficient.Id]);
        Assert.Equal(ExpertEarningState.Voided, states[disputed.Id]);
        Assert.Equal(ExpertEarningState.Voided, states[cancelled.Id]);
        Assert.Equal(1, await db.Set<ExpertCreditMovement>().CountAsync(m =>
            m.ExpertBookingId == disputed.Id && m.Kind == ExpertCreditMovementKind.Restoration));
        Assert.False(await db.Set<ExpertCreditMovement>().AnyAsync(m =>
            m.ExpertBookingId == cancelled.Id && m.Kind == ExpertCreditMovementKind.Restoration));
        Assert.Equal(1, await db.Set<ExpertCreditAllocation>().Where(c => c.Subscription.UserId == fixture.Other)
            .Select(c => c.Remaining).SingleAsync());
        var workspace = await expert.GetStringAsync("/expert-workspace.html");
        Assert.Contains("Simulated expert earnings", workspace);
        Assert.Contains("USD 2.50", workspace);
        Assert.Equal(HttpStatusCode.Redirect, (await AdminDecision(insufficient.Id, "earn")).StatusCode);
        Assert.Equal(ExpertEarningState.Earned, await db.Set<ExpertEarning>().Where(e => e.ExpertBookingId == insufficient.Id)
            .Select(e => e.State).SingleAsync());
        Assert.Contains("USD 5.00", await expert.GetStringAsync("/expert-workspace.html"));
    }

    [Fact]
    public void Defense_demo_rejects_activation_outside_development()
    {
        Assert.False(DefenseDemoMode.FromConfiguration(false, false).Enabled);
        Assert.Throws<InvalidOperationException>(() => DefenseDemoMode.FromConfiguration(true, false));
    }

    [SqlServerExpertFoundationFact]
    public async Task Defense_demo_uses_dedicated_database_and_runs_payment_booking_meeting_review_and_settlement()
    {
        var clock = new ExpertSessionClock { Now = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(12)) };
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: true, clock: clock, defenseDemo: true);
        using var expert = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        using var admin = fixture.AdminClient();
        Assert.Contains("Graduation defense demo", await learner.GetStringAsync("/pricing.html"));
        var submitted = await Submit(expert, fixture.Skill, await expert.GetStringAsync("/apply-expert.html"));
        var appId = int.Parse(submitted.Headers.Location!.OriginalString.Split('/')[^1]);
        await Decide(admin, appId, await admin.GetStringAsync($"/Admin/admin-html/expert-application.html?id={appId}"), "Approved", null);

        using var scope = fixture.Host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(DefenseDemoMode.DatabaseName, db.Database.GetDbConnection().Database);
        db.Set<ExpertAvailability>().Add(new ExpertAvailability { ExpertId = fixture.OwnerId, DayOfWeek = clock.Now.DayOfWeek,
            StartsAt = new(11, 0), EndsAt = new(14, 0), TimeZoneId = "UTC" });
        await db.SaveChangesAsync();

        async Task<HttpResponseMessage> Post(HttpClient client, string path, string token, params (string Key, string Value)[] values)
        {
            var fields = values.ToDictionary(x => x.Key, x => x.Value);
            fields.Add("__RequestVerificationToken", token);
            return await client.PostAsync(path, new FormUrlEncodedContent(fields));
        }

        var choose = $"/expert-booking.html?expertId={fixture.OwnerId}&skillId={fixture.Skill}";
        var beforePlus = await learner.GetStringAsync(choose);
        Assert.Contains("Plus membership required", beforePlus);
        Assert.DoesNotContain("Book now · Demo only", beforePlus);
        var checkout = await learner.GetStringAsync("/subscription-checkout.html?period=Monthly");
        Assert.Contains("Graduation defense demo", checkout);
        var learnerToken = Field(checkout, "__RequestVerificationToken");
        var quote = await Post(learner, "/subscription-checkout/quote", learnerToken, ("period", "Monthly"));
        Assert.Equal(HttpStatusCode.Redirect, quote.StatusCode);
        var payment = await learner.GetStringAsync(quote.Headers.Location!.OriginalString);
        var paid = await Post(learner, "/subscription-payment/process", learnerToken,
            ("reference", Field(payment, "reference")), ("outcome", "Success"));
        Assert.Equal(HttpStatusCode.Redirect, paid.StatusCode);
        var profile = await learner.GetStringAsync($"/expert-profile.html?expertId={fixture.OwnerId}&skillId={fixture.Skill}");
        Assert.Contains("Verified expert", profile);
        var book = await learner.GetStringAsync(choose);
        Assert.Contains("Book now · Demo only", book);
        var key = Field(book, "ConfirmationKey");
        Task<HttpResponseMessage> Confirm(string keyValue, bool demo) => Post(learner, "/expert-booking/confirm", learnerToken,
            ("ExpertId", fixture.OwnerId.ToString()), ("SkillId", fixture.Skill.ToString()),
            ("ConfirmationKey", keyValue), ("AcceptPolicy", "true"), ("DemoImmediate", demo.ToString()),
            ("Start", clock.Now.ToString("O")));
        Assert.DoesNotContain("/confirmed/", (await Confirm(Guid.NewGuid().ToString(), false)).Headers.Location!.OriginalString);
        var confirmed = await Confirm(key, true);
        var receipt = confirmed.Headers.Location!.OriginalString;
        Assert.Contains("/confirmed/", receipt);
        Assert.Equal(receipt, (await Confirm(key, true)).Headers.Location!.OriginalString);
        Assert.DoesNotContain("/confirmed/", (await Confirm(Guid.NewGuid().ToString(), true)).Headers.Location!.OriginalString);
        var booking = await db.Set<ExpertBooking>().AsNoTracking().Include(b => b.Session)
            .SingleAsync(b => b.LearnerId == fixture.Other);
        Assert.Equal(clock.Now, booking.Session.StartsAt);
        Assert.Equal(40, booking.Session.DurationMinutes);
        Assert.Equal(DefenseDemoMode.BookingPolicy, booking.PolicyVersion);
        Assert.Equal(3, await db.Set<ExpertCreditAllocation>().Where(c => c.Subscription.UserId == fixture.Other)
            .Select(c => c.Remaining).SingleAsync());

        var meeting = $"/meetings/{booking.LearningSessionId}";
        var advance = $"/expert-booking/{booking.Id}/demo-advance";
        var demoChat = $"/chat/{booking.Session.LearningRequestId}/messages";
        Assert.Equal(HttpStatusCode.OK, (await Post(learner, demoChat, learnerToken, ("body", "Defense demo question"))).StatusCode);
        Assert.Contains("Defense demo question", await expert.GetStringAsync(demoChat));
        var expertToken = Field(await expert.GetStringAsync("/sessions.html"), "__RequestVerificationToken");
        Assert.Contains("Start Session", await expert.GetStringAsync("/sessions.html"));
        Assert.Equal(HttpStatusCode.NotFound, (await Post(learner, advance, learnerToken, ("step", "end"))).StatusCode);
        Assert.Equal(meeting, (await Post(expert, meeting, expertToken)).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(expert, advance, expertToken, ("step", "end"))).StatusCode);
        Assert.Contains("have the learner join", await expert.GetStringAsync("/sessions.html"));
        Assert.Contains("Join Session", await learner.GetStringAsync("/sessions.html"));
        Assert.Equal(meeting, (await Post(learner, meeting, learnerToken)).Headers.Location!.OriginalString);
        Assert.Contains("data-room=", await learner.GetStringAsync(meeting));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(expert, advance, expertToken, ("step", "end"))).StatusCode);
        Assert.Contains("Demo ended early", await learner.GetStringAsync("/sessions.html"));
        Assert.DoesNotContain("data-room=", await learner.GetStringAsync(meeting));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(learner, $"/expert-booking/{booking.Id}/review", learnerToken, ("rating", "5"))).StatusCode);
        Assert.Contains("Review submitted", await learner.GetStringAsync("/sessions.html"));

        Assert.Equal(HttpStatusCode.Redirect, (await Post(expert, advance, expertToken, ("step", "settle"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(expert, advance, expertToken, ("step", "settle"))).StatusCode);
        var earning = await db.Set<ExpertEarning>().AsNoTracking().SingleAsync(e => e.ExpertBookingId == booking.Id);
        Assert.Equal(ExpertEarningState.Earned, earning.State);
        Assert.Equal(2.50m, earning.Amount);
        Assert.Equal(clock.Now, earning.SettledAtUtc);
        Assert.False(await db.Set<ExpertAttendanceIndicator>().AnyAsync(a => a.ExpertBookingId == booking.Id && a.Source != ExpertAttendanceSource.Server));
        Assert.Contains("Defense demo", await expert.GetStringAsync("/expert-workspace.html"));

        await using var normalDb = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Connection).Options);
        var bypass = new DefenseDemoSessionService(normalDb, DefenseDemoMode.FromConfiguration(true, true),
            new PeerSessionService(normalDb, clock), clock);
        Assert.Null(await bypass.AdvanceAsync(booking.Id, fixture.OwnerId, false, default));
    }


    [SqlServerExpertFoundationFact]
    public async Task Phase13D_one_peer_relationship_connects_discovery_chat_pdf_meeting_and_review()
    {
        var clock = new ExpertSessionClock { Now = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(9)) };
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: true, clock: clock, chatPdf: true);
        using var teacher = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        var thirdParty = await fixture.CreateChatOutsiderAsync();
        using var outsider = fixture.Client(thirdParty);
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var requests = scope.ServiceProvider.GetRequiredService<PeerRequestService>();
        var skill = await db.Skills.AsNoTracking().SingleAsync(s => s.Id == fixture.Skill);
        var discovery = await scope.ServiceProvider.GetRequiredService<SkillDiscoveryService>()
            .DiscoverAsync(skill.Slug, fixture.Other, new());
        Assert.Contains(discovery!.Partners, p => p.UserId == fixture.OwnerId);

        var input = new PeerRequestInput { TeacherId = fixture.OwnerId, SkillId = skill.Id, Message = "Synthetic peer lesson request" };
        var created = await requests.CreateAsync(fixture.Other, input, default);
        Assert.Null(created.Error);
        var requestId = Assert.IsType<long>(created.Id);
        Assert.NotNull((await requests.CreateAsync(fixture.Other, input, default)).Error);
        var request = Assert.IsType<LearningRequest>(await requests.FindAsync(requestId, default));
        Assert.NotNull(await requests.TransitionAsync(request, thirdParty, RequestStatus.Accepted, default));
        Assert.Null(await requests.TransitionAsync(request, fixture.OwnerId, RequestStatus.Accepted, default));

        async Task<string?> Act(Guid actor, string action, long? sessionId = null, SessionScheduleInput? values = null)
        {
            using var operation = fixture.Host.Services.CreateScope();
            return await operation.ServiceProvider.GetRequiredService<PeerSessionService>()
                .ChangeAsync(requestId, sessionId, null, actor, action, values ?? new(), default);
        }
        async Task<HttpResponseMessage> Upload(string csrf, byte[] bytes)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(csrf), "__RequestVerificationToken");
            form.Add(new ByteArrayContent(bytes), "attachment", "peer-lesson.pdf");
            return await learner.PostAsync($"/chat/{requestId}/messages", form);
        }
        async Task<HttpResponseMessage> SendText(HttpClient client, string csrf, string body) =>
            await client.PostAsync($"/chat/{requestId}/messages", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["__RequestVerificationToken"] = csrf, ["body"] = body }));

        var starts = clock.Now.AddMinutes(30);
        var schedule = new SessionScheduleInput
        {
            Title = "Synthetic peer lesson", Objectives = "Practice an example", Notes = "Bring a short example", LocalStart = JordanTime.Local(starts).ToString("yyyy-MM-ddTHH:mm"),
            DurationMinutes = 30
        };
        Assert.Null(await Act(fixture.Other, "request"));
        Assert.Null(await Act(fixture.OwnerId, "schedule", values: schedule));
        Assert.Contains("overlaps", await Act(fixture.OwnerId, "schedule", values: schedule));
        var session = await db.LearningSessions.AsNoTracking().SingleAsync(s => s.LearningRequestId == requestId);
        Assert.Equal(starts, session.StartsAt);
        Assert.Equal(TimeSpan.Zero, session.StartsAt.Offset);

        var meeting = $"/meetings/{session.Id}";
        var chat = $"/chat/{requestId}/messages";
        var details = $"/session-details.html?id={session.Id}";
        using (var denied = await outsider.GetAsync($"/request-sent.html?id={requestId}"))
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        foreach (var url in new[] { details, meeting, chat })
        {
            using var denied = await outsider.GetAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        }
        var learnerToken = Field(await learner.GetStringAsync($"/chat.html?requestId={requestId}"), "__RequestVerificationToken");
        var teacherToken = Field(await teacher.GetStringAsync($"/chat.html?requestId={requestId}"), "__RequestVerificationToken");
        using (var sent = await SendText(learner, learnerToken, "Lesson agenda"))
            Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Contains("Lesson agenda", await teacher.GetStringAsync(chat));
        using (var reply = await SendText(teacher, teacherToken, "Ready for the lesson"))
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Contains("Ready for the lesson", await learner.GetStringAsync(chat));

        var pdf = Pdf();
        using var uploaded = await Upload(learnerToken, pdf);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var message = Assert.IsType<ChatMessage>(await uploaded.Content.ReadFromJsonAsync<ChatMessage>());
        var file = await db.Set<ChatAttachment>().AsNoTracking().SingleAsync(a => a.MessageId == message.Id);
        try
        {
            Assert.Equal(fixture.Other, await db.Messages.Where(m => m.Id == message.Id).Select(m => m.SenderId).SingleAsync());
            var download = message.Pdf!.DownloadUrl;
            using (var denied = await outsider.GetAsync(download))
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            using (var received = await teacher.GetAsync(download))
            {
                Assert.Equal("attachment", received.Content.Headers.ContentDisposition?.DispositionType);
                Assert.Equal(pdf, await received.Content.ReadAsByteArrayAsync());
            }
            Assert.DoesNotContain("data-room=", await learner.GetStringAsync(meeting));
            clock.Now = starts;
            foreach (var (client, token) in new[] { (teacher, teacherToken), (learner, learnerToken) })
            {
                using var opened = await client.PostAsync(meeting, new FormUrlEncodedContent(new Dictionary<string, string>
                    { ["__RequestVerificationToken"] = token }));
                Assert.Equal(meeting, opened.Headers.Location?.OriginalString);
            }
            var room = Assert.IsType<string>(await db.LearningSessions.Where(s => s.Id == session.Id)
                .Select(s => s.MeetingProviderId).SingleAsync());
            Assert.Matches("^skillswap-jitsi-[0-9a-f]{32}$", room);
            Assert.Contains($"data-room=\"{room}\"", await teacher.GetStringAsync(meeting));
            Assert.Contains($"data-room=\"{room}\"", await learner.GetStringAsync(meeting));
            Assert.NotNull(await Act(fixture.Other, "review", session.Id, new() { Rating = 5 }));
            clock.Now = starts.AddMinutes(30);
            using (var operation = fixture.Host.Services.CreateScope())
                Assert.True(await operation.ServiceProvider.GetRequiredService<PeerSessionService>()
                    .CompleteDueSessionAsync(requestId, session.Id, default));
            var completed = await db.LearningSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Completed, completed.Status);
            Assert.Equal(clock.Now, completed.CompletedAtUtc);
            Assert.Null(completed.TeacherCompletedAtUtc);
            Assert.Null(completed.LearnerCompletedAtUtc);
            Assert.DoesNotContain("data-room=", await learner.GetStringAsync(meeting));
            Assert.NotNull(await Act(fixture.OwnerId, "review", session.Id, new() { Rating = 5 }));
            Assert.Null(await Act(fixture.Other, "review", session.Id, new() { Rating = 5 }));
            Assert.NotNull(await Act(fixture.Other, "review", session.Id, new() { Rating = 5 }));
            Assert.Equal(1, await db.Reviews.CountAsync(r => r.LearningSessionId == session.Id));
            Assert.Null(await Act(fixture.Other, "end"));
            using (var rejected = await SendText(learner, learnerToken, "Must not be sent"))
                Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            using (var rejected = await Upload(learnerToken, pdf))
                Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            Assert.Contains("Lesson agenda", await teacher.GetStringAsync(chat));
            using var history = await teacher.GetAsync(download);
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        }
        finally
        {
            Assert.True(scope.ServiceProvider.GetRequiredService<ChatPdfStorage>().TryDelete(file.StorageKey));
        }
    }

    [SqlServerExpertFoundationFact]
    public async Task Private_chat_pdfs_enforce_scope_upload_limits_retention_and_rollback()
    {
        var clock = new ExpertSessionClock { Now = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(10)) };
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: true, clock: clock, chatPdf: true);
        using var expert = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        using var admin = fixture.AdminClient();
        using var visitor = fixture.Visitor();
        using var outsider = fixture.Client(await fixture.CreateChatOutsiderAsync());
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var first = new LearningRequest { LearnerId = fixture.Other, TeacherId = fixture.OwnerId,
            SkillId = fixture.Skill, Status = RequestStatus.Accepted, CreatedAtUtc = clock.Now.UtcDateTime };
        var second = new LearningRequest { LearnerId = fixture.Other, TeacherId = fixture.OwnerId,
            SkillId = fixture.SecondSkill, Status = RequestStatus.Accepted, CreatedAtUtc = clock.Now.UtcDateTime };
        db.AddRange(first, second);
        await db.SaveChangesAsync();
        var chat = $"/chat/{first.Id}/messages";
        var html = await learner.GetStringAsync($"/chat.html?requestId={first.Id}");
        Assert.Contains("Not malware scanned", html);
        var token = Field(html, "__RequestVerificationToken");
        var expertToken = Field(await expert.GetStringAsync($"/chat.html?requestId={first.Id}"), "__RequestVerificationToken");
        var pdf = Pdf();

        async Task<HttpResponseMessage> Upload(HttpClient client, string url, string csrf, byte[] bytes,
            string filename = "lesson.pdf", string caption = "", bool extra = false)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(csrf), "__RequestVerificationToken");
            form.Add(new StringContent(caption), "body");
            form.Add(new ByteArrayContent(bytes), "attachment", filename);
            if (extra) form.Add(new ByteArrayContent(bytes), "attachment", "second.pdf");
            return await client.PostAsync(url, form);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(learner, chat, token, pdf, "lesson.txt")).StatusCode);
        var oversized = await Upload(learner, chat, token, new byte[ChatPdfStorage.MaxFileBytes + 1]);
        Assert.Contains(oversized.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(learner, chat, token, "not a PDF"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(learner, chat, token, "%PDF-1.7\n%%EOF"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(learner, chat, token, Pdf(active: true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(learner, chat, token, pdf, extra: true)).StatusCode);
        var tooLarge = await Upload(learner, chat, token, new byte[ChatPdfStorage.MaxFileBytes + 1]);
        Assert.Contains(tooLarge.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
        learner.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.1");
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(learner, chat, token, pdf)).StatusCode);
        learner.DefaultRequestHeaders.Remove("X-Forwarded-For");
        Assert.False(await db.Messages.AnyAsync(m => m.LearningRequestId == first.Id));

        var firstUpload = await Upload(learner, chat, token, pdf);
        Assert.Equal(HttpStatusCode.OK, firstUpload.StatusCode);
        var entry = (await firstUpload.Content.ReadFromJsonAsync<ChatMessage>())!;
        Assert.Equal("", entry.Body);
        Assert.Equal("lesson.pdf", entry.Pdf!.Name);
        var downloadUrl = entry.Pdf.DownloadUrl;
        var attachment = await db.Set<ChatAttachment>().AsNoTracking().SingleAsync(a => a.MessageId == entry.Id);
        var identity = $"False|LOCALHOST|{db.Database.GetDbConnection().Database.ToUpperInvariant()}";
        var suffix = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)))[..24];
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkillSwap-ChatPdf-" + suffix);
        var storedPath = Path.Combine(folder, attachment.StorageKey + ".pdf");
        var orphanPath = Path.Combine(folder, new string('F', 64) + ".pdf");
        try
        {
            Assert.Equal("1", await expert.GetStringAsync("/chat/unread"));
            Assert.Contains("lesson.pdf", await expert.GetStringAsync(chat));
            var download = await expert.GetAsync(downloadUrl);
            Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
            Assert.Equal("application/pdf", download.Content.Headers.ContentType!.MediaType);
            Assert.Equal("nosniff", Assert.Single(download.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal(pdf, await download.Content.ReadAsByteArrayAsync());
            if (Environment.GetEnvironmentVariable("SKILLSWAP_09D_BROWSER_SCRIPT") is { Length: > 0 })
            {
                var invalid = Path.Combine(fixture.Root, "invalid-chat.pdf");
                await File.WriteAllTextAsync(invalid, "synthetic invalid PDF");
                await CaptureExpertAsync(learner, $"/chat.html?requestId={first.Id}", invalid, "Peer", "SKILLSWAP_09D_BROWSER_SCRIPT");
            }
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(downloadUrl)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(downloadUrl)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(downloadUrl)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await expert.GetAsync($"/chat/{second.Id}/pdf/{entry.Id}")).StatusCode);

            var fileCount = Directory.EnumerateFiles(folder, "*.pdf").Count();
            fixture.Failure.FailChatAttachment = true;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Upload(expert, chat, expertToken, pdf)).StatusCode);
            Assert.Equal(1, await db.Messages.CountAsync(m => m.LearningRequestId == first.Id));
            Assert.Equal(fileCount, Directory.EnumerateFiles(folder, "*.pdf").Count());

            for (var i = 0; i < 10; i++)
                db.Add(new ChatAttachment { Message = new Message { LearningRequestId = second.Id, SenderId = fixture.Other, SentAtUtc = clock.Now.UtcDateTime },
                    FileName = "quota-fixture.pdf", StorageKey = Guid.NewGuid().ToString("N").ToUpperInvariant() + new string('A', 32),
                    SizeBytes = ChatPdfStorage.MaxFileBytes, UploadedAtUtc = clock.Now.UtcDateTime });
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.TooManyRequests, (await Upload(learner, chat, token, pdf)).StatusCode);
            var midnight = JordanTime.DayBoundsUtc(clock.Now.UtcDateTime).End;
            clock.Now = new DateTimeOffset(midnight.AddTicks(-1));
            Assert.Equal(HttpStatusCode.TooManyRequests, (await Upload(learner, chat, token, pdf)).StatusCode);
            clock.Now = new DateTimeOffset(midnight);
            var nextDay = await Upload(learner, chat, token, pdf, caption: "Caption");
            Assert.Equal(HttpStatusCode.OK, nextDay.StatusCode);
            var nextMessage = (await nextDay.Content.ReadFromJsonAsync<ChatMessage>())!;
            Assert.Equal("Caption", nextMessage.Body);

            first.EndedAtUtc = clock.Now.UtcDateTime;
            first.EndedByUserId = fixture.OwnerId;
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Conflict, (await Upload(expert, chat, expertToken, pdf)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await expert.GetAsync(downloadUrl)).StatusCode);
            var fileKey = await db.Set<ChatAttachment>().Where(a => a.MessageId == nextMessage.Id).Select(a => a.StorageKey).SingleAsync();
            Assert.True(scope.ServiceProvider.GetRequiredService<ChatPdfStorage>().TryDelete(fileKey));
            Assert.Equal(HttpStatusCode.NotFound, (await expert.GetAsync(nextMessage.Pdf!.DownloadUrl)).StatusCode);

            await File.WriteAllBytesAsync(orphanPath, pdf);
            File.SetLastWriteTimeUtc(orphanPath, attachment.UploadedAtUtc);
            clock.Now = new DateTimeOffset(attachment.UploadedAtUtc.AddDays(90), TimeSpan.Zero);
            Assert.Equal(HttpStatusCode.NotFound, (await expert.GetAsync(downloadUrl)).StatusCode);
            await scope.ServiceProvider.GetRequiredService<ChatPdfStorage>().CleanupAsync(default);
            Assert.False(File.Exists(storedPath));
            Assert.False(File.Exists(orphanPath));
            Assert.False(await db.Set<ChatAttachment>().AnyAsync(a => a.MessageId == entry.Id));
            Assert.True(await db.Messages.AnyAsync(m => m.Id == entry.Id));
        }
        finally
        {
            if (File.Exists(orphanPath)) File.Delete(orphanPath);
            if (File.Exists(storedPath)) File.Delete(storedPath);
        }
    }

    [SqlServerExpertFoundationFact]
    public async Task Both_participants_can_share_pdfs_in_a_confirmed_expert_booking()
    {
        var clock = new ExpertSessionClock();
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: true, clock: clock, chatPdf: true);
        using var expert = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        using var admin = fixture.AdminClient();
        var submitted = await Submit(expert, fixture.Skill, await expert.GetStringAsync("/apply-expert.html"));
        var applicationId = int.Parse(submitted.Headers.Location!.OriginalString.Split('/')[^1]);
        await Decide(admin, applicationId, await admin.GetStringAsync($"/Admin/admin-html/expert-application.html?id={applicationId}"), "Approved", null);
        var day = clock.Now.UtcDateTime.Date.AddDays(1);
        await fixture.PrepareBookingTestAsync(day);
        var start = new DateTimeOffset(day.AddHours(9));
        var route = $"/expert-booking.html?expertId={fixture.OwnerId}&skillId={fixture.Skill}&start={Uri.EscapeDataString(start.ToString("O"))}";
        var checkout = await learner.GetStringAsync(route);
        var bookingResponse = await learner.PostAsync("/expert-booking/confirm", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Field(checkout, "__RequestVerificationToken"),
            ["ExpertId"] = fixture.OwnerId.ToString(), ["SkillId"] = fixture.Skill.ToString(),
            ["Start"] = start.ToString("O"), ["ConfirmationKey"] = Field(checkout, "ConfirmationKey"), ["AcceptPolicy"] = "true"
        }));
        Assert.StartsWith("/expert-booking/confirmed/", bookingResponse.Headers.Location?.OriginalString);

        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var requestId = await db.Set<ExpertBooking>().Where(b => b.LearnerId == fixture.Other)
            .Select(b => b.Session.LearningRequestId).SingleAsync();
        var path = $"/chat/{requestId}/messages";
        var conversation = $"/chat.html?requestId={requestId}";
        var chatPage = await learner.GetStringAsync(conversation);
        Assert.Contains(start.UtcDateTime.ToString("O"), chatPage);
        if (Environment.GetEnvironmentVariable("SKILLSWAP_09D_BROWSER_SCRIPT") is { Length: > 0 })
            await CaptureExpertAsync(learner, conversation, "", "Expert", "SKILLSWAP_09D_BROWSER_SCRIPT");
        var files = new List<long>();
        try
        {
            foreach (var (sender, receiver) in new[] { (expert, learner), (learner, expert) })
            {
                using var upload = new MultipartFormDataContent();
                var token = Field(await sender.GetStringAsync($"/chat.html?requestId={requestId}"), "__RequestVerificationToken");
                upload.Add(new StringContent(token), "__RequestVerificationToken");
                upload.Add(new ByteArrayContent(Pdf()), "attachment", "expert-session.pdf");
                var response = await sender.PostAsync(path, upload);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var message = (await response.Content.ReadFromJsonAsync<ChatMessage>())!;
                files.Add(message.Id);
                Assert.Equal(HttpStatusCode.OK, (await receiver.GetAsync(message.Pdf!.DownloadUrl)).StatusCode);
            }
        }
        finally
        {
            var keys = await db.Set<ChatAttachment>().Where(a => files.Contains(a.MessageId)).Select(a => a.StorageKey).ToListAsync();
            var storage = scope.ServiceProvider.GetRequiredService<ChatPdfStorage>();
            foreach (var key in keys) storage.TryDelete(key);
        }
    }

    [Fact]
    public void Academic_output_requires_catalogue_ids_distinct_stages_bounds_and_free_first()
    {
        var skills = new AcademicCandidate[]
        {
            new(1,"First","",SkillLevel.Beginner,AccessTier.Free,0,0),
            new(2,"Second","",SkillLevel.Beginner,AccessTier.Free,1,0),
            new(3,"Third","",SkillLevel.Intermediate,AccessTier.Plus,2,1)
        };
        AcademicModelResult Path(params int[] ids) => new("Sample path", ids.Select(id => new AcademicStage(id, "Practise an outcome with a partner.")).ToList());
        Assert.True(AcademicPathGenerationService.ValidOutput(Path(1, 2), skills, "en"));
        Assert.True(AcademicPathGenerationService.ValidOutput(Path(1, 2, 3), skills, "en"));
        Assert.False(AcademicPathGenerationService.ValidOutput(Path(3, 1, 2), skills, "en"));
        Assert.False(AcademicPathGenerationService.ValidOutput(Path(1, 1), skills, "en"));
        Assert.False(AcademicPathGenerationService.ValidOutput(Path(1, 9), skills, "en"));
        Assert.False(AcademicPathGenerationService.ValidOutput(Path(1), skills, "en"));
        Assert.False(AcademicPathGenerationService.ValidOutput(Path(1, 2), skills, "ar"));
        Assert.False(AcademicPathGenerationService.ValidOutput(Path(1, 2) with { Title = new string('a', 101) }, skills, "en"));
    }


    [AcademicAcceptanceSqlFact]
    public async Task Phase13F_real_catalogue_scenarios_and_persisted_learning_journey()
    {
        var clock = new ExpertSessionClock();
        var browser = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SKILLSWAP_13F_BROWSER_SCRIPT"));
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: browser, clock: clock,
            academic: true, academicAcceptance: true);
        using var plus = fixture.Client();
        using var basic = fixture.Client(fixture.Other);
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var scenarios = new (string Name, int Category, int Sub, string Level, int Hours, string Lang, string Goal, int[] Known)[]
        {
            ("Front-end", 1, 1, "Beginner", 6, "en", "Build responsive interactive web pages and then a React interface.", []),
            ("Machine learning", 1, 2, "Intermediate", 8, "en", "Prepare data in Python and train and evaluate a small supervised model.", []),
            ("Business and finance", 3, 7, "Beginner", 4, "en", "Build spreadsheets and a financial forecast for a small business.", []),
            ("IELTS", 4, 8, "Intermediate", 5, "ar", "أريد تحسين المحادثة والقراءة والكتابة باللغة الإنجليزية استعدادًا لاختبار آيلتس.", []),
            ("Creative media", 6, 12, "Advanced", 7, "en", "Capture and edit a short video with clear framing and sound.", []),
            ("Wellness", 5, 11, "Intermediate", 3, "en", "Use nutrition basics and mindful habit planning to build a sustainable daily wellbeing routine.", [34])
        };
        const string setup = "/career-path-setup.html", timeline = "/career-path.html", history = "/learning-paths.html";
        var setupHtml = await plus.GetStringAsync(setup);
        Assert.Contains("The limit resets at midnight Jordan time.", setupHtml);
        Assert.Contains("academic-generation-quota", await plus.GetStringAsync(setup + "?lang=ar"));
        if (browser) await CaptureExpertAsync(plus, setup, "", "Setup", "SKILLSWAP_13F_BROWSER_SCRIPT");
        var failures = new List<string>();
        var recorded = new Dictionary<string, System.Text.Json.JsonElement>();
        if (Environment.GetEnvironmentVariable("SKILLSWAP_13F_REUSE") is { Length: > 0 } replayPath)
        {
            foreach (var line in await File.ReadAllLinesAsync(replayPath))
            {
                using var entry = System.Text.Json.JsonDocument.Parse(line);
                if (entry.RootElement.TryGetProperty("Stages", out _))
                    recorded[entry.RootElement.GetProperty("Name").GetString()!] = entry.RootElement.Clone();
            }
        }
        long? completedPath = null;
        long? active = null;
        var evidence = Environment.GetEnvironmentVariable("SKILLSWAP_13F_EVIDENCE");
        async Task Log(object item)
        {
            var line = System.Text.Json.JsonSerializer.Serialize(item);
            if (evidence is not null) await File.AppendAllTextAsync(evidence, line + Environment.NewLine);
        }
        async Task Capture(string route, string state)
        {
            if (browser) await CaptureExpertAsync(plus, route, "", state, "SKILLSWAP_13F_BROWSER_SCRIPT");
        }
        async Task<long> Accept(Guid preview, string url, long? expected = null)
        {
            var fields = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Field(await plus.GetStringAsync(url), "__RequestVerificationToken"),
                ["id"] = preview.ToString()
            };
            if (expected is long old)
            {
                fields["expectedActiveId"] = old.ToString();
                using var rejected = await plus.PostAsync("/career-path/accept", new FormUrlEncodedContent(fields));
                Assert.StartsWith("/career-path-preview.html", rejected.Headers.Location?.OriginalString);
                Assert.Equal(CareerPathStatus.Active, await db.CareerPaths.Where(p => p.Id == old).Select(p => p.Status).SingleAsync());
                fields["confirmReplacement"] = "true";
            }
            using var accepted = await plus.PostAsync("/career-path/accept", new FormUrlEncodedContent(fields));
            Assert.StartsWith(timeline, accepted.Headers.Location?.OriginalString);
            return await db.CareerPaths.Where(p => p.SourcePreviewId == preview).Select(p => p.Id).SingleAsync();
        }
        for (var i = 0; i < scenarios.Length; i++)
        {
            var sample = scenarios[i];
            var client = i is 0 or 1 or 4 ? plus : basic;
            var fields = new List<KeyValuePair<string, string>>
            {
                new("__RequestVerificationToken", Field(await client.GetStringAsync(setup), "__RequestVerificationToken")),
                new("CategoryId", sample.Category.ToString()), new("SubCategoryId", sample.Sub.ToString()),
                new("Level", sample.Level), new("WeeklyHours", sample.Hours.ToString()), new("lang", sample.Lang),
                new("Goal", sample.Goal)
            };
            fields.AddRange(sample.Known.Select(k => new KeyValuePair<string, string>("KnownSkillIds", k.ToString())));
            var seconds = 0d;
            recorded.TryGetValue(sample.Name, out var prior);
            Guid id;
            string? url;
            if (prior.ValueKind != System.Text.Json.JsonValueKind.Undefined)
            {
                var previousStages = prior.GetProperty("Stages").EnumerateArray()
                    .Select(stage => new AcademicStage(stage.GetProperty("SkillId").GetInt32(),
                        stage.GetProperty("Outcome").GetString()!)).ToList();
                var replay = new AcademicPreviewData(new AcademicPathInput
                {
                    CategoryId = sample.Category, SubCategoryId = sample.Sub, Level = Enum.Parse<SkillLevel>(sample.Level),
                    WeeklyHours = sample.Hours, Goal = sample.Goal, KnownSkillIds = sample.Known
                }, sample.Lang, new AcademicModelResult(prior.GetProperty("Title").GetString()!, previousStages), SkillBoundOutcomes: true);
                id = Guid.NewGuid();
                db.Add(new AcademicPathGeneration
                {
                    Id = id, UserId = client == plus ? fixture.OwnerId : fixture.Other,
                    GeneratedAtUtc = clock.Now.UtcDateTime, Payload = System.Text.Json.JsonSerializer.Serialize(replay)
                });
                await db.SaveChangesAsync();
                url = $"/career-path-preview.html?id={id}&lang={sample.Lang}";
            }
            else
            {
                var watch = Stopwatch.StartNew();
                using var generated = await client.PostAsync("/career-path/generate", new FormUrlEncodedContent(fields));
                watch.Stop();
                url = generated.Headers.Location?.OriginalString;
                if (generated.StatusCode != HttpStatusCode.Redirect || url is null)
                {
                    var error = Regex.Match(await generated.Content.ReadAsStringAsync(), """role="alert">([^<]+)""").Groups[1].Value;
                    failures.Add(sample.Name);
                    await Log(new { sample.Name, sample.Level, sample.Hours, sample.Lang, sample.Goal, sample.Known,
                        Seconds = watch.Elapsed.TotalSeconds, Status = (int)generated.StatusCode, Error = WebUtility.HtmlDecode(error) });
                    continue;
                }
                var parsed = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(new Uri("https://localhost"), url).Query);
                if (!Guid.TryParse(parsed["id"], out id))
                {
                    failures.Add(sample.Name);
                    await Log(new { sample.Name, sample.Level, sample.Hours, sample.Lang, sample.Goal, sample.Known,
                        Seconds = watch.Elapsed.TotalSeconds, Status = (int)generated.StatusCode, Error = "No preview identifier" });
                    continue;
                }
                seconds = watch.Elapsed.TotalSeconds;
            }
            var row = await db.Set<AcademicPathGeneration>().AsNoTracking().SingleAsync(x => x.Id == id);
            var result = System.Text.Json.JsonSerializer.Deserialize<AcademicPreviewData>(row.Payload!)!;
            var preview = await scope.ServiceProvider.GetRequiredService<AcademicPathGenerationService>()
                .PreviewAsync(row.UserId, id, default);
            var ids = result.Path.Stages.Select(s => s.SkillId).ToArray();
            var catalogue = await db.Skills.AsNoTracking().Where(s => ids.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id);
            if (prior.ValueKind == System.Text.Json.JsonValueKind.Undefined)
                await Log(new { sample.Name, sample.Level, sample.Hours, sample.Lang, sample.Goal, sample.Known,
                Seconds = seconds, result.Path.Title,
                Stages = result.Path.Stages.Select((s, index) => new
                {
                    s.SkillId, Skill = catalogue[s.SkillId].NameEn, Tier = catalogue[s.SkillId].AccessTier.ToString(),
                    catalogue[s.SkillId].Description, s.Outcome, preview!.Stages[index].Teachers, preview.Stages[index].Experts
                }) });
            Assert.Equal(sample.Sub, result.Input.SubCategoryId);
            Assert.InRange(ids.Length, 2, 6);
            Assert.Equal(ids.Length, ids.Distinct().Count());
            Assert.Empty(ids.Intersect(sample.Known));
            Assert.All(ids, skill => { Assert.Equal(sample.Sub, catalogue[skill].SubCategoryId); Assert.Equal(PublicationStatus.Published, catalogue[skill].Status); });
            Assert.All(ids.Take(2), skill => Assert.Equal(AccessTier.Free, catalogue[skill].AccessTier));
            Assert.All(result.Path.Stages, stage => { Assert.False(string.IsNullOrWhiteSpace(stage.Outcome)); Assert.DoesNotContain("**", stage.Outcome); });

            if (i == 0)
            {
                await Capture(url, "Preview");
                var path = await Accept(id, url);
                var steps = await db.CareerPathSteps.AsNoTracking().Where(s => s.CareerPathId == path).OrderBy(s => s.Order).ToArrayAsync();
                Assert.Equal(ProgressStatus.Available, steps[0].ProgressStatus);
                Assert.All(steps.Skip(1), step => Assert.Equal(ProgressStatus.Locked, step.ProgressStatus));
                using (var start = await plus.GetAsync($"/career-path/start/{steps[0].Id}"))
                    Assert.Contains($"skillSlug={catalogue[ids[0]].Slug}", start.Headers.Location?.OriginalString);
                await Capture(timeline, "Timeline");
                var token = Field(await plus.GetStringAsync(timeline), "__RequestVerificationToken");
                async Task<HttpResponseMessage> Complete(long step) => await plus.PostAsync("/career-path/complete",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    { ["__RequestVerificationToken"] = token, ["id"] = step.ToString(), ["confirmed"] = "true" }));
                var checkedTier = false;
                for (var index = 0; index < steps.Length; index++)
                {
                    var step = steps[index];
                    if (!checkedTier && catalogue[ids[index]].AccessTier == AccessTier.Plus)
                    {
                        var subscription = await db.Subscriptions.AsNoTracking().SingleAsync(s => s.UserId == fixture.OwnerId);
                        await db.Subscriptions.Where(s => s.Id == subscription.Id)
                            .ExecuteUpdateAsync(set => set.SetProperty(s => s.EndsAtUtc, clock.Now.UtcDateTime));
                        try
                        {
                            using var blocked = await Complete(step.Id);
                            Assert.Contains("Upgrade to Plus", await plus.GetStringAsync(blocked.Headers.Location!));
                            Assert.False(await db.CareerPathSteps.AnyAsync(s => s.Id == step.Id && s.CompletedAtUtc != null));
                        }
                        finally
                        {
                            await db.Subscriptions.Where(s => s.Id == subscription.Id)
                                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EndsAtUtc, subscription.EndsAtUtc));
                        }
                        checkedTier = true;
                    }
                    using var done = await Complete(step.Id);
                    Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
                    var statuses = await db.CareerPathSteps.AsNoTracking().Where(s => s.CareerPathId == path)
                        .OrderBy(s => s.Order).Select(s => s.ProgressStatus).ToArrayAsync();
                    Assert.All(statuses.Take(index + 1), status => Assert.Equal(ProgressStatus.Completed, status));
                    if (index + 1 < steps.Length) Assert.Equal(ProgressStatus.Available, statuses[index + 1]);
                    Assert.All(statuses.Skip(index + 2), status => Assert.Equal(ProgressStatus.Locked, status));
                    if (index == 0) await Capture(timeline, "Progress");
                    if (index == steps.Length - 1)
                    {
                        var completion = done.Headers.Location!.OriginalString;
                        Assert.Contains("100%", await plus.GetStringAsync(completion));
                        await Capture(completion, "Completed");
                    }
                }
                completedPath = path;
                await Log(new { Journey = "Completed", StageCount = steps.Length, PlusGateChecked = checkedTier });
            }
            if (i == 1) active = await Accept(id, url);
            if (i == 4 && active is long replaced)
            {
                await Accept(id, url, replaced);
                Assert.Equal(CareerPathStatus.Archived, await db.CareerPaths.Where(p => p.Id == replaced).Select(p => p.Status).SingleAsync());
                if (completedPath.HasValue)
                {
                    Assert.Equal(CareerPathStatus.Completed, await db.CareerPaths.Where(p => p.Id == completedPath).Select(p => p.Status).SingleAsync());
                    Assert.All(await db.CareerPathSteps.Where(s => s.CareerPathId == completedPath).ToArrayAsync(),
                        step => Assert.Equal(ProgressStatus.Completed, step.ProgressStatus));
                    Assert.Contains("Completed", await plus.GetStringAsync($"{history}?id={completedPath}"));
                }
                await Capture(history, "History");
                await Log(new { Journey = "Replacement confirmed", CompletedHistoryPreserved = completedPath.HasValue });
            }
        }
        Assert.True(failures.Count == 0, "Scenarios without a real preview: " + string.Join(", ", failures));
    }

    [AcademicPathSqlFact]
    public async Task Academic_paths_generate_with_real_ollama_in_six_categories()
    {
        var clock = new ExpertSessionClock();
        var browser = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_10C_BROWSER_SCRIPT"));
        var acceptance = Environment.GetEnvironmentVariable("SKILLSWAP_PHASE10D_SQL") == "1";
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: browser, clock: clock, academic: true,
            academicAcceptance: acceptance);
        using var basic = fixture.Client(fixture.Other);
        using var plus = fixture.Client();
        using var admin = fixture.AdminClient();
        using var visitor = fixture.Visitor();
        const string setup = "/career-path-setup.html";
        const string generate = "/career-path/generate";
        var tokenBasic = Field(await basic.GetStringAsync(setup), "__RequestVerificationToken");
        var tokenPlus = Field(await plus.GetStringAsync(setup), "__RequestVerificationToken");
        var journey = await basic.GetAsync("/learning-journey.html?lang=ar");
        Assert.StartsWith(acceptance ? "/career-path.html" : setup, journey.Headers.Location?.OriginalString);
        Assert.Contains("lang=ar", journey.Headers.Location?.OriginalString);
        Assert.Contains("/learning-journey.html", await basic.GetStringAsync("/dashboard.html"));
        var profile = await basic.GetStringAsync("/profile.html");
        Assert.Contains("academic-profile-actions", profile);
        Assert.Contains("Generate My Learning Path", await basic.GetStringAsync("/career-path.html"));
        Assert.Contains("My Learning Path", profile);
        var welcome = await basic.GetStringAsync("/welcome.html");
        Assert.Contains("Direct Skill Swap", welcome);
        Assert.Contains("Synthetic other member</span>", welcome);
        Assert.DoesNotContain(">Ahmad</span>", welcome);
        Assert.Contains("href=\"categories.html\" class=\"welcome-action-card\"", welcome);
        Assert.Contains("Browse All Categories", await basic.GetStringAsync("/categories.html"));
        Assert.Contains("/learning-journey.html", welcome);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(setup)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(setup)).StatusCode);
        using (var noToken = await basic.PostAsync(generate, new FormUrlEncodedContent([])))
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        var samples = new (int Category, int Sub, string Lang, string Goal, int[] Desired)[]
        {
            (1, 1, "en", "Build interactive web pages with HTML and JavaScript and develop a React interface.", [2]),
            (2, 4, "en", "Use Figma and UI design to create a clickable prototype, then validate it with user research.", []),
            (3, 6, "en", "Plan a digital marketing campaign with social content and search visibility.", []),
            (4, 8, "ar", "أريد تحسين المحادثة والكتابة الإنجليزية استعدادًا لاختبار آيلتس، دون دراسة اللغة العربية.", [26]),
            (5, 10, "ar", "أريد فهم أساسيات الحركة قبل تصميم روتين لياقة للمبتدئين.", []),
            (6, 12, "en", "Capture and edit a short video with clear framing and sound.", []),
            (1, 2, "en", "Learn Python and SQL for basic data analysis.", [6])
        };
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Guid lastId = default;
        for (var i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            var client = i % 2 == 0 ? basic : plus;
            var token = i % 2 == 0 ? tokenBasic : tokenPlus;
            var stopwatch = Stopwatch.StartNew();
            using var generated = await PostAcademic(client, token, sample.Category, sample.Sub, sample.Lang, sample.Goal);
            var url = generated.Headers.Location?.OriginalString;
            Assert.True(generated.StatusCode == HttpStatusCode.Redirect && url is not null,
                $"Category {sample.Category} failed: {System.Text.RegularExpressions.Regex.Match(await generated.Content.ReadAsStringAsync(), "role=\"alert\">([^<]+)").Groups[1].Value}");
            var idText = Uri.UnescapeDataString(url!.Split("id=")[1].Split('&')[0]);
            lastId = Guid.Parse(idText);
            var row = await db.Set<AcademicPathGeneration>().AsNoTracking().SingleAsync(x => x.Id == lastId);
            var result = System.Text.Json.JsonSerializer.Deserialize<AcademicPreviewData>(row.Payload!)!;
            Assert.Equal(sample.Sub, result.Input.SubCategoryId);
            var ids = result.Path.Stages.Select(s => s.SkillId).ToArray();
            var catalogue = await db.Skills.Where(s => ids.Contains(s.Id))
                .Select(s => new { s.Id, s.SubCategoryId, s.AccessTier }).ToDictionaryAsync(s => s.Id);
            Assert.All(ids, id => Assert.Equal(sample.Sub, catalogue[id].SubCategoryId));
            Assert.All(ids.Take(2), id => Assert.Equal(AccessTier.Free, catalogue[id].AccessTier));
            Assert.All(sample.Desired, id => Assert.Contains(id, ids));
            Assert.InRange(ids.Length, sample.Category == 1 ? 4 : 2, 6);
            Assert.Equal(ids.Length, ids.Distinct().Count());
            if (i == 0) Assert.Contains(4, ids);
            if (sample.Category == 4)
            {
                Assert.DoesNotContain(27, ids);
                Assert.DoesNotContain(await db.Skills.Where(s => s.Slug == "practical-arabic-conversation").Select(s => s.Id).SingleAsync(), ids);
                Assert.Contains(await db.Skills.Where(s => s.Slug == "english-reading-and-writing").Select(s => s.Id).SingleAsync(), ids);
            }
            var html = await client.GetStringAsync(url);
            Assert.Contains("AI-generated preview", html);
            if (ids.Contains(28)) Assert.Contains("Readiness guidance", html);
            Assert.Contains(result.Path.Stages.Count.ToString(), html);
            using var unauthorized = await (i % 2 == 0 ? plus : basic).GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, unauthorized.StatusCode);
            Assert.StartsWith(setup, unauthorized.Headers.Location?.OriginalString);
            if (Environment.GetEnvironmentVariable("SKILLSWAP_10C_EVIDENCE") is { Length: > 0 } evidence)
                await File.AppendAllTextAsync(evidence, $"{sample.Category}|{sample.Lang}|{stopwatch.Elapsed.TotalSeconds:F2}|{string.Join(",", ids)}|{result.Path.Title}{Environment.NewLine}");
            if (i == 0 && browser)
                await CaptureExpertAsync(client, setup, url, "Academic", "SKILLSWAP_10C_BROWSER_SCRIPT");
            if (i == 0 && acceptance)
            {
                var edit = await client.GetStringAsync($"{setup}?edit={lastId}");
                Assert.Contains(sample.Goal, edit);
                Assert.Matches("id=\"academic-hours\"[^>]*value=\"4\"", edit);
                using var accepted = await client.PostAsync("/career-path/accept", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token, ["id"] = lastId.ToString()
                }));
                Assert.StartsWith("/career-path.html", accepted.Headers.Location?.OriginalString);
                var saved = await db.CareerPaths.AsNoTracking().Include(p => p.Steps).SingleAsync(p => p.SourcePreviewId == lastId);
                Assert.Equal(result.Path.Title, saved.Title);
                var first = saved.Steps.Single(s => s.Order == 1);
                Assert.Equal(ProgressStatus.Available, first.ProgressStatus);
                Assert.Contains($"id=\"stage-{first.Id}\"", await client.GetStringAsync("/career-path.html"));
                using var start = await client.GetAsync($"/career-path/start/{first.Id}");
                Assert.StartsWith("/skill-partners.html?skillSlug=", start.Headers.Location?.OriginalString);
                if (browser && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_10E_BROWSER_SCRIPT")))
                    await CaptureExpertAsync(client, "/career-path.html", "/career-path.html", "Initial", "SKILLSWAP_10E_BROWSER_SCRIPT");
                using var regenerated = await client.PostAsync("/career-path/regenerate", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token, ["id"] = lastId.ToString(), ["lang"] = sample.Lang
                }));
                Assert.StartsWith("/career-path-preview.html", regenerated.Headers.Location?.OriginalString);
                Assert.Equal(saved.Id, await db.CareerPaths.Where(p => p.UserId == fixture.Other && p.Status == CareerPathStatus.Active)
                    .Select(p => p.Id).SingleAsync());
            }
        }
        clock.Now = clock.Now.AddMinutes(31);
        var expired = await basic.GetAsync($"/career-path-preview.html?id={lastId}");
        Assert.Equal(HttpStatusCode.Redirect, expired.StatusCode);
        Assert.StartsWith(setup, expired.Headers.Location?.OriginalString);

        static Task<HttpResponseMessage> PostAcademic(HttpClient client, string token, int category, int sub,
            string lang, string goal) => client.PostAsync("/career-path/generate", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["CategoryId"] = category.ToString(), ["SubCategoryId"] = sub.ToString(),
                ["Level"] = "Beginner", ["WeeklyHours"] = "4", ["lang"] = lang, ["Goal"] = goal
            }));
    }

    [AcademicPathSqlFact]
    public async Task Academic_failure_concurrency_and_success_quota_are_enforced()
    {
        var clock = new ExpertSessionClock { Now = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero) };
        var handler = new AcademicOllamaStub();
        await using var fixture = await Fixture.CreateAsync(ready: false, clock: clock, academic: true, academicHandler: handler);
        using var learner = fixture.Client(fixture.Other);
        using var other = fixture.Client();
        const string setup = "/career-path-setup.html";
        var token = Field(await learner.GetStringAsync(setup), "__RequestVerificationToken");
        var otherToken = Field(await other.GetStringAsync(setup), "__RequestVerificationToken");
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Task<HttpResponseMessage> Generate(HttpClient client, string csrf, int category = 1, int sub = 1) =>
            client.PostAsync("/career-path/generate", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrf, ["CategoryId"] = category.ToString(),
                ["SubCategoryId"] = sub.ToString(), ["Level"] = "Beginner", ["WeeklyHours"] = "4"
            }));
        handler.Mode = "unavailable";
        using (var offline = await Generate(learner, token))
            Assert.Contains("The AI service is unavailable", await offline.Content.ReadAsStringAsync());
        handler.Mode = "invalid";
        using (var invalid = await Generate(learner, token))
            Assert.Contains("A valid path could not be generated", await invalid.Content.ReadAsStringAsync());
        using (var wrongScope = await Generate(other, otherToken, 1, 12))
            Assert.Contains("Choose an active category and a subcategory within it", await wrongScope.Content.ReadAsStringAsync());
        Assert.Equal(0, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.Other));

        handler.Mode = "block";
        var inFlight = Generate(other, otherToken);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(6));
        try
        {
            using var sameUser = await Generate(other, otherToken);
            Assert.Contains("A path is being generated", await sameUser.Content.ReadAsStringAsync());
            using var modelBusy = await Generate(learner, token);
            Assert.Contains("A path is being generated", await modelBusy.Content.ReadAsStringAsync());
        }
        finally { handler.Release.TrySetResult(); }
        using (var finished = await inFlight) Assert.Equal(HttpStatusCode.Redirect, finished.StatusCode);

        handler.Mode = "valid";
        clock.Now = clock.Now.AddMinutes(31);
        // Use the other account for quota verification to leave room under the burst limiter.
        for (var i = 0; i < 4; i++)
        {
            using var success = await Generate(other, otherToken);
            Assert.Equal(HttpStatusCode.Redirect, success.StatusCode);
        }
        using (var exhausted = await Generate(other, otherToken))
            Assert.Contains("generation limit", await exhausted.Content.ReadAsStringAsync());
        Assert.Equal(5, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.OwnerId));
        Assert.Equal(1, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.OwnerId && g.Payload == null));
        Assert.Equal(0, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.Other));

        using var shortPath = await Generate(learner, token);
        var preview = shortPath.Headers.Location!.OriginalString;
        var shortHtml = await learner.GetStringAsync(preview);
        Assert.Contains("Fewer than four published skills", shortHtml);
        Assert.Contains("Explore the entire category", shortHtml);
        var previewId = new Uri(new Uri("https://localhost"), preview).Query.Split('&')[0].Split('=')[1];
        var broader = await learner.GetStringAsync($"{setup}?edit={previewId}&broaden=true");
        Assert.DoesNotContain("data-category=\"1\" value=\"1\" selected=", broader);
        using var regenerate = await learner.PostAsync("/career-path/regenerate", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["id"] = previewId, ["lang"] = "en" }));
        Assert.StartsWith("/career-path-preview.html", regenerate.Headers.Location?.OriginalString);
        Assert.Equal(2, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.Other));

        var midnight = JordanTime.DayBoundsUtc(clock.Now.UtcDateTime).End;
        clock.Now = new DateTimeOffset(midnight.AddTicks(-1));
        // Exercise the daily quota directly so the independent HTTP burst limiter does not mask it.
        var generation = scope.ServiceProvider.GetRequiredService<AcademicPathGenerationService>();
        var input = new AcademicPathInput { CategoryId = 1, SubCategoryId = 1, Level = SkillLevel.Beginner, WeeklyHours = 4 };
        var stillExhausted = await generation.GenerateAsync(fixture.OwnerId, input, "en", default);
        Assert.Equal("quota", stillExhausted.Error);
        clock.Now = new DateTimeOffset(midnight);
        var nextDay = await generation.GenerateAsync(fixture.OwnerId, input, "en", default);
        Assert.NotNull(nextDay.Id);
        Assert.Equal(6, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.OwnerId));
    }

    [AcademicAcceptanceSqlFact]
    public async Task Phase12D1_dashboard_analytics_use_persisted_dates_and_serve_responsive_charts()
    {
        var clock = new ExpertSessionClock();
        var capture = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_12D1_BROWSER_SCRIPT"));
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: capture, clock: clock,
            academic: true, academicAcceptance: true);
        using var admin = fixture.AdminClient();
        using var expert = fixture.Client();
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var operations = scope.ServiceProvider.GetRequiredService<AdminOperationsService>();
        var today = clock.Now.UtcDateTime.Date;
        var day = today.AddDays(1);
        var baseline = await operations.GetDashboardAsync();
        using var submission = await Submit(expert, fixture.Skill, await expert.GetStringAsync("/apply-expert.html"));
        var approval = int.Parse(submission.Headers.Location!.OriginalString.Split('/')[^1]);
        await Decide(admin, approval, await admin.GetStringAsync($"/Admin/admin-html/expert-application.html?id={approval}"),
            "Approved", null);
        await fixture.PrepareBookingTestAsync(day);
        var confirmed = await scope.ServiceProvider.GetRequiredService<ExpertBookingService>().ConfirmAsync(fixture.Other,
            new ExpertBookingInput { ExpertId = fixture.OwnerId, SkillId = fixture.Skill, Start = day.AddHours(9),
                ConfirmationKey = Guid.NewGuid(), AcceptPolicy = true }, default);
        Assert.True(confirmed.Id.HasValue, confirmed.Error);

        var requestDays = new[] { 28, 21, 20, 14, 11, 10, 5, 2, 2, 0, 35 };
        db.LearningRequests.AddRange(requestDays.Select(offset => new LearningRequest
        {
            LearnerId = fixture.Other, TeacherId = fixture.OwnerId, SkillId = fixture.Skill,
            Status = RequestStatus.Declined, CreatedAtUtc = today.AddDays(-offset)
        }));
        db.LearningSessions.Add(new LearningSession
        {
            LearningRequest = new LearningRequest { LearnerId = fixture.Other, TeacherId = fixture.OwnerId,
                SkillId = fixture.Skill, Status = RequestStatus.Accepted, CreatedAtUtc = today.AddDays(-6) },
            StartsAt = today.AddDays(-5), DurationMinutes = 40, Status = SessionStatus.Completed,
            CompletedAtUtc = today.AddDays(-5).AddMinutes(40)
        });
        var subscriptionId = await db.Subscriptions.Where(s => s.UserId == fixture.OwnerId).Select(s => s.Id).SingleAsync();
        foreach (var (daysAgo, amount, status) in new[] { (24, 14.99m, PaymentStatus.Paid), (13, 29.98m, PaymentStatus.Paid),
            (7, 14.99m, PaymentStatus.Paid), (2, 99m, PaymentStatus.Pending) })
        {
            db.Payments.Add(new Payment { SubscriptionId = subscriptionId, Amount = amount, Status = status,
                Currency = SubscriptionTerms.Currency, Provider = SimulatedPaymentGateway.ProviderName,
                ProviderReference = Guid.NewGuid().ToString("N"), CreatedAtUtc = today.AddDays(-daysAgo) });
        }
        db.CareerPaths.AddRange(
            new CareerPath { UserId = fixture.OwnerId, Title = "Synthetic active path", Status = CareerPathStatus.Active },
            new CareerPath { UserId = fixture.Other, Title = "Synthetic completed path", Status = CareerPathStatus.Completed },
            new CareerPath { UserId = fixture.Other, Title = "Synthetic archived path", Status = CareerPathStatus.Archived });
        await db.SaveChangesAsync();
        var dashboard = await operations.GetDashboardAsync();
        Assert.Equal(30, dashboard.Charts.Activity.Count);
        Assert.Equal(today.AddDays(-29), dashboard.Charts.Activity[0].Day);
        Assert.Equal(today, dashboard.Charts.Activity[^1].Day);
        Assert.True(dashboard.Charts.Activity[^1].Value >= baseline.Charts.Activity[^1].Value + 2);
        Assert.Equal(59.96m, dashboard.Charts.Revenue.Sum(p => p.Value) - baseline.Charts.Revenue.Sum(p => p.Value));
        Assert.Contains(dashboard.Charts.Sessions, s => !s.Expert && s.Completed >= 1);
        Assert.Contains(dashboard.Charts.Skills, skill => skill.Count >= 11);
        Assert.Equal(baseline.Metrics.ActivePaths + 1, dashboard.Metrics.ActivePaths);
        Assert.Equal(baseline.Metrics.CompletedPaths + 1, dashboard.Metrics.CompletedPaths);
        Assert.Equal(baseline.Metrics.ArchivedPaths + 1, dashboard.Metrics.ArchivedPaths);
        const string route = "/Admin/admin-html/dashboard.html";
        var page = await admin.GetStringAsync(route);
        Assert.Contains("Simulated revenue trend", page);
        Assert.Contains("analytics-curve", page);
        Assert.Contains("analytics-slice", page);
        Assert.Contains("Daily values", page);
        Assert.Equal(HttpStatusCode.Forbidden, (await expert.GetAsync(route)).StatusCode);
        if (capture)
        {
            await fixture.AddDiscoveryMembersAsync();
            clock.Now = new DateTimeOffset(day.AddHours(14));
            await CaptureExpertAsync(admin, route, "", "Dashboard", "SKILLSWAP_12D1_BROWSER_SCRIPT");
        }
    }



    [SqlServerExpertFoundationFact]
    public async Task Phase13C_member_identity_cookie_lifecycle()
    {
        var mail = new CapturedAccountMail();
        await using var fixture = await Fixture.CreateAsync(ready: false, accountMail: mail);
        using var registrationBrowser = fixture.Visitor();
        var browser = registrationBrowser;
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        var password = "Test!a7_" + Guid.NewGuid().ToString("N");
        async Task<HttpResponseMessage> Post(string url, string form, params (string Key, string Value)[] values)
        {
            var fields = values.ToDictionary(x => x.Key, x => x.Value);
            fields["__RequestVerificationToken"] = Field(await browser.GetStringAsync(form), "__RequestVerificationToken");
            return await browser.PostAsync(url, new FormUrlEncodedContent(fields));
        }
        Task<HttpResponseMessage> Login(string secret) =>
            Post("/login.html", "/login.html", ("Email", email), ("Password", secret));
        const string signup = "/signup.html", profile = "/profile-setup.html", change = "/change-password.html",
            forgot = "/forgot-password.html", reset = "/reset-password.html";
        try
        {
            using (var missingCsrf = await browser.PostAsync(signup, new FormUrlEncodedContent([])))
                Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
            using (var registered = await Post(signup, signup, ("FullName", "Phase 13C Test Member"),
                ("Email", email), ("Password", password), ("ConfirmPassword", password), ("AcceptTerms", "true")))
                Assert.Equal(HttpStatusCode.Redirect, registered.StatusCode);
            var member = Assert.IsType<ApplicationUser>(await manager.FindByEmailAsync(email));
            Assert.False(member.EmailConfirmed);
            Assert.True(await manager.IsInRoleAsync(member, "Member"));
            Assert.Contains(AccountEmailKind.Verify, mail.Links.Keys);
            using (var rejected = await Login(password))
                Assert.Contains("Confirm your email before signing in.", await rejected.Content.ReadAsStringAsync());

            var cache = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
            cache.Remove(("verification", manager.NormalizeEmail(email)!));
            using (var resend = await Post("/account/resend-confirmation", "/verify-email.html", ("email", email)))
                Assert.Equal(HttpStatusCode.Redirect, resend.StatusCode);
            var confirmation = new Uri(mail.Links[AccountEmailKind.Resend]).PathAndQuery;
            using (var invalid = await browser.GetAsync("/account/confirm-email?userId=" + member.Id + "&code=invalid"))
                Assert.StartsWith("/verify-email.html", invalid.Headers.Location?.OriginalString);
            using (var confirmed = await browser.GetAsync(confirmation))
                Assert.StartsWith(profile, confirmed.Headers.Location?.OriginalString);
            using (var completed = await Post(profile, profile, ("FullName", "Phase 13C Test Member"),
                ("LearnSkillIds", fixture.Skill.ToString())))
                Assert.StartsWith("/welcome.html", completed.Headers.Location?.OriginalString);
            Assert.True(await db.Users.AsNoTracking().AnyAsync(u => u.Id == member.Id && u.IsProfileComplete && u.EmailConfirmed));
            Assert.False(await scope.ServiceProvider.GetRequiredService<PlusEntitlement>().HasAccessAsync(member.Id));
            using (var denied = await browser.GetAsync("/Admin/admin-html/dashboard.html"))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var logout = await Post("/account/logout", change))
                Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
            using (var replay = await browser.GetAsync(confirmation))
                Assert.StartsWith("/login.html", replay.Headers.Location?.OriginalString);

            // A new host gives the recovery scenario an independent HTTP rate-limit window.
            await using var recoveryFixture = await Fixture.CreateAsync(ready: false, accountMail: mail);
            using var recoveryBrowser = recoveryFixture.Visitor();
            browser = recoveryBrowser;
            using (var requested = await Post(forgot, forgot, ("Email", email)))
                Assert.Contains("If an eligible account exists", await requested.Content.ReadAsStringAsync());
            var resetUrl = new Uri(mail.Links[AccountEmailKind.Reset]);
            var code = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(resetUrl.Query)["code"].ToString();
            Task<HttpResponseMessage> Reset(string secret) => Post(reset, resetUrl.PathAndQuery,
                ("UserId", member.Id.ToString()), ("Code", code), ("Password", secret), ("ConfirmPassword", secret));
            using (var result = await Reset(password + "R"))
                Assert.StartsWith("/login.html", result.Headers.Location?.OriginalString);
            using (var replay = await Reset(password))
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using (var login = await Login(password + "R"))
                Assert.StartsWith("/dashboard.html", login.Headers.Location?.OriginalString);
            using (var changed = await Post(change, change, ("CurrentPassword", password + "R"),
                ("NewPassword", password + "C"), ("ConfirmPassword", password + "C")))
                Assert.StartsWith(change, changed.Headers.Location?.OriginalString);
            using (var logout = await Post("/account/logout", change))
                Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
            using (var login = await Login(password + "C"))
                Assert.StartsWith("/dashboard.html", login.Headers.Location?.OriginalString);
            using (var logout = await Post("/account/logout", change))
                Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
            await db.Users.Where(u => u.Id == member.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, AccountStatus.Suspended));
            using (var suspended = await Login(password + "C"))
                Assert.Contains("This account is not active.", await suspended.Content.ReadAsStringAsync());
        }
        finally
        {
            await db.UserSkills.Where(s => db.Users.Any(u => u.Email == email && u.Id == s.UserId)).ExecuteDeleteAsync();
            await db.UserRoles.Where(r => db.Users.Any(u => u.Email == email && u.Id == r.UserId)).ExecuteDeleteAsync();
            await db.Users.Where(u => u.Email == email).ExecuteDeleteAsync();
        }
    }

    private sealed class CapturedAccountMail : IAccountEmailSender
    {
        public Dictionary<AccountEmailKind, string> Links { get; } = [];
        public Task<AccountEmailDeliveryResult> SendAsync(AccountEmailKind kind, string recipient, string actionUrl,
            string language, CancellationToken cancellationToken = default)
        {
            Links[kind] = actionUrl;
            return Task.FromResult(new AccountEmailDeliveryResult(true));
        }
    }

    [AcademicAcceptanceSqlFact]
    public async Task Phase12D_admin_authentication_roundtrip_uses_actual_identity_cookie()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false, academic: true, academicAcceptance: true);
        using var synthetic = fixture.AdminClient();
        using var browser = fixture.Visitor();
        using var scope = fixture.Host.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
        var id = synthetic.DefaultRequestHeaders.GetValues("X-Synthetic-Admin").Single();
        var user = (await manager.FindByIdAsync(id))!;
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        var password = "Test!a7_" + Guid.NewGuid().ToString("N");
        user.UserName = email;
        user.Email = email;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        Assert.True((await manager.UpdateAsync(user)).Succeeded);
        Assert.True((await manager.AddPasswordAsync(user, password)).Succeeded);
        const string dashboard = "/Admin/admin-html/dashboard.html";
        using (var guest = await browser.GetAsync(dashboard))
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        var loginHtml = await browser.GetStringAsync("/login.html");
        using var login = await browser.PostAsync("/login.html", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = password, ["__RequestVerificationToken"] = Field(loginHtml, "__RequestVerificationToken")
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal(dashboard, login.Headers.Location?.OriginalString);
        var actual = await browser.GetStringAsync(dashboard);
        Assert.Contains("Welcome to Skill Swap Admin", actual);
        using var logout = await browser.PostAsync("/account/logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Field(actual, "__RequestVerificationToken")
        }));
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        using var denied = await browser.GetAsync(dashboard);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }


    [AcademicAcceptanceSqlFact]
    public async Task Phase12C_admin_metrics_filters_pagination_and_privacy_use_isolated_SQL_Server()
    {
        var clock = new ExpertSessionClock();
        var browser = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_12C_BROWSER_SCRIPT")) || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_12D_BROWSER_SCRIPT"));
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: browser, clock: clock,
            academic: true, academicAcceptance: true);
        using var admin = fixture.AdminClient();
        using var member = fixture.Client();
        using var visitor = fixture.Visitor();
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var operations = scope.ServiceProvider.GetRequiredService<AdminOperationsService>();
        const string root = "/Admin/admin-html/";
        const string requestSecret = "DO_NOT_RENDER_REQUEST_NOTE_12C";
        const string roomSecret = "DO_NOT_RENDER_ROOM_12C";
        var before = (await operations.GetDashboardAsync()).Metrics;
        var reviewerId = Guid.Parse(admin.DefaultRequestHeaders.GetValues("X-Synthetic-Admin").Single());
        foreach (var skill in new[] { fixture.Skill, fixture.SecondSkill })
        {
            using var submission = await Submit(member, skill, await member.GetStringAsync("/apply-expert.html"));
            Assert.Equal(HttpStatusCode.Redirect, submission.StatusCode);
            var id = int.Parse(submission.Headers.Location!.OriginalString.Split('/')[^1]);
            await Decide(admin, id, await admin.GetStringAsync(root + "expert-application.html?id=" + id), "Approved", null);
        }
        var after = (await operations.GetDashboardAsync()).Metrics;
        Assert.Equal(before.EligibleExperts + 1, after.EligibleExperts);
        Assert.Equal(after, (await operations.GetAnalyticsAsync()).Metrics);

        var categoryName = "Snapshot-only catalogue";
        var primarySkill = await db.Skills.AsNoTracking().SingleAsync(s => s.Id == fixture.Skill);
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Skills.Add(new Skill { NameEn = categoryName, NameAr = categoryName, Slug = "snapshot-" + Guid.NewGuid().ToString("N"),
                Status = PublicationStatus.Published, SubCategory = new SubCategory
                {
                    NameEn = categoryName, NameAr = categoryName, Slug = "snapshot", IsActive = true,
                    Category = new Category { NameEn = categoryName, NameAr = categoryName, Slug = "snapshot-" + Guid.NewGuid().ToString("N"), IsActive = false }
                } });
            await db.SaveChangesAsync();
            Assert.Equal(after.PublishedSkills, (await operations.GetDashboardAsync()).Metrics.PublishedSkills);
            await tx.RollbackAsync();
        }
        db.ChangeTracker.Clear();

        var day = clock.Now.UtcDateTime.Date.AddDays(1);
        await fixture.PrepareBookingTestAsync(day);
        var booking = await scope.ServiceProvider.GetRequiredService<ExpertBookingService>().ConfirmAsync(fixture.Other,
            new ExpertBookingInput { ExpertId = fixture.OwnerId, SkillId = primarySkill.Id, Start = day.AddHours(9),
                ConfirmationKey = Guid.NewGuid(), AcceptPolicy = true }, default);
        Assert.True(booking.Id.HasValue, booking.Error);

        var rows = Enumerable.Range(0, 23).Select(i => new LearningRequest { LearnerId = fixture.Other,
            TeacherId = fixture.OwnerId, SkillId = primarySkill.Id, Status = RequestStatus.Declined, Message = requestSecret,
            CreatedAtUtc = clock.Now.UtcDateTime.AddMinutes(-i) }).ToArray();
        db.LearningRequests.AddRange(rows);
        var peer = new LearningSession { LearningRequest = new LearningRequest {
            LearnerId = fixture.Other, TeacherId = fixture.OwnerId, SkillId = primarySkill.Id, Status = RequestStatus.Accepted,
            Message = requestSecret }, StartsAt = day.AddHours(14), DurationMinutes = 40, Status = SessionStatus.Scheduled,
            MeetingJoinUrl = "https://meet.jit.si/" + roomSecret, MeetingProviderId = roomSecret };
        db.LearningSessions.Add(peer);
        var planId = await db.Plans.Where(p => p.Code == SubscriptionTerms.Plus).Select(p => p.Id).SingleAsync();
        db.Payments.AddRange(Enumerable.Range(0, 23).Select(i => new Payment {
            Subscription = new Subscription { UserId = fixture.Other, PlanId = planId, Status = SubscriptionStatus.Pending,
                StartsAtUtc = day, EndsAtUtc = day.AddMonths(1) }, Provider = SimulatedPaymentGateway.ProviderName,
            ProviderReference = "ops-test-" + reviewerId.ToString("N") + "-" + i, Amount = 1m, Status = PaymentStatus.Pending }));
        var path = new CareerPath { UserId = fixture.Other, Title = "Synthetic operations path", Status = CareerPathStatus.Completed };
        db.CareerPaths.Add(path);
        await db.SaveChangesAsync();

        db.Messages.Add(new Message { LearningRequestId = rows[0].Id, SenderId = fixture.Other, Body = "DO_NOT_RENDER_CHAT_12C" });
        var bookedSessionId = await db.Set<ExpertBooking>().Where(b => b.Id == booking.Id).Select(b => b.LearningSessionId).SingleAsync();
        db.Reviews.AddRange(
            new Review { LearningSessionId = peer.Id, ReviewerId = fixture.Other, ReviewedUserId = fixture.OwnerId, Rating = 4, Comment = "Peer review probe" },
            new Review { LearningSessionId = bookedSessionId, ReviewerId = fixture.Other, ReviewedUserId = fixture.OwnerId, Rating = 5, Comment = "Expert review probe" });
        await db.SaveChangesAsync();

        for (var i = 0; i < 20; i++)
            db.Reviews.Add(new Review
            {
                LearningSession = new LearningSession { LearningRequestId = peer.LearningRequestId, Status = SessionStatus.Completed,
                    StartsAt = day.AddDays(-i - 1), CompletedAtUtc = day.AddDays(-i - 1).AddMinutes(40), DurationMinutes = 40 },
                ReviewerId = fixture.Other, ReviewedUserId = fixture.OwnerId, Rating = 4,
                CreatedAtUtc = clock.Now.UtcDateTime.AddMinutes(-i - 1)
            });
        await db.SaveChangesAsync();
        var requestsUrl = root + "operations.html?kind=Requests&status=2&search=Synthetic";
        var first = await admin.GetStringAsync(requestsUrl);
        var second = await admin.GetStringAsync(requestsUrl + "&page=2");
        Assert.Equal(20, Regex.Matches(first, "data-operation-id=").Count);
        Assert.Equal(3, Regex.Matches(second, "data-operation-id=").Count);
        Assert.Contains("page=2", first);
        Assert.Contains("page=1", second);
        Assert.DoesNotContain(requestSecret, first);
        Assert.DoesNotContain("DO_NOT_RENDER_CHAT_12C", first);
        var peerHtml = await admin.GetStringAsync(root + "operations.html?kind=PeerSessions");
        Assert.Contains($"data-operation-id=\"{peer.Id}\"", peerHtml);
        Assert.DoesNotContain(roomSecret, peerHtml);
        Assert.DoesNotContain("meet.jit.si", peerHtml);
        var expertHtml = await admin.GetStringAsync(root + "operations.html?kind=ExpertBookings");
        Assert.Contains($"data-operation-id=\"{booking.Id}\"", expertHtml);
        Assert.DoesNotContain("meet.jit.si", expertHtml);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(root + "operations.html")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(root + "operations.html")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(root + "operations.html?kind=99")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.PostAsync(root + "operations.html", new FormUrlEncodedContent([]))).StatusCode);
        var payments = await operations.GetPaymentsAsync("ops-test-" + reviewerId.ToString("N"), PaymentStatus.Pending, null, 2);
        Assert.Equal(23, payments.Page.Total);
        Assert.Equal(3, payments.Payments.Count);
        var subs = await operations.GetSubscriptionsAsync("Synthetic other", SubscriptionStatus.Pending, null, 2);
        Assert.Equal(23, subs.Page.Total);
        Assert.Equal(3, subs.Subscriptions.Count);
        Assert.Contains("Page 2 / 2", await admin.GetStringAsync(root + "transactions.html?search=ops-test-&status=Pending&page=2"));
        Assert.Contains("Page 2 / 2", await admin.GetStringAsync(root + "manage-subscriptions.html?search=Synthetic%20other&status=Pending&page=2"));
        var expertReviews = await operations.GetReviewsAsync(expert: true);
        var peerReviews = await operations.GetReviewsAsync(expert: false);
        Assert.Contains(expertReviews.Reviews, r => r.Expert && r.Comment == "Expert review probe");
        Assert.Contains(peerReviews.Reviews, r => !r.Expert && r.Comment == "Peer review probe");
        Assert.DoesNotContain(expertReviews.Reviews, r => !r.Expert);
        Assert.DoesNotContain(peerReviews.Reviews, r => r.Expert);
        var expertReviewPage = await admin.GetStringAsync(root + "manage-reviews.html?expert=true");
        Assert.Contains("Expert review probe", expertReviewPage);
        Assert.DoesNotContain("Peer review probe", expertReviewPage);
        var peerPageTwo = await operations.GetReviewsAsync(expert: false, page: 2);
        Assert.Equal(21, peerPageTwo.Page.Total);
        Assert.Single(peerPageTwo.Reviews);
        Assert.Contains("Page 2 / 2", await admin.GetStringAsync(root + "manage-reviews.html?expert=false&page=2"));
        var metrics = (await operations.GetDashboardAsync()).Metrics;
        Assert.Equal(after.CompletedPaths + 1, metrics.CompletedPaths);
        Assert.Equal(metrics, (await operations.GetAnalyticsAsync()).Metrics);

        await fixture.CreateChatOutsiderAsync(); // Active Basic member without any paid entitlement.
        clock.Now = new DateTimeOffset(day.AddHours(9).AddMinutes(40));
        Assert.True(await scope.ServiceProvider.GetRequiredService<PeerSessionService>()
            .CompleteDueSessionAsync(await db.Set<ExpertBooking>().Where(x => x.Id == booking.Id)
                .Select(x => x.Session.LearningRequestId).SingleAsync(), bookedSessionId, default, expert: true));
        // Compare the application projections to SQL over the persisted rows, including both sides of Jordan midnight.
        var jordanDate = JordanTime.Local(clock.Now).Date;
        var midnightUtc = DateTime.SpecifyKind(jordanDate.AddHours(-3), DateTimeKind.Utc);
        var ownerSubscription = await db.Subscriptions.Where(s => s.UserId == fixture.OwnerId).Select(s => s.Id).SingleAsync();
        foreach (var (offset, amount, state) in new[]
        {
            (-1, 12.25m, PaymentStatus.Paid), (1, 15.75m, PaymentStatus.Paid), (2, 99m, PaymentStatus.Failed)
        })
            db.Payments.Add(new Payment
            {
                SubscriptionId = ownerSubscription, Provider = SimulatedPaymentGateway.ProviderName,
                ProviderReference = Guid.NewGuid().ToString("N"), Currency = "USD", Amount = amount,
                Status = state, CreatedAtUtc = midnightUtc.AddMinutes(offset)
            });
        db.CareerPaths.AddRange(
            new CareerPath { UserId = fixture.OwnerId, Title = "Synthetic active reporting path", Status = CareerPathStatus.Active },
            new CareerPath { UserId = fixture.Other, Title = "Synthetic archived reporting path", Status = CareerPathStatus.Archived });
        await db.SaveChangesAsync();

        Task<int> Count(FormattableString sql) => db.Database.SqlQuery<int>(sql).SingleAsync();
        var now = clock.Now.UtcDateTime;
        var memberCount = await Count($"""
            SELECT COUNT(*) AS Value FROM dbo.AspNetUsers u
            WHERE EXISTS (SELECT 1 FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id=ur.RoleId
                WHERE ur.UserId=u.Id AND r.NormalizedName='MEMBER')
              AND NOT EXISTS (SELECT 1 FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id=ur.RoleId
                WHERE ur.UserId=u.Id AND r.NormalizedName='ADMIN')
            """);
        var plusCount = await Count($"""
            SELECT COUNT(DISTINCT s.UserId) AS Value FROM dbo.Subscriptions s JOIN dbo.Plans p ON p.Id=s.PlanId
            WHERE p.Code='PLUS' AND s.Status={(int)SubscriptionStatus.Active} AND s.StartsAtUtc<={now} AND s.EndsAtUtc>{now}
              AND EXISTS (SELECT 1 FROM dbo.Payments a WHERE a.SubscriptionId=s.Id AND a.Status={(int)PaymentStatus.Paid} AND a.Amount>0)
            """);
        var skillsCount = await Count($"""
            SELECT COUNT(*) AS Value FROM dbo.Skills s JOIN dbo.SubCategories b ON b.Id=s.SubCategoryId
            JOIN dbo.Categories c ON c.Id=b.CategoryId WHERE s.Status={(int)PublicationStatus.Published} AND b.IsActive=1 AND c.IsActive=1
            """);
        var eligibleExperts = await Count($"""
            SELECT COUNT(DISTINCT a.UserId) AS Value FROM dbo.ExpertApplications a JOIN dbo.AspNetUsers u ON a.UserId=u.Id
            JOIN dbo.Skills s ON s.Id=a.SkillId JOIN dbo.SubCategories b ON b.Id=s.SubCategoryId JOIN dbo.Categories c ON c.Id=b.CategoryId
            WHERE a.Status={(int)ExpertApplicationStatus.Approved} AND u.Status={(int)AccountStatus.Active}
              AND u.EmailConfirmed=1 AND u.IsProfileComplete=1 AND b.IsActive=1 AND c.IsActive=1 AND s.Status={(int)PublicationStatus.Published}
              AND EXISTS (SELECT 1 FROM dbo.UserSkills us WHERE us.UserId=a.UserId AND us.SkillId=a.SkillId AND us.Intent={(int)SkillIntent.Teach})
              AND EXISTS (SELECT 1 FROM dbo.Subscriptions sub JOIN dbo.Plans p ON p.Id=sub.PlanId
                  WHERE sub.UserId=u.Id AND p.Code='PLUS' AND sub.Status={(int)SubscriptionStatus.Active} AND sub.StartsAtUtc<={now} AND sub.EndsAtUtc>{now}
                  AND EXISTS (SELECT 1 FROM dbo.Payments pay WHERE pay.SubscriptionId=sub.Id AND pay.Status={(int)PaymentStatus.Paid} AND pay.Amount>0))
            """);
        Task<decimal> Revenue(DateTime from, DateTime until) => db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM(p.Amount),0) AS Value FROM dbo.Payments p
            WHERE p.Status={(int)PaymentStatus.Paid} AND p.Provider={SimulatedPaymentGateway.ProviderName} AND p.Currency='USD'
            AND p.CreatedAtUtc>={from} AND p.CreatedAtUtc<{until}
            """).SingleAsync();
        Task<int> PathCount(CareerPathStatus state) => Count($"SELECT COUNT(*) AS Value FROM dbo.CareerPaths WHERE Status={(int)state}");
        Task<int> ReviewCount(bool expert) => Count($"""
            SELECT COUNT(*) AS Value FROM dbo.Reviews r JOIN dbo.LearningSessions s ON s.Id=r.LearningSessionId
            JOIN dbo.LearningRequests l ON l.Id=s.LearningRequestId WHERE l.IsExpertBooking={expert}
            """);
        var expected = new AdminMetrics(memberCount, skillsCount, eligibleExperts, plusCount,
            await PathCount(CareerPathStatus.Active), await PathCount(CareerPathStatus.Completed), await PathCount(CareerPathStatus.Archived),
            await Count($"SELECT COUNT(*) AS Value FROM dbo.LearningSessions"),
            await Count($"SELECT COUNT(*) AS Value FROM dbo.LearningSessions WHERE Status={(int)SessionStatus.Completed}"),
            await Revenue(DateTime.UnixEpoch, DateTime.MaxValue));
        var dashboard = await operations.GetDashboardAsync();
        var analytics = await operations.GetAnalyticsAsync();
        Assert.Equal(expected, dashboard.Metrics);
        Assert.Equal(expected, analytics.Metrics);
        Assert.Equal(1, dashboard.Charts.BasicMembers);
        Assert.Equal(2, dashboard.Charts.PlusMembers);
        Assert.Contains(dashboard.Charts.Sessions, series => series.Expert && series.Completed == 1);
        await fixture.SuspendOwnerAsync();
        Assert.Equal(0, (await operations.GetDashboardAsync()).Metrics.EligibleExperts);
        await db.Users.Where(u => u.Id == fixture.OwnerId).ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, AccountStatus.Active));
        Assert.Equal(await ReviewCount(false), analytics.PeerReviews);
        Assert.Equal(await ReviewCount(true), analytics.ExpertReviews);
        var expectedRequests = await Count($"SELECT COUNT(*) AS Value FROM dbo.LearningRequests WHERE SkillId={primarySkill.Id} AND IsExpertBooking=0");
        Assert.Equal(expectedRequests, analytics.PopularSkills.Single(s => s.Skill == primarySkill.NameEn).Requests);
        var beforeMidnight = await Revenue(midnightUtc.AddDays(-1), midnightUtc);
        var afterMidnight = await Revenue(midnightUtc, midnightUtc.AddDays(1));
        Assert.Equal(beforeMidnight, dashboard.Charts.Revenue.Single(point => point.Day == jordanDate.AddDays(-1)).Value);
        Assert.Equal(afterMidnight, dashboard.Charts.Revenue.Single(point => point.Day == jordanDate).Value);
        var reportHtml = await admin.GetStringAsync(root + "reports.html");
        Assert.Contains("Reviews by learning type", reportHtml);
        Assert.DoesNotContain(requestSecret, reportHtml);
        Assert.DoesNotContain(roomSecret, reportHtml);
        if (Environment.GetEnvironmentVariable("SKILLSWAP_13G_EVIDENCE") is { Length: > 0 } evidence)
        {
            await File.WriteAllTextAsync(evidence, System.Text.Json.JsonSerializer.Serialize(new
            {
                Expected = expected, Dashboard = dashboard.Metrics, Reports = analytics.Metrics,
                analytics.PeerReviews, analytics.ExpertReviews, ExpectedRequests = expectedRequests,
                BeforeMidnight = beforeMidnight, AfterMidnight = afterMidnight,
                dashboard.Charts.BasicMembers, dashboard.Charts.PlusMembers, dashboard.Charts.Sessions
            }));
        }
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_12D_BROWSER_SCRIPT")))
        {
            var adminApplication = await db.ExpertApplications.Where(a => a.UserId == fixture.OwnerId)
                .Select(a => a.Id).FirstAsync();
            var memberQuery = "?id=" + fixture.Other;
            var pages = new Dictionary<string, string>
            {
                ["Dashboard"] = "dashboard.html", ["Users"] = "manage-users.html",
                ["MemberDetails"] = "user-details.html" + memberQuery, ["EditMember"] = "edit-user.html" + memberQuery,
                ["Categories"] = "manage-categories.html", ["Skills"] = "manage-skills.html",
                ["EditSkill"] = "add-edit-skill.html?id=" + primarySkill.Id, ["AddSkill"] = "add-edit-skill.html",
                ["ExpertApplications"] = "expert-applications.html", ["ExpertApplication"] = "expert-application.html?id=" + adminApplication,
                ["Plans"] = "plans.html", ["Subscriptions"] = "manage-subscriptions.html",
                ["Transactions"] = "transactions.html", ["Reviews"] = "manage-reviews.html",
                ["Operations"] = "operations.html?kind=PeerSessions", ["Settlements"] = "expert-settlement.html",
                ["SettlementDetails"] = "expert-settlement.html?bookingId=" + booking.Id,
                ["Reports"] = "reports.html", ["AdminProfile"] = "admin-profile.html"
            };
            using var oldSuccess = await admin.GetAsync(root + "skill-saved.html");
            Assert.Equal(root + "manage-skills.html", oldSuccess.Headers.Location?.OriginalString);
            using var oldLogin = await admin.GetAsync(root + "admin-login.html");
            Assert.Equal("/login.html", oldLogin.Headers.Location?.OriginalString);
            await CaptureExpertAsync(admin, root, System.Text.Json.JsonSerializer.Serialize(pages), "Admin", "SKILLSWAP_12D_BROWSER_SCRIPT");
        }
        else if (browser)
        {
            await CaptureExpertAsync(admin, root + "dashboard.html", "", "Dashboard", "SKILLSWAP_12C_BROWSER_SCRIPT");
            await CaptureExpertAsync(admin, requestsUrl, "", "Operations", "SKILLSWAP_12C_BROWSER_SCRIPT");
            await CaptureExpertAsync(admin, root + "reports.html", "", "Reports", "SKILLSWAP_12C_BROWSER_SCRIPT");
            await CaptureExpertAsync(admin, root + "manage-categories.html", "", "Categories", "SKILLSWAP_12C_BROWSER_SCRIPT");
        }
    }


    [AcademicAcceptanceSqlFact]
    public async Task Phase12B1_status_audit_is_authorized_atomic_and_safe_under_concurrency()
    {
        var clock = new ExpertSessionClock { Now = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero) };
        await using var fixture = await Fixture.CreateAsync(ready: false, clock: clock, academic: true, academicAcceptance: true);
        using var admin = fixture.AdminClient();
        using var member = fixture.Client(fixture.Other);
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var id = fixture.Other;
        var administrator = Guid.Parse(admin.DefaultRequestHeaders.GetValues("X-Synthetic-Admin").Single());
        var editUrl = $"/Admin/admin-html/edit-user.html?id={id}";
        var detailsUrl = $"/Admin/admin-html/user-details.html?id={id}";
        var html = await admin.GetStringAsync(editUrl);
        var token = Field(html, "__RequestVerificationToken");
        var version = Field(html, "Version");
        var reason = "Documented status transition <test>";
        Task<ApplicationUser> State() => db.Users.AsNoTracking().SingleAsync(user => user.Id == id);
        Task<List<MemberAccountStatusHistory>> History() => db.MemberAccountStatusHistory.AsNoTracking()
            .Where(item => item.MemberId == id).OrderBy(item => item.Id).ToListAsync();
        Task<HttpResponseMessage> Change(AccountStatus status, string note, string stamp, string csrf, HttpClient client) =>
            client.PostAsync("/Admin/users/status", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Id"] = id.ToString(), ["Status"] = ((int)status).ToString(), ["Version"] = stamp,
                ["Reason"] = note, ["__RequestVerificationToken"] = csrf,
                ["AdministratorId"] = id.ToString(), ["PreviousStatus"] = "2", ["ChangedAtUtc"] = "2000-01-01"
            }));

        var initial = await State();
        Assert.Empty(await History());
        using (var forbidden = await member.GetAsync(detailsUrl))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using (var forbiddenPost = await Change(AccountStatus.Suspended, reason, version, token, member))
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenPost.StatusCode);
        using (var noToken = await Change(AccountStatus.Suspended, reason, version, "", admin))
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        foreach (var invalid in new[] { "    short     ", new string('x', 1001) })
        {
            using var bad = await Change(AccountStatus.Suspended, invalid, version, token, admin);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        using (var badStatus = await Change((AccountStatus)99, reason, version, token, admin))
            Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);
        Assert.Equal(initial.SecurityStamp, (await State()).SecurityStamp);

        var duplicate = await Task.WhenAll(Change(AccountStatus.Suspended, reason, version, token, admin),
            Change(AccountStatus.Suspended, reason, version, token, admin));
        foreach (var response in duplicate)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            response.Dispose();
        }
        var suspended = await State();
        Assert.Equal(AccountStatus.Suspended, suspended.Status);
        Assert.NotEqual(initial.SecurityStamp, suspended.SecurityStamp);
        var recorded = Assert.Single(await History());
        Assert.Equal(AccountStatus.Active, recorded.PreviousStatus);
        Assert.Equal(AccountStatus.Suspended, recorded.NewStatus);
        Assert.Equal(reason, recorded.Reason);
        Assert.Equal(administrator, recorded.AdministratorId);
        Assert.Equal(clock.Now.UtcDateTime, recorded.ChangedAtUtc);
        using (var blocked = await member.GetAsync("/career-path.html"))
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        var details = await admin.GetStringAsync(detailsUrl);
        Assert.Contains("Account status history", details);
        Assert.Contains("Documented status transition &lt;test&gt;", details);
        Assert.Contains("Synthetic reviewer", details);

        version = Field(await admin.GetStringAsync(editUrl), "Version");
        clock.Now = clock.Now.AddMinutes(5);
        fixture.Failure.FailStatusHistoryAfterSave = true;
        using (var rolledBack = await Change(AccountStatus.Active, "Attempt that must roll back", version, token, admin))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, rolledBack.StatusCode);
        var afterFailure = await State();
        Assert.Equal(suspended.Status, afterFailure.Status);
        Assert.Equal(suspended.SecurityStamp, afterFailure.SecurityStamp);
        Assert.Equal(suspended.ConcurrencyStamp, afterFailure.ConcurrencyStamp);
        Assert.Single(await History());

        var racing = await Task.WhenAll(Change(AccountStatus.Active, "Restore the member account", version, token, admin),
            Change(AccountStatus.Closed, "Close the member account", version, token, admin));
        Assert.Single(racing, response => response.StatusCode == HttpStatusCode.Redirect);
        Assert.Single(racing, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in racing) response.Dispose();
        var finalState = await State();
        var history = await History();
        Assert.Equal(2, history.Count);
        Assert.Equal(AccountStatus.Suspended, history[1].PreviousStatus);
        Assert.Equal(finalState.Status, history[1].NewStatus);
        Assert.Equal(clock.Now.UtcDateTime, history[1].ChangedAtUtc);
        Assert.NotEqual(suspended.SecurityStamp, finalState.SecurityStamp);
    }

    [AcademicAcceptanceSqlFact]
    public async Task Phase12B_admin_security_plan_fields_and_catalogue_are_enforced_in_SQL_Server()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false, academic: true, academicAcceptance: true);
        using var admin = fixture.AdminClient();
        using var member = fixture.Client();
        using var visitor = fixture.Visitor();
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var reviewer = Guid.Parse(admin.DefaultRequestHeaders.GetValues("X-Synthetic-Admin").Single());
        var adminRole = await db.Roles.Where(r => r.NormalizedName == "ADMIN").Select(r => r.Id).SingleAsync();
        const string root = "/Admin/admin-html/";
        var routes = new[] { "dashboard.html", "manage-users.html", "manage-skills.html", "manage-categories.html",
            "plans.html", "reports.html", "expert-applications.html", "expert-settlement.html", "admin-profile.html" };

        foreach (var route in routes)
        {
            using var anon = await visitor.GetAsync(root + route);
            using var forbidden = await member.GetAsync(root + route);
            using var allowed = await admin.GetAsync(root + route);
            Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        var profile = await admin.GetStringAsync(root + "admin-profile.html");
        Assert.Contains("Synthetic reviewer", profile);
        Assert.DoesNotContain("admin@example.test", profile);
        Assert.Contains("action=\"/account/logout\"", profile);
        using (var rejected = await admin.PostAsync("/account/logout", new FormUrlEncodedContent([])))
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var csrf = Field(profile, "__RequestVerificationToken");
        using (var logout = await admin.PostAsync("/account/logout", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = csrf })))
        {
            Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
            Assert.Equal("/home.html", logout.Headers.Location?.OriginalString);
        }

        await db.Users.Where(u => u.Id == reviewer).ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, false));
        using (var unconfirmed = await admin.GetAsync(root + "dashboard.html"))
            Assert.Equal(HttpStatusCode.Forbidden, unconfirmed.StatusCode);
        await db.Users.Where(u => u.Id == reviewer).ExecuteUpdateAsync(s =>
            s.SetProperty(u => u.EmailConfirmed, true).SetProperty(u => u.Status, AccountStatus.Suspended));
        using (var suspended = await admin.GetAsync(root + "dashboard.html"))
            Assert.Equal(HttpStatusCode.Forbidden, suspended.StatusCode);
        await db.Users.Where(u => u.Id == reviewer).ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, AccountStatus.Active));
        await db.UserRoles.Where(r => r.UserId == reviewer && r.RoleId == adminRole).ExecuteDeleteAsync();
        using (var staleRole = await admin.GetAsync(root + "expert-applications.html"))
            Assert.Equal(HttpStatusCode.Forbidden, staleRole.StatusCode);
        using (var staleRoleDashboard = await admin.GetAsync(root + "dashboard.html"))
            Assert.Equal(HttpStatusCode.Forbidden, staleRoleDashboard.StatusCode);
        db.UserRoles.Add(new() { UserId = reviewer, RoleId = adminRole });
        await db.SaveChangesAsync();

        await db.Users.Where(u => u.Id == fixture.Other).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsProfileComplete, false));
        var filtered = await admin.GetStringAsync(root + "manage-users.html?filter=incomplete&search=Synthetic");
        Assert.Contains("Synthetic other member", filtered);
        Assert.DoesNotContain("Synthetic expert candidate", filtered);

        var oldPlan = await db.Plans.AsNoTracking().SingleAsync(p => p.Code == SubscriptionTerms.Plus);
        try
        {
            using var updated = await admin.PostAsync("/Admin/plans/save", new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = csrf, ["Id"] = oldPlan.Id.ToString(),
                    ["MonthlyPrice"] = "15.99", ["YearlyPrice"] = "159.99", ["MonthlyExpertCredits"] = "999",
                    ["ExpertSessionMinutes"] = "1", ["AdditionalExpertPrice"] = "0.01", ["IsActive"] = "false",
                    ["ExpertSharePercent"] = "0", ["PlatformSharePercent"] = "100"
                }));
            Assert.Equal(HttpStatusCode.Redirect, updated.StatusCode);
            var actual = await db.Plans.AsNoTracking().SingleAsync(p => p.Id == oldPlan.Id);
            Assert.Equal(15.99m, actual.MonthlyPrice);
            Assert.Equal(159.99m, actual.YearlyPrice);
            Assert.Equal(oldPlan.MonthlyExpertCredits, actual.MonthlyExpertCredits);
            Assert.Equal(oldPlan.ExpertSessionMinutes, actual.ExpertSessionMinutes);
            Assert.Equal(oldPlan.AdditionalExpertPrice, actual.AdditionalExpertPrice);
            Assert.Equal(oldPlan.ExpertSharePercent, actual.ExpertSharePercent);
            Assert.Equal(oldPlan.IsActive, actual.IsActive);
        }
        finally
        {
            await db.Plans.Where(p => p.Id == oldPlan.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.MonthlyPrice, oldPlan.MonthlyPrice).SetProperty(p => p.YearlyPrice, oldPlan.YearlyPrice));
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        var catalogue = scope.ServiceProvider.GetRequiredService<CatalogueService>();
        var suffix = Guid.NewGuid().ToString("N");
        var category = new CategoryFormViewModel { NameEn = "Sample " + suffix, NameAr = "تصنيف تجريبي", Slug = "ignored" };
        Assert.True(await catalogue.SaveCategoryAsync(category));
        var savedCategory = await db.Categories.SingleAsync(c => c.NameEn == category.NameEn);
        Assert.Equal(category.NameAr, savedCategory.NameAr);
        Assert.Equal("sample-" + suffix, savedCategory.Slug);
        var sub = new SubCategoryFormViewModel { CategoryId = savedCategory.Id, NameEn = "Sample subgroup", NameAr = "تصنيف فرعي" };
        Assert.True(await catalogue.SaveSubCategoryAsync(sub));
        var savedSub = await db.SubCategories.SingleAsync(s => s.CategoryId == savedCategory.Id);
        Assert.Equal(sub.NameAr, savedSub.NameAr);
        var form = new SkillFormViewModel { NameEn = "Sample " + suffix, NameAr = "مهارة تجريبية",
            SubCategoryId = savedSub.Id, Description = "Practice a sample learning outcome." };
        Assert.Equal("Success", await catalogue.SaveSkillAsync(form));
        var skill = await db.Skills.SingleAsync(s => s.SubCategoryId == savedSub.Id);
        Assert.Equal(form.NameAr, skill.NameAr);
        Assert.Equal(PublicationStatus.Draft, skill.Status);
        Assert.True(await catalogue.ToggleSkillArchiveAsync(skill.Id));
        form.Id = skill.Id;
        form.Status = PublicationStatus.Published;
        Assert.Equal("RestoreAsDraft", await catalogue.SaveSkillAsync(form));
        Assert.True(await catalogue.ToggleSkillArchiveAsync(skill.Id));
        Assert.Equal(PublicationStatus.Draft, skill.Status);
        form.NameEn = "Renamed";
        Assert.Equal("Success", await catalogue.SaveSkillAsync(form));
        Assert.Equal("sample-" + suffix, skill.Slug);
        Assert.Equal(PublicationStatus.Published, skill.Status);
        await transaction.RollbackAsync();
    }

    [AcademicAcceptanceSqlFact]
    public async Task Academic_progress_and_replacement_share_the_sql_user_lock_in_both_orders()
    {
        var clock = new ExpertSessionClock { Now = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero) };
        await using var fixture = await Fixture.CreateAsync(ready: false, clock: clock, academic: true,
            academicHandler: new AcademicOllamaStub { IncludePlus = true }, academicAcceptance: true);
        using var client = fixture.Client();
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<AcademicPathGenerationService>();
        var token = Field(await client.GetStringAsync("/career-path-setup.html"), "__RequestVerificationToken");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;

        async Task<Guid> Generate()
        {
            using var response = await client.PostAsync("/career-path/generate", new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token, ["CategoryId"] = "1", ["SubCategoryId"] = "1",
                    ["Level"] = "Beginner", ["WeeklyHours"] = "4", ["KnownSkillIds"] = "12",
                    ["Goal"] = "Build a web page."
                }), ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var url = new Uri(client.BaseAddress!, response.Headers.Location!);
            return Guid.Parse(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Query)["id"]!);
        }

        Task<CareerPath> Load(long id) => db.CareerPaths.AsNoTracking().Include(p => p.Steps).SingleAsync(p => p.Id == id, ct);
        var first = await service.AcceptAsync(fixture.OwnerId, await Generate(), null, false, ct);
        Assert.NotNull(first.PathId);
        var activeId = first.PathId.Value;

        await using var blocker = new SqlConnection(db.Database.GetConnectionString());
        await using var observer = new SqlConnection(db.Database.GetConnectionString());
        await blocker.OpenAsync(ct);
        await observer.OpenAsync(ct);
        var resource = $"SkillSwap:AcademicGeneration:{fixture.OwnerId:D}";

        async Task WaitForQueuedOperations(int expected)
        {
            await using var command = observer.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM sys.dm_tran_locks
                WHERE resource_database_id = DB_ID() AND resource_type = 'APPLICATION'
                  AND resource_description LIKE @resourcePrefix
                  AND request_status = 'WAIT' AND request_mode = 'X';
                """;
            command.Parameters.AddWithValue("@resourcePrefix", $"%{resource[..32]}%");
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(TimeSpan.FromMilliseconds(1500));
            try
            {
                while ((int)(await command.ExecuteScalarAsync(wait.Token))! != expected)
                    await Task.Delay(15, wait.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Assert.Fail($"SQL Server did not observe {expected} waiter(s) on the shared member lock.");
            }
        }

        foreach (var completionFirst in new[] { true, false })
        {
            clock.Now = clock.Now.AddMinutes(1);
            var expectedTime = clock.Now.UtcDateTime;
            var old = await Load(activeId);
            var stageId = old.Steps.Single(s => s.Order == 1).Id;
            var preview = await Generate();
            using var completionScope = fixture.Host.Services.CreateScope();
            using var replacementScope = fixture.Host.Services.CreateScope();
            var completionService = completionScope.ServiceProvider.GetRequiredService<AcademicPathGenerationService>();
            var replacementService = replacementScope.ServiceProvider.GetRequiredService<AcademicPathGenerationService>();
            Task<(long? CompletedPathId, bool Changed, string? Error)> Complete() =>
                completionService.CompleteStageAsync(fixture.OwnerId, stageId, ct);
            Task<(long? PathId, string? Error)> Replace() =>
                replacementService.AcceptAsync(fixture.OwnerId, preview, activeId, true, ct);

            await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync(ct);
            await using var command = blocker.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                    @LockOwner='Transaction', @LockTimeout=1000;
                SELECT @result;
                """;
            command.Parameters.AddWithValue("@resource", resource);
            Assert.Equal(0, (int)(await command.ExecuteScalarAsync(ct))!);

            Task<(long? CompletedPathId, bool Changed, string? Error)>? completion = null;
            Task<(long? PathId, string? Error)>? replacement = null;
            try
            {
                if (completionFirst) completion = Complete();
                else replacement = Replace();
                await WaitForQueuedOperations(1);
                if (completionFirst) replacement = Replace();
                else completion = Complete();
                await WaitForQueuedOperations(2);
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
                if (completion is not null) await completion;
                if (replacement is not null) await replacement;
            }

            var completed = await completion!;
            var replaced = await replacement!;
            Assert.Equal(completionFirst, completed.Changed);
            Assert.Equal(completionFirst ? null : "missing", completed.Error);
            Assert.Null(completed.CompletedPathId);
            Assert.Null(replaced.Error);
            Assert.NotNull(replaced.PathId);
            var archived = await Load(activeId);
            Assert.Equal(CareerPathStatus.Archived, archived.Status);
            Assert.Equal(expectedTime, archived.ArchivedAtUtc);
            var steps = archived.Steps.OrderBy(s => s.Order).ToArray();
            Assert.Equal(completionFirst
                ? new[] { ProgressStatus.Completed, ProgressStatus.Available, ProgressStatus.Locked }
                : new[] { ProgressStatus.Available, ProgressStatus.Locked, ProgressStatus.Locked },
                steps.Select(s => s.ProgressStatus));
            Assert.Equal(completionFirst ? expectedTime : (DateTime?)null, steps[0].CompletedAtUtc);
            Assert.All(steps.Skip(1), step => Assert.Null(step.CompletedAtUtc));
            Assert.Contains("Archived path", await client.GetStringAsync($"/learning-paths.html?id={activeId}", ct));

            activeId = replaced.PathId.Value;
            var activePaths = await db.CareerPaths.AsNoTracking().Where(p => p.UserId == fixture.OwnerId &&
                p.Status == CareerPathStatus.Active).Select(p => p.Id).ToListAsync(ct);
            Assert.Equal(new[] { activeId }, activePaths);
            var current = await Load(activeId);
            Assert.Equal(new[] { ProgressStatus.Available, ProgressStatus.Locked, ProgressStatus.Locked },
                current.Steps.OrderBy(s => s.Order).Select(s => s.ProgressStatus));
            Assert.All(current.Steps, step => Assert.Null(step.CompletedAtUtc));
        }
    }


    [AcademicAcceptanceSqlFact]
    public async Task Academic_progress_is_sequential_idempotent_and_preserves_history()
    {
        var clock = new ExpertSessionClock { Now = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero) };
        var browser = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_11C_BROWSER_SCRIPT"));
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: browser, clock: clock,
            academic: true, academicHandler: new AcademicOllamaStub(), academicAcceptance: true);
        using var member = fixture.Client();
        using var other = fixture.Client(fixture.Other);
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        const string timeline = "/career-path.html";
        const string history = "/learning-paths.html";
        var original = new CareerPath
        {
            UserId = fixture.OwnerId, Title = "Progress verification", Status = CareerPathStatus.Active,
            Steps = [
                new() { Order = 1, SkillId = 1, Title = "HTML & CSS", LearningOutcome = "Build an accessible page.", ProgressStatus = ProgressStatus.Available },
                new() { Order = 2, SkillId = 2, Title = "JavaScript", LearningOutcome = "Handle a button action." },
                new() { Order = 3, SkillId = 4, Title = "React", LearningOutcome = "Build a reusable component.", RequiredTier = AccessTier.Free }
            ]
        };
        var archived = new CareerPath
        {
            UserId = fixture.OwnerId, Title = "Archived example", Status = CareerPathStatus.Archived,
            Steps = [new() { Order = 1, SkillId = 1, ProgressStatus = ProgressStatus.Available }]
        };
        db.CareerPaths.AddRange(original, archived);
        await db.SaveChangesAsync();
        var stages = original.Steps.OrderBy(s => s.Order).ToArray();
        var initial = await member.GetStringAsync(timeline);
        var token = Field(initial, "__RequestVerificationToken");
        var otherToken = Field(await other.GetStringAsync(timeline), "__RequestVerificationToken");
        Task<HttpResponseMessage> Complete(HttpClient client, long id, string csrf, bool confirmed = true) =>
            client.PostAsync("/career-path/complete", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrf,
                ["id"] = id.ToString(),
                ["confirmed"] = confirmed.ToString()
            }));
        Task<CareerPathStep[]> ReadSteps() => db.CareerPathSteps.AsNoTracking()
            .Where(s => s.CareerPathId == original.Id).OrderBy(s => s.Order).ToArrayAsync();

        Assert.Contains("I have achieved this learning outcome.", initial);
        if (browser) await CaptureExpertAsync(member, timeline, timeline, "Start", "SKILLSWAP_11C_BROWSER_SCRIPT");
        using (var noAntiforgery = await Complete(member, stages[0].Id, ""))
            Assert.Equal(HttpStatusCode.BadRequest, noAntiforgery.StatusCode);
        using (var noConfirmation = await Complete(member, stages[0].Id, token, false))
            Assert.Contains("Confirm that you achieved", await member.GetStringAsync(noConfirmation.Headers.Location!));
        using (var foreign = await Complete(other, stages[0].Id, otherToken))
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using (var skipped = await Complete(member, stages[1].Id, token))
            Assert.Contains("Complete the previous stages first", await member.GetStringAsync(skipped.Headers.Location!));
        Assert.Null((await ReadSteps())[0].CompletedAtUtc);

        var firstAt = clock.Now.UtcDateTime;
        var concurrent = await Task.WhenAll(Complete(member, stages[0].Id, token), Complete(member, stages[0].Id, token));
        foreach (var response in concurrent)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            response.Dispose();
        }
        var afterFirst = await ReadSteps();
        Assert.Equal(new[] { ProgressStatus.Completed, ProgressStatus.Available, ProgressStatus.Locked },
            afterFirst.Select(s => s.ProgressStatus));
        Assert.Equal(firstAt, afterFirst[0].CompletedAtUtc);
        Assert.Contains("33%", await member.GetStringAsync(timeline));
        clock.Now = clock.Now.AddMinutes(5);
        using (var duplicate = await Complete(member, stages[0].Id, token))
            Assert.Equal(HttpStatusCode.Redirect, duplicate.StatusCode);
        Assert.Equal(firstAt, (await ReadSteps())[0].CompletedAtUtc);

        await db.Skills.Where(s => s.Id == stages[1].SkillId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, PublicationStatus.Draft));
        try
        {
            using var unavailable = await Complete(member, stages[1].Id, token);
            Assert.Contains("This skill is currently unavailable.", await member.GetStringAsync(unavailable.Headers.Location!));
            Assert.Null((await ReadSteps())[1].CompletedAtUtc);
        }
        finally
        {
            await db.Skills.Where(s => s.Id == stages[1].SkillId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, PublicationStatus.Published));
        }
        using (var second = await Complete(member, stages[1].Id, token))
            Assert.Contains("67%", await member.GetStringAsync(second.Headers.Location!));
        var subscription = await db.Subscriptions.AsNoTracking().SingleAsync(s => s.UserId == fixture.OwnerId);
        clock.Now = new DateTimeOffset(DateTime.SpecifyKind(subscription.EndsAtUtc, DateTimeKind.Utc));
        using (var expired = await Complete(member, stages[2].Id, token))
            Assert.Contains("Upgrade to Plus", await member.GetStringAsync(expired.Headers.Location!));
        Assert.Null((await ReadSteps())[2].CompletedAtUtc);

        await db.Subscriptions.Where(s => s.Id == subscription.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.EndsAtUtc, clock.Now.UtcDateTime.AddDays(1)));
        using var final = await Complete(member, stages[2].Id, token);
        var completedUrl = final.Headers.Location!.OriginalString;
        Assert.Contains($"completed={original.Id}", completedUrl);
        var finished = await member.GetStringAsync(completedUrl);
        Assert.Contains("100%", finished);
        Assert.Contains("Learning Path Completed", finished);
        Assert.DoesNotContain("timeline-assessment", finished);
        if (browser) await CaptureExpertAsync(member, completedUrl, completedUrl, "Completed", "SKILLSWAP_11C_BROWSER_SCRIPT");
        Assert.Contains("Progress verification", await member.GetStringAsync(timeline));
        using (var repeatedFinal = await Complete(member, stages[2].Id, token))
            Assert.Equal(completedUrl, repeatedFinal.Headers.Location?.OriginalString);
        Assert.Equal(CareerPathStatus.Completed, await db.CareerPaths.Where(p => p.Id == original.Id).Select(p => p.Status).SingleAsync());
        var saved = await member.GetStringAsync(history);
        Assert.Contains("Progress verification", saved);
        Assert.Contains("Archived example", saved);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(completedUrl)).StatusCode);
        using (var old = await Complete(member, archived.Steps.Single().Id, token))
            Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
    }


    [AcademicAcceptanceSqlFact]
    public async Task Academic_acceptance_is_owned_atomic_and_preserves_archived_progress()
    {
        var clock = new ExpertSessionClock { Now = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero) };
        var handler = new AcademicOllamaStub { IncludePlus = true };
        var browser = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_10E_BROWSER_SCRIPT"));
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: browser, clock: clock, academic: true,
            academicHandler: handler, academicAcceptance: true);
        using var basic = fixture.Client(fixture.Other);
        using var plus = fixture.Client();
        using var admin = fixture.AdminClient();
        const string setup = "/career-path-setup.html";
        const string saved = "/learning-paths.html";
        const string timeline = "/career-path.html";
        const string accept = "/career-path/accept";
        var basicToken = Field(await basic.GetStringAsync(setup), "__RequestVerificationToken");
        var plusToken = Field(await plus.GetStringAsync(setup), "__RequestVerificationToken");
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var entitlement = scope.ServiceProvider.GetRequiredService<PlusEntitlement>();
        Assert.False(await entitlement.HasAccessAsync(fixture.Other));
        Assert.True(await entitlement.HasAccessAsync(fixture.OwnerId));
        var empty = await basic.GetStringAsync(timeline);
        Assert.Contains("Generate My Learning Path", empty);
        Assert.Contains("timeline-empty-icon", empty);
        Assert.DoesNotContain("milestone-marker", empty);
        if (browser) await CaptureExpertAsync(basic, timeline, timeline, "Empty", "SKILLSWAP_10E_BROWSER_SCRIPT");

        async Task<(Guid Id, string Url)> Generate(HttpClient client, string token)
        {
            using var result = await client.PostAsync("/career-path/generate", Form(new()
            {
                ["__RequestVerificationToken"] = token, ["CategoryId"] = "1", ["SubCategoryId"] = "1",
                ["Level"] = "Beginner", ["WeeklyHours"] = "4", ["KnownSkillIds"] = "12",
                ["Goal"] = "Build a web page."
            }));
            Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
            var url = result.Headers.Location!.OriginalString;
            var id = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(new Uri("https://localhost"), url).Query)["id"];
            return (Guid.Parse(id!), url);
        }

        Task<HttpResponseMessage> Accept(HttpClient client, string token, Guid id, long? active = null, bool confirmed = false) =>
            client.PostAsync(accept, Form(new()
            {
                ["__RequestVerificationToken"] = token, ["id"] = id.ToString(), ["expectedActiveId"] = active?.ToString() ?? "",
                ["confirmReplacement"] = confirmed.ToString(), ["Title"] = "Untrusted title"
            }));
        static FormUrlEncodedContent Form(Dictionary<string, string> values) => new(values);
        Task<CareerPath> Active(Guid user) => db.CareerPaths.AsNoTracking().Include(p => p.Steps)
            .SingleAsync(p => p.UserId == user && p.Status == CareerPathStatus.Active);

        var first = await Generate(basic, basicToken);
        Assert.Contains("Accept &amp; Start Learning", await basic.GetStringAsync(first.Url));
        using (var rejected = await basic.PostAsync(accept, Form(new() { ["id"] = first.Id.ToString() })))
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using (var foreign = await Accept(plus, plusToken, first.Id))
            Assert.StartsWith("/career-path-preview.html", foreign.Headers.Location?.OriginalString);
        Assert.False(await db.CareerPaths.AnyAsync(p => p.SourcePreviewId == first.Id));

        var duplicates = await Task.WhenAll(Accept(basic, basicToken, first.Id), Accept(basic, basicToken, first.Id));
        Assert.Single(duplicates, r => r.Headers.Location?.OriginalString.StartsWith(timeline) == true);
        foreach (var result in duplicates) result.Dispose();
        var original = await Active(fixture.Other);
        Assert.Equal("Web foundations", original.Title);
        Assert.Equal("Beginner", original.CurrentLevel);
        Assert.Equal(4, original.WeeklyHours);
        Assert.Equal("Build a web page.", original.Goal);
        Assert.Contains("\"KnownSkillIds\":[12]", original.CataloguePreferencesJson);
        Assert.Equal(new[] { 1, 2, 4 }, original.Steps.OrderBy(s => s.Order).Select(s => s.SkillId));
        Assert.Equal(new[] { AccessTier.Free, AccessTier.Free, AccessTier.Plus },
            original.Steps.OrderBy(s => s.Order).Select(s => s.RequiredTier));
        Assert.Equal(1, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.Other));
        using (var nav = await basic.GetAsync("/learning-journey.html"))
            Assert.StartsWith(timeline, nav.Headers.Location?.OriginalString);
        var initialTimeline = await basic.GetStringAsync(timeline);
        Assert.Contains("Web foundations", initialTimeline);
        Assert.Contains("Build a web page.", initialTimeline);
        Assert.Contains("aria-valuenow=\"0\"", initialTimeline);
        Assert.Equal(2, Regex.Matches(initialTimeline, "data-status=\"locked\"").Count);
        Assert.Single(Regex.Matches(initialTimeline, "/career-path/start/"));
        Assert.Equal(2, Regex.Matches(initialTimeline, "timeline-start-disabled\" disabled").Count);
        Assert.Contains("This stage can be started once it is unlocked.", initialTimeline);
        Assert.Contains("data-progress-state=\"available\"><span class=\"progress-stat-value\">1</span>", initialTimeline);
        Assert.DoesNotContain("Simulate completing", initialTimeline);
        var byOrder = original.Steps.OrderBy(s => s.Order).ToArray();
        Assert.Equal(new[] { ProgressStatus.Available, ProgressStatus.Locked, ProgressStatus.Locked }, byOrder.Select(s => s.ProgressStatus));
        Assert.All(byOrder, stage => Assert.Null(stage.CompletedAtUtc));
        using (var initial = await basic.GetAsync($"/career-path/start/{byOrder[0].Id}"))
            Assert.Contains("/skill-partners.html?skillSlug=html-css", initial.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await basic.GetAsync($"/career-path/start/{byOrder[1].Id}")).StatusCode);
        Assert.True(initialTimeline.IndexOf($"id=\"stage-{byOrder[0].Id}\"", StringComparison.Ordinal) <
            initialTimeline.IndexOf($"id=\"stage-{byOrder[1].Id}\"", StringComparison.Ordinal));
        Assert.True(initialTimeline.IndexOf($"id=\"stage-{byOrder[1].Id}\"", StringComparison.Ordinal) <
            initialTimeline.IndexOf($"id=\"stage-{byOrder[2].Id}\"", StringComparison.Ordinal));
        await db.CareerPathSteps.Where(s => s.CareerPathId == original.Id && s.Order > 1)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProgressStatus, ProgressStatus.Available));
        using (var start = await basic.GetAsync($"/career-path/start/{byOrder[1].Id}"))
            Assert.Contains("/skill-partners.html?skillSlug=javascript", start.Headers.Location?.OriginalString);
        Assert.Contains("Learn JavaScript", await basic.GetStringAsync("/skill-partners.html?skillSlug=javascript"));
        using (var plusRequired = await basic.GetAsync($"/career-path/start/{byOrder[2].Id}"))
            Assert.StartsWith("/skill-details.html?slug=react", plusRequired.Headers.Location?.OriginalString);
        Assert.DoesNotContain("Learn React</h1>", await basic.GetStringAsync("/skill-partners.html?skillSlug=react"));
        Assert.Equal(HttpStatusCode.NotFound, (await plus.GetAsync($"/career-path/start/{byOrder[1].Id}")).StatusCode);
        Assert.Contains("Active path", await basic.GetStringAsync(saved));
        Assert.Equal(HttpStatusCode.NotFound, (await plus.GetAsync($"{saved}?id={original.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(saved)).StatusCode);

        var pending = await Generate(basic, basicToken);
        Assert.Contains("Archive my current path", await basic.GetStringAsync(pending.Url));
        using (var unconfirmed = await Accept(basic, basicToken, pending.Id, original.Id))
            Assert.StartsWith("/career-path-preview.html", unconfirmed.Headers.Location?.OriginalString);
        handler.Mode = "unavailable";
        using (var offline = await basic.PostAsync("/career-path/generate", Form(new()
        {
            ["__RequestVerificationToken"] = basicToken, ["CategoryId"] = "1", ["SubCategoryId"] = "1",
            ["Level"] = "Beginner", ["WeeklyHours"] = "4"
        })))
            Assert.Contains("The AI service is unavailable", await offline.Content.ReadAsStringAsync());
        Assert.Equal(original.Id, (await Active(fixture.Other)).Id);

        handler.Mode = "valid";
        var otherPending = await Generate(basic, basicToken);
        using (var regenerated = await basic.PostAsync("/career-path/regenerate", Form(new()
        {
            ["__RequestVerificationToken"] = basicToken, ["id"] = pending.Id.ToString(), ["lang"] = "en"
        })))
            Assert.StartsWith("/career-path-preview.html", regenerated.Headers.Location?.OriginalString);
        Assert.Equal(original.Id, (await Active(fixture.Other)).Id);
        var completeAt = clock.Now.UtcDateTime;
        await db.CareerPathSteps.Where(s => s.CareerPathId == original.Id && s.Order == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProgressStatus, ProgressStatus.Completed)
                .SetProperty(x => x.CompletedAtUtc, (DateTime?)completeAt));
        var progress = await basic.GetStringAsync(timeline);
        Assert.Contains("aria-valuenow=\"1\"", progress);
        Assert.Contains("aria-current=\"step\"", progress);
        if (browser) await CaptureExpertAsync(basic, timeline, timeline, "Timeline", "SKILLSWAP_10E_BROWSER_SCRIPT");
        var replacements = await Task.WhenAll(Accept(basic, basicToken, pending.Id, original.Id, true),
            Accept(basic, basicToken, otherPending.Id, original.Id, true));
        Assert.Single(replacements, r => r.Headers.Location?.OriginalString.StartsWith(timeline) == true);
        foreach (var result in replacements) result.Dispose();
        var replacement = await Active(fixture.Other);
        Assert.NotEqual(original.Id, replacement.Id);
        Assert.Equal(new[] { ProgressStatus.Available, ProgressStatus.Locked, ProgressStatus.Locked },
            replacement.Steps.OrderBy(s => s.Order).Select(s => s.ProgressStatus));
        Assert.All(replacement.Steps, s => Assert.Null(s.CompletedAtUtc));
        var archived = await db.CareerPaths.AsNoTracking().Include(p => p.Steps).SingleAsync(p => p.Id == original.Id);
        Assert.Equal(CareerPathStatus.Archived, archived.Status);
        Assert.Equal(completeAt, archived.ArchivedAtUtc);
        Assert.Equal(completeAt, archived.Steps.Single(s => s.Order == 1).CompletedAtUtc);
        Assert.Equal(ProgressStatus.Completed, archived.Steps.Single(s => s.Order == 1).ProgressStatus);
        Assert.Contains("Archived path", await basic.GetStringAsync($"{saved}?id={original.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await basic.GetAsync($"/career-path/start/{byOrder[1].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await plus.GetAsync($"{saved}?id={original.Id}")).StatusCode);

        var plusPreview = await Generate(plus, plusToken);
        using (var acceptedPlus = await Accept(plus, plusToken, plusPreview.Id))
            Assert.StartsWith(timeline, acceptedPlus.Headers.Location?.OriginalString);
        var firstPlusPath = await Active(fixture.OwnerId);
        Assert.Equal(new[] { ProgressStatus.Available, ProgressStatus.Locked, ProgressStatus.Locked },
            firstPlusPath.Steps.OrderBy(s => s.Order).Select(s => s.ProgressStatus));
        using (var initial = await plus.GetAsync($"/career-path/start/{firstPlusPath.Steps.Single(s => s.Order == 1).Id}"))
            Assert.Contains("/skill-partners.html?skillSlug=html-css", initial.Headers.Location?.OriginalString);
        var plusStage = firstPlusPath.Steps.Single(s => s.Order == 3);
        await db.CareerPathSteps.Where(s => s.Id == plusStage.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProgressStatus, ProgressStatus.Available));
        using (var start = await plus.GetAsync($"/career-path/start/{plusStage.Id}"))
            Assert.Contains("/skill-partners.html?skillSlug=react", start.Headers.Location?.OriginalString);
        Assert.Contains("Learn React", await plus.GetStringAsync("/skill-partners.html?skillSlug=react"));
        try
        {
            await db.Skills.Where(s => s.Id == plusStage.SkillId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, PublicationStatus.Draft));
            Assert.Contains("This skill is currently unavailable.", await plus.GetStringAsync(timeline));
            Assert.Equal(HttpStatusCode.NotFound, (await plus.GetAsync($"/career-path/start/{plusStage.Id}")).StatusCode);
        }
        finally
        {
            await db.Skills.Where(s => s.Id == plusStage.SkillId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, PublicationStatus.Published));
        }
        var changed = await Generate(plus, plusToken);
        var plusActive = (await Active(fixture.OwnerId)).Id;
        var originalTier = await db.Skills.Where(s => s.Id == 1).Select(s => s.AccessTier).SingleAsync();
        try
        {
            await db.Skills.Where(s => s.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccessTier, AccessTier.Plus));
            using var invalidated = await Accept(plus, plusToken, changed.Id, plusActive, true);
            Assert.StartsWith("/career-path-preview.html", invalidated.Headers.Location?.OriginalString);
            Assert.False(await db.CareerPaths.AnyAsync(p => p.SourcePreviewId == changed.Id));
            Assert.Equal(plusActive, (await Active(fixture.OwnerId)).Id);
        }
        finally
        {
            await db.Skills.Where(s => s.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccessTier, originalTier));
        }
        var expiring = await Generate(plus, plusToken);
        clock.Now = clock.Now.AddMinutes(31);
        using (var expired = await Accept(plus, plusToken, expiring.Id, (await Active(fixture.OwnerId)).Id, true))
            Assert.StartsWith("/career-path-preview.html", expired.Headers.Location?.OriginalString);
        Assert.Equal(plusPreview.Id, (await Active(fixture.OwnerId)).SourcePreviewId);
        var plusReplacement = await Generate(plus, plusToken);
        using (var accepted = await Accept(plus, plusToken, plusReplacement.Id, firstPlusPath.Id, true))
            Assert.StartsWith(timeline, accepted.Headers.Location?.OriginalString);
        var replacementPlusPath = await Active(fixture.OwnerId);
        Assert.Equal(new[] { ProgressStatus.Available, ProgressStatus.Locked, ProgressStatus.Locked },
            replacementPlusPath.Steps.OrderBy(s => s.Order).Select(s => s.ProgressStatus));
        Assert.All(replacementPlusPath.Steps, stage => Assert.Null(stage.CompletedAtUtc));
        Assert.Equal(CareerPathStatus.Archived, await db.CareerPaths.Where(p => p.Id == firstPlusPath.Id).Select(p => p.Status).SingleAsync());
    }

    [AcademicPathSqlFact]
    public async Task Academic_language_filter_keeps_language_skills_for_incidental_and_bilingual_goals()
    {
        var handler = new AcademicOllamaStub { Mode = "languages" };
        await using var fixture = await Fixture.CreateAsync(ready: false, academic: true, academicHandler: handler);
        using var client = fixture.Client();
        var token = Field(await client.GetStringAsync("/career-path-setup.html"), "__RequestVerificationToken");
        foreach (var (goal, includesArabic) in new[]
        {
            ("Use an English phrasebook while learning to talk with relatives in Amman.", true),
            ("Build bilingual conversation skills in English and Arabic.", true),
            ("Prepare for the IELTS exam.", false)
        })
        {
            using var result = await client.PostAsync("/career-path/generate", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["CategoryId"] = "4", ["SubCategoryId"] = "8",
                ["Level"] = "Beginner", ["WeeklyHours"] = "4", ["Goal"] = goal
            }));
            Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
            Assert.Contains(26, handler.LastLanguageCandidates);
            Assert.Contains(47, handler.LastLanguageCandidates);
            Assert.Equal(includesArabic, handler.LastLanguageCandidates.Contains(27));
        }
    }

    [Fact]
    public void Academic_prerequisite_registry_and_ordering_enforce_only_required_groups()
    {
        var catalogue = new Dictionary<string, int>
        {
            ["html-css"] = 100, ["javascript"] = 200, ["react"] = 300,
            ["responsive-web-design"] = 400, ["data-analysis"] = 500, ["sql-databases"] = 600,
            ["spreadsheet-fundamentals"] = 700, ["user-research"] = 800, ["ui-ux-design"] = 900,
            ["aspnet-core"] = 1000, ["csharp"] = 1100
        };
        var rules = AcademicPrerequisites.Resolve(catalogue, catalogue.Values.Where(id => id != 1100).ToHashSet(), "en");
        string? Check(int[] path, params int[] known) => AcademicPrerequisites.ValidateSequence(path, known, rules);
        Assert.NotNull(Check([100, 300, 200]));
        Assert.Null(Check([100, 200, 300]));
        Assert.NotNull(Check([300], 200));
        Assert.Null(Check([300], 100, 200));
        Assert.Null(Check([500], 600));
        Assert.Null(Check([500], 700));
        Assert.NotNull(Check([500]));
        Assert.Null(Check([800, 200]));
        Assert.NotNull(Check([1000]));
        Assert.Null(Check([1000], 1100));
        Assert.Throws<InvalidOperationException>(() => AcademicPrerequisites.ValidateRegistry([new("a", [["missing"]])]));
        Assert.Throws<InvalidOperationException>(() => AcademicPrerequisites.ValidateRegistry([new("a", [["b"]]), new("b", [["a"]])]));
    }

    [AcademicAcceptanceSqlFact]
    public async Task Academic_prerequisite_retry_and_acceptance_use_same_rules()
    {
        var handler = new AcademicOllamaStub { Mode = "prerequisite-retry", IncludePlus = true };
        await using var fixture = await Fixture.CreateAsync(ready: false, academic: true, academicHandler: handler,
            academicAcceptance: true, academicTimeout: 1);
        using var client = fixture.Client();
        var csrf = Field(await client.GetStringAsync("/career-path-setup.html"), "__RequestVerificationToken");
        Task<HttpResponseMessage> Generate() => client.PostAsync("/career-path/generate",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrf, ["CategoryId"] = "1", ["SubCategoryId"] = "1",
                ["Level"] = "Advanced", ["WeeklyHours"] = "4"
            }));
        using var generated = await Generate();
        Assert.Equal(HttpStatusCode.Redirect, generated.StatusCode);
        Assert.Contains("Skill 4 requires an earlier or known skill from [2]", handler.Feedback);
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.Set<AcademicPathGeneration>().SingleAsync(g => g.UserId == fixture.OwnerId);
        handler.Mode = "timeout";
        using var timeout = await Generate();
        Assert.Contains("Generation took too long", await timeout.Content.ReadAsStringAsync());
        Assert.Equal(1, await db.Set<AcademicPathGeneration>().CountAsync(g => g.UserId == fixture.OwnerId));
        var preview = System.Text.Json.JsonSerializer.Deserialize<AcademicPreviewData>(row.Payload!)!;
        row.Payload = System.Text.Json.JsonSerializer.Serialize(preview with
        {
            Path = preview.Path with { Stages = [preview.Path.Stages[0], new(3, "Create a responsive layout."), preview.Path.Stages[2], preview.Path.Stages[1]] }
        });
        await db.SaveChangesAsync();
        using var rejected = await client.PostAsync("/career-path/accept", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf, ["id"] = row.Id.ToString()
        }));
        Assert.DoesNotContain("/career-path.html", rejected.Headers.Location?.OriginalString);
        Assert.False(await db.CareerPaths.AnyAsync(p => p.UserId == fixture.OwnerId));
    }

    [AcademicPathSqlFact]
    public async Task Academic_prerequisite_real_evaluation_reports_goal_sequences_and_readiness()
    {
        var browser = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_10G1_BROWSER_SCRIPT"));
        await using var fixture = await Fixture.CreateAsync(ready: false, academic: true, kestrel: browser);
        using var client = fixture.Client();
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var csrf = Field(await client.GetStringAsync("/career-path-setup.html"), "__RequestVerificationToken");
        foreach (var (category, sub, goal, known) in new (int Category, int Sub, string Goal, string[] Known)[]
        {
            (1, 2, "Learn Python and SQL & Databases for basic data analysis. Focus on querying in SQL and analysing in Python.", []),
            (1, 2, "Build a supervised machine learning project, starting with Python, statistics and data preparation.", []),
            (1, 1, "Build a responsive React interface with existing JavaScript and HTML/CSS knowledge.", ["html-css", "javascript"]),
            (6, 12, "Film and edit a short video on my phone. Practise framing, clear audio, cutting and exporting.", []),
            (4, 8, "Prepare for the IELTS exam using English reading, writing and conversation.", [])
        })
        {
            var values = new List<KeyValuePair<string, string>>
            {
                new("__RequestVerificationToken", csrf), new("CategoryId", category.ToString()), new("SubCategoryId", sub.ToString()),
                new("Level", "Intermediate"), new("WeeklyHours", "6"), new("Goal", goal)
            };
            var knownIds = await db.Skills.Where(s => known.Contains(s.Slug)).Select(s => s.Id).ToListAsync();
            values.AddRange(knownIds.Select(id => new KeyValuePair<string, string>("KnownSkillIds", id.ToString())));
            using var response = await client.PostAsync("/career-path/generate", new FormUrlEncodedContent(values));
            if (known.Length > 0)
                Assert.Null(response.Headers.Location);
            if (goal.Contains("machine learning", StringComparison.Ordinal))
                Assert.True(response.Headers.Location is not null, await response.Content.ReadAsStringAsync());
            string observed;
            if (response.Headers.Location?.OriginalString is { } location)
            {
                var id = Guid.Parse(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(
                    new Uri(new Uri("https://localhost"), location).Query)["id"]!);
                var payload = await db.Set<AcademicPathGeneration>().Where(g => g.Id == id).Select(g => g.Payload).SingleAsync();
                var preview = System.Text.Json.JsonSerializer.Deserialize<AcademicPreviewData>(payload!)!;
                var names = await db.Skills.ToDictionaryAsync(s => s.Id, s => s.NameEn);
                var selected = preview.Path.Stages.Select(stage => stage.SkillId).ToArray();
                observed = string.Join(" -> ", selected.Select(skillId => names[skillId]));
                Assert.InRange(selected.Length, 2, 6);
                Assert.Empty(selected.Intersect(knownIds));
                if (goal.Contains("machine learning", StringComparison.Ordinal))
                {
                    Assert.Contains(10, selected);
                    Assert.Contains(9, selected.TakeWhile(skillId => skillId != 10));
                    Assert.Contains(8, selected.TakeWhile(skillId => skillId != 9));
                }
                if (browser && goal.Contains("IELTS", StringComparison.Ordinal) && selected.Contains(28))
                    await CaptureExpertAsync(client, "/career-path-setup.html", location, "Readiness", "SKILLSWAP_10G1_BROWSER_SCRIPT");
            }
            else
            {
                var html = await response.Content.ReadAsStringAsync();
                observed = Regex.Match(html, "role=\"alert\">([^<]+)").Groups[1].Value.Trim();
                Assert.NotEmpty(observed);
            }
            if (Environment.GetEnvironmentVariable("SKILLSWAP_10G_EVIDENCE") is { Length: > 0 } evidence)
                await File.AppendAllTextAsync(evidence, $"{goal} | known: {string.Join(", ", known)} | {observed}{Environment.NewLine}");
        }
    }

    [Fact]
    public void Academic_prerequisite_plans_expand_transitive_and_or_within_scope()
    {
        var rules = new ResolvedAcademicRule[]
        {
            new(3, [[1, 2]], [], null), new(5, [[3], [4]], [], null)
        };
        var both = AcademicPrerequisites.Plan(new HashSet<int> { 1, 2, 3, 4, 5 }, new HashSet<int>(), rules)
            .Single(plan => plan.SkillId == 5).OrderedAlternatives;
        Assert.Equal(2, both.Count);
        Assert.Equal(new[] { 1, 3, 4 }, both[0]);
        Assert.Equal(new[] { 2, 3, 4 }, both[1]);
        var known = AcademicPrerequisites.Plan(new HashSet<int> { 3, 4, 5 }, new HashSet<int> { 2 }, rules)
            .Single(plan => plan.SkillId == 5).OrderedAlternatives;
        Assert.Equal(new[] { 3, 4 }, Assert.Single(known));
        Assert.Empty(AcademicPrerequisites.Plan(new HashSet<int> { 3, 4, 5 }, new HashSet<int>(), rules)
            .Single(plan => plan.SkillId == 5).OrderedAlternatives);
    }

    [Theory]
    [InlineData("""{"4":"Train a model and compare its test score.","2":"Run a SQL join and check the row count.","1":"Write a Python function and test two inputs.","3":"Calculate the median and explain one outlier."}""", true)]
    [InlineData("""{"1":"Write a Python function and test two inputs.","2":"Run a SQL join and check the row count.","3":"Calculate the median and explain one outlier."}""", false)]
    [InlineData("""{"1":"Write a Python function and test two inputs.","2":"Run a SQL join and check the row count.","3":"Calculate the median and explain one outlier.","5":"An unrequested outcome in place of the model."}""", false)]
    [InlineData("""{"1":"Write a Python function and test two inputs.","1":"Overwrites the first outcome.","2":"Run a SQL join and check the row count.","3":"Calculate the median and explain one outlier.","4":"Train a model and compare its test score."}""", false)]
    [InlineData("""{"1":"Write a Python function and test two inputs.","2":"Run a SQL join and check the row count.","3":"  ","4":"Train a model and compare its test score."}""", false)]
    [InlineData("""{"1":"Write a Python function and test two inputs.","2":"Run a SQL join and check the row count.","3":"Calculate the median and explain how the","4":"Train a model and compare its test score."}""", false)]
    public async Task Academic_focused_outcomes_are_keyed_by_skill_even_when_reordered(string outcomes, bool valid)
    {
        using var http = new HttpClient(new AcademicOutcomeReply("{\"title\":\"A practical path\",\"outcomes\":" + outcomes + "}"))
            { BaseAddress = new Uri("http://127.0.0.1:11434/") };
        var client = new OllamaAcademicPathClient(http);
        var skills = new AcademicCandidate[]
        {
            new(1, "Python", "Write small programs.", SkillLevel.Beginner, AccessTier.Free, 0, 0),
            new(2, "SQL", "Join related tables.", SkillLevel.Intermediate, AccessTier.Free, 0, 0),
            new(3, "Statistics", "Summarize variation.", SkillLevel.Intermediate, AccessTier.Free, 0, 0),
            new(4, "Machine Learning", "Train and evaluate models.", SkillLevel.Advanced, AccessTier.Plus, 0, 0)
        };
        var input = new AcademicPathInput { Goal = "Build a Machine Learning project.", Level = SkillLevel.Intermediate, WeeklyHours = 6 };
        var path = await client.GenerateAsync(input, "en", skills, default, [], [new(4, [[1, 2, 3]])], "Correct the prerequisites.");
        if (!valid)
        {
            Assert.Null(path);
            return;
        }
        Assert.NotNull(path);
        Assert.Equal(new[] { 1, 2, 3, 4 }, path.Stages.Select(s => s.SkillId));
        Assert.Equal(new[]
        {
            "Write a Python function and test two inputs.", "Run a SQL join and check the row count.",
            "Calculate the median and explain one outlier.", "Train a model and compare its test score."
        }, path.Stages.Select(s => s.Outcome));
        Assert.True(AcademicPathGenerationService.ValidOutput(path, skills, "en"));
        Assert.False(AcademicPathGenerationService.ValidOutput(path with
        {
            Stages = [path.Stages[0] with { Outcome = "**Write a Python function**" }, .. path.Stages.Skip(1)]
        }, skills, "en"));
    }

    [AcademicPathSqlFact]
    public async Task Academic_real_machine_learning_outcomes_match_the_persisted_skill_ids()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false, academic: true);
        using var client = fixture.Client();
        const string goal = "Build a supervised machine learning project, starting with Python, statistics and data preparation.";
        var csrf = Field(await client.GetStringAsync("/career-path-setup.html"), "__RequestVerificationToken");
        using var response = await client.PostAsync("/career-path/generate", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf, ["CategoryId"] = "1", ["SubCategoryId"] = "2",
            ["Level"] = "Intermediate", ["WeeklyHours"] = "6", ["Goal"] = goal
        }));
        Assert.True(response.Headers.Location?.OriginalString.StartsWith("/career-path-preview.html") == true,
            Regex.Match(await response.Content.ReadAsStringAsync(), "role=\"alert\">([^<]+)").Groups[1].Value);
        using var scope = fixture.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.Set<AcademicPathGeneration>().SingleAsync(g => g.UserId == fixture.OwnerId);
        var preview = System.Text.Json.JsonSerializer.Deserialize<AcademicPreviewData>(row.Payload!)!;
        Assert.True(preview.SkillBoundOutcomes);
        var names = await db.Skills.Select(s => new { s.Id, s.Slug, s.NameEn }).ToDictionaryAsync(s => s.Id);
        Assert.Equal(new[] { "python", "practical-statistics", "sql-databases", "data-analysis", "machine-learning" },
            preview.Path.Stages.Select(stage => names[stage.SkillId].Slug));
        var html = await client.GetStringAsync(response.Headers.Location!.OriginalString);
        foreach (var stage in preview.Path.Stages)
            Assert.Contains(HtmlEncoder.Default.Encode(stage.Outcome), html);
        if (Environment.GetEnvironmentVariable("SKILLSWAP_10G2_EVIDENCE") is { Length: > 0 } evidence)
            await File.WriteAllLinesAsync(evidence, preview.Path.Stages.Select(stage =>
                $"{stage.SkillId}|{names[stage.SkillId].NameEn}|{stage.Outcome}"));
    }

    private sealed class AcademicOutcomeReply(string content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { done = true, message = new { content } })
            });
    }

    private sealed class AcademicOllamaStub : HttpMessageHandler
    {
        public string Mode { get; set; } = "valid";
        public bool IncludePlus { get; set; }
        public string Feedback { get; private set; } = "";
        public int[] LastLanguageCandidates { get; private set; } = [];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Mode == "unavailable") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (Mode == "block") { Started.TrySetResult(); await Release.Task.WaitAsync(ct); }
            var firstId = 1;
            var id = Mode == "invalid" ? -1 : 2;
            if (Mode == "timeout") await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            if (Mode == "prerequisite-retry")
            {
                using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Feedback = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
                if (!Feedback.Contains("Server validation feedback", StringComparison.Ordinal)) id = 3;
            }
            if (Mode == "languages")
            {
                using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                using var preferences = System.Text.Json.JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
                LastLanguageCandidates = preferences.RootElement.GetProperty("catalogue").EnumerateArray()
                    .Select(x => x.GetProperty("id").GetInt32()).ToArray();
                firstId = 26;
                id = LastLanguageCandidates.Contains(27) ? 27 : 47;
            }
            var content = System.Text.Json.JsonSerializer.Serialize(new
            {
                title = "Web foundations", insufficientRelevantSkills = true,
                nextStages = IncludePlus ? new[] { new { skillId = 4, outcome = "Build an interactive React component." } } : [],
                freeStart = new[] { new { skillId = firstId, outcome = "Practise a basic exercise with a partner." },
                    new { skillId = id, outcome = "Add an interaction with a partner." } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = System.Net.Http.Json.JsonContent.Create(new { done = true, message = new { content } }) };
        }
    }
    private sealed class ExpertSessionClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }


    [SqlServerExpertFoundationFact]
    public async Task Complete_phase_07_lifecycle_controls_workspace_discovery_and_public_profile()
    {
        await using var fixture = await Fixture.CreateAsync(ready: true, kestrel: ExpertBrowserRequested);
        using var member = fixture.Client();
        using var learner = fixture.Client(fixture.Other);
        using var admin = fixture.AdminClient();
        using var anonymous = fixture.Visitor();
        var form = await member.GetStringAsync("/apply-expert.html");
        var first = await Submit(member, fixture.Skill, form);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        var details = first.Headers.Location!.OriginalString;
        var id = int.Parse(details.Split('/')[^1]);
        var review = $"/Admin/admin-html/expert-application.html?id={id}";
        var slug = await fixture.SlugAsync(fixture.Skill);
        var discovery = "/skill-partners.html?skillSlug=" + Uri.EscapeDataString(slug);
        var profile = $"/expert-profile.html?expertId={fixture.OwnerId}&skillId={fixture.Skill}";

        Assert.Contains("No approved qualifications yet", await member.GetStringAsync("/expert-workspace.html"));
        if (ExpertBrowserRequested) await CaptureExpertAsync(member, "/expert-workspace.html", "", "Empty");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/expert-workspace.html")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync(profile)).StatusCode);
        var booking = await learner.GetStringAsync("/expert-booking.html");
        Assert.Contains("Choose a verified expert", booking);
        Assert.DoesNotContain("Available sample slot", booking);
        await Decide(admin, id, await admin.GetStringAsync(review), "NeedsInformation", "Provide another qualification example.");
        var revision = await member.GetStringAsync(details + "/resubmit");
        Assert.Equal(HttpStatusCode.Redirect, (await Submit(member, fixture.Skill, revision, Field(revision, "Version"))).StatusCode);
        await Decide(admin, id, await admin.GetStringAsync(review), "Approved", "Private reviewer rationale");
        await VisibleAsync();
        Assert.DoesNotContain("View expert profile", await member.GetStringAsync(discovery));
        Assert.Contains("Visible in expert discovery", await member.GetStringAsync("/expert-workspace.html"));
        var secondSlug = await fixture.SlugAsync(fixture.SecondSkill);
        var secondDiscovery = "/skill-partners.html?skillSlug=" + Uri.EscapeDataString(secondSlug);
        Assert.DoesNotContain("View expert profile", await learner.GetStringAsync(secondDiscovery));
        var second = await Submit(member, fixture.SecondSkill, form);
        var secondId = int.Parse(second.Headers.Location!.OriginalString.Split('/')[^1]);
        await Decide(admin, secondId, await admin.GetStringAsync($"/Admin/admin-html/expert-application.html?id={secondId}"), "Approved", null);
        Assert.Contains("View expert profile", await learner.GetStringAsync(secondDiscovery));
        var workspace = await member.GetStringAsync("/expert-workspace.html");
        Assert.Equal(2, Regex.Matches(workspace, "Visible in expert discovery").Count);
        var originalDecisions = await fixture.AuditDecisionCountAsync();
        Assert.Contains("/subscription.html", workspace);
        Assert.Contains("/my-skills.html#teach-skills", workspace);
        Assert.Contains("Expert Workspace", await member.GetStringAsync("/my-expert-applications.html"));
        if (ExpertBrowserRequested)
        {
            await CaptureExpertAsync(learner, discovery, profile, "Eligible");
            await CaptureExpertAsync(member, "/expert-workspace.html", "", "Workspace");
            await CaptureExpertAsync(member, "/my-expert-applications.html", "", "Applications");
        }

        await fixture.ExpirePlusAsync();
        await HiddenAsync();
        workspace = await member.GetStringAsync("/expert-workspace.html");
        Assert.Contains("Learners cannot see your expert service profiles while Plus is inactive", workspace);
        Assert.Contains("Approved", workspace);
        if (ExpertBrowserRequested)
        {
            await CaptureExpertAsync(learner, discovery, "", "Expired");
            await CaptureExpertAsync(member, "/expert-workspace.html", "", "Inactive");
        }
        await fixture.RenewWithNewPaymentAsync();
        await VisibleAsync();

        Assert.Equal(HttpStatusCode.Redirect, (await ChangeSkillAsync(member, fixture.Skill, "Teach", "remove",
            await fixture.SkillVersionAsync(fixture.Skill, SkillIntent.Teach))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync(profile)).StatusCode);
        Assert.Contains("Restore this skill to your Teach Skills", await member.GetStringAsync("/expert-workspace.html"));
        Assert.Contains("View expert profile", await learner.GetStringAsync(secondDiscovery));
        if (ExpertBrowserRequested) await CaptureExpertAsync(member, "/expert-workspace.html", "", "Mixed");
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeSkillAsync(member, fixture.Skill, "Teach", "add")).StatusCode);
        await VisibleAsync();
        Assert.Equal(originalDecisions, await fixture.AuditDecisionCountAsync());

        await Decide(admin, id, await admin.GetStringAsync(review), "Revoked", "Qualification requires a fresh review.", revoke: true);
        await HiddenAsync();
        Assert.Contains("Restoring verification requires an eligible new revision", await member.GetStringAsync("/expert-workspace.html"));
        Assert.Contains("Qualification requires a fresh review.", await member.GetStringAsync(details));
        Assert.Contains("View expert profile", await learner.GetStringAsync(secondDiscovery));
        if (ExpertBrowserRequested)
        {
            await CaptureExpertAsync(learner, discovery, "", "Revoked");
            await CaptureExpertAsync(member, "/expert-workspace.html", "", "RevokedWorkspace");
        }
        await fixture.ExpirePlusAsync();
        await fixture.RenewWithNewPaymentAsync();
        await HiddenAsync();
        var reapply = await member.GetStringAsync(details + "/resubmit");
        Assert.Equal(HttpStatusCode.Redirect, (await Submit(member, fixture.Skill, reapply, Field(reapply, "Version"))).StatusCode);
        await Decide(admin, id, await admin.GetStringAsync(review), "Approved", null);
        await VisibleAsync();
        Assert.Contains("Revision 3", await member.GetStringAsync(details));
        var premium = await fixture.AddPremiumTeachSkillAsync();
        var premiumForm = await member.GetStringAsync("/apply-expert.html");
        var premiumSubmission = await Submit(member, premium, premiumForm);
        Assert.Equal(HttpStatusCode.Redirect, premiumSubmission.StatusCode);
        var premiumId = int.Parse(premiumSubmission.Headers.Location!.OriginalString.Split('/')[^1]);
        await Decide(admin, premiumId, await admin.GetStringAsync($"/Admin/admin-html/expert-application.html?id={premiumId}"), "Approved", null);
        var premiumDiscovery = "/skill-partners.html?skillSlug=" + Uri.EscapeDataString(await fixture.SlugAsync(premium));
        var premiumProfile = $"/expert-profile.html?expertId={fixture.OwnerId}&skillId={premium}";
        Assert.Contains("This skill is unavailable or requires Plus", await learner.GetStringAsync(premiumDiscovery));
        Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync(premiumProfile)).StatusCode);
        await fixture.RenewWithNewPaymentAsync(forLearner: true);
        Assert.Contains("View expert profile", await learner.GetStringAsync(premiumDiscovery));
        Assert.Contains("Verified expert for", await learner.GetStringAsync(premiumProfile));
        await fixture.SuspendOwnerAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/expert-workspace.html")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync(profile)).StatusCode);

        async Task VisibleAsync()
        {
            var discovered = await learner.GetStringAsync(discovery);
            Assert.Single(Regex.Matches(discovered, "View expert profile"));
            Assert.DoesNotContain("Sample experience", discovered);
            Assert.DoesNotContain("Private reviewer rationale", discovered);
            Assert.DoesNotContain("/expert-applications/documents/", discovered);
            var page = await learner.GetStringAsync(profile);
            Assert.Contains("Verified expert for", page);
            Assert.Contains("Book an included expert session using one Plus credit", page);
            Assert.DoesNotContain("Sample experience", page);
            Assert.DoesNotContain("Private reviewer rationale", page);
            Assert.DoesNotContain("/expert-applications/documents/", page);
            Assert.DoesNotContain(fixture.Root, page);
        }

        async Task HiddenAsync()
        {
            var page = await learner.GetStringAsync(discovery);
            Assert.DoesNotContain("View expert profile", page);
            Assert.Contains("Synthetic expert candidate", page); // Remains a peer for the Free skill.
            Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync(profile)).StatusCode);
        }
    }

    private static bool ExpertBrowserRequested => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_07E_BROWSER_SCRIPT"));

    [Theory]
    [InlineData("Development", true, "https://localhost:7186", "127.0.0.1", true)]
    [InlineData("Development", false, "https://localhost:7186", "127.0.0.1", false)]
    [InlineData("Production", true, "https://localhost:7186", "127.0.0.1", false)]
    [InlineData("Staging", true, "https://localhost:7186", "127.0.0.1", false)]
    [InlineData("Development", true, "http://0.0.0.0:5264", "127.0.0.1", false)]
    [InlineData("Development", true, "http://[::]:5264", "127.0.0.1", false)]
    [InlineData("Development", true, "https://localhost:7186", "192.168.0.10", false)]
    public void Trusted_local_mode_requires_actual_loopback(string environment, bool optIn, string binding, string remote, bool expected)
    {
        Assert.Equal(expected, LocalExpertDocuments.IsAllowed(environment, optIn, [binding], IPAddress.Loopback, IPAddress.Parse(remote)));
        Assert.False(LocalExpertDocuments.IsAllowed(environment, optIn, [binding, "http://*:1234"], IPAddress.Loopback, IPAddress.Parse(remote)));
        var key = LocalExpertDocuments.KeyPrefix + new string('0', 48);
        Assert.False(LocalExpertDocuments.CanReview(ExpertDocumentStatus.ScanUnavailable, key, false));
        Assert.False(LocalExpertDocuments.CanReview(ExpertDocumentStatus.Clean, key, false));
    }

    [SqlServerExpertFoundationFact]
    public async Task Local_documents_are_unscanned_private_and_reviewable_only_in_local_mode()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: true, localMode: true);
        using var member = fixture.Client();
        using var admin = fixture.AdminClient();
        using var other = fixture.Client(fixture.Other);
        var form = await member.GetStringAsync("/apply-expert.html");
        Assert.Contains("Local development only", form);
        member.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Submit(member, fixture.Skill, form)).StatusCode);
        member.DefaultRequestHeaders.Remove("X-Forwarded-For");
        var submitted = await Submit(member, fixture.Skill, form);
        Assert.Equal(HttpStatusCode.Redirect, submitted.StatusCode);
        var detailsUrl = submitted.Headers.Location!.OriginalString;
        var details = await member.GetStringAsync(detailsUrl);
        Assert.Contains("Local development only", details);
        Assert.DoesNotContain("Scan passed", details);
        Assert.Contains("Under review", await member.GetStringAsync("/my-expert-applications.html"));
        var doc = Regex.Match(details, """href="(/expert-applications/documents/[0-9a-f-]+)""").Groups[1].Value;
        Assert.NotEmpty(doc);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync(doc)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(doc)).StatusCode);
        member.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(doc)).StatusCode);
        member.DefaultRequestHeaders.Remove("X-Forwarded-For");
        var id = int.Parse(detailsUrl.Split('/')[^1]);
        var reviewUrl = $"/Admin/admin-html/expert-application.html?id={id}";
        var review = await admin.GetStringAsync(reviewUrl);
        admin.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        await Decide(admin, id, review, "Approved", null);
        Assert.Contains("Approval requires a complete current revision", await admin.GetStringAsync(reviewUrl));
        admin.DefaultRequestHeaders.Remove("X-Forwarded-For");
        await Decide(admin, id, review, "NeedsInformation", "Please attach additional supporting evidence.");
        var retry = await member.GetStringAsync(detailsUrl + "/resubmit");
        Assert.Equal(HttpStatusCode.Redirect, (await Submit(member, fixture.Skill, retry, Field(retry, "Version"))).StatusCode);
        await Decide(admin, id, await admin.GetStringAsync(reviewUrl), "Approved", null);
        var general = await other.GetStringAsync("/skill-partners.html?search=Synthetic%20expert");
        Assert.Single(Regex.Matches(general, """Verified for</span>\s*<bdi[^>]*>\s*<span class="catalogue-name-en">HTML &amp; CSS"""));
        Assert.DoesNotMatch("""Verified for</span>\s*<bdi[^>]*>\s*<span class="catalogue-name-en">JavaScript""", general);
        Assert.DoesNotContain("Sample experience", general);
        other.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        Assert.DoesNotMatch("""Verified for</span>\s*<bdi[^>]*>\s*<span class="catalogue-name-en">HTML &amp; CSS""", await other.GetStringAsync("/skill-partners.html"));
        Assert.All(Directory.EnumerateFiles(fixture.Root), file =>
            Assert.StartsWith(LocalExpertDocuments.KeyPrefix, Path.GetFileName(file)));
    }

    [SqlServerExpertFoundationFact]
    public async Task General_partner_search_paginates_unique_members_with_skill_and_category_filters()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false);
        var category = await fixture.AddDiscoveryMembersAsync();
        using var viewer = fixture.Client(fixture.Other);
        var root = $"/skill-partners.html?search=Phase07G+Pagination&categoryId={category}&sort=Name";
        var first = await viewer.GetStringAsync(root);
        Assert.Contains("Page 1 of 2", first);
        Assert.Equal(8, Regex.Matches(first, "<h3[^>]*>Phase07G Pagination").Count);
        var second = await viewer.GetStringAsync(root + "&page=2");
        Assert.Contains("Page 2 of 2", second);
        Assert.Single(Regex.Matches(second, "<h3[^>]*>Phase07G Pagination"));
        Assert.Contains("No results", await viewer.GetStringAsync(root + "&skillId=2147483647"));
        Assert.Contains("Categories - Skills Swap", await viewer.GetStringAsync("/categories.html"));
    }

    [SqlServerExpertFoundationFact]
    public async Task Manage_skills_and_find_partners_use_authorized_persisted_member_data()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false, kestrel: ExpertBrowserRequested);
        using var member = fixture.Client();
        using var other = fixture.Client(fixture.Other);
        using var visitor = fixture.Visitor();
        var first = await member.GetStringAsync("/my-skills.html");
        Assert.Contains("Teach Skills", first);
        Assert.Contains("Learn Skills", first);
        Assert.Contains("Edit HTML &amp; CSS", first);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/my-skills.html")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.PostAsync("/my-skills/change", new StringContent(""))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ChangeSkillAsync(other, fixture.Skill, "Teach", "remove",
            await fixture.SkillVersionAsync(fixture.Skill, SkillIntent.Teach))).StatusCode);
        var version = await fixture.SkillVersionAsync(fixture.Skill, SkillIntent.Teach);
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeSkillAsync(member, fixture.Skill, "Teach", "edit", version, "Verified edit marker")).StatusCode);
        Assert.Contains("Verified edit marker", await member.GetStringAsync("/my-skills.html"));
        await ChangeSkillAsync(member, fixture.Skill, "Teach", "remove", version);
        Assert.Contains("This skill was changed", await member.GetStringAsync("/my-skills.html"));
        await ChangeSkillAsync(member, fixture.Skill, "Learn", "add", experience: "Learning fixture");
        Assert.Contains("Learning fixture", await member.GetStringAsync("/my-skills.html"));
        await ChangeSkillAsync(member, fixture.Skill, "Learn", "add");
        Assert.Contains("already in your list", await member.GetStringAsync("/my-skills.html"));
        await ChangeSkillAsync(member, int.MaxValue, "Learn", "add");
        Assert.Contains("This skill is unavailable", await member.GetStringAsync("/my-skills.html"));
        await ChangeSkillAsync(member, fixture.Skill, "Learn", "remove", await fixture.SkillVersionAsync(fixture.Skill, SkillIntent.Learn));
        using var reloaded = fixture.Client();
        var page = await reloaded.GetStringAsync("/my-skills.html");
        Assert.Contains("Verified edit marker", page);
        Assert.Contains("Edit JavaScript", page);
        Assert.DoesNotContain("Learning fixture", page);
        Assert.Contains("Synthetic expert candidate", await reloaded.GetStringAsync("/profile.html"));
        foreach (var client in new[] { visitor, member })
        {
            var discovery = await client.GetStringAsync("/skill-partners.html?lang=ar&theme=dark&wave=off");
            Assert.Contains("Find Partners - Skills Swap", discovery);
        }
        var invalid = await member.GetAsync("/skill-partners.html?skillSlug=unavailable-test");
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Contains("This skill is unavailable or requires Plus", await invalid.Content.ReadAsStringAsync());
        if (ExpertBrowserRequested) await CaptureExpertAsync(member, "/my-skills.html", "", "Manage");
    }

    private static async Task<HttpResponseMessage> ChangeSkillAsync(HttpClient client, int id, string intent,
        string operation, string? version = null, string? experience = null)
    {
        var html = await client.GetStringAsync("/my-skills.html");
        return await client.PostAsync("/my-skills/change", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Field(html, "__RequestVerificationToken"),
            ["SkillId"] = id.ToString(), ["Intent"] = intent, ["Operation"] = operation, ["Level"] = "Advanced",
            ["Version"] = version ?? "", ["Experience"] = experience ?? "", ["UserId"] = Guid.Empty.ToString()
        }));
    }

    private static async Task CaptureExpertAsync(HttpClient client, string route, string profile, string state, string scriptVariable = "SKILLSWAP_07E_BROWSER_SCRIPT")
    {
        var options = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { Environment.GetEnvironmentVariable(scriptVariable)!,
            client.BaseAddress!.ToString(), (client.DefaultRequestHeaders.TryGetValues("X-Synthetic-Admin", out var adminIds) ? adminIds : client.DefaultRequestHeaders.GetValues("X-Synthetic-Member")).Single(),
            route, profile, state }) options.ArgumentList.Add(arg);
        using var process = Process.Start(options)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        Assert.Equal(0, process.ExitCode);
    }

    private static async Task<string> DecisionFeedback(HttpClient client, int id, string path, string html, string decision, string? reason)
    {
        await Decide(client, id, html, decision, reason);
        return await client.GetStringAsync(path);
    }

    private static async Task<HttpResponseMessage> Submit(HttpClient client, int skill, string form, string? version = null)
    {
        using var body = new MultipartFormDataContent();
        body.Add(new StringContent(Field(form, "__RequestVerificationToken")), "__RequestVerificationToken");
        body.Add(new StringContent(skill.ToString()), "SkillId");
        body.Add(new StringContent("Sample experience <script>alert(1)</script>"), "Experience");
        body.Add(new StringContent("Practice and feedback"), "TeachingApproach");
        if (version is not null) body.Add(new StringContent(version), "Version");
        AddPdf("cv", "cv.pdf");
        AddPdf("evidence", "evidence.pdf");
        return await client.PostAsync("/apply-expert.html", body);

        void AddPdf(string name, string fileName)
        {
            var part = new ByteArrayContent(Pdf());
            part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            body.Add(part, name, fileName);
        }
    }

    private static bool BrowserRequested => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKILLSWAP_07C_BROWSER_SCRIPT"));

    private static async Task RunBrowserAsync(HttpClient client, string detailPath, string pdf, bool admin = false)
    {
        var run = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true };
        run.ArgumentList.Add(Environment.GetEnvironmentVariable("SKILLSWAP_07C_BROWSER_SCRIPT")!);
        run.ArgumentList.Add(client.BaseAddress!.ToString());
        run.ArgumentList.Add(client.DefaultRequestHeaders.GetValues(admin ? "X-Synthetic-Admin" : "X-Synthetic-Member").Single());
        run.ArgumentList.Add(detailPath);
        run.ArgumentList.Add(pdf);
        run.ArgumentList.Add(admin ? "admin" : "member");
        using var process = Process.Start(run)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        Assert.Equal(0, process.ExitCode);
    }

    private static string Field(string html, string name)
    {
        var match = Regex.Match(html, "name=\"" + Regex.Escape(name) + "\"[^>]*value=\"([^\"]*)\"");
        Assert.True(match.Success, $"Missing field {name}.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static byte[] Pdf(bool active = false)
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        if (active) page.Elements.SetName("/AA", "/JavaScript");
        using var buffer = new MemoryStream();
        document.Save(buffer, false);
        return buffer.ToArray();
    }

    private sealed class SyntheticScanner : IExpertMalwareScanner
    {
        public bool Called { get; private set; }
        public ExpertDocumentStatus Result { get; set; } = ExpertDocumentStatus.Clean;
        public Task<ExpertDocumentStatus> ScanAsync(string path, CancellationToken ct)
        { Called = true; return Task.FromResult(Result); }
    }

    private sealed class AvailableUploads : IExpertUploadReadiness { public bool IsAvailable => true; }

    private sealed class RevisionFailure : SaveChangesInterceptor
    {
        public bool FailRevision { get; set; }
        public bool FailDecision { get; set; }
        public bool FailEarning { get; set; }
        public bool FailChatAttachment { get; set; }
        public bool FailStatusHistoryAfterSave { get; set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (FailStatusHistoryAfterSave && eventData.Context!.ChangeTracker.Entries<MemberAccountStatusHistory>().Any())
            {
                FailStatusHistoryAfterSave = false;
                throw new DbUpdateException("Synthetic failure after status and audit have been sent to SQL Server.");
            }
            return base.SavedChangesAsync(eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailRevision && eventData.Context!.ChangeTracker.Entries<ExpertApplicationRevision>().Any(e => e.State == EntityState.Added))
            {
                FailRevision = false;
                throw new DbUpdateException("Synthetic revision write failure.");
            }
            if (FailDecision && eventData.Context!.ChangeTracker.Entries<ExpertApplicationEvent>().Any(e =>
                e.State == EntityState.Added && e.Entity.Type == ExpertApplicationEventType.Rejected))
            {
                FailDecision = false;
                throw new DbUpdateException("Synthetic decision write failure.");
            }
            if (FailEarning && eventData.Context!.ChangeTracker.Entries<ExpertEarning>().Any(e => e.State == EntityState.Added))
            {
                FailEarning = false;
                throw new DbUpdateException("Synthetic earning write failure.");
            }
            if (FailChatAttachment && eventData.Context!.ChangeTracker.Entries<ChatAttachment>().Any(e => e.State == EntityState.Added))
            {
                FailChatAttachment = false;
                throw new DbUpdateException("Synthetic chat attachment write failure.");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly Guid owner = Guid.NewGuid();
        public Guid OwnerId => owner;
        public Guid ReviewerId => reviewer;
        private readonly List<Guid> discoveryMembers = [];
        private readonly Guid reviewer = Guid.NewGuid();
        private readonly Guid secondReviewerId = Guid.NewGuid();
        public Guid Other { get; } = Guid.NewGuid();
        public int Skill { get; private set; }
        public int SecondSkill { get; private set; }
        public string Root { get; } = Directory.CreateTempSubdirectory("skillswap-07c-synthetic-").FullName;
        public SyntheticScanner Scanner { get; } = new();
        public RevisionFailure Failure { get; } = new();
        public WebApplicationFactory<Program> Host { get; private set; } = null!;
        private bool useKestrel;
        private string fixtureConnection = Connection;
        private bool academicFixture;
        private bool acceptanceFixture;

        public static async Task<Fixture> CreateAsync(bool ready, bool kestrel = false, bool localMode = false, TimeProvider? clock = null, bool defenseDemo = false, bool chatPdf = false, bool academic = false, HttpMessageHandler? academicHandler = null, bool academicAcceptance = false, int academicTimeout = 90, IAccountEmailSender? accountMail = null, bool notifications = false)
        {
            const string chatDatabase = "SkillsSwap_Phase09C_Integration";
            var academicDatabase = academicAcceptance ? "SkillsSwap_Phase10D_Integration" : "SkillsSwap_Phase10C_Integration";
            var connectionString = defenseDemo ? DefenseDemoMode.DatabaseConnection : academic ? $"Server=localhost;Database={academicDatabase};Integrated Security=True;TrustServerCertificate=True" : chatPdf
                ? $"Server=localhost;Database={chatDatabase};Integrated Security=True;TrustServerCertificate=True"
                : Connection;
            const string phase13Database = "SkillsSwap_Phase13B1_Integration";
            var phase13 = !defenseDemo && Environment.GetEnvironmentVariable("SKILLSWAP_PHASE13B1_SQL") == "1";
            if (phase13)
                connectionString = $"Server=localhost;Database={phase13Database};Integrated Security=True;TrustServerCertificate=True";
            const string notificationDatabase = "SkillsSwap_NotificationVerification_20261224";
            if (notifications)
                connectionString = $"Server=localhost;Database={notificationDatabase};Integrated Security=True;TrustServerCertificate=True";
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var guard = connection.CreateCommand();
            guard.CommandText = """
                IF DB_NAME() <> @database
                  OR CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)) <> 'DESKTOP-70O9F5H'
                  OR (SELECT COUNT(*) FROM dbo.AspNetRoles WHERE NormalizedName IN ('MEMBER','ADMIN')) <> 2
                    THROW 51000, 'Isolated Phase 07C database or Identity fixture unavailable.', 1;
                """;
            guard.Parameters.AddWithValue("@database", notifications ? notificationDatabase : phase13 ? phase13Database : defenseDemo ? DefenseDemoMode.DatabaseName : academic ? academicDatabase : chatPdf ? chatDatabase : "SkillsSwap_Phase07B_Integration");
            await guard.ExecuteNonQueryAsync();
            var fixture = new Fixture { fixtureConnection = connectionString, academicFixture = academic, acceptanceFixture = academicAcceptance };
            try
            {
                _ = ExpertDocumentTests.CreateStorage(fixture.Root);
                await fixture.SeedAsync();
                fixture.Host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment(localMode || defenseDemo || chatPdf ? "Development" : "Testing");
                    builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                                                ["ConnectionStrings:DefaultConnection"] = defenseDemo ? Connection : connectionString,
                        ["Notifications:Enabled"] = notifications.ToString(),
                        ["ChatPdf:AllowDevelopmentUpload"] = chatPdf.ToString(),
                        ["ChatPdf:AllowDefenseDemoUpload"] = "false",
                        ["AcademicPath:Enabled"] = academic.ToString(),
                        ["AccountEmail:PublicBaseUrl"] = accountMail is null ? null : "https://skillswap.example.test",
                        ["AcademicPath:AcceptanceEnabled"] = academicAcceptance.ToString(),
                        ["AcademicPath:TimeoutSeconds"] = academicTimeout.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["Logging:LogLevel:Default"] = academic ? "Warning" : "Information",
                        ["DefenseDemo:Enabled"] = defenseDemo.ToString(),
                        ["DefenseDemo:AdminEmail"] = "", ["DefenseDemo:AdminPassword"] = "",
                        ["AdminSeed:Email"] = "", ["AdminSeed:Password"] = "",
                        ["ExpertDocuments:StorageRoot"] = fixture.Root,
                        ["ExpertDocuments:AllowTrustedLocalUpload"] = localMode.ToString()
                    }));
                    builder.ConfigureTestServices(services =>
                    {
                        if (clock is not null) services.AddSingleton(clock);
                        if (accountMail is not null) services.AddSingleton(accountMail);
                        if (academicHandler is not null)
                            services.AddSingleton(new OllamaAcademicPathClient(new HttpClient(academicHandler)
                            { BaseAddress = new Uri("http://127.0.0.1:11434/") }));
                        if (defenseDemo) services.PostConfigure<ExpertDocumentOptions>(options => options.StorageRoot = fixture.Root);
                        services.AddDbContext<ApplicationDbContext>(options => options.AddInterceptors(fixture.Failure));
                        services.AddAuthentication(options =>
                        {
                            options.DefaultAuthenticateScheme = "SyntheticMember";
                            options.DefaultChallengeScheme = "SyntheticMember";
                            options.DefaultForbidScheme = "SyntheticMember";
                        }).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("SyntheticMember", _ => { });
                        if (!localMode)
                        {
                            services.RemoveAll<IExpertMalwareScanner>();
                            services.AddSingleton<IExpertMalwareScanner>(fixture.Scanner);
                        }
                        if (ready)
                        {
                            services.RemoveAll<IExpertUploadReadiness>();
                            services.AddSingleton<IExpertUploadReadiness, AvailableUploads>();
                        }
                    });
                });
                fixture.useKestrel = kestrel;
                if (kestrel) fixture.Host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
                if (defenseDemo)
                {
                    const string key = "DefenseDemo__Enabled";
                    var previous = Environment.GetEnvironmentVariable(key);
                    try
                    {
                        Environment.SetEnvironmentVariable(key, "true");
                        _ = fixture.Host.Services;
                    }
                    finally { Environment.SetEnvironmentVariable(key, previous); }
                }
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        public HttpClient Client(Guid? account = null)
        {
            var client = Visitor();
            client.DefaultRequestHeaders.Add("X-Synthetic-Member", (account ?? owner).ToString());
            return client;
        }

        public HttpClient AdminClient()
        {
            var client = Visitor();
            client.DefaultRequestHeaders.Add("X-Synthetic-Admin", reviewer.ToString());
            return client;
        }

        public HttpClient Visitor()
        {
            if (useKestrel)
                return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                {
                    BaseAddress = new Uri(Host.Services.GetRequiredService<IServer>().Features
                        .Get<IServerAddressesFeature>()!.Addresses.Single())
                };
            return Host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        }

        private ApplicationDbContext Db() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(fixtureConnection).Options);

        private async Task SeedAsync()
        {
            await using var db = Db();
            var user = new ApplicationUser { Id = owner, FullName = "Synthetic expert candidate", EmailConfirmed = true, IsProfileComplete = true };
            db.Users.Add(user);
            db.Users.Add(new ApplicationUser { Id = Other, FullName = "Synthetic other member", EmailConfirmed = true, IsProfileComplete = true });
            db.Users.Add(new ApplicationUser { Id = reviewer, FullName = "Synthetic reviewer", EmailConfirmed = true, IsProfileComplete = true });
            db.Users.Add(new ApplicationUser { Id = secondReviewerId, FullName = "Synthetic reviewer two", EmailConfirmed = true, IsProfileComplete = true });
            var skills = await db.Skills.Where(s => s.Status == PublicationStatus.Published && s.SubCategory.IsActive &&
                s.SubCategory.Category.IsActive && s.AccessTier == AccessTier.Free).OrderBy(s => s.Id).Select(s => s.Id).Take(2).ToListAsync();
            var role = await db.Roles.Where(r => r.NormalizedName == "MEMBER").Select(r => r.Id).SingleAsync();
            db.UserRoles.AddRange(new[] { owner, Other }.Select(id => new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid>
                { UserId = id, RoleId = role }));
            var adminRole = await db.Roles.Where(r => r.NormalizedName == "ADMIN").Select(r => r.Id).SingleAsync();
            db.UserRoles.AddRange(new[] { reviewer, secondReviewerId }.Select(id =>
                new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = adminRole }));
            Skill = skills[0];
            SecondSkill = skills[1];
            db.UserSkills.AddRange(skills.Select(id => new UserSkill { UserId = owner, SkillId = id, Intent = SkillIntent.Teach }));
            var plan = await db.Plans.SingleAsync(p => p.Code == SubscriptionTerms.Plus);
            db.Payments.Add(new Payment
            {
                Subscription = new Subscription { UserId = owner, PlanId = plan.Id, Status = SubscriptionStatus.Active,
                    StartsAtUtc = DateTime.UtcNow.AddDays(-2), EndsAtUtc = DateTime.UtcNow.AddDays(2) },
                Provider = "Synthetic07C", ProviderReference = owner.ToString(), Amount = 1, Status = PaymentStatus.Paid
            });
            await db.SaveChangesAsync();
        }

        public async Task ApplyEligibilityCasesAsync()
        {
            using var scope = Host.Services.CreateScope();
            var rules = scope.ServiceProvider.GetRequiredService<ExpertApplicationRules>();
            Assert.True(await rules.CanSubmitAsync(Principal(owner), Skill));
            Assert.False(await rules.CanSubmitAsync(Principal(Other), Skill)); // Basic and does not teach the skill.
            Assert.False(await rules.CanSubmitAsync(Principal(owner), int.MaxValue));
            Assert.False(await rules.CanSubmitAsync(Principal(owner, "Admin"), Skill));
            await using var db = Db();
            var slug = "synthetic-07c-" + owner.ToString("N");
            var category = new Category { Slug = slug, NameEn = "Synthetic category", IsActive = true };
            var subcategory = new SubCategory { Slug = slug, NameEn = "Synthetic subcategory", Category = category, IsActive = true };
            var isolatedSkill = new Skill { Slug = slug, NameEn = "Synthetic skill", SubCategory = subcategory, Status = PublicationStatus.Published };
            db.Skills.Add(isolatedSkill);
            await db.SaveChangesAsync();
            try
            {
                Assert.False(await rules.CanSubmitAsync(Principal(owner), isolatedSkill.Id));
                var teaching = new UserSkill { UserId = owner, SkillId = isolatedSkill.Id, Intent = SkillIntent.Teach };
                db.UserSkills.Add(teaching);
                await db.SaveChangesAsync();
                Assert.True(await rules.CanSubmitAsync(Principal(owner), isolatedSkill.Id));
                isolatedSkill.Status = PublicationStatus.Draft;
                await db.SaveChangesAsync();
                Assert.False(await rules.CanSubmitAsync(Principal(owner), isolatedSkill.Id));
                isolatedSkill.Status = PublicationStatus.Published;
                category.IsActive = false;
                await db.SaveChangesAsync();
                Assert.False(await rules.CanSubmitAsync(Principal(owner), isolatedSkill.Id));
                category.IsActive = true;
                subcategory.IsActive = false;
                await db.SaveChangesAsync();
                Assert.False(await rules.CanSubmitAsync(Principal(owner), isolatedSkill.Id));
                db.UserSkills.Remove(teaching);
                await db.SaveChangesAsync();
            }
            finally
            {
                await db.UserSkills.Where(s => s.UserId == owner && s.SkillId == isolatedSkill.Id).ExecuteDeleteAsync();
                db.Skills.Remove(isolatedSkill);
                db.SubCategories.Remove(subcategory);
                db.Categories.Remove(category);
                await db.SaveChangesAsync();
            }
            var user = await db.Users.SingleAsync(u => u.Id == owner);
            user.EmailConfirmed = false;
            await db.SaveChangesAsync();
            Assert.False(await rules.CanSubmitAsync(Principal(owner), Skill));
            user.EmailConfirmed = true;
            user.IsProfileComplete = false;
            await db.SaveChangesAsync();
            Assert.False(await rules.CanSubmitAsync(Principal(owner), Skill));
            user.IsProfileComplete = true;
            await db.SaveChangesAsync();
            var payment = await db.Payments.SingleAsync(p => p.Subscription.UserId == owner);
            payment.Status = PaymentStatus.Pending;
            await db.SaveChangesAsync();
            Assert.False(await rules.CanSubmitAsync(Principal(owner), Skill));
            payment.Status = PaymentStatus.Paid;
            await db.SaveChangesAsync();
            await ExpirePlusAsync();
            Assert.False(await rules.CanSubmitAsync(Principal(owner), Skill));
        }

        public async Task<ExpertWriteResult> SubmitDirectAsync(string? version = null)
        {
            using var scope = Host.Services.CreateScope();
            var workflow = scope.ServiceProvider.GetRequiredService<ExpertMemberWorkflow>();
            using var cv = new MemoryStream(Pdf());
            using var evidence = new MemoryStream(Pdf());
            return await workflow.SubmitAsync(Principal(owner), new ExpertApplicationInput
            {
                SkillId = Skill, Experience = "Sample experience", TeachingApproach = "Synthetic teaching", Version = version
            }, [new(ExpertDocumentType.Cv, "cv.pdf", "application/pdf", cv),
                new(ExpertDocumentType.Qualification, "certificate.pdf", "application/pdf", evidence)], default);
        }

        public async Task<int> ApplicationCountAsync()
        { await using var db = Db(); return await db.ExpertApplications.CountAsync(a => a.UserId == owner); }
        public async Task<string> VersionAsync()
        { await using var db = Db(); return Convert.ToBase64String(await db.ExpertApplications.Where(a => a.UserId == owner && a.SkillId == Skill).Select(a => a.RowVersion).SingleAsync()); }
        public async Task<int> WithdrawnDocumentsAsync()
        { await using var db = Db(); return await db.ExpertApplicationDocuments.CountAsync(d => d.Revision.Application.UserId == owner && d.Revision.Application.SkillId == Skill && d.RetainUntilUtc != null); }
        public async Task<ExpertWriteResult> WithdrawDirectAsync(string version)
        {
            await using var db = Db();
            var applicationId = await db.ExpertApplications.Where(a => a.UserId == owner && a.SkillId == Skill).Select(a => a.Id).SingleAsync();
            using var scope = Host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ExpertMemberWorkflow>()
                .WithdrawAsync(Principal(owner), applicationId, version, default);
        }
        public async Task<int> CompetingDecisionAsync(string version)
        {
            await using var db = Db();
            var bytes = Convert.FromBase64String(version);
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.ExpertApplications SET Status=2
                WHERE UserId={owner} AND SkillId={Skill} AND Status=0 AND RowVersion={bytes}
                """);
        }
        public async Task SetStatusAsync(ExpertApplicationStatus status)
        {
            await using var db = Db();
            var application = await db.ExpertApplications.SingleAsync(a => a.UserId == owner && a.SkillId == Skill);
            application.Status = status;
            application.AdminReason = "Synthetic reviewer feedback";
            application.ReviewedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        public async Task ExpirePlusAsync()
        { await using var db = Db(); await db.Subscriptions.Where(s => s.UserId == owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndsAtUtc, DateTime.UtcNow.AddHours(-1))); }
        public async Task RestorePlusAsync()
        { await using var db = Db(); await db.Subscriptions.Where(s => s.UserId == owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndsAtUtc, DateTime.UtcNow.AddDays(2))); }
        public async Task RenewWithNewPaymentAsync(bool forLearner = false)
        {
            await using var db = Db();
            var plan = await db.Plans.Where(p => p.Code == SubscriptionTerms.Plus).Select(p => p.Id).SingleAsync();
            db.Payments.Add(new Payment { Subscription = new Subscription { UserId = forLearner ? Other : owner, PlanId = plan,
                Status = SubscriptionStatus.Active, StartsAtUtc = DateTime.UtcNow.AddHours(-2), EndsAtUtc = DateTime.UtcNow.AddDays(4) },
                Provider = "Synthetic07E", ProviderReference = Guid.NewGuid().ToString(), Amount = 1, Status = PaymentStatus.Paid });
            await db.SaveChangesAsync();
        }
        public async Task<string> SlugAsync(int id)
        { await using var db = Db(); return await db.Skills.Where(s => s.Id == id).Select(s => s.Slug).SingleAsync(); }
        public async Task<int> AddPremiumTeachSkillAsync()
        {
            await using var db = Db();
            var id = await db.Skills.Where(s => s.Status == PublicationStatus.Published && s.SubCategory.IsActive &&
                s.SubCategory.Category.IsActive && s.AccessTier == AccessTier.Plus).Select(s => s.Id).FirstAsync();
            db.UserSkills.Add(new UserSkill { UserId = owner, SkillId = id, Intent = SkillIntent.Teach });
            await db.SaveChangesAsync();
            return id;
        }
        public async Task<int> AddDiscoveryMembersAsync()
        {
            await using var db = Db();
            var role = await db.Roles.Where(r => r.NormalizedName == "MEMBER").Select(r => r.Id).SingleAsync();
            for (var i = 1; i <= 9; i++)
            {
                var id = Guid.NewGuid();
                discoveryMembers.Add(id);
                db.Users.Add(new ApplicationUser { Id = id, FullName = $"Phase07G Pagination {i:00}",
                    EmailConfirmed = true, IsProfileComplete = true });
                db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = role });
                db.UserSkills.Add(new UserSkill { UserId = id, SkillId = Skill, Intent = SkillIntent.Teach });
                if (i == 1) db.UserSkills.Add(new UserSkill { UserId = id, SkillId = SecondSkill, Intent = SkillIntent.Teach });
            }
            await db.SaveChangesAsync();
            return await db.Skills.Where(s => s.Id == Skill).Select(s => s.SubCategory.CategoryId).SingleAsync();
        }
        public async Task SetTeachSkillAsync(bool enabled)
        {
            await using var db = Db();
            if (!enabled) await db.UserSkills.Where(s => s.UserId == owner && s.SkillId == Skill && s.Intent == SkillIntent.Teach).ExecuteDeleteAsync();
            else
            {
                db.UserSkills.Add(new UserSkill { UserId = owner, SkillId = Skill, Intent = SkillIntent.Teach });
                await db.SaveChangesAsync();
            }
        }
        public async Task<string> SkillVersionAsync(int id, SkillIntent intent)
        {
            await using var db = Db();
            var row = await db.UserSkills.AsNoTracking().SingleAsync(s => s.UserId == owner && s.SkillId == id && s.Intent == intent);
            return MemberSkillRow.GetVersion(row.Level, row.Experience, row.AddedAtUtc);
        }
        public async Task<Guid> CreateChatOutsiderAsync()
        {
            await using var db = Db();
            var id = Guid.NewGuid();
            db.Users.Add(new ApplicationUser { Id = id, FullName = "Synthetic unrelated member", EmailConfirmed = true, IsProfileComplete = true });
            db.UserRoles.Add(new() { UserId = id, RoleId = await db.Roles.Where(r => r.NormalizedName == "MEMBER").Select(r => r.Id).SingleAsync() });
            await db.SaveChangesAsync();
            discoveryMembers.Add(id);
            return id;
        }

        public async Task SuspendOwnerAsync()
        { await using var db = Db(); await db.Users.Where(u => u.Id == owner).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, AccountStatus.Suspended)); }
        public async Task SuspendReviewerAsync()
        { await using var db = Db(); await db.Users.Where(u => u.Id == reviewer).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, AccountStatus.Suspended)); }
        public async Task OverrideDocumentAsync(Guid id, ExpertDocumentStatus status, bool removed)
        {
            await using var db = Db();
            DateTime? deletedAt = removed ? DateTime.UtcNow : null;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE d SET d.Status={(int)status},d.DeletedAtUtc={deletedAt}
                FROM dbo.ExpertApplicationDocuments d JOIN dbo.ExpertApplicationRevisions r ON r.Id=d.RevisionId
                JOIN dbo.ExpertApplications a ON a.Id=r.ExpertApplicationId WHERE d.Id={id} AND a.UserId={owner}
                """);
        }

        public async Task SeedPaginationAsync()
        {
            await using var db = Db();
            var ids = await db.Skills.OrderBy(s => s.Id).Select(s => s.Id).Take(16).ToListAsync();
            var timestamp = DateTime.UtcNow;
            db.ExpertApplications.AddRange(ids.Select((skill, index) => new ExpertApplication
            {
                SkillId = skill, UserId = owner, SubmittedAtUtc = timestamp.AddMinutes(index)
            }));
            await db.SaveChangesAsync();
        }

        public async Task<List<ExpertAvailability>> AvailabilityAsync()
        {
            await using var db = Db();
            return await db.ExpertAvailabilities.Where(w => w.ExpertId == owner).ToListAsync();
        }

        public async Task PrepareAvailabilitySlotsAsync(DateTime day)
        {
            await RenewWithNewPaymentAsync(forLearner: true);
            await using var db = Db();
            var subscription = await db.Subscriptions.SingleAsync(s => s.UserId == Other);
            db.Add(new ExpertCreditAllocation { SubscriptionId = subscription.Id, StartsAtUtc = subscription.StartsAtUtc,
                EndsAtUtc = day.AddHours(12).AddMinutes(10), Allocated = 4, Remaining = 4 });
            db.AddRange(Commitment(false, Other, owner, day.AddHours(10).AddMinutes(20)),
                Commitment(true, owner, Other, day.AddHours(11)));
            await db.SaveChangesAsync();

            LearningSession Commitment(bool expert, Guid teacher, Guid learner, DateTime start) => new()
            {
                LearningRequest = new LearningRequest { TeacherId = teacher, LearnerId = learner, SkillId = Skill,
                    Status = RequestStatus.Accepted, IsExpertBooking = expert },
                StartsAt = new DateTimeOffset(start), DurationMinutes = 40
            };
        }

        public async Task ExtendAvailabilityAllocationAsync(DateTime end)
        {
            await using var db = Db();
            await db.Set<ExpertCreditAllocation>().Where(c => c.Subscription.UserId == Other)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.EndsAtUtc, end));
            await db.Subscriptions.Where(s => s.UserId == Other).ExecuteUpdateAsync(set => set.SetProperty(s => s.EndsAtUtc, end));
        }

        public async Task<IReadOnlyList<ExpertBookingSlot>> AvailableSlotsAsync(DateTimeOffset now)
        {
            using var scope = Host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var clock = new AvailabilityClock(now);
            var service = new ExpertSlotService(db, new ExpertEligibilityService(db, clock), clock);
            return await service.AvailableAsync(Other, owner, Skill, default);
        }

        public async Task<List<DateTime>> CommitmentTimesAsync()
        {
            await using var db = Db();
            var sessions = await db.LearningSessions.Where(s => s.LearningRequest.TeacherId == owner ||
                s.LearningRequest.LearnerId == owner).OrderBy(s => s.StartsAt).Select(s => s.StartsAt).ToListAsync();
            return sessions.Select(s => s.UtcDateTime).ToList();
        }

        private sealed class AvailabilityClock(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }


        public async Task PrepareBookingTestAsync(DateTime day, bool jordanSchedule = false)
        {
            await PrepareAvailabilitySlotsAsync(day);
            await using var db = Db();
            var subscription = await db.Subscriptions.SingleAsync(s => s.UserId == Other);
            await db.Set<ExpertCreditAllocation>().Where(c => c.SubscriptionId == subscription.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.Remaining, 1));
            db.ExpertAvailabilities.Add(new ExpertAvailability { ExpertId = owner, DayOfWeek = day.DayOfWeek,
                StartsAt = new TimeOnly(jordanSchedule ? 12 : 9, 0), EndsAt = new TimeOnly(jordanSchedule ? 15 : 12, 0),
                TimeZoneId = jordanSchedule ? JordanTime.Id : "UTC" });
            await db.SaveChangesAsync();
        }

        public async Task<(long Session, long Request)> AssertBookingEffectsAsync(bool expected)
        {
            await using var db = Db();
            var bookings = await db.Set<ExpertBooking>().Where(b => b.LearnerId == Other)
                .Include(b => b.Session).ToListAsync();
            var balance = await db.Set<ExpertCreditAllocation>().Where(c => c.Subscription.UserId == Other).SingleAsync();
            Assert.Equal(expected ? 0 : 1, balance.Remaining);
            Assert.Equal(expected ? 2 : 1, await db.LearningRequests.CountAsync(r => r.IsExpertBooking && r.LearnerId == Other));
            if (!expected)
            {
                Assert.Empty(bookings);
                return default;
            }
            var booking = Assert.Single(bookings);
            var earning = await db.Set<ExpertEarning>().SingleAsync(e => e.ExpertBookingId == booking.Id);
            Assert.Equal(2.50m, earning.Amount);
            Assert.Equal(ExpertEarningState.Pending, earning.State);
            Assert.Equal(40, booking.Session.DurationMinutes);
            Assert.Equal(1, await db.Set<ExpertCreditMovement>().CountAsync(m => m.ExpertBookingId == booking.Id &&
                m.Kind == ExpertCreditMovementKind.Deduction));
            return (booking.LearningSessionId, booking.Session.LearningRequestId);
        }

        public async Task EndBookingEligibilityAsync()
        {
            await SetTeachSkillAsync(false);
            await using var db = Db();
            var ended = DateTime.UtcNow.AddMinutes(-5);
            await db.Subscriptions.Where(s => s.UserId == Other).ExecuteUpdateAsync(set => set.SetProperty(s => s.EndsAtUtc, ended));
        }


        public async Task<ExpertReviewResult> AdminDecisionAsync(int id, string version, ExpertApplicationEventType action,
            bool secondReviewer = false, int revision = 1)
        {
            using var scope = Host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ExpertAdminReview>().DecideAsync(
                Principal(secondReviewer ? secondReviewerId : reviewer, "Admin"), id, new ExpertReviewInput
                {
                    Decision = action, RevisionNumber = revision, Version = version, Reason = "Synthetic decision reason",
                    ConfirmRevocation = action == ExpertApplicationEventType.Revoked
                }, action == ExpertApplicationEventType.Revoked, default);
        }
        public async Task<int> AuditDecisionCountAsync()
        {
            await using var db = Db();
            var ids = db.ExpertApplications.Where(a => a.UserId == owner).Select(a => a.Id);
            return await db.ExpertApplicationEvents.CountAsync(e => ids.Contains(e.ExpertApplicationId) &&
                (e.ActorUserId == reviewer || e.ActorUserId == secondReviewerId));
        }

        public async ValueTask DisposeAsync()
        {
            if (Host is not null) await Host.DisposeAsync();
            await using var db = Db();
            if (acceptanceFixture)
                await db.CareerPaths.Where(p => p.UserId == owner || p.UserId == Other).ExecuteDeleteAsync();
            if (academicFixture)
                await db.Set<AcademicPathGeneration>().Where(g => g.UserId == owner || g.UserId == Other).ExecuteDeleteAsync();
            if (discoveryMembers.Count > 0)
            {
                await db.UserSkills.Where(s => discoveryMembers.Contains(s.UserId)).ExecuteDeleteAsync();
                await db.UserRoles.Where(r => discoveryMembers.Contains(r.UserId)).ExecuteDeleteAsync();
                await db.Users.Where(u => discoveryMembers.Contains(u.Id)).ExecuteDeleteAsync();
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE a FROM dbo.ExpertAttendanceIndicators a JOIN dbo.ExpertBookings b ON b.Id=a.ExpertBookingId WHERE b.LearnerId={Other};
                DELETE r FROM dbo.Reviews r JOIN dbo.ExpertBookings b ON b.LearningSessionId=r.LearningSessionId WHERE b.LearnerId={Other};
                DELETE d FROM dbo.ExpertDisputes d JOIN dbo.ExpertBookings b ON b.Id=d.ExpertBookingId WHERE b.LearnerId={Other};
                DELETE e FROM dbo.ExpertEarnings e JOIN dbo.ExpertBookings b ON b.Id=e.ExpertBookingId WHERE b.LearnerId={Other};
                DELETE m FROM dbo.ExpertCreditMovements m JOIN dbo.ExpertBookings b ON b.Id=m.ExpertBookingId WHERE b.LearnerId={Other};
                DELETE FROM dbo.ExpertBookings WHERE LearnerId={Other};
                DELETE FROM dbo.ExpertAvailabilities WHERE ExpertId={owner};
                DELETE r FROM dbo.Reviews r JOIN dbo.LearningSessions s ON s.Id=r.LearningSessionId
                    JOIN dbo.LearningRequests l ON l.Id=s.LearningRequestId WHERE l.LearnerId={owner} OR l.TeacherId={owner};
                DELETE s FROM dbo.LearningSessions s JOIN dbo.LearningRequests l ON l.Id=s.LearningRequestId
                    WHERE l.LearnerId={owner} OR l.TeacherId={owner};
                DELETE m FROM dbo.Messages m JOIN dbo.LearningRequests l ON l.Id=m.LearningRequestId
                    WHERE l.LearnerId={owner} OR l.TeacherId={owner};
                DELETE q FROM dbo.LearningSessionRequests q JOIN dbo.LearningRequests l ON l.Id=q.LearningRequestId
                    WHERE l.LearnerId={owner} OR l.TeacherId={owner};
                DELETE FROM dbo.LearningRequests WHERE LearnerId={owner} OR TeacherId={owner};
                DELETE c FROM dbo.ExpertCreditAllocation c JOIN dbo.Subscriptions s ON s.Id=c.SubscriptionId WHERE s.UserId={Other};
                UPDATE dbo.ExpertApplications SET CurrentRevisionNumber=NULL WHERE UserId={owner};
                DELETE d FROM dbo.ExpertApplicationDocuments d JOIN dbo.ExpertApplicationRevisions r ON r.Id=d.RevisionId
                    JOIN dbo.ExpertApplications a ON a.Id=r.ExpertApplicationId WHERE a.UserId={owner};
                DELETE e FROM dbo.ExpertApplicationEvents e JOIN dbo.ExpertApplications a ON a.Id=e.ExpertApplicationId WHERE a.UserId={owner};
                DELETE r FROM dbo.ExpertApplicationRevisions r JOIN dbo.ExpertApplications a ON a.Id=r.ExpertApplicationId WHERE a.UserId={owner};
                DELETE FROM dbo.ExpertApplications WHERE UserId={owner};
                DELETE FROM dbo.UserSkills WHERE UserId={owner};
                DELETE p FROM dbo.Payments p JOIN dbo.Subscriptions s ON s.Id=p.SubscriptionId WHERE s.UserId IN ({owner}, {Other});
                DELETE FROM dbo.Subscriptions WHERE UserId IN ({owner}, {Other});
                IF OBJECT_ID('dbo.MemberAccountStatusHistory', 'U') IS NOT NULL
                    EXEC sp_executesql N'DELETE FROM dbo.MemberAccountStatusHistory WHERE MemberId IN (@owner, @other)',
                        N'@owner uniqueidentifier, @other uniqueidentifier', @owner={owner}, @other={Other};
                DELETE FROM dbo.AspNetUserRoles WHERE UserId IN ({owner}, {Other}, {reviewer}, {secondReviewerId});
                DELETE FROM dbo.AspNetUsers WHERE Id IN ({owner}, {Other}, {reviewer}, {secondReviewerId});
                """);
            Directory.Delete(Root, true);
        }
    }

    private static ClaimsPrincipal Principal(Guid id, string role = "Member") =>
        new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id.ToString()), new(ClaimTypes.Role, role)], "SyntheticMember"));

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Guid.TryParse(Request.Headers["X-Synthetic-Admin"], out var reviewer))
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(Principal(reviewer, "Admin"), Scheme.Name)));
            return Guid.TryParse(Request.Headers["X-Synthetic-Member"], out var user)
                ? Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(Principal(user), Scheme.Name)))
                : Context.AuthenticateAsync(Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme);
        }
    }
}
