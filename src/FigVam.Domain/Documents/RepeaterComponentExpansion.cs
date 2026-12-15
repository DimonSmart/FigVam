using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using System.Collections.Immutable;

namespace FigVam.Domain.Documents;

// IDs and child IDs are occurrence indexes within this result, never document IDs.
public sealed record ExpandedRepeaterNode(int Id, Guid SourceNodeId, Guid? BindingNodeId,
    IReadOnlyList<Guid> InstancePath, string Kind, IReadOnlyDictionary<string, NodePropertyValue> Properties,
    IReadOnlyList<int> ChildIds)
{
    public IReadOnlyDictionary<(Guid InstanceId, Guid NodeId, string Property), PreviewPropertyOrigin> PropertyOrigins { get; init; } =
        new Dictionary<(Guid InstanceId, Guid NodeId, string Property), PreviewPropertyOrigin>();
}

internal static class RepeaterComponentExpansion
{
    internal static (IReadOnlyList<ExpandedRepeaterNode> Nodes, DataDiagnostic? Diagnostic) Expand(
        DocumentStructure document, Guid root)
    {
        var nodes = document.Nodes.ToImmutableDictionary(n => n.Id);
        var instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var model = new ComponentModel(document, document.ComponentDefinitions, document.ComponentInstances, document.Tokens, document.Assets.Select(a => a.Id).ToArray());
        var output = new List<ExpandedRepeaterNode>();
        var resolvedInstances = new Dictionary<Guid, ResolvedComponent>();
        var children = new List<List<int>>();
        var pending = new Stack<(Guid Id, ImmutableDictionary<Guid, NodeStructure> Context, Guid[] Path, int Parent, Guid? Binding)>();
        pending.Push((root, nodes, [], -1, null));
        var work = 0;
        DataDiagnostic Limit() => new("DATA_REPEATER_LIMIT", "Component expansion exceeds the shared repeater work budget.");
        while (pending.TryPop(out var frame))
        {
            if (++work > DataBindingEvaluator.MaxRepeaterWork) return ([], Limit());
            var node = frame.Context[frame.Id];
            if (instances.TryGetValue(node.Id, out var instance))
            {
                work += frame.Path.Length + 1;
                if (work > DataBindingEvaluator.MaxRepeaterWork) return ([], Limit());
                var definition = definitions[instance.DefinitionId];
                // Bound the resolver's materialization before allocating any definition subtree.
                var seen = new HashSet<Guid>(); var scan = new Stack<Guid>(); scan.Push(definition.RootNodeId);
                foreach (var content in instance.SlotContent.Values.SelectMany(ids => ids)) scan.Push(content);
                while (scan.TryPop(out var id))
                {
                    if (!seen.Add(id)) continue;
                    if (seen.Count + work > DataBindingEvaluator.MaxRepeaterWork) return ([], Limit());
                    foreach (var child in nodes[id].ChildIds) scan.Push(child);
                }
                work += seen.Count;
                if (!resolvedInstances.TryGetValue(node.Id, out var resolved))
                    resolvedInstances[node.Id] = resolved = ComponentOperations.ResolveValidated(model, node.Id);
                var context = frame.Context;
                var definitionIds = ComponentValidator.Descendants(nodes, definition.RootNodeId);
                foreach (var item in resolved.Nodes)
                    context = context.SetItem(item.Id, definitionIds.Contains(item.Id) ? item : frame.Context[item.Id]);
                var supplied = instance.SlotContent.Values.SelectMany(ids => ids).ToHashSet();
                var resolvedRoot = context[definition.RootNodeId];
                context = context.SetItem(definition.RootNodeId, resolvedRoot with
                {
                    ChildIds = [.. resolvedRoot.ChildIds, .. node.ChildIds.Where(id => !supplied.Contains(id))],
                    Properties = resolvedRoot.Properties.SetItems(node.Properties.Where(property =>
                        !definition.Bindings.Any(binding => binding.NodeId == resolvedRoot.Id && binding.Property == property.Key)))
                });
                pending.Push((definition.RootNodeId, context, [.. frame.Path, node.Id], frame.Parent, frame.Binding ?? node.Id));
                continue;
            }
            var index = output.Count;
            children.Add([]);
            if (frame.Parent >= 0) children[frame.Parent].Add(index);
            var propertyOrigins = new Dictionary<(Guid InstanceId, Guid NodeId, string Property), PreviewPropertyOrigin>();
            foreach (var instanceId in frame.Path)
            {
                var componentOwner = instances[instanceId];
                var definition = definitions[componentOwner.DefinitionId];
                if (!resolvedInstances.TryGetValue(instanceId, out var component))
                    resolvedInstances[instanceId] = component = ComponentOperations.ResolveValidated(model, instanceId);
                foreach (var binding in definition.Bindings.Where(item => item.NodeId == node.Id))
                {
                    var parameter = definition.Parameters.Single(item => item.Id == binding.ParameterId);
                    var source = component.ParameterSources[binding.ParameterId];
                    var overrideKind = source.Source == "override" ? "; override=saved" : "";
                    var variantChain = new List<Guid>();
                    var variantId = componentOwner.VariantId;
                    while (variantId is Guid currentVariant)
                    {
                        variantChain.Add(currentVariant);
                        variantId = definition.Variants.Single(item => item.Id == currentVariant).BaseVariantId;
                    }
                    propertyOrigins[(instanceId, node.Id, binding.Property)] = new("componentParameter",
                        definition.Id, parameter.Name, binding.ParameterId, source.VariantId,
                        $"resolution={source.Source}{overrideKind}" + (variantChain.Count == 0 ? "" : $"; variantChain={string.Join(',', variantChain)}"),
                        variantChain.Count == 0 ? null : variantChain);
                }
            }
            output.Add(new(index, node.Id, frame.Binding, frame.Path, node.Kind, node.Properties, children[index])
            { PropertyOrigins = propertyOrigins });
            // A nested repeater owns its own template and empty-view scopes.
            if (node.Repeater is not null) continue;
            foreach (var child in node.ChildIds.Reverse()) pending.Push((child, frame.Context, frame.Path, index, null));
        }
        return (output, null);
    }
}
