using FigVam.Domain.Documents;
using FigVam.Domain.Components;

namespace FigVam.Application.Documents;

/// <summary>Conservative invalidation hints derived from the existing event suffix.
/// No historical document replay is required for a topology-preserving suffix.
/// Missing evidence means broad invalidation, never an assertion of independence.</summary>
public static class DocumentChangeImpact
{
    private static IReadOnlyList<Guid>? ScalarNodes(DocumentEvent payload) => payload switch
    {
        NodePropertySet property => [property.NodeId],
        NodePropertiesSet properties => [properties.NodeId],
        NodePropertiesRemoved removed => [removed.NodeId],
        BatchApplied batch => ScalarPatchNodes(batch.Patch),
        HistoryCompensated compensation => ScalarPatchNodes(compensation.Patch),
        _ => null
    };

    private static IReadOnlyList<Guid>? ScalarPatchNodes(DocumentPatch patch)
    {
        if (patch.Name is not null || patch.Pages.Count != 0 || patch.Screens.Count != 0 ||
            patch.Datasets.Count != 0 || patch.Tokens.Count != 0 || patch.Styles.Count != 0 ||
            patch.ComponentDefinitions.Count != 0 || patch.ComponentInstances.Count != 0 ||
            patch.Scenarios.Count != 0 || patch.Assets.Count != 0 || patch.Fonts.Count != 0)
            return null;

        var nodes = new List<Guid>(patch.Nodes.Count);
        foreach (var change in patch.Nodes)
        {
            if (change.Before is not { } before || change.After is not { } after ||
                change.Reorder || change.BeforeIndex != change.AfterIndex ||
                !DocumentStructuralEquality.Equal(before with { Properties = after.Properties }, after))
                return null;
            nodes.Add(change.Id);
        }
        return nodes;
    }

    public static IReadOnlyList<CommittedDocumentEvent> Annotate(
        IReadOnlyList<CommittedDocumentEvent> events, DocumentStateReadResult read)
    {
        if (events.Count == 0) return events;
        // Walk only the suffix whose topology and component definitions are known
        // to be identical to the final read revision. Earlier events remain broad.
        Dictionary<Guid, HashSet<Guid>>? consumers = null;
        DocumentReadModel? model = null;
        CommittedDocumentEvent[]? result = null;
        for (var index = events.Count - 1; index >= 0; index--)
        {
            var change = events[index];
            if (change.Payload is DocumentRenamed or VersionSaved) continue;
            if (ScalarNodes(change.Payload) is not { } nodeIds) break;
            if (nodeIds.Count == 0) continue;
            model ??= read.Model;
            if (model is null) break;
            var affected = new HashSet<Guid>();
            foreach (var nodeId in nodeIds)
            {
                if (FindScreen(model, nodeId) is not Guid screenId)
                {
                    affected.Clear();
                    break;
                }
                affected.Add(screenId);
            }
            if (affected.Count == 0) continue;
            // The structure and all template/component links are unchanged across
            // this scalar suffix. Follow the reverse source-screen dependency graph
            // including nested instances and ordinary/full/part control templates.
            if (model.ComponentsById.Count != 0)
            {
                consumers ??= BuildConsumers(model, read.State!.Document);
                if (consumers is null) continue;
                var pending = new Queue<Guid>(affected);
                while (pending.TryDequeue(out var source))
                    if (consumers.TryGetValue(source, out var targets))
                        foreach (var target in targets)
                            if (affected.Add(target)) pending.Enqueue(target);
            }
            result ??= events.ToArray();
            result[index] = change with { AffectedScreenIds = affected.Order().ToArray() };
        }
        return result ?? events;
    }

    private static Dictionary<Guid, HashSet<Guid>>? BuildConsumers(DocumentReadModel model, DocumentStructure document)
    {
        var result = new Dictionary<Guid, HashSet<Guid>>();
        bool Add(Guid nodeId, Guid definitionId)
        {
            if (!model.ComponentsById.TryGetValue(definitionId, out var definition) ||
                FindScreen(model, definition.RootNodeId) is not Guid source ||
                FindScreen(model, nodeId) is not Guid target) return false;
            if (!result.TryGetValue(source, out var targets)) result[source] = targets = [];
            targets.Add(target);
            return true;
        }
        foreach (var instance in document.ComponentInstances)
            if (!Add(instance.NodeId, instance.DefinitionId)) return null;
        foreach (var node in document.Nodes)
            foreach (var definition in TabControlDocument.TemplateDependencies(node.TabControl)
                .Concat(ControlTemplateDocument.Dependencies(node.ControlTemplate)))
                if (!Add(node.Id, definition)) return null;
        return result;
    }

    private static Guid? FindScreen(DocumentReadModel model, Guid nodeId)
    {
        if (!model.NodesById.ContainsKey(nodeId)) return null;
        var current = nodeId;
        // The validated structure is a tree, so walking its parent index is bounded by depth.
        while (model.NodesById.ContainsKey(current))
        {
            if (!model.ParentByNodeId.TryGetValue(current, out current)) return null;
        }
        return model.ScreensById.ContainsKey(current) ? current : null;
    }
}
