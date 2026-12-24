using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents/{documentId}/styles")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401),
 ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404)]
public sealed class DocumentStyleController(DocumentStyleQueries styles) : ControllerBase
{
    [HttpGet("{styleId}/usages"), EndpointSummary("List direct and transitive style usages at a document revision")]
    [ProducesResponseType<StyleUsagesResponse>(200)]
    public async Task<IActionResult> Usages(Guid documentId, Guid styleId, [FromQuery] long? revision,
        [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!ValidQuery()) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        return Result(await styles.UsagesAsync(documentId, styleId, User.GetDocumentActor(), revision, offset, limit, ct));
    }

    [HttpGet, EndpointSummary("List document design styles at a given revision"),
     ProducesResponseType<StyleListResponse>(200)]
    public async Task<IActionResult> List(Guid documentId, [FromQuery] long? revision,
        [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!ValidQuery()) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        return Result(await styles.ListAsync(documentId, User.GetDocumentActor(), revision, offset, limit, ct));
    }

    private bool ValidQuery() => !Request.Query.Any(q => q.Value.Count != 1 ||
        !new[] { "revision", "offset", "limit" }.Contains(q.Key, StringComparer.OrdinalIgnoreCase));
    private IActionResult Result<T>(StyleQueryResult<T> result) where T : class =>
        result.Response is not null ? Ok(result.Response) : result.Code switch
        {
            "INVALID_QUERY" => BadRequest(ApiErrors.Create(400, result.Code)),
            "FORBIDDEN" => StatusCode(403, ApiErrors.Create(403, result.Code)),
            _ => NotFound(ApiErrors.Create(404, result.Code))
        };
}
