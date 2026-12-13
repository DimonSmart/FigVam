using FigVam.Application.Documents;
using FigVam.Domain.Tokens;
using FigVam.Domain.Components;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents/{documentId}/components")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class DocumentComponentController(IDocumentComponentQueries queries) : ControllerBase
{
    [HttpGet, EndpointSummary("Search component definitions at a document revision"), ProducesResponseType<ComponentListResponse>(200)]
    public async Task<IActionResult> List(Guid documentId, [FromQuery] long? revision, [FromQuery] string? search, [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken ct = default, [FromQuery] Guid? rootNodeId = null)
    {
        if (!ValidQuery("revision", "search", "offset", "limit", "rootNodeId")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.ListAsync(documentId, revision, search, offset, limit, User.GetDocumentActor(), ct, rootNodeId);
        return Result(result.Code, result.Response);
    }
    [HttpGet("catalog"), EndpointSummary("Search lightweight component catalog entries at a document revision"), ProducesResponseType<ComponentCatalogResponse>(200)]
    public async Task<IActionResult> Catalog(Guid documentId, [FromQuery] long? revision, [FromQuery] string? search, [FromQuery] string? kind,
        int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (!ValidQuery("revision", "search", "kind", "offset", "limit")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.CatalogAsync(documentId, revision, search, kind, offset, limit, User.GetDocumentActor(), ct);
        return Result(result.Code, result.Response);
    }
    [HttpGet("{componentId}"), EndpointSummary("Read a component definition at a document revision"), ProducesResponseType<ComponentResponse>(200)]
    public async Task<IActionResult> Read(Guid documentId, Guid componentId, [FromQuery] long? revision, CancellationToken ct, [FromQuery] Guid? variantId = null)
    {
        if (!ValidQuery("revision", "variantId")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.ReadAsync(documentId, componentId, revision, User.GetDocumentActor(), ct, variantId);
        return Result(result.Code, result.Response);
    }
    [HttpGet("{componentId}/references"), EndpointSummary("List direct or indirect authored component references"), ProducesResponseType<ComponentReferencesResponse>(200)]
    public async Task<IActionResult> References(Guid documentId, Guid componentId, [FromQuery] long? revision, [FromQuery] string? mode,
        [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!ValidQuery("revision", "mode", "offset", "limit")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.ReferencesAsync(documentId, componentId, revision, mode, offset, limit, User.GetDocumentActor(), ct);
        return Result(result.Code, result.Response);
    }
    [HttpPost("{componentId}/validate-lifecycle"), EndpointSummary("Validate component lifecycle operation without mutation"), ProducesResponseType<ComponentLifecycleValidation>(200)]
    public async Task<IActionResult> ValidateLifecycle(Guid documentId, Guid componentId, [FromQuery] long revision, [FromBody] ComponentContractEdit edit, CancellationToken ct)
    {
        if (!ValidQuery("revision")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.ValidateLifecycleAsync(documentId, componentId, revision, edit, User.GetDocumentActor(), ct);
        return Result(result.Code, result.Response);
    }
    [HttpGet("instances/{nodeId}"), EndpointSummary("Inspect a component instance and effective parameters"), ProducesResponseType<ComponentInstanceInspection>(200)]
    public async Task<IActionResult> Instance(Guid documentId, Guid nodeId, [FromQuery] long? revision, CancellationToken ct = default)
    {
        if (!ValidQuery("revision")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.InstanceAsync(documentId, nodeId, revision, User.GetDocumentActor(), ct);
        return Result(result.Code, result.Response);
    }
    [HttpGet("{componentId}/usages"), EndpointSummary("List component instances at a document revision"), ProducesResponseType<ComponentUsagesResponse>(200)]
    public async Task<IActionResult> Usages(Guid documentId, Guid componentId, [FromQuery] long? revision, [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!ValidQuery("revision", "offset", "limit")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.UsagesAsync(documentId, componentId, revision, offset, limit, User.GetDocumentActor(), ct);
        return Result(result.Code, result.Response);
    }
    [HttpGet("{componentId}/visual"), EndpointSummary("Resolve an isolated component visual"), ProducesResponseType<ComponentVisualResponse>(200)]
    public async Task<IActionResult> Visual(Guid documentId, Guid componentId, [FromQuery] long? revision,
        [FromQuery] Guid? variantId, [FromQuery] TokenTheme theme = TokenTheme.Light, CancellationToken ct = default, [FromQuery] Guid? instanceId = null)
    {
        if (!ValidQuery("revision", "variantId", "theme", "instanceId")) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var result = await queries.VisualAsync(documentId, componentId, revision, variantId, theme, User.GetDocumentActor(), ct, instanceId);
        return Result(result.Code, result.Response);
    }
    private bool ValidQuery(params string[] names) => Request.Query.All(k => names.Contains(k.Key, StringComparer.OrdinalIgnoreCase) && k.Value.Count == 1);
    private IActionResult Result<T>(string code, T? response) where T : class
    {
        if (response is not null) return Ok(response);
        var status = code switch { "FORBIDDEN" => 403, "REVISION_UNAVAILABLE" or "DOCUMENT_NOT_FOUND" or "COMPONENT_NOT_FOUND" or "NODE_NOT_FOUND" or "NOT_COMPONENT_INSTANCE" => 404, _ => 400 };
        return StatusCode(status, ApiErrors.Create(status, code));
    }
}
