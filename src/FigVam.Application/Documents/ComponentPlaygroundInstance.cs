using System.Security.Cryptography;
using System.Text;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

// Clone a saved instance's authored subtree into the experiment, never detach
// or modify its original anchor. Definition dependencies stay shared and immutable.
internal static class ComponentPlaygroundInstance
{
    internal sealed record Result(string Code, DocumentStructure? Document = null);

    internal static Guid TemporaryId(Guid anchorId, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{anchorId:D}:playground:{key}")).AsSpan(0, 16));

    internal sealed record CopiedTree(NodeStructure[] Nodes, ComponentInstance[] Instances, IReadOnlyDictionary<Guid, Guid> Ids);
    internal sealed record CopyResult(string Code, CopiedTree? Tree = null);

    internal static CopyResult CopyTree(DocumentStructure source, Guid rootId, Guid anchorId)
    {
        var nodes = source.Nodes.ToDictionary(n => n.Id);
        var reachable = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(rootId);
        while (pending.TryPop(out var id))
        {
            if (!nodes.TryGetValue(id, out var node) || !reachable.Add(id))
                return new("INVALID_PLAYGROUND_SOURCE");
            foreach (var child in node.ChildIds) pending.Push(child);
        }
        if (source.Scenarios.Any(s => reachable.Contains(s.NodeId)))
            return new("PLAYGROUND_SCENARIOS_NOT_SUPPORTED");
        var ids = reachable.ToDictionary(id => id, id => id == rootId ? anchorId : TemporaryId(anchorId, id.ToString("D")));
        Guid Local(Guid id) => ids.TryGetValue(id, out var mapped) ? mapped
            : throw new InvalidOperationException("A reference escapes the source subtree.");
        try
        {
            return new("OK", new(ScreenDuplication.CopyNodes(source, reachable, Local),
                ScreenDuplication.CopyInstances(source, reachable, Local), ids));
        }
        catch (InvalidOperationException) { return new("INVALID_PLAYGROUND_SOURCE"); }
    }

    internal static Result Create(DocumentStructure source, ComponentDefinition definition, NodeStructure root,
        ComponentInstance existing, Guid anchorId, PageStructure page, ScreenStructure screen,
        ComponentPlaygroundStart configuration, IReadOnlyDictionary<Guid, ComponentValue> overrides, INodeProfile profile)
    {
        var copied = CopyTree(source, existing.NodeId, anchorId);
        if (copied.Tree is not { } tree) return new(copied.Code);
        try
        {
            var copiedNodes = tree.Nodes;
            var anchor = ComponentVisualProjection.CreateAnchor(definition, root, profile, anchorId,
                copiedNodes.Single(n => n.Id == anchorId));
            var copiedInstances = tree.Instances;
            var effectiveOverrides = configuration.IgnoreSourceOverrides
                ? new Dictionary<Guid, ComponentValue>() : existing.ParameterOverrides.ToDictionary(p => p.Key, p => p.Value);
            foreach (var pair in overrides) effectiveOverrides[pair.Key] = pair.Value;
            return new("OK", source with
            {
                Pages = [.. source.Pages, page],
                Screens = [.. source.Screens, screen],
                Nodes = [.. source.Nodes, .. copiedNodes.Select(n => n.Id == anchorId ? anchor : n)],
                ComponentInstances = [.. source.ComponentInstances, .. copiedInstances.Select(i => i.NodeId == anchorId
                    ? i with { VariantId = configuration.VariantId, ParameterOverrides = effectiveOverrides } : i)]
            });
        }
        catch (InvalidOperationException)
        {
            return new("INVALID_PLAYGROUND_SOURCE");
        }
    }
}
