using FigVam.Domain.Documents;

namespace FigVam.Domain.Preview;

// Maintains item-scoped state as runtime collections are filtered, paged or edited.
internal static class PreviewRecordState
{
    internal static IReadOnlyList<PreviewItemPathPart> ItemPath(RepeaterItemContext item)
    {
        var path = new Stack<PreviewItemPathPart>();
        for (var context = item; context is not null; context = context.Parent)
            path.Push(new(context.RepeaterId, context.Key, context.RuntimeAddress));
        return path.ToArray();
    }
    private static bool RetainsRecord(PreviewDefinition replacement, Guid surfaceId, IReadOnlyList<PreviewItemPathPart> path,
        Func<RuntimeCollectionAddress, IReadOnlySet<string>>? runtimeKeys = null, bool runtimeOnly = false)
    {
        var first = true;
        foreach (var (repeater, key, address) in path)
        {
            if (runtimeKeys is not null && address is not null)
            {
                if (!runtimeKeys(address.Collection).Contains(address.Key)) return false;
                if (runtimeOnly) { first = false; continue; }
            }
            if (runtimeOnly) { first = false; continue; }
            var info = replacement.CollectionContexts.GetValueOrDefault(new(surfaceId, repeater)) ??
                (!replacement.SurfaceMembers.ContainsKey(surfaceId) ? replacement.CollectionContexts.GetValueOrDefault(new(Guid.Empty, repeater)) : null);
            // A missing root means the authored collection is gone. A filtered or paged
            // parent can hide a nested collection without deleting any of its records.
            if (first && info is null) return false;
            first = false;
            if (info is not null && info.Diagnostic is null && !info.SourceKeys.Contains(key, StringComparer.Ordinal)) return false;
        }
        return true;
    }
    private static PreviewControlAddress? SplitAddress(string key)
    {
        var parts = key.Split(':');
        if (parts.Length is not (4 or 5) || !Guid.TryParse(parts[^1], out var node)) return null;
        return new(parts.Length == 5 && Guid.TryParse(parts[3], out var surface) ? surface : Guid.Empty, node);
    }

    internal static PreviewSnapshot TrackItemPaths(PreviewDefinition definition, PreviewSnapshot snapshot)
    {
        var addresses = snapshot.Values.Keys.Concat(snapshot.DisclosureStates.Keys).Concat(snapshot.ScrollOffsets.Keys)
            .Concat(snapshot.CollectionViews.Keys).Concat(snapshot.CollectionSelections.Keys).Concat(snapshot.CollapsedGroups.Keys)
            .Concat(snapshot.SplitRatios.Keys.Select(SplitAddress).OfType<PreviewControlAddress>()).Distinct();
        var paths = new Dictionary<PreviewControlAddress, IReadOnlyList<PreviewItemPathPart>>();
        foreach (var address in addresses)
            if ((definition.SurfaceItemContexts.GetValueOrDefault(address.SurfaceId) ?? definition.ItemContexts).TryGetValue(address.NodeId, out var item))
                paths[address] = ItemPath(item);
            else if (snapshot.ItemStatePaths.TryGetValue(address, out var retained))
                paths[address] = retained;
        return snapshot with { ItemStatePaths = paths };
    }

    internal static PreviewSnapshot PruneRecords(PreviewDefinition definition, PreviewSnapshot snapshot, PreviewDefinition replacement, bool runtimeOnly = false)
    {
        snapshot = TrackItemPaths(definition, snapshot);
        var keyCache = new Dictionary<RuntimeCollectionAddress, IReadOnlySet<string>>();
        IReadOnlySet<string> RuntimeKeys(RuntimeCollectionAddress address)
        {
            if (!keyCache.TryGetValue(address, out var keys)) keyCache[address] = keys = snapshot.Datasets.Keys(address);
            return keys;
        }
        Func<RuntimeCollectionAddress, IReadOnlySet<string>>? lookup = runtimeOnly || snapshot.Datasets.HasChanges ? RuntimeKeys : null;
        var removed = snapshot.ItemStatePaths.Where(p => !RetainsRecord(replacement, p.Key.SurfaceId, p.Value, lookup, runtimeOnly))
            .Select(p => p.Key).ToHashSet();
        IReadOnlyDictionary<PreviewControlAddress, T> Keep<T>(IReadOnlyDictionary<PreviewControlAddress, T> source) =>
            removed.Count == 0 ? source : source.Where(p => !removed.Contains(p.Key)).ToDictionary();
        var selections = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>();
        foreach (var (address, keys) in Keep(snapshot.CollectionSelections))
        {
            var info = replacement.CollectionContexts.GetValueOrDefault(address) ??
                (!replacement.SurfaceMembers.ContainsKey(address.SurfaceId) ? replacement.CollectionContexts.GetValueOrDefault(new(Guid.Empty, address.NodeId)) : null);
            if (info is null || info.Diagnostic is not null)
            {
                selections[address] = keys;
                continue;
            }
            if (info.SelectionMode == CollectionSelectionMode.None) continue;
            var retained = runtimeOnly && info.RuntimeAddress is { } collection
                ? RuntimeKeys(collection).Where(keys.Contains) : info.SourceKeys.Where(keys.Contains);
            if (info.SelectionMode == CollectionSelectionMode.Single) retained = retained.Take(1);
            var set = retained.ToHashSet(StringComparer.Ordinal);
            if (set.Count > 0) selections[address] = set;
        }
        var variableIds = replacement.Variables.Where(v => v.Scope == PrototypeVariableScope.Item).Select(v => v.Id).ToHashSet();
        return snapshot with
        {
            ItemStatePaths = Keep(snapshot.ItemStatePaths),
            Values = Keep(snapshot.Values),
            DisclosureStates = Keep(snapshot.DisclosureStates),
            ScrollOffsets = Keep(snapshot.ScrollOffsets),
            CollectionViews = Keep(snapshot.CollectionViews),
            CollapsedGroups = Keep(snapshot.CollapsedGroups),
            CollectionSelections = selections,
            SplitRatios = removed.Count == 0 ? snapshot.SplitRatios : snapshot.SplitRatios.Where(p =>
                SplitAddress(p.Key) is not { } address || !removed.Contains(address)).ToDictionary(),
            ItemVariables = snapshot.ItemVariables.Where(p => variableIds.Contains(p.Key.VariableId) &&
                RetainsRecord(replacement, p.Key.SurfaceId, p.Value.Path, lookup, runtimeOnly)).ToDictionary()
        };
    }
}
