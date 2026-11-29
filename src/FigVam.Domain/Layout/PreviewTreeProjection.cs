using System.Collections.Immutable;
using System.Security.Cryptography;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Layout;

// A transient, screen-local tree. Occurrences have deterministic IDs so
// paginated layout, headless capture and live Preview see the same tree.
public static class PreviewTreeProjection
{
    public static DocumentStructure Expand(DocumentStructure document, Guid screenId, INodeProfile profile,
        Guid? datasetId, TokenTheme theme, List<LayoutDiagnostic> diagnostics)
    {
        if (document.ComponentInstances.Count == 0 && !document.Nodes.Any(n => n.Repeater is not null))
            return document;
        var screen = document.Screens.Single(s => s.Id == screenId);
        var original = document.Nodes.ToImmutableDictionary(n => n.Id);
        var instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var model = new ComponentModel(document, document.ComponentDefinitions, document.ComponentInstances,
            document.Tokens, document.Assets.Select(a => a.Id).ToArray());
        var resolved = new Dictionary<Guid, ResolvedComponent>();
        var definitionMembers = new Dictionary<Guid, HashSet<Guid>>();
        var evaluated = new Dictionary<Guid, NodeRepeaterResult>();
        var result = new Dictionary<Guid, NodeStructure>();
        var styles = new DesignStyleResolver(document, profile);
        var changed = false;
        var work = 0;

        try
        {
            var roots = screen.ChildIds.Select(id => Visit(id, original, static id => id, 1)).ToArray();
            return changed ? document with
            {
                Screens = [screen with { ChildIds = roots }],
                Nodes = result.Values.ToArray()
            } : document;
        }
        catch (ProjectionLimit)
        {
            diagnostics.Add(new("PREVIEW_EXPANSION_LIMIT", screenId, "childIds", "The expanded preview exceeds the supported tree limits."));
            return document;
        }

        void Check(int depth)
        {
            if (++work > DataBindingEvaluator.MaxRepeaterWork || depth > DocumentStructureLimits.MaxTreeDepth)
                throw new ProjectionLimit();
        }

        Guid Derived(Guid scope, Guid source, int index)
        {
            Span<byte> bytes = stackalloc byte[36];
            scope.TryWriteBytes(bytes);
            source.TryWriteBytes(bytes[16..]);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes[32..], index);
            var id = new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
            if (id == Guid.Empty || id == screenId || original.ContainsKey(id)) throw new ProjectionLimit();
            return id;
        }

        void Add(NodeStructure node)
        {
            if (!result.TryAdd(node.Id, node)) throw new ProjectionLimit();
        }

        NodeStructure Effective(NodeStructure node)
        {
            if (node.Properties.ContainsKey("textStyle") || node.Properties.ContainsKey("borderStyle") ||
                node.Properties.ContainsKey("typography"))
            {
                try { node = node with { Properties = node.Properties.SetItems(styles.EffectiveNode(node, theme)) }; }
                catch (DesignStyleException error)
                { diagnostics.Add(new(error.Code, node.Id, error.Field, error.Message)); }
            }
            foreach (var (property, binding) in node.DataBindings)
            {
                var value = NodeDataBindingEvaluator.Evaluate(document, node, property,
                    datasetId is { } selected ? binding with { DatasetId = selected } : binding, profile);
                if (value.Value is { } propertyValue) node = node with { Properties = node.Properties.SetItem(property, propertyValue) };
                if (value.Diagnostic is { } error) diagnostics.Add(new(error.Code, node.Id, property, error.Message));
            }
            return node;
        }

        Guid Visit(Guid sourceId, ImmutableDictionary<Guid, NodeStructure> context, Func<Guid, Guid> map, int depth)
        {
            Check(depth);
            var source = context[sourceId];
            var id = map(sourceId);
            if (instances.TryGetValue(sourceId, out var instance))
            {
                changed = true;
                var definition = definitions[instance.DefinitionId];
                if (!resolved.TryGetValue(sourceId, out var component))
                    resolved[sourceId] = component = ComponentOperations.ResolveValidated(model, sourceId);
                if (!definitionMembers.TryGetValue(definition.Id, out var members))
                    definitionMembers[definition.Id] = members = ComponentValidator.Descendants(original, definition.RootNodeId);
                foreach (var member in component.Nodes)
                    if (members.Contains(member.Id)) context = context.SetItem(member.Id, member);
                var supplied = instance.SlotContent.Values.SelectMany(ids => ids).ToHashSet();
                var root = context[definition.RootNodeId];
                context = context.SetItem(root.Id, root with
                {
                    ChildIds = [.. root.ChildIds, .. source.ChildIds.Where(child => !supplied.Contains(child))],
                    Properties = root.Properties.SetItems(source.Properties.Where(property =>
                        !definition.Bindings.Any(binding => binding.NodeId == root.Id && binding.Property == property.Key)))
                });
                return Visit(root.Id, context, child => child == root.Id ? id :
                    members.Contains(child) ? Derived(id, child, 0) : map(child), depth + 1);
            }

            IReadOnlyList<Guid> children;
            if (source.Repeater is { } config)
            {
                changed = true;
                if (!evaluated.TryGetValue(sourceId, out var evaluation))
                    evaluated[sourceId] = evaluation = NodeRepeaterEvaluator.Evaluate(document, original[sourceId],
                        datasetId is { } selected ? config with { DatasetId = selected } : config, profile);
                if (evaluation.Diagnostic is { } diagnostic)
                {
                    diagnostics.Add(new(diagnostic.Code, id, "repeater", diagnostic.Message));
                    children = [];
                }
                else if (evaluation.EmptyViewNodeId is not null)
                    children = [CopyOccurrence(id, 0, evaluation.EmptyViewNodes, [], depth + 1)];
                else
                    children = evaluation.Items!.Select((item, index) =>
                        CopyOccurrence(id, index, evaluation.TemplateNodes, item, depth + 1)).ToArray();
            }
            else children = source.ChildIds.Select(child => Visit(child, context, map, depth + 1)).ToArray();

            var projected = Effective(source with { Id = id, ChildIds = children, Repeater = null });
            Add(projected);
            return id;
        }

        Guid CopyOccurrence(Guid owner, int index, IReadOnlyList<ExpandedRepeaterNode> nodes,
            IReadOnlyList<RepeaterPropertyValue> bindings, int depth)
        {
            var byId = nodes.ToDictionary(n => n.Id);
            var scope = Derived(owner, owner, index + 1);
            var ids = nodes.ToDictionary(n => n.Id, n => Derived(scope, n.SourceNodeId, n.Id));
            var overrides = new Dictionary<int, List<RepeaterPropertyValue>>();
            foreach (var binding in bindings)
            {
                var target = nodes.FirstOrDefault(n => n.BindingNodeId == binding.NodeId ||
                    n.InstancePath.Count == 0 && n.SourceNodeId == binding.NodeId)
                    ?? nodes.First(n => n.SourceNodeId == binding.NodeId);
                if (!overrides.TryGetValue(target.Id, out var values)) overrides[target.Id] = values = [];
                values.Add(binding);
            }
            Guid Copy(int occurrence, int level)
            {
                Check(level);
                var expanded = byId[occurrence];
                var source = original[expanded.SourceNodeId];
                var children = expanded.ChildIds.Select(child => Copy(child, level + 1)).ToArray();
                var node = Effective(source with
                {
                    Id = ids[occurrence], Kind = expanded.Kind, ChildIds = children, Repeater = null,
                    Properties = expanded.Properties.ToImmutableSortedDictionary(StringComparer.Ordinal)
                });
                if (overrides.TryGetValue(occurrence, out var values))
                    node = node with { Properties = node.Properties.SetItems(values.Select(v =>
                        new KeyValuePair<string, NodePropertyValue>(v.Property, v.Value))) };
                Add(node);
                return node.Id;
            }
            return Copy(nodes[0].Id, depth);
        }
    }

    private sealed class ProjectionLimit : Exception { }
}
