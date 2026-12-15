using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record DatasetReference(Guid NodeId, string Kind, string? Property = null, Guid? ScenarioId = null, DataBinding? Binding = null);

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
                yield return new(node.Id, "Collection", Binding: repeater.UseParentItem ? null : repeater.Items with { ExpectedType = DataExpectedType.Array });
            foreach (var (property, expression) in node.PrototypeBindings)
                foreach (var binding in Reads(expression))
                    yield return new(node.Id, "PrototypeBinding", property, Binding: binding);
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
