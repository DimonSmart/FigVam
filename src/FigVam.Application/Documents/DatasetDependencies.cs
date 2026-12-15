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
    }
}
