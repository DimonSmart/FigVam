using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record DatasetReference(Guid NodeId, string Kind, string? Property = null, Guid? ScenarioId = null, DataBinding? Binding = null, DataBinding? ItemSource = null);

// One authored-reference inventory serves both discovery and destructive-command guards.
public static class DatasetDependencies
{
    public static IEnumerable<DatasetReference> Find(DocumentStructure document, Guid datasetId)
    {
        IEnumerable<DataBinding> Reads(BehaviorExpression expression) => BehaviorExpressions.Descendants(expression)
            .OfType<BehaviorDatasetReference>().Where(reference => reference.DatasetId == datasetId).Select(reference => reference.Binding);
        foreach (var node in document.Nodes)
        {
            foreach (var (property, binding) in node.DataBindings)
                if (binding.DatasetId == datasetId) yield return new(node.Id, "DataBinding", property, Binding: binding.Binding);
            if (node.Repeater is { } repeater && repeater.DatasetId == datasetId)
            {
                var source = repeater.UseParentItem ? null : repeater.Items with { ExpectedType = DataExpectedType.Array };
                yield return new(node.Id, "Collection", Binding: source);
                foreach (var binding in repeater.Bindings)
                    yield return new(binding.NodeId, "ItemBinding", binding.Property, Binding: source is null ? null : binding.Binding, ItemSource: source);
                if (repeater.ItemKey is { } key)
                    yield return new(node.Id, "ItemKey", key, Binding: source is null ? null : new DataBinding([new DataProperty(key)]), ItemSource: source);
                if (repeater.View is { } view)
                {
                    foreach (var binding in view.SearchFields)
                        yield return new(node.Id, "SearchField", Binding: source is null ? null : binding, ItemSource: source);
                    foreach (var sort in view.Sort)
                        yield return new(node.Id, "SortField", Binding: source is null ? null : sort.Binding, ItemSource: source);
                    if (view.GroupBy is { } group)
                        yield return new(node.Id, "GroupField", Binding: source is null ? null : group, ItemSource: source);
                }
            }
            foreach (var (property, expression) in node.PrototypeBindings)
                foreach (var binding in Reads(expression))
                    yield return new(node.Id, FigVam.Domain.Components.ComponentParameterDataBindings.IsParameter(property) ? "ComponentParameterBinding" : "PrototypeBinding", property, Binding: binding);
            if (node.Repeater?.View?.Filter is { } filter)
                foreach (var binding in Reads(filter))
                    yield return new(node.Id, "CollectionFilter", Binding: binding);
        }
        foreach (var scenario in document.Scenarios)
        foreach (var action in PrototypeBehavior.AllActions(scenario.Actions))
        {
            if (action is SelectDataset select && select.DatasetId == datasetId)
                yield return new(scenario.NodeId, "SelectDataset", ScenarioId: scenario.Id);
            IEnumerable<BehaviorExpression> expressions = action switch
            {
                SetVariable s => [s.Expression],
                SetDemoValue { Expression: { } e } => [e],
                ConditionalAction c => [c.Condition],
                CollectionAction c => c.MutationExpressions()
                    .Concat(c.Expression is { } e ? [e] : Array.Empty<BehaviorExpression>())
                    .Concat(c.View?.Filter is { } filter ? [filter] : Array.Empty<BehaviorExpression>()),
                _ => []
            };
            foreach (var expression in expressions)
            foreach (var binding in Reads(expression))
                yield return new(scenario.NodeId, "Scenario", ScenarioId: scenario.Id, Binding: binding);
        }

        // Item expressions have no dataset ID of their own. Resolve the authored
        // collection scope, including component definitions reused in several collections.
        foreach (var reference in FindItemReferences(document, datasetId).Distinct())
            yield return reference;
    }

    private sealed record ItemSource(Guid DatasetId, DataBinding? RootArray);
    private sealed record ItemScope(ItemSource Current, ItemSource? Parent);

    private static IEnumerable<DatasetReference> FindItemReferences(DocumentStructure document, Guid datasetId)
    {
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var screens = document.Screens.ToDictionary(s => s.Id);
        var scenarios = document.Scenarios.ToLookup(s => s.NodeId);
        var pending = new Queue<(Guid NodeId, ItemScope Scope)>();
        var visited = new HashSet<(Guid NodeId, ItemScope Scope)>();
        var collections = new HashSet<(Guid NodeId, ItemScope Scope)>();
        var result = new List<DatasetReference>();

        void Read(Guid nodeId, string kind, BehaviorExpression expression, ItemScope scope,
            string? property = null, Guid? scenarioId = null)
        {
            foreach (var item in BehaviorExpressions.Descendants(expression).OfType<BehaviorItemReference>())
            {
                var source = item.Parent ? scope.Parent : scope.Current;
                if (source is null || source.DatasetId != datasetId) continue;
                // The public ItemSource contract represents one root-relative array.
                // Nested parent-relative arrays cannot be expressed as that path.
                // Still report their dependency, without a misleading root diagnostic.
                result.Add(new(nodeId, kind, property, scenarioId,
                    source.RootArray is null ? null : item.Binding, source.RootArray));
            }
        }

        void EnterCollection(NodeStructure owner, ItemScope? outer)
        {
            var repeater = owner.Repeater!;
            if (repeater.UseParentItem && outer is null) return;
            var source = repeater.UseParentItem
                ? new ItemSource(outer!.Current.DatasetId, null)
                : new ItemSource(repeater.DatasetId, repeater.Items);
            var scope = new ItemScope(source, outer?.Current);
            if (!collections.Add((owner.Id, scope))) return;
            if (repeater.View?.Filter is { } filter)
                Read(owner.Id, "CollectionFilter", filter, scope);
            // The empty view and group header do not introduce a record scope.
            pending.Enqueue((repeater.TemplateNodeId, scope));
        }

        // Every root-relative source is independently discoverable, including
        // definitions not currently placed on a screen. Nested parent references
        // are additionally discovered when entering from their outer template.
        foreach (var owner in document.Nodes.Where(n => n.Repeater is { UseParentItem: false }))
            EnterCollection(owner, null);

        while (pending.TryDequeue(out var entry))
        {
            if (!visited.Add(entry) || !nodes.TryGetValue(entry.NodeId, out var node)) continue;
            var scope = entry.Scope;
            foreach (var (property, expression) in node.PrototypeBindings)
                Read(node.Id, FigVam.Domain.Components.ComponentParameterDataBindings.IsParameter(property)
                    ? "ComponentParameterBinding" : "PrototypeBinding", expression, scope, property);

            foreach (var scenario in scenarios[node.Id])
            foreach (var action in PrototypeBehavior.AllActions(scenario.Actions))
            {
                // An overlay opened from a record carries its captured item.
                if (action is OpenOverlay overlay && screens.TryGetValue(overlay.ScreenId, out var screen))
                    foreach (var root in screen.ChildIds) pending.Enqueue((root, scope));
                IEnumerable<BehaviorExpression> expressions = action switch
                {
                    SetVariable s => [s.Expression],
                    SetDemoValue { Expression: { } e } => [e],
                    ConditionalAction c => [c.Condition],
                    CollectionAction c => c.MutationExpressions()
                        .Concat(c.Expression is { } e ? [e] : Array.Empty<BehaviorExpression>()),
                    _ => []
                };
                foreach (var expression in expressions)
                    Read(node.Id, "Scenario", expression, scope, scenarioId: scenario.Id);
            }

            // A nested repeater owner still has the outer context; its item
            // template receives the new context instead of inheriting this one.
            if (node.Repeater is not null) EnterCollection(node, scope);
            else foreach (var child in node.ChildIds) pending.Enqueue((child, scope));
            if (instances.TryGetValue(node.Id, out var instance) &&
                definitions.TryGetValue(instance.DefinitionId, out var definition))
                pending.Enqueue((definition.RootNodeId, scope));
        }
        return result;
    }
}
