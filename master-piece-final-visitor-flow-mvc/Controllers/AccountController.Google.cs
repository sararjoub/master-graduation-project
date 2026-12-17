using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;
using SkillsSwap.Security;
using SkillsSwap.Services;

namespace SkillsSwap.Controllers;

public partial class AccountController
{
    private const string GoogleProvider = GoogleDefaults.AuthenticationScheme;

    private async Task<bool> GoogleAvailableAsync() =>
        Request.IsHttps && await HttpContext.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>()
            .GetSchemeAsync(GoogleProvider) is not null;

    [HttpPost("/account/google"), AllowAnonymous, ValidateAntiForgeryToken, EnableRateLimiting("account-sensitive")]
    public async Task<IActionResult> StartGoogle(string? returnUrl)
    {
        if (!await GoogleAvailableAsync()) return NotFound();
        if (User.Identity?.IsAuthenticated == true) return RedirectToAction(nameof(Dashboard));
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        var safeReturn = Url.IsLocalUrl(returnUrl) ? returnUrl : null;
        var properties = signInManager.ConfigureExternalAuthenticationProperties(GoogleProvider,
            Url.Action(nameof(GoogleCallback), new { returnUrl = safeReturn, lang = EmailLanguage() }));
        properties.Items["google:flow"] = "login";
        return Challenge(properties, GoogleProvider);
    }

    [HttpGet("/account/google/complete"), AllowAnonymous]
    public async Task<IActionResult> GoogleCallback(string? returnUrl)
    {
        PrivateTokenResponse();
        if (!await GoogleAvailableAsync()) return NotFound();
        if (User.Identity?.IsAuthenticated == true) return RedirectToAction(nameof(Dashboard));
        var info = await signInManager.GetExternalLoginInfoAsync();
        if (info is null || info.LoginProvider != GoogleProvider ||
            info.AuthenticationProperties?.Items.TryGetValue("google:flow", out var flow) != true || flow != "login")
            return await GoogleErrorAsync("failed");

        var linked = await userManager.FindByLoginAsync(GoogleProvider, info.ProviderKey);
        if (linked is not null) return await SignInGoogleMemberAsync(linked, info, returnUrl);

        var email = VerifiedGoogleEmail(info.Principal);
        if (email is null) return await GoogleErrorAsync("email");
        if (await userManager.FindByEmailAsync(email) is not null) return await GoogleErrorAsync("existing");
        if (!GoogleHostsEmail(info.Principal, email)) return await GoogleErrorAsync("email");

        return View("GoogleRegistration", new GoogleRegistrationViewModel(
            Url.IsLocalUrl(returnUrl) ? returnUrl : null));
    }

    [HttpPost("/account/google/register"), AllowAnonymous, ValidateAntiForgeryToken, EnableRateLimiting("account-registration")]
    public async Task<IActionResult> RegisterGoogle(bool acceptTerms, string? returnUrl,
        [FromServices] PeerSessionService locks, CancellationToken ct)
    {
        PrivateTokenResponse();
        if (!await GoogleAvailableAsync()) return NotFound();
        if (User.Identity?.IsAuthenticated == true) return RedirectToAction(nameof(Dashboard));
        var info = await signInManager.GetExternalLoginInfoAsync();
        if (info is null || info.LoginProvider != GoogleProvider ||
            info.AuthenticationProperties?.Items.TryGetValue("google:flow", out var flow) != true || flow != "login")
            return await GoogleErrorAsync("failed");

        var email = VerifiedGoogleEmail(info.Principal);
        if (email is null || !GoogleHostsEmail(info.Principal, email)) return await GoogleErrorAsync("email");
        if (!acceptTerms)
        {
            ModelState.AddModelError(string.Empty, Request.Query["lang"] == "ar"
                ? "وافق على الشروط لمتابعة إنشاء الحساب." : "Accept the terms to create your account.");
            return View("GoogleRegistration", new GoogleRegistrationViewModel(
                Url.IsLocalUrl(returnUrl) ? returnUrl : null));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await locks.LockAsync("SkillSwap:GoogleAccounts", ct)) return await GoogleErrorAsync("failed");
        var linked = await userManager.FindByLoginAsync(GoogleProvider, info.ProviderKey);
        if (linked is not null)
        {
            await transaction.CommitAsync(ct);
            return await SignInGoogleMemberAsync(linked, info, returnUrl);
        }

        if (await userManager.FindByEmailAsync(email) is not null) return await GoogleErrorAsync("existing");
        var name = info.Principal.FindFirstValue(ClaimTypes.Name)?.Trim();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), Email = email, UserName = email, EmailConfirmed = true,
            FullName = string.IsNullOrWhiteSpace(name) ? string.Empty : name[..Math.Min(name.Length, 120)]
        };
        try
        {
            if (!(await userManager.CreateAsync(user)).Succeeded ||
                !(await userManager.AddToRoleAsync(user, "Member")).Succeeded ||
                !(await userManager.AddLoginAsync(user, info)).Succeeded)
                return await GoogleErrorAsync("failed");
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return await GoogleErrorAsync("failed");
        }

        // Only a trusted local checkout destination is retained through onboarding.
        var checkoutReturn = Enum.GetValues<BillingPeriod>()
            .Any(period => returnUrl == $"/subscription-checkout.html?period={period}") ? returnUrl : null;
        return await SignInGoogleMemberAsync(user, info, checkoutReturn);
    }

    private async Task<IActionResult> SignInGoogleMemberAsync(ApplicationUser user, ExternalLoginInfo info, string? returnUrl)
    {
        if (!await IsPasskeyMemberAsync(user)) return await GoogleErrorAsync("failed");
        var result = await signInManager.ExternalLoginSignInAsync(GoogleProvider, info.ProviderKey,
            isPersistent: false, bypassTwoFactor: false);
        if (!result.Succeeded) return await GoogleErrorAsync("failed");
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        if (!user.IsProfileComplete && !Enum.GetValues<BillingPeriod>()
                .Any(period => returnUrl == $"/subscription-checkout.html?period={period}"))
            returnUrl = null;
        return await LoginDestinationAsync(user, returnUrl);
    }

    private async Task<IActionResult> GoogleErrorAsync(string status)
    {
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        return RedirectToAction(nameof(Login),
            new { google = status, lang = EmailLanguage() });
    }

    private static string? VerifiedGoogleEmail(ClaimsPrincipal principal)
    {
        var email = principal.FindFirstValue(ClaimTypes.Email);
        return bool.TryParse(principal.FindFirstValue("google:email_verified"), out var verified) && verified &&
            email is { Length: > 0 and <= 256 } && new EmailAddressAttribute().IsValid(email) ? email : null;
    }

    private static bool GoogleHostsEmail(ClaimsPrincipal principal, string email) =>
        email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase) ||
        !string.IsNullOrWhiteSpace(principal.FindFirstValue("google:hosted_domain"));
}
