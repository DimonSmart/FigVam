using FigVam.Application.Documents;
using FigVam.Domain.Tokens;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents/{documentId}")]
[Produces("application/json")]
[ProducesResponseType<StructureResponse>(200)]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class DocumentQueryController(IDocumentStructureQueries queries, PreviewSessionStore? sessions = null) : ControllerBase
{
    [HttpGet, EndpointSummary("Read a document at the requested or current revision")]
    public Task<IActionResult> Document(Guid documentId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "document", null, options, ct);
    [HttpGet("profile"), EndpointSummary("Read the Portable UI Profile capabilities at a document revision")]
    [ProducesResponseType<DocumentProfileResponse>(200)]
    public async Task<IActionResult> Profile(Guid documentId, [FromQuery] long? revision, CancellationToken ct)
    {
        if (Request.Query.Keys.Any(key => !string.Equals(key, "revision", StringComparison.OrdinalIgnoreCase)))
            return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        if (Request.Query.TryGetValue("revision", out var revisions) && (revisions.Count != 1 || revision is null))
            return BadRequest(ApiErrors.Create(400, "INVALID_REVISION"));
        var result = await queries.ReadProfileAsync(documentId, revision, User.GetDocumentActor(), ct);
        if (result.Response is { } response) return Ok(response);
        var status = result.Code switch { "FORBIDDEN" => 403, "REVISION_UNAVAILABLE" or "DOCUMENT_NOT_FOUND" => 404, _ => 400 };
        return StatusCode(status, ApiErrors.Create(status, result.Code));
    }
    [HttpGet("pages"), EndpointSummary("List document pages")]
    public Task<IActionResult> Pages(Guid documentId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "pages", null, options, ct);
    [HttpGet("pages/{pageId}"), EndpointSummary("Read a page")]
    public Task<IActionResult> Page(Guid documentId, Guid pageId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "page", pageId, options, ct);
    [HttpGet("pages/{pageId}/screens"), EndpointSummary("List ordered screens on a page") ]
    public Task<IActionResult> PageScreens(Guid documentId, Guid pageId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "page-screens", pageId, options, ct);
    [HttpGet("screens"), EndpointSummary("List document screens")]
    public Task<IActionResult> Screens(Guid documentId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "screens", null, options, ct);
    [HttpGet("screens/{screenId}"), EndpointSummary("Read a screen")]
    public Task<IActionResult> Screen(Guid documentId, Guid screenId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "screen", screenId, options, ct);
    [HttpGet("screens/{screenId}/layout"), EndpointSummary("Read reference bounds, clipping and layout diagnostics for a screen")]
    [ProducesResponseType<ScreenLayoutResponse>(200)]
    public async Task<IActionResult> ScreenLayout(Guid documentId, Guid screenId, CancellationToken ct,
        [FromQuery] long? revision, [FromQuery] int offset = 0, [FromQuery] int limit = 100,
        [FromQuery] double? previewWidth = null, [FromQuery] double? previewHeight = null,
        [FromQuery] double? designWidth = null, [FromQuery] Guid? breakpointId = null,
        [FromQuery] Guid? variantId = null, [FromQuery] Guid? datasetId = null, [FromQuery] TokenTheme theme = TokenTheme.Light,
        [FromQuery] string? splitRatios = null, [FromQuery] string? tabSelections = null, [FromQuery] string? tabHeaderStates = null,
        [FromQuery] string? numericValues = null, [FromQuery] string? controlPartStates = null, [FromQuery] string? toggleValues = null,
        [FromQuery] Guid? previewSessionId = null, [FromQuery] long? previewSessionVersion = null,
        [FromQuery] Guid? previewSurfaceId = null, [FromQuery] Guid? authoringRootId = null, [FromQuery] Guid? authoringVariantId = null, [FromQuery] bool designDataPreview = false, [FromQuery] int? designSampleIndex = null, [FromQuery] string? geometryPreview = null)
    {
        if (Request.Query.TryGetValue("revision", out var revisions) && (revisions.Count != 1 || revision is null))
            return BadRequest(ApiErrors.Create(400, "INVALID_REVISION"));
        if (previewWidth.HasValue != previewHeight.HasValue || Request.Query.Any(parameter =>
                !new[] { "revision", "offset", "limit", "previewWidth", "previewHeight", "designWidth", "breakpointId", "variantId", "datasetId", "theme", "splitRatios", "tabSelections", "tabHeaderStates", "numericValues", "controlPartStates", "toggleValues", "previewSessionId", "previewSessionVersion", "previewSurfaceId", "authoringRootId", "authoringVariantId", "designDataPreview", "designSampleIndex", "geometryPreview" }
                    .Contains(parameter.Key, StringComparer.OrdinalIgnoreCase) ||
                parameter.Value.Count != 1))
            return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        var viewport = previewWidth is { } width && previewHeight is { } height
            ? new FigVam.Domain.Documents.ScreenDimensions(width, height) : null;
        Dictionary<Guid, double>? ratios = null;
        if (splitRatios is not null)
        {
            if (splitRatios.Length > 4096) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
            try { ratios = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, double>>(splitRatios); }
            catch (System.Text.Json.JsonException) { return BadRequest(ApiErrors.Create(400, "INVALID_QUERY")); }
            if (ratios is null) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        }
        Dictionary<Guid, Dictionary<string, double>>? geometry = null;
        if (geometryPreview is not null)
        {
            if (geometryPreview.Length > 2048 || revision is null || previewSessionId is not null || viewport is not null)
                return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
            try { geometry = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, Dictionary<string, double>>>(geometryPreview); }
            catch (System.Text.Json.JsonException) { return BadRequest(ApiErrors.Create(400, "INVALID_QUERY")); }
            if (geometry is null) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        }
        Dictionary<Guid, Guid?>? selectedTabs = null;
        Dictionary<Guid, FigVam.Domain.Components.ControlVisualState>? headerStates = null;
        Dictionary<Guid, double>? numbers = null;
        Dictionary<Guid, FigVam.Domain.Components.ControlVisualState>? parts = null;
        Dictionary<Guid, string?>? toggles = null;
        if (toggleValues?.Length > 8192 || tabSelections?.Length > 8192 || tabHeaderStates?.Length > 8192 || numericValues?.Length > 8192 || controlPartStates?.Length > 8192) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        try
        {
            if (toggleValues is not null) toggles = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, string?>>(toggleValues);
            if (numericValues is not null) numbers = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, double>>(numericValues);
            if (controlPartStates is not null) parts = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, FigVam.Domain.Components.ControlVisualState>>(controlPartStates);
            if (tabSelections is not null) selectedTabs = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, Guid?>>(tabSelections);
            if (tabHeaderStates is not null) headerStates = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, FigVam.Domain.Components.ControlVisualState>>(tabHeaderStates);
        }
        catch (System.Text.Json.JsonException) { return BadRequest(ApiErrors.Create(400, "INVALID_QUERY")); }
        IReadOnlyDictionary<Guid, string?>? textValues = null;
        FigVam.Domain.Preview.PreviewSession? previewSession = null;
        IReadOnlyList<FigVam.Domain.Components.ControlPartStateOverride>? semanticStates = null;
        if (authoringRootId is not null && (previewSessionId is not null || viewport is not null || variantId is not null)) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        if (designDataPreview && (previewSessionId is not null || viewport is not null || authoringRootId is not null)) return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        if ((designWidth is not null || breakpointId is not null) && (previewSessionId is not null || viewport is not null) ||
            previewSessionId.HasValue != previewSessionVersion.HasValue ||
            previewSurfaceId.HasValue && (!previewSessionId.HasValue || previewSurfaceId == Guid.Empty))
            return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        if (previewSessionId is Guid sessionId)
        {
            if (sessions is null || viewport is null || revision is null)
                return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
            var stored = await sessions.GetAsync(documentId, sessionId, new(User.GetDocumentActor()), ct);
            if (stored.State is not { } confirmed)
                return StatusCode(stored.Code == "FORBIDDEN" ? 403 : 404, ApiErrors.Create(stored.Code == "FORBIDDEN" ? 403 : 404, stored.Code));
            if (confirmed.Version != previewSessionVersion || confirmed.Preview.Revision != revision)
                return StatusCode(409, ApiErrors.Create(409, "PREVIEW_VERSION_CONFLICT"));
            var session = confirmed.Preview.Session;
            if (confirmed.Preview.PlaygroundAnchorId is not null)
            {
                // A synthetic screen has no entry in the persisted document.
                // All geometry and visual states come from the confirmed session.
                var layout = confirmed.Preview.Data.ReadSessionLayout(session, confirmed.Preview.Revision,
                    screenId, previewSurfaceId, offset, limit, confirmed.PartStates);
                if (layout.Response is { } projected) return Ok(projected);
                return BadRequest(ApiErrors.Create(400, layout.Code));
            }
            var surface = confirmed.Preview.OverlaySurfaces.FirstOrDefault(s => s.ScreenId == screenId && s.InstanceId == previewSurfaceId);
            // Legacy callers may omit the surface only if a non-base screen has one instance.
            if (surface is null && previewSurfaceId is null)
            {
                var candidates = confirmed.Preview.OverlaySurfaces.Where(s => s.ScreenId == screenId &&
                    s.ContentSource == "Screen").Take(2).ToArray();
                if (candidates.Length == 1) surface = candidates[0];
            }
            if (surface is null)
                return BadRequest(ApiErrors.Create(400, "PREVIEW_SURFACE_NOT_FOUND"));
            if (surface.ContentSource == "ControlTemplatePart" && surface.InstanceId is Guid popupSurfaceId)
            {
                if (offset < 0 || limit is < 1 or > 100)
                    return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
                var popup = confirmed.Preview.Data.ProjectControlPopup(session, popupSurfaceId, confirmed.PartStates);
                if (popup is null || popup.Surface.ScreenId != screenId)
                    return BadRequest(ApiErrors.Create(400, "PREVIEW_SURFACE_NOT_FOUND"));
                var nodeIds = popup.Nodes.Select(node => node.Id).ToHashSet();
                var screenBox = popup.Layout.Boxes.FirstOrDefault(box => !nodeIds.Contains(box.ObjectId));
                var boxes = new List<FigVam.Domain.Layout.LayoutBox>();
                if (screenBox is not null) boxes.Add(screenBox with { ObjectId = screenId });
                boxes.AddRange(popup.Layout.Boxes.Where(box => nodeIds.Contains(box.ObjectId)));
                var page = boxes.Skip(offset).Take(limit).ToArray();
                var byId = popup.Nodes.ToDictionary(node => node.Id);
                var parents = popup.Nodes.SelectMany(parent => parent.ChildIds.Select(child => (child, parent.Id)))
                    .ToDictionary(pair => pair.child, pair => pair.Id);
                var renderNodes = page.Where(box => byId.ContainsKey(box.ObjectId)).Select(box =>
                {
                    var node = byId[box.ObjectId];
                    return new StructureItem(node.Id, "node", Kind: node.Kind, Properties: node.Properties,
                        ChildCount: node.ChildIds.Count, Name: node.Name,
                        ParentId: parents.TryGetValue(node.Id, out var parentId) ? parentId : screenId,
                        CanContainChildren: node.ChildIds.Count > 0, TemplateVisual: node.TemplateVisual ? true : null,
                        ControlTemplate: node.ControlTemplate, NumericPart: node.NumericPart,
                        NumericTemplateOwner: node.NumericTemplateOwner ? true : null, ButtonState: node.ButtonState,
                        ButtonUsesNativeState: node.ButtonUsesNativeState, TogglePart: node.TogglePart,
                        TextInputPart: node.TextInputPart, RangePart: node.RangePart,
                        DisclosurePart: node.DisclosurePart, DisclosureVisualPart: node.DisclosureVisualPart,
                        DisclosureOwner: node.DisclosureOwner);
                }).ToArray();
                var popupResponse = new ScreenLayoutResponse(documentId, confirmed.Preview.Revision, screenId,
                    page, offset == 0 ? popup.Layout.Diagnostics : [], offset, limit, boxes.Count,
                    RenderNodes: renderNodes);
                return Ok(popupResponse);
            }
            session = session.ForSurface(surface.InstanceId ?? Guid.Empty);
            previewSession = session;
            semanticStates = FigVam.Domain.Components.ControlPartStateOverride.ForSurface(confirmed.PartStates, surface.InstanceId ?? Guid.Empty);
            selectedTabs = session.TabSelections().ToDictionary(p => p.Key, p => p.Value);
            textValues = session.TextInputValues();
            // Include scenario-driven values, including noninteractive ProgressBar.
            numbers = session.NumericValues().ToDictionary(p => p.Key, p => p.Value);
            toggles = session.ToggleValues().ToDictionary(p => p.Key, p => p.Value);
        }
        var result = await queries.ReadScreenLayoutAsync(documentId,
            new(screenId, revision, offset, limit, viewport, variantId, datasetId, theme) { DesignWidth = designWidth, BreakpointId = breakpointId, GeometryPreview = geometry, SplitRatios = ratios, TabSelections = selectedTabs, TabHeaderStates = headerStates, NumericValues = numbers, ControlPartStates = parts, SemanticPartStates = semanticStates, ToggleValues = toggles, TextValues = textValues, PreviewSession = previewSession, AuthoringRootId = authoringRootId, AuthoringVariantId = authoringVariantId, DesignDataPreview = designDataPreview, DesignSampleIndex = designSampleIndex }, User.GetDocumentActor(), ct);
        if (result.Response is { } response) return Ok(response);
        var status = result.Code switch { "FORBIDDEN" => 403, "REVISION_UNAVAILABLE" or "DOCUMENT_NOT_FOUND" or
            "SCREEN_NOT_FOUND" or "SCREEN_VARIANT_NOT_FOUND" or "DATASET_NOT_FOUND" => 404, _ => 400 };
        return StatusCode(status, ApiErrors.Create(status, result.Code));
    }
    [HttpGet("search"), EndpointSummary("Search authored nodes throughout the document"), ProducesResponseType<DocumentSearchResponse>(200)]
    public async Task<IActionResult> Search(Guid documentId, [FromServices] DocumentSearchQuery search, [FromQuery] string query,
        CancellationToken ct, [FromQuery] string field = "any", [FromQuery] bool caseSensitive = false, [FromQuery] long? revision = null,
        [FromQuery] int offset = 0, [FromQuery] int limit = 50)
    {
        var result = await search.SearchAsync(documentId, query, field, caseSensitive, revision, offset, limit, User.GetDocumentActor(), ct);
        if (result.Response is { } response) return Ok(response);
        var status = result.Code switch { "FORBIDDEN" => 403, "REVISION_UNAVAILABLE" or "DOCUMENT_NOT_FOUND" => 404, _ => 400 };
        return StatusCode(status, ApiErrors.Create(status, result.Code));
    }

    [HttpGet("intents"), EndpointSummary("List nonempty authored design intents in the document or one screen")]
    public Task<IActionResult> Intents(Guid documentId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "intents", null, options, ct);
    [HttpGet("nodes"), EndpointSummary("List document nodes")]
    public Task<IActionResult> Nodes(Guid documentId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "nodes", null, options, ct);
    [HttpGet("nodes/{nodeId}"), EndpointSummary("Read a node")]
    public Task<IActionResult> Node(Guid documentId, Guid nodeId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "node", nodeId, options, ct);
    [HttpGet("children/{parentId}"), EndpointSummary("List ordered children of a screen or node")]
    public Task<IActionResult> Children(Guid documentId, Guid parentId, [FromQuery] QueryOptions options, CancellationToken ct) => Read(documentId, "children", parentId, options, ct);

    private async Task<IActionResult> Read(Guid documentId, string resource, Guid? id, QueryOptions options, CancellationToken ct)
    {
        if (Request.Query.Keys.Any(k => !new[] { "offset", "limit", "depth", "fields", "screenId", "kind", "tag", "semanticKey", "namePrefix", "revision" }.Contains(k, StringComparer.OrdinalIgnoreCase)))
            return BadRequest(ApiErrors.Create(400, "INVALID_QUERY"));
        if (Request.Query.TryGetValue("revision", out var revisions) && (revisions.Count != 1 || options.Revision is null))
            return BadRequest(ApiErrors.Create(400, "INVALID_REVISION"));
        var result = await queries.QueryAsync(documentId, new(resource, id, options.Offset, options.Limit, options.Depth, options.Fields, options.ScreenId, options.Kind, options.SemanticKey, options.NamePrefix, options.Revision) { Tag = options.Tag }, User.GetDocumentActor(), ct);
        if (result.Response is not null) return Ok(result.Response);
        var status = result.Code switch { "FORBIDDEN" => 403, "REVISION_UNAVAILABLE" or "DOCUMENT_NOT_FOUND" or "PAGE_NOT_FOUND" or "SCREEN_NOT_FOUND" or "NODE_NOT_FOUND" or "PARENT_NOT_FOUND" => 404, _ => 400 };
        return StatusCode(status, ApiErrors.Create(status, result.Code));
    }
}

public sealed class QueryOptions
{
    [System.ComponentModel.Description("Committed document revision to read; omitted selects the current revision.")]
    public long? Revision { get; set; }
    public int Offset { get; set; }
    public int Limit { get; set; } = 50;
    public int Depth { get; set; }
    public string? Fields { get; set; }
    public Guid? ScreenId { get; set; }
    public string? Kind { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(256)]
    public string? SemanticKey { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(256)]
    public string? Tag { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(256)]
    public string? NamePrefix { get; set; }
}

