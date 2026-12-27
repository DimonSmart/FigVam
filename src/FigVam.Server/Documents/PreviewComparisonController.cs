using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using FigVam.Server.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents/{documentId}/preview/compare")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403),
 ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(409)]
public sealed class PreviewComparisonController(ScreenComparisonService comparison) : ControllerBase
{
    [HttpPost, RequestSizeLimit(McpAssetTools.MaxRequestBytes), ProducesResponseType<PreviewComparisonResponse>(200)]
    [EndpointSummary("Compare confirmed Preview state with a saved or transient external screenshot")]
    public async Task<IActionResult> Compare(Guid documentId, ScreenComparisonRequest request, CancellationToken ct)
    {
        var actor = User.GetDocumentActor();
        byte[]? transient = null;
        if (request.ExternalImageBase64 is not null)
        {
            var decoded = McpAssetTools.DecodeContent(request.ExternalImageBase64);
            if (decoded.Content is null) return BadRequest(ApiErrors.Create(400, decoded.Code));
            transient = decoded.Content;
        }
        var result = await comparison.CompareAsync(new(documentId, actor.Id), new(actor), request, transient, true, true, ct);
        if (result.Receipt is { } receipt && result.PreviewPng is { } preview && result.ExternalPng is { } external && result.MotionPng is { } map)
            return Ok(new PreviewComparisonResponse(receipt, Convert.ToBase64String(preview), Convert.ToBase64String(external), Convert.ToBase64String(map)));
        var status = result.Code switch
        {
            "FORBIDDEN" or "ACCESS_DENIED" => 403,
            "DOCUMENT_NOT_FOUND" or "SCREEN_NOT_FOUND" or "ASSET_NOT_FOUND" or "PREVIEW_SESSION_NOT_FOUND" => 404,
            "PREVIEW_VERSION_CONFLICT" or "PREVIEW_SESSION_MISMATCH" or "COMPARISON_REFERENCE_CHANGED" or "REVISION_UNAVAILABLE" => 409,
            _ => 400
        };
        var error = ApiErrors.Create(status, result.Code);
        return StatusCode(status, result.Detail is null ? error : error with { Detail = result.Detail });
    }
}
