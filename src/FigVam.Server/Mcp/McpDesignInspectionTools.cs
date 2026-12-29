using System.ComponentModel;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpDesignInspectionTools(IHttpContextAccessor accessor, DesignInspectionService inspection)
{
    [McpServerTool(Name = "inspect_design", ReadOnly = true), Description("Inspect a screen for design issues: layout bounds, clipped controls, unresolved resources and repeated literal colors. Rendered mode checks fonts and browser text overflow; specify nodeId for unclipped text dimensions. Returns issue locations, evidence and explicit skipped checks. Read only.")]
    public async Task<CallToolResult> InspectDesign(Guid screenId, double? viewportWidth = null, string theme = "Light",
        long? revision = null, Guid? variantId = null, Guid? nodeId = null, string mode = "layout",
        string? severity = null, string? category = null, int offset = 0, int limit = 20, CancellationToken ct = default)
    {
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var result = await inspection.InspectAsync(grant.DocumentId, new(screenId, revision, theme, viewportWidth,
            variantId, nodeId, mode, severity, category, offset, limit), new DocumentActor(grant.UserId), linked.Token);
        if (grant.CaptureRevoked.IsCancellationRequested) return McpReadTools.Result("ACCESS_DENIED", null);
        return McpReadTools.Result(result.Code, result.Report, requestedLimit: limit,
            availableFilters: ["severity", "category", "nodeId", "offset", "limit"]);
    }
}
