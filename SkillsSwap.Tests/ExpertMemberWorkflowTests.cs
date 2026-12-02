using System.Net;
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

public sealed class ExpertMemberWorkflowTests
{
    private const string Connection = "Server=localhost;Database=SkillsSwap_Phase07B_Integration;Integrated Security=True;TrustServerCertificate=True";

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
        Assert.Contains("Expert session booking is not available yet", booking);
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
            Assert.Contains("Booking will require a Plus membership", page);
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
        Assert.Single(Regex.Matches(general, "Verified for HTML &amp; CSS"));
        Assert.DoesNotContain("Verified for JavaScript", general);
        Assert.DoesNotContain("Sample experience", general);
        other.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        Assert.DoesNotContain("Verified for HTML &amp; CSS", await other.GetStringAsync("/skill-partners.html"));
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
        Assert.Equal(8, Regex.Matches(first, "<h3>Phase07G Pagination").Count);
        var second = await viewer.GetStringAsync(root + "&page=2");
        Assert.Contains("Page 2 of 2", second);
        Assert.Single(Regex.Matches(second, "<h3>Phase07G Pagination"));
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

    private static async Task CaptureExpertAsync(HttpClient client, string route, string profile, string state)
    {
        var options = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { Environment.GetEnvironmentVariable("SKILLSWAP_07E_BROWSER_SCRIPT")!,
            client.BaseAddress!.ToString(), client.DefaultRequestHeaders.GetValues("X-Synthetic-Member").Single(),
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

    private static byte[] Pdf()
    {
        using var document = new PdfDocument();
        document.AddPage();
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
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly Guid owner = Guid.NewGuid();
        public Guid OwnerId => owner;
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

        public static async Task<Fixture> CreateAsync(bool ready, bool kestrel = false, bool localMode = false)
        {
            await using var connection = new SqlConnection(Connection);
            await connection.OpenAsync();
            await using var guard = connection.CreateCommand();
            guard.CommandText = """
                IF DB_NAME() <> 'SkillsSwap_Phase07B_Integration'
                  OR CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)) <> 'DESKTOP-70O9F5H'
                  OR (SELECT COUNT(*) FROM dbo.AspNetRoles WHERE NormalizedName IN ('MEMBER','ADMIN')) <> 2
                    THROW 51000, 'Isolated Phase 07C database or Identity fixture unavailable.', 1;
                """;
            await guard.ExecuteNonQueryAsync();
            var fixture = new Fixture();
            try
            {
                _ = ExpertDocumentTests.CreateStorage(fixture.Root);
                await fixture.SeedAsync();
                fixture.Host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment(localMode ? "Development" : "Testing");
                    builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:DefaultConnection"] = Connection,
                        ["AdminSeed:Email"] = "", ["AdminSeed:Password"] = "",
                        ["ExpertDocuments:StorageRoot"] = fixture.Root,
                        ["ExpertDocuments:AllowTrustedLocalUpload"] = localMode.ToString()
                    }));
                    builder.ConfigureTestServices(services =>
                    {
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

        private static ApplicationDbContext Db() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Connection).Options);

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
            if (discoveryMembers.Count > 0)
            {
                await db.UserSkills.Where(s => discoveryMembers.Contains(s.UserId)).ExecuteDeleteAsync();
                await db.UserRoles.Where(r => discoveryMembers.Contains(r.UserId)).ExecuteDeleteAsync();
                await db.Users.Where(u => discoveryMembers.Contains(u.Id)).ExecuteDeleteAsync();
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.ExpertApplications SET CurrentRevisionNumber=NULL WHERE UserId={owner};
                DELETE d FROM dbo.ExpertApplicationDocuments d JOIN dbo.ExpertApplicationRevisions r ON r.Id=d.RevisionId
                    JOIN dbo.ExpertApplications a ON a.Id=r.ExpertApplicationId WHERE a.UserId={owner};
                DELETE e FROM dbo.ExpertApplicationEvents e JOIN dbo.ExpertApplications a ON a.Id=e.ExpertApplicationId WHERE a.UserId={owner};
                DELETE r FROM dbo.ExpertApplicationRevisions r JOIN dbo.ExpertApplications a ON a.Id=r.ExpertApplicationId WHERE a.UserId={owner};
                DELETE FROM dbo.ExpertApplications WHERE UserId={owner};
                DELETE FROM dbo.UserSkills WHERE UserId={owner};
                DELETE p FROM dbo.Payments p JOIN dbo.Subscriptions s ON s.Id=p.SubscriptionId WHERE s.UserId IN ({owner}, {Other});
                DELETE FROM dbo.Subscriptions WHERE UserId IN ({owner}, {Other});
                DELETE FROM dbo.AspNetUserRoles WHERE UserId IN ({owner}, {Other});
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
            return Task.FromResult(Guid.TryParse(Request.Headers["X-Synthetic-Member"], out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(Principal(user), Scheme.Name))
                : AuthenticateResult.NoResult());
        }
    }
}
