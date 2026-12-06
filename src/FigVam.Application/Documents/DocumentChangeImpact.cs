using FigVam.Domain.Documents;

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
        HashSet<Guid>? sourceScreens = null;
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
            // Do not infer independence for a source screen containing any reusable
            // definition. Its layout or nested templates can affect other screens.
            sourceScreens ??= model.ComponentsById.Values
                .Select(component => FindScreen(model, component.RootNodeId))
                .OfType<Guid>().ToHashSet();
            Guid? affected = null;
            foreach (var nodeId in nodeIds)
            {
                if (FindScreen(model, nodeId) is not Guid screenId || sourceScreens.Contains(screenId) ||
                    affected is Guid previous && previous != screenId)
                {
                    affected = null;
                    break;
                }
                affected = screenId;
            }
            if (affected is null) continue;
            result ??= events.ToArray();
            result[index] = change with { AffectedScreenId = affected };
        }
        return result ?? events;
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
