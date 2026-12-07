using FigVam.Application.Documents;
using FigVam.Domain.Preview;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

public sealed record PreviewSessionStartRequest(long Revision, PreviewSelection Selection);

[ApiController, Authorize, Route("api/v1/documents/{documentId}/preview/sessions")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404)]
public sealed class PreviewSessionsController(PreviewSessionStore sessions) : ControllerBase
{
    private PreviewSessionOwner Owner => new(User.GetDocumentActor());

    [HttpPost, RequestSizeLimit(16 * 1024), ProducesResponseType<PreviewSessionSnapshot>(200)]
    [EndpointSummary("Start a revision-pinned ephemeral preview session")]
    public async Task<IActionResult> Start(Guid documentId, PreviewSessionStartRequest request, CancellationToken ct)
        => Respond(await sessions.StartAsync(documentId, request.Revision, request.Selection, Owner, ct));

    [HttpGet("{sessionId}"), ProducesResponseType<PreviewSessionSnapshot>(200)]
    [EndpointSummary("Read the confirmed state of a preview session")]
    public async Task<IActionResult> Get(Guid documentId, Guid sessionId, CancellationToken ct)
        => Respond(await sessions.GetAsync(documentId, sessionId, Owner, ct));

    [HttpPost("{sessionId}/interact"), RequestSizeLimit(16 * 1024), ProducesResponseType<PreviewSessionSnapshot>(200),
        ProducesResponseType<ApiError>(409)]
    [EndpointSummary("Apply a versioned preview interaction or session operation")]
    public async Task<IActionResult> Interact(Guid documentId, Guid sessionId, PreviewSessionCommand request, CancellationToken ct)
        => Respond(await sessions.ExecuteAsync(documentId, sessionId, Owner, request, ct));

    [HttpDelete("{sessionId}"), ProducesResponseType(204)]
    [EndpointSummary("Close a preview session and release its retained state")]
    public async Task<IActionResult> Close(Guid documentId, Guid sessionId, CancellationToken ct)
    {
        var result = await sessions.CloseAsync(documentId, sessionId, Owner, ct);
        return result.Code == "OK" ? NoContent() : Respond(result);
    }

    private IActionResult Respond(PreviewSessionStoreResult result)
    {
        if (result.Code == "OK" && result.State is { } state) return Ok(state);
        var status = result.Code switch
        {
            "FORBIDDEN" => 403,
            "DOCUMENT_NOT_FOUND" or "REVISION_UNAVAILABLE" or "PREVIEW_SESSION_NOT_FOUND" => 404,
            "PREVIEW_VERSION_CONFLICT" or "PREVIEW_OPERATION_CONFLICT" or "PREVIEW_REVISION_CONFLICT" => 409,
            _ => 400
        };
        return StatusCode(status, ApiErrors.Create(status, result.Code));
    }
}
