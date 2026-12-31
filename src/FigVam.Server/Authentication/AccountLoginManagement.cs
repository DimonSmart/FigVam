using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;

namespace FigVam.Server.Authentication;

internal static class AccountLoginManagement
{
    internal const string LinkProperty = "figvam.account.google-link";
    internal static IResult EmailUnavailable() => Results.Json(new { code = "EMAIL_UNAVAILABLE" }, statusCode: 503);

    internal static void MapAccountLoginManagement(this WebApplication app)
    {
        app.MapGet("/api/auth/account", async (HttpContext context, UserManager<FigVamIdentityUser> users,
            SignInManager<FigVamIdentityUser> signIn, IConfiguration configuration, IIdentityEmailSender sender, IAntiforgery antiforgery) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            var hasPassword = await users.HasPasswordAsync(user);
            var googleLinked = (await users.GetLoginsAsync(user)).Any(l => l.LoginProvider == GoogleDefaults.AuthenticationScheme);
            var googleEnabled = IdentityBrowserAuthentication.GoogleEnabled(configuration);
            var passwordEnabled = configuration.GetValue("Authentication:PasswordEnabled", true);
            var canSignIn = await signIn.CanSignInAsync(user);
            return Results.Ok(new
            {
                user.Email, user.EmailConfirmed, hasPassword, googleLinked, googleEnabled, passwordEnabled,
                canUnlinkGoogle = googleLinked && passwordEnabled && hasPassword && canSignIn &&
                    (!user.RequiresEmailConfirmation || user.EmailConfirmed),
                canRemovePassword = hasPassword && googleLinked && googleEnabled && canSignIn,
                emailDeliveryEnabled = sender.IsConfigured,
                csrfToken = antiforgery.GetAndStoreTokens(context).RequestToken
            });
        }).RequireAuthorization();

        // The CSRF-protected form binds protected OAuth state to this exact actor.
        app.MapPost("/api/auth/link-google", async (HttpContext context, UserManager<FigVamIdentityUser> users,
            SignInManager<FigVamIdentityUser> signIn, IConfiguration configuration) =>
        {
            if (!IdentityBrowserAuthentication.GoogleEnabled(configuration)) return Results.NotFound();
            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            if ((await users.GetLoginsAsync(user)).Any(l => l.LoginProvider == GoogleDefaults.AuthenticationScheme))
                return Results.Conflict(new { code = "GOOGLE_ALREADY_LINKED" });
            var properties = signIn.ConfigureExternalAuthenticationProperties(GoogleDefaults.AuthenticationScheme,
                "/api/auth/google-callback", user.Id);
            properties.Items[LinkProperty] = user.Id;
            return Results.Challenge(properties, [GoogleDefaults.AuthenticationScheme]);
        }).RequireAuthorization();

        app.MapPost("/api/auth/unlink-google", async (ClaimsPrincipal principal, CurrentPasswordRequest request,
            UserManager<FigVamIdentityUser> users, SignInManager<FigVamIdentityUser> signIn, IConfiguration configuration) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            if (!configuration.GetValue("Authentication:PasswordEnabled", true) ||
                !await users.HasPasswordAsync(user) || !await signIn.CanSignInAsync(user) ||
                user.RequiresEmailConfirmation && !user.EmailConfirmed)
                return Results.Conflict(new { code = "LAST_LOGIN_METHOD" });
            if (string.IsNullOrEmpty(request.CurrentPassword) || !await users.CheckPasswordAsync(user, request.CurrentPassword))
                return Results.BadRequest(new { code = "PASSWORD_CHANGE_FAILED", errors = new[] { "PasswordMismatch" } });
            var login = (await users.GetLoginsAsync(user)).SingleOrDefault(l => l.LoginProvider == GoogleDefaults.AuthenticationScheme);
            if (login is not null)
            {
                if (!(await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey)).Succeeded)
                    return Results.Conflict(new { code = "UPDATE_FAILED" });
                await signIn.RefreshSignInAsync(user);
            }
            return Results.Ok(new { unlinked = true });
        }).RequireAuthorization();

        app.MapPost("/api/auth/remove-password", async (ClaimsPrincipal principal, CurrentPasswordRequest request,
            UserManager<FigVamIdentityUser> users, SignInManager<FigVamIdentityUser> signIn, IConfiguration configuration) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            if (!IdentityBrowserAuthentication.GoogleEnabled(configuration) || !await signIn.CanSignInAsync(user) ||
                !(await users.GetLoginsAsync(user)).Any(l => l.LoginProvider == GoogleDefaults.AuthenticationScheme))
                return Results.Conflict(new { code = "LAST_LOGIN_METHOD" });
            if (string.IsNullOrEmpty(request.CurrentPassword) || !await users.CheckPasswordAsync(user, request.CurrentPassword))
                return Results.BadRequest(new { code = "PASSWORD_CHANGE_FAILED", errors = new[] { "PasswordMismatch" } });
            if (!(await users.RemovePasswordAsync(user)).Succeeded)
                return Results.Conflict(new { code = "UPDATE_FAILED" });
            await signIn.RefreshSignInAsync(user);
            return Results.Ok(new { removed = true });
        }).RequireAuthorization();

        app.MapPost("/api/auth/register-password", async (RegisterPasswordRequest request, HttpContext context,
            RegistrationInvitations invitations, UserManager<FigVamIdentityUser> users,
            IIdentityEmailSender sender, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!configuration.GetValue("Authentication:PasswordEnabled", true)) return Results.NotFound();
            if (context.User.Identity?.IsAuthenticated == true) return Results.Conflict(new { code = "ALREADY_SIGNED_IN" });
            if (!sender.IsConfigured) return EmailUnavailable();
            var hash = RegistrationInvitations.HashCode(request.Code);
            var email = request.Email?.Trim();
            var name = request.Name?.Trim();
            if (hash is null || string.IsNullOrEmpty(email) || !IdentityBrowserAuthentication.IsValidEmail(email) ||
                !UserProfile.ValidName(name) || string.IsNullOrEmpty(request.Password))
                return Results.BadRequest(new { code = "INVALID_REGISTRATION" });
            var result = await invitations.RegisterPasswordAsync(hash, email, name!, request.Password, ct);
            if (result.User is null)
                return Results.BadRequest(new { code = result.Result is null ? "INVALID_INVITATION" : "PASSWORD_CHANGE_FAILED",
                    errors = result.Result?.Errors.Select(e => e.Code).ToArray() });
            try
            {
                var token = await users.GenerateEmailConfirmationTokenAsync(result.User);
                await sender.SendAsync(email, "Confirm your FigVam email", IdentityBrowserAuthentication.BuildConfirmationUrl(
                    configuration, "/api/auth/confirm-email", ("userId", result.User.Id), ("token", token)));
            }
            catch (Exception exception)
            {
                // Registration is committed. A resend does not consume another invitation.
                app.Logger.LogError(exception, "Unable to deliver registration email.");
                return Results.Ok(new { registered = true, confirmationSent = false });
            }
            return Results.Ok(new { registered = true, confirmationSent = true });
        }).AllowAnonymous();

        app.MapPost("/api/auth/request-password-reset", async (ResendConfirmationRequest request,
            UserManager<FigVamIdentityUser> users, IIdentityEmailSender sender, IConfiguration configuration,
            EmailConfirmationResendThrottle throttle) =>
        {
            if (!configuration.GetValue("Authentication:PasswordEnabled", true)) return Results.NotFound();
            var email = request.Email?.Trim();
            if (sender.IsConfigured && !string.IsNullOrWhiteSpace(email))
            {
                var user = await users.FindByEmailAsync(email);
                if (user is { Enabled: true, EmailConfirmed: true } && throttle.TryAcquire("reset:" + user.Id))
                {
                    try
                    {
                        var token = await users.GeneratePasswordResetTokenAsync(user);
                        // Fragments are not sent to web/proxy access logs.
                        var link = IdentityBrowserAuthentication.BuildConfirmationUrl(configuration, "/",
                            ("resetUser", user.Id), ("resetToken", token));
                        var uri = new UriBuilder(link);
                        uri.Fragment = uri.Query.TrimStart('?');
                        uri.Query = "";
                        await sender.SendAsync(email, "Reset your FigVam password", uri.Uri.AbsoluteUri);
                    }
                    catch (Exception exception) { app.Logger.LogError(exception, "Unable to deliver password reset email."); }
                }
            }
            return Results.Ok(new { requested = true });
        }).AllowAnonymous();

        app.MapPost("/api/auth/reset-password", async (ResetPasswordRequest request, IConfiguration configuration,
            UserManager<FigVamIdentityUser> users) =>
        {
            if (!configuration.GetValue("Authentication:PasswordEnabled", true)) return Results.NotFound();
            if (string.IsNullOrEmpty(request.UserId) || string.IsNullOrEmpty(request.Token) || string.IsNullOrEmpty(request.NewPassword))
                return Results.BadRequest(new { code = "INVALID_PASSWORD_RESET" });
            var user = await users.FindByIdAsync(request.UserId);
            if (user is not { Enabled: true, EmailConfirmed: true })
                return Results.BadRequest(new { code = "INVALID_PASSWORD_RESET" });
            var result = await users.ResetPasswordAsync(user, request.Token, request.NewPassword);
            if (!result.Succeeded) return Results.BadRequest(new { code = "INVALID_PASSWORD_RESET", errors = result.Errors.Select(e => e.Code) });
            return Results.Ok(new { changed = true });
        }).AllowAnonymous();
    }

    internal static async Task<IResult> CompleteGoogleLink(HttpContext context, string linkUserId, string email,
        ExternalLoginInfo info, UserManager<FigVamIdentityUser> users, SignInManager<FigVamIdentityUser> signIn)
    {
        var user = await users.GetUserAsync(context.User);
        const string failed = "/?account_status=google_link_failed";
        if (user is null || !user.Enabled || user.Id != linkUserId || await users.IsLockedOutAsync(user))
            return Results.Redirect(failed);
        if (await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey) is { } owner)
            return Results.Redirect(owner.Id == user.Id ? "/?account_status=google_linked" : failed);
        if (await users.FindByEmailAsync(email) is { } emailOwner && emailOwner.Id != user.Id ||
            (await users.GetLoginsAsync(user)).Any(l => l.LoginProvider == GoogleDefaults.AuthenticationScheme))
            return Results.Redirect(failed);
        if (!(await users.AddLoginAsync(user, info)).Succeeded) return Results.Redirect(failed);
        await signIn.RefreshSignInAsync(user);
        return Results.Redirect("/?account_status=google_linked");
    }
}
public sealed record RegisterPasswordRequest(string? Code, string? Email, string? Name, string? Password);
public sealed record ResetPasswordRequest(string? UserId, string? Token, string? NewPassword);
public sealed record CurrentPasswordRequest(string? CurrentPassword);
