using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record DocumentAssetUsageResult(string Code, ImageAssetUsageReport? Response = null);
public sealed record ImageAssetUsageTarget(Guid? NodeId, Guid? PageId, Guid? ScreenId, Guid? ComponentId, Guid? DatasetId, Guid? VariantId);
public sealed record ImageAssetUsageReport(Guid AssetId, IReadOnlyList<DesignResourceUse> Usages, bool Complete, IReadOnlyList<ImageAssetUsageTarget> Targets);

public static class ImageAssetDependencies
{
    public static ImageAssetUsageReport Find(DocumentStructure document, Guid assetId, INodeProfile profile)
    {
        var usages = new DesignResourceDependencies(document).Usages("asset", assetId).ToList();
        var fixtures = ComponentPackageFixtureReferences.Scan(document, document.Nodes.Select(n => n.Id).ToHashSet(),
            document.Datasets.Select(d => d.Id).ToHashSet(), profile);
        foreach (var entry in fixtures.References.Where(r => r.Value is NodeAssetValue a && a.AssetId == assetId))
        {
            var label = document.Datasets.First(d => d.Id == entry.DatasetId).Name;
            var path = string.Join("/", entry.Path.Select(p => p switch
            {
                DataProperty property => property.Name,
                DataIndex index => index.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => "?"
            }));
            usages.Add(new("datasetFixture", entry.DatasetId, path, null, null, false, [assetId, entry.DatasetId], label));
        }
        // External data is not a saved reference. Do not claim complete runtime reachability.
        var complete = usages.Count < 10000 && fixtures.Diagnostics.Count == 0 &&
            !document.Datasets.Any(d => d.ConnectorId is not null);
        var parents = new Dictionary<Guid, Guid>();
        foreach (var screen in document.Screens)
            foreach (var child in screen.ChildIds) parents.TryAdd(child, screen.Id);
        foreach (var node in document.Nodes)
            foreach (var child in node.ChildIds) parents.TryAdd(child, node.Id);
        var screens = document.Screens.Select(s => s.Id).ToHashSet();
        var roots = document.ComponentDefinitions.ToDictionary(c => c.RootNodeId, c => c.Id);
        ImageAssetUsageTarget Locate(DesignResourceUse usage)
        {
            if (usage.Kind == "datasetFixture") return new(null, null, null, null, usage.OwnerId, null);
            var definition = document.ComponentDefinitions.FirstOrDefault(c => c.Id == usage.OwnerId || c.Variants.Any(v => v.Id == usage.OwnerId));
            var nodeId = definition?.RootNodeId ?? usage.OwnerId;
            var cursor = nodeId;
            Guid? component = definition?.Id;
            Guid? variant = usage.Kind == "screenVariantAssetOverride" ? usage.ParameterId : null;
            var visited = new HashSet<Guid>();
            while (visited.Add(cursor))
            {
                if (roots.TryGetValue(cursor, out var owner)) component ??= owner;
                if (screens.Contains(cursor))
                    return new(nodeId, document.Pages.FirstOrDefault(p => p.ScreenIds.Contains(cursor))?.Id, cursor, component, null, variant);
                if (!parents.TryGetValue(cursor, out var parent)) break;
                cursor = parent;
            }
            return new(null, null, null, component, null, variant);
        }
        return new(assetId, usages, complete, usages.Select(Locate).ToArray());
    }

    public static bool HasSavedReference(DocumentStructure document, Guid assetId, INodeProfile profile)
    {
        if (new DesignResourceDependencies(document).Usages("asset", assetId).Count > 0) return true;
        var fixtures = ComponentPackageFixtureReferences.Scan(document, document.Nodes.Select(n => n.Id).ToHashSet(),
            document.Datasets.Select(d => d.Id).ToHashSet(), profile);
        // Fail closed on an incomplete saved-fixture analysis.
        return fixtures.Diagnostics.Count > 0 || fixtures.References.Any(r => r.Value is NodeAssetValue a && a.AssetId == assetId);
    }
}
