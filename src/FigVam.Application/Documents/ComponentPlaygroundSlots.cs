using System.Collections.Immutable;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

internal static class ComponentPlaygroundSlots
{
    internal static DocumentStructure? Apply(DocumentStructure source, DocumentStructure projected, ComponentDefinition definition,
        ComponentInstance? existing, Guid anchorId, IReadOnlyDictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>> edits, INodeProfile profile)
    {
        var anchor = projected.Nodes.Single(n => n.Id == anchorId);
        var instance = projected.ComponentInstances.Single(i => i.NodeId == anchorId);
        var saved = existing?.SlotContent ?? new Dictionary<Guid, IReadOnlyList<Guid>>();
        var savedIds = saved.Values.SelectMany(ids => ids).ToHashSet();
        Guid SourceId(Guid id) => ComponentPlaygroundInstance.TemporaryId(anchorId, id.ToString("D"));
        Guid DemoId(Guid id) => ComponentPlaygroundInstance.TemporaryId(anchorId, "slot:" + id.ToString("D"));
        var newNodes = new List<NodeStructure>();
        var newInstances = new List<ComponentInstance>();
        var used = new HashSet<Guid>();
        var slotContent = new Dictionary<Guid, IReadOnlyList<Guid>>();
        var originalNodes = source.Nodes.ToDictionary(n => n.Id);
        var definitions = source.ComponentDefinitions.ToDictionary(d => d.Id);
        var sourceInstances = source.ComponentInstances.ToDictionary(i => i.NodeId);

        // A definition inserted into a slot must not recursively depend on
        // the experiment's own definition (including via control templates).
        bool DependsOnRoot(Guid id, HashSet<Guid> seen)
        {
            if (id == definition.Id) return true;
            if (!seen.Add(id) || !definitions.TryGetValue(id, out var child)) return false;
            var pending = new Stack<Guid>();
            pending.Push(child.RootNodeId);
            var visited = new HashSet<Guid>();
            while (pending.TryPop(out var nodeId))
            {
                if (!visited.Add(nodeId) || !originalNodes.TryGetValue(nodeId, out var node)) continue;
                if (sourceInstances.TryGetValue(nodeId, out var nested) && DependsOnRoot(nested.DefinitionId, seen)) return true;
                foreach (var dependency in ControlTemplateDocument.Dependencies(node.ControlTemplate).Concat(TabControlDocument.TemplateDependencies(node.TabControl)))
                    if (DependsOnRoot(dependency, seen)) return true;
                foreach (var descendant in node.ChildIds) pending.Push(descendant);
            }
            return false;
        }
        foreach (var slot in definition.Slots)
        {
            var items = edits.GetValueOrDefault(slot.Id) ??
                (saved.GetValueOrDefault(slot.Id) ?? []).Select(id => new ComponentPlaygroundSlotItem(id, "Source")).ToArray();
            var children = new List<Guid>();
            foreach (var item in items)
            {
                if (!used.Add(item.ItemId) || used.Count > 64) return null;
                if (item.Kind == "Source")
                {
                    if (!savedIds.Contains(item.ItemId) || item.Text is not null || item.Width is not null || item.Height is not null ||
                        item.AssetId is not null || item.DefinitionId is not null || item.VariantId is not null) return null;
                    children.Add(SourceId(item.ItemId));
                    continue;
                }
                var id = DemoId(item.ItemId);
                if (item.Kind == "Component")
                {
                    if (item.DefinitionId is not Guid childId || !definitions.TryGetValue(childId, out var child) ||
                        child.ControlTemplate is not null || source.Nodes.Any(n => TabControlDocument.TemplateDependencies(n.TabControl).Contains(childId)) ||
                        DependsOnRoot(childId, []) || item.Text is not null || item.AssetId is not null || item.Width is not null || item.Height is not null ||
                        item.VariantId is Guid variant && !child.Variants.Any(v => v.Id == variant))
                        return null;
                    var childRoot = originalNodes[child.RootNodeId];
                    newNodes.Add(ComponentVisualProjection.CreateAnchor(child, childRoot, profile, id));
                    newInstances.Add(new(id, childId, item.VariantId, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()));
                }
                else
                {
                    if (item.DefinitionId is not null || item.VariantId is not null || !profile.IsKnownKind(item.Kind)) return null;
                    var properties = ImmutableSortedDictionary<string, NodePropertyValue>.Empty.WithComparers(StringComparer.Ordinal);
                    switch (item.Kind)
                    {
                        case "Text":
                            if (item.AssetId is not null || item.Width is not null || item.Height is not null) return null;
                            properties = properties.Add("text", new NodeStringValue(item.Text ?? "Sample text"));
                            break;
                        case "Frame":
                            if (item.AssetId is not null || item.Text is not null) return null;
                            properties = properties.Add("width", new NodeNumberValue(item.Width ?? 120))
                                .Add("height", new NodeNumberValue(item.Height ?? 60));
                            break;
                        case "Image":
                            if (item.AssetId is not Guid assetId || !source.Assets.Any(a => a.Id == assetId) ||
                                item.Text is not null || item.Width is not null || item.Height is not null) return null;
                            properties = properties.Add("asset", new NodeAssetValue(assetId));
                            break;
                        default: return null;
                    }
                    newNodes.Add(new(id, item.Kind, []) { Name = "Playground " + item.Kind, Properties = properties });
                }
                children.Add(id);
            }
            if (children.Count > 0) slotContent[slot.Id] = children.ToArray();
        }
        // Remove only copied assigned subtrees that are no longer used. Keep
        // unassigned authored children and all original document nodes intact.
        var retained = slotContent.Values.SelectMany(ids => ids).ToHashSet();
        var copyNodes = projected.Nodes.ToDictionary(n => n.Id);
        var deleted = new HashSet<Guid>();
        var removed = new Stack<Guid>(savedIds.Select(SourceId).Where(id => !retained.Contains(id)));
        while (removed.TryPop(out var id))
            if (deleted.Add(id) && copyNodes.TryGetValue(id, out var node))
                foreach (var child in node.ChildIds) removed.Push(child);
        var assigned = savedIds.Select(SourceId).ToHashSet();
        var childIds = anchor.ChildIds.Where(id => !assigned.Contains(id)).Concat(slotContent.Values.SelectMany(ids => ids)).ToArray();
        return projected with
        {
            Nodes = [.. projected.Nodes.Where(n => !deleted.Contains(n.Id)).Select(n => n.Id == anchorId ? n with { ChildIds = childIds } : n), .. newNodes],
            ComponentInstances = [.. projected.ComponentInstances.Where(i => !deleted.Contains(i.NodeId)).Select(i =>
                i.NodeId == anchorId ? instance with { SlotContent = slotContent } : i), .. newInstances]
        };
    }
}
