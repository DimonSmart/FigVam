using System.Collections.Immutable;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Tests;

public sealed class ScrollContainerTests
{
    private static readonly VisualNodeProfile Profile = new();
    private static NodeStructure Node(string kind, Guid[]? children = null,
        params (string Name, NodePropertyValue Value)[] properties) =>
        new(Guid.NewGuid(), kind, children ?? [])
        {
            Properties = properties.ToImmutableSortedDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal)
        };

    [Theory]
    [InlineData("ScrollVertical", "Auto")]
    [InlineData("ScrollHorizontal", "Always")]
    [InlineData("ScrollBoth", "Hidden")]
    public void ScrollClipsAtInitialPositionWithoutChangingComputedOrSavedGeometry(string overflow, string scrollbar)
    {
        var child = Node("Button", null, ("x", new NodeNumberValue(120)), ("y", new NodeNumberValue(150)));
        var frame = Node("Frame", [child.Id], ("width", new NodeNumberValue(100)), ("height", new NodeNumberValue(80)),
            ("overflow", new NodeEnumValue(overflow)), ("scrollbarVisibility", new NodeEnumValue(scrollbar)));
        var screen = new ScreenStructure(Guid.NewGuid(), [frame.Id], new(400, 300));
        var document = new DocumentStructure(Guid.NewGuid(), [], [screen], [frame, child]);
        var result = DocumentScreenLayout.Calculate(document, screen.Id, Profile);
        Assert.Empty(result.Diagnostics);
        var bounds = Assert.Single(result.Boxes, b => b.ObjectId == child.Id);
        Assert.Equal(new LayoutRect(120, 150, 120, 40), bounds.Bounds);
        Assert.Equal(new LayoutRect(0, 0, 100, 80), bounds.Clip);
        var visible = DocumentStructureEditor.SetNodeProperty(document, frame.Id, "overflow", new NodeEnumValue("Visible"));
        var legacy = DocumentScreenLayout.Calculate(visible, screen.Id, Profile);
        Assert.Equal(legacy.Boxes.Select(b => b.Bounds), result.Boxes.Select(b => b.Bounds));
        Assert.Equal(new NodeNumberValue(150), child.Properties["y"]);
        Assert.Null(NodePropertyValidator.Validate(Profile, "Frame", "overflow", new NodeEnumValue(overflow)));
        Assert.Null(NodePropertyValidator.Validate(Profile, "Frame", "scrollbarVisibility", new NodeEnumValue(scrollbar)));
        // Button is now a structural content container and shares overflow properties.
        Assert.Null(NodePropertyValidator.Validate(Profile, "Button", "overflow", new NodeEnumValue(overflow)));
        Assert.Null(NodePropertyValidator.Validate(Profile, "Button", "scrollbarVisibility", new NodeEnumValue(scrollbar)));
        Assert.NotNull(NodePropertyValidator.Validate(Profile, "Button", "scrollbarVisibility", new NodeEnumValue("Invalid")));
    }

    [Theory]
    [InlineData("ScrollVertical", "Auto")]
    [InlineData("ScrollHorizontal", "Always")]
    [InlineData("ScrollBoth", "Hidden")]
    public void ButtonContentUsesTheSameScrollClippingAsFrame(string overflow, string scrollbar)
    {
        var child = Node("Ellipse", null, ("x", new NodeNumberValue(120)), ("y", new NodeNumberValue(150)));
        var properties = new (string, NodePropertyValue)[] {
            ("width", new NodeNumberValue(100)), ("height", new NodeNumberValue(80)),
            ("layout", new NodeEnumValue("Free")), ("overflow", new NodeEnumValue(overflow)),
            ("scrollbarVisibility", new NodeEnumValue(scrollbar))
        };
        var button = Node("Button", [child.Id], properties);
        var screen = new ScreenStructure(Guid.NewGuid(), [button.Id], new(400, 300));
        var document = new DocumentStructure(Guid.NewGuid(), [], [screen], [button, child]);
        var result = DocumentScreenLayout.Calculate(document, screen.Id, Profile);
        Assert.Empty(result.Diagnostics);
        var bounds = Assert.Single(result.Boxes, b => b.ObjectId == child.Id);
        Assert.Equal(new LayoutRect(0, 0, 100, 80), bounds.Clip);
        var frame = button with { Kind = "Frame" };
        var reference = DocumentScreenLayout.Calculate(document with { Nodes = [frame, child] }, screen.Id, Profile);
        Assert.Empty(reference.Diagnostics);
        Assert.Equal(reference.Boxes.Select(b => b.Bounds), result.Boxes.Select(b => b.Bounds));
        Assert.Equal(new NodeNumberValue(120), child.Properties["x"]);
    }

    [Theory]
    [InlineData("Vertical", "ScrollVertical", false, 0, 160)]
    [InlineData("Horizontal", "ScrollHorizontal", false, 160, 0)]
    [InlineData("Vertical", "ScrollBoth", true, 90, 0)]
    [InlineData("Horizontal", "ScrollBoth", true, 0, 90)]
    public void RepeatedComponentRowsContributeToLayoutAndHaveStableOccurrenceIds(string flow, string overflow, bool wrap, int lastX, int lastY)
    {
        var label = Node("Text", null, ("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(40)));
        var definitionRoot = Node("Frame", [label.Id], ("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(40)));
        var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "", definitionRoot.Id, [], [], []);
        var template = Node("Frame");
        var empty = Node("Text", null, ("text", new NodeStringValue("Empty")));
        var dataset = new DocumentDataset(Guid.NewGuid(), "Rows", "[1,2,3,4,5]");
        var owner = Node("Frame", [template.Id, empty.Id], ("layout", new NodeEnumValue(flow)),
            ("overflow", new NodeEnumValue(overflow)), ("width", new NodeNumberValue(80)), ("height", new NodeNumberValue(80)),
            ("layoutWrap", new NodeBooleanValue(wrap)), ("lineGap", new NodeNumberValue(5))) with
        {
            Repeater = new(dataset.Id, new([], ExpectedType: DataExpectedType.Array), template.Id, empty.Id, [])
        };
        var screen = new ScreenStructure(Guid.NewGuid(), [owner.Id], new(300, 300));
        var componentScreen = new ScreenStructure(Guid.NewGuid(), [definitionRoot.Id], new(300, 300));
        var document = new DocumentStructure(Guid.NewGuid(), [], [screen, componentScreen], [owner, template, empty, definitionRoot, label])
        {
            Datasets = [dataset], ComponentDefinitions = [definition],
            ComponentInstances = [new(template.Id, definition.Id, null, new Dictionary<Guid, ComponentValue>(),
                new Dictionary<Guid, IReadOnlyList<Guid>>())]
        };
        List<LayoutDiagnostic> diagnostics = [];
        var projected = PreviewTreeProjection.Expand(document, screen.Id, Profile, null, TokenTheme.Light, diagnostics);
        Assert.Empty(diagnostics);
        var rows = projected.Nodes.Single(n => n.Id == owner.Id).ChildIds;
        Assert.Equal(5, rows.Count);
        Assert.Equal(5, rows.Distinct().Count());
        Assert.All(rows, row => Assert.Single(projected.Nodes.Single(n => n.Id == row).ChildIds));
        Assert.Equal(rows.ToArray(), PreviewTreeProjection.Expand(document, screen.Id, Profile, null, TokenTheme.Light, [])
            .Nodes.Single(n => n.Id == owner.Id).ChildIds.ToArray());
        var layout = DocumentScreenLayout.Calculate(projected, screen.Id, Profile);
        Assert.Empty(layout.Diagnostics);
        var last = Assert.Single(layout.Boxes, b => b.ObjectId == rows[^1]);
        Assert.Equal(new LayoutRect(lastX, lastY, 40, 40), last.Bounds);
        Assert.Equal(new LayoutRect(0, 0, 80, 80), last.Clip);
        Assert.Equal(new[] { template.Id, empty.Id }, owner.ChildIds);
        Assert.Equal(5, document.Nodes.Count);

        var emptyDocument = document with { Datasets = [dataset with { FixtureJson = "[]" }] };
        var emptyPreview = PreviewTreeProjection.Expand(emptyDocument, screen.Id, Profile, null, TokenTheme.Light, []);
        var emptyId = Assert.Single(emptyPreview.Nodes.Single(n => n.Id == owner.Id).ChildIds);
        Assert.Equal(new NodeStringValue("Empty"), emptyPreview.Nodes.Single(n => n.Id == emptyId).Properties["text"]);
    }

    [Fact]
    public void RepeatedComponentContentAndCrossAxisFillUseViewport()
    {
        var label = Node("Text", null, ("text", new NodeStringValue("Row")),
            ("widthMode", new NodeEnumValue("Fill")), ("heightMode", new NodeEnumValue("Content")));
        var root = Node("Frame", [label.Id], ("widthMode", new NodeEnumValue("Fill")),
            ("heightMode", new NodeEnumValue("Content")), ("layout", new NodeEnumValue("Vertical")),
            ("paddingTop", new NodeNumberValue(5)), ("paddingBottom", new NodeNumberValue(5)));
        var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "", root.Id, [], [], []);
        var template = Node("Frame");
        var empty = Node("Text", null, ("text", new NodeStringValue("Empty")));
        var dataset = new DocumentDataset(Guid.NewGuid(), "Rows", "[1,2,3,4,5]");
        var owner = Node("Frame", [template.Id, empty.Id], ("layout", new NodeEnumValue("Vertical")),
            ("overflow", new NodeEnumValue("ScrollVertical")), ("width", new NodeNumberValue(100)),
            ("height", new NodeNumberValue(60)), ("gap", new NodeNumberValue(2)),
            ("paddingLeft", new NodeNumberValue(5)), ("paddingRight", new NodeNumberValue(5))) with
        {
            Repeater = new(dataset.Id, new([], ExpectedType: DataExpectedType.Array), template.Id, empty.Id, [])
        };
        var screen = new ScreenStructure(Guid.NewGuid(), [owner.Id], new(300, 300));
        var componentScreen = new ScreenStructure(Guid.NewGuid(), [root.Id], new(300, 300));
        var doc = new DocumentStructure(Guid.NewGuid(), [], [screen, componentScreen], [owner, template, empty, root, label])
        {
            Datasets = [dataset], ComponentDefinitions = [definition],
            ComponentInstances = [new(template.Id, definition.Id, null, new Dictionary<Guid, ComponentValue>(),
                new Dictionary<Guid, IReadOnlyList<Guid>>())]
        };
        List<LayoutDiagnostic> diagnostics = [];
        var projected = PreviewTreeProjection.Expand(doc, screen.Id, Profile, null, TokenTheme.Light, diagnostics);
        Assert.Empty(diagnostics);
        var layout = DocumentScreenLayout.Calculate(projected, screen.Id, Profile);
        Assert.Empty(layout.Diagnostics);
        var rows = projected.Nodes.Single(n => n.Id == owner.Id).ChildIds;
        Assert.Equal(5, rows.Count);
        Assert.Equal(new LayoutRect(5, 128, 90, 30), Assert.Single(layout.Boxes, b => b.ObjectId == rows[^1]).Bounds);
        var lastLabel = projected.Nodes.Single(n => n.Id == rows[^1]).ChildIds.Single();
        Assert.Equal(new LayoutRect(5, 133, 90, 20), Assert.Single(layout.Boxes, b => b.ObjectId == lastLabel).Bounds);
        Assert.Equal(new[] { template.Id, empty.Id }, owner.ChildIds);
        Assert.False(root.Properties.ContainsKey("width"));
    }

}
