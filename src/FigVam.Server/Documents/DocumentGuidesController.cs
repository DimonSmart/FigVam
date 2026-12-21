using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

public sealed record EditGuidesRequest(Guid CommandId, long ExpectedRevision, IReadOnlyList<GuideMutation> Changes);
public sealed record DocumentGuidesResponse(Guid DocumentId, long Revision, IReadOnlyList<DocumentGuide> Items);

[ApiController, Authorize, Route("api/v1/documents/{documentId}/guides")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404)]
public sealed class DocumentGuidesController(IDocumentAuthorization authorization, IDocumentStateReader reader) : ControllerBase
{
    [HttpGet, EndpointSummary("Read guided demonstrations saved in a document"), ProducesResponseType<DocumentGuidesResponse>(200)]
    public async Task<IActionResult> Read(Guid documentId, [FromQuery] long? revision, CancellationToken ct)
    {
        if (revision < 0) return BadRequest(ApiErrors.Create(400, "INVALID_REVISION"));
        if (!await authorization.CanReadAsync(User.GetDocumentActor(), documentId, ct))
            return StatusCode(403, ApiErrors.Create(403, "FORBIDDEN"));
        var result = await reader.ReadAsync(documentId, revision, ct);
        return result.State is { } state
            ? Ok(new DocumentGuidesResponse(documentId, state.Revision, state.Document.Guides))
            : NotFound(ApiErrors.Create(404, result.Code));
    }
}
