using Microsoft.AspNetCore;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FigVam.Server.Mcp;

public sealed class McpOAuthDbContext(DbContextOptions<McpOAuthDbContext> options) : DbContext(options);

// Static client registration is sufficient for ChatGPT and other clients that
// support preconfigured OAuth credentials. OpenIddict owns the protocol and tokens;
// the account registry owns the document permissions and local credential revocation.
public static class McpOAuth
{
    internal const string ConnectionClaim = "mcp_connection_id";
    private const string Scope = "mcp";
    private const string AuthorizePath = "/connect/authorize";
    private const string ServerScheme = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;
    private sealed record Settings(Uri Endpoint, Uri Issuer, IConfigurationSection Configuration);

    internal static bool IsConfigured(IServiceProvider services) => services.GetService<Settings>() is not null;

    internal static void AddMcpOAuth(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("Mcp:OAuth");
        if (!config.GetValue<bool>("Enabled")) return;
        if ((builder.Configuration["Authentication:Mode"] ?? "Google") != "Google" ||
            !Uri.TryCreate(builder.Configuration["Mcp:PublicEndpoint"], UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != "https" || endpoint.AbsolutePath != "/mcp" || endpoint.Query.Length != 0 ||
            endpoint.Fragment.Length != 0 || endpoint.UserInfo.Length != 0)
            throw new InvalidOperationException("MCP OAuth requires Identity and a configured HTTPS MCP endpoint.");
        var issuer = new Uri(endpoint.GetLeftPart(UriPartial.Authority) + "/");
        var directory = Path.GetFullPath(builder.Configuration["Storage:Directory"]!, builder.Environment.ContentRootPath);
        builder.Services.AddSingleton(new Settings(endpoint, issuer, config));
        builder.Services.AddDbContext<McpOAuthDbContext>(options =>
        {
            options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = Path.Combine(directory, "figvam-mcp-oauth.sqlite") }.ToString());
            options.UseOpenIddict();
        });
        builder.Services.AddOpenIddict().AddCore(options =>
            options.UseEntityFrameworkCore().UseDbContext<McpOAuthDbContext>())
            .AddServer(options =>
            {
                options.SetIssuer(issuer)
                    .SetAuthorizationEndpointUris(AuthorizePath)
                    .SetTokenEndpointUris("/connect/token")
                    .SetRevocationEndpointUris("/connect/revoke")
                    .SetConfigurationEndpointUris("/.well-known/openid-configuration", "/.well-known/oauth-authorization-server")
                    .AllowAuthorizationCodeFlow().AllowRefreshTokenFlow()
                    .RequireProofKeyForCodeExchange()
                    .RegisterScopes(Scope)
                    .RegisterResources(endpoint.AbsoluteUri)
                    .SetAccessTokenLifetime(TimeSpan.FromMinutes(15))
                    .SetRefreshTokenLifetime(TimeSpan.FromDays(30))
                    .AddSigningCertificate(LoadCertificate(config, "Signing"))
                    .AddEncryptionCertificate(LoadCertificate(config, "Encryption"));
                options.UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough();
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.AddAudiences(endpoint.AbsoluteUri);
                options.EnableTokenEntryValidation();
                options.UseAspNetCore();
            });
    }

    private static X509Certificate2 LoadCertificate(IConfiguration config, string kind)
    {
        var path = config[kind + "CertificatePath"];
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("MCP OAuth requires a persistent " + kind + " certificate.");
        return X509CertificateLoader.LoadPkcs12FromFile(path, config[kind + "CertificatePassword"],
            X509KeyStorageFlags.EphemeralKeySet);
    }

    internal static async Task InitializeMcpOAuthAsync(this WebApplication app)
    {
        if (app.Services.GetService<Settings>() is not { } settings) return;
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<McpOAuthDbContext>().Database.EnsureCreatedAsync();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var clients = settings.Configuration.GetSection("Clients").GetChildren().ToArray();
        if (clients.Length == 0) throw new InvalidOperationException("Configure at least one MCP OAuth client.");
        var ids = clients.Select(c => c["ClientId"]).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != clients.Length) throw new InvalidOperationException("Duplicate MCP OAuth client IDs.");
        var removed = new List<object>();
        await foreach (var application in manager.ListAsync())
            if (!ids.Contains(await manager.GetClientIdAsync(application))) removed.Add(application);
        foreach (var application in removed) await manager.DeleteAsync(application);
        foreach (var client in clients)
        {
            var id = client["ClientId"];
            if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("MCP OAuth client ID is missing.");
            var descriptor = new OpenIddictApplicationDescriptor
            {
                ClientId = id, DisplayName = client["Name"] ?? id,
                ClientType = string.IsNullOrEmpty(client["ClientSecret"]) ? ClientTypes.Public : ClientTypes.Confidential,
                ClientSecret = client["ClientSecret"],
                Permissions =
                {
                    Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
                    Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken,
                    Permissions.ResponseTypes.Code, Permissions.Prefixes.Scope + Scope,
                    Permissions.Prefixes.Resource + settings.Endpoint.AbsoluteUri
                }
            };
            foreach (var redirect in client.GetSection("RedirectUris").GetChildren())
            {
                if (!Uri.TryCreate(redirect.Value, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
                    throw new InvalidOperationException("MCP OAuth redirect URI is invalid.");
                descriptor.RedirectUris.Add(uri);
            }
            if (descriptor.RedirectUris.Count == 0) throw new InvalidOperationException("MCP OAuth requires explicit redirect URIs.");
            if (await manager.FindByClientIdAsync(id) is { } existing) await manager.UpdateAsync(existing, descriptor);
            else await manager.CreateAsync(descriptor);
        }
    }

    internal static void MapMcpOAuth(this WebApplication app)
    {
        if (app.Services.GetService<Settings>() is not { } settings) return;
        IResult Metadata() => Results.Json(new
        {
            resource = settings.Endpoint.AbsoluteUri,
            authorization_servers = new[] { settings.Issuer.AbsoluteUri },
            scopes_supported = new[] { Scope },
            bearer_methods_supported = new[] { "header" }
        });
        app.MapGet("/.well-known/oauth-protected-resource", Metadata).AllowAnonymous().ExcludeFromDescription();
        app.MapGet("/.well-known/oauth-protected-resource/mcp", Metadata).AllowAnonymous().ExcludeFromDescription();
        app.MapMethods(AuthorizePath, ["GET", "POST"], AuthorizeAsync).AllowAnonymous().ExcludeFromDescription();
        app.MapPost("/connect/token", TokenAsync).AllowAnonymous().ExcludeFromDescription();
    }

    private static async Task<IResult> AuthorizeAsync(HttpContext context, UserManager<FigVamIdentityUser> users,
        McpAccessRegistry registry, IOpenIddictApplicationManager applications, IAntiforgery antiforgery, CancellationToken ct)
    {
        var request = context.GetOpenIddictServerRequest()!;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";
        var user = await users.GetUserAsync(context.User);
        if (user is null || !user.Enabled || await users.IsLockedOutAsync(user))
        {
            if (!HttpMethods.IsGet(context.Request.Method)) return Results.BadRequest();
            return Results.Redirect("/?mcpAuthorize=" + Uri.EscapeDataString(AuthorizePath + context.Request.QueryString));
        }
        var application = await applications.FindByClientIdAsync(request.ClientId!, ct);
        if (application is null) return Results.BadRequest();
        var name = await applications.GetDisplayNameAsync(application, ct) ?? request.ClientId!;
        if (!registry.IsEnabled(user.Id))
        {
            return Results.Content("<h1>MCP access is disabled</h1><p>Enable MCP access in your FigVam account settings, then reconnect your client.</p><a href='/'>FigVam</a>", "text/html");
        }
        if (HttpMethods.IsGet(context.Request.Method))
        {
            var token = antiforgery.GetAndStoreTokens(context);
            static string H(string? text) => WebUtility.HtmlEncode(text) ?? "";
            var fields = string.Concat(context.Request.Query.SelectMany(pair => pair.Value.Select(value =>
                $"<input type='hidden' name='{H(pair.Key)}' value='{H(value)}'>")));
            return Results.Content($"""
                <!doctype html><html lang="en"><meta charset="utf-8"><title>Connect to FigVam</title>
                <h1>Connect {H(name)} to FigVam?</h1>
                <p>Signed in as {H(user.Email)}. This application can read, edit and create documents allowed by your MCP account settings.</p>
                <form method="post" action="{AuthorizePath}">{fields}
                <input type="hidden" name="{H(token.FormFieldName)}" value="{H(token.RequestToken)}">
                <button name="decision" value="allow">Allow access</button>
                <button name="decision" value="deny">Cancel</button></form></html>
                """, "text/html");
        }
        if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
        if (context.Request.Form["decision"] != "allow") return Reject(Errors.AccessDenied);
        var connection = await registry.IssueOAuthAsync(user.Id, name, ct);
        if (connection is null) return Reject(Errors.AccessDenied);
        var identity = new ClaimsIdentity("OAuth", Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, user.Id);
        identity.SetClaim(ConnectionClaim, connection.Id.ToString());
        identity.SetDestinations(claim => [Destinations.AccessToken]);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(request.HasScope(Scopes.OfflineAccess) ? [Scope, Scopes.OfflineAccess] : [Scope]);
        principal.SetResources(context.RequestServices.GetRequiredService<Settings>().Endpoint.AbsoluteUri);
        return Results.SignIn(principal, authenticationScheme: ServerScheme);
    }

    private static async Task<IResult> TokenAsync(HttpContext context, McpAccessRegistry registry)
    {
        var result = await context.AuthenticateAsync(ServerScheme);
        if (!result.Succeeded || result.Principal is not { } principal ||
            principal.GetClaim(Claims.Subject) is not { } user ||
            !Guid.TryParse(principal.GetClaim(ConnectionClaim), out var id) ||
            registry.ResolveOAuth(user, id) is null ||
            !await McpServiceRegistration.IsEnabledUserAsync(context.RequestServices, user))
            return Reject(Errors.InvalidGrant);
        return Results.SignIn(principal, authenticationScheme: ServerScheme);
    }

    private static IResult Reject(string error) => Results.Forbid(new AuthenticationProperties(
        new Dictionary<string, string?> { [OpenIddictServerAspNetCoreConstants.Properties.Error] = error }), [ServerScheme]);
}
