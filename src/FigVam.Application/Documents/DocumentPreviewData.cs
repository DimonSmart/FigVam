using System.Text;
using System.Text.Json;
using FigVam.Application.Connectors;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public enum PreviewDataStatus { Ready, Loading, Error, Empty }
public enum PreviewDataSource { Fixture, Remote }
public sealed record PreviewDatasetState(Guid DatasetId, PreviewDataStatus Status, PreviewDataSource Source,
    RemoteJsonStatus? RemoteError = null);
public sealed record PreviewDataResult(string Code, PreviewDatasetState? State = null);
public sealed record PreviewBindingResult(string Code, NodeDataResult? Evaluation = null);
public sealed record PreviewRepeaterResult(string Code, NodeRepeaterResult? Evaluation = null);
public sealed record PreviewBindingValue(Guid NodeId, string Name, string Property, NodePropertyValue Value);
public sealed record PreviewBehaviorInspection(long Version, Guid SurfaceId, IReadOnlyList<PreviewBindingValue> Items,
    int Total, int Offset, int Limit, IReadOnlyList<PreviewBehaviorActionTrace> LastActions)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? EffectiveNode { get; init; }
}


public sealed record PreviewCollectionSummary(Guid RepeaterId, Guid SourceNodeId, string Name, bool Keyed,
    CollectionSelectionMode SelectionMode, int SourceCount, int FilteredCount, int VisibleCount,
    int PageIndex, int? PageSize, int SelectedCount, DataDiagnostic? Diagnostic)
{
    public int GroupCount { get; init; }
    public int PageCount { get; init; }
}
public sealed record PreviewCollectionGroup(string Key, string Label, int Index, int ItemCount, int PageItemCount, int VisibleItemCount, int SelectedCount, bool IsExpanded, bool IsContinuation);
public sealed record PreviewCollectionRecord(string Key, bool Selected)
{
    public JsonElement? Fields { get; init; }
    public string? GroupKey { get; init; }
}
public sealed record PreviewCollectionControl(Guid NodeId, Guid OccurrenceId, string Name, string? Value, bool Expanded);
public sealed record PreviewCollectionInspection(long Version, Guid SurfaceId, IReadOnlyList<PreviewCollectionSummary> Collections,
    PreviewCollectionSummary? Collection, CollectionView? View, IReadOnlyList<PreviewCollectionRecord> Records,
    IReadOnlyList<PreviewCollectionControl> Controls, IReadOnlyDictionary<Guid, PrototypeValue> ItemVariables,
    int Total, int Offset, int Limit)
{
    public IReadOnlyList<PreviewCollectionGroup> Groups { get; init; } = [];
    public PreviewCollectionGroup? Group { get; init; }
}

public sealed record PreviewInspectorAddress(Guid OccurrenceId, string? Role = null, Guid? TabId = null, string? PartKey = null);

public sealed record ControlPopupLayoutProjection(Guid SurfaceId, Guid OwnerNodeId, Guid ContentRootNodeId,
    OverlaySurfaceLayout Surface, LayoutResult Layout, IReadOnlyList<NodeStructure> Nodes);

// A server-side, ephemeral capability. Payloads never enter Preview history or document state.
public sealed class DocumentPreviewData
{
    private sealed record Entry(PreviewDatasetState State, JsonElement? Remote = null, int Bytes = 0);
    private readonly DocumentStructure document;
    private readonly IDocumentAuthorization authorization;
    private readonly INodeProfile profile;
    private readonly IRemoteJsonReader reader;
    private readonly IReadOnlyDictionary<Guid, Guid>? playgroundSources;
    private readonly Guid? playgroundScreenId;
    private readonly Guid? playgroundAnchorId;
    private readonly ComponentPlaygroundStart? playgroundConfiguration;
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries = [];

    internal int DocumentBytes { get; }

    internal DocumentPreviewData(DocumentStructure document, IDocumentAuthorization authorization, INodeProfile profile, IRemoteJsonReader reader,
        IReadOnlyDictionary<Guid, Guid>? playgroundSources = null, Guid? playgroundScreenId = null,
        Guid? playgroundAnchorId = null, ComponentPlaygroundStart? playgroundConfiguration = null)
    {
        // Detach mutable collection implementations supplied by a state reader.
        var serialized = JsonSerializer.Serialize(document);
        DocumentBytes = Encoding.UTF8.GetByteCount(serialized);
        this.document = JsonSerializer.Deserialize<DocumentStructure>(serialized)!;
        this.authorization = authorization;
        this.profile = profile;
        this.reader = reader;
        this.playgroundSources = playgroundSources is null ? null : new Dictionary<Guid, Guid>(playgroundSources);
        this.playgroundScreenId = playgroundScreenId;
        this.playgroundAnchorId = playgroundAnchorId;
        this.playgroundConfiguration = playgroundConfiguration?.Snapshot();
    }

    internal INodeProfile Profile => profile;

    public IReadOnlyDictionary<string, object?>? InspectEffectiveNode(PreviewSession session, Guid surfaceId, Guid occurrenceId,
        IReadOnlyList<ControlPartStateOverride>? partStates = null, string? role = null, Guid? tabId = null, string? partKey = null)
    {
        if (!session.IsKnownSurface(surfaceId)) return null;
        return InspectEffectiveNodes(session, surfaceId, new HashSet<Guid> { occurrenceId }, partStates,
            role, tabId, partKey).SingleOrDefault();
    }

    public IReadOnlyList<Dictionary<string, object?>> InspectEffectiveNodes(PreviewSession session, Guid surfaceId,
        IReadOnlySet<Guid> occurrenceIds, IReadOnlyList<ControlPartStateOverride>? partStates = null,
        string? role = null, Guid? tabId = null, string? partKey = null,
        IReadOnlyList<PreviewInspectorAddress>? selectedTargets = null)
    {
        if (!session.IsKnownSurface(surfaceId)) return [];
        var targets = selectedTargets?.ToDictionary(target => target.OccurrenceId)
            ?? new Dictionary<Guid, PreviewInspectorAddress>();
        if (role is not null || tabId is not null || partKey is not null)
        {
            if (role is null || occurrenceIds.Count != 1 || targets.Count != 0)
                throw new PreviewInteractionException("INVALID_QUERY", "A selected runtime role requires one occurrence.");
            var id = occurrenceIds.Single();
            targets.Add(id, new(id, role, tabId, partKey));
        }
        var items = PreviewRuntimeProjection.InspectEffectiveNodes(document, profile, session, surfaceId,
            occurrenceIds, partStates, includeLayoutProperties: playgroundSources is not null,
            playgroundConfiguration: playgroundConfiguration, playgroundAnchorId: playgroundAnchorId,
            selectedTargets: targets);
        if (playgroundSources is not null)
            foreach (var item in items)
            {
                Guid MapSource(Guid id)
                {
                    var source = playgroundSources.FirstOrDefault(pair => pair.Value == id).Key;
                    return source == Guid.Empty ? id : source;
                }
                if (item.GetValueOrDefault("nodeId") is Guid source)
                    foreach (var pair in playgroundSources)
                        if (pair.Value == source) { item["nodeId"] = pair.Key; break; }
                if (item.GetValueOrDefault("visualNodeId") is Guid visualSource)
                    item["visualNodeId"] = MapSource(visualSource);
                if (item.GetValueOrDefault("selectedRuntimePart") is IDictionary<string, object?> selectedPart &&
                    selectedPart.TryGetValue("visualNodeId", out var rawSelectedVisual) && rawSelectedVisual is Guid selectedVisual)
                    selectedPart["visualNodeId"] = MapSource(selectedVisual);
                if (item.GetValueOrDefault("runtimeAddress") is IDictionary<string, object?> address)
                {
                    if (address.TryGetValue("sourceNodeId", out var rawAddressSource) && rawAddressSource is Guid addressSource)
                        address["sourceNodeId"] = MapSource(addressSource);
                    if (address.TryGetValue("ownerSourceNodeId", out var rawOwnerSource) && rawOwnerSource is Guid ownerSource)
                        address["ownerSourceNodeId"] = MapSource(ownerSource);
                    if (address.TryGetValue("visualNodeId", out var rawVisualSource) && rawVisualSource is Guid visualNodeId)
                        address["visualNodeId"] = MapSource(visualNodeId);
                    if (address.TryGetValue("controlId", out var rawControl) && rawControl is Guid controlId)
                        address["controlId"] = MapSource(controlId);
                    if (address.TryGetValue("sourceComponentInstanceId", out var rawSourceComponentInstance) && rawSourceComponentInstance is Guid sourceComponentInstance)
                        address["sourceComponentInstanceId"] = MapSource(sourceComponentInstance);
                    if (address.TryGetValue("collectionAddress", out var rawCollection) && rawCollection is IDictionary<string, object?> collection &&
                        collection.TryGetValue("nodeId", out var rawCollectionNode) && rawCollectionNode is Guid collectionNode)
                        collection["nodeId"] = MapSource(collectionNode);
                }
                if (item.GetValueOrDefault("propertyProvenance") is IDictionary<string, object?> provenance)
                    foreach (var entry in provenance.Values.OfType<IDictionary<string, object?>>())
                        if (entry.TryGetValue("sources", out var rawSources) && rawSources is PreviewPropertyOrigin[] sources)
                        {
                            var mapped = sources.Select(origin => origin.Kind is "authored" or "prototypeBinding" or
                                "runtimeInteraction" or "inspectState" or "runtimeControl" or "collectionItemBinding" or "nodeProperty" or "controlContext"
                                ? origin with { SourceId = origin.SourceId is Guid id ? MapSource(id) : null } : origin).ToArray();
                            entry["sources"] = mapped;
                            entry["effectiveSource"] = mapped.LastOrDefault();
                        }
            }
        return items;
    }

    // Server-side projection input only; DocumentPreview.Data is never serialized.
    // The pinned, detached document includes the transient screen and dependencies.
    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentStructure RuntimeDocument => document;

    public IReadOnlyList<object> InspectPlaygroundInteractionPoints(PreviewSession session,
        IReadOnlyList<ControlPartStateOverride>? partStates = null) => playgroundAnchorId is Guid anchor
        ? PreviewRuntimeProjection.InspectInteractionPoints(document, profile, session, anchor, partStates) : [];

    public ScreenLayoutQueryResult ReadSessionLayout(PreviewSession session, long revision,
        Guid screenId, Guid? surfaceId, int offset, int limit,
        IReadOnlyList<ControlPartStateOverride>? partStates = null, Guid? nodeId = null, bool includeRenderNodes = true)
    {
        if (offset < 0 || limit is < 1 or > 100 || nodeId == Guid.Empty) return new("INVALID_QUERY");
        var surface = ProjectSurfaces(session).Surfaces.FirstOrDefault(s =>
            s.ScreenId == screenId && (s.InstanceId ?? Guid.Empty) == (surfaceId ?? Guid.Empty));
        if (surface is null) return new("PREVIEW_SURFACE_NOT_FOUND");
        var states = ControlPartStateOverride.ForSurface(partStates, surfaceId ?? Guid.Empty);
        var scoped = session.ForSurface(surfaceId ?? Guid.Empty);
        var variant = surfaceId.GetValueOrDefault() == Guid.Empty ? scoped.Selection.VariantId : null;
        var query = new ScreenLayoutQuery(screenId, revision, offset, limit,
            new(surface.Bounds.Width, surface.Bounds.Height), variant, scoped.Selection.DatasetId, scoped.Selection.Theme)
        {
            SplitRatios = scoped.SplitRatiosFor(screenId, variant), TabSelections = scoped.TabSelections(),
            NumericValues = scoped.NumericValues(), ToggleValues = scoped.ToggleValues(), TextValues = scoped.TextInputValues(),
            SemanticPartStates = surface.Interactive ? states : null, PreviewSession = scoped,
            NodeId = nodeId, IncludeRenderNodes = includeRenderNodes
        };
        if (surface.ContentSource == "ControlTemplatePart" && surface.InstanceId is Guid popupId)
        {
            var popup = ProjectControlPopup(session, popupId, partStates);
            if (popup is null) return new("PREVIEW_SURFACE_NOT_FOUND");
            return new("OK", DocumentStructureQueries.CalculatePopupRows(popup).Page(document.Id, revision, query));
        }
        var screen = document.Screens.FirstOrDefault(s => s.Id == screenId);
        // Only the isolated component anchor owns the public slots shown by the
        // Playground. Collect actual projected occurrences from the common layout.
        var anchor = screen?.ChildIds.Count == 1 ? screen.ChildIds[0] : Guid.Empty;
        var instance = document.ComponentInstances.FirstOrDefault(i => i.NodeId == anchor);
        var definition = instance is null ? null : document.ComponentDefinitions.FirstOrDefault(d => d.Id == instance.DefinitionId);
        var slots = definition?.Slots.ToDictionary(s => s.Id, s => s.ContainerNodeId);
        var sources = slots?.Values.ToHashSet() ?? [];
        var occurrences = new Dictionary<Guid, HashSet<Guid>>();
        var calculated = DocumentStructureQueries.CalculateScreenLayout(document, screen, query, profile,
            (source, visual) =>
            {
                if (!sources.Contains(source)) return;
                if (!occurrences.TryGetValue(source, out var ids)) occurrences[source] = ids = [];
                ids.Add(visual);
            });
        var response = calculated.Layout?.Page(document.Id, revision, query);
        if (response is not null && slots is { Count: > 0 })
        {
            var rendered = response.RenderNodes?.Select(n => n.Id).ToHashSet() ?? [];
            response = response with { SlotVisualNodes = slots.ToDictionary(s => s.Key, s =>
                (IReadOnlyList<Guid>)(occurrences.TryGetValue(s.Value, out var ids)
                    ? ids.Where(rendered.Contains).Order().ToArray() : [])) };
        }
        return new(calculated.Code, response, calculated.StateDiagnostic);
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FigVam.Domain.Preview.PreviewSession, OverlayLayoutProjection> surfaceLayouts = new();

    internal OverlayLayoutProjection ProjectSurfaces(FigVam.Domain.Preview.PreviewSession session) =>
        surfaceLayouts.GetValue(session, current => OverlaySurfaceProjection.Calculate(document, profile, current));

    internal PreviewSession NormalizeSurfaces(PreviewSession session)
    {
        if (document.Nodes.Any(n => n.Repeater is not null) && session.NeedsCollectionProjection(
            document.Nodes.Any(n => n.Repeater?.View?.Filter is not null) || session.HasCollectionViewOverrides))
        {
            var runtime = PreviewTabRuntimeIndex.Build(document, profile, session.Selection.Theme, session.Selection.DatasetId, session, playgroundSources, playgroundScreenId);
            var definition = DocumentPreviewFactory.BuildDefinition(document, profile, session.Selection, runtime, session.RuntimeDatasets);
            foreach (var (address, info) in definition.CollectionContexts)
                if (info.Diagnostic is { } diagnostic && (session.HasCollectionViewOverride(address.SurfaceId, address.NodeId) ||
                    session.RuntimeDatasets.HasChanges && session.CollectionInfo(address.SurfaceId, address.NodeId)?.Diagnostic is null))
                    throw new PreviewInteractionException(diagnostic.Code, diagnostic.Message);
            session = session.WithCollectionProjection(definition);
        }
        if (session.HasBehaviorBindings || document.Nodes.Any(n => n.Repeater is not null))
        {
            // Validate effective behavior before publishing an interaction. Include
            // covered surfaces, which may have changed through global variables.
            var surfaceIds = session.OverlayInstances.Where(o => o.ControlPopup is null).Select(o => o.Id).Prepend(Guid.Empty);
            var closed = new HashSet<Guid>();
            foreach (var surfaceId in surfaceIds)
            {
                var scoped = session.ForSurface(surfaceId);
                var projected = ProjectRuntime(scoped);
                foreach (var popup in session.OverlayInstances.Where(o => o.ControlPopup is not null &&
                    (o.ParentId ?? Guid.Empty) == surfaceId))
                    try { projected.RequireControl(popup.ControlPopup!.OwnerNodeId); }
                    catch (PreviewInteractionException) { closed.Add(popup.Id); }
            }
            session = session.WithoutOverlayInstances(closed);
        }
        return session.OverlayInstances.Any(o => o.Configuration?.PlacementMode == OverlayPlacementMode.Anchor)
            ? session.WithoutOverlayInstances(ProjectSurfaces(session).MissingAnchorInstances)
            : session;
    }


    // Match the MCP discovery wire format, while retaining numeric enum input for existing clients.
    private static readonly JsonSerializerOptions CollectionViewJsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    internal PreviewSession ChangeCollection(PreviewSession session, ControlInteraction interaction)
    {
        var source = document.Nodes.FirstOrDefault(n => n.Id == session.SourceNodeId(interaction.NodeId));
        if (source?.Repeater is not { ItemKey: not null } config)
            throw new PreviewInteractionException("INVALID_COLLECTION_TARGET", "A collection operation requires a repeater with stable keys.");
        try
        {
            if (interaction.Event == "SetCollectionView")
            {
                var view = interaction.Value is null ? null : JsonSerializer.Deserialize<CollectionView>(interaction.Value, CollectionViewJsonOptions);
                if (NodeRepeaterEvaluator.Validate(document, source, config with { View = view ?? config.View }, profile) is { } invalid)
                    throw new PreviewInteractionException(invalid.Code, invalid.Message);
                return session.WithCollectionView(interaction.NodeId, view);
            }
            var mode = session.ResolveCollectionView(session.RuntimeSurfaceId ?? Guid.Empty, interaction.NodeId, config.View)?.Selection ?? CollectionSelectionMode.None;
            return session.WithCollectionSelection(interaction.NodeId, mode, interaction.Value, interaction.Event == "SelectAllCollectionItems");
        }
        catch (JsonException)
        { throw new PreviewInteractionException("INVALID_COLLECTION_VIEW", "Collection view must be valid JSON matching the CollectionView contract. Read the current view with discover_preview_collections and see get_behavior_schema for collectionViewSchema."); }
        catch (PreviewInteractionException) { throw; }
        catch (InvalidOperationException error)
        { throw new PreviewInteractionException("INVALID_COLLECTION_OPERATION", error.Message); }
    }

    // Variables are document-global or item-local; relevance is derived from the
    // selected record's authored subtree and its declared behavior dependencies.
    public IReadOnlySet<Guid> RelevantCollectionVariables(PreviewSession session, Guid surfaceId, Guid repeaterId, string itemKey)
    {
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var ids = new HashSet<Guid>();
        var variables = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        if (session.CollectionInfo(surfaceId, repeaterId) is { } info)
        {
            pending.Push(info.SourceNodeId);
            if (session.ResolveCollectionView(surfaceId, repeaterId, nodes.GetValueOrDefault(info.SourceNodeId)?.Repeater?.View)?.Filter is { } filter)
                Expression(filter);
        }
        foreach (var item in session.CollectionOccurrences(surfaceId, repeaterId, itemKey))
            pending.Push(item.NodeId);
        void Expression(BehaviorExpression? expression)
        {
            if (expression is null) return;
            foreach (var child in BehaviorExpressions.Descendants(expression))
                if (child is BehaviorVariableReference reference) variables.Add(reference.VariableId);
                else if (child is BehaviorControlReference control) pending.Push(control.NodeId);
        }
        while (pending.TryPop(out var id))
        {
            if (!ids.Add(id) || !nodes.TryGetValue(id, out var node)) continue;
            foreach (var child in node.ChildIds) pending.Push(child);
            foreach (var expression in node.PrototypeBindings.Values) Expression(expression);
            Expression(node.Repeater?.View?.Filter);
            foreach (var instance in document.ComponentInstances.Where(instance => instance.NodeId == id))
                if (document.ComponentDefinitions.FirstOrDefault(definition => definition.Id == instance.DefinitionId) is { } definition)
                    pending.Push(definition.RootNodeId);
            foreach (var scenario in document.Scenarios.Where(scenario => scenario.NodeId == id))
                foreach (var action in PrototypeBehavior.AllActions(scenario.Actions))
                    switch (action)
                    {
                        case SetVariable set: variables.Add(set.VariableId); Expression(set.Expression); break;
                        case ResetVariable reset: variables.Add(reset.VariableId); break;
                        case ConditionalAction conditional: Expression(conditional.Condition); break;
                        case SetDemoValue demo: Expression(demo.Expression); break;
                        case CollectionAction collection:
                            Expression(collection.Expression); Expression(collection.View?.Filter);
                            foreach (var expression in collection.MutationExpressions()) Expression(expression);
                            break;
                    }
        }
        return variables;
    }

    public PreviewCollectionInspection InspectCollections(PreviewSession session, long version, Guid surfaceId,
        Guid? repeaterId, string? itemKey, int offset, int limit, string? groupKey = null, bool groupsOnly = false)
    {
        if (!session.IsKnownSurface(surfaceId) || offset < 0 || limit is < 1 or > 64 ||
            itemKey?.Length > DataBindingEvaluator.MaxPropertyLength + 2 || groupKey?.Length > 4096 ||
            (itemKey is not null || groupKey is not null || groupsOnly) && repeaterId is null ||
            (groupKey is not null || groupsOnly) && itemKey is not null || groupsOnly && groupKey is not null)
            throw new PreviewInteractionException("INVALID_QUERY", "Invalid collection inspection query.");
        var sources = document.Nodes.ToDictionary(n => n.Id);
        string Name(Guid id) => sources.TryGetValue(id, out var node) ?
            (string.IsNullOrWhiteSpace(node.Name) ? node.Kind : node.Name) : id.ToString();
        PreviewCollectionSummary Summary(Guid id)
        {
            var info = session.CollectionInfo(surfaceId, id)!;
            return new(id, info.SourceNodeId, Name(info.SourceNodeId), info.Keyed, info.SelectionMode,
                info.SourceCount, info.FilteredCount, info.VisibleCount, info.PageIndex, info.PageSize,
                session.SelectedCollectionKeys(surfaceId, id).Count, info.Diagnostic)
            { GroupCount = info.Groups.Count, PageCount = info.PageSize is int size ? (info.FilteredCount + size - 1) / size : info.FilteredCount == 0 ? 0 : 1 };
        }
        var emptyVariables = new Dictionary<Guid, PrototypeValue>();
        if (repeaterId is not Guid repeater)
        {
            var ids = session.CollectionIds(surfaceId);
            return new(version, surfaceId, ids.Skip(offset).Take(limit).Select(Summary).ToArray(),
                null, null, [], [], emptyVariables, ids.Count, offset, limit);
        }
        var collection = session.CollectionInfo(surfaceId, repeater) ??
            throw new PreviewInteractionException("PREVIEW_COLLECTION_NOT_FOUND", "Collection is unavailable.");
        var view = session.ResolveCollectionView(surfaceId, repeater, sources.GetValueOrDefault(collection.SourceNodeId)?.Repeater?.View);
        if (view is not null) view = view with { PageIndex = collection.PageIndex };
        var selected = session.SelectedCollectionKeys(surfaceId, repeater);
        PreviewCollectionGroup GroupSummary(RepeaterGroupInfo group)
        {
            var expanded = session.IsGroupExpanded(surfaceId, repeater, group.Key);
            return new(group.Key, group.Label, group.Index, group.FilteredKeys.Count, group.PageKeys.Count,
                expanded ? group.PageKeys.Count : 0, group.FilteredKeys.Count(selected.Contains), expanded, group.IsContinuation);
        }
        if (groupsOnly)
            return new(version, surfaceId, [], Summary(repeater), view, [], [], emptyVariables,
                collection.Groups.Count, offset, limit) { Groups = collection.Groups.Skip(offset).Take(limit).Select(GroupSummary).ToArray() };
        if (groupKey is not null)
        {
            var group = collection.Groups.FirstOrDefault(g => g.Key == groupKey) ??
                throw new PreviewInteractionException("PREVIEW_GROUP_NOT_FOUND", "Group is unavailable in this collection.");
            var headers = session.GroupOccurrences(surfaceId, repeater, groupKey);
            var scopedGroup = session.ForSurface(surfaceId);
            var groupValues = scopedGroup.PublicValues;
            return new(version, surfaceId, [], Summary(repeater), view,
                group.PageKeys.Skip(offset).Take(limit).Select(key => new PreviewCollectionRecord(key, selected.Contains(key))).ToArray(),
                headers.Skip(offset).Take(limit).Select(id => new PreviewCollectionControl(session.SourceNodeId(id), id, Name(session.SourceNodeId(id)),
                    session.IsSensitiveTextInput(id) ? null : groupValues.GetValueOrDefault(id), scopedGroup.DisclosureState(id).Expanded)).ToArray(),
                emptyVariables, Math.Max(headers.Count, group.PageKeys.Count), offset, limit) { Group = GroupSummary(group) };
        }
        if (itemKey is null)
            return new(version, surfaceId, [], Summary(repeater), view,
                collection.VisibleKeys.Skip(offset).Take(limit).Select(key => new PreviewCollectionRecord(key, selected.Contains(key))).ToArray(),
                [], emptyVariables, collection.VisibleKeys.Count, offset, limit);
        if (!collection.SourceKeys.Contains(itemKey, StringComparer.Ordinal))
            throw new PreviewInteractionException("ITEM_NOT_FOUND", "Record does not exist in the runtime collection.");
        JsonElement? fields = null;
        if (collection.RuntimeAddress is not null)
        {
            try { fields = session.ReadCollectionRecord(surfaceId, repeater, itemKey); }
            catch (BehaviorEvaluationException error) { throw new PreviewInteractionException(error.Code, error.Message); }
        }
        var record = new PreviewCollectionRecord(itemKey, selected.Contains(itemKey))
        {
            Fields = fields, GroupKey = collection.Groups.FirstOrDefault(group => group.FilteredKeys.Contains(itemKey, StringComparer.Ordinal))?.Key
        };
        var scoped = session.ForSurface(surfaceId);
        var values = scoped.PublicValues;
        var occurrences = session.CollectionOccurrences(surfaceId, repeater, itemKey);
        return new(version, surfaceId, [], Summary(repeater), view, [record],
            occurrences.Skip(offset).Take(limit).Select(item => new PreviewCollectionControl(
                item.NodeId, item.OccurrenceId, Name(item.NodeId),
                session.IsSensitiveTextInput(item.OccurrenceId) ? null : values.GetValueOrDefault(item.OccurrenceId),
                scoped.DisclosureState(item.OccurrenceId).Expanded)).ToArray(),
            session.CollectionVariableValues(surfaceId, repeater, itemKey), occurrences.Count, offset, limit);
    }

    public IReadOnlyList<PreviewBindingValue> InspectBehaviorBindings(PreviewSession session, Guid surfaceId)
        => PreviewRuntimeProjection.InspectBindings(document, profile, session, surfaceId);

    public ControlPopupLayoutProjection? ProjectControlPopup(PreviewSession session, Guid surfaceId,
        IReadOnlyList<ControlPartStateOverride>? partStates = null)
        => ControlPopupLayoutCalculator.Calculate(document, profile, session, surfaceId, partStates);

    internal CalculatedScreenLayout ScrollLayout(PreviewSession session, Guid? targetSurfaceId = null)
    {
        var surfaceId = targetSurfaceId ?? session.RuntimeSurfaceId ?? Guid.Empty;
        var surface = ProjectSurfaces(session).Surfaces.FirstOrDefault(s => (s.InstanceId ?? Guid.Empty) == surfaceId)
            ?? throw new PreviewInteractionException("INVALID_OVERLAY_INSTANCE", "Scroll surface is unavailable.");
        if (surface.ContentSource == "ControlTemplatePart")
        {
            var popup = ProjectControlPopup(session, surfaceId)
                ?? throw new PreviewInteractionException("INVALID_SCROLL_TARGET", "Popup geometry is unavailable.");
            return DocumentStructureQueries.CalculatePopupRows(popup);
        }
        session = session.ForSurface(surfaceId);
        var variant = surfaceId == Guid.Empty ? session.Selection.VariantId : null;
        var query = new ScreenLayoutQuery(surface.ScreenId, Viewport: new(surface.Bounds.Width, surface.Bounds.Height),
            VariantId: variant, DatasetId: session.Selection.DatasetId, Theme: session.Selection.Theme)
        {
            SplitRatios = session.SplitRatiosFor(surface.ScreenId, variant), TabSelections = session.TabSelections(),
            NumericValues = session.NumericValues(), ToggleValues = session.ToggleValues(), TextValues = session.TextInputValues(),
            PreviewSession = session
        };
        return DocumentStructureQueries.CalculateScreenLayout(document, document.Screens.FirstOrDefault(s => s.Id == surface.ScreenId), query, profile).Layout
            ?? throw new PreviewInteractionException("INVALID_SCROLL_TARGET", "Scroll geometry is unavailable.");
    }

    private static HashSet<Guid> VisibleLayoutNodes(CalculatedScreenLayout layout)
    {
        var hidden = new HashSet<Guid>();
        var visible = new HashSet<Guid>();
        // Layout rows are in parent-first order. The closed popup placeholder and
        // all of its descendants belong to the separate popup surface, not this one.
        foreach (var row in layout.Rows)
        {
            if (row.RenderNode?.Properties?.GetValueOrDefault("visible") is NodeBooleanValue { Value: false } ||
                row.RenderNode?.ParentId is Guid parent && hidden.Contains(parent))
                hidden.Add(row.Box.ObjectId);
            else
                visible.Add(row.Box.ObjectId);
        }
        return visible;
    }

    public IReadOnlyList<(Guid NodeId, FigVam.Domain.Layout.PreviewScrollState State)> GetScrollStates(PreviewSession session, Guid? surfaceId = null)
    {
        var layout = ScrollLayout(session, surfaceId);
        var visible = VisibleLayoutNodes(layout);
        return layout.Rows.Where(row => visible.Contains(row.Box.ObjectId) && row.Box.ScrollState is not null).Take(128)
            .Select(row => (row.Box.ObjectId, row.Box.ScrollState!)).ToArray();
    }

    internal PreviewSession Scroll(PreviewSession session, ControlInteraction interaction)
    {
        var candidates = ProjectSurfaces(session).Surfaces.Where(s => s.Interactive &&
            (interaction.TargetSurfaceId is null || (s.InstanceId ?? Guid.Empty) == interaction.TargetSurfaceId))
            .Select(s => (Id: s.InstanceId ?? Guid.Empty, Layout: ScrollLayout(session, s.InstanceId ?? Guid.Empty)))
            .Where(s => VisibleLayoutNodes(s.Layout).Contains(interaction.NodeId) &&
                s.Layout.Rows.Any(row => row.Box.ObjectId == interaction.NodeId && row.RenderNode is not null &&
                    (interaction.Event == "ScrollIntoView" || row.Box.ScrollState is not null)))
            .Take(2).ToArray();
        if (candidates.Length != 1)
            throw new PreviewInteractionException("INVALID_SCROLL_TARGET", candidates.Length == 0
                ? "Scroll target is not on the requested interactive surface."
                : "Ambiguous scroll target; specify targetSurfaceId.");
        var (surfaceId, layout) = candidates[0];
        var rows = layout.Rows.ToDictionary(r => r.Box.ObjectId);
        if (!rows.TryGetValue(interaction.NodeId, out var row))
            throw new PreviewInteractionException("INVALID_SCROLL_TARGET", "Scroll target is not visible in this layout.");
        PreviewSession Set(Guid id, PreviewScrollState state, double x, double y) =>
            session.WithScrollOffset(id, Math.Clamp(x, state.MinimumX, state.MaximumX), Math.Clamp(y, state.MinimumY, state.MaximumY), surfaceId);
        if (interaction.Event is "ScrollTo" or "ScrollBy")
        {
            if (row.Box.ScrollState is not { } state || interaction.PointX is not double x || interaction.PointY is not double y)
                throw new PreviewInteractionException("INVALID_SCROLL_TARGET", "ScrollTo/ScrollBy require a scroll container and finite x/y offsets.");
            return Set(interaction.NodeId, state, x + (interaction.Event == "ScrollBy" ? state.X : 0), y + (interaction.Event == "ScrollBy" ? state.Y : 0));
        }
        var parent = row.RenderNode?.ParentId;
        var depth = 0;
        while (parent is Guid id && rows.TryGetValue(id, out var host) && depth++ < 64)
        {
            if (host.Box.ScrollState is { } state)
            {
                var target = rows[interaction.NodeId].Box.ViewportBounds ?? rows[interaction.NodeId].Box.Bounds;
                var viewport = host.Box.ViewportBounds ?? host.Box.Bounds;
                static double Delta(double start, double size, double visibleStart, double visibleSize) =>
                    start < visibleStart ? start - visibleStart :
                    start + size > visibleStart + visibleSize ? Math.Min(start - visibleStart, start + size - visibleStart - visibleSize) : 0;
                session = Set(id, state, state.X + Delta(target.X, target.Width, viewport.X, viewport.Width),
                    state.Y + Delta(target.Y, target.Height, viewport.Y, viewport.Height));
                rows = ScrollLayout(session, surfaceId).Rows.ToDictionary(r => r.Box.ObjectId);
            }
            parent = host.RenderNode?.ParentId;
        }
        return session;
    }

    internal PreviewRuntimeProjection ProjectRuntime(FigVam.Domain.Preview.PreviewSession session,
        IReadOnlyList<ControlPartStateOverride>? partStates = null)
        => PreviewRuntimeProjection.Create(document, profile, session, partStates);

    private async Task<bool> Allowed(DocumentActor actor, CancellationToken ct)
        => !string.IsNullOrWhiteSpace(actor.Id) && await authorization.CanReadAsync(actor, document.Id, ct);

    public async Task<PreviewDataResult> GetStateAsync(Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        lock (gate) return new("OK", EntryFor(dataset).State);
    }

    public async Task<PreviewDataResult> UseFixtureAsync(Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        lock (gate)
        {
            if (EntryFor(dataset).State.Status == PreviewDataStatus.Loading) return new("BUSY");
            entries.Remove(datasetId);
            return new("OK", EntryFor(dataset).State);
        }
    }

    public async Task<PreviewDataResult> RefreshAsync(Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        if (dataset.ConnectorId is not { } connectorId) return new("CONNECTOR_NOT_CONFIGURED");
        lock (gate)
        {
            if (EntryFor(dataset).State.Status == PreviewDataStatus.Loading) return new("BUSY");
            entries[datasetId] = new(new(datasetId, PreviewDataStatus.Loading, PreviewDataSource.Fixture));
        }
        RemoteJsonResult result;
        try { result = await reader.ReadAsync(connectorId, ct); }
        catch (OperationCanceledException) { result = new(RemoteJsonStatus.Cancelled); }
        catch (Exception) { result = new(RemoteJsonStatus.UpstreamFailure); }
        // Recheck after I/O so a revoked grant cannot release or retain a fetched payload.
        bool allowed;
        try { allowed = await Allowed(actor, CancellationToken.None); }
        catch { lock (gate) entries.Remove(datasetId); throw; }
        lock (gate)
        {
            if (!allowed) { entries.Remove(datasetId); return new("FORBIDDEN"); }
            if (ct.IsCancellationRequested) result = new(RemoteJsonStatus.Cancelled);
            if (result.Status == RemoteJsonStatus.Success)
            {
                if (result.Data is not { } root || root.ValueKind == JsonValueKind.Undefined)
                    result = new(RemoteJsonStatus.InvalidJson);
                else
                {
                    var json = root.GetRawText();
                    var bytes = Encoding.UTF8.GetByteCount(json);
                    if (bytes > DatasetValidator.MaxFixtureBytes || entries.Values.Sum(e => (long)e.Bytes) + bytes > DatasetValidator.MaxDocumentFixtureBytes)
                        result = new(RemoteJsonStatus.ResponseTooLarge);
                    else if (!DatasetValidator.IsValidFixture(json)) result = new(RemoteJsonStatus.InvalidJson);
                    else
                    {
                        var state = new PreviewDatasetState(datasetId, Status(root), PreviewDataSource.Remote);
                        entries[datasetId] = new(state, root.Clone(), bytes);
                        return new("OK", state);
                    }
                }
            }
            var error = new PreviewDatasetState(datasetId, PreviewDataStatus.Error, PreviewDataSource.Fixture, result.Status);
            entries[datasetId] = new(error);
            return new("REMOTE_DATA_ERROR", error);
        }
    }

    public async Task<PreviewBindingResult> EvaluateBindingAsync(Guid nodeId, string property, Guid datasetId,
        DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        ct.ThrowIfCancellationRequested();
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return new("NODE_NOT_FOUND");
        if (!node.DataBindings.TryGetValue(property, out var binding)) return new("DATA_BINDING_NOT_FOUND");
        // Selecting data changes the data axis only, while retaining the node's typed path contract.
        var evaluation = NodeDataBindingEvaluator.Evaluate(document, node, property, binding with { DatasetId = datasetId }, profile, Root(dataset));
        ct.ThrowIfCancellationRequested();
        return new("OK", evaluation);
    }

    public async Task<PreviewRepeaterResult> EvaluateRepeaterAsync(Guid nodeId, Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        ct.ThrowIfCancellationRequested();
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return new("NODE_NOT_FOUND");
        if (node.Repeater is not { } repeater) return new("REPEATER_NOT_FOUND");
        var evaluation = NodeRepeaterEvaluator.Evaluate(document, node, repeater with { DatasetId = datasetId }, profile, Root(dataset));
        ct.ThrowIfCancellationRequested();
        return new("OK", evaluation);
    }

    private DocumentDataset? Dataset(Guid id) => document.Datasets.FirstOrDefault(d => d.Id == id);
    private Entry EntryFor(DocumentDataset dataset)
    {
        if (entries.TryGetValue(dataset.Id, out var entry)) return entry;
        using var json = JsonDocument.Parse(dataset.FixtureJson);
        return new(new(dataset.Id, Status(json.RootElement), PreviewDataSource.Fixture));
    }
    private JsonElement Root(DocumentDataset dataset)
    {
        lock (gate) if (EntryFor(dataset).Remote is { } remote) return remote;
        using var json = JsonDocument.Parse(dataset.FixtureJson);
        return json.RootElement.Clone();
    }
    private static PreviewDataStatus Status(JsonElement root)
        => root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 0 ? PreviewDataStatus.Empty : PreviewDataStatus.Ready;
}
