using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record DocumentAssetUsageResult(string Code, ImageAssetUsageReport? Response = null);
public sealed record ImageAssetUsageReport(Guid AssetId, IReadOnlyList<DesignResourceUse> Usages, bool Complete);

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
        return new(assetId, usages, complete);
    }

    public static bool HasSavedReference(DocumentStructure document, Guid assetId, INodeProfile profile)
    {
        if (new DesignResourceDependencies(document).AffectedOwners("asset", assetId).Count > 0) return true;
        var fixtures = ComponentPackageFixtureReferences.Scan(document, document.Nodes.Select(n => n.Id).ToHashSet(),
            document.Datasets.Select(d => d.Id).ToHashSet(), profile);
        // Fail closed on an incomplete saved-fixture analysis.
        return fixtures.Diagnostics.Count > 0 || fixtures.References.Any(r => r.Value is NodeAssetValue a && a.AssetId == assetId);
    }
}
