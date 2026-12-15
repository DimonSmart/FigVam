using System.Diagnostics;
using System.Text.Json;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;
using FigVam.Domain.Components;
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

    [Fact]
    public void PublicParameterBindingsUseEachRecordAndKeepSavedOverrideOnFailure()
    {
        var (doc, owner, image, config, a, b) = Catalog(3, true);
        var parameter = new ComponentParameter(Guid.NewGuid(), "Product image", ComponentParameterType.Asset, new ComponentAsset(a));
        var definition = new ComponentDefinition(Guid.NewGuid(), "Product card", "", image.Id, [parameter], [], [])
        {
            Bindings = [new(parameter.Id, image.Id, "asset")]
        };
        var anchor = Node("Image", [], ("asset", new NodeAssetValue(a))) with
        {
            PrototypeBindings = image.PrototypeBindings.Add(ComponentParameterDataBindings.Key(parameter.Id),
                new FigVam.Domain.Preview.BehaviorItemReference(Path("asset", DataExpectedType.Object)))
        };
        var instance = new ComponentInstance(anchor.Id, definition.Id, null,
            new Dictionary<Guid, ComponentValue> { [parameter.Id] = new ComponentAsset(a) }, new Dictionary<Guid, IReadOnlyList<Guid>>());
        var repeater = owner with
        {
            ChildIds = [anchor.Id, config.EmptyViewNodeId],
            Repeater = config with { TemplateNodeId = anchor.Id, Bindings = [] }
        };
        doc = doc with { Nodes = [repeater, anchor, .. doc.Nodes.Skip(1)],
            Screens = [doc.Screens[0] with { ChildIds = [owner.Id, image.Id] }],
            ComponentDefinitions = [definition], ComponentInstances = [instance] };
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        Assert.Null(NodeRepeaterEvaluator.Evaluate(doc, repeater, repeater.Repeater!, Profile).Diagnostic);
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(doc, doc.Screens[0].Id, Profile, null, default, diagnostics);
        var ids = projected.Nodes.Single(n => n.Id == owner.Id).ChildIds;
        Assert.Equal(3, ids.Count);
        Assert.Equal(new NodeAssetValue(a), projected.Nodes.Single(n => n.Id == ids[0]).Properties["asset"]);
        Assert.Equal(new NodeAssetValue(a), projected.Nodes.Single(n => n.Id == ids[1]).Properties["asset"]);
        Assert.Equal(new NodeAssetValue(a), projected.Nodes.Single(n => n.Id == ids[2]).Properties["asset"]);
        Assert.Contains(diagnostics, d => d.Code == "COMPONENT_PARAMETER_BINDING");
        var good = Catalog(3);
        doc = doc with { Datasets = [new(config.DatasetId, "Products", good.Document.Datasets[0].FixtureJson
            .Replace(good.A.ToString(), a.ToString()).Replace(good.B.ToString(), b.ToString()))] };
        diagnostics.Clear();
        projected = PreviewTreeProjection.Expand(doc, doc.Screens[0].Id, Profile, null, default, diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal(ids, projected.Nodes.Single(n => n.Id == owner.Id).ChildIds);
        Assert.Equal(new NodeAssetValue(b), projected.Nodes.Single(n => n.Id == ids[1]).Properties["asset"]);
        Assert.Equal(new ComponentAsset(a), doc.ComponentInstances[0].ParameterOverrides[parameter.Id]);
    }

    [Fact]
    public void BindingConsistencyItemReferenceSurvivesJournalRoundTrip()
    {
        var key = ComponentParameterDataBindings.Key(Guid.NewGuid());
        var node = Node("Text", []);
        node = node with { PrototypeBindings = node.PrototypeBindings.Add(key,
            new FigVam.Domain.Preview.BehaviorItemReference(Path("title", DataExpectedType.String), true)) };
        var restored = JsonSerializer.Deserialize<NodeStructure>(JsonSerializer.Serialize(node))!;
        Assert.True(DocumentStructuralEquality.Equal(node, restored));
        var differentContext = restored with { PrototypeBindings = restored.PrototypeBindings.SetItem(key,
            new FigVam.Domain.Preview.BehaviorItemReference(Path("title", DataExpectedType.String), false)) };
        Assert.False(DocumentStructuralEquality.Equal(node, differentContext));
        var differentPath = restored with { PrototypeBindings = restored.PrototypeBindings.SetItem(key,
            new FigVam.Domain.Preview.BehaviorItemReference(Path("excerpt", DataExpectedType.String), true)) };
        Assert.False(DocumentStructuralEquality.Equal(node, differentPath));
    }

    [Fact]
    public void BindingConsistencyNestedRecordsResolveAllScalarParameterTypesAndPreserveFallback()
    {
        var label = Node("Text", [], ("text", new NodeStringValue("default")));
        var title = new ComponentParameter(Guid.NewGuid(), "Title", ComponentParameterType.Text, new ComponentText("default"));
        var width = new ComponentParameter(Guid.NewGuid(), "Width", ComponentParameterType.Number, new ComponentNumber(80));
        var visible = new ComponentParameter(Guid.NewGuid(), "Visible", ComponentParameterType.Bool, new ComponentBool(true));
        var style = new ComponentParameter(Guid.NewGuid(), "Style", ComponentParameterType.Enum, new ComponentEnum("Normal"),
            EnumValues: ["Normal", "Italic"]);
        var variant = new ComponentVariant(Guid.NewGuid(), "Variant", ComponentVariantKind.Custom, null,
            new Dictionary<Guid, ComponentValue> { [title.Id] = new ComponentText("variant") });
        var definition = new ComponentDefinition(Guid.NewGuid(), "Label", "", label.Id, [title, width, visible, style], [], [variant])
        { Bindings = [new(title.Id, label.Id, "text"), new(width.Id, label.Id, "width"),
            new(visible.Id, label.Id, "visible"), new(style.Id, label.Id, "fontStyle")] };
        var anchor = Node("Text", []) with { PrototypeBindings = label.PrototypeBindings
            .Add(ComponentParameterDataBindings.Key(title.Id), new FigVam.Domain.Preview.BehaviorItemReference(Path("title", DataExpectedType.String), true))
            .Add(ComponentParameterDataBindings.Key(width.Id), new FigVam.Domain.Preview.BehaviorItemReference(Path("width", DataExpectedType.Number)))
            .Add(ComponentParameterDataBindings.Key(visible.Id), new FigVam.Domain.Preview.BehaviorItemReference(Path("visible", DataExpectedType.Boolean)))
            .Add(ComponentParameterDataBindings.Key(style.Id), new FigVam.Domain.Preview.BehaviorItemReference(Path("style", DataExpectedType.String))) };
        var instance = new ComponentInstance(anchor.Id, definition.Id, variant.Id,
            new Dictionary<Guid, ComponentValue> { [title.Id] = new ComponentText("saved") }, new Dictionary<Guid, IReadOnlyList<Guid>>());
        var dataset = Guid.NewGuid(); var screen = Guid.NewGuid();
        var innerEmpty = Node("Text", []); var outerEmpty = Node("Text", []);
        var inner = Node("Frame", [anchor.Id, innerEmpty.Id]) with
        { Repeater = new(dataset, Path("children", DataExpectedType.Array), anchor.Id, innerEmpty.Id, []) { ItemKey = "id", UseParentItem = true } };
        var outer = Node("Frame", [inner.Id, outerEmpty.Id]) with
        { Repeater = new(dataset, Path("rows", DataExpectedType.Array), inner.Id, outerEmpty.Id, []) { ItemKey = "id" } };
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [outer.Id, label.Id], new(800, 600))],
            [outer, inner, anchor, innerEmpty, outerEmpty, label])
        { ComponentDefinitions = [definition], ComponentInstances = [instance],
            Datasets = [new(dataset, "Rows", """
                {"rows":[{"id":"a","title":"Alpha","children":[{"id":1,"width":120,"visible":true,"style":"Italic"}]},
                {"id":"b","title":"Beta","children":[{"id":1,"width":150,"visible":false,"style":"Wrong"}]}]}
                """)] };
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(doc, screen, Profile, null, TokenTheme.Light, diagnostics);
        var outerIds = projected.Nodes.Single(n => n.Id == outer.Id).ChildIds;
        var ids = outerIds.Select(id => Assert.Single(projected.Nodes.Single(n => n.Id == id).ChildIds)).ToArray();
        Assert.Equal(2, ids.Length);
        Assert.NotEqual(ids[0], ids[1]);
        var a = projected.Nodes.Single(n => n.Id == ids[0]).Properties;
        var b = projected.Nodes.Single(n => n.Id == ids[1]).Properties;
        Assert.Equal(new NodeStringValue("Alpha"), a["text"]);
        Assert.Equal(new NodeStringValue("Beta"), b["text"]);
        Assert.Equal(new NodeNumberValue(120), a["width"]);
        Assert.Equal(new NodeNumberValue(150), b["width"]);
        Assert.Equal(new NodeBooleanValue(true), a["visible"]);
        Assert.Equal(new NodeBooleanValue(false), b["visible"]);
        Assert.Equal(new NodeEnumValue("Italic"), a["fontStyle"]);
        Assert.Equal(new NodeEnumValue("Normal"), b["fontStyle"]);
        Assert.Contains(diagnostics, d => d.Code == "COMPONENT_PARAMETER_BINDING");
        var removed = doc with { Nodes = doc.Nodes.Select(n => n.Id == anchor.Id ? n with
            { PrototypeBindings = n.PrototypeBindings.Remove(ComponentParameterDataBindings.Key(title.Id)) } : n).ToArray() };
        diagnostics.Clear();
        var after = PreviewTreeProjection.Expand(removed, screen, Profile, null, TokenTheme.Dark, diagnostics);
        foreach (var id in ids)
            Assert.Equal(new NodeStringValue("saved"), after.Nodes.Single(n => n.Id == id).Properties["text"]);
        Assert.Equal(new ComponentText("saved"), doc.ComponentInstances[0].ParameterOverrides[title.Id]);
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

    [Fact]
    public void TokenAndStyleReferencesAreValidatedAndResolvedPerOccurrence()
    {
        var ink = Guid.NewGuid(); var style = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var label = Node("Text", []);
        var empty = Node("Text", []);
        var config = new NodeRepeater(dataset, Path("rows", DataExpectedType.Array), label.Id, empty.Id,
            [new(label.Id, "textStyle", Path("style", DataExpectedType.Object)),
             new(label.Id, "textColor", Path("color", DataExpectedType.Object))]) { ItemKey = "id" };
        var owner = Node("Frame", [label.Id, empty.Id]) with { Repeater = config };
        var doc = new DocumentStructure(Guid.NewGuid(), [], [new(Guid.NewGuid(), [owner.Id], new(800,600))], [owner,label,empty])
        {
            Styles = [new(style, "large", DesignStyleType.TextStyle, new Dictionary<string, NodePropertyValue>
                { ["typography"] = new NodeTypographyValue(new TypographyValue("Arial", 24, 400, 1.2)) })],
            Tokens = [new(ink, "ink", TokenType.Color, new Dictionary<TokenTheme, TokenExpression>
                { [TokenTheme.Light] = new LiteralTokenValue(new ColorValue(12,34,56)),
                  [TokenTheme.Dark] = new LiteralTokenValue(new ColorValue(90,80,70)) })],
            Datasets = [new(dataset, "Style", JsonSerializer.Serialize(new { rows = new[] {
                new { id = "valid", style = new { styleId = style }, color = new { tokenId = ink } },
                new { id = "invalid", style = new { styleId = Guid.NewGuid() }, color = new { tokenId = Guid.NewGuid() } }
            } }))]
        };
        var result = NodeRepeaterEvaluator.Evaluate(doc, owner, config, Profile);
        Assert.Null(result.Diagnostic);
        Assert.Equal(2, result.ItemDiagnostics.Count);
        Assert.Equal(new NodeStyleValue(style), result.Items![0].Single(v => v.Property == "textStyle").Value);
        Assert.Equal(new NodeTokenValue(ink), result.Items[0].Single(v => v.Property == "textColor").Value);
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(doc, doc.Screens[0].Id, Profile, null, TokenTheme.Light, diagnostics);
        var id = projected.Nodes.Single(n => n.Id == owner.Id).ChildIds[0];
        var properties = projected.Nodes.Single(n => n.Id == id).Properties;
        Assert.Equal(new NodeNumberValue(24), properties["fontSize"]);
        Assert.Equal(new NodeColorValue(12,34,56), properties["textColor"]);
        var roundTrip = JsonSerializer.Deserialize<DocumentStructure>(JsonSerializer.Serialize(doc))!;
        var roundTripped = NodeRepeaterEvaluator.Evaluate(roundTrip, roundTrip.Nodes[0], roundTrip.Nodes[0].Repeater!, Profile);
        Assert.Equal(JsonSerializer.Serialize(result.Items), JsonSerializer.Serialize(roundTripped.Items));
    }

    [Fact]
    public void NestedRepeaterAndComponentSlotReuseTypedConversion()
    {
        var (doc, owner, image, config, a, b) = Catalog(2);
        var slot = Node("Frame", []);
        var root = Node("Frame", [slot.Id]);
        var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "", root.Id, [], [new(Guid.NewGuid(), "Image", slot.Id)], []);
        var anchor = Node("Frame", [image.Id]);
        var instance = new ComponentInstance(anchor.Id, definition.Id, null, new Dictionary<Guid, ComponentValue>(),
            new Dictionary<Guid, IReadOnlyList<Guid>> { [definition.Slots[0].Id] = [image.Id] });
        var slotConfig = config with { TemplateNodeId = anchor.Id };
        var slotOwner = owner with { ChildIds = [anchor.Id, config.EmptyViewNodeId], Repeater = slotConfig };
        var slotDoc = doc with { Nodes = [slotOwner, anchor, .. doc.Nodes.Skip(1), root, slot],
            Screens = [doc.Screens[0] with { ChildIds = [owner.Id, root.Id] }],
            ComponentDefinitions = [definition], ComponentInstances = [instance] };
        var result = NodeRepeaterEvaluator.Evaluate(slotDoc, slotOwner, slotConfig, Profile);
        Assert.Null(result.Diagnostic);
        Assert.Empty(result.ItemDiagnostics);
        Assert.Equal(new NodeAssetValue(b), result.Items![1].Single(v => v.Property == "asset").Value);
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(slotDoc, doc.Screens[0].Id, Profile, null, default, diagnostics);
        Assert.Empty(diagnostics);
        Assert.Contains(projected.Nodes, n => n.Kind == "Image" && n.Properties.GetValueOrDefault("asset") == new NodeAssetValue(b));

        var nestedEmpty = Node("Text", []);
        var nestedOwner = Node("Frame", [image.Id, nestedEmpty.Id]) with { Repeater = config with
            { Items = Path("images", DataExpectedType.Array), EmptyViewNodeId = nestedEmpty.Id, UseParentItem = true } };
        var outer = config with { TemplateNodeId = nestedOwner.Id, Bindings = [] };
        var parent = owner with { ChildIds = [nestedOwner.Id, config.EmptyViewNodeId], Repeater = outer };
        var fixture = JsonSerializer.Serialize(new { rows = new[] {
            new { id = 1, images = new[] { new { id=1, asset = new { assetId = a }, fit="Contain" } } },
            new { id = 2, images = new[] { new { id=1, asset = new { assetId = b }, fit="Cover" } } }
        } });
        var nestedDoc = doc with { Nodes = [parent, nestedOwner, nestedEmpty, .. doc.Nodes.Skip(1)],
            Datasets = [doc.Datasets[0] with { FixtureJson = fixture }] };
        diagnostics.Clear();
        var nested = PreviewTreeProjection.Expand(nestedDoc, doc.Screens[0].Id, Profile, null, default, diagnostics);
        Assert.Empty(diagnostics);
        var images = nested.Nodes.Where(n => n.Kind == "Image").ToArray();
        Assert.Equal(2, images.Length);
        Assert.Contains(images, n => n.Properties["asset"] == new NodeAssetValue(a));
        Assert.Contains(images, n => n.Properties["asset"] == new NodeAssetValue(b));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    public void CatalogProjectionAndLayoutStayWithinExistingCollectionBudgets(int count)
    {
        var (document, owner, image, config, a, b) = Catalog(2);
        // Keep the 1000-record fixture under the existing 64 KiB Dataset limit.
        // Enum conversion is covered independently by the functional catalog test.
        var fixture = JsonSerializer.Serialize(new { rows = Enumerable.Range(0, count)
            .Select(i => new { i, a = new { assetId = i % 2 == 0 ? a : b } }) });
        Assert.True(DatasetValidator.IsValidFixture(fixture));
        config = config with { ItemKey = "i", Bindings = [new(image.Id, "asset", Path("a", DataExpectedType.Object))] };
        owner = owner with { Repeater = config };
        document = document with
        {
            Nodes = document.Nodes.Select(n => n.Id == owner.Id ? owner : n).ToArray(),
            Datasets = [document.Datasets[0] with { FixtureJson = fixture }]
        };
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
