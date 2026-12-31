using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Users;

[ApiController, Authorize, Route("api/users/invitations")]
public sealed class RegistrationInvitationsController(IServiceProvider services, IConfiguration configuration) : ControllerBase
{
    private async Task<string?> AdminAsync()
    {
        var directory = services.GetService<IdentityUserDirectory>();
        var id = (User.FindFirst("sub") ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier))?.Value;
        return directory is not null && id is not null && await directory.IsAdminAsync(id) ? id : null;
    }
    private bool IsIsolated => services.GetService<UserManager<FigVamIdentityUser>>() is null;
    private RegistrationInvitations Invitations => services.GetRequiredService<RegistrationInvitations>();
    private bool RegistrationEnabled => IdentityBrowserAuthentication.GoogleEnabled(configuration) ||
        configuration.GetValue("Authentication:PasswordEnabled", true) &&
        services.GetRequiredService<IIdentityEmailSender>().IsConfigured;

    [HttpGet, ProducesResponseType<InvitationListResponse>(200)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (IsIsolated) return NotFound();
        if (await AdminAsync() is null) return Forbid();
        Response.Headers.CacheControl = "no-store";
        return Ok(new InvitationListResponse(RegistrationEnabled, await Invitations.ListAsync(ct)));
    }

    [HttpPost, ProducesResponseType<CreatedInvitation>(201)]
    public async Task<IActionResult> Create(CreateInvitationRequest request, CancellationToken ct)
    {
        if (IsIsolated) return NotFound();
        if (await AdminAsync() is not { } admin) return Forbid();
        if (!RegistrationEnabled) return BadRequest(new { code = "REGISTRATION_DISABLED" });
        Response.Headers.CacheControl = "no-store";
        if (!RegistrationInvitations.ValidLifetime(request.LifetimeHours)) return BadRequest(new { code = "INVALID_INVITATION_LIFETIME" });
        try { return StatusCode(201, await Invitations.CreateAsync(admin, request.Email, request.LifetimeHours, ct)); }
        catch (FormatException) { return BadRequest(new { code = "INVALID_EMAIL" }); }
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Revoke(string id, CancellationToken ct)
    {
        if (IsIsolated) return NotFound();
        if (await AdminAsync() is null) return Forbid();
        return await Invitations.RevokeAsync(id, ct) ? Ok(new { code = "ACCEPTED" }) : Conflict(new { code = "INVITATION_NOT_ACTIVE" });
    }
}
public sealed record CreateInvitationRequest(int LifetimeHours, string? Email = null);
public sealed record InvitationListResponse(bool Enabled, IReadOnlyList<InvitationSummary> Invitations);
