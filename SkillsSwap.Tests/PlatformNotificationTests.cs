using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkillsSwap.Controllers;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

public sealed class NotificationSqlFactAttribute : FactAttribute
{
    public NotificationSqlFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SKILLSWAP_NOTIFICATION_SQL") != "1")
            Skip = "Requires the dedicated local notification verification database.";
    }
}

[Collection("SQL Server integration serial")]
public sealed class PlatformNotificationTests
{
    private const string Catalog = "SkillsSwap_NotificationVerification_20261224";
    private const string Connection = $"Server=localhost;Database={Catalog};Integrated Security=True;TrustServerCertificate=True";
    private static readonly NotificationSettings Enabled = new(true);

    [Fact]
    public void Notification_endpoints_have_role_and_write_protection()
    {
        static string? Policy(Type type) => Assert.Single(type.GetCustomAttributes(true).OfType<AuthorizeAttribute>()).Policy;
        Assert.Equal(SecurityPolicies.ActiveMember, Policy(typeof(NotificationsController)));
        Assert.Equal(AdminAccountRequirement.Policy, Policy(typeof(AdminNotificationsController)));
        foreach (var method in new[] { "Open", "Read", "ReadAll" })
            Assert.NotNull(typeof(NotificationsControllerBase).GetMethod(method)!
                .GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), true).SingleOrDefault());
    }

    [NotificationSqlFact]
    public async Task Peer_session_events_follow_successful_writes_and_private_chat_keeps_its_own_unread_count()
    {
        var clock = new TestClock();
        await using var db = await OpenAsync(clock);
        var learner = await CreateUserAsync(db, "MEMBER");
        var teacher = await CreateUserAsync(db, "MEMBER");
        var outsider = await CreateUserAsync(db, "MEMBER");
        var skill = await db.Skills.FirstAsync(s => s.Status == PublicationStatus.Published &&
            s.AccessTier == AccessTier.Free && s.SubCategory.IsActive && s.SubCategory.Category.IsActive);
        db.UserSkills.Add(new() { UserId = teacher, SkillId = skill.Id, Intent = SkillIntent.Teach, Level = SkillLevel.Advanced });
        await db.SaveChangesAsync();

        var requests = new PeerRequestService(db, clock);
        var sessions = new PeerSessionService(db, clock);
        var requestInput = new PeerRequestInput { TeacherId = teacher, SkillId = skill.Id, Message = "I want to practise this skill." };
        var created = await requests.CreateAsync(learner, requestInput, default);
        var id = Assert.IsType<long>(created.Id);
        Assert.Null((await requests.CreateAsync(learner, requestInput, default)).Id);
        var notice = await db.PlatformNotifications.AsNoTracking().SingleAsync(n => n.RecipientId == teacher);
        Assert.Equal(NotificationKind.RequestReceived, notice.Kind);
        Assert.Equal(skill.Id, notice.SkillId);

        var request = (await requests.FindAsync(id, default))!;
        Assert.NotNull(await requests.TransitionAsync(request, outsider, RequestStatus.Accepted, default));
        Assert.Null(await requests.TransitionAsync(request, teacher, RequestStatus.Accepted, default));
        Assert.NotNull(await requests.TransitionAsync(request, teacher, RequestStatus.Accepted, default));
        Assert.Single(await db.PlatformNotifications.AsNoTracking().Where(n =>
            n.RecipientId == learner && n.Kind == NotificationKind.RequestAccepted).ToListAsync());

        var starts = clock.Now.AddHours(1);
        var input = new SessionScheduleInput
        {
            LocalStart = JordanTime.Local(starts).ToString("yyyy-MM-ddTHH:mm"),
            TimeZoneId = JordanTime.Id, DurationMinutes = 30, Title = "Practice",
            Objectives = "Practise one example"
        };
        Assert.Null(await sessions.ChangeAsync(id, null, null, teacher, "schedule", input, default));
        var session = await db.LearningSessions.AsNoTracking().SingleAsync(s => s.LearningRequestId == id);
        Assert.True(await db.PlatformNotifications.AnyAsync(n => n.RecipientId == learner &&
            n.Kind == NotificationKind.SessionScheduled && n.RelatedId == session.Id));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore();
        services.AddSingleton<IAuthorizationHandler, RequestAuthorization>();
        await using var provider = services.BuildServiceProvider();
        var auth = provider.GetRequiredService<IAuthorizationService>();
        var chat = new LearningChatController(db, sessions, auth, clock)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, learner.ToString()), new Claim(ClaimTypes.Role, "Member")], "test"))
            } }
        };
        var before = await db.PlatformNotifications.CountAsync(n => n.RecipientId == teacher);
        Assert.IsType<JsonResult>(await chat.Send(id, "Test private message", default));
        Assert.Equal(before, await db.PlatformNotifications.CountAsync(n => n.RecipientId == teacher));
        Assert.Single(await db.Messages.AsNoTracking().Where(m => m.LearningRequestId == id && m.ReadAtUtc == null).ToListAsync());

        clock.Now = starts.AddHours(1);
        Assert.True(await sessions.CompleteDueSessionAsync(id, session.Id, default));
        Assert.False(await sessions.CompleteDueSessionAsync(id, session.Id, default));
        Assert.True(await db.PlatformNotifications.AnyAsync(n => n.RecipientId == learner && n.Kind == NotificationKind.ReviewReady));
        Assert.Null(await sessions.ChangeAsync(id, session.Id, null, learner, "review",
            new SessionScheduleInput { Rating = 5 }, default));
        Assert.Equal(before + 2, await db.PlatformNotifications.CountAsync(n => n.RecipientId == teacher));

        var inbox = new NotificationInbox(db, clock);
        Assert.False(await inbox.MarkAsync(outsider, NotificationAudience.Member, notice.Id, default));
        Assert.Null(await inbox.OpenAsync(teacher, NotificationAudience.Admin, notice.Id, default));
        Assert.Equal($"/PeerRequests/Detail?id={id}", await inbox.OpenAsync(teacher, NotificationAudience.Member, notice.Id, default));
        await inbox.MarkAsync(teacher, NotificationAudience.Member, null, default);
        Assert.Equal(0, await inbox.UnreadAsync(teacher, NotificationAudience.Member, default));
        Assert.True(await inbox.UnreadAsync(learner, NotificationAudience.Member, default) > 0);
        await using var fresh = await OpenAsync(clock);
        Assert.Equal(0, await new NotificationInbox(fresh, clock).UnreadAsync(teacher, NotificationAudience.Member, default));
        Assert.True(await fresh.Messages.AsNoTracking().AnyAsync(m => m.LearningRequestId == id && m.ReadAtUtc == null));
    }

    [NotificationSqlFact]
    public async Task Contact_fanout_is_idempotent_private_and_separate_from_contact_status()
    {
        var clock = new TestClock();
        await using var db = await OpenAsync(clock);
        var first = await CreateUserAsync(db, "ADMIN");
        var second = await CreateUserAsync(db, "ADMIN");
        var member = await CreateUserAsync(db, "MEMBER");
        var suspended = await CreateUserAsync(db, "ADMIN", AccountStatus.Suspended);
        var contactId = Guid.NewGuid();
        ContactMessage Message(string subject) => new()
        {
            Id = contactId, FullName = "Synthetic Visitor", Email = "notifications-test@example.invalid",
            Category = ContactCategory.Feedback, Subject = subject, Message = "Private support data"
        };

        var contacts = new ContactMessagesService(db, clock);
        Assert.Equal(ContactMessagesService.SaveResult.Saved, await contacts.SubmitAsync(Message("Private subject"), default));
        db.ChangeTracker.Clear();
        Assert.Equal(ContactMessagesService.SaveResult.Saved, await contacts.SubmitAsync(Message("Private subject"), default));
        Assert.Equal(ContactMessagesService.SaveResult.Conflict, await contacts.SubmitAsync(Message("Different subject"), default));

        var list = await db.PlatformNotifications.AsNoTracking().Where(n => n.RelatedGuid == contactId).ToListAsync();
        Assert.Single(list, n => n.RecipientId == first && n.Audience == NotificationAudience.Admin);
        Assert.Single(list, n => n.RecipientId == second && n.Audience == NotificationAudience.Admin);
        Assert.DoesNotContain(list, n => n.RecipientId == member || n.RecipientId == suspended);
        var inbox = new NotificationInbox(db, clock);
        var rows = await inbox.ListAsync(first, NotificationAudience.Admin, true, NotificationKind.ContactReceived, true, 0, 20, default);
        var notification = Assert.Single(rows);
        Assert.Equal("رسالة تواصل جديدة", notification.Title);
        Assert.DoesNotContain("Private", notification.Description);
        Assert.Equal($"/Admin/ContactMessages/Details?id={contactId:D}", await inbox.OpenAsync(first, NotificationAudience.Admin, notification.Id, default));
        Assert.Equal(ContactStatus.New, (await db.ContactMessages.AsNoTracking().SingleAsync(c => c.Id == contactId)).Status);
        Assert.True(await db.PlatformNotifications.AnyAsync(n => n.RecipientId == second && n.RelatedGuid == contactId && n.ReadAtUtc == null));
    }

    [NotificationSqlFact]
    public async Task Subscription_notice_requires_a_confirmed_payment_and_replay_does_not_duplicate_it()
    {
        var clock = new TestClock();
        await using var db = await OpenAsync(clock);
        var member = await CreateUserAsync(db, "MEMBER");
        var admin = await CreateUserAsync(db, "ADMIN");
        var payments = new SubscriptionPayments(db, clock, new TestPaymentGateway(), new PeerSessionService(db, clock));
        var quote = Assert.IsType<Payment>(await payments.QuoteAsync(member, BillingPeriod.Monthly, default));
        Assert.False(await db.PlatformNotifications.AnyAsync(n => n.RecipientId == member));
        Assert.True(await payments.ProcessAsync(member, quote.ProviderReference, SimulatedOutcome.Success, default));
        Assert.True(await payments.ProcessAsync(member, quote.ProviderReference, SimulatedOutcome.Success, default));
        Assert.Single(await db.PlatformNotifications.AsNoTracking().Where(n =>
            n.RecipientId == member && n.Kind == NotificationKind.PlusActivated).ToListAsync());
        Assert.Single(await db.PlatformNotifications.AsNoTracking().Where(n =>
            n.RecipientId == admin && n.Kind == NotificationKind.AdminPlusPayment && n.RelatedId == quote.Id).ToListAsync());
        var failed = Assert.IsType<Payment>(await payments.QuoteAsync(member, BillingPeriod.Monthly, default));
        Assert.True(await payments.ProcessAsync(member, failed.ProviderReference, SimulatedOutcome.Failure, default));
        Assert.True(await db.PlatformNotifications.AnyAsync(n => n.RecipientId == member &&
            n.Kind == NotificationKind.PaymentFailed && n.RelatedId == failed.Id));
        Assert.False(await db.PlatformNotifications.AnyAsync(n => n.RecipientId == member && n.Kind == NotificationKind.PlusCancelled));
    }

    private static async Task<ApplicationDbContext> OpenAsync(TimeProvider clock)
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(Connection).Options, Enabled, clock);
        try
        {
            Assert.Equal(Catalog, await db.Database.SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]").SingleAsync());
            Assert.Contains("20261224171950_PlatformNotifications", await db.Database.GetAppliedMigrationsAsync());
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static async Task<Guid> CreateUserAsync(ApplicationDbContext db, string roleName, AccountStatus state = AccountStatus.Active)
    {
        var role = await db.Roles.SingleOrDefaultAsync(r => r.NormalizedName == roleName);
        if (role is null)
        {
            role = new IdentityRole<Guid> { Id = Guid.NewGuid(), Name = roleName == "ADMIN" ? "Admin" : "Member", NormalizedName = roleName };
            db.Roles.Add(role);
        }
        var id = Guid.NewGuid();
        var email = $"test-{id:N}@notifications.example.invalid";
        db.Users.Add(new() { Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), FullName = "Synthetic Notification Member", EmailConfirmed = true,
            IsProfileComplete = true, Status = state, SecurityStamp = Guid.NewGuid().ToString() });
        db.UserRoles.Add(new() { UserId = id, RoleId = role.Id });
        await db.SaveChangesAsync();
        return id;
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2090, 2, 1, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestPaymentGateway : IPaymentGateway
    {
        public bool Enabled => true;
        public string Provider => "SkillSwapSimulation";
        public PaymentStatus Process(SimulatedOutcome outcome) => outcome switch
        {
            SimulatedOutcome.Success => PaymentStatus.Paid,
            SimulatedOutcome.Failure => PaymentStatus.Failed,
            _ => PaymentStatus.Cancelled
        };
    }
}
