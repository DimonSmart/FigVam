using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Domain.Components;

public static class ComponentInteractions
{
    public static ComponentInteractionPoint? Find(DocumentStructure document, Guid anchor, Guid pointId)
    {
        var instance = document.ComponentInstances.FirstOrDefault(i => i.NodeId == anchor);
        return instance is null ? null : document.ComponentDefinitions.FirstOrDefault(d => d.Id == instance.DefinitionId)
            ?.InteractionPoints?.FirstOrDefault(p => p.Id == pointId);
    }

    internal static IReadOnlyList<ComponentDiagnostic> Validate(DocumentStructure document, ComponentDefinition definition, INodeProfile profile)
    {
        var points = definition.InteractionPoints ?? [];
        if (points.Count == 0) return [];
        var errors = new List<ComponentDiagnostic>();
        var nodes = document.Nodes.DistinctBy(n => n.Id).ToDictionary(n => n.Id);
        var instanceIds = document.ComponentInstances.Select(i => i.NodeId).ToHashSet();
        var otherRoots = document.ComponentDefinitions.Where(d => d.Id != definition.Id).Select(d => d.RootNodeId).ToHashSet();
        var slotIds = definition.Slots.Select(s => s.ContainerNodeId).ToHashSet();
        var own = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(definition.RootNodeId);
        while (pending.TryPop(out var id))
        {
            if (!nodes.TryGetValue(id, out var node) || instanceIds.Contains(id) || otherRoots.Contains(id) || !own.Add(id)) continue;
            // Do not publish an ambiguous occurrence or replaceable slot content.
            if (node.Repeater is not null || slotIds.Contains(id)) continue;
            foreach (var child in node.ChildIds) pending.Push(child);
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<(Guid, PreviewEvent)>();
        foreach (var point in points)
        {
            void Error(string message) => errors.Add(new("INVALID_INTERACTION_POINT", definition.Id, point.Id, message));
            if (points.Count > 64 || point.Id == Guid.Empty || string.IsNullOrWhiteSpace(point.Name) ||
                !NodeMetadataValidator.IsValidName(point.Name) || !names.Add(point.Name) ||
                point.Description?.Length > 1024 || definition.ControlTemplate is not null)
                Error("Interaction Points require unique names and belong to ordinary components.");
            if (!own.Contains(point.NodeId) || !nodes.TryGetValue(point.NodeId, out var source) ||
                point.Event is not (PreviewEvent.Click or PreviewEvent.Change) || !profile.SupportsPreviewEvent(source.Kind, point.Event))
                Error("Interaction Point must target an owned, unambiguous Click or Change control.");
            if (!sources.Add((point.NodeId, point.Event)) ||
                document.Scenarios.Any(s => s.NodeId == point.NodeId && s.Event == point.Event && s.InteractionPointId is null))
                Error("Interaction Point conflicts with another point or an internal scenario for the same event.");
        }
        return errors;
    }
}
