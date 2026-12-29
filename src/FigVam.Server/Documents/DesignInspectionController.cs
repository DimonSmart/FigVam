using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents/{documentId}/design-inspection")]
[Produces("application/json")]
[ProducesResponseType<DesignInspectionReport>(200)]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class DesignInspectionController(DesignInspectionService inspection) : ControllerBase
{
    [HttpGet, EndpointSummary("Inspect a screen at a confirmed revision without editing it")]
    public async Task<IActionResult> Read(Guid documentId, [FromQuery] Guid screenId, [FromQuery] long? revision,
        [FromQuery] string theme = "Light", [FromQuery] double? viewportWidth = null, [FromQuery] Guid? variantId = null,
        [FromQuery] Guid? nodeId = null, [FromQuery] string mode = "layout", [FromQuery] string? severity = null,
        [FromQuery] string? category = null, [FromQuery] int offset = 0, [FromQuery] int limit = 20,
        [FromQuery] double? designWidth = null, [FromQuery] Guid? breakpointId = null, CancellationToken ct = default)
    {
        if (Request.Query.Keys.Any(k => !new[] { "screenId", "revision", "theme", "viewportWidth", "variantId", "nodeId", "mode", "severity", "category", "offset", "limit", "designWidth", "breakpointId" }.Contains(k, StringComparer.OrdinalIgnoreCase)) ||
            Request.Query.Any(k => k.Value.Count != 1))
            return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await inspection.InspectAsync(documentId, new(screenId, revision, theme, viewportWidth,
            variantId, nodeId, mode, severity, category, offset, limit, designWidth, breakpointId), User.GetDocumentActor(), ct);
        if (result.Report is not null) return Ok(result.Report);
        var code = result.Code;
        return StatusCode(code switch { "FORBIDDEN" => 403, "REVISION_UNAVAILABLE" or "DOCUMENT_NOT_FOUND" or "SCREEN_NOT_FOUND" or "NODE_NOT_FOUND" => 404, _ => 400 },
            ApiErrors.Create(code switch { "FORBIDDEN" => 403, "REVISION_UNAVAILABLE" or "DOCUMENT_NOT_FOUND" or "SCREEN_NOT_FOUND" or "NODE_NOT_FOUND" => 404, _ => 400 }, code));
    }
}
