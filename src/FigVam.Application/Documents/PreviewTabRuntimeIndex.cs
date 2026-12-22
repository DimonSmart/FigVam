using System.Security.Cryptography;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

// Session indexing and visible layout share the deterministic occurrence IDs.
internal sealed class PreviewTabRuntimeIndex
{
    public Dictionary<Guid, NodeStructure> Nodes { get; } = [];
    public Dictionary<Guid, RepeaterItemContext> ItemContexts { get; } = [];
    public Dictionary<Guid, IReadOnlyDictionary<Guid, RepeaterItemContext>> SurfaceItemContexts { get; } = [];
    public Dictionary<Guid, IReadOnlySet<Guid>> SurfaceMembers { get; } = [];
    public Dictionary<Guid, IReadOnlySet<Guid>> DefaultMembers { get; } = [];
    public Dictionary<PreviewControlAddress, RepeaterCollectionInfo> Collections { get; } = [];
    public Dictionary<PreviewControlAddress, RepeaterGroupContext> Groups { get; } = [];
    public Dictionary<Guid, Guid> SourceIds { get; } = [];
    public Dictionary<Guid, IReadOnlyDictionary<Guid, Guid>> ReferenceScopes { get; } = [];
    public Dictionary<Guid, IReadOnlyDictionary<Guid, Guid>> TabAliases { get; } = [];
    public Dictionary<Guid, IReadOnlyList<TabContentAncestor>> Ancestors { get; } = [];
    public List<PreviewScreen> Screens { get; } = [];
    public List<PreviewScenario> Scenarios { get; } = [];
    public HashSet<(Guid NodeId, PreviewEvent Event)> BlockedScenarioEvents { get; } = [];

    public static PreviewTabRuntimeIndex Build(DocumentStructure document, INodeProfile profile, TokenTheme theme, Guid? datasetId = null, PreviewSession? session = null,
        IReadOnlyDictionary<Guid, Guid>? playgroundSources = null, Guid? playgroundScreenId = null)
    {
        if (session is not null) document = session.EffectiveDocument(document);
        var index = new PreviewTabRuntimeIndex();
        var original = document.Nodes.ToDictionary(n => n.Id);
        var instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var needsOccurrences = document.ComponentInstances.Count > 0 || document.Nodes.Any(n => n.TabControl is not null || n.Kind == "NumericInput" || n.Repeater is not null);
        TabControlDefinition? SourceTabs(Guid id) =>
            original[id].TabControl ?? (instances.TryGetValue(id, out var instance)
                ? original[definitions[instance.DefinitionId].RootNodeId].TabControl : null);
        if (playgroundSources is null) index.Scenarios.AddRange(document.Scenarios.Where(s => s.InteractionPointId is null));
        var sourceScenarios = document.Scenarios.ToLookup(s => s.NodeId);
        var projections = document.Screens.Where(s => playgroundScreenId is null || s.Id == playgroundScreenId)
            .Select(s => (Screen: s, Surface: Guid.Empty)).ToList();
        if (session is not null && playgroundScreenId is null && (session.HasCollectionViewOverrides || session.RuntimeDatasets.HasChanges))
            projections.AddRange(session.OverlayInstances.Where(o => o.ControlPopup is null)
                .Select(o => (Screen: document.Screens.Single(s => s.Id == o.ScreenId), Surface: o.Id)));
        foreach (var (screen, surface) in projections)
        {
            var itemContexts = new Dictionary<Guid, RepeaterItemContext>();
            var scopes = new Dictionary<Guid, Dictionary<Guid, Guid>>();
            var interactions = new List<PreviewInteractionOccurrence>();
            var diagnostics = new List<LayoutDiagnostic>();
            var projected = needsOccurrences ? PreviewTreeProjection.Expand(document, screen.Id, profile, datasetId, theme, diagnostics,
                new PreviewProjectionOptions {
            RuntimeOccurrence = (scope, source, target) =>
                {
                    index.SourceIds[target] = source;
                    if (scope == Guid.Empty) return;
                    if (!scopes.TryGetValue(scope, out var map)) scopes[scope] = map = [];
                    map[source] = target;
                },
            RuntimeItem = (target, item) => { itemContexts[target] = item; index.ItemContexts.TryAdd(target, item); },
            CollectionView = session is null ? null : (id, view) => session.ResolveCollectionView(surface, id, view),
            CollectionVariable = session is null ? null : id => session.VariableValues[id],
            RuntimeCollection = (id, info) => index.Collections[new(surface, id)] = info,
            GroupExpanded = session is null ? null : (id, key) => session.IsGroupExpanded(surface, id, key),
            RuntimeGroup = (id, group) => index.Groups[new(surface, id)] = group,
            RuntimeInteraction = interactions.Add
        }) : document;
            if (diagnostics.Any(d => d.Code == "PREVIEW_EXPANSION_LIMIT"))
                throw new InvalidOperationException("The tab session tree exceeds the preview expansion limit.");

            var nodes = ReferenceEquals(projected, document) ? original : projected.Nodes.ToDictionary(n => n.Id);
            var members = new List<Guid>();
            void Visit(Guid id, IReadOnlyList<TabContentAncestor> ancestors)
            {
                var node = nodes[id];
                members.Add(id);
                index.Nodes[id] = node;
                if (ancestors.Count != 0) index.Ancestors[id] = ancestors;
                if (node.TabControl is { } tabs)
                {
                    var source = SourceTabs(index.SourceIds.GetValueOrDefault(id, id));
                    if (source is not null)
                        index.TabAliases[id] = source.Tabs.Zip(tabs.Tabs).ToDictionary(p => p.First.ContentNodeId, p => p.Second.ContentNodeId);
                    foreach (var tab in tabs.Tabs)
                        Visit(tab.ContentNodeId, [.. ancestors, new TabContentAncestor(id, tab.ContentNodeId)]);
                }
                else foreach (var child in node.ChildIds) Visit(child, ancestors);
            }
            foreach (var root in projected.Screens.Single(s => s.Id == screen.Id).ChildIds) Visit(root, []);
            if (surface == Guid.Empty) index.Screens.Add(new(screen.Id, members));

            foreach (var (scope, map) in scopes)
            {
                foreach (var target in map.Values) index.ReferenceScopes[target] = map;
                foreach (var (sourceId, targetId) in map)
                foreach (var scenario in sourceScenarios[sourceId].Where(s => s.InteractionPointId is null))
                {
                    if (playgroundSources is not null)
                    {
                        if (members.Contains(targetId)) AddPlaygroundScenario(scenario, map, screen.Id, scope, targetId);
                        continue;
                    }
                    if (sourceId == targetId) continue;
                    var actionContext = new ScenarioActionContext(scenario.ScreenId);
                    var actions = new List<PreviewAction>();
                    var valid = true;
                    foreach (var action in scenario.Actions)
                    {
                        if (action is SetDemoValue value && actionContext.DemoScreen == scenario.ScreenId)
                        {
                            if (!map.TryGetValue(value.NodeId, out var target)) { valid = false; break; }
                            actions.Add(value with { NodeId = target });
                        }
                        else if (action is ShowVariant { VariantId: not null } && actionContext.NavigationScreen == scenario.ScreenId)
                        { valid = false; break; }
                        else if (action is OpenOverlay { Configuration: { AnchorNodeId: Guid anchor } config } overlay)
                        {
                            if (!map.TryGetValue(anchor, out var mappedAnchor)) { valid = false; break; }
                            actions.Add(overlay with { Configuration = config with { AnchorNodeId = mappedAnchor } });
                        }
                        else if (action is ConditionalAction conditional)
                        {
                            if (RemapNestedAnchors(conditional) is not { } mapped) { valid = false; break; }
                            actions.Add(mapped);
                        }
                        else actions.Add(action);
                        actionContext.Advance(action);
                    }
                    PreviewAction? RemapNestedAnchors(PreviewAction action)
                    {
                        if (action is OpenOverlay { Configuration: { AnchorNodeId: Guid anchor } config } overlay)
                            return map.TryGetValue(anchor, out var target)
                                ? overlay with { Configuration = config with { AnchorNodeId = target } } : null;
                        if (action is not ConditionalAction branch) return action;
                        var yes = branch.ThenActions.Select(RemapNestedAnchors).ToArray();
                        var no = branch.ElseActions.Select(RemapNestedAnchors).ToArray();
                        return yes.Any(a => a is null) || no.Any(a => a is null) ? null
                            : branch with { ThenActions = yes.Cast<PreviewAction>().ToArray(), ElseActions = no.Cast<PreviewAction>().ToArray() };
                    }
                    if (!valid) continue;
                    var bytes = new byte[32];
                    scope.TryWriteBytes(bytes);
                    scenario.Id.TryWriteBytes(bytes.AsSpan(16));
                    var id = new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
                    index.Scenarios.Add(scenario with { Id = id, ScreenId = screen.Id, NodeId = targetId, Actions = actions.ToArray() });
                }
            }

            // Authored anchor/slot IDs remain valid references for saved scenarios.
            var authored = new Stack<Guid>(screen.ChildIds);
            var known = members.ToHashSet();
            while (authored.TryPop(out var id))
            {
                var node = original[id];
                if (known.Add(id)) { members.Add(id); index.Nodes.TryAdd(id, node); }
                foreach (var child in node.ChildIds) authored.Push(child);
            }
            if (playgroundSources is not null)
                foreach (var (sourceId, targetId) in playgroundSources)
                    if (known.Contains(targetId))
                        foreach (var scenario in sourceScenarios[sourceId].Where(s => s.InteractionPointId is null))
                            AddPlaygroundScenario(scenario, playgroundSources, screen.Id, targetId, targetId);
            // Route the existing scenario to the actual inner control occurrence,
            // not to the public anchor. Remap action references in the consumer's scope.
            foreach (var occurrence in interactions)
            {
                if (!known.Contains(occurrence.TriggerId)) continue;
                var source = occurrence.InstanceSourceId;
                if (playgroundSources is not null)
                    source = playgroundSources.FirstOrDefault(p => p.Value == source).Key is var originalId && originalId != Guid.Empty ? originalId : source;
                var map = scopes.GetValueOrDefault(occurrence.ConsumerScope) ?? new Dictionary<Guid, Guid>();
                foreach (var scenario in sourceScenarios[source].Where(s => s.InteractionPointId == occurrence.PointId))
                {
                    var reaction = scenario with { RuntimeConsumerNodeId = occurrence.ConsumerId, AuthoredScenarioId = scenario.Id };
                    if (playgroundSources is not null)
                    {
                        var local = new Dictionary<Guid, Guid>(playgroundSources);
                        foreach (var (key, value) in map) local[key] = value;
                        AddPlaygroundScenario(reaction, local, screen.Id, occurrence.ConsumerId, occurrence.TriggerId);
                        continue;
                    }
                    var actions = reaction.Actions.Select(a => RemapConsumer(a, map)).ToArray();
                    var bytes = new byte[32];
                    occurrence.ConsumerId.TryWriteBytes(bytes);
                    reaction.Id.TryWriteBytes(bytes.AsSpan(16));
                    index.Scenarios.Add(reaction with { Id = new Guid(SHA256.HashData(bytes).AsSpan(0, 16)),
                        ScreenId = screen.Id, NodeId = occurrence.TriggerId, Actions = actions });
                }
            }
            if (surface == Guid.Empty) index.DefaultMembers[screen.Id] = members.ToHashSet();
            else
            {
                index.SurfaceMembers[surface] = members.ToHashSet();
                index.SurfaceItemContexts[surface] = itemContexts;
                var screenIndex = index.Screens.FindIndex(s => s.Id == screen.Id);
                index.Screens[screenIndex] = new(screen.Id, index.Screens[screenIndex].NodeIds.Concat(members).Distinct().ToArray());
            }
            if (index.Nodes.Count > document.Nodes.Count + DataBindingEvaluator.MaxRepeaterWork ||
                index.Collections.Values.Sum(c => (long)c.SourceKeys.Count) > DataBindingEvaluator.MaxRepeaterWork)
                throw new InvalidOperationException("The collection session exceeds the occurrence budget.");
        }
        static PreviewAction RemapConsumer(PreviewAction action, IReadOnlyDictionary<Guid, Guid> map)
        {
            Guid Local(Guid id) => map.GetValueOrDefault(id, id);
            BehaviorExpression? Expression(BehaviorExpression? value) => value is null ? null : PrototypeBehavior.RemapControlReferences(value, Local);
            return action switch
            {
                SetDemoValue a => a with { NodeId = Local(a.NodeId), Expression = Expression(a.Expression) },
                ResetControlValue a => a with { NodeId = Local(a.NodeId) },
                SetVariable a => a with { Expression = Expression(a.Expression)! },
                OpenOverlay { Configuration: { AnchorNodeId: Guid anchor } config } a => a with { Configuration = config with { AnchorNodeId = Local(anchor) } },
                ConditionalAction a => a with { Condition = Expression(a.Condition)!,
                    ThenActions = a.ThenActions.Select(child => RemapConsumer(child, map)).ToArray(),
                    ElseActions = a.ElseActions.Select(child => RemapConsumer(child, map)).ToArray() },
                CollectionAction a => a with { RepeaterId = Local(a.RepeaterId), Expression = Expression(a.Expression),
                    DestinationRepeaterId = a.DestinationRepeaterId is Guid target ? Local(target) : null,
                    DestinationParentKey = Expression(a.DestinationParentKey), BeforeKey = Expression(a.BeforeKey),
                    Changes = a.Changes?.Select(change => change with { Expression = Expression(change.Expression)! }).ToArray() },
                _ => action
            };
        }
        void AddPlaygroundScenario(PreviewScenario scenario, IReadOnlyDictionary<Guid, Guid> map,
            Guid screenId, Guid scope, Guid targetId)
        {
            // All node references must resolve within the same occurrence. An unsupported
            // action blocks the event atomically, even if it is in a conditional branch.
            Guid Local(Guid id) => map.TryGetValue(id, out var target) ? target
                : throw new InvalidOperationException("Reference escapes Playground.");
            // Resolve an explicit runtime repeater occurrence, including an
            // enclosing item/group. Never leave a source alias for later
            // resolution: several occurrences can share that source ID.
            Guid Collection(Guid id)
            {
                var mapped = map.GetValueOrDefault(id, id);
                Guid Source(Guid occurrence) => index.SourceIds.GetValueOrDefault(occurrence, occurrence);
                bool Matches(Guid occurrence) => occurrence == mapped || Source(occurrence) == id || Source(occurrence) == mapped;
                Guid? target = null;
                for (var item = index.ItemContexts.GetValueOrDefault(targetId); item is not null; item = item.Parent)
                    if (Matches(item.RepeaterId)) { target = item.RepeaterId; break; }
                if (target is null && index.Groups.GetValueOrDefault(new(Guid.Empty, targetId)) is { } group && Matches(group.RepeaterId))
                    target = group.RepeaterId;
                if (target is null && map.ContainsKey(id)) target = mapped;
                if (target is not Guid occurrence || !index.Collections.TryGetValue(new(Guid.Empty, occurrence), out var info) || !info.Keyed)
                    throw new InvalidOperationException("Collection reference escapes Playground.");
                return occurrence;
            }
            BehaviorExpression Expression(BehaviorExpression expression) =>
                PrototypeBehavior.RemapControlReferences(expression, Local, Collection);
            PreviewAction Remap(PreviewAction action) => action switch
            {
                SetDemoValue value => value with
                {
                    NodeId = Local(value.NodeId),
                    Value = value.Value is not null && index.TabAliases.TryGetValue(Local(value.NodeId), out var aliases) &&
                        Guid.TryParse(value.Value, out var tabId) && aliases.TryGetValue(tabId, out var tab) ? tab.ToString("D") :
                        value.Value is not null && original.TryGetValue(value.NodeId, out var sourceNode) &&
                        sourceNode.TabControl?.Tabs.Any(t => t.ContentNodeId.ToString("D") == value.Value) == true &&
                        Guid.TryParse(value.Value, out var sourceTabId) ? Local(sourceTabId).ToString("D") : value.Value,
                    Expression = value.Expression is null ? null : Expression(value.Expression)
                },
                ResetControlValue reset => reset with { NodeId = Local(reset.NodeId) },
                SetVariable variable => variable with { Expression = Expression(variable.Expression) },
                CollectionAction collection => collection with
                {
                    RepeaterId = Collection(collection.RepeaterId),
                    Expression = collection.Expression is null ? null : Expression(collection.Expression),
                    View = collection.View is { Filter: { } filter } view ? view with { Filter = Expression(filter) } : collection.View,
                    Changes = collection.Changes?.Select(change => change with { Expression = Expression(change.Expression) }).ToArray(),
                    DestinationRepeaterId = collection.DestinationRepeaterId is Guid destination ? Collection(destination) : null,
                    DestinationParentKey = collection.DestinationParentKey is null ? null : Expression(collection.DestinationParentKey),
                    BeforeKey = collection.BeforeKey is null ? null : Expression(collection.BeforeKey)
                },
                ConditionalAction conditional => conditional with
                {
                    Condition = Expression(conditional.Condition),
                    ThenActions = conditional.ThenActions.Select(Remap).ToArray(),
                    ElseActions = conditional.ElseActions.Select(Remap).ToArray()
                },
                ResetVariable or SelectDataset or ResetPreview or CloseOverlay => action,
                // Screen variants and document overlays have no target in this isolated screen.
                _ => throw new InvalidOperationException("Action is outside the supported Playground scope.")
            };
            try
            {
                var actions = scenario.Actions.Select(Remap).ToArray();
                var id = ComponentPlaygroundInstance.TemporaryId(scope, $"scenario:{scenario.Id:D}");
                index.Scenarios.Add(scenario with { Id = id, ScreenId = screenId, NodeId = targetId, Actions = actions });
            }
            catch (InvalidOperationException) { index.BlockedScenarioEvents.Add((targetId, scenario.Event)); }
        }
        var scenarios = index.Scenarios.DistinctBy(s => s.Id).ToArray();
        index.Scenarios.Clear(); index.Scenarios.AddRange(scenarios);
        return index;
    }
}
