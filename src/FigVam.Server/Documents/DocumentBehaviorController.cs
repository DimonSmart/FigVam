using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

public sealed record BehaviorScenarioValidationResponse(long Revision, Guid ScenarioId, bool Valid,
    IReadOnlyList<StructureError> Diagnostics);

[ApiController, Authorize, Route("api/v1/documents/{documentId}/behavior")]
public sealed class DocumentBehaviorController(IDocumentStateReader reader, IDocumentAuthorization authorization, INodeProfile profile) : ControllerBase
{
    private async Task<IActionResult> Read(Guid documentId, long? revision, Func<DocumentState, IActionResult> read, CancellationToken ct)
    {
        if (!await authorization.CanReadAsync(User.GetDocumentActor(), documentId, ct)) return Forbid();
        if (revision < 0) return BadRequest(ApiErrors.Create(400, "INVALID_REVISION"));
        var result = await reader.ReadAsync(documentId, revision, ct);
        return result.State is { } state ? read(state) : NotFound(ApiErrors.Create(404, result.Code));
    }

    [HttpGet("variables"), ProducesResponseType<BehaviorVariablesResponse>(200)]
    public Task<IActionResult> Variables(Guid documentId, long? revision, CancellationToken ct, Guid? variableId = null, int offset = 0, int limit = 50)
        => Read(documentId, revision, state =>
        {
            if (offset < 0 || limit is < 1 or > 100) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
            var items = state.Document.PrototypeVariables.Where(v => variableId is null || v.Id == variableId).ToArray();
            if (variableId is not null && items.Length == 0) return NotFound(ApiErrors.Create(404, "BEHAVIOR_VARIABLE_NOT_FOUND"));
            return Ok(new BehaviorVariablesResponse(state.Revision, items.Skip(offset).Take(limit).ToArray(), items.Length, offset, limit));
        }, ct);

    [HttpGet("variables/{variableId}/usages"), ProducesResponseType<BehaviorUsagesResponse>(200)]
    public Task<IActionResult> Usages(Guid documentId, Guid variableId, long? revision, CancellationToken ct, int offset = 0, int limit = 50)
        => Read(documentId, revision, state =>
        {
            if (offset < 0 || limit is < 1 or > 100) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
            if (!state.Document.PrototypeVariables.Any(v => v.Id == variableId)) return NotFound(ApiErrors.Create(404, "BEHAVIOR_VARIABLE_NOT_FOUND"));
            var items = DocumentBehaviorQueries.Usages(state.Document, variableId);
            return Ok(new BehaviorUsagesResponse(state.Revision, items.Skip(offset).Take(limit).ToArray(), items.Count, offset, limit));
        }, ct);

    // Use the same candidate-document validator as authoring commands, without
    // publishing a command or changing the pinned revision.
    [HttpPost("validate-scenario"), ProducesResponseType<BehaviorScenarioValidationResponse>(200)]
    [EndpointSummary("Validate a complete scenario draft including nested branches at a pinned document revision")]
    public Task<IActionResult> ValidateScenario(Guid documentId, long revision, [FromBody] PreviewScenario scenario, CancellationToken ct)
        => Read(documentId, revision, state =>
        {
            if (scenario.Id == Guid.Empty) return BadRequest(ApiErrors.Create(400, "INVALID_ID"));
            var candidate = DocumentScenarioEditor.Set(state.Document, scenario.Id, scenario);
            var errors = DocumentStructureValidator.Validate(candidate, profile);
            return Ok(new BehaviorScenarioValidationResponse(state.Revision, scenario.Id, errors.Count == 0,
                errors.Take(16).ToArray()));
        }, ct);

    [HttpGet("bindings/{nodeId}"), ProducesResponseType<BehaviorBindingResponse>(200)]
    public Task<IActionResult> Binding(Guid documentId, Guid nodeId, long? revision, CancellationToken ct)
        => Read(documentId, revision, state => DocumentBehaviorQueries.Binding(state, nodeId, profile) is { } binding
            ? Ok(binding) : NotFound(ApiErrors.Create(404, "NODE_NOT_FOUND")), ct);
}
