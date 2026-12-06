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
        NodeNameSet named => [named.NodeId],
        NodeSemanticKeySet keyed => [keyed.NodeId],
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

    private static IReadOnlyList<(string Kind, Guid Id)>? Resources(DocumentEvent payload) => payload switch
    {
        TokenValueSet token => [("token", token.TokenId)],
        TokenRenamed token => [("token", token.TokenId)],
        TokenAdded token => [("token", token.Token.Id)],
        TokenDeleted token => [("token", token.TokenId)],
        TokensImported imported => imported.Tokens.Select(token => ("token", token.Id)).ToArray(),
        StyleUpserted style => [("style", style.Style.Id)],
        StyleDeleted style => [("style", style.StyleId)],
        _ => null
    };

    public static IReadOnlyList<CommittedDocumentEvent> Annotate(
        IReadOnlyList<CommittedDocumentEvent> events, DocumentStateReadResult read, DocumentStateReadResult? previous = null)
    {
        if (events.Count == 0) return events;
        if (events.Count == 1 && previous is not null && StructuralImpact(events[0].Payload, previous, read) is { } structural)
            return [events[0] with { AffectedScreenIds = structural }];
        // Walk only the suffix whose topology and component definitions are known
        // to be identical to the final read revision. Earlier events remain broad.
        Dictionary<Guid, HashSet<Guid>>? consumers = null;
        DesignResourceDependencies? resourceDependencies = null;
        HashSet<Guid>? sourceScreens = null;
        DocumentReadModel? model = null;
        CommittedDocumentEvent[]? result = null;
        var resourceGraphChangedLater = false;
        for (var index = events.Count - 1; index >= 0; index--)
        {
            var change = events[index];
            if (change.Payload is DocumentRenamed or PageRenamed or ScreenRenamed or VersionSaved) continue;
            var nodeIds = ScalarNodes(change.Payload);
            var resources = Resources(change.Payload);
            if (nodeIds is null && resources is null) break;
            // A replay suffix may be delivered one revision at a time. Never use
            // a later reference graph to prove an earlier resource change harmless.
            var resourceGraphStable = !resourceGraphChangedLater;
            resourceGraphChangedLater = true;
            if (resources is not null && !resourceGraphStable) continue;
            model ??= read.Model;
            if (model is null) break;
            var document = read.State!.Document;
            var affected = new HashSet<Guid>();
            if (resources is not null)
            {
                resourceDependencies ??= new DesignResourceDependencies(document);
                var complete = true;
                foreach (var resource in resources)
                {
                    foreach (var (kind, ownerId) in resourceDependencies.AffectedOwners(resource.Kind, resource.Id))
                    {
                        var screenId = kind switch
                        {
                            "nodeProperty" or "componentInstanceParameterOverride" or "tabHeaderParameterOverride" or
                                "controlTemplateParameterOverride" => FindScreen(model, ownerId),
                            "screenVariantOverride" => document.Screens.FirstOrDefault(screen =>
                                screen.Variants.Any(variant => variant.Id == ownerId))?.Id,
                            "componentParameterDefault" => model.ComponentsById.TryGetValue(ownerId, out var definition)
                                ? FindScreen(model, definition.RootNodeId) : null,
                            "componentVariantParameterChange" => document.ComponentDefinitions.FirstOrDefault(definition =>
                                definition.Variants.Any(variant => variant.Id == ownerId)) is { } owner
                                ? FindScreen(model, owner.RootNodeId) : null,
                            _ => null
                        };
                        if (screenId is not Guid screen) { complete = false; break; }
                        affected.Add(screen);
                    }
                    if (!complete) break;
                }
                if (!complete) continue;
            }
            else
            {
                if (nodeIds!.Count == 0) continue;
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
            }
            // Source-screen reachability is conservative for an entire screen but
            // complete for nested component instances and control templates.
            if (model.ComponentsById.Count != 0 && affected.Count != 0)
            {
                sourceScreens ??= model.ComponentsById.Values.Select(definition => FindScreen(model, definition.RootNodeId))
                    .OfType<Guid>().ToHashSet();
                if (affected.Overlaps(sourceScreens))
                {
                    consumers ??= BuildConsumers(model, document);
                    if (consumers is null) continue;
                    var pending = new Queue<Guid>(affected);
                    while (pending.TryDequeue(out var source))
                        if (consumers.TryGetValue(source, out var targets))
                            foreach (var target in targets)
                                if (affected.Add(target)) pending.Enqueue(target);
                }
            }
            result ??= events.ToArray();
            result[index] = change with { AffectedScreenIds = affected.Order().ToArray() };
        }
        return result ?? events;
    }

    public static bool NeedsPreviousState(DocumentEvent payload) => payload is NodeAdded or NodeMoved or NodeDeleted;

    private static IReadOnlyList<Guid>? StructuralImpact(DocumentEvent payload, DocumentStateReadResult previous, DocumentStateReadResult current)
    {
        if (previous.State is not { } oldState || current.State is not { } newState ||
            previous.Model is not { } oldModel || current.Model is not { } newModel) return null;
        var before = oldState.Document;
        var after = newState.Document;
        // A structural edit can also modify reusable definitions or their usage graph.
        // Keep the recovery path unless this is an ordinary screen-local tree edit.
        if (before.ComponentDefinitions.Count != 0 || after.ComponentDefinitions.Count != 0 ||
            before.ComponentInstances.Count != 0 || after.ComponentInstances.Count != 0 ||
            !DocumentStructuralEquality.Equal(before with { Nodes = after.Nodes, Screens = after.Screens }, after) ||
            before.Screens.Count != after.Screens.Count) return null;
        for (var index = 0; index < before.Screens.Count; index++)
        {
            var oldScreen = before.Screens[index];
            var newScreen = after.Screens[index];
            if (!DocumentStructuralEquality.Equal(oldScreen with { ChildIds = newScreen.ChildIds }, newScreen)) return null;
        }
        Guid? oldScreenId = null, newScreenId = null;
        switch (payload)
        {
            case NodeAdded added: newScreenId = FindScreen(newModel, added.NodeId); if (newScreenId is null) return null; break;
            case NodeDeleted deleted: oldScreenId = FindScreen(oldModel, deleted.NodeId); if (oldScreenId is null) return null; break;
            case NodeMoved moved: oldScreenId = FindScreen(oldModel, moved.NodeId); newScreenId = FindScreen(newModel, moved.NodeId);
                if (oldScreenId is null || newScreenId is null) return null; break;
            default: return null;
        }
        return new[] { oldScreenId, newScreenId }.OfType<Guid>().Distinct().Order().ToArray();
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
