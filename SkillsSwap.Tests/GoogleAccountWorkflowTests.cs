using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Tests;

public sealed partial class ExpertMemberWorkflowTests
{
    [SqlServerExpertFoundationFact]
    public async Task Google_sign_in_preserves_existing_accounts_and_requires_terms_for_new_members()
    {
        await using var fixture = await Fixture.CreateAsync(ready: false);
        using var host = fixture.Host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestGoogle>(
                "Google", _ => { });
        }));
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existingEmail = Guid.NewGuid().ToString("N") + "@gmail.com";
        await db.Users.Where(user => user.Id == fixture.Other).ExecuteUpdateAsync(row => row
            .SetProperty(user => user.Email, existingEmail)
            .SetProperty(user => user.NormalizedEmail, existingEmail.ToUpperInvariant())
            .SetProperty(user => user.EmailConfirmed, true));

        var newEmail = Guid.NewGuid().ToString("N") + "@gmail.com";
        HttpClient Browser(string email, bool verified = true)
        {
            var browser = host.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            browser.DefaultRequestHeaders.Add("X-Test-Google-Email", email);
            browser.DefaultRequestHeaders.Add("X-Test-Google-Verified", verified.ToString());
            return browser;
        }

        async Task<HttpResponseMessage> Post(HttpClient browser, string path, string page,
            params (string Key, string Value)[] fields)
        {
            var values = fields.ToDictionary(field => field.Key, field => field.Value);
            values["__RequestVerificationToken"] = Field(await browser.GetStringAsync(page), "__RequestVerificationToken");
            return await browser.PostAsync(path, new FormUrlEncodedContent(values));
        }

        async Task<HttpResponseMessage> Google(HttpClient browser, string path = "/account/google", string page = "/login.html")
        {
            using var challenge = await Post(browser, path, page, ("returnUrl", "https://example.com/"));
            Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
            return await browser.GetAsync(challenge.Headers.Location);
        }

        try
        {
            using var registration = Browser(newEmail);
            Assert.Contains("Continue with Google", await registration.GetStringAsync("/login.html"));
            using var direct = await registration.GetAsync("/account/google/complete");
            Assert.Contains("google=failed", direct.Headers.Location!.OriginalString);
            using var csrf = await registration.PostAsync("/account/google/register", new FormUrlEncodedContent([]));
            Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);

            using var first = await Google(registration);
            Assert.Contains("I agree", await first.Content.ReadAsStringAsync());
            using var rejectedTerms = await Post(registration, "/account/google/register", first.RequestMessage!.RequestUri!.PathAndQuery);
            Assert.Contains("Accept the terms", await rejectedTerms.Content.ReadAsStringAsync());
            Assert.False(await db.Users.AnyAsync(user => user.Email == newEmail));
            using var created = await Post(registration, "/account/google/register", first.RequestMessage.RequestUri.PathAndQuery,
                ("acceptTerms", "true"), ("returnUrl", "https://example.com/"));
            Assert.StartsWith("/profile-setup.html", created.Headers.Location!.OriginalString);
            Assert.Equal(1, await db.Users.CountAsync(user => user.Email == newEmail && user.EmailConfirmed && !user.IsProfileComplete));
            Assert.Equal(1, await db.UserLogins.CountAsync(login => login.LoginProvider == "Google" && login.ProviderKey == newEmail));

            using var unverifiedBrowser = Browser("unverified@gmail.com", verified: false);
            using var unverified = await Google(unverifiedBrowser);
            Assert.Contains("google=email", unverified.Headers.Location!.OriginalString);

            using var returning = Browser(existingEmail);
            using var conflict = await Google(returning);
            Assert.Contains("google=existing", conflict.Headers.Location!.OriginalString);
            Assert.False(await db.UserLogins.AnyAsync(login => login.UserId == fixture.Other));
            using var returningNewMember = Browser(newEmail);
            using var login = await Google(returningNewMember);
            Assert.StartsWith("/profile-setup.html", login.Headers.Location!.OriginalString);

            await db.Users.Where(user => user.Email == newEmail).ExecuteUpdateAsync(
                row => row.SetProperty(user => user.Status, AccountStatus.Suspended));
            using var another = Browser(newEmail);
            using var suspended = await Google(another);
            Assert.Contains("google=failed", suspended.Headers.Location!.OriginalString);
        }
        finally
        {
            await db.UserLogins.Where(login => login.LoginProvider == "Google" &&
                (login.ProviderKey == newEmail || login.UserId == fixture.Other)).ExecuteDeleteAsync();
            await db.UserRoles.Where(role => db.Users.Any(user => user.Email == newEmail && user.Id == role.UserId)).ExecuteDeleteAsync();
            await db.Users.Where(user => user.Email == newEmail).ExecuteDeleteAsync();
        }
    }

    private sealed class TestGoogle(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

        protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            var email = Request.Headers["X-Test-Google-Email"].ToString();
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new(ClaimTypes.Email, email),
                new(ClaimTypes.NameIdentifier, email),
                new(ClaimTypes.Name, "Google Test Member"),
                new("google:email_verified", Request.Headers["X-Test-Google-Verified"].ToString())
            ], "Google"));
            await Context.SignInAsync(IdentityConstants.ExternalScheme, principal, properties);
            Response.Redirect(properties.RedirectUri!);
        }
    }
}
