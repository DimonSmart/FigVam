using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using FigVam.Server.Documents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Mcp;

public sealed record McpAccountStatus(bool Enabled, string? Endpoint, bool OAuthConfigured, bool TunnelConfigured, int DocumentLimit,
    Guid[] DocumentIds, McpConnectionInfo[] Connections);
public sealed record McpToggleRequest(bool Enabled);
public sealed record McpDocumentsRequest(Guid[] DocumentIds);
public sealed record McpTokenRequest(string Name);

[ApiController, Authorize, Route("api/v1/account/mcp-access")]
public sealed class McpAccessController(McpAccessRegistry registry) : ControllerBase
{
    private string UserId => User.GetDocumentActor().Id;

    private McpAccountStatus Snapshot()
    {
        Response.Headers.CacheControl = "no-store";
        var endpoint = McpServiceRegistration.PublicEndpoint(HttpContext.RequestServices);
        return new(registry.IsEnabled(UserId), endpoint?.AbsoluteUri,
            McpOAuth.IsConfigured(HttpContext.RequestServices), endpoint is not null && HttpContext.RequestServices.GetRequiredService<McpTunnelCredential>().Enabled,
            McpAccessRegistry.DocumentLimit, registry.Documents(UserId), registry.Connections(UserId));
    }

    [HttpGet]
    public McpAccountStatus Status() => Snapshot();

    [HttpPut]
    public async Task<ActionResult<McpAccountStatus>> SetEnabled(McpToggleRequest request, CancellationToken ct)
    {
        if (request.Enabled && McpServiceRegistration.PublicEndpoint(HttpContext.RequestServices) is null)
            return StatusCode(503, new { code = "MCP_ENDPOINT_NOT_CONFIGURED" });
        await registry.SetEnabledAsync(UserId, request.Enabled, ct);
        return Snapshot();
    }

    [HttpPut("documents")]
    public async Task<ActionResult<McpAccountStatus>> SetDocuments(McpDocumentsRequest request, CancellationToken ct)
    {
        using var lease = await registry.LockAccountAsync(UserId, ct);
        if (request.DocumentIds is null || request.DocumentIds.Length > McpAccessRegistry.DocumentLimit ||
            request.DocumentIds.Contains(Guid.Empty) || request.DocumentIds.Distinct().Count() != request.DocumentIds.Length)
            return BadRequest(new { code = "MCP_DOCUMENT_LIMIT" });
        foreach (var id in request.DocumentIds)
            if (!await McpServiceRegistration.CanEditAsync(HttpContext.RequestServices, id, UserId, ct))
                return StatusCode(403, ApiErrors.Create(403, "FORBIDDEN"));
        registry.SetDocuments(UserId, request.DocumentIds);
        return Snapshot();
    }

    [HttpPut("documents/{documentId:guid}")]
    public async Task<ActionResult<McpAccountStatus>> SetDocument(Guid documentId, McpToggleRequest request, CancellationToken ct)
    {
        using var lease = await registry.LockAccountAsync(UserId, ct);
        if (documentId == Guid.Empty) return BadRequest(new { code = "INVALID_DOCUMENT_TARGET" });
        var current = registry.Documents(UserId);
        if (request.Enabled)
        {
            if (!await McpServiceRegistration.CanEditAsync(HttpContext.RequestServices, documentId, UserId, ct))
                return StatusCode(403, ApiErrors.Create(403, "FORBIDDEN"));
            if (!registry.AddDocument(UserId, documentId)) return Conflict(new { code = "MCP_DOCUMENT_LIMIT" });
        }
        else registry.SetDocuments(UserId, current.Where(id => id != documentId).ToArray());
        return Snapshot();
    }

    [HttpPost("tokens")]
    public async Task<ActionResult<McpIssuedToken>> CreateToken(McpTokenRequest request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (McpServiceRegistration.PublicEndpoint(HttpContext.RequestServices) is null) return StatusCode(503, new { code = "MCP_ENDPOINT_NOT_CONFIGURED" });
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 80) return BadRequest();
        var result = await registry.IssueTokenAsync(UserId, request.Name.Trim(), ct);
        return result is null ? Conflict(new { code = "MCP_ACCESS_DISABLED" }) : Ok(result with { Endpoint = Snapshot().Endpoint });
    }

    [HttpPost("tunnel")]
    public async Task<ActionResult<McpAccountStatus>> ConnectTunnel(CancellationToken ct)
    {
        if (!Snapshot().TunnelConfigured) return NotFound();
        if (!await registry.ConnectTunnelAsync(UserId, ct)) return Conflict(new { code = "MCP_TUNNEL_IN_USE_OR_DISABLED" });
        return Snapshot();
    }

    [HttpDelete("connections/{id:guid}")]
    public async Task<McpAccountStatus> Revoke(Guid id, CancellationToken ct)
    {
        await registry.RevokeConnectionAsync(UserId, id, ct);
        return Snapshot();
    }

    [HttpDelete("connections")]
    public async Task<McpAccountStatus> RevokeAll(CancellationToken ct)
    {
        await registry.RevokeAllAsync(UserId, ct);
        return Snapshot();
    }
}
