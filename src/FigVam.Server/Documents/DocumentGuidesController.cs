using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

public sealed record EditGuidesRequest(Guid CommandId, long ExpectedRevision, IReadOnlyList<GuideMutation> Changes);
public sealed record CompileGuidedScenarioRequest(Guid ScenarioId, Guid StartScreenId, string Markdown,
    IReadOnlyDictionary<string, GuidedTargetBinding>? Bindings = null, long? Revision = null);
public sealed record DocumentGuidesResponse(Guid DocumentId, long Revision, IReadOnlyList<DocumentGuide> Items);

[ApiController, Authorize, Route("api/v1/documents/{documentId}/guides")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404)]
public sealed class DocumentGuidesController(IDocumentAuthorization authorization, IDocumentStateReader reader) : ControllerBase
{
    [HttpPost("compile"), EndpointSummary("Compile guided Markdown without changing the document"),
        ProducesResponseType<DocumentGuide>(200)]
    public async Task<IActionResult> Compile(Guid documentId, CompileGuidedScenarioRequest request, CancellationToken ct)
    {
        if (request.Revision < 0) return BadRequest(ApiErrors.Create(400, "INVALID_REVISION"));
        if (!await authorization.CanReadAsync(User.GetDocumentActor(), documentId, ct))
            return StatusCode(403, ApiErrors.Create(403, "FORBIDDEN"));
        var result = await reader.ReadAsync(documentId, request.Revision, ct);
        if (result.State is not { } state) return NotFound(ApiErrors.Create(404, result.Code));
        try
        {
            return Ok(GuidedMarkdownCompiler.Compile(state.Document, request.ScenarioId, request.StartScreenId,
                request.Markdown, request.Bindings));
        }
        catch (GuidedMarkdownException error)
        {
            return BadRequest(ApiErrors.Create(400, "INVALID_GUIDED_MARKDOWN") with { Detail = error.Message });
        }
    }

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
