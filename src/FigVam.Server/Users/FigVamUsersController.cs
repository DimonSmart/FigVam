using FigVam.Server.Authentication;
using FigVam.Application.Documents;
using FigVam.Server.Documents;
using FigVam.Server.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace FigVam.Server.Users;

[ApiController, Authorize, Route("api/users")]
public sealed class FigVamUsersController(IServiceProvider services) : ControllerBase
{
    private UserManager<FigVamIdentityUser> Manager => services.GetRequiredService<UserManager<FigVamIdentityUser>>();
    private IdentityUserDirectory Directory => services.GetRequiredService<IdentityUserDirectory>();
    private McpAccessRegistry Registry => services.GetRequiredService<McpAccessRegistry>();

    private bool IsIsolatedBearerMode => services.GetService<UserManager<FigVamIdentityUser>>() is null;

    private async Task<bool> IsAdminAsync() =>
        (User.FindFirst("sub") ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)) is { Value: var id } && await Directory.IsAdminAsync(id);

    private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private object ToDto(FigVamIdentityUser user, OwnerStorageUsage? usage = null, long? quota = null)
    {
        var limits = Registry.DocumentLimits(user.Id);
        return new
        {
            user.Id, user.Email, Name = user.DisplayName, user.Enabled, user.IsAdmin,
            HasPassword = user.PasswordHash != null, user.About,
            CreatedUtc = Utc(user.CreatedUtc), LastLoginUtc = user.LastLoginUtc is { } login ? Utc(login) : (DateTime?)null,
            DocumentCount = usage?.DocumentCount, OwnedStorageBytes = usage?.OwnedStorageBytes, UserQuotaBytes = quota, Documents = usage?.Documents,
            McpDocumentLimitOverride = limits.Override, McpDocumentLimit = limits.Effective, McpDocumentCount = limits.Selected
        };
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (IsIsolatedBearerMode) return NotFound();
        if (!await IsAdminAsync()) return Forbid();
        Response.Headers.CacheControl = "no-store";
        var users = await Directory.ListAsync();
        var usage = await services.GetRequiredService<IDocumentStorage>().ReadOwnerUsageAsync(ct);
        var quota = services.GetRequiredService<UserStorageQuota>().Bytes;
        return Ok(new { defaultMcpDocumentLimit = Registry.DefaultDocumentLimit, maxMcpDocumentLimit = McpAccessRegistry.MaximumDocumentLimit, users = users.Select(user => ToDto(user, usage.GetValueOrDefault(user.Id, new OwnerStorageUsage(0, 0, [])), quota)) });
    }

    [HttpPut("mcp-document-limit")]
    public async Task<IActionResult> SetDefaultMcpDocumentLimit(SetDefaultMcpDocumentLimitRequest request)
    {
        if (IsIsolatedBearerMode) return NotFound();
        if (!await IsAdminAsync()) return Forbid();
        if (!McpAccessRegistry.ValidDocumentLimit(request.Limit))
            return BadRequest(new { code = "INVALID_MCP_DOCUMENT_LIMIT" });
        Registry.SetDefaultDocumentLimit(request.Limit);
        return Ok(new { code = "ACCEPTED" });
    }

    [HttpPut("{id}/mcp-document-limit")]
    public async Task<IActionResult> SetUserMcpDocumentLimit(string id, SetUserMcpDocumentLimitRequest request, CancellationToken ct)
    {
        if (IsIsolatedBearerMode) return NotFound();
        if (!await IsAdminAsync()) return Forbid();
        if (request.Limit is int limit && !McpAccessRegistry.ValidDocumentLimit(limit))
            return BadRequest(new { code = "INVALID_MCP_DOCUMENT_LIMIT" });
        if (await Manager.FindByIdAsync(id) is null) return NotFound();
        await Registry.SetDocumentLimitOverrideAsync(id, request.Limit, ct);
        return Ok(new { code = "ACCEPTED" });
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetProfile()
    {
        if (IsIsolatedBearerMode) return NotFound();
        var user = await Manager.GetUserAsync(User);
        if (user is null || !user.Enabled) return Unauthorized();
        Response.Headers.CacheControl = "no-store";
        return Ok(Profile(user));
    }

    [HttpPut("me")]
    public async Task<IActionResult> UpdateProfile(UpdateProfileRequest request)
    {
        if (IsIsolatedBearerMode) return NotFound();
        var user = await Manager.GetUserAsync(User);
        if (user is null || !user.Enabled) return Unauthorized();
        var name = request.Name?.Trim();
        var about = request.About?.Trim();
        if (!UserProfile.ValidName(name) || about is { Length: > UserProfile.AboutLimit })
            return BadRequest(new { code = "INVALID_USER_PROFILE" });
        user.DisplayName = name;
        user.About = string.IsNullOrEmpty(about) ? null : about;
        if (!(await Manager.UpdateAsync(user)).Succeeded) return Conflict(new { code = "UPDATE_FAILED" });
        return Ok(Profile(user));
    }

    private static object Profile(FigVamIdentityUser user) => new
    {
        user.Email, Name = user.DisplayName, user.About
    };

    [HttpGet("lookup")]
    public async Task<IActionResult> Lookup()
    {
        if (IsIsolatedBearerMode) return NotFound();
        return Ok(new
        {
            users = (await Directory.ListAsync(enabledOnly: true))
                .Select(user => new { user.Id, user.Email, Name = user.DisplayName })
        });
    }

    [HttpPost]
    public async Task<IActionResult> Invite(InviteUserRequest request, [FromServices] IWebHostEnvironment environment, [FromServices] IConfiguration configuration)
    {
        if (IsIsolatedBearerMode) return NotFound();
        if (!await IsAdminAsync()) return Forbid();
        if (!environment.IsDevelopment() || !configuration.GetValue<bool>("Authentication:DeveloperAuthentication") ||
            IdentityBrowserAuthentication.GoogleEnabled(configuration)) return NotFound();
        if (string.IsNullOrWhiteSpace(request.Email)) return BadRequest(new { code = "INVALID_EMAIL" });
        var email = request.Email.Trim();
        if (await Manager.FindByEmailAsync(email) is not null)
            return Conflict(new { code = "USER_EXISTS" });
        var user = new FigVamIdentityUser { Id = Guid.NewGuid().ToString("N"),
            UserName = email, Email = email };
        var result = string.IsNullOrEmpty(request.Password)
            ? await Manager.CreateAsync(user)
            : await Manager.CreateAsync(user, request.Password);
        return result.Succeeded ? StatusCode(201, ToDto(user)) :
            BadRequest(new { code = "INVALID_EMAIL" });
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, UpdateUserRequest request)
    {
        if (IsIsolatedBearerMode) return NotFound();
        if (!await IsAdminAsync()) return Forbid();
        var user = await Manager.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (user.Enabled && user.IsAdmin && (!request.Enabled || !request.Admin) &&
            !await Manager.Users.AnyAsync(u => u.Id != id && u.Enabled && u.IsAdmin))
            return Conflict(new { code = "LAST_ADMIN" });
        user.Enabled = request.Enabled;
        user.IsAdmin = request.Admin;
        var result = await Manager.UpdateAsync(user);
        if (result.Succeeded && !request.Enabled)
            result = await Manager.UpdateSecurityStampAsync(user);
        if (!result.Succeeded) return Conflict(new { code = "UPDATE_FAILED" });
        if (!request.Enabled) await Registry.RevokeUserAsync(id, CancellationToken.None);
        return Ok(new { code = "ACCEPTED" });
    }
}
public sealed record InviteUserRequest(string Email, string? Password = null);
public sealed record UpdateUserRequest(bool Enabled, bool Admin);

public sealed record UpdateProfileRequest(string? Name, string? About);

public sealed record SetDefaultMcpDocumentLimitRequest([property: JsonRequired] int Limit);
public sealed record SetUserMcpDocumentLimitRequest([property: JsonRequired] int? Limit);
