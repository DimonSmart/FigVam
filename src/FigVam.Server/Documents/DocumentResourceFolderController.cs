using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents/{documentId}/resource-folders")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class DocumentResourceFolderController(IDocumentAuthorization authorization, IDocumentStateReader reader) : ControllerBase
{
    [HttpGet, EndpointSummary("Read the virtual resource folder tree at a revision"), ProducesResponseType<ResourceFolderTreeResponse>(200)]
    public async Task<IActionResult> List(Guid documentId, [FromQuery] string kind, [FromQuery] long? revision, CancellationToken ct)
    {
        var result = await ResourceFolderQueries.ReadAsync(authorization, reader, documentId, kind, revision, User.GetDocumentActor(), ct);
        if (result.Response is { } response) return Ok(response);
        var status = result.Code switch { "FORBIDDEN" => 403, "DOCUMENT_NOT_FOUND" or "REVISION_UNAVAILABLE" => 404, _ => 400 };
        return StatusCode(status, ApiErrors.Create(status, result.Code));
    }
}
