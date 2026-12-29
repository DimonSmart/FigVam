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

    private static DocumentPatch? Patch(DocumentEvent payload) => payload switch
    {
        BatchApplied batch => batch.Patch,
        HistoryCompensated compensation => compensation.Patch,
        _ => null
    };

    private static bool IsScreenLocalPatch(DocumentPatch patch) =>
        patch.Name is null && patch.Intent is null && patch.Cover is null && patch.FolderChanges is null && patch.Pages.Count == 0 && patch.Datasets.Count == 0 &&
        patch.Tokens.Count == 0 && patch.Styles.Count == 0 && patch.ComponentDefinitions.Count == 0 && patch.InstalledLibraries.Count == 0 &&
        patch.Scenarios.Count == 0 && patch.Guides.Count == 0 && patch.PrototypeVariables.Count == 0 && patch.Assets.Count == 0 && patch.Fonts.Count == 0 &&
        patch.Screens.All(change => !change.Reorder && change.Before is { } before && change.After is { } after &&
            DocumentStructuralEquality.Equal(before with { ChildIds = after.ChildIds, Variants = after.Variants }, after));

    private static bool IsScalarPatch(DocumentPatch patch) =>
        patch.Screens.Count == 0 && patch.ComponentInstances.Count == 0 && patch.Nodes.All(change =>
            change.Before is { } before && change.After is { } after && !change.Reorder &&
            change.BeforeIndex == change.AfterIndex &&
            DocumentStructuralEquality.Equal(before with { Properties = after.Properties }, after));

    private static IReadOnlyList<Guid>? ScalarPatchNodes(DocumentPatch patch) =>
        IsScreenLocalPatch(patch) && IsScalarPatch(patch) ? patch.Nodes.Select(change => change.Id).ToArray() : null;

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

    private static bool IsMetadata(DocumentEvent payload) =>
        payload is DocumentRenamed or PageRenamed or ScreenRenamed or VersionSaved;

    private static bool NeedsPreviousState(DocumentEvent payload) => payload is NodeAdded or NodeMoved or NodeDeleted ||
        (Patch(payload) is { } patch && IsScreenLocalPatch(patch) && !IsScalarPatch(patch));

    public static bool NeedsHistoricalAnalysis(IReadOnlyList<CommittedDocumentEvent> events)
    {
        if (events.Count == 1) return NeedsPreviousState(events[0].Payload);

        // A non-local event may change ownership. Even local scalar changes
        // can change the reference graph used to resolve earlier resources.
        var hasScreenImpact = false;
        var hasResourceImpact = false;
        foreach (var change in events)
        {
            var payload = change.Payload;
            if (IsMetadata(payload)) continue;
            var isResource = Resources(payload) is not null;
            var isLocal = isResource || ScalarNodes(payload) is not null;
            if (NeedsPreviousState(payload) || hasResourceImpact || (hasScreenImpact && !isLocal)) return true;
            hasScreenImpact |= isLocal;
            hasResourceImpact |= isResource;
        }
        return false;
    }

    public static IReadOnlyList<CommittedDocumentEvent> Annotate(
        IReadOnlyList<CommittedDocumentEvent> events, DocumentStateReadResult read)
    {
        // When the base revision is unavailable, only annotate the suffix whose
        // ownership is still proved by the final read revision.
        if (read.State is null) return events;
        var impact = new RevisionImpact(read);
        CommittedDocumentEvent[]? result = null;
        var resourceGraphChangedLater = false;
        for (var index = events.Count - 1; index >= 0; index--)
        {
            var change = events[index];
            if (IsMetadata(change.Payload)) continue;
            var nodeIds = ScalarNodes(change.Payload);
            var resources = Resources(change.Payload);
            if (nodeIds is null && resources is null) break;
            var resourceGraphStable = !resourceGraphChangedLater;
            resourceGraphChangedLater = true;
            var affected = resources is not null
                ? resourceGraphStable ? impact.AffectedByResources(resources) : null
                : impact.AffectedByNodes(nodeIds!);
            if (affected is null) continue;
            result ??= events.ToArray();
            result[index] = WithImpact(change, affected);
        }
        return result ?? events;
    }

    public sealed class RevisionImpact(DocumentStateReadResult read)
    {
        private readonly DocumentStateReadResult revision = read;
        private DocumentStructure Document => revision.State!.Document;
        private DocumentReadModel Model => revision.Model!;
        private DesignResourceDependencies? resourceDependencies;
        private HashSet<Guid>? sourceScreens;
        private Dictionary<Guid, HashSet<Guid>>? consumers;

        public CommittedDocumentEvent Annotate(CommittedDocumentEvent change, RevisionImpact previous)
        {
            if (previous.revision.State is not { } oldState || revision.State is not { } newState ||
                oldState.Revision != change.Revision - 1 || newState.Revision != change.Revision ||
                oldState.Document.Id != change.DocumentId || newState.Document.Id != change.DocumentId)
                return change;

            if (Resources(change.Payload) is { } resources)
                return Combine(change, previous.AffectedByResources(resources), AffectedByResources(resources));
            if (ScalarNodes(change.Payload) is { } nodes)
                return WithImpact(change, AffectedByNodes(nodes));
            if (!NeedsPreviousState(change.Payload)) return change;

            var owners = Patch(change.Payload) is { } patch
                ? PatchOwners(patch, previous.Model, Model)
                : SingleNodeOwners(change.Payload, previous.Model, Model, previous.Document, Document);
            return owners is null ? change : Combine(change,
                previous.AffectedByOwners(new HashSet<Guid>(owners)), AffectedByOwners(owners));
        }

        private static CommittedDocumentEvent Combine(CommittedDocumentEvent change, HashSet<Guid>? before, HashSet<Guid>? after)
        {
            if (before is null || after is null) return change;
            before.UnionWith(after);
            return WithImpact(change, before);
        }

        internal HashSet<Guid>? AffectedByNodes(IReadOnlyList<Guid> nodeIds)
        {
            if (nodeIds.Count == 0) return null;
            var affected = new HashSet<Guid>();
            foreach (var nodeId in nodeIds)
            {
                if (FindScreen(Model, nodeId) is not Guid screenId) return null;
                affected.Add(screenId);
            }
            return AffectedByOwners(affected);
        }

        internal HashSet<Guid>? AffectedByResources(IReadOnlyList<(string Kind, Guid Id)> resources)
        {
            resourceDependencies ??= new DesignResourceDependencies(Document);
            var affected = new HashSet<Guid>();
            foreach (var (resourceKind, resourceId) in resources)
            foreach (var (kind, ownerId) in resourceDependencies.AffectedOwners(resourceKind, resourceId))
            {
                var screenId = kind switch
                {
                    "nodeProperty" or "componentInstanceParameterOverride" or "tabHeaderParameterOverride" or
                        "controlTemplateParameterOverride" => FindScreen(Model, ownerId),
                    "screenVariantOverride" => Document.Screens.FirstOrDefault(screen =>
                        screen.Variants.Any(variant => variant.Id == ownerId))?.Id,
                    "componentParameterDefault" => Model.ComponentsById.TryGetValue(ownerId, out var definition)
                        ? FindScreen(Model, definition.RootNodeId) : null,
                    "componentVariantParameterChange" => Document.ComponentDefinitions.FirstOrDefault(definition =>
                        definition.Variants.Any(variant => variant.Id == ownerId)) is { } owner
                        ? FindScreen(Model, owner.RootNodeId) : null,
                    _ => null
                };
                if (screenId is not Guid screen) return null;
                affected.Add(screen);
            }
            return AffectedByOwners(affected);
        }

        private HashSet<Guid>? AffectedByOwners(HashSet<Guid> affected)
        {
            if (affected.Count == 0 || Model.ComponentsById.Count == 0) return affected;
            if (sourceScreens is null)
            {
                var screens = new HashSet<Guid>();
                foreach (var definition in Model.ComponentsById.Values)
                {
                    if (FindScreen(Model, definition.RootNodeId) is not Guid screen) return null;
                    screens.Add(screen);
                }
                sourceScreens = screens;
            }
            if (!affected.Overlaps(sourceScreens)) return affected;
            consumers ??= BuildConsumers(Model, Document);
            if (consumers is null) return null;
            AddTransitiveConsumers(affected, consumers);
            return affected;
        }
    }

    private static CommittedDocumentEvent WithImpact(CommittedDocumentEvent change, HashSet<Guid>? affected) =>
        affected is null ? change : change with { AffectedScreenIds = affected.Order().ToArray() };

    private static HashSet<Guid>? PatchOwners(DocumentPatch patch, DocumentReadModel before, DocumentReadModel after)
    {
        // The journal verifies that the committed patch reproduces the revision.
        // Resolve its changed entities through both indexes, including removed anchors.
        var owners = new HashSet<Guid>();
        foreach (var change in patch.Screens)
        {
            if (!DocumentStructuralEquality.Equal(change.Before, before.ScreensById.GetValueOrDefault(change.Id)) ||
                !DocumentStructuralEquality.Equal(change.After, after.ScreensById.GetValueOrDefault(change.Id)))
                return null;
            owners.Add(change.Id);
        }
        foreach (var change in patch.Nodes)
        {
            if (!DocumentStructuralEquality.Equal(change.Before, before.NodesById.GetValueOrDefault(change.Id)) ||
                !DocumentStructuralEquality.Equal(change.After, after.NodesById.GetValueOrDefault(change.Id)) ||
                !AddNodeOwners(change.Id, change.Before is not null, change.After is not null))
                return null;
        }
        foreach (var change in patch.ComponentInstances)
            if (!AddNodeOwners(change.Id, change.Before is not null, change.After is not null)) return null;
        return owners;

        bool AddNodeOwners(Guid nodeId, bool existedBefore, bool existsAfter)
        {
            if (existedBefore)
            {
                if (FindScreen(before, nodeId) is not Guid oldOwner) return false;
                owners.Add(oldOwner);
            }
            if (existsAfter)
            {
                if (FindScreen(after, nodeId) is not Guid newOwner) return false;
                owners.Add(newOwner);
            }
            return existedBefore || existsAfter;
        }
    }

    private static HashSet<Guid>? SingleNodeOwners(DocumentEvent payload, DocumentReadModel oldModel,
        DocumentReadModel newModel, DocumentStructure before, DocumentStructure after)
    {
        var owners = new HashSet<Guid>();
        switch (payload)
        {
            case NodeAdded added when newModel.ParentByNodeId.GetValueOrDefault(added.NodeId) == added.ParentId &&
                                      !oldModel.NodesById.ContainsKey(added.NodeId) &&
                                      FindScreen(newModel, added.NodeId) is Guid addedScreen:
                owners.Add(addedScreen);
                break;
            case NodeDeleted deleted when !newModel.NodesById.ContainsKey(deleted.NodeId) &&
                                            FindScreen(oldModel, deleted.NodeId) is Guid deletedScreen:
                owners.Add(deletedScreen);
                break;
            case NodeMoved moved when newModel.ParentByNodeId.GetValueOrDefault(moved.NodeId) == moved.TargetParentId &&
                                      FindScreen(oldModel, moved.NodeId) is Guid source &&
                                      FindScreen(newModel, moved.NodeId) is Guid target:
                owners.Add(source);
                owners.Add(target);
                break;
            default:
                return null;
        }

        // Deleting a subtree also removes its instance anchors. Surviving instance
        // records and shared catalogs must stay unchanged for a screen-only hint.
        var instances = payload is NodeDeleted && before.ComponentInstances.Count != after.ComponentInstances.Count
            ? before.ComponentInstances.Where(instance => newModel.NodesById.ContainsKey(instance.NodeId) ||
                FindScreen(oldModel, instance.NodeId) is not Guid screen || !owners.Contains(screen)).ToArray()
            : before.ComponentInstances;
        if (!DocumentStructuralEquality.Equal(before with
            {
                Nodes = after.Nodes,
                Screens = after.Screens,
                ComponentInstances = instances
            }, after) || before.Screens.Count != after.Screens.Count)
            return null;

        for (var index = 0; index < before.Screens.Count; index++)
        {
            var oldScreen = before.Screens[index];
            var newScreen = after.Screens[index];
            if (!owners.Contains(oldScreen.Id) && !oldScreen.ChildIds.SequenceEqual(newScreen.ChildIds))
                return null;
            if (!DocumentStructuralEquality.Equal(oldScreen with { ChildIds = newScreen.ChildIds }, newScreen))
                return null;
        }

        return owners;
    }

    private static void AddTransitiveConsumers(HashSet<Guid> affected, Dictionary<Guid, HashSet<Guid>> consumers)
    {
        var pending = new Queue<Guid>(affected);
        while (pending.TryDequeue(out var source))
            if (consumers.TryGetValue(source, out var targets))
                foreach (var target in targets)
                    if (affected.Add(target)) pending.Enqueue(target);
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
        {
            if (node.TabControl is null && node.ControlTemplate is null) continue;
            foreach (var definition in TabControlDocument.TemplateDependencies(node.TabControl)
                .Concat(ControlTemplateDocument.Dependencies(node.ControlTemplate)))
                if (!Add(node.Id, definition)) return null;
        }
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
