using System.Text.Json.Serialization;
using System.Collections.ObjectModel;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public interface IDocumentStateReader
{
    Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken cancellationToken = default);
}

public sealed class DocumentStateReadResult(string code, DocumentState? state = null)
{
    private readonly Lazy<DocumentReadModel>? model =
        state is null ? null : new(() => new DocumentReadModel(state.Document));

    public string Code { get; } = code;
    public DocumentState? State { get; } = state;
    public DocumentReadModel? Model => model?.Value;
    internal bool IsValidatedImmutableRevision { get; private init; }

    // The reader has validated the document and made the state immutable before sharing it.
    public static DocumentStateReadResult FromValidatedImmutableRevision(DocumentState state)
    {
        state.MarkValidatedImmutable();
        return new("OK", state) { IsValidatedImmutableRevision = true };
    }
}

public sealed record StructureQuery(string Resource, Guid? ObjectId = null, int Offset = 0, int Limit = 50,
    int Depth = 0, string? Fields = null, Guid? ScreenId = null, string? Kind = null, string? SemanticKey = null, string? NamePrefix = null, long? Revision = null, int? MaxDepth = null, bool IncludeResolvedProperties = false, TokenTheme Theme = TokenTheme.Light)
{
    public IReadOnlyList<string>? PropertyNames { get; init; }
    public string? Tag { get; init; }
}
public sealed record StructureItem(Guid Id, string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, NodePropertyValue>? Properties = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<StructureItem>? Children = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ChildCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ChildrenTruncated = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SemanticKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, NodeDataBinding>? DataBindings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NodeRepeater? Repeater = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScreenDimensions? Dimensions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ParentId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? CanContainChildren = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, NodePropertyValue>? ResolvedProperties = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LayoutDiagnostic>? ResolutionDiagnostics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ScreenGuide>? Guides = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TabControlDefinition? TabControl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TabHeaderOccurrence? TabHeader = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? TemplateVisual = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? TabHeaderPanel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ControlTemplateConfiguration? ControlTemplate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NumericPartOccurrence? NumericPart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? NumericTemplateOwner = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ControlVisualState? ButtonState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ButtonUsesNativeState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TogglePartOccurrence? TogglePart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextInputPartOccurrence? TextInputPart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RangePartOccurrence? RangePart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DisclosurePartOccurrence? DisclosurePart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DisclosureVisualPartOccurrence? DisclosureVisualPart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DisclosureControlPartOccurrence? DisclosureOwner = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DesignCollectionInfo? DesignCollection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DesignCollectionOccurrence? DesignOccurrence = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DesignComponentOwnerId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DesignIntent? Intent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HasUserIntent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ComponentInstance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tag = null);
public sealed record DesignCollectionInfo(Guid DatasetId, string DatasetName, Guid TemplateNodeId, int SourceCount, int VisibleCount, int DisplayedCount);
public sealed record DesignCollectionOccurrence(Guid RepeaterId, Guid TemplateNodeId, Guid SourceNodeId, string? ItemKey, Guid OccurrenceId);
public sealed record StructureResponse(Guid DocumentId, long Revision, IReadOnlyList<StructureItem> Items,
    int Offset, int Limit, int Total);
public sealed record StructureQueryResult(string Code, StructureResponse? Response = null);
public sealed record DocumentProfileResponse(Guid DocumentId, long Revision, PortableUiProfileReference Profile,
    IReadOnlyList<NodeKindDefinition> Kinds, IReadOnlyList<string> PreviewActions,
    IReadOnlyList<ControlTemplateContract>? ControlTemplates = null);
public sealed record DocumentProfileQueryResult(string Code, DocumentProfileResponse? Response = null);
public sealed record ScreenLayoutQuery(Guid ScreenId, long? Revision = null, int Offset = 0, int Limit = 100,
    ScreenDimensions? Viewport = null, Guid? VariantId = null, Guid? DatasetId = null, TokenTheme Theme = TokenTheme.Light)
{
    // Revision-pinned editor-only hypothetical geometry, never persisted or used by runtime Preview.
    public IReadOnlyDictionary<Guid, Dictionary<string, double>>? GeometryPreview { get; init; }
    public double? DesignWidth { get; init; }
    public Guid? BreakpointId { get; init; }
    public IReadOnlyDictionary<Guid, double>? SplitRatios { get; init; }
    public IReadOnlyDictionary<Guid, Guid?>? TabSelections { get; init; }
    public IReadOnlyDictionary<Guid, ControlVisualState>? TabHeaderStates { get; init; }
    public IReadOnlyDictionary<Guid, double>? NumericValues { get; init; }
    public IReadOnlyDictionary<Guid, string?>? ToggleValues { get; init; }
    public IReadOnlyDictionary<Guid, string?>? TextValues { get; init; }
    public IReadOnlyDictionary<Guid, ControlVisualState>? ControlPartStates { get; init; }
    public IReadOnlyList<ControlPartStateOverride>? SemanticPartStates { get; init; }
    public PreviewSession? PreviewSession { get; init; }
    public Guid? PreviewSurfaceId { get; init; }
    public Guid? NodeId { get; init; }
    public Guid? AuthoringRootId { get; init; }
    public Guid? AuthoringVariantId { get; init; }
    public bool IncludeRenderNodes { get; init; } = true;
    public bool DesignDataPreview { get; init; }
    public int? DesignSampleIndex { get; init; }
}
public sealed record ScreenLayoutOverride(Guid NodeId, IReadOnlyDictionary<string, NodePropertyValue> Properties);
public sealed record ScreenLayoutResponse(Guid DocumentId, long Revision, Guid ScreenId,
    [property: System.ComponentModel.Description("Screen-local bounds and accumulated clipping rectangles in tree order, beginning with the screen itself.")]
    IReadOnlyList<LayoutBox> Boxes, IReadOnlyList<LayoutDiagnostic> Diagnostics, int Offset, int Limit, int Total,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ScreenLayoutOverride>? Overrides = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<StructureItem>? RenderNodes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>? SlotVisualNodes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ActiveBreakpointId = null);
public sealed record SemanticStateDiagnostic(string Code, Guid NodeId, string? Role, Guid? TabId, string Message);
public sealed record ScreenLayoutQueryResult(string Code, ScreenLayoutResponse? Response = null, SemanticStateDiagnostic? StateDiagnostic = null);

public interface IDocumentStructureQueries
{
    Task<StructureQueryResult> QueryAsync(Guid documentId, StructureQuery query, DocumentActor actor, CancellationToken cancellationToken = default);
    Task<DocumentProfileQueryResult> ReadProfileAsync(Guid documentId, long? revision, DocumentActor actor, CancellationToken cancellationToken = default);
    Task<ScreenLayoutQueryResult> ReadScreenLayoutAsync(Guid documentId, ScreenLayoutQuery query, DocumentActor actor,
        CancellationToken cancellationToken = default);
}

public sealed class DocumentStructureQueries(IDocumentAuthorization authorization, IDocumentStateReader reader, INodeProfile profile) : IDocumentStructureQueries
{
    private readonly ScreenLayoutCache layoutCache = new();

    public async Task<ScreenLayoutQueryResult> ReadScreenLayoutAsync(Guid documentId, ScreenLayoutQuery query, DocumentActor actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken))
            return new("FORBIDDEN");
        if (documentId == Guid.Empty || query.ScreenId == Guid.Empty) return new("INVALID_ID");
        if (query.Revision < 0) return new("INVALID_REVISION");
        if (query.BreakpointId == Guid.Empty ||
            query.DesignWidth is double dw && (!double.IsFinite(dw) || dw <= 0 || dw > 10000) ||
            (query.DesignWidth is not null || query.BreakpointId is not null) &&
                (query.Viewport is not null || query.PreviewSession is not null || query.AuthoringRootId is not null))
            return new("INVALID_QUERY");
        if (query.AuthoringRootId == Guid.Empty || query.AuthoringVariantId == Guid.Empty ||
            query.AuthoringVariantId is not null && query.AuthoringRootId is null ||
            query.AuthoringRootId is not null && (query.Viewport is not null || query.VariantId is not null || query.PreviewSession is not null)) return new("INVALID_QUERY");
        if (query.DesignSampleIndex is < 0 or >= DataBindingEvaluator.MaxRepeaterItems || query.DesignSampleIndex is not null && query.AuthoringRootId is null) return new("INVALID_QUERY");
        if (query.DesignDataPreview && (query.Viewport is not null || query.PreviewSession is not null || query.DatasetId is not null || query.AuthoringRootId is not null || query.NumericValues is not null || query.ToggleValues is not null || query.TextValues is not null || query.SemanticPartStates is not null || query.ControlPartStates is not null))
            return new("INVALID_QUERY");
        if (query.PreviewSurfaceId == Guid.Empty || query.PreviewSurfaceId is not null && query.PreviewSession is null)
            return new("INVALID_QUERY");
        if (query.Offset < 0 || query.Limit is < 1 or > 100 || query.NodeId == Guid.Empty || !Enum.IsDefined(query.Theme) ||
            (query.Viewport is null ? query.DatasetId is not null : !ScreenDimensions.IsValid(query.Viewport)))
            return new("INVALID_QUERY");
        if (query.GeometryPreview is { } geometry && (query.Revision is null || query.Viewport is not null ||
            query.PreviewSession is not null || geometry.Count != 1 || geometry.Any(p => p.Key == Guid.Empty ||
                p.Value is null || p.Value.Count is < 1 or > 7 || p.Value.Any(field =>
                    field.Key is not ("x" or "y" or "width" or "height" or "rightOffset" or "bottomOffset" or "transformScale") ||
                    !double.IsFinite(field.Value) || Math.Abs(field.Value) > 10000000 ||
                    (field.Key is "width" or "height" or "transformScale") && field.Value < 0))))
            return new("INVALID_QUERY");
        if (query.SplitRatios is { } ratios && (ratios.Count > 64 || ratios.Any(pair => pair.Key == Guid.Empty || !double.IsFinite(pair.Value) || pair.Value is < 0 or > 1)))
            return new("INVALID_QUERY");
        if (query.TabSelections is { } tabs && (tabs.Count > 64 || tabs.Any(p => p.Key == Guid.Empty || p.Value == Guid.Empty)) ||
            query.TabHeaderStates is { } states && (states.Count > 128 || states.Any(p => p.Key == Guid.Empty || ((int)p.Value & ~7) != 0)))
            return new("INVALID_QUERY");
        if (query.NumericValues is { } numeric && (numeric.Count > 128 || numeric.Any(p => p.Key == Guid.Empty || !double.IsFinite(p.Value))) ||
            query.ControlPartStates is { } partStates && (partStates.Count > 128 || partStates.Any(p => p.Key == Guid.Empty || ((int)p.Value & ~39) != 0)))
            return new("INVALID_QUERY");
        if (query.ToggleValues is { } toggles && (toggles.Count > 128 || toggles.Any(p => p.Key == Guid.Empty || p.Value is not ("true" or "false" or "indeterminate"))))
            return new("INVALID_QUERY");
        if (!ControlPartStateOverride.ValidList(query.SemanticPartStates)) return new("INVALID_QUERY");
        var read = await reader.ReadAsync(documentId, query.Revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        cancellationToken.ThrowIfCancellationRequested();

        if (query.PreviewSurfaceId is Guid popupSurfaceId)
        {
            var popup = ControlPopupLayoutCalculator.Calculate(state.Document, profile, query.PreviewSession!,
                popupSurfaceId, query.SemanticPartStates);
            if (popup is null || popup.Surface.ScreenId != query.ScreenId)
                return new("PREVIEW_SURFACE_NOT_FOUND");
            var layout = CalculatePopupRows(popup);
            return new("OK", layout.Page(documentId, state.Revision, query));
        }

        // Pointer moves are ephemeral; do not evict accepted-layout cache entries.
        if (query.GeometryPreview is not null)
        {
            var hypothetical = CalculateScreenLayout(state.Document, read.Model!.ScreensById.GetValueOrDefault(query.ScreenId), query, profile);
            return new(hypothetical.Code, hypothetical.Layout?.Page(documentId, state.Revision, query), hypothetical.StateDiagnostic);
        }

        // Disclosure drafts are session-local and deliberately excluded from the public session JSON.
        // Never reuse a cached result across different private drafts.
        if (query.PreviewSession is not null && (query.PreviewSession.HasBehaviorBindings || state.Document.Nodes.Any(node => node.Repeater is not null) || query.PreviewSession.ScrollOffsetsForSurface().Count > 0 || state.Document.Nodes.Any(node => node.Properties.ContainsKey("overflow")) ||
            state.Document.Nodes.Any(node => ControlTemplateContracts.IsDisclosure(node.Kind))))
        {
            var live = CalculateScreenLayout(state.Document, read.Model!.ScreensById.GetValueOrDefault(query.ScreenId), query, profile);
            return new(live.Code, live.Layout?.Page(documentId, state.Revision, query), live.StateDiagnostic);
        }

        var result = await ReadCalculatedLayoutAsync(documentId, read, query, cancellationToken);
        return new(result.Code, result.Layout?.Page(documentId, state.Revision, query), result.StateDiagnostic);
    }

    // The caller must authorize the document and pin an immutable read result first.
    internal Task<ScreenLayoutCalculation> ReadCalculatedLayoutAsync(Guid documentId, DocumentStateReadResult read,
        ScreenLayoutQuery query, CancellationToken cancellationToken)
    {
        var state = read.State!;
        return layoutCache.GetOrCalculate(documentId, state.Revision, query with { PreviewSession = null },
            () => CalculateScreenLayout(state.Document, read.Model!.ScreensById.GetValueOrDefault(query.ScreenId), query, profile),
            id => read.Model!.NodesById.TryGetValue(id, out var owner)
                ? ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == owner.Kind)?.PrimaryVisualRole : null)
            .WaitAsync(cancellationToken);
    }

    internal static CalculatedScreenLayout CalculatePopupRows(ControlPopupLayoutProjection popup)
    {
            var nodeIds = popup.Nodes.Select(node => node.Id).ToHashSet();
            var boxes = new List<LayoutBox>();
            if (popup.Layout.Boxes.FirstOrDefault(box => !nodeIds.Contains(box.ObjectId)) is { } screenBox)
                boxes.Add(screenBox with { ObjectId = popup.Surface.ScreenId });
            boxes.AddRange(popup.Layout.Boxes.Where(box => nodeIds.Contains(box.ObjectId)));

            var byId = popup.Nodes.ToDictionary(node => node.Id);
            var parents = popup.Nodes.SelectMany(parent => parent.ChildIds.Select(child => (child, parent.Id)))
                .ToDictionary(pair => pair.child, pair => pair.Id);
            var renderNodes = boxes.Where(box => byId.ContainsKey(box.ObjectId)).Select(box =>
            {
                var node = byId[box.ObjectId];
                return new StructureItem(node.Id, "node", Kind: node.Kind, Properties: node.Properties,
                    ChildCount: node.ChildIds.Count, Name: node.Name,
                    ParentId: parents.TryGetValue(node.Id, out var parentId) ? parentId : popup.Surface.ScreenId,
                    CanContainChildren: node.ChildIds.Count > 0, TemplateVisual: node.TemplateVisual ? true : null,
                    ControlTemplate: node.ControlTemplate, NumericPart: node.NumericPart,
                    NumericTemplateOwner: node.NumericTemplateOwner ? true : null, ButtonState: node.ButtonState,
                    ButtonUsesNativeState: node.ButtonUsesNativeState, TogglePart: node.TogglePart,
                    TextInputPart: node.TextInputPart, RangePart: node.RangePart,
                    DisclosurePart: node.DisclosurePart, DisclosureVisualPart: node.DisclosureVisualPart,
                    DisclosureOwner: node.DisclosureOwner);
            }).ToArray();

        var renderById = renderNodes.ToDictionary(node => node.Id);
        return new(boxes.Select(box => new ScreenLayoutRow(box, null, renderById.GetValueOrDefault(box.ObjectId))).ToArray(),
            popup.Layout.Diagnostics, true);
    }

    internal static ScreenLayoutCalculation CalculateScreenLayout(DocumentStructure document, ScreenStructure? screen, ScreenLayoutQuery query, INodeProfile profile, Action<Guid, Guid>? visualOccurrence = null)
    {
        if (query.PreviewSession is { } runtimeSession) document = runtimeSession.EffectiveDocument(document);
        var sourceDocument = document;
        var diagnostics = new List<LayoutDiagnostic>();
        var overrides = new Dictionary<Guid, Dictionary<string, NodePropertyValue>>();
        Guid? activeBreakpointId = null;
        // Resolve styles for base and variants; do not mutate the persisted document.
        {
            if (screen is null)
                return new("SCREEN_NOT_FOUND");
            var variant = screen.Variants.FirstOrDefault(item => item.Id == query.VariantId && item.WidthRange is null);
            if (query.VariantId is not null && variant is null) return new("SCREEN_VARIANT_NOT_FOUND");
            var breakpoint = query.Viewport is { } actual ? ResponsiveScreen.Select(screen, actual.Width) :
                screen.Variants.FirstOrDefault(v => v.Id == query.BreakpointId && v.WidthRange is not null);
            if (query.BreakpointId is not null && breakpoint is null) return new("SCREEN_VARIANT_NOT_FOUND");
            activeBreakpointId = breakpoint?.Id;
            if (query.DatasetId is { } dataset && !document.Datasets.Any(item => item.Id == dataset)) return new("DATASET_NOT_FOUND");
            if (PortableUiProfileResolver.Resolve(document.Profile, profile, out var selected) is { } invalid)
                return new(invalid.Code);
            if (query.AuthoringRootId is Guid rootId)
            {
                var definition = document.ComponentDefinitions.FirstOrDefault(d => d.RootNodeId == rootId);
                var isCollectionTemplate = document.Nodes.Any(n => n.Repeater is { } config &&
                    (config.TemplateNodeId == rootId || config.EmptyViewNodeId == rootId || config.GroupHeaderTemplateNodeId == rootId));
                if (definition is null && !isCollectionTemplate || query.AuthoringVariantId is Guid variantId && (definition is null || !definition.Variants.Any(v => v.Id == variantId)))
                    return new("INVALID_QUERY");
                var byId = document.Nodes.ToDictionary(n => n.Id);
                var pending = new Stack<Guid>(screen.ChildIds);
                var visited = new HashSet<Guid>();
                while (pending.TryPop(out var id))
                    if (visited.Add(id) && byId.TryGetValue(id, out var item))
                        foreach (var child in item.ChildIds) pending.Push(child);
                if (!visited.Contains(rootId)) return new("INVALID_QUERY");
                if (definition is not null)
                    foreach (var (id, fields) in ComponentContractEditing.EffectiveProperties(definition, query.AuthoringVariantId))
                    {
                        overrides[id] = fields.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!, StringComparer.Ordinal);
                        var cleared = fields.Where(p => p.Value is null).Select(p => p.Key).ToArray();
                        if (cleared.Length > 0) document = document with { Nodes = document.Nodes.Select(n => n.Id == id
                            ? n with { Properties = n.Properties.RemoveRange(cleared) } : n).ToArray() };
                    }
            }
            document = ScreenLayoutPreview.Project(document, screen, variant, query.DatasetId, selected!, overrides, diagnostics, query.Theme, breakpoint: breakpoint);
            if (query.GeometryPreview is { Count: 1 } geometry)
            {
                var (id, fields) = geometry.Single();
                var byId = document.Nodes.ToDictionary(n => n.Id);
                var pending = new Stack<Guid>(screen.ChildIds);
                var visited = new HashSet<Guid>();
                while (pending.TryPop(out var child))
                    if (visited.Add(child) && byId.TryGetValue(child, out var item))
                        foreach (var nested in item.ChildIds) pending.Push(nested);
                if (!visited.Contains(id) || !byId.TryGetValue(id, out var node))
                    return new("INVALID_QUERY");
                var changes = fields.ToDictionary(p => p.Key, p => (NodePropertyValue)new NodeNumberValue(p.Value), StringComparer.Ordinal);
                document = document with { Nodes = document.Nodes.Select(n => n.Id == id
                    ? n with { Properties = n.Properties.SetItems(changes) } : n).ToArray() };
                if (!overrides.TryGetValue(id, out var effective)) overrides[id] = effective = new(StringComparer.Ordinal);
                foreach (var field in changes) effective[field.Key] = field.Value;
            }
        }
        IReadOnlyDictionary<Guid, NodeStructure>? renderNodes = null;
        Dictionary<Guid, Guid>? renderParents = null;
        var needsControlProjection = true;
        var designCollections = new Dictionary<Guid, DesignCollectionInfo>();
        var designAddresses = new Dictionary<Guid, (Guid Source, Guid? Owner, string? Key)>();
        var designSampleTemplate = query.DesignSampleIndex is not null && document.Nodes.Any(n => n.Repeater?.TemplateNodeId == query.AuthoringRootId) ? query.AuthoringRootId : null;
        var designProjection = query.DesignDataPreview || designSampleTemplate is not null;
        var designComponentProjection = query.Viewport is null && query.PreviewSession is null && document.ComponentInstances.Count > 0;
        var designSources = designProjection ? document.Nodes.ToDictionary(n => n.Id) : null;
        const int designLimit = 20;
        if (designProjection || designComponentProjection || query.Viewport is not null || document.Nodes.Any(n => n.TabControl is not null || n.Kind == "NumericInput" || n.Kind == "Button" || n.Kind == "TextInput" || ControlTemplateContracts.IsToggle(n.Kind) || ControlTemplateContracts.IsRange(n.Kind) || ControlTemplateContracts.IsDisclosure(n.Kind)) || query.SemanticPartStates is { Count: > 0 })
        {
            var semantic = query.PreviewSession is null ? query.SemanticPartStates : query.SemanticPartStates?.Where(s => s.PartKey is null).ToArray();
            Dictionary<(Guid ControlId, Guid SourceTabId), Guid>? aliases = semantic is { Count: > 0 } ? new() : null;
            DocumentStructure projected;
            try
            {
                projected = PreviewTreeProjection.Expand(document, query.ScreenId, profile, query.DatasetId, query.Theme, diagnostics,
                new PreviewProjectionOptions {
            TabSelections = query.TabSelections,
            TabHeaderStates = query.TabHeaderStates,
            ExpandComponents = query.Viewport is not null,
            NumericValues = query.NumericValues,
            ControlPartStates = query.ControlPartStates,
            SemanticPartStates = semantic,
            TabAliases = aliases,
            ToggleValues = query.ToggleValues,
            TextValues = query.TextValues,
            DisclosureStates = query.PreviewSession?.DisclosureStates,
            DisclosureValues = query.PreviewSession?.Values,
            PreviewToday = query.PreviewSession?.PreviewToday,
            ApplyBehavior = query.PreviewSession is { HasBehaviorBindings: true } behaviorSession
                    ? (node, id, origin) => behaviorSession.ApplyBehaviorProperties(node, id, profile, origin) : null,
            CollectionView = query.PreviewSession is { } collectionSession ? (id, view) => collectionSession.ResolveCollectionView(collectionSession.RuntimeSurfaceId ?? Guid.Empty, id, view) : null,
            CollectionVariable = query.PreviewSession is { } variableSession ? id => variableSession.VariableValues[id] : null,
            GroupExpanded = query.PreviewSession is { } groupSession ? (id, key) => groupSession.IsGroupExpanded(groupSession.RuntimeSurfaceId ?? Guid.Empty, id, key) : null,
            VisualOccurrence = visualOccurrence,
            EvaluateParameter = query.PreviewSession is { } parameterSession ? parameterSession.EvaluateComponentParameter : null,
            DesignCollectionLimit = query.DesignDataPreview ? designLimit : null,
            DesignSampleTemplate = designSampleTemplate,
            DesignSampleIndex = query.DesignSampleIndex ?? 0,
            ExpandDesignComponents = designComponentProjection,
            RuntimeAddress = !designProjection ? null : (id, sourceId, scope, owner, key, componentSource, componentOccurrence) => designAddresses[id] = (sourceId, owner, key),
            RuntimeCollection = !designProjection ? null : (id, info) =>
                 {
                     var config = designSources![info.SourceNodeId].Repeater!;
                     designCollections[id] = new(config.DatasetId, document.Datasets.FirstOrDefault(d => d.Id == config.DatasetId)?.Name ?? "Dataset unavailable",
                         config.TemplateNodeId, info.SourceCount, info.VisibleCount, Math.Min(info.VisibleCount, designLimit));
                 }
        });
            }
            catch (BehaviorEvaluationException error)
            {
                return new(error.Code, StateDiagnostic: new(error.Code, error.NodeId ?? Guid.Empty, error.Property, null, error.Message));
            }
            if (semantic is { Count: > 0 })
            {
                if (diagnostics.Any(d => d.Code == "PREVIEW_EXPANSION_LIMIT")) return new("PREVIEW_EXPANSION_LIMIT");
                // Confirmed transient states can address functional parts in an open popup.
                // Validate them in the complete runtime occurrence, not the base-only layout tree.
                var projection = query.PreviewSession is { } confirmedSession
                    ? PreviewRuntimeProjection.Create(sourceDocument, profile, confirmedSession, semantic, scopedViewportWidth: query.Viewport?.Width)
                    : PreviewRuntimeProjection.FromProjected(projected, query.ScreenId, tabAliases: aliases);
                var canonical = new Dictionary<(Guid, string?, Guid?, string?), ControlPartStateOverride>();
                foreach (var address in semantic)
                {
                    try
                    {
                        var resolved = projection.ResolveState(address, requireAvailability: false);
                        canonical[(resolved.NodeId, resolved.Role, resolved.TabId, resolved.PartKey)] = resolved;
                    }
                    catch (PreviewInteractionException error)
                    {
                        return new(error.Code, StateDiagnostic: new(error.Code, address.NodeId, address.Role, address.TabId, error.Message));
                    }
                }
                foreach (var address in canonical.Values)
                {
                    try { projection.ResolveState(address); }
                    catch (PreviewInteractionException error)
                    {
                        return new(error.Code, StateDiagnostic: new(error.Code, address.NodeId, address.Role, address.TabId, error.Message));
                    }
                }
            }
            if (designProjection && diagnostics.Any(d => d.Code == "PREVIEW_EXPANSION_LIMIT"))
            {
                designCollections.Clear();
                designAddresses.Clear();
            }
            if (!ReferenceEquals(projected, document))
            {
                document = projected;
                renderNodes = projected.Nodes.ToDictionary(n => n.Id);
                renderParents = projected.Screens.SelectMany(s => s.ChildIds.Select(id => (Child: id, Parent: s.Id)))
                    .Concat(projected.Nodes.SelectMany(n => n.ChildIds.Select(id => (Child: id, Parent: n.Id))))
                    .ToDictionary(pair => pair.Child, pair => pair.Parent);
                needsControlProjection = false;
                // Preserve the public override contract for surviving nodes, but use the
                // projected values rather than overwriting them with pre-projection values.
                foreach (var id in overrides.Keys.ToArray())
                {
                    if (!renderNodes.TryGetValue(id, out var node))
                    {
                        overrides.Remove(id);
                        continue;
                    }
                    var effective = overrides[id].Keys.Where(node.Properties.ContainsKey)
                        .ToDictionary(key => key, key => node.Properties[key], StringComparer.Ordinal);
                    if (effective.Count == 0) overrides.Remove(id);
                    else overrides[id] = effective;
                }
            }
            else if (query.Viewport is not null)
            {
                // A live overlay can point at an ordinary screen with no components.
                // Return its render nodes even when expansion itself is a no-op.
                renderNodes = projected.Nodes.ToDictionary(n => n.Id);
                renderParents = projected.Screens.SelectMany(s => s.ChildIds.Select(id => (Child: id, Parent: s.Id)))
                    .Concat(projected.Nodes.SelectMany(n => n.ChildIds.Select(id => (Child: id, Parent: n.Id))))
                    .ToDictionary(pair => pair.Child, pair => pair.Parent);
            }
        }
        // Apply occurrence-local, transient values after variant, data and component expansion.
        if (query.SplitRatios is { Count: > 0 } splitRatios)
        {
            var byId = document.Nodes.ToDictionary(n => n.Id);
            var pending = new Stack<Guid>(document.Screens.Single(s => s.Id == query.ScreenId).ChildIds);
            var reachable = new HashSet<Guid>();
            while (pending.TryPop(out var pendingId))
                if (reachable.Add(pendingId) && byId.TryGetValue(pendingId, out var pendingNode))
                    foreach (var child in pendingNode.ChildIds) pending.Push(child);
            foreach (var id in splitRatios.Keys)
                if (!reachable.Contains(id) && query.TabSelections is { Count: > 0 }) continue;
                else if (!reachable.Contains(id) || !byId.TryGetValue(id, out var node) ||
                    node.Kind != "Frame" || node.Properties.GetValueOrDefault("layout") is not NodeEnumValue { Value: "Split" })
                    return new("INVALID_QUERY");
            document = document with
            {
                Nodes = document.Nodes.Select(node => splitRatios.TryGetValue(node.Id, out var ratio)
                    ? node with { Properties = node.Properties.SetItem("splitRatio", new NodeNumberValue(ratio)) } : node).ToArray()
            };
            foreach (var (id, ratio) in splitRatios)
            {
                if (!reachable.Contains(id)) continue;
                if (!overrides.TryGetValue(id, out var values)) overrides[id] = values = new(StringComparer.Ordinal);
                values["splitRatio"] = new NodeNumberValue(ratio);
            }
            if (renderNodes is not null) renderNodes = document.Nodes.ToDictionary(n => n.Id);
        }
        var layoutViewport = query.Viewport ?? (query.DesignWidth is double designWidth && screen is not null
            ? new ScreenDimensions(designWidth, screen.Dimensions.Height) : null);
        var layout = DocumentScreenLayout.Calculate(document, query.ScreenId, profile, layoutViewport, query.Theme, projectControls: needsControlProjection,
            collapseBehaviorHidden: query.Viewport is not null || query.PreviewSession is not null);
        if (layout.Diagnostics is [{ Code: "SCREEN_NOT_FOUND" }]) return new("SCREEN_NOT_FOUND");
        var runtimeBoxes = query.PreviewSession is { } session ? PreviewScrollGeometry.Project(layout.Boxes, document.Nodes, query.ScreenId, profile, session.ScrollOffsetsForSurface()) : layout.Boxes;
        DesignCollectionOccurrence? DesignOccurrence(Guid id)
        {
            if (!designProjection || designSources!.ContainsKey(id) || renderParents is null) return null;
            var current = id;
            while (renderParents.TryGetValue(current, out var parent))
            {
                if (designCollections.TryGetValue(parent, out var collection))
                {
                    var address = designAddresses.GetValueOrDefault(id, designAddresses.GetValueOrDefault(current));
                    return new(parent, collection.TemplateNodeId, address.Source == Guid.Empty ? collection.TemplateNodeId : address.Source,
                        address.Key ?? designAddresses.GetValueOrDefault(current).Key, id);
                }
                current = parent;
            }
            return null;
        }
        var authoredNodes = designComponentProjection ? sourceDocument.Nodes.ToDictionary(n => n.Id) : null;
        var authoredInstances = designComponentProjection ? sourceDocument.ComponentInstances.Select(i => i.NodeId).ToHashSet() : null;
        // The instance root keeps its authored identity. Only generated private
        // descendants route selection to it; actual authored slot content keeps
        // its own identity, even when projected inside a virtual container.
        Guid? DesignComponentOwner(Guid id)
        {
            if (authoredInstances is null || authoredNodes is null || renderParents is null) return null;
            if (authoredInstances.Contains(id)) return id;
            if (authoredNodes.ContainsKey(id)) return null;
            var current = id;
            while (renderParents.TryGetValue(current, out var parent))
            {
                if (authoredInstances.Contains(parent)) return parent;
                if (authoredNodes.ContainsKey(parent)) return null;
                current = parent;
            }
            return null;
        }
        var rows = runtimeBoxes.Select(box =>
        {
            var nodeId = box.ObjectId;
            var effective = overrides.TryGetValue(nodeId, out var properties)
                ? new ScreenLayoutOverride(nodeId, new ReadOnlyDictionary<string, NodePropertyValue>(properties))
                : null;
            StructureItem? renderNode = null;
            if (renderNodes?.TryGetValue(nodeId, out var node) == true)
            {
                var tab = node.TabControl;
                var componentOwner = DesignComponentOwner(node.Id);
                var privateVisual = componentOwner is Guid ownerId && ownerId != node.Id;
                renderNode = new(node.Id, "node", Kind: node.Kind, Properties: node.Properties,
                    ChildCount: node.ChildIds.Count, Name: componentOwner == node.Id ? authoredNodes!.GetValueOrDefault(node.Id)?.Name ?? node.Name : node.Name, ParentId: renderParents![node.Id],
                    CanContainChildren: profile.CanContainChildren(node.Kind),
                    TabControl: tab is null ? null : tab with { Tabs = Array.AsReadOnly(tab.Tabs.ToArray()) }, TabHeader: node.TabHeader,
                    TemplateVisual: node.TemplateVisual ? true : null, TabHeaderPanel: node.TabHeaderPanel ? true : null,
                    ControlTemplate: node.ControlTemplate, NumericPart: node.NumericPart,
                    NumericTemplateOwner: node.NumericTemplateOwner ? true : null, ButtonState: node.ButtonState, ButtonUsesNativeState: node.ButtonUsesNativeState, TogglePart: node.TogglePart, TextInputPart: node.TextInputPart,
                    RangePart: node.RangePart ?? (node.RangeOwner is { Kind: "ProgressBar" } progress ? progress : null),
                    DisclosurePart: node.DisclosurePart, DisclosureVisualPart: node.DisclosureVisualPart,
                    DisclosureOwner: node.DisclosureOwner,
                    DesignCollection: privateVisual ? null : designCollections.GetValueOrDefault(nodeId),
                    DesignOccurrence: privateVisual ? null : DesignOccurrence(nodeId), DesignComponentOwnerId: componentOwner);
            }
            return new ScreenLayoutRow(box with
            {
                GridColumnBounds = Freeze(box.GridColumnBounds),
                GridRowBounds = Freeze(box.GridRowBounds),
                GridColumnFillResize = Freeze(box.GridColumnFillResize),
                GridRowFillResize = Freeze(box.GridRowFillResize)
            }, effective, renderNode);
        }).ToArray();
        return new("OK", new(rows, Array.AsReadOnly(layout.Diagnostics.Concat(diagnostics).ToArray()), renderNodes is not null, activeBreakpointId));
    }

    private static IReadOnlyList<T>? Freeze<T>(IReadOnlyList<T>? values) =>
        values is null ? null : Array.AsReadOnly(values.ToArray());

    public async Task<DocumentProfileQueryResult> ReadProfileAsync(Guid documentId, long? revision, DocumentActor actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken))
            return new("FORBIDDEN");
        if (documentId == Guid.Empty) return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        var read = await reader.ReadAsync(documentId, revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        if (PortableUiProfileResolver.Resolve(state.Document.Profile, profile, out var selected) is { } invalid)
            return new(invalid.Code);
        return new("OK", new(documentId, state.Revision, selected!.Identity, selected.Kinds, selected.PreviewActions,
            ControlTemplateContracts.All.Where(c => selected.IsKnownKind(c.ControlKind)).ToArray()));
    }

    public async Task<StructureQueryResult> QueryAsync(Guid documentId, StructureQuery query, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || query.ObjectId == Guid.Empty || query.ScreenId == Guid.Empty) return new("INVALID_ID");
        if (query.Tag is not null && query.SemanticKey is not null && query.Tag != query.SemanticKey) return new("INVALID_QUERY");
        var tagFilter = query.Tag ?? query.SemanticKey;
        var fields = query.Fields is null ? new HashSet<string>(["kind", "properties", "childCount", "name", "tag", "semanticKey", "dataBindings", "repeater", "dimensions", "tabControl", "controlTemplate"], StringComparer.Ordinal) : query.Fields.Split(',').ToHashSet(StringComparer.Ordinal);
        if (!Enum.IsDefined(query.Theme) || query.Offset < 0 || query.Limit is < 1 or > 100 || query.Depth is < 0 or > 2 || query.MaxDepth is < 1 or > 100 || fields.Any(f => f is not ("kind" or "properties" or "childCount" or "name" or "tag" or "semanticKey" or "dataBindings" or "repeater" or "dimensions" or "parentId" or "canContainChildren" or "guides" or "tabControl" or "controlTemplate" or "intent" or "hasUserIntent" or "componentInstance")) || query.Kind?.Length > 256 || tagFilter?.Length > 256 || query.NamePrefix?.Length > 256)
            return new("INVALID_QUERY");
        if (query.ScreenId is not null && query.Resource is not ("nodes" or "intents") || (query.Kind is not null || tagFilter is not null || query.NamePrefix is not null) && query.Resource is not ("nodes" or "children")) return new("INVALID_QUERY");
        if (query.PropertyNames is { } names && (names.Count is < 1 or > 128 ||
            names.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 256))) return new("INVALID_QUERY");
        if (query.Revision < 0) return new("INVALID_REVISION");
        var read = await reader.ReadAsync(documentId, query.Revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        var doc = state.Document;
        if (PortableUiProfileResolver.Resolve(doc.Profile, profile, out var selected) is { } invalid)
            return new(invalid.Code);
        var model = read.Model!;
        var nodes = model.NodesById;
        var screens = model.ScreensById;
        var pages = model.PagesById;
        if (query.ScreenId is { } screen && !screens.ContainsKey(screen)) return new("SCREEN_NOT_FOUND");
        bool Matches(NodeStructure n) => (query.Kind is null || n.Kind == query.Kind) &&
            (tagFilter is null || n.SemanticKey == tagFilter) &&
            (query.NamePrefix is null || n.Name.StartsWith(query.NamePrefix, StringComparison.Ordinal));
        IEnumerable<(Guid Id, string Type)> items;
        switch (query.Resource)
        {
            case "document": items = [(doc.Id, "document")]; break;
            case "pages": items = doc.Pages.Select(p => (p.Id, "page")); break;
            case "page": if (query.ObjectId is not { } pageId || !pages.ContainsKey(pageId)) return new("PAGE_NOT_FOUND"); items = [(pageId, "page")]; break;
            case "page-screens":
                if (query.ObjectId is not { } parentPageId || !pages.TryGetValue(parentPageId, out var page)) return new("PAGE_NOT_FOUND");
                items = page.ScreenIds.Select(id => (id, "screen")); break;
            case "screens": items = doc.Screens.Select(s => (s.Id, "screen")); break;
            case "screen": if (!screens.ContainsKey(query.ObjectId!.Value)) return new("SCREEN_NOT_FOUND"); items = [(query.ObjectId.Value, "screen")]; break;
            case "intents":
                // Only authored, annotated owners; no projected copies or empty rows.
                if (query.ScreenId is { } intentScreen)
                    items = (screens[intentScreen].Intent is null ? Enumerable.Empty<(Guid, string)>() : new[] { (intentScreen, "screen") })
                        .Concat(model.NodesByScreenId[intentScreen].Where(row => row.Node.Intent is not null).Select(row => (row.Node.Id, "node")));
                else
                    items = (doc.Intent is null ? Enumerable.Empty<(Guid, string)>() : new[] { (doc.Id, "document") })
                        .Concat(doc.Screens.Where(s => s.Intent is not null).Select(s => (s.Id, "screen")))
                        .Concat(doc.Nodes.Where(n => n.Intent is not null).Select(n => (n.Id, "node")));
                break;
            case "nodes":
                IEnumerable<NodeStructure> candidates;
                if (query.ScreenId is { } sid)
                {
                    var screenRows = model.NodesByScreenId[sid];
                    if (query.ObjectId is Guid rootId)
                    {
                        var root = screenRows.FirstOrDefault(row => row.Node.Id == rootId);
                        if (root.Node is null) return new("NODE_NOT_FOUND");
                        candidates = screenRows.SkipWhile(row => row.Node.Id != rootId)
                            .TakeWhile(row => row.Node.Id == rootId || row.Depth > root.Depth)
                            .Where(row => query.MaxDepth is null || row.Depth - root.Depth <= query.MaxDepth)
                            .Select(row => row.Node);
                    }
                    else candidates = screenRows.Where(row => query.MaxDepth is null || row.Depth <= query.MaxDepth).Select(row => row.Node);
                }
                else candidates = doc.Nodes;
                items = candidates.Where(Matches).Select(n => (n.Id, "node"));
                break;
            case "node": if (!nodes.ContainsKey(query.ObjectId!.Value)) return new("NODE_NOT_FOUND"); items = [(query.ObjectId.Value, "node")]; break;
            case "children":
                if (screens.TryGetValue(query.ObjectId!.Value, out var s)) items = s.ChildIds.Select(id => (id, "node"));
                else if (nodes.TryGetValue(query.ObjectId.Value, out var n)) items = n.ChildIds.Select(id => (id, "node"));
                else return new("PARENT_NOT_FOUND");
                items = items.Where(x => Matches(nodes[x.Id])); break;
            default: return new("INVALID_QUERY");
        }
        var resultPage = new List<(Guid Id, string Type)>(query.Limit);
        var total = 0;
        foreach (var item in items)
            if (total++ >= query.Offset && resultPage.Count < query.Limit)
                resultPage.Add(item);
        // Expansion is bounded independently of tree width; use children pagination for larger trees.
        var budget = 100 - resultPage.Count;
        var includeParent = fields.Contains("parentId");
        var resolver = query.IncludeResolvedProperties ? new DesignStyleResolver(doc, selected!) : null;
        IReadOnlyDictionary<string, NodePropertyValue>? FilterProperties(IReadOnlyDictionary<string, NodePropertyValue>? values) =>
            query.PropertyNames is null || values is null ? values : values.Where(pair => query.PropertyNames.Contains(pair.Key, StringComparer.Ordinal)).ToDictionary();
        StructureItem Project((Guid Id, string Type) item, int depth)
        {

            IReadOnlyList<Guid> ids = item.Type switch { "document" => model.PageIds, "page" => pages[item.Id].ScreenIds, "screen" => screens[item.Id].ChildIds, _ => nodes[item.Id].ChildIds };
            var childType = item.Type switch { "document" => "page", "page" => "screen", _ => "node" };
            IReadOnlyList<StructureItem>? children = null;
            if (depth > 0)
            {
                var expanded = new List<StructureItem>();
                foreach (var id in ids)
                {
                    if (budget == 0) break;
                    budget--;
                    expanded.Add(Project((id, childType), depth - 1));
                }
                children = expanded;
            }
            var node = item.Type == "node" ? nodes[item.Id] : null;
            Dictionary<string, NodePropertyValue>? resolved = null;
            IReadOnlyList<LayoutDiagnostic>? resolutionDiagnostics = null;
            if (node is not null && resolver is not null)
            {
                resolved = new(StringComparer.Ordinal);
                foreach (var (name, definition) in selected!.Kinds.Single(k => k.Kind == node.Kind).Properties)
                    if (definition.DefaultValue is { } value) resolved[name] = value;
                try
                {
                    foreach (var (name, value) in resolver.EffectiveNode(node, query.Theme))
                        resolved[name] = value;
                }
                catch (DesignStyleException error)
                {
                    resolved = null;
                    resolutionDiagnostics = [new(error.Code, node.Id, error.Field, error.Message)];
                }
                var bindingDiagnostics = new List<LayoutDiagnostic>();
                foreach (var (property, binding) in node.DataBindings)
                {
                    var evaluated = NodeDataBindingEvaluator.Evaluate(doc, node, property, binding, selected!);
                    if (evaluated.Diagnostic is null && resolved is not null)
                    {
                        if (evaluated.Value is { } value) resolved[property] = value;
                        else resolved.Remove(property);
                    }
                    if (evaluated.Diagnostic is { } error) bindingDiagnostics.Add(new(error.Code, node.Id, property, error.Message));
                }
                if (bindingDiagnostics.Count != 0)
                    resolutionDiagnostics = [.. resolutionDiagnostics ?? [], .. bindingDiagnostics];
            }
            return new(item.Id, item.Type, fields.Contains("kind") ? node?.Kind : null, fields.Contains("properties") ? FilterProperties(node?.Properties) : null, children, fields.Contains("childCount") ? ids.Count : null, children is not null && children.Count < ids.Count ? true : null, fields.Contains("name") ? (item.Type == "document" ? doc.Name : item.Type == "page" ? pages[item.Id].Name : item.Type == "screen" ? screens[item.Id].Name : node?.Name) : null, fields.Contains("semanticKey") ? node?.SemanticKey : null, fields.Contains("dataBindings") ? node?.DataBindings : null, fields.Contains("repeater") ? node?.Repeater : null, fields.Contains("dimensions") && item.Type == "screen" ? screens[item.Id].Dimensions : null,
                node is not null && includeParent && model.ParentByNodeId.TryGetValue(node.Id, out var parent) ? parent : null,
                node is not null && fields.Contains("canContainChildren") ? selected!.CanContainChildren(node.Kind) : null, FilterProperties(resolved), resolutionDiagnostics,
                fields.Contains("guides") && item.Type == "screen" ? screens[item.Id].Guides : null,
                TabControl: fields.Contains("tabControl") ? node?.TabControl : null,
                ControlTemplate: fields.Contains("controlTemplate") ? node?.ControlTemplate : null,
                Intent: fields.Contains("intent") || query.Resource == "intents" ? item.Type switch
                {
                    "document" => doc.Intent, "screen" => screens[item.Id].Intent, "node" => node?.Intent, _ => null
                } : null,
                HasUserIntent: fields.Contains("hasUserIntent") && node?.Intent?.UserIntent is not null ? true : null,
                ComponentInstance: fields.Contains("componentInstance") && node is not null && doc.ComponentInstances.Any(i => i.NodeId == node.Id) ? true : null,
                Tag: fields.Contains("tag") ? node?.SemanticKey : null);
        }
        return new("OK", new(documentId, state.Revision, resultPage.Select(x => Project(x, query.Depth)).ToArray(), query.Offset, query.Limit, total));
    }
}


