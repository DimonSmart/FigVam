using FigVam.Domain.Preview;

namespace FigVam.Domain.Documents;

// Contexts are lexical aliases for existing typed sources, not runtime variables.
// The persisted declaration uses the existing binding command and journal.
public static class BindingContexts
{
    public const string Property = "context";

    public sealed record Resolved(Guid OwnerId, BehaviorExpression Source);
    private sealed record Scope(Guid Id, Resolved? Context);

    public static IReadOnlyDictionary<Guid, Resolved> Resolve(DocumentStructure document, INodeProfile profile)
    {
        var result = new Dictionary<Guid, Resolved>();
        if (!document.Nodes.Any(n => n.PrototypeBindings.ContainsKey(Property))) return result;
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var roots = document.ComponentDefinitions.Select(d => d.RootNodeId).ToHashSet();
        var owners = new Dictionary<Guid, Guid>();
        var datasets = document.Datasets.Select(d => d.Id).ToHashSet();
        var itemSources = DocumentBehaviorValidator.ItemContextSources(document);
        void Visit(Guid id, Scope scope)
        {
            if (!nodes.TryGetValue(id, out var node) || owners.ContainsKey(id)) return;
            if (roots.Contains(id)) scope = new(id, null);
            owners.Add(id, scope.Id);
            var context = scope.Context;
            if (node.PrototypeBindings.TryGetValue(Property, out var declaration))
            {
                if (!profile.CanContainChildren(node.Kind))
                    throw Error(id, "Binding Context requires a container.");
                var resolved = Rewrite(declaration, context, id);
                var binding = resolved switch
                {
                    BehaviorDatasetReference { Filter: null } d when datasets.Contains(d.DatasetId) => d.Binding,
                    BehaviorItemReference i when itemSources.Contains(id) => i.Binding,
                    BehaviorCollectionReference { Field: CollectionStateField.SelectedItem, SelectedItemBinding: { } b, Scope: null, SortField: null } c
                        when nodes.GetValueOrDefault(c.RepeaterId)?.Repeater is { ItemKey: not null, View.Selection: CollectionSelectionMode.Single } => b,
                    _ => throw Error(id, "Context requires an existing Dataset, Current Item or Single SelectedItem object source.")
                };
                if (binding.Operation != DataOperation.Value || binding.ExpectedType != DataExpectedType.Object || DataBindingEvaluator.Validate(binding) is not null)
                    throw Error(id, "Context source requires a typed object path.");
                context = new(id, resolved);
            }
            if (context is not null) result.Add(id, context);
            foreach (var child in node.ChildIds)
            {
                var inherited = context;
                if (node.Repeater is { } repeater && context?.Source is BehaviorItemReference item)
                    inherited = child == repeater.TemplateNodeId
                        ? context with { Source = item with { ContextAncestorDepth = item.ContextAncestorDepth + 1 } }
                        : null;
                Visit(child, new(scope.Id, inherited));
            }
        }
        foreach (var screen in document.Screens)
            foreach (var root in screen.ChildIds) Visit(root, new(screen.Id, null));
        foreach (var root in roots) Visit(root, new(root, null));
        foreach (var (id, context) in result)
            if (context.Source is BehaviorCollectionReference collection &&
                (!owners.TryGetValue(collection.RepeaterId, out var owner) || owner != owners[id]))
                throw Error(id, "SelectedItem context must reference a collection in its own screen or component definition.");
        return result;
    }

    public static DocumentStructure Compile(DocumentStructure document, INodeProfile profile)
    {
        if (!document.Nodes.Any(n => n.PrototypeBindings.ContainsKey(Property))) return document;
        var contexts = Resolve(document, profile);
        BehaviorExpression Expression(BehaviorExpression expression, Guid id) =>
            Rewrite(expression, contexts.GetValueOrDefault(id), id);
        PreviewAction Action(PreviewAction action, Guid id) => action switch
        {
            SetVariable a => a with { Expression = Expression(a.Expression, id) },
            SetDemoValue { Expression: { } e } a => a with { Expression = Expression(e, id) },
            ConditionalAction a => a with { Condition = Expression(a.Condition, id),
                ThenActions = a.ThenActions.Select(child => Action(child, id)).ToArray(),
                ElseActions = a.ElseActions.Select(child => Action(child, id)).ToArray() },
            CollectionAction a => a with
            {
                Expression = a.Expression is { } e ? Expression(e, id) : null,
                BeforeKey = a.BeforeKey is { } before ? Expression(before, id) : null,
                DestinationParentKey = a.DestinationParentKey is { } parent ? Expression(parent, id) : null,
                Changes = a.Changes?.Select(change => change with { Expression = Expression(change.Expression, id) }).ToArray()
            },
            _ => action
        };
        return document with
        {
            Nodes = document.Nodes.Select(node => node.PrototypeBindings.Count == 0 ? node : node with
            {
                PrototypeBindings = node.PrototypeBindings.Remove(Property).SetItems(node.PrototypeBindings
                    .Where(p => p.Key != Property).Select(p => new KeyValuePair<string, BehaviorExpression>(p.Key, Expression(p.Value, node.Id))))
            }).ToArray(),
            Scenarios = document.Scenarios.Select(s => s with { Actions = s.Actions.Select(a => Action(a, s.NodeId)).ToArray() }).ToArray()
        };
    }

    private static BehaviorExpression Rewrite(BehaviorExpression expression, Resolved? context, Guid nodeId)
    {
        _ = BehaviorExpressions.Descendants(expression);
        BehaviorExpression Visit(BehaviorExpression value) => value switch
        {
            BehaviorItemReference { UseBindingContext: true } relative => Expand(relative),
            BehaviorUnary u => u with { Operand = Visit(u.Operand) },
            BehaviorBinary b => b with { Left = Visit(b.Left), Right = Visit(b.Right) },
            BehaviorIf i => i with { Condition = Visit(i.Condition), Then = Visit(i.Then), Else = Visit(i.Else) },
            _ => value
        };
        BehaviorExpression Expand(BehaviorItemReference relative)
        {
            if (context is null || relative.Parent)
                throw Error(nodeId, "A relative binding requires the nearest explicit Binding Context.");
            DataBinding Join(DataBinding prefix)
            {
                var binding = relative.Binding with { Path = [.. prefix.Path, .. relative.Binding.Path] };
                if (DataBindingEvaluator.Validate(binding) is { } invalid) throw Error(nodeId, invalid.Message);
                return binding;
            }
            return context.Source switch
            {
                BehaviorDatasetReference data => data with { Binding = Join(data.Binding), BindingContextOwnerId = context.OwnerId },
                BehaviorItemReference item => item with { Binding = Join(item.Binding), BindingContextOwnerId = context.OwnerId },
                BehaviorCollectionReference { SelectedItemBinding: { } binding } selected => selected with
                    { SelectedItemBinding = Join(binding), BindingContextOwnerId = context.OwnerId },
                _ => throw Error(nodeId, "Invalid Binding Context source.")
            };
        }
        return Visit(expression);
    }

    private static BehaviorEvaluationException Error(Guid nodeId, string message) =>
        new("INVALID_BINDING_CONTEXT", message, nodeId, Property);
}
