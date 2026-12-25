using Microsoft.AspNetCore;
using System.Security.Claims;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FigVam.Server.Mcp;

public sealed class McpOAuthDbContext(DbContextOptions<McpOAuthDbContext> options) : DbContext(options);

// Static clients and the restricted ChatGPT CIMD provider use the same OAuth flow.
// OpenIddict owns the protocol and tokens;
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
        var chatGptCimd = config.GetValue<bool>("ChatGptCimdEnabled");
        if (chatGptCimd) McpChatGptClient.Add(builder.Services);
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
                    .AddSigningCertificate(McpOAuthCertificates.Load(config, directory, "Signing"))
                    .AddEncryptionCertificate(McpOAuthCertificates.Load(config, directory, "Encryption"));
                // Public PKCE clients and preconfigured secret clients are supported.
                // No OIDC identity tokens, plain PKCE, or private-key JWT registrations are provided.
                options.Configure(o =>
                {
                    o.Scopes.Remove(Scopes.OpenId);
                    o.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain);
                    o.ClientAuthenticationMethods.Remove(ClientAuthenticationMethods.PrivateKeyJwt);
                });
                options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(handler => handler
                    .UseInlineHandler(context =>
                    {
                        context.TokenEndpointAuthenticationMethods.Add(ClientAuthenticationMethods.None);
                        if (chatGptCimd) context.Metadata["client_id_metadata_document_supported"] = true;
                        return ValueTask.CompletedTask;
                    })
                    .SetOrder(OpenIddictServerHandlers.Discovery.AttachAdditionalMetadata.Descriptor.Order + 1_000));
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

    internal static async Task InitializeMcpOAuthAsync(this WebApplication app)
    {
        if (app.Services.GetService<Settings>() is not { } settings) return;
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<McpOAuthDbContext>().Database.EnsureCreatedAsync();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var clients = settings.Configuration.GetSection("Clients").GetChildren().ToArray();
        var chatGptCimd = settings.Configuration.GetValue<bool>("ChatGptCimdEnabled");
        if (clients.Length == 0 && !chatGptCimd) throw new InvalidOperationException("Configure at least one MCP OAuth client.");
        var ids = clients.Select(c => c["ClientId"]).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != clients.Length || (chatGptCimd && !ids.Add(McpChatGptClient.ClientId)))
            throw new InvalidOperationException("Duplicate MCP OAuth client IDs.");
        var removed = new List<object>();
        await foreach (var application in manager.ListAsync())
            if (!ids.Contains(await manager.GetClientIdAsync(application))) removed.Add(application);
        foreach (var application in removed) await manager.DeleteAsync(application);
        foreach (var client in clients)
        {
            var id = client["ClientId"];
            if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("MCP OAuth client ID is missing.");
            var descriptor = DescribeClient(settings, id, client["Name"] ?? id, client["ClientSecret"]);
            foreach (var redirect in client.GetSection("RedirectUris").GetChildren())
            {
                if (!Uri.TryCreate(redirect.Value, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
                    throw new InvalidOperationException("MCP OAuth redirect URI is invalid.");
                descriptor.RedirectUris.Add(uri);
            }
            if (descriptor.RedirectUris.Count == 0) throw new InvalidOperationException("MCP OAuth requires explicit redirect URIs.");
            await RegisterAsync(descriptor);
        }
        if (chatGptCimd)
        {
            var descriptor = DescribeClient(settings, McpChatGptClient.ClientId, "ChatGPT", null);
            descriptor.RedirectUris.Add(new Uri(McpChatGptClient.RedirectUri));
            await RegisterAsync(descriptor);
        }

        async Task RegisterAsync(OpenIddictApplicationDescriptor descriptor)
        {
            if (await manager.FindByClientIdAsync(descriptor.ClientId!) is { } existing)
                await manager.UpdateAsync(existing, descriptor);
            else await manager.CreateAsync(descriptor);
        }
    }

    private static OpenIddictApplicationDescriptor DescribeClient(Settings settings, string id, string name, string? secret) =>
        new()
        {
            ClientId = id, DisplayName = name,
            ClientType = string.IsNullOrEmpty(secret) ? ClientTypes.Public : ClientTypes.Confidential,
            ClientSecret = secret,
            Permissions =
            {
                Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
                Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken,
                Permissions.ResponseTypes.Code, Permissions.Prefixes.Scope + Scope,
                Permissions.Prefixes.Resource + settings.Endpoint.AbsoluteUri
            }
        };

    internal static void MapMcpOAuth(this WebApplication app)
    {
        if (app.Services.GetService<Settings>() is not { } settings) return;
        IResult Metadata() => Results.Json(new
        {
            resource = settings.Endpoint.AbsoluteUri,
            authorization_servers = new[] { settings.Issuer.AbsoluteUri },
            scopes_supported = new[] { Scope, Scopes.OfflineAccess },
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
        context.Response.Headers.XContentTypeOptions = "nosniff";
        var user = await users.GetUserAsync(context.User);
        if (user is null || !user.Enabled || await users.IsLockedOutAsync(user))
        {
            if (!HttpMethods.IsGet(context.Request.Method)) return Results.BadRequest();
            return Results.Redirect("/?mcpAuthorize=" + Uri.EscapeDataString(AuthorizePath + context.Request.QueryString));
        }
        var application = await applications.FindByClientIdAsync(request.ClientId!, ct);
        if (application is null) return Results.BadRequest();
        if (request.ClientId == McpChatGptClient.ClientId &&
            context.RequestServices.GetService<McpChatGptClient>() is { } chatGpt &&
            !await chatGpt.ValidateAsync(ct))
            return Reject(Errors.TemporarilyUnavailable);
        var name = await applications.GetDisplayNameAsync(application, ct) ?? request.ClientId!;
        if (!registry.IsEnabled(user.Id))
            return McpOAuthConsent.Disabled(context);
        if (HttpMethods.IsGet(context.Request.Method))
        {
            // OpenIddict has already validated the client and the exact redirect URI
            // before authorization endpoint passthrough. Chromium also checks the
            // destination of a form POST redirect, not just its initial action.
            var validation = context.Features.Get<OpenIddictServerAspNetCoreFeature>()?.Transaction
                ?.GetProperty<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(
                    typeof(OpenIddictServerEvents.ValidateAuthorizationRequestContext).FullName!);
            if (!Uri.TryCreate(validation?.RedirectUri, UriKind.Absolute, out var redirect) ||
                (redirect.Scheme != "https" && !(redirect.Scheme == "http" && redirect.IsLoopback)) ||
                redirect.UserInfo.Length != 0 || redirect.Fragment.Length != 0 ||
                redirect.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
                return Results.BadRequest();
            var callbackOrigin = new UriBuilder(redirect.Scheme, redirect.IdnHost, redirect.Port).Uri.GetLeftPart(UriPartial.Authority);
            return McpOAuthConsent.Render(context, name, user.Email, callbackOrigin, antiforgery.GetAndStoreTokens(context));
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
