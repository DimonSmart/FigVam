using System.Security.Claims;
using FigVam.Server.Mcp;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;

namespace FigVam.Server.Authentication;

public sealed class FigVamIdentityUser : IdentityUser
{
    public string? DisplayName { get; set; }
    public string? About { get; set; }
    public bool Enabled { get; set; } = true;
    public bool RequiresEmailConfirmation { get; set; }
    public bool IsAdmin { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginUtc { get; set; }
}

public sealed class FigVamIdentityDbContext(DbContextOptions<FigVamIdentityDbContext> options)
    : IdentityDbContext<FigVamIdentityUser>(options)
{
    public DbSet<RegistrationInvitation> RegistrationInvitations => Set<RegistrationInvitation>();
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<RegistrationInvitation>().HasIndex(i => i.CodeHash).IsUnique();
    }
}

public static class IdentityBrowserAuthentication
{
    public const string CsrfHeader = "X-CSRF-TOKEN";

    internal static bool GoogleEnabled(IConfiguration configuration)
    {
        var config = configuration.GetSection("Authentication");
        var configured = !string.IsNullOrWhiteSpace(config["Google:ClientId"]) &&
            !string.IsNullOrWhiteSpace(config["Google:ClientSecret"]);
        return config.GetValue("GoogleEnabled", config.GetValue<bool>("DeveloperAuthentication") ? configured : true);
    }

    public static void Configure(WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("Authentication");
        var google = config.GetSection("Google");
        var googleEnabled = GoogleEnabled(builder.Configuration);
        var passwordEnabled = config.GetValue("PasswordEnabled", true);
        if (!googleEnabled && !passwordEnabled)
            throw new InvalidOperationException("At least one authentication method must be enabled.");
        if (googleEnabled && (string.IsNullOrWhiteSpace(google["ClientId"]) ||
                              string.IsNullOrWhiteSpace(google["ClientSecret"])))
            throw new InvalidOperationException("Google authentication requires ClientId and ClientSecret.");

        var dataDir = builder.Configuration["Storage:Directory"];
        if (string.IsNullOrWhiteSpace(dataDir))
            throw new InvalidOperationException("Storage:Directory is required.");
        var directory = Path.GetFullPath(dataDir, builder.Environment.ContentRootPath);
        Directory.CreateDirectory(directory);
        var dbPath = Path.Combine(directory, "figvam-identity.sqlite");
        builder.Services.AddDbContext<FigVamIdentityDbContext>(options => options.UseSqlite($"Data Source={dbPath}"));
        builder.Services.AddIdentity<FigVamIdentityUser, IdentityRole>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.User.AllowedUserNameCharacters += " ";
            options.Password.RequiredLength = 8;
            options.Password.RequireNonAlphanumeric = false;
            options.SignIn.RequireConfirmedEmail = config.GetValue("RequireConfirmedEmail", false);
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            options.Lockout.MaxFailedAccessAttempts = 5;
        }).AddEntityFrameworkStores<FigVamIdentityDbContext>().AddDefaultTokenProviders();
        builder.Services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "__Host-FigVam";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = 401;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = 403;
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal = async context =>
            {
                await SecurityStampValidator.ValidatePrincipalAsync(context);
                if (context.Principal?.Identity?.IsAuthenticated != true) return;
                var manager = context.HttpContext.RequestServices.GetRequiredService<UserManager<FigVamIdentityUser>>();
                var user = await manager.GetUserAsync(context.Principal!);
                if (user is null || !user.Enabled || await manager.IsLockedOutAsync(user) ||
                    context.Principal.FindFirstValue(manager.Options.ClaimsIdentity.SecurityStampClaimType) != user.SecurityStamp)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                }
            };
        });
        if (googleEnabled)
        {
            builder.Services.AddAuthentication().AddGoogle(GoogleDefaults.AuthenticationScheme, options =>
            {
                options.ClientId = google["ClientId"]!;
                options.ClientSecret = google["ClientSecret"]!;
                options.SignInScheme = IdentityConstants.ExternalScheme;
                options.CallbackPath = "/signin-google";
                options.SaveTokens = false;
                options.Events.OnCreatingTicket = context =>
                {
                    if (!context.User.TryGetProperty("email_verified", out var verified) ||
                        verified.ValueKind != System.Text.Json.JsonValueKind.True)
                        throw new InvalidOperationException("Google email verification is missing.");
                    return Task.CompletedTask;
                };
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    context.Response.Redirect("/?auth_error=access_denied");
                    return Task.CompletedTask;
                };
            });
        }
        builder.Services.AddAntiforgery(options => options.HeaderName = CsrfHeader);
        var keys = Path.Combine(directory, "auth-keys");
        Directory.CreateDirectory(keys);
        builder.Services.AddDataProtection().SetApplicationName("FigVam")
            .PersistKeysToFileSystem(new DirectoryInfo(keys));
        builder.Services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder(IdentityConstants.ApplicationScheme)
                .RequireAuthenticatedUser().Build());
        builder.Services.AddScoped<IdentityUserDirectory>();
        builder.Services.AddScoped<RegistrationInvitations>();
        builder.Services.AddSingleton<IIdentityEmailSender, SmtpIdentityEmailSender>();
        builder.Services.AddSingleton<EmailConfirmationResendThrottle>();
    }

    public static void MapIdentityAuth(this WebApplication app)
    {
        app.MapGet("/api/auth/config", (IConfiguration configuration, IWebHostEnvironment environment, IIdentityEmailSender sender) =>
        {
            var developerAuthentication = configuration.GetValue<bool>("Authentication:DeveloperAuthentication");
            var passwordEnabled = configuration.GetValue("Authentication:PasswordEnabled", true);
            var seedEnabled = developerAuthentication && passwordEnabled && environment.IsDevelopment() &&
                configuration.GetValue<bool>("Authentication:DevelopmentUser:Enabled");
            var seed = configuration.GetSection("Authentication:DevelopmentUser");
            return Results.Ok(new
            {
                mode = "google",
                googleEnabled = GoogleEnabled(configuration),
                passwordEnabled,
                emailDeliveryEnabled = sender.IsConfigured,
                developerAuthentication,
                developerUserName = seedEnabled ? seed["UserName"] ?? "test user" : null,
                developerUserPassword = seedEnabled ? seed["Password"] : null
            });
        }).AllowAnonymous();

        app.MapGet("/api/auth/session", async (HttpContext context, UserManager<FigVamIdentityUser> manager,
            IAntiforgery antiforgery) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var user = context.User.Identity?.IsAuthenticated == true
                ? await manager.GetUserAsync(context.User) : null;
            if (user is null || !user.Enabled || await manager.IsLockedOutAsync(user))
                return Results.Ok(new { authenticated = false, csrfToken = antiforgery.GetAndStoreTokens(context).RequestToken });
            return Results.Ok(new
            {
                authenticated = true, actorId = user.Id, email = user.Email, name = user.DisplayName,
                admin = user.IsAdmin, csrfToken = antiforgery.GetAndStoreTokens(context).RequestToken
            });
        }).AllowAnonymous();

        app.MapPost("/api/auth/prepare-registration", RegistrationInvitationFlow.Prepare).AllowAnonymous();
        app.MapGet("/api/auth/login", RegistrationInvitationFlow.Challenge).AllowAnonymous();
        app.MapAccountLoginManagement();

        app.MapGet("/api/auth/google-callback", async (HttpContext context,
            SignInManager<FigVamIdentityUser> signIn, UserManager<FigVamIdentityUser> users,
            RegistrationInvitations invitations, IConfiguration configuration, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                var external = await context.AuthenticateAsync(IdentityConstants.ExternalScheme);
                string? linkUserId = null;
                external.Properties?.Items.TryGetValue(AccountLoginManagement.LinkProperty, out linkUserId);
                var info = await signIn.GetExternalLoginInfoAsync(linkUserId);
                var failed = linkUserId is not null ? "/?account_status=google_link_failed" : "/?auth_error=access_denied";
                if (!GoogleEnabled(configuration) || info is null || info.LoginProvider != GoogleDefaults.AuthenticationScheme ||
                    string.IsNullOrWhiteSpace(info.ProviderKey))
                    return Results.Redirect(failed);
                var emailClaim = info.Principal.FindFirstValue(ClaimTypes.Email);
                if (string.IsNullOrWhiteSpace(emailClaim)) return Results.Redirect(failed);
                string? hash = null;
                external.Properties?.Items.TryGetValue(RegistrationInvitations.OAuthProperty, out hash);
                if (linkUserId is not null)
                    return await AccountLoginManagement.CompleteGoogleLink(context, linkUserId, emailClaim, info, users, signIn);
                var user = await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
                if (user is null)
                {
                    user = await users.FindByEmailAsync(emailClaim);
                    if (user is null)
                    {
                        user = await invitations.RegisterGoogleAsync(info, emailClaim, hash,
                            configuration["Authentication:Google:BootstrapAdminEmail"], ct);
                        if (user is null) return Results.Redirect(hash is null
                            ? "/?auth_error=invitation_required" : "/?auth_error=invalid_invitation");
                    }
                    else
                    {
                        // Only legacy, passwordless accounts provisioned before invitations
                        // may enroll their first Google login. Do not merge other accounts.
                        if (!user.Enabled || user.PasswordHash is not null ||
                            await users.IsLockedOutAsync(user) || (await users.GetLoginsAsync(user)).Count != 0)
                            return Results.Redirect("/?auth_error=access_denied");
                        user.EmailConfirmed = true; // Google already verified this exact address.
                        if (!(await users.AddLoginAsync(user, info)).Succeeded)
                            return Results.Redirect("/?auth_error=access_denied");
                    }
                }
                if (!user.Enabled || !await signIn.CanSignInAsync(user) || await users.IsLockedOutAsync(user))
                    return Results.Redirect("/?auth_error=access_denied");
                if (string.IsNullOrWhiteSpace(user.DisplayName))
                    user.DisplayName = UserProfile.GoogleName(info.Principal);
                user.LastLoginUtc = DateTime.UtcNow;
                if (!(await users.UpdateAsync(user)).Succeeded)
                    return Results.Redirect("/?auth_error=access_denied");
                await signIn.SignInAsync(user, isPersistent: false);
                return Results.Redirect("/");
            }
            finally { await context.SignOutAsync(IdentityConstants.ExternalScheme); }
        }).AllowAnonymous();

        app.MapPost("/api/auth/password-login", async (PasswordLoginRequest request,
            IConfiguration config, SignInManager<FigVamIdentityUser> signIn,
            UserManager<FigVamIdentityUser> users) =>
        {
            if (!config.GetValue("Authentication:PasswordEnabled", true)) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password)) return Results.Unauthorized();
            var login = request.UserName.Trim();
            // The email-based login follows the current verified address; a distinct
            // legacy/development username remains usable.
            var user = IsValidEmail(login) ? await users.FindByEmailAsync(login) : await users.FindByNameAsync(login);
            if (user is null || !user.Enabled || user.RequiresEmailConfirmation && !user.EmailConfirmed)
                return Results.Unauthorized();
            var result = await signIn.PasswordSignInAsync(user, request.Password, false, true);
            if (!result.Succeeded) return Results.Unauthorized();
            user.LastLoginUtc = DateTime.UtcNow;
            if (!(await users.UpdateAsync(user)).Succeeded)
            {
                await signIn.SignOutAsync();
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
            return Results.Ok(new { authenticated = true });
        }).AllowAnonymous();

        app.MapPost("/api/auth/logout", async (SignInManager<FigVamIdentityUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.Ok(new { signedOut = true });
        }).RequireAuthorization();

        // External delivery is intentionally provided by a deployment-specific sender.
        // Never return confirmation tokens or verification links in an HTTP response.
        app.MapPost("/api/auth/request-email-confirmation", async (
            ClaimsPrincipal principal, UserManager<FigVamIdentityUser> users,
            IIdentityEmailSender sender, IConfiguration configuration, EmailConfirmationResendThrottle throttle) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            if (user.EmailConfirmed) return Results.Ok(new { requested = true });
            if (string.IsNullOrWhiteSpace(user.Email)) return Results.BadRequest(new { code = "EMAIL_REQUIRED" });
            if (!sender.IsConfigured) return AccountLoginManagement.EmailUnavailable();
            if (!throttle.TryAcquire(user.Id)) return Results.StatusCode(429);
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            var url = BuildConfirmationUrl(configuration, "/api/auth/confirm-email", ("userId", user.Id), ("token", token));
            try { await sender.SendAsync(user.Email, "Confirm your FigVam email", url); }
            catch (Exception exception)
            {
                app.Logger.LogError(exception, "Unable to deliver identity confirmation.");
                return AccountLoginManagement.EmailUnavailable();
            }
            return Results.Ok(new { requested = true });
        }).RequireAuthorization();

        // An unauthenticated newly provisioned user may request a confirmation email.
        // The response intentionally does not disclose whether the address exists.
        app.MapPost("/api/auth/resend-confirmation", async (
            ResendConfirmationRequest request, UserManager<FigVamIdentityUser> users,
            IIdentityEmailSender sender, IConfiguration configuration,
            EmailConfirmationResendThrottle throttle) =>
        {
            // Respond identically for existing and unknown addresses, including when
            // delivery is unavailable, so an attacker cannot enumerate accounts.
            var email = request.Email?.Trim();
            if (sender.IsConfigured && !string.IsNullOrWhiteSpace(email))
            {
                var user = await users.FindByEmailAsync(email);
                if (user is { Enabled: true, EmailConfirmed: false } && !string.IsNullOrWhiteSpace(user.Email) &&
                    throttle.TryAcquire(user.Id))
                {
                    var token = await users.GenerateEmailConfirmationTokenAsync(user);
                    var url = BuildConfirmationUrl(configuration, "/api/auth/confirm-email",
                        ("userId", user.Id), ("token", token));
                    try
                    {
                        await sender.SendAsync(user.Email, "Confirm your FigVam email", url);
                    }
                    catch (Exception exception)
                    {
                        // An anonymous caller must not infer the existence of an account
                        // from transient SMTP failures. Log the cause on the server only.
                        app.Logger.LogError(exception, "Unable to resend identity email confirmation.");
                    }
                }
            }
            return Results.Ok(new { requested = true });
        }).AllowAnonymous();

        // Anonymous confirmation resends are intentionally limited per recipient as well as by the global limiter.
        app.MapGet("/api/auth/confirm-email", async (
            string userId, string token, UserManager<FigVamIdentityUser> users) =>
        {
            var user = await users.FindByIdAsync(userId);
            if (user is null || !user.Enabled) return Results.BadRequest(new { code = "INVALID_CONFIRMATION" });
            var result = await users.ConfirmEmailAsync(user, token);
            return result.Succeeded ? Results.Redirect("/?email_confirmed=true") :
                Results.BadRequest(new { code = "INVALID_CONFIRMATION" });
        }).AllowAnonymous();

        app.MapPost("/api/auth/request-email-change", async (
            ChangeEmailRequest request, ClaimsPrincipal principal,
            UserManager<FigVamIdentityUser> users, IIdentityEmailSender sender,
            IConfiguration configuration, EmailConfirmationResendThrottle throttle) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            if (!sender.IsConfigured) return AccountLoginManagement.EmailUnavailable();
            var email = request.NewEmail?.Trim();
            if (string.IsNullOrWhiteSpace(email) || !IsValidEmail(email))
                return Results.BadRequest(new { code = "INVALID_EMAIL" });
            if (string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { code = "EMAIL_UNCHANGED" });
            if (await users.FindByEmailAsync(email) is not null ||
                await users.FindByNameAsync(email) is { } existingName && existingName.Id != user.Id)
                return Results.Conflict(new { code = "EMAIL_IN_USE" });
            if (!throttle.TryAcquire("change:" + user.Id)) return Results.StatusCode(429);
            var token = await users.GenerateChangeEmailTokenAsync(user, email);
            var url = BuildConfirmationUrl(configuration, "/api/auth/confirm-email-change",
                ("userId", user.Id), ("email", email), ("token", token));
            try { await sender.SendAsync(email, "Confirm your new FigVam email", url); }
            catch (Exception exception)
            {
                app.Logger.LogError(exception, "Unable to deliver identity email change confirmation.");
                return AccountLoginManagement.EmailUnavailable();
            }
            return Results.Ok(new { requested = true });
        }).RequireAuthorization();

        app.MapGet("/api/auth/confirm-email-change", async (
            string userId, string email, string token, UserManager<FigVamIdentityUser> users,
            FigVamIdentityDbContext db, CancellationToken ct) =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var user = await users.FindByIdAsync(userId);
            if (user is null || !user.Enabled) return Results.BadRequest(new { code = "INVALID_CONFIRMATION" });
            if (!IsValidEmail(email)) return Results.BadRequest(new { code = "INVALID_EMAIL" });
            if (await users.FindByEmailAsync(email) is { } existing && existing.Id != user.Id ||
                await users.FindByNameAsync(email) is { } existingName && existingName.Id != user.Id)
                return Results.Conflict(new { code = "EMAIL_IN_USE" });
            var emailBasedLogin = user.UserName is { } name && IsValidEmail(name);
            var result = await users.ChangeEmailAsync(user, email, token);
            if (!result.Succeeded) return Results.BadRequest(new { code = "INVALID_CONFIRMATION" });
            // Identity rotates the security stamp. Change the email-based username
            // in the same transaction, preserving stable user IDs and Google login.
            if (emailBasedLogin && !(await users.SetUserNameAsync(user, email)).Succeeded)
                return Results.Conflict(new { code = "EMAIL_IN_USE" });
            await transaction.CommitAsync(ct);
            return Results.Redirect("/?email_changed=true");
        }).AllowAnonymous();

        app.MapPost("/api/auth/change-password", async (ChangePasswordRequest request,
            UserManager<FigVamIdentityUser> users, SignInManager<FigVamIdentityUser> signIn,
            ClaimsPrincipal principal, IConfiguration configuration) =>
        {
            if (!configuration.GetValue("Authentication:PasswordEnabled", true)) return Results.NotFound();
            var user = await users.GetUserAsync(principal);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            if (string.IsNullOrEmpty(request.NewPassword)) return Results.BadRequest(new { code = "PASSWORD_CHANGE_FAILED" });
            var hasPassword = await users.HasPasswordAsync(user);
            if (!hasPassword && !user.EmailConfirmed) return Results.BadRequest(new { code = "EMAIL_NOT_CONFIRMED" });
            var result = hasPassword
                ? string.IsNullOrEmpty(request.CurrentPassword) ? IdentityResult.Failed(new IdentityError { Code = "PasswordMismatch" })
                    : await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword)
                : await users.AddPasswordAsync(user, request.NewPassword);
            if (!result.Succeeded)
                return Results.BadRequest(new { code = "PASSWORD_CHANGE_FAILED", errors = result.Errors.Select(x => x.Code) });
            await signIn.RefreshSignInAsync(user);
            return Results.Ok(new { changed = true });
        }).RequireAuthorization();
    }

    internal static bool IsValidEmail(string email)
    {
        try { return email.Length <= 254 && new System.Net.Mail.MailAddress(email).Address.Equals(email, StringComparison.OrdinalIgnoreCase); }
        catch (Exception error) when (error is FormatException or ArgumentException) { return false; }
    }

    internal static string BuildConfirmationUrl(IConfiguration configuration, string path,
        params (string Key, string Value)[] parameters)
    {
        var origin = configuration["Authentication:PublicOrigin"];
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("Authentication:PublicOrigin must be an HTTPS origin.");
        var query = string.Join("&", parameters.Select(x =>
            Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value)));
        return new Uri(uri, path + "?" + query).AbsoluteUri;
    }

    public static void UseIdentityCsrf(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api") &&
                (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method) ||
                 HttpMethods.IsPatch(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method)) &&
                (context.User.Identity?.IsAuthenticated == true ||
                 context.Request.Path.Equals("/api/auth/password-login", StringComparison.OrdinalIgnoreCase) ||
                 context.Request.Path.Equals("/api/auth/resend-confirmation", StringComparison.OrdinalIgnoreCase) ||
                 context.Request.Path.Equals("/api/auth/prepare-registration", StringComparison.OrdinalIgnoreCase) ||
                 context.Request.Path.Equals("/api/auth/register-password", StringComparison.OrdinalIgnoreCase) ||
                 context.Request.Path.Equals("/api/auth/request-password-reset", StringComparison.OrdinalIgnoreCase) ||
                 context.Request.Path.Equals("/api/auth/reset-password", StringComparison.OrdinalIgnoreCase)) &&
                !await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context))
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { code = "INVALID_CSRF" });
                return;
            }
            await next(context);
        });
    }
}
public sealed record PasswordLoginRequest(string UserName, string Password);
public sealed record ChangePasswordRequest(string? CurrentPassword, string NewPassword);
public sealed record ChangeEmailRequest(string NewEmail);
public sealed record ResendConfirmationRequest(string Email);

public sealed record MemberIdentity(string Id, string? Name, string? Email, bool Enabled);

public sealed class IdentityUserDirectory(UserManager<FigVamIdentityUser> users)
{
    public async Task<FigVamIdentityUser[]> ListAsync(bool enabledOnly = false) =>
        await users.Users.Where(user => !enabledOnly || user.Enabled).OrderBy(user => user.Email).ToArrayAsync();

    // Query only the verified document's ACL IDs, never the entire directory.
    public async Task<MemberIdentity[]> ReadMembersAsync(string[] memberIds, CancellationToken ct)
        => await users.Users.Where(user => memberIds.Contains(user.Id))
            .Select(user => new MemberIdentity(user.Id, user.DisplayName, user.Email, user.Enabled)).ToArrayAsync(ct);

    public async Task<bool> IsAdminAsync(string id) =>
        await users.Users.AnyAsync(user => user.Id == id && user.Enabled && user.IsAdmin);

    public async Task<string?> ResolveMemberAsync(string value, bool includeDisabled = false)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256) return null;
        return await users.Users.Where(user => (includeDisabled || user.Enabled) &&
            (user.Id == value || user.NormalizedEmail == value.Trim().ToUpperInvariant()))
            .Select(user => user.Id).FirstOrDefaultAsync();
    }
}
