using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;
using SkillsSwap;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;
using SkillsSwap.Services.Email;

var builder = WebApplication.CreateBuilder(args);
var defenseDemo = DefenseDemoMode.FromConfiguration(
    builder.Configuration.GetValue<bool>("DefenseDemo:Enabled"), builder.Environment.IsDevelopment());
builder.Services.AddSingleton(defenseDemo);
builder.Services.AddScoped<DefenseDemoSessionService>();
builder.Services.AddSingleton(sp => new NotificationSettings(!defenseDemo.Enabled &&
    sp.GetRequiredService<IConfiguration>().GetValue<bool>("Notifications:Enabled")));
builder.Services.AddScoped<NotificationInbox>();
builder.Services.AddHostedService<NotificationReminderWorker>();
if (defenseDemo.Enabled)
{
    builder.Configuration["AccountEmail:EnableDevelopmentPreview"] = "true";
    builder.Configuration["AccountEmail:PublicBaseUrl"] = "https://localhost:7198";
    builder.Configuration["ExpertBooking:IncludedCompensation"] = "2.50";
    builder.Configuration["Payments:EnableSimulation"] = "true";
    builder.Configuration["AdminSeed:Email"] = builder.Configuration["DefenseDemo:AdminEmail"];
    builder.Configuration["AdminSeed:Password"] = builder.Configuration["DefenseDemo:AdminPassword"];
    builder.Configuration["ExpertDocuments:AllowTrustedLocalUpload"] = "true";
    builder.Configuration["ExpertDocuments:StorageRoot"] = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkillsSwap", "DefenseDemoDocuments");
    builder.Services.AddAntiforgery(options => options.Cookie.Name = "SkillsSwap.DefenseDemo.Csrf");
}

builder.Services.AddControllersWithViews(options => options.Conventions.Add(new CleanPageUrls()));
builder.Services.AddOptions<AcademicPathOptions>().BindConfiguration("AcademicPath")
    .PostConfigure(o => { if (defenseDemo.Enabled) o.Enabled = false; })
    .Validate(o => o.DailyLimit is >= 1 and <= 20 && o.TimeoutSeconds is >= 1 and <= 180,
        "Invalid academic path generation limits.").ValidateOnStart();
builder.Services.AddHttpClient<OllamaAcademicPathClient>(client =>
{
    client.BaseAddress = new Uri("http://127.0.0.1:11434/");
    client.Timeout = Timeout.InfiniteTimeSpan;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
builder.Services.AddScoped<AcademicPathGenerationService>();
builder.Services.AddScoped<ChatPdfStorage>();
if (builder.Environment.IsDevelopment()) builder.Services.AddHostedService<ChatPdfCleanupWorker>();
builder.Services.AddScoped<CatalogueService>();
builder.Services.AddScoped<SkillDiscoveryService>();
builder.Services.AddScoped<PeerRequestService>();
builder.Services.AddScoped<PeerSessionService>();
builder.Services.AddScoped<PlusEntitlement>();
builder.Services.AddOptions<ExpertBookingOptions>().BindConfiguration("ExpertBooking")
    .Validate(o => o.IncludedCompensation is > 0 and <= 99999999.99m && decimal.Round(o.IncludedCompensation, 2) == o.IncludedCompensation,
        "Invalid fixed expert compensation.").ValidateOnStart();
builder.Services.AddOptions<ExpertDocumentOptions>().BindConfiguration("ExpertDocuments")
    .Validate(o => o.DocumentBytes is > 0 and <= ExpertDocumentOptions.MaxDocumentBytes &&
        o.BatchBytes >= o.DocumentBytes && o.BatchBytes <= ExpertDocumentOptions.MaxBatchBytes &&
        (o.StorageRoot is null || Path.IsPathFullyQualified(o.StorageRoot)), "Invalid expert document configuration.")
    .ValidateOnStart();
builder.Services.AddSingleton<IExpertMalwareScanner, UnavailableExpertMalwareScanner>();
builder.Services.AddSingleton<ExpertDocumentStorage>();
builder.Services.AddScoped<ExpertDocumentService>();
builder.Services.AddScoped<ExpertApplicationRules>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<LocalExpertDocuments>();
builder.Services.AddSingleton<IExpertUploadReadiness>(sp => sp.GetRequiredService<LocalExpertDocuments>());
builder.Services.AddScoped<ExpertMemberWorkflow>();
builder.Services.AddScoped<ExpertMemberQueries>();
builder.Services.AddScoped<ExpertAdminReview>();
builder.Services.AddScoped<ExpertEligibilityService>();
builder.Services.AddScoped<ExpertAvailabilityService>();
builder.Services.AddScoped<ExpertSlotService>();
builder.Services.AddScoped<ExpertBookingLedger>();
builder.Services.AddScoped<ExpertBookingService>();
builder.Services.AddScoped<ExpertSettlementService>();
builder.Services.AddScoped<ExpertAdminQueries>();
builder.Services.AddScoped<IAuthorizationHandler, ExpertReviewAuthorization>();
builder.Services.AddScoped<IAuthorizationHandler, AdminAccountAuthorization>();
builder.Services.AddScoped<SubscriptionPayments>();
builder.Services.AddOptions<PayPalSandboxOptions>().BindConfiguration("Payments:PayPalSandbox")
    .PostConfigure(o => { if (defenseDemo.Enabled || !builder.Environment.IsDevelopment()) o.Enabled = false; });
builder.Services.AddHttpClient<PayPalSandboxClient>(client =>
{
    client.BaseAddress = PayPalSandboxOptions.Api;
    client.Timeout = Timeout.InfiniteTimeSpan;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
builder.Services.AddScoped<PayPalCheckoutService>();
builder.Services.AddSingleton<IPaymentGateway, SimulatedPaymentGateway>();
builder.Services.AddHostedService<ExpertCreditWorker>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOptions<SessionCompletionOptions>().BindConfiguration("SessionCompletion")
    .Validate(o => o.IntervalSeconds is >= 1 and <= 3600, "Invalid session completion interval.")
    .ValidateOnStart();
builder.Services.AddHostedService<SessionCompletionWorker>();
builder.Services.AddSingleton<IAuthorizationHandler, RequestAuthorization>();
builder.Services.AddScoped<AdminPeopleService>();
builder.Services.AddScoped<AdminOperationsService>();
builder.Services.AddScoped<ContactMessagesService>();
builder.Services.Configure<AccountEmailOptions>(builder.Configuration.GetSection(AccountEmailOptions.SectionName));
builder.Services.AddSingleton<AccountEmailLinks>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<AccountEmailCooldown>();
builder.Services.AddOptions<ConfirmationTokenOptions>().BindConfiguration("AccountEmail:ConfirmationToken")
    .Validate(o => o.TokenLifespan >= TimeSpan.FromMinutes(1) && o.TokenLifespan <= TimeSpan.FromDays(7), "Invalid confirmation token lifetime.").ValidateOnStart();
builder.Services.AddOptions<ResetTokenOptions>().BindConfiguration("AccountEmail:ResetToken")
    .Validate(o => o.TokenLifespan >= TimeSpan.FromMinutes(1) && o.TokenLifespan <= TimeSpan.FromDays(1), "Invalid reset token lifetime.").ValidateOnStart();
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Services.Configure<AccountRateLimitOptions>(builder.Configuration.GetSection(AccountRateLimitOptions.SectionName));
if (AccountEmailOptions.PreviewAllowed(builder.Environment,
    builder.Configuration.GetValue<bool>($"{AccountEmailOptions.SectionName}:EnableDevelopmentPreview")))
    builder.Services.AddScoped<IAccountEmailSender, DevelopmentAccountEmailSender>();
else
{
    builder.Services.AddScoped<SmtpAccountEmailSender>();
    builder.Services.AddSingleton<QueuedAccountEmailSender>();
    builder.Services.AddSingleton<IAccountEmailSender>(sp => sp.GetRequiredService<QueuedAccountEmailSender>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<QueuedAccountEmailSender>());
}
builder.Services.AddScoped<IAuthorizationHandler, MemberStateAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, MemberAuthorizationResultHandler>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AdminAccountRequirement.Policy, policy => policy.RequireAuthenticatedUser().RequireRole("Admin")
        .AddRequirements(new AdminAccountRequirement()));
    options.AddPolicy(ExpertReviewRequirement.Policy, policy => policy.RequireAuthenticatedUser().RequireRole("Admin")
        .AddRequirements(new ExpertReviewRequirement()));
    options.AddPolicy(SecurityPolicies.ActiveMember, policy =>
        policy.RequireAuthenticatedUser().AddRequirements(new ActiveMemberRequirement()));
    options.AddPolicy(SecurityPolicies.CompleteProfile, policy =>
        policy.RequireAuthenticatedUser().AddRequirements(new CompleteProfileRequirement()));
});
builder.Services.AddOptions<SkillsSwap.Models.VideoMeetingOptions>().BindConfiguration("VideoMeeting")
    .Validate(o => o.Domain == "meet.jit.si" && o.OpeningMinutes is >= 0 and <= 120,
        "Invalid video meeting domain or opening margin.")
    .ValidateOnStart();
if (!defenseDemo.Enabled)
{
    builder.Services.AddOptions<GeminiChatbotOptions>().BindConfiguration("Gemini");
    builder.Services.AddScoped<ChatbotPlatformKnowledge>();
    builder.Services.AddSingleton<GeminiChatbotService>();
    builder.Services.AddOptions<GeminiLiveOptions>().BindConfiguration("GeminiLive");
    builder.Services.AddSingleton<GeminiLiveService>();
    builder.Services.AddHttpClient(GeminiChatbotService.ClientName, client =>
    {
        client.BaseAddress = new Uri("https://generativelanguage.googleapis.com/");
        client.Timeout = TimeSpan.FromSeconds(12);
        client.MaxResponseContentBufferSize = 64 * 1024;
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
      .RemoveAllLoggers();
}

var rateLimits = builder.Configuration.GetSection(AccountRateLimitOptions.SectionName).Get<AccountRateLimitOptions>() ?? new();
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("gemini-live", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 6, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy(SkillsSwap.Controllers.ContactController.RatePolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(10), QueueLimit = 0 }));
    options.AddPolicy("gemini-chatbot", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 4, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("academic-path-generation", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("academic-path-acceptance", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("expert-member-write", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ??
        context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ==
            SkillsSwap.Controllers.ContactController.RatePolicy)
        {
            await context.HttpContext.Response.WriteAsync(context.HttpContext.Request.Query["lang"] == "ar"
                ? "تم إرسال محاولات كثيرة. انتظر قليلًا ثم حاول مرة أخرى."
                : "Too many contact submissions. Please wait and try again.", cancellationToken);
            return;
        }
        await context.HttpContext.Response.WriteAsync("Too many requests. Please wait and try again.", cancellationToken);
    };
    options.AddPolicy("subscription-payment", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("learning-chat-send", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("account-sensitive", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, rateLimits.SensitivePermitLimit), Window = TimeSpan.FromMinutes(Math.Max(1, rateLimits.WindowMinutes)), QueueLimit = 0 }));
    options.AddPolicy("account-registration", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, rateLimits.RegistrationPermitLimit), Window = TimeSpan.FromMinutes(Math.Max(1, rateLimits.WindowMinutes)), QueueLimit = 0 }));
});
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(defenseDemo.Enabled ? DefenseDemoMode.DatabaseConnection : builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
    {
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        options.SignIn.RequireConfirmedEmail = true;
        options.Tokens.EmailConfirmationTokenProvider = "SkillsSwapConfirmation";
        options.Tokens.PasswordResetTokenProvider = "SkillsSwapReset";
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
        options.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders()
    .AddTokenProvider<ConfirmationTokenProvider>("SkillsSwapConfirmation")
    .AddTokenProvider<ResetTokenProvider>("SkillsSwapReset");

var google = builder.Configuration.GetSection("Authentication:Google");
if (!defenseDemo.Enabled && !string.IsNullOrWhiteSpace(google["ClientId"]) &&
    !string.IsNullOrWhiteSpace(google["ClientSecret"]))
{
    builder.Services.AddAuthentication().AddGoogle(options =>
    {
        options.ClientId = google["ClientId"]!;
        options.ClientSecret = google["ClientSecret"]!;
        options.SignInScheme = IdentityConstants.ExternalScheme;
        options.UsePkce = true;
        options.UserInformationEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
        options.ClaimActions.Remove(ClaimTypes.NameIdentifier);
        options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "sub");
        options.ClaimActions.MapJsonKey("google:email_verified", "email_verified");
        options.ClaimActions.MapJsonKey("google:hosted_domain", "hd");
        options.Events.OnRemoteFailure = context =>
        {
            context.Response.Redirect("/login.html?google=failed");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });
}

builder.Services.AddOptions<MemberPasskeyOptions>().BindConfiguration("Passkeys")
    .PostConfigure(options => { if (defenseDemo.Enabled) options.Enabled = false; });
builder.Services.Configure<IdentityPasskeyOptions>(options =>
{
    options.ServerDomain = "localhost";
    options.UserVerificationRequirement = "required";
    options.ResidentKeyRequirement = "required";
    options.AuthenticatorTimeout = TimeSpan.FromMinutes(2);
    options.ValidateOrigin = context => ValueTask.FromResult(!context.CrossOrigin &&
        string.Equals(context.Origin, MemberPasskeyOptions.Origin, StringComparison.Ordinal));
});

builder.Services.ConfigureApplicationCookie(options =>
{
    if (defenseDemo.Enabled) options.Cookie.Name = "SkillsSwap.DefenseDemo.Identity";
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Status/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.SlidingExpiration = true;
});

var app = builder.Build();
var notifications = app.Services.GetRequiredService<NotificationSettings>();

if (notifications.Enabled)
{
    using var notificationScope = app.Services.CreateScope();
    var db = notificationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    try
    {
        if (!await db.Database.SqlQueryRaw<int>(
                "SELECT CASE WHEN OBJECT_ID(N'dbo.PlatformNotifications', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]")
            .AnyAsync(value => value == 1))
        {
            notifications.DisableUntilRestart();
            app.Logger.LogWarning("Platform notifications are disabled until the notification migration is applied.");
        }
    }
    catch (System.Data.Common.DbException ex)
    {
        notifications.DisableUntilRestart();
        app.Logger.LogWarning("Platform notifications are unavailable ({ErrorType}).", ex.GetType().Name);
    }
}

using (var scope = app.Services.CreateScope())
{
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    foreach (var roleName in new[] { "Member", "Admin" })
    {
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            await roleManager.CreateAsync(
                new IdentityRole<Guid>(roleName)
            );
        }
    }

    await IdentitySeeder.SeedAdminAsync(
        scope.ServiceProvider,
        builder.Configuration
    );
}

if (defenseDemo.Enabled)
{
    app.Use(async (context, next) =>
    {
        if (context.Connection.RemoteIpAddress is not { } address ||
            !System.Net.IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await next();
    });
}

app.UseStaticFiles();
app.UseRouting();
CleanPageUrls.RedirectLegacyPages(app);
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
if (app.Environment.IsDevelopment() && !defenseDemo.Enabled)
{
    app.UseWhen(context => context.Request.Path == "/ai-chatbot/live/socket",
        branch => branch.UseWebSockets());
}
app.MapControllerRoute("areas", "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}");
app.MapControllerRoute("default", "{controller}/{action}/{id?}");

app.Run();

public partial class Program;
