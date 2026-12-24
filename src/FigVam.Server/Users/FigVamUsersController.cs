using FigVam.Server.Authentication;
using FigVam.Server.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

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

    private static object ToDto(FigVamIdentityUser user) => new
    {
        user.Id, user.Email, Name = user.DisplayName, user.Enabled, user.IsAdmin,
        HasPassword = user.PasswordHash != null
    };

    [HttpGet]
    public async Task<IActionResult> List()
    {
        if (IsIsolatedBearerMode) return NotFound();
        if (!await IsAdminAsync()) return Forbid();
        return Ok(new { users = (await Directory.ListAsync()).Select(ToDto) });
    }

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
