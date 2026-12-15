using FigVam.Application.Documents;
using FigVam.Domain.Preview;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

public sealed record PreviewSessionStartRequest(long Revision, PreviewSelection? Selection, ComponentPlaygroundStart? Component = null, Guid? StartId = null);

[ApiController, Authorize, Route("api/v1/documents/{documentId}/preview/sessions")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404)]
public sealed class PreviewSessionsController(PreviewSessionStore sessions) : ControllerBase
{
    // The domain limits the serialized configuration to 64 KiB. Allow bounded
    // space for the REST envelope and JSON escaping without raising the global cap.
    private const int MaxPreviewRequestBytes = 128 * 1024;
    private PreviewSessionOwner Owner => new(User.GetDocumentActor());

    [HttpPost, RequestSizeLimit(MaxPreviewRequestBytes), ProducesResponseType<PreviewSessionSnapshot>(200)]
    [EndpointSummary("Start a revision-pinned ephemeral preview session")]
    public async Task<IActionResult> Start(Guid documentId, PreviewSessionStartRequest request, CancellationToken ct)
    {
        if ((request.Selection is null) == (request.Component is null))
            return BadRequest(ApiErrors.Create(400, "INVALID_PREVIEW_REQUEST"));
        return Respond(request.Component is { } component
            ? await sessions.StartComponentAsync(documentId, request.Revision, component, Owner, ct, request.StartId)
            : await sessions.StartAsync(documentId, request.Revision, request.Selection!, Owner, ct, request.StartId));
    }

    [HttpGet("{sessionId}"), ProducesResponseType<PreviewSessionSnapshot>(200)]
    [EndpointSummary("Read the confirmed state of a preview session")]
    public async Task<IActionResult> Get(Guid documentId, Guid sessionId, CancellationToken ct)
        => Respond(await sessions.GetAsync(documentId, sessionId, Owner, ct));

    [HttpPost("{sessionId}/interact"), RequestSizeLimit(MaxPreviewRequestBytes), ProducesResponseType<PreviewSessionSnapshot>(200),
        ProducesResponseType<ApiError>(409)]
    [EndpointSummary("Apply a versioned preview interaction or session operation")]
    public async Task<IActionResult> Interact(Guid documentId, Guid sessionId, PreviewSessionCommand request, CancellationToken ct)
    {
        var result = await sessions.ExecuteAsync(documentId, sessionId, Owner, request, ct);
        // Only a processed interaction has steps. Validation, authorization and
        // optimistic concurrency errors remain ordinary transport errors.
        if (request.Operation == PreviewSessionOperation.Interact && result.State is { } state && result.Steps is { } steps)
            return Ok(state with { Simulation = PreviewSimulationReceipt.From(steps, request.Interactions!.Count) });
        return Respond(result);
    }

    [HttpGet("{sessionId}/behavior"), ProducesResponseType<PreviewBehaviorInspection>(200), ProducesResponseType<ApiError>(409)]
    [EndpointSummary("Inspect a bounded page of effective prototype bindings and the last action trace")]
    public async Task<IActionResult> Behavior(Guid documentId, Guid sessionId, long version, CancellationToken ct,
        Guid? surfaceId = null, int offset = 0, int limit = 32, Guid? occurrenceId = null,
        string? role = null, Guid? tabId = null, string? partKey = null)
    {
        if (version < 0 || offset < 0 || limit is < 1 or > 64)
            return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await sessions.GetAsync(documentId, sessionId, Owner, ct);
        if (result.State is not { } state) return Respond(result);
        if (state.Version != version) return Conflict(ApiErrors.Create(409, "PREVIEW_VERSION_CONFLICT"));
        var session = state.Preview.Session;
        var surface = surfaceId ?? Guid.Empty;
        if (!session.IsKnownSurface(surface))
            return BadRequest(ApiErrors.Create(400, "PREVIEW_SURFACE_NOT_FOUND"));
        try
        {
            if (occurrenceId is Guid occurrence)
            {
                var node = state.Preview.Data.InspectEffectiveNode(session, surface, occurrence, state.PartStates,
                    role, tabId, partKey);
                if (node is null) return BadRequest(ApiErrors.Create(400, "PREVIEW_NODE_UNAVAILABLE"));
                return Ok(new PreviewBehaviorInspection(state.Version, surface, [], 0, 0, limit, [])
                    { EffectiveNode = node });
            }
            var items = state.Preview.Data.InspectBehaviorBindings(session, surface);
            return Ok(new PreviewBehaviorInspection(state.Version, surface, items.Skip(offset).Take(limit).ToArray(),
                items.Count, offset, limit, session.ActionTrace));
        }
        catch (BehaviorEvaluationException error) { return BadRequest(ApiErrors.Create(400, error.Code)); }
        catch (PreviewInteractionException error) { return BadRequest(ApiErrors.Create(400, error.Code)); }
    }

    [HttpGet("{sessionId}/collections"), ProducesResponseType<PreviewCollectionInspection>(200), ProducesResponseType<ApiError>(409)]
    [EndpointSummary("Inspect a bounded page of preview collections, records or occurrence state")]
    public async Task<IActionResult> Collections(Guid documentId, Guid sessionId, long version, CancellationToken ct,
        Guid? surfaceId = null, Guid? repeaterId = null, string? itemKey = null, int offset = 0, int limit = 32,
        string? groupKey = null, bool groupsOnly = false)
    {
        if (version < 0) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await sessions.GetAsync(documentId, sessionId, Owner, ct);
        if (result.State is not { } state) return Respond(result);
        if (state.Version != version) return Conflict(ApiErrors.Create(409, "PREVIEW_VERSION_CONFLICT"));
        try
        {
            return Ok(state.Preview.Data.InspectCollections(state.Preview.Session, version, surfaceId ?? Guid.Empty,
                repeaterId, itemKey, offset, limit, groupKey, groupsOnly));
        }
        catch (PreviewInteractionException error) { return BadRequest(ApiErrors.Create(400, error.Code)); }
    }

    [HttpDelete("{sessionId}"), ProducesResponseType(204)]
    [EndpointSummary("Close a preview session and release its retained state")]
    public async Task<IActionResult> Close(Guid documentId, Guid sessionId, CancellationToken ct)
    {
        var result = await sessions.CloseAsync(documentId, sessionId, Owner, ct);
        // A missing session and a foreign session are deliberately indistinguishable.
        // Repeated close requests from an authorized caller are harmless.
        return result.Code is "OK" or "PREVIEW_SESSION_NOT_FOUND" ? NoContent() : Respond(result);
    }

    [HttpDelete("starts/{startId}"), ProducesResponseType(204)]
    [EndpointSummary("Cancel a preview start by its client correlation ID")]
    public async Task<IActionResult> CancelStart(Guid documentId, Guid startId, CancellationToken ct)
    {
        var result = await sessions.CancelStartAsync(documentId, startId, Owner, ct);
        return result.Code is "OK" or "PREVIEW_SESSION_NOT_FOUND" ? NoContent() : Respond(result);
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
