using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using FigVam.Server.Documents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Mcp;

[ApiController, Authorize, Route("api/v1/documents/{documentId}/mcp-access")]
public sealed class McpAccessController(McpAccessRegistry registry) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Status(Guid documentId, CancellationToken ct) => Access(documentId, false, false, ct);

    [HttpPost]
    public Task<IActionResult> Grant(Guid documentId, CancellationToken ct, [FromQuery] bool workspaceAccess = false) => Access(documentId, true, workspaceAccess, ct);

    [HttpDelete]
    public async Task<IActionResult> Revoke(Guid documentId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = User.GetDocumentActor().Id;
        // A former editor may still revoke their own grant, never another user's.
        await registry.RevokeDirectAsync(documentId, userId, ct);
        return Ok(new { enabled = false, tunnel = await TunnelStatusAsync(documentId, userId, ct) });
    }

    [HttpPost("tunnel")]
    public async Task<IActionResult> GrantTunnel(Guid documentId, CancellationToken ct, [FromQuery] bool workspaceAccess = false,
        [FromQuery] Guid? replaceSelectionId = null)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = User.GetDocumentActor().Id;
        if (!await McpServiceRegistration.CanEditAsync(HttpContext.RequestServices, documentId, userId, ct))
            return StatusCode(403, ApiErrors.Create(403, "FORBIDDEN"));
        if (!TunnelConfigured()) return StatusCode(503, new { code = "MCP_TUNNEL_NOT_CONFIGURED" });
        var grant = replaceSelectionId is Guid expected
            ? await registry.SwitchTunnelAsync(documentId, userId, workspaceAccess, expected, ct)
            : registry.GrantTunnel(documentId, userId, workspaceAccess);
        if (grant is null) return Conflict(new { code = replaceSelectionId.HasValue ? "MCP_TUNNEL_SELECTION_CHANGED" : "MCP_TUNNEL_IN_USE" });
        // Once the selection is changed, recheck authorization even if the caller disconnects.
        if (!await McpServiceRegistration.CanEditAsync(HttpContext.RequestServices, documentId, userId, CancellationToken.None))
        {
            await registry.RevokeAsync(grant, CancellationToken.None);
            return StatusCode(403, ApiErrors.Create(403, "FORBIDDEN"));
        }
        return Ok(await TunnelStatusAsync(documentId, userId, ct));
    }

    [HttpDelete("tunnel")]
    public async Task<IActionResult> RevokeTunnel(Guid documentId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        await registry.RevokeTunnelAsync(documentId, User.GetDocumentActor().Id, ct);
        return Ok(await TunnelStatusAsync(documentId, User.GetDocumentActor().Id, ct));
    }

    private bool TunnelConfigured() =>
        HttpContext.RequestServices.GetRequiredService<McpTunnelCredential>().Enabled &&
        McpServiceRegistration.PublicEndpoint(HttpContext.RequestServices) is not null;

    private async Task<object> TunnelStatusAsync(Guid documentId, string userId, CancellationToken ct)
    {
        var configured = TunnelConfigured();
        var grant = configured ? registry.GetTunnelGrant() : null;
        var enabled = grant is not null && !grant.Revoking && grant.DocumentId == documentId && grant.UserId == userId;
        var replaceable = grant is not null && !grant.Revoking && grant.UserId == userId && grant.DocumentId != documentId;
        string? previousDocumentName = null;
        if (replaceable && !grant!.WorkspaceAccess)
        {
            // The structure query independently authorizes the name lookup. Never disclose
            // another user's selection or a document the current actor can no longer read.
            var result = await HttpContext.RequestServices.GetRequiredService<IDocumentStructureQueries>()
                .QueryAsync(grant.DocumentId, new("document", Fields: "name"), User.GetDocumentActor(), ct);
            previousDocumentName = result.Response?.Items.FirstOrDefault()?.Name;
        }
        return new { configured, enabled, occupied = grant is not null && !enabled,
            workspaceAccess = enabled && grant!.WorkspaceAccess,
            replaceSelectionId = replaceable ? (Guid?)grant!.SelectionId : null,
            previousDocumentName, previousWorkspaceAccess = replaceable && grant!.WorkspaceAccess };
    }

    private async Task<IActionResult> Access(Guid documentId, bool create, bool workspaceAccess, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = User.GetDocumentActor().Id;
        if (!await McpServiceRegistration.CanEditAsync(HttpContext.RequestServices, documentId, userId, ct))
        {
            await registry.RevokeAsync(documentId, userId, ct);
            return StatusCode(403, ApiErrors.Create(403, "FORBIDDEN"));
        }

        var endpoint = McpServiceRegistration.PublicEndpoint(HttpContext.RequestServices);
        if (endpoint is null) return StatusCode(503, new { code = "MCP_ENDPOINT_NOT_CONFIGURED" });

        var grant = create ? registry.Grant(documentId, userId, workspaceAccess) : registry.GetStatus(documentId, userId);
        if (create && grant is not null && grant.WorkspaceAccess != workspaceAccess)
            return Conflict(new { code = "MCP_SCOPE_CHANGE_REQUIRES_REVOKE" });
        var tunnel = await TunnelStatusAsync(documentId, userId, ct);
        if (grant is null) return Ok(new { enabled = false, tunnel });
        if (grant.Revoking) return Conflict(new { code = "MCP_ACCESS_REVOKING" });
        return Ok(new { enabled = true, endpoint = endpoint.AbsoluteUri, token = grant.Token, createdAt = grant.CreatedAt, workspaceAccess = grant.WorkspaceAccess, tunnel });
    }
}
