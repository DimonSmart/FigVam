using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace FigVam.Server.Authentication;

internal static class RegistrationInvitationFlow
{
    private const string Cookie = "__Host-FigVam-Registration";
    private static CookieOptions Options() => new()
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/",
        MaxAge = RegistrationInvitations.PreparationLifetime, IsEssential = true
    };
    private static ITimeLimitedDataProtector Protector(IDataProtectionProvider provider) =>
        provider.CreateProtector("FigVam.RegistrationInvitation.v1").ToTimeLimitedDataProtector();

    internal static async Task<IResult> Prepare(HttpContext context, PrepareRegistrationRequest request,
        RegistrationInvitations invitations, IDataProtectionProvider protection, IConfiguration configuration, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!IdentityBrowserAuthentication.GoogleEnabled(configuration)) return Results.NotFound();
        if (context.User.Identity?.IsAuthenticated == true) return Results.Conflict(new { code = "ALREADY_SIGNED_IN" });
        context.Response.Cookies.Delete(Cookie, Options());
        var hash = RegistrationInvitations.HashCode(request.Code);
        if (hash is null || !await invitations.IsActiveAsync(hash, ct))
            return Results.BadRequest(new { code = "INVALID_INVITATION" });
        context.Response.Cookies.Append(Cookie, Protector(protection).Protect(hash, RegistrationInvitations.PreparationLifetime), Options());
        return Results.Ok(new { prepared = true });
    }

    internal static async Task<IResult> Challenge(HttpContext context, bool? register,
        SignInManager<FigVamIdentityUser> signIn, RegistrationInvitations invitations,
        IDataProtectionProvider protection, IConfiguration configuration, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!IdentityBrowserAuthentication.GoogleEnabled(configuration)) return Results.NotFound();
        var properties = signIn.ConfigureExternalAuthenticationProperties(GoogleDefaults.AuthenticationScheme, "/api/auth/google-callback");
        if (register == true)
        {
            string? hash = null;
            if (context.Request.Cookies.TryGetValue(Cookie, out var proof) && proof.Length <= 1024)
            {
                try { hash = Protector(protection).Unprotect(proof); }
                catch (Exception error) when (error is CryptographicException or FormatException or ArgumentException) { }
            }
            context.Response.Cookies.Delete(Cookie, Options());
            if (hash is null || !await invitations.IsActiveAsync(hash, ct))
                return Results.Redirect("/?auth_error=invalid_invitation");
            // ASP.NET protects OAuth state and the external sign-in ticket. The invitation
            // stays bound to this specific OAuth challenge and never appears in a URL.
            properties.Items[RegistrationInvitations.OAuthProperty] = hash;
        }
        return Results.Challenge(properties, [GoogleDefaults.AuthenticationScheme]);
    }
}

public sealed record PrepareRegistrationRequest(string? Code);
