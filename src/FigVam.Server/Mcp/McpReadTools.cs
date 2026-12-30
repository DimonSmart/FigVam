using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpReadTools(IHttpContextAccessor accessor, IDocumentStructureQueries queries,
    IDocumentTokenQueries tokens, IDocumentScenarioQueries scenarios, IDocumentComponentQueries components,
    PreviewSessionStore sessions, DocumentSearchQuery? search = null)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId);

    private static readonly JsonSerializerOptions ResponseOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static CallToolResult Result(string code, object? response, string? message = null,
        int? requestedLimit = null, string[]? availableFilters = null, object? suggestedArguments = null)
    {
        var failed = response is null;
        var projected = response is StructureResponse structure ? McpPathData.Project(structure, ResponseOptions) : null;
        var value = JsonSerializer.SerializeToElement(projected ?? response ?? new { status = "REJECTED", code, message = message ?? "The document operation was rejected." },
            ResponseOptions);
        if (System.Text.Encoding.UTF8.GetByteCount(value.GetRawText()) > 256 * 1024)
        {
            var small = JsonSerializer.SerializeToElement(new
            {
                status = "REJECTED", code = "RESULT_TOO_LARGE",
                message = "Response exceeds the 256 KiB text limit. Retry with fewer details or a smaller page; no partial data was returned.",
                requestedLimit, suggestedLimit = requestedLimit is > 1 ? Math.Max(1, requestedLimit.Value / 2) : (int?)null,
                availableFilters, suggestedArguments
            }, ResponseOptions);
            return new CallToolResult { Content = [], StructuredContent = small, IsError = true };
        }
        return new CallToolResult { Content = [], StructuredContent = value, IsError = failed };
    }

    internal static CallToolResult StateError(SemanticStateDiagnostic diagnostic)
    {
        var data = JsonSerializer.SerializeToElement(new { status = "REJECTED", diagnostic.Code,
            diagnostic.NodeId, diagnostic.Role, diagnostic.TabId, diagnostic.Message }, ResponseOptions);
        return new CallToolResult { IsError = true, StructuredContent = data, Content = [] };
    }

    internal static object[] OverlayInstanceSummaries(PreviewSession session) =>
        session.OverlayInstances.Select(o => (object)new { o.Id, o.ScreenId, o.ParentId, o.TriggerNodeId, o.AnchorNodeId, o.Configuration,
            controlPopup = o.ControlPopup is { } popup ? new { popup.OwnerNodeId, popup.Kind, popup.PopupRole, popup.DynamicRole, popup.SecondaryDynamicRole } : null }).ToArray();

    internal static CallToolResult? ValidatePage(int offset, int limit, int maximum = 100,
        string offsetName = "offset", string limitName = "limit")
    {
        if (offset >= 0 && limit >= 1 && limit <= maximum) return null;
        var data = JsonSerializer.SerializeToElement(new
        {
            status = "REJECTED", code = "INVALID_QUERY",
            propertyPath = offset < 0 ? offsetName : limitName,
            expected = new { minimum = offset < 0 ? 0 : 1, maximum = offset < 0 ? (int?)null : maximum },
            actual = offset < 0 ? offset : limit
        }, ResponseOptions);
        return new CallToolResult { IsError = true, StructuredContent = data, Content = [] };
    }

    internal static CallToolResult? ValidatePartStates(IReadOnlyList<ControlPartStateOverride>? states)
    {
        if (ControlPartStateOverride.ValidList(states)) return null;
        if (states?.FirstOrDefault(s => s is not null && !s.IsValid()) is { } invalid)
            return StateError(new("INVALID_PART_STATE", invalid.NodeId, invalid.Role, invalid.TabId,
                "Invalid address or state. Only Default, Hover, Pressed and Focused are accepted."));
        return Result("INVALID_PART_STATE", null, "Provide at most 128 valid semantic state entries.");
    }

    [McpServerTool(Name = "search_nodes", ReadOnly = true), Description("Search authored nodes across all screens. Literal query; field any, name, text, kind, tag or token. Returns compact matches, source screen/component, variant and whether replacement is safe. Text includes saved literal text, placeholders and alt text; dynamic/bound content is not changed.")]
    public async Task<CallToolResult> SearchNodes(string query, string field = "any", bool caseSensitive = false, long? revision = null,
        int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (search is null) return Result("NOT_AVAILABLE", null);
        var result = await search.SearchAsync(Grant.DocumentId, query, field, caseSensitive, revision, offset, limit, Actor, ct);
        return Result(result.Code, result.Response, requestedLimit: limit);
    }

    [McpServerTool(Name = "list_design_intents", ReadOnly = true), Description("List only nonempty authored design-intent notes with target IDs and names. Omit screenId for the whole document, including reusable component roots. UserIntent is an explicitly stated user requirement; DesignRationale is a discretionary choice. No visual properties are returned.")]
    public Task<CallToolResult> ListDesignIntents(Guid? screenId = null, int offset = 0, int limit = 25, long? revision = null, CancellationToken ct = default) =>
        Read(new("intents", Offset: offset, Limit: limit, Fields: "name,kind,parentId,intent", ScreenId: screenId, Revision: revision), ct);

    private async Task<CallToolResult> Read(StructureQuery query, CancellationToken ct)
    {
        if (ValidatePage(query.Offset, query.Limit) is { } invalid) return invalid;
        var r = await queries.QueryAsync(Grant.DocumentId, query, Actor, ct);
        return query.Resource switch
        {
            "nodes" => Result(r.Code, r.Response, requestedLimit: query.Limit,
                availableFilters: ["rootNodeId", "depth", "offset", "limit", "includeProperties", "includeResolvedProperties", "propertyNames", "tag", "semanticKey"],
                suggestedArguments: new { limit = Math.Max(1, query.Limit / 2), includeProperties = false, includeResolvedProperties = false }),
            "node" => Result(r.Code, r.Response, availableFilters: ["depth", "fields", "propertyNames", "includeResolvedProperties"],
                suggestedArguments: new { depth = 0, fields = "name,kind,childCount,parentId,tag", includeResolvedProperties = false }),
            "pages" or "page-screens" or "children" => Result(r.Code, r.Response, requestedLimit: query.Limit,
                availableFilters: ["offset", "limit"]),
            _ => Result(r.Code, r.Response)
        };
    }

    private Task<CallToolResult> ReadThemed(StructureQuery query, string theme, CancellationToken ct) =>
        theme is "Light" or "Dark"
            ? Read(query with { Theme = Enum.Parse<TokenTheme>(theme) }, ct)
            : Task.FromResult(Result("INVALID_THEME", null, "Theme must be Light or Dark."));

    [McpServerTool(Name = "get_document", ReadOnly = true), Description("Read document name, revision and first pages. Use list_pages for more. Use list_assets for the current coverAssetId and set_document_cover to change it.")]
    public async Task<CallToolResult> GetDocument(CancellationToken ct, int offset = 0, int limit = 50, long? revision = null)
    {
        if (ValidatePage(offset, limit) is { } invalid) return invalid;
        var doc = await queries.QueryAsync(Grant.DocumentId, new("document", Fields: "name,childCount", Revision: revision), Actor, ct);
        if (doc.Response is null) return Result(doc.Code, null);
        var pages = await queries.QueryAsync(Grant.DocumentId, new("pages", Offset: offset, Limit: limit, Fields: "name,childCount", Revision: doc.Response.Revision), Actor, ct);
        return Result(pages.Code, pages.Response is null ? null : new { doc.Response.DocumentId, doc.Response.Revision,
            name = doc.Response.Items[0].Name, pages = pages.Response.Items, pages.Response.Total, offset, limit,
            hasMore = (long)offset + limit < pages.Response.Total });
    }

    [McpServerTool(Name = "list_pages", ReadOnly = true), Description("List pages at a document revision.")]
    public Task<CallToolResult> ListPages(int offset = 0, int limit = 50, long? revision = null, CancellationToken ct = default) =>
        Read(new("pages", Offset: offset, Limit: limit, Fields: "name,childCount", Revision: revision), ct);

    [McpServerTool(Name = "list_screens", ReadOnly = true), Description("List screens on the specified page.")]
    public Task<CallToolResult> ListScreens(Guid pageId, int offset = 0, int limit = 50, long? revision = null, CancellationToken ct = default) =>
        Read(new("page-screens", pageId, offset, limit, Fields: "name,dimensions,childCount", Revision: revision), ct);

    [McpServerTool(Name = "list_guides", ReadOnly = true), Description("Read shared screen guides (x = vertical, y = horizontal) at the selected revision.")]
    public Task<CallToolResult> ListGuides(Guid screenId, long? revision = null, CancellationToken ct = default) =>
        Read(new("screen", screenId, Fields: "guides", Revision: revision), ct);

    [McpServerTool(Name = "get_screen", ReadOnly = true), Description("Read screen dimensions and root nodes.")]
    public Task<CallToolResult> GetScreen(Guid screenId, long? revision = null, CancellationToken ct = default) =>
        Read(new("screen", screenId, Depth: 1, Fields: "name,dimensions,kind,childCount,parentId", Revision: revision), ct);

    [McpServerTool(Name = "get_node", ReadOnly = true), Description("Read node kind, tag (guided scenario label), explicitly assigned properties and child IDs. Use set_node_tag to assign or clear it. semanticKey is the legacy read alias. Use depth=0 for one node, fields (comma-separated name, kind, properties, childCount, parentId, tabControl, controlTemplate, tag, dataBindings, repeater, intent) and propertyNames to narrow output. Set includeResolvedProperties for effective properties and defaults.")]
    public Task<CallToolResult> GetNode(Guid nodeId, long? revision = null, bool includeResolvedProperties = false, string theme = "Light", CancellationToken ct = default, int depth = 1, string? fields = null, string[]? propertyNames = null) =>
        ReadThemed(new("node", nodeId, Depth: depth, Fields: fields ?? "name,kind,properties,childCount,parentId,tabControl,controlTemplate,tag,semanticKey", Revision: revision, IncludeResolvedProperties: includeResolvedProperties) { PropertyNames = propertyNames }, theme, ct);

    [McpServerTool(Name = "list_children", ReadOnly = true), Description("List ordered children of a screen or container.")]
    public Task<CallToolResult> ListChildren(Guid parentId, int offset = 0, int limit = 50, long? revision = null, CancellationToken ct = default) =>
        Read(new("children", parentId, offset, limit, Fields: "name,kind,childCount,parentId", Revision: revision), ct);

    [McpServerTool(Name = "get_screen_tree", ReadOnly = true), Description("Read a paginated flat list of screen descendants with parent IDs and tag (guided scenario label). Filter by exact tag (searches all depths by default). The legacy semanticKey filter remains accepted; conflicting values are rejected. Without a tag filter, depth defaults to 3. rootNodeId restricts the result to that subtree (including the root); depth is relative to that root. propertyNames filters explicit and resolved properties. Set includeProperties to return explicitly assigned properties in the same format as get_node. Set includeResolvedProperties independently to return effective properties and defaults for the selected theme. This does not modify the document.")]
    public Task<CallToolResult> GetScreenTree(Guid screenId, int? depth = null, int offset = 0, int limit = 25, long? revision = null, bool includeProperties = false, bool includeResolvedProperties = false, string theme = "Light", CancellationToken ct = default, Guid? rootNodeId = null, string[]? propertyNames = null, string? semanticKey = null, string? tag = null) =>
        ReadThemed(new("nodes", rootNodeId, Offset: offset, Limit: limit, Fields: includeProperties ? "name,kind,childCount,parentId,properties,tabControl,controlTemplate,tag,semanticKey" : "name,kind,childCount,parentId,tag,semanticKey", ScreenId: screenId, SemanticKey: semanticKey, Revision: revision, MaxDepth: depth ?? (tag is null && semanticKey is null ? 3 : (int?)null), IncludeResolvedProperties: includeResolvedProperties) { PropertyNames = propertyNames, Tag = tag }, theme, ct);

    [McpServerTool(Name = "list_node_types", ReadOnly = true), Description("List node kinds supported by the document profile.")]
    public async Task<CallToolResult> ListNodeTypes(CancellationToken ct)
    {
        var r = await queries.ReadProfileAsync(Grant.DocumentId, null, Actor, ct);
        return Result(r.Code, r.Response is null ? null : new { r.Response.Revision, kinds = r.Response.Kinds.Select(k => k.Kind) });
    }

    [McpServerTool(Name = "get_node_schema", ReadOnly = true), Description("Discover node properties for create_node/set_node_properties. Supply kind or kinds (batch). Default detail=summary: propertyGroups sections (optional kinds, properties array of descriptors with names, type and constraints); omitted kinds means all requested kinds. detail=compact adds defaultGroups (optional kinds, values map) and complex formats; detail=full returns exact JSON input schemas. Filter with properties or fields (properties, controlTemplate, functionalActions, behaviorBindings, dataBindings). Request fields=[dataBindings] for accepted Dataset JSON types and value conventions.")]
    public async Task<CallToolResult> GetNodeSchema(CancellationToken ct, string? kind = null,
        string[]? kinds = null, string? detail = null, string[]? fields = null, string[]? properties = null)
    {
        if ((kind is null) == (kinds is null) || (kind is not null && string.IsNullOrWhiteSpace(kind)) ||
            (kinds is not null && (kinds.Length is < 1 or > 32 || kinds.Any(string.IsNullOrWhiteSpace) ||
                kinds.Distinct(StringComparer.Ordinal).Count() != kinds.Length)))
            return Result("INVALID_SCHEMA_REQUEST", null, "Supply one kind or 1-32 distinct kinds.");
        if (detail is not null && detail is not ("summary" or "compact" or "full"))
            return Result("INVALID_SCHEMA_DETAIL", null, "Expected summary, compact or full.");
        if (fields is not null && (fields.Length == 0 || fields.Any(f => f is not ("properties" or "controlTemplate" or "functionalActions" or "behaviorBindings" or "dataBindings"))))
            return Result("INVALID_SCHEMA_FIELDS", null, "Expected properties, controlTemplate, functionalActions, behaviorBindings or dataBindings.");
        if (properties is not null && (properties.Length is < 1 or > 128 || properties.Any(string.IsNullOrWhiteSpace) ||
            (fields is not null && !fields.Contains("properties", StringComparer.Ordinal) && !fields.Contains("dataBindings", StringComparer.Ordinal))))
            return Result("INVALID_SCHEMA_PROPERTIES", null, "Supply 1-128 property names and include the properties or dataBindings field.");

        var r = await queries.ReadProfileAsync(Grant.DocumentId, null, Actor, ct);
        if (r.Response is null) return Result(r.Code, null);
        var selected = new List<NodeKindDefinition>();
        foreach (var requested in kinds ?? [kind!])
        {
            var definition = r.Response.Kinds.FirstOrDefault(k => k.Kind == requested);
            if (definition is null) return Result("UNSUPPORTED_NODE_KIND", null);
            selected.Add(definition);
        }
        if (properties is not null && properties.Any(p => !selected.Any(k => k.Properties.ContainsKey(p))))
            return Result("UNSUPPORTED_PROPERTY", null, "At least one requested property is not supported by any selected kind.");

        var response = McpNodeSchemaDiscovery.Describe(selected, r.Response.ControlTemplates, detail ?? "summary",
            fields, properties, batch: kinds is not null);
        return Result("OK", response, availableFilters: ["kind", "kinds", "detail", "fields", "properties"],
            suggestedArguments: new { detail = "summary" });
    }

    [McpServerTool(Name = "list_components", ReadOnly = true), Description("List ordinary components, including template role metadata, parameters and variants.")]
    public async Task<CallToolResult> ListComponents(int offset = 0, int limit = 20, long? revision = null, string? search = null, CancellationToken ct = default)
    {
        if (ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        var response = await components.ListAsync(Grant.DocumentId, revision, search, offset, limit, Actor, ct);
        return Result(response.Code, response.Response);
    }

    [McpServerTool(Name = "get_component", ReadOnly = true), Description("Read an ordinary component definition and its functional role metadata, parameters and variants. includeDetails=false returns only identity and counts. Pass variantId to resolve inherited parameter values for that variant.")]
    public async Task<CallToolResult> GetComponent(Guid componentId, long? revision = null, CancellationToken ct = default, bool includeDetails = true, Guid? variantId = null)
    {
        var response = await components.ReadAsync(Grant.DocumentId, componentId, revision, Actor, ct, variantId);
        if (!includeDetails && response.Response is { } item)
        {
            var c = item.Component;
            return Result(response.Code, new { item.DocumentId, item.Revision, component = new
            {
                c.Id, c.Name, c.RootNodeId, parameterCount = c.Parameters.Count, variantCount = c.Variants.Count,
                slotCount = c.Slots.Count, bindingCount = c.Bindings.Count, controlKind = c.ControlTemplate?.ControlKind
            } });
        }
        return Result(response.Code, response.Response, availableFilters: ["includeDetails", "variantId"], suggestedArguments: new { includeDetails = false });
    }

    [McpServerTool(Name = "list_token_types", ReadOnly = true), Description("List design token types accepted by create_token. Use get_token_schema for each type.")]
    public CallToolResult ListTokenTypes() =>
        Result("OK", new { types = Enum.GetNames<TokenType>() });

    [McpServerTool(Name = "get_token_schema", ReadOnly = true), Description("Read the value schema, categories, constraints, examples, aliases and theme semantics for a design token type. Use compact=true for shared expression formats and literal constraints.")]
    public CallToolResult GetTokenSchema(string type, bool compact = false)
    {
        if (!Enum.GetNames<TokenType>().Contains(type, StringComparer.Ordinal))
            return Result("INVALID_ENUM", null, "Expected one of: " + string.Join(", ", Enum.GetNames<TokenType>()));
        var tokenType = Enum.Parse<TokenType>(type);
        return Result("OK", McpTokenSchemas.Describe(tokenType, compact));
    }

    [McpServerTool(Name = "list_tokens", ReadOnly = true), Description("List design tokens and Light/Dark values.")]
    public async Task<CallToolResult> ListTokens(int offset = 0, int limit = 50, long? revision = null, CancellationToken ct = default)
    {
        if (ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        var r = await tokens.ListAsync(Grant.DocumentId, revision, offset, limit, Actor, ct);
        return Result(r.Code, r.Response);
    }

    [McpServerTool(Name = "get_token_usages", ReadOnly = true), Description("List direct and indirect token dependencies in both themes at a pinned revision. Use offset and limit (1-100) to paginate.")]
    public async Task<CallToolResult> GetTokenUsages(Guid tokenId, long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        var r = await tokens.UsagesAsync(Grant.DocumentId, tokenId, revision, offset, limit, Actor, ct);
        return Result(r.Code, r.Response);
    }

    [McpServerTool(Name = "list_scenarios", ReadOnly = true), Description("List interactive scenarios on a screen.")]
    public async Task<CallToolResult> ListScenarios(Guid screenId, int offset = 0, int limit = 50, long? revision = null, CancellationToken ct = default)
    {
        if (ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        var r = await scenarios.ReadAsync(Grant.DocumentId, screenId, null, revision, offset, limit, Actor, ct);
        return Result(r.Code, r.Response);
    }

    [McpServerTool(Name = "get_screen_layout", ReadOnly = true), Description("Read computed bounds, projected functional parts and diagnostics for Light (default) or Dark. Set viewportWidth to evaluate responsive breakpoints at that logical width; variantId selects an independent manual variant. Bounds only by default; set includeRenderNodes=true for renderer nodes and overrides; nodeId selects one authored or runtime layout occurrence before pagination. designDataPreview=true returns read-only design collection occurrences using saved data; preview=true or runtime overrides use the full Preview projection. To read a live Preview stack, pass previewSessionId and previewSessionVersion from simulate_preview; omit previewSurfaceId (or use the empty UUID) for the base screen or pass a runtime surface ID for an overlay or popup. With a session, screenId may be omitted and is resolved from the surface; a supplied screenId must match. The session theme and viewport are authoritative. The detailed response includes all overlaySurfaces and overlayInstances; bounds-only mode omits overlayInstances and dynamic part details. partStates addresses transient states by nodeId, optional role for Button (ClickSurface), and tabId for Header; raw state-key maps remain supported.")]
    public async Task<CallToolResult> GetScreenLayout(Guid screenId = default, int offset = 0, int limit = 25, long? revision = null, string theme = "Light", Dictionary<Guid, double>? numericValues = null,
        Dictionary<Guid, ControlVisualState>? controlPartStates = null, CancellationToken ct = default,
        Dictionary<Guid, Guid?>? tabSelections = null, Dictionary<Guid, ControlVisualState>? tabHeaderStates = null,
        IReadOnlyList<ControlPartStateOverride>? partStates = null, bool preview = false,
        Guid? previewSessionId = null, long? previewSessionVersion = null, Guid? previewSurfaceId = null,
        bool includeRenderNodes = false, Guid? nodeId = null, bool designDataPreview = false, double? viewportWidth = null, Guid? variantId = null)
    {
        if (ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        if (nodeId == Guid.Empty) return Result("INVALID_QUERY", null);
        CallToolResult LayoutResult(string code, JsonObject response)
        {
            if (!includeRenderNodes)
            {
                foreach (var key in new[] { "renderNodes", "overrides", "overlayInstances", "dynamicParts", "secondaryDynamicParts" }) response.Remove(key);
            }
            return Result(code, response, requestedLimit: limit, availableFilters: ["nodeId", "offset", "limit", "includeRenderNodes"],
                suggestedArguments: new { limit = Math.Max(1, limit / 2), includeRenderNodes = false });
        }
        if (theme is not ("Light" or "Dark")) return Result("INVALID_THEME", null, "Theme must be Light or Dark.");
        if (ValidatePartStates(partStates) is { } invalid) return invalid;
        var hasSession = previewSessionId is not null;
        if (viewportWidth is double requestedWidth && (!double.IsFinite(requestedWidth) || requestedWidth <= 0 || requestedWidth > 10000)) return Result("INVALID_QUERY", null);
        if (hasSession && (viewportWidth is not null || variantId is not null)) return Result("PREVIEW_SESSION_OVERRIDE_CONFLICT", null);
        if (designDataPreview && (viewportWidth is not null || hasSession || preview || numericValues is not null || controlPartStates is not null || partStates is not null || tabHeaderStates is not null))
            return Result("INVALID_QUERY", null, "Design data projection cannot use runtime overrides.");
        if (hasSession != (previewSessionVersion is not null) ||
            !hasSession && previewSurfaceId is not null ||
            previewSessionId == Guid.Empty || previewSessionVersion is < 0 || !hasSession && screenId == Guid.Empty)
            return Result("INVALID_PREVIEW_SESSION", null);
        if (hasSession)
        {
            if (preview || numericValues is not null || controlPartStates is not null ||
                tabSelections is not null || tabHeaderStates is not null || partStates is not null)
                return Result("PREVIEW_SESSION_OVERRIDE_CONFLICT", null,
                    "A live Preview session already contains its runtime values and part states.");
            var stored = await sessions.GetAsync(Grant.DocumentId, previewSessionId!.Value,
                new(Actor, Grant.PreviewScope), ct);
            if (stored.State is not { } snapshot) return Result(stored.Code, null);
            if (snapshot.Version != previewSessionVersion)
                return Result("PREVIEW_SESSION_VERSION_CONFLICT", null, $"The current Preview session version is {snapshot.Version}.");
            var previewState = snapshot.Preview;
            if (revision is long requestedRevision && requestedRevision != previewState.Revision)
                return Result("PREVIEW_SESSION_REVISION_CONFLICT", null, $"The Preview session is pinned to revision {previewState.Revision}.");
            var surfaces = previewState.OverlaySurfaces;
            if (previewSurfaceId == Guid.Empty) previewSurfaceId = null;
            var surface = surfaces.FirstOrDefault(s => s.InstanceId == previewSurfaceId);
            if (surface is null) return Result("PREVIEW_SURFACE_NOT_FOUND", null);
            if (screenId != Guid.Empty && screenId != surface.ScreenId)
                return Result("PREVIEW_SURFACE_NOT_FOUND", null, "The supplied screenId does not match the selected runtime surface.");
            screenId = surface.ScreenId;
            var session = previewState.Session;
            if (surface.ContentSource == "ControlTemplatePart" && previewSurfaceId is Guid popupSurfaceId)
            {
                var popup = previewState.Data.ProjectControlPopup(session, popupSurfaceId, snapshot.PartStates);
                if (popup is null) return Result("PREVIEW_SURFACE_NOT_FOUND", null);
                if (popup.Layout.Diagnostics.Any(d => d.Code == "INVALID_CONTROL_TEMPLATE"))
                    return Result("INVALID_CONTROL_TEMPLATE", new { diagnostics = popup.Layout.Diagnostics });

                var nodeIds = popup.Nodes.Select(node => node.Id).ToHashSet();
                var boxes = new List<LayoutBox>();
                if (popup.Layout.Boxes.FirstOrDefault(box => !nodeIds.Contains(box.ObjectId)) is { } screenBox)
                    boxes.Add(screenBox with { ObjectId = screenId });
                boxes.AddRange(popup.Layout.Boxes.Where(box => nodeIds.Contains(box.ObjectId)));
                if (nodeId is Guid target) boxes = boxes.Where(box => box.ObjectId == target).ToList();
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
                var popupLayoutResponse = new ScreenLayoutResponse(Grant.DocumentId, previewState.Revision, screenId,
                    page, popup.Layout.Diagnostics, offset, limit, boxes.Count, RenderNodes: renderNodes);
                var popupResponse = JsonSerializer.SerializeToNode(popupLayoutResponse, ResponseOptions)!.AsObject();
                popupResponse["theme"] = session.Selection.Theme.ToString();
                popupResponse["previewSessionId"] = JsonValue.Create(snapshot.SessionId);
                popupResponse["previewSessionVersion"] = JsonValue.Create(snapshot.Version);
                popupResponse["previewSurfaceId"] = JsonValue.Create(popupSurfaceId);
                popupResponse["previewSurfaceBounds"] = JsonSerializer.SerializeToNode(surface.Bounds, ResponseOptions);
                popupResponse["overlaySurfaces"] = JsonSerializer.SerializeToNode(surfaces, ResponseOptions);
                popupResponse["overlayInstances"] = JsonSerializer.SerializeToNode(OverlayInstanceSummaries(session), ResponseOptions);
                popupResponse["interactiveScreenIds"] = JsonSerializer.SerializeToNode(session.InteractiveScreenIds, ResponseOptions);
                popupResponse["contentSource"] = JsonValue.Create("ControlTemplatePart");
                popupResponse["ownerNodeId"] = JsonValue.Create(popup.OwnerNodeId);
                popupResponse["popupRole"] = JsonValue.Create(surface.PopupRole);
                popupResponse["dynamicRole"] = JsonValue.Create(surface.DynamicRole);
                popupResponse["dynamicParts"] = JsonSerializer.SerializeToNode(surface.DynamicParts, ResponseOptions);
                popupResponse["secondaryDynamicRole"] = JsonValue.Create(surface.SecondaryDynamicRole);
                popupResponse["secondaryDynamicParts"] = JsonSerializer.SerializeToNode(surface.SecondaryDynamicParts, ResponseOptions);
                return LayoutResult("OK", popupResponse);
            }
            session = session.ForSurface(surface.InstanceId ?? Guid.Empty);
            var sessionVariantId = surface.InstanceId is null ? session.Selection.VariantId : null;
            var sessionTabSelections = session.TabSelections().Where(p => session.IsNodeOnScreen(screenId, p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var sessionNumericValues = session.NumericValues().Where(p => session.IsNodeOnScreen(screenId, p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var sessionToggleValues = session.ToggleValues().Where(p => session.IsNodeOnScreen(screenId, p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var sessionTextValues = session.TextInputValues().Where(p => session.IsNodeOnScreen(screenId, p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var partStatesForSurface = ControlPartStateOverride.ForSurface(snapshot.PartStates, surface.InstanceId ?? Guid.Empty)!.Where(p => session.IsNodeOnScreen(screenId, p.NodeId)).ToArray();
            var layout = previewState.PlaygroundAnchorId is not null
                ? previewState.Data.ReadSessionLayout(session, previewState.Revision, screenId, surface.InstanceId,
                    offset, limit, snapshot.PartStates, nodeId, includeRenderNodes)
                : await queries.ReadScreenLayoutAsync(Grant.DocumentId,
                new(screenId, previewState.Revision, offset, limit,
                    Viewport: new(surface.Bounds.Width, surface.Bounds.Height),
                    VariantId: sessionVariantId, DatasetId: session.Selection.DatasetId, Theme: session.Selection.Theme)
                {
                    SplitRatios = session.SplitRatiosFor(screenId, sessionVariantId),
                    TabSelections = sessionTabSelections,
                    NumericValues = sessionNumericValues,
                    ToggleValues = sessionToggleValues,
                    TextValues = sessionTextValues,
                    SemanticPartStates = partStatesForSurface,
                    PreviewSession = session, NodeId = nodeId, IncludeRenderNodes = includeRenderNodes
                }, Actor, ct);
            if (layout.StateDiagnostic is { } stateDiagnostic) return StateError(stateDiagnostic);
            if (layout.Response is null) return Result(layout.Code, null);
            var runtimeResponse = JsonSerializer.SerializeToNode(layout.Response, ResponseOptions)!.AsObject();
            runtimeResponse["theme"] = session.Selection.Theme.ToString();
            runtimeResponse["previewSessionId"] = JsonValue.Create(snapshot.SessionId);
            runtimeResponse["previewSessionVersion"] = JsonValue.Create(snapshot.Version);
            runtimeResponse["previewSurfaceId"] = previewSurfaceId is Guid id ? JsonValue.Create(id) : null;
            runtimeResponse["previewSurfaceBounds"] = JsonSerializer.SerializeToNode(surface.Bounds, ResponseOptions);
            runtimeResponse["overlaySurfaces"] = JsonSerializer.SerializeToNode(surfaces, ResponseOptions);
            runtimeResponse["overlayInstances"] = JsonSerializer.SerializeToNode(OverlayInstanceSummaries(session), ResponseOptions);
            runtimeResponse["interactiveScreenIds"] = JsonSerializer.SerializeToNode(session.InteractiveScreenIds, ResponseOptions);
            return LayoutResult(layout.Code, runtimeResponse);
        }
        ScreenDimensions? viewport = null;
        if (!designDataPreview && (viewportWidth is not null || preview || numericValues is not null || controlPartStates is not null || tabSelections is not null || tabHeaderStates is not null || partStates is not null))
        {
            var screen = await queries.QueryAsync(Grant.DocumentId, new("screen", screenId, Fields: "dimensions", Revision: revision), Actor, ct);
            if (screen.Response is null) return Result(screen.Code, null);
            revision = screen.Response.Revision;
            viewport = screen.Response.Items.Single().Dimensions;
            if (viewportWidth is double w && viewport is not null) viewport = viewport with { Width = w };
        }
        var r = await queries.ReadScreenLayoutAsync(Grant.DocumentId,
            new(screenId, revision, offset, limit, Viewport: viewport, VariantId: variantId, Theme: Enum.Parse<TokenTheme>(theme))
            {
                NumericValues = numericValues, ControlPartStates = controlPartStates,
                TabSelections = tabSelections, TabHeaderStates = tabHeaderStates, SemanticPartStates = partStates,
                NodeId = nodeId, IncludeRenderNodes = includeRenderNodes, DesignDataPreview = designDataPreview
            }, Actor, ct);
        if (r.StateDiagnostic is { } diagnostic) return StateError(diagnostic);
        if (r.Response is null) return Result(r.Code, null);
        var response = JsonSerializer.SerializeToNode(r.Response, ResponseOptions)!.AsObject();
        response["theme"] = theme;
        return LayoutResult(r.Code, response);
    }
}
