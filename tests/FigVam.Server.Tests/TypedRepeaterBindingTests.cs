using System.Diagnostics;
using System.Text.Json;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using Xunit.Abstractions;

namespace FigVam.Server.Tests;

public sealed class TypedRepeaterBindingTests(ITestOutputHelper output)
{
    private static readonly VisualNodeProfile Profile = new();
    private static DataBinding Path(string name, DataExpectedType type) => new([new DataProperty(name)], ExpectedType: type);
    private static NodeStructure Node(string kind, Guid[] children, params (string Name, NodePropertyValue Value)[] props) =>
        new(Guid.NewGuid(), kind, children) { Properties = System.Collections.Immutable.ImmutableSortedDictionary.CreateRange(
            StringComparer.Ordinal, props.Select(p => new KeyValuePair<string, NodePropertyValue>(p.Name, p.Value))) };

    private static (DocumentStructure Document, NodeStructure Owner, NodeStructure Image, NodeRepeater Config, Guid A, Guid B)
        Catalog(int count, bool invalid = false)
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var dataset = Guid.NewGuid(); var screen = Guid.NewGuid();
        var image = Node("Image", [], ("asset", new NodeAssetValue(a)), ("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(40)));
        var empty = Node("Text", []);
        var config = new NodeRepeater(dataset, Path("rows", DataExpectedType.Array), image.Id, empty.Id,
            [new(image.Id, "asset", Path("asset", DataExpectedType.Object)), new(image.Id, "fit", Path("fit", DataExpectedType.String))]) { ItemKey = "id" };
        var owner = Node("Frame", [image.Id, empty.Id], ("layout", new NodeEnumValue("Vertical"))) with { Repeater = config };
        var fixture = JsonSerializer.Serialize(new { rows = Enumerable.Range(0, count).Select(i => new
        {
            id = i, asset = new { assetId = invalid && i == 1 ? Guid.Empty : i % 2 == 0 ? a : b },
            fit = invalid && i == 1 ? "invalid" : i % 2 == 0 ? "Contain" : "Cover"
        }) });
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [owner.Id], new(800, 600))], [owner, image, empty])
        {
            Profile = Profile.Identity,
            Assets = [new(a, "image/png", new string('a',64), 100, 40, 40), new(b, "image/png", new string('b',64), 100, 40, 40)],
            Datasets = [new(dataset, "Products", fixture)]
        };
        return (document, owner, image, config, a, b);
    }

    [Fact]
    public void DistinctAssetsAndEnumsFollowStableRecordsAndInvalidRecordUsesTemplate()
    {
        var (document, owner, image, config, a, b) = Catalog(3);
        var evaluation = NodeRepeaterEvaluator.Evaluate(document, owner, config, Profile);
        Assert.Null(evaluation.Diagnostic);
        Assert.Empty(evaluation.ItemDiagnostics);
        Assert.Equal(new NodeAssetValue(a), evaluation.Items![0].Single(v => v.Property == "asset").Value);
        Assert.Equal(new NodeAssetValue(b), evaluation.Items[1].Single(v => v.Property == "asset").Value);
        Assert.Equal(new NodeEnumValue("Cover"), evaluation.Items[1].Single(v => v.Property == "fit").Value);
        var reversed = NodeRepeaterEvaluator.Evaluate(document, owner, config with { View = new CollectionView
        {
            Sort = [new CollectionSort(Path("id", DataExpectedType.Number)) { Descending = true }], PageSize = 1, PageIndex = 1
        } }, Profile);
        Assert.Null(reversed.Diagnostic);
        Assert.Equal("n:1", Assert.Single(reversed.ItemKeys));
        Assert.Equal(new NodeAssetValue(b), Assert.Single(reversed.Items!).Single(v => v.Property == "asset").Value);
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(document, document.Screens[0].Id, Profile, null, default, diagnostics);
        Assert.Empty(diagnostics);
        var occurrences = projected.Nodes.Single(n => n.Id == owner.Id).ChildIds;
        Assert.Equal(3, occurrences.Count);
        Assert.Equal(new NodeAssetValue(b), projected.Nodes.Single(n => n.Id == occurrences[1]).Properties["asset"]);
        Assert.Equal(new NodeAssetValue(a), image.Properties["asset"]);

        var bad = Catalog(3, true);
        var fallback = NodeRepeaterEvaluator.Evaluate(bad.Document, bad.Owner, bad.Config, Profile);
        Assert.Null(fallback.Diagnostic);
        Assert.Equal(2, fallback.ItemDiagnostics.Count);
        Assert.All(fallback.ItemDiagnostics, d => Assert.Equal("n:1", d.ItemKey));
        Assert.Empty(fallback.Items![1]);
        Assert.Equal(2, fallback.Items[2].Count);
        diagnostics.Clear();
        var badProjection = PreviewTreeProjection.Expand(bad.Document, bad.Document.Screens[0].Id, Profile, null, default, diagnostics);
        var badIds = badProjection.Nodes.Single(n => n.Id == bad.Owner.Id).ChildIds;
        Assert.Equal(3, badIds.Count);
        Assert.Equal(new NodeAssetValue(bad.A), badProjection.Nodes.Single(n => n.Id == badIds[1]).Properties["asset"]);
    }

    [Theory]
    [InlineData("#123456", 255)]
    [InlineData("#12345680", 128)]
    public void ColorBindingUsesCanonicalNodeColor(string color, int alpha)
    {
        var node = Node("Frame", []);
        var dataset = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [], [node]) { Datasets = [new(dataset, "Color", JsonSerializer.Serialize(new { color }))] };
        var result = NodeDataBindingEvaluator.Evaluate(document, node, "backgroundColor", new(dataset, Path("color", DataExpectedType.String)), Profile);
        Assert.Null(result.Diagnostic);
        Assert.Equal(new NodeColorValue(0x12, 0x34, 0x56, (byte)alpha), result.Value);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    public void CatalogProjectionAndLayoutStayWithinExistingCollectionBudgets(int count)
    {
        var (document, owner, _, config, _, _) = Catalog(count);
        var screen = document.Screens[0].Id;
        var samples = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var evaluation = NodeRepeaterEvaluator.Evaluate(document, owner, config, Profile);
            Assert.Null(evaluation.Diagnostic);
            Assert.Equal(count, evaluation.Items!.Count);
            Assert.Empty(evaluation.ItemDiagnostics);
            var diagnostics = new List<LayoutDiagnostic>();
            var projected = PreviewTreeProjection.Expand(document, screen, Profile, null, default, diagnostics);
            Assert.Empty(diagnostics);
            var layout = DocumentScreenLayout.Calculate(projected, screen, Profile, projectControls: false, collapseBehaviorHidden: true);
            Assert.Empty(layout.Diagnostics);
            Assert.Equal(count, projected.Nodes.Single(n => n.Id == owner.Id).ChildIds.Count);
            if (i > 0) samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        output.WriteLine($"Typed catalog count={count} evaluation+projection+layout medianMs={samples.Order().ElementAt(samples.Count/2):F3}");
    }
}
