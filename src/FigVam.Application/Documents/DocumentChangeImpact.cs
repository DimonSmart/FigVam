namespace FigVam.Application.Documents;

/// <summary>Conservative invalidation hints derived from the existing event suffix.
/// No historical document replay is required for a topology-preserving suffix.
/// Missing evidence means broad invalidation, never an assertion of independence.</summary>
public static class DocumentChangeImpact
{
    private static Guid? ScalarNode(DocumentEvent payload) => payload switch
    {
        NodePropertySet property => property.NodeId,
        NodePropertiesSet properties => properties.NodeId,
        NodePropertiesRemoved removed => removed.NodeId,
        _ => null
    };

    public static IReadOnlyList<CommittedDocumentEvent> Annotate(
        IReadOnlyList<CommittedDocumentEvent> events, DocumentStateReadResult read)
    {
        if (events.Count == 0) return events;
        // Walk only the suffix whose topology and component definitions are known
        // to be identical to the final read revision. Earlier events remain broad.
        HashSet<Guid>? roots = null;
        DocumentReadModel? model = null;
        CommittedDocumentEvent[]? result = null;
        for (var index = events.Count - 1; index >= 0; index--)
        {
            var change = events[index];
            if (change.Payload is DocumentRenamed or VersionSaved) continue;
            if (ScalarNode(change.Payload) is not Guid nodeId) break;
            model ??= read.Model;
            if (model is null) break;
            roots ??= model.ComponentsById.Values.Select(component => component.RootNodeId).ToHashSet();
            // An edit inside any reusable source can affect arbitrarily many
            // transitive component/control-template consumers. Do not mark it local.
            if (FindIndependentScreen(model, roots, nodeId) is not Guid screenId) continue;
            result ??= events.ToArray();
            result[index] = change with { AffectedScreenId = screenId };
        }
        return result ?? events;
    }

    private static Guid? FindIndependentScreen(DocumentReadModel model, HashSet<Guid> roots, Guid nodeId)
    {
        if (!model.NodesById.ContainsKey(nodeId)) return null;
        var current = nodeId;
        // The validated structure is a tree, so walking its parent index is bounded by depth.
        while (model.NodesById.ContainsKey(current))
        {
            if (roots.Contains(current) || !model.ParentByNodeId.TryGetValue(current, out current))
                return null;
        }
        return model.ScreensById.ContainsKey(current) ? current : null;
    }
}
