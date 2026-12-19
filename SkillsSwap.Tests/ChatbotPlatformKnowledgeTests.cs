using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

public sealed class ChatbotPlatformKnowledgeTests
{
    [Fact]
    public async Task Arabic_and_English_retrieval_only_return_current_public_skills()
    {
        await using var db = NewDatabase();
        await SeedAsync(db);
        var knowledge = Knowledge(db);

        var ar = await knowledge.ForTextAsync(Request(), new("بدي أتعلم البرمجة والويب", "en", []), "ar", default);
        Assert.Contains(ar.Skills.Values, skill => skill.Slug == "html" && skill.Name == "أساسيات الويب");
        Assert.DoesNotContain("Hidden", ar.Evidence);
        Assert.DoesNotContain("contact@example.test", ar.Evidence);
        Assert.Contains("تطوير الويب", ar.Evidence);
        Assert.Contains("Front End", ar.Evidence);

        var followUp = await knowledge.ForTextAsync(Request(),
            new("Which one is better?", "en", [new("user", "How do I start learning frontend?")]), "en", default);
        Assert.Equal("html", Assert.Single(followUp.Skills.Values).Slug);
        Assert.DoesNotContain("dashboard", followUp.Links);

        var live = JsonSerializer.Serialize(await knowledge.SearchPublicCatalogueAsync("HTML", default));
        Assert.Contains("HTML", live);
        Assert.DoesNotContain("Hidden", live);
        Assert.DoesNotContain("contact@example.test", live);
    }

    [Fact]
    public async Task Membership_comes_from_server_identity_and_plan_data_stays_separate()
    {
        await using var db = NewDatabase();
        await SeedAsync(db);
        var plan = await db.Plans.SingleAsync();
        var member = new ApplicationUser
        {
            Id = Guid.NewGuid(), FullName = "Sensitive profile", Email = "private@example.test",
            EmailConfirmed = true, IsProfileComplete = true, Status = AccountStatus.Active
        };
        var now = DateTime.UtcNow;
        var paid = new Subscription
        {
            UserId = member.Id, PlanId = plan.Id, Status = SubscriptionStatus.Active,
            StartsAtUtc = now.AddDays(-2), EndsAtUtc = now.AddDays(28),
            PurchasedMonthlyCredits = 4
        };
        db.AddRange(member, paid);
        db.Payments.Add(new()
        {
            Subscription = paid, Status = PaymentStatus.Paid, Amount = 10,
            ProviderReference = "private-provider-reference", Currency = "USD"
        });
        await db.SaveChangesAsync();

        var request = Request(member.Id, "Member");
        var query = new ChatbotRequest("Compare Plus with Basic", "en", []);
        var knowledge = Knowledge(db);
        var result = await knowledge.ForTextAsync(request, query, "en", default);
        Assert.Equal(ChatbotViewer.Plus, result.Viewer);
        Assert.Contains("apply-expert", result.Links);
        Assert.Equal(new ChatbotPlanCard(17.50m, 165, "USD", 6, 45), result.Plan);
        var live = await knowledge.ForLiveAsync(request, default);
        foreach (var secret in new[] { member.Id.ToString(), member.Email, member.FullName, "private-provider-reference" })
        {
            Assert.DoesNotContain(secret!, result.Evidence);
            Assert.DoesNotContain(secret!, live);
        }

        Assert.Equal(ChatbotViewer.Restricted,
            (await knowledge.ForTextAsync(Request(member.Id, "Member", "Admin"), query, "en", default)).Viewer);
        member.Status = AccountStatus.Suspended;
        await db.SaveChangesAsync();
        Assert.Equal(ChatbotViewer.Restricted, (await knowledge.ForTextAsync(request, query, "en", default)).Viewer);
    }

    [Theory]
    [InlineData("شو بتنصحني أتعلم قبل ASP.NET Core؟", "en", "ar")]
    [InlineData("Which one is better for frontend?", "ar", "en")]
    public async Task Mocked_Gemini_selects_only_server_verified_actions_cards_and_offer(
        string message, string uiLanguage, string expectedLanguage)
    {
        using var handler = new ProviderHandler("""{"text":"Review the suggested option.","links":["https://unsafe.test","dashboard","catalogue"],"skills":["s2","s1"],"showPlan":true}""");
        using var service = Service(handler);
        var card = new ChatbotSkillCard("HTML", "Front End", null, "html", "Beginner", false);
        var plan = new ChatbotPlanCard(12, 120, "USD", 4, 40);
        var result = await service.ReplyAsync(new(message, uiLanguage, [new("user", "HTML")]), (_, language, _) =>
        {
            Assert.Equal(expectedLanguage, language);
            return Task.FromResult(new ChatbotGrounding(ChatbotViewer.Visitor, "fixture evidence", plan,
                new Dictionary<string, ChatbotSkillCard> { ["s1"] = card }, ["catalogue"]));
        }, default);
        Assert.Equal("catalogue", Assert.Single(result.Links!));
        Assert.Equal(card, Assert.Single(result.Skills!));
        Assert.Equal(plan, result.Plan);
        Assert.Contains("fixture evidence", handler.Payload);
        Assert.Contains("HTML", handler.Payload);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "quota")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable")]
    public async Task Provider_failure_remains_a_safe_error_and_sensitive_input_never_reaches_provider(
        HttpStatusCode status, string expected)
    {
        using var handler = new ProviderHandler("{}", status);
        using var service = Service(handler);
        Task<ChatbotGrounding> Ground(ChatbotRequest _, string __, CancellationToken ___) =>
            Task.FromResult(new ChatbotGrounding(ChatbotViewer.Visitor, "", null, new Dictionary<string, ChatbotSkillCard>(), []));
        var rejected = await service.ReplyAsync(new("My email is a@example.test", "en", []), Ground, default);
        Assert.Equal("sensitive", rejected.Error);
        Assert.Null(handler.Payload);
        Assert.Equal(expected, (await service.ReplyAsync(new("What is Plus?", "en", []), Ground, default)).Error);
    }

    private static ApplicationDbContext NewDatabase() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static ChatbotPlatformKnowledge Knowledge(ApplicationDbContext db)
    {
        var options = Options.Create(new PayPalSandboxOptions());
        return new(db, new(db, TimeProvider.System),
            new(db, TimeProvider.System, new DisabledPayments(), new(db, TimeProvider.System), options),
            Options.Create(new AcademicPathOptions { Enabled = true, AcceptanceEnabled = true }),
            options, NullLogger<ChatbotPlatformKnowledge>.Instance);
    }

    private static HttpRequest Request(Guid? member = null, params string[] roles)
    {
        var http = new DefaultHttpContext();
        if (member is Guid id)
            http.User = new(new ClaimsIdentity(
                roles.Select(role => new Claim(ClaimTypes.Role, role)).Append(new(ClaimTypes.NameIdentifier, id.ToString())),
                "test"));
        return http.Request;
    }

    private static async Task SeedAsync(ApplicationDbContext db)
    {
        var category = new Category { NameEn = "Technology", NameAr = "التقنية", Slug = "technology" };
        var active = new SubCategory { Category = category, NameEn = "Front End", NameAr = "تطوير الويب", Slug = "frontend" };
        var hidden = new SubCategory { Category = category, NameEn = "Hidden group", Slug = "hidden", IsActive = false };
        db.AddRange(new Skill
        {
            SubCategory = active, NameEn = "HTML", NameAr = "أساسيات الويب", Slug = "html", Description = "contact@example.test"
        }, new Skill
        {
            SubCategory = active, NameEn = "Hidden archived", Slug = "hidden-archive", Status = PublicationStatus.Archived
        }, new Skill
        {
            SubCategory = hidden, NameEn = "Hidden unpublished parent", Slug = "hidden-parent"
        }, new Plan
        {
            Code = SubscriptionTerms.Plus, MonthlyPrice = 17.50m, YearlyPrice = 165, MonthlyExpertCredits = 6,
            ExpertSessionMinutes = 45
        });
        await db.SaveChangesAsync();
    }

    private static GeminiChatbotService Service(ProviderHandler handler) =>
        new(new FakeHttpFactory(handler), new FixedOptions(new() { FreeTierConfirmed = true, ApiKey = "fixture-only" }));

    private sealed class DisabledPayments : IPaymentGateway
    {
        public bool Enabled => false;
        public string Provider => "unused";
        public PaymentStatus Process(SimulatedOutcome outcome) => throw new NotSupportedException();
    }

    private sealed class FakeHttpFactory(ProviderHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
            { BaseAddress = new Uri("https://test.invalid/") };
    }

    private sealed class FixedOptions(GeminiChatbotOptions value) : IOptionsMonitor<GeminiChatbotOptions>
    {
        public GeminiChatbotOptions CurrentValue => value;
        public GeminiChatbotOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<GeminiChatbotOptions, string?> listener) => null;
    }

    private sealed class ProviderHandler(string answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Payload { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Payload = await request.Content!.ReadAsStringAsync(ct);
            var response = JsonSerializer.Serialize(new { candidates = new[] { new
                { content = new { parts = new[] { new { text = answer } } } } } });
            return new(status) { Content = new StringContent(response) };
        }
    }
}
