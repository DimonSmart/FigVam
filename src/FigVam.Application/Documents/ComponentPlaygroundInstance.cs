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

    internal static Result Create(DocumentStructure source, ComponentDefinition definition, NodeStructure root,
        ComponentInstance existing, Guid anchorId, PageStructure page, ScreenStructure screen,
        ComponentPlaygroundStart configuration, IReadOnlyDictionary<Guid, ComponentValue> overrides, INodeProfile profile)
    {
        var nodes = source.Nodes.ToDictionary(n => n.Id);
        var reachable = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(existing.NodeId);
        while (pending.TryPop(out var id))
        {
            if (!nodes.TryGetValue(id, out var node) || !reachable.Add(id))
                return new("INVALID_PLAYGROUND_SOURCE");
            foreach (var child in node.ChildIds) pending.Push(child);
        }
        // Until scoped authored behavior is supported, a cloned source subtree
        // must not silently lose its own scenarios.
        if (source.Scenarios.Any(s => reachable.Contains(s.NodeId)))
            return new("PLAYGROUND_SCENARIOS_NOT_SUPPORTED");
        Guid Local(Guid id) => reachable.Contains(id)
            ? id == existing.NodeId ? anchorId : TemporaryId(anchorId, id.ToString("D"))
            : throw new InvalidOperationException("A reference escapes the source instance.");
        try
        {
            var copiedNodes = ScreenDuplication.CopyNodes(source, reachable, Local);
            var anchor = ComponentVisualProjection.CreateAnchor(definition, root, profile, anchorId,
                copiedNodes.Single(n => n.Id == anchorId));
            var copiedInstances = ScreenDuplication.CopyInstances(source, reachable, Local);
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
