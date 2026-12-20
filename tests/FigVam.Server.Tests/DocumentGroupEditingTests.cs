using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;
using FigVam.Domain.Preview;

namespace FigVam.Server.Tests;

public sealed class DocumentGroupEditingTests
{
    private readonly VisualNodeProfile profile = new();
    private static NodeStructure Frame(double x, double y, double w = 30, double h = 20)
    {
        var n = new NodeStructure(Guid.NewGuid(), "Frame", []);
        return n with { Properties = n.Properties.Add("x", new NodeNumberValue(x)).Add("y", new NodeNumberValue(y))
            .Add("width", new NodeNumberValue(w)).Add("height", new NodeNumberValue(h)) };
    }

    private static DocumentStructure Make(params NodeStructure[] nodes)
    {
        var screen = new ScreenStructure(Guid.NewGuid(), nodes.Select(n => n.Id).ToArray(), new(800, 600));
        return new(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], nodes);
    }

    private DocumentStructure Edit(DocumentStructure doc, string action, Guid id, params Guid[] children)
    {
        var result = DocumentGroupEditing.Apply(doc, profile, action, id, children);
        Assert.Equal("ACCEPTED", result.Code);
        return Assert.IsType<DocumentStructure>(result.Document);
    }

    private LayoutBox Box(DocumentStructure doc, Guid id)
    {
        var result = DocumentScreenLayout.Calculate(doc, doc.Screens[0].Id, profile);
        Assert.Empty(result.Diagnostics);
        return Assert.Single(result.Boxes, b => b.ObjectId == id);
    }

    [Fact]
    public void OverlappingNonAdjacentSiblingsKeepGeometryAndPaintOrder()
    {
        var a = Frame(10, 20);
        var b = Frame(15, 25);
        var c = Frame(20, 30);
        var doc = Make(a, b, c);
        var id = Guid.NewGuid();
        var grouped = Edit(doc, "group", id, c.Id, a.Id);
        Assert.Equal(new[] { b.Id, id }, grouped.Screens[0].ChildIds);
        var group = Assert.Single(grouped.Nodes, n => n.Id == id);
        Assert.Equal("Group", group.Kind);
        Assert.Equal(new[] { a.Id, c.Id }, group.ChildIds);
        Assert.Equal(Box(doc, a.Id).Bounds, Box(grouped, a.Id).Bounds);
        Assert.Equal(Box(doc, c.Id).Bounds, Box(grouped, c.Id).Bounds);
        Assert.Equal(new LayoutRect(10, 20, 40, 30), Box(grouped, id).Bounds);
        var ungrouped = Edit(grouped, "ungroup", id);
        Assert.Equal(new[] { b.Id, a.Id, c.Id }, ungrouped.Screens[0].ChildIds);
        Assert.Equal(Box(doc, a.Id).Bounds, Box(ungrouped, a.Id).Bounds);
        Assert.DoesNotContain(ungrouped.Nodes, n => n.Id == id);
    }

    [Theory]
    [InlineData(null, "Group")]
    [InlineData("Login form", "Login form")]
    [InlineData("", "")]
    [InlineData("  ", "  ")]
    public void GroupNameUsesNodeNamingRulesWithoutChangingGeometry(string? name, string expectedName)
    {
        var a = Frame(10, 20);
        var b = Frame(40, 50);
        var doc = Make(a, b);
        var variant = new ScreenVariant(Guid.NewGuid(), "Other", [new(a.Id, "x", new NodeNumberValue(100))]);
        doc = doc with { Screens = [doc.Screens[0] with { Variants = [variant] }] };
        var id = Guid.NewGuid();
        var baseline = Edit(doc, "group", id, a.Id, b.Id);
        var result = DocumentGroupEditing.Apply(doc, profile, "group", id, [a.Id, b.Id], name);
        Assert.Equal("ACCEPTED", result.Code);
        var grouped = Assert.IsType<DocumentStructure>(result.Document);
        Assert.Equal(expectedName, Assert.Single(grouped.Nodes, n => n.Id == id).Name);
        Assert.Equal(Box(baseline, a.Id).Bounds, Box(grouped, a.Id).Bounds);
        Assert.Equal(Box(baseline, b.Id).Bounds, Box(grouped, b.Id).Bounds);
        Assert.Equal(Box(baseline, id).Bounds, Box(grouped, id).Bounds);
        Assert.Equal(baseline.Screens[0].Variants[0].Overrides.ToArray(), grouped.Screens[0].Variants[0].Overrides.ToArray());
    }

    [Fact]
    public void InvalidGroupNameIsRejectedBeforeCreatingGroup()
    {
        var a = Frame(10, 20);
        var b = Frame(40, 50);
        var doc = Make(a, b);
        var id = Guid.NewGuid();
        foreach (var name in new[] { "bad\nname", new string('x', 257) })
        {
            var result = DocumentGroupEditing.Apply(doc, profile, "group", id, [a.Id, b.Id], name);
            Assert.Equal("INVALID_NODE_METADATA", result.Code);
            Assert.Null(result.Document);
            Assert.Equal(new[] { a.Id, b.Id }, doc.Screens[0].ChildIds);
            Assert.DoesNotContain(doc.Nodes, n => n.Id == id);
        }
        var valid = DocumentGroupEditing.Apply(doc, profile, "group", id, [a.Id, b.Id], new string('x', 256));
        Assert.Equal("ACCEPTED", valid.Code);
        Assert.Equal(new string('x', 256), Assert.Single(valid.Document!.Nodes, n => n.Id == id).Name);
    }

    [Fact]
    public void GroupBoundsFollowChildrenAndUngroupComposesTransforms()
    {
        var a = Frame(5, 7);
        var b = Frame(40, 30);
        var doc = Make(a, b);
        var id = Guid.NewGuid();
        var grouped = Edit(doc, "group", id, a.Id, b.Id);
        grouped = DocumentStructureEditor.SetNodeProperty(grouped, a.Id, "x", new NodeNumberValue(-10));
        var box = Box(grouped, id);
        Assert.Equal(-5, box.Bounds.X, 8);
        Assert.Equal(10, box.OriginX!.Value, 8);
        grouped = DocumentStructureEditor.SetNodeProperties(grouped, id,
            [new("x", new NodeNumberValue(10)), new("y", new NodeNumberValue(20)),
             new("rotation", new NodeNumberValue(90)), new("transformScale", new NodeNumberValue(2))]);
        var ungrouped = Edit(grouped, "ungroup", id);
        var node = Assert.Single(ungrouped.Nodes, n => n.Id == a.Id);
        double Number(string key) => Assert.IsType<NodeNumberValue>(node.Properties[key]).Value;
        Assert.Equal(10, Number("x"), 8);
        Assert.Equal(0, Number("y"), 8);
        Assert.Equal(90, Number("rotation"), 8);
        Assert.Equal(2, Number("transformScale"), 8);
        Assert.Equal(30, Number("width"), 8);
    }

    [Fact]
    public void UngroupKeepsCenteredAndLegacyChildrenInPlaceAfterCenteredGroupRotation()
    {
        var a = Frame(10, 20);
        a = a with { Properties = a.Properties.Add("rotationOrigin", new NodeEnumValue("Center")) };
        var b = Frame(60, 30);
        var id = Guid.NewGuid();
        var grouped = Edit(Make(a, b), "group", id, a.Id, b.Id);
        grouped = DocumentStructureEditor.SetNodeProperties(grouped, id,
            [new("rotation", new NodeNumberValue(90)), new("rotationOrigin", new NodeEnumValue("Center"))]);

        var flattened = Edit(grouped, "ungroup", id);
        var centered = Box(flattened, a.Id).Bounds;
        var legacy = Box(flattened, b.Id).Bounds;
        Assert.Equal(40, centered.X, 8);
        Assert.Equal(0, centered.Y, 8);
        Assert.Equal(55, legacy.X, 8);
        Assert.Equal(45, legacy.Y, 8);
        Assert.Equal(new NodeNumberValue(90), flattened.Nodes.Single(n => n.Id == a.Id).Properties["rotation"]);
        Assert.Equal(new NodeEnumValue("Center"), flattened.Nodes.Single(n => n.Id == a.Id).Properties["rotationOrigin"]);
    }

    [Fact]
    public void VariantGeometryAndNestedGroupsSurviveStructuralEdits()
    {
        var a = Frame(10, 20);
        var b = Frame(60, 70);
        var c = Frame(120, 140);
        var doc = Make(a, b, c);
        var variant = new ScreenVariant(Guid.NewGuid(), "Other", [new(a.Id, "x", new NodeNumberValue(100)),
            new(a.Id, "visible", new NodeBooleanValue(false))]);
        doc = doc with { Screens = [doc.Screens[0] with { Variants = [variant] }] };
        var g = Guid.NewGuid();
        var outer = Guid.NewGuid();
        var grouped = Edit(doc, "group", g, a.Id, b.Id);
        grouped = Edit(grouped, "group", outer, g, c.Id);
        var ungrouped = Edit(grouped, "ungroup", outer);
        Assert.Equal("Group", Assert.Single(ungrouped.Nodes, n => n.Id == g).Kind);
        ungrouped = Edit(ungrouped, "ungroup", g);
        var overrides = ungrouped.Screens[0].Variants[0].Overrides;
        Assert.Contains(overrides, o => o.NodeId == a.Id && o.Property == "x" && o.Value == new NodeNumberValue(100));
        Assert.Contains(overrides, o => o.NodeId == a.Id && o.Property == "visible" && o.Value == new NodeBooleanValue(false));
    }

    [Fact]
    public void GroupingAndUngroupingAnchoredAbsoluteChildrenPreservesVisualBounds()
    {
        var a = Frame(12, 8, 30, 20);
        a = a with { Properties = a.Properties.Add("positionMode", new NodeEnumValue("Absolute"))
            .Add("horizontalConstraint", new NodeEnumValue("End")) };
        var b = Frame(10, 15, 20, 20);
        b = b with { Properties = b.Properties.Add("positionMode", new NodeEnumValue("Absolute")) };
        var parent = Frame(10, 10, 400, 200);
        parent = parent with { ChildIds = [a.Id, b.Id], Properties = parent.Properties
            .Add("layout", new NodeEnumValue("Horizontal")).Add("paddingLeft", new NodeNumberValue(8)) };
        var doc = Make(parent) with { Nodes = [parent, a, b] };
        var expectedA = Box(doc, a.Id).Bounds;
        var expectedB = Box(doc, b.Id).Bounds;
        var id = Guid.NewGuid();
        var grouped = Edit(doc, "group", id, a.Id, b.Id);
        Assert.Equal(expectedA, Box(grouped, a.Id).Bounds);
        Assert.Equal(expectedB, Box(grouped, b.Id).Bounds);
        var ungrouped = Edit(grouped, "ungroup", id);
        Assert.Equal(expectedA, Box(ungrouped, a.Id).Bounds);
        Assert.Equal(expectedB, Box(ungrouped, b.Id).Bounds);
    }

    [Fact]
    public void StackTreatsGroupAsOneItemAndCanUngroup()
    {
        var a = Frame(0, 0); var b = Frame(0, 0); var c = Frame(0, 0);
        var parent = Frame(10, 10, 400, 200);
        parent = parent with { ChildIds = [a.Id, b.Id, c.Id],
            Properties = parent.Properties.Add("layout", new NodeEnumValue("Horizontal")).Add("gap", new NodeNumberValue(10)) };
        var doc = Make(parent);
        doc = doc with { Nodes = [parent, a, b, c] };
        var id = Guid.NewGuid();
        var grouped = Edit(doc, "group", id, a.Id, c.Id);
        Assert.Equal(new[] { b.Id, id }, Assert.Single(grouped.Nodes, n => n.Id == parent.Id).ChildIds);
        Assert.Equal(110, Box(grouped, id).Bounds.Width, 8);
        var ungrouped = Edit(grouped, "ungroup", id);
        Assert.Equal(new[] { b.Id, a.Id, c.Id }, Assert.Single(ungrouped.Nodes, n => n.Id == parent.Id).ChildIds);
        Assert.Equal(50, Box(ungrouped, a.Id).Bounds.X, 8);
    }

    [Fact]
    public void ConvertsAnOrdinaryFrameWithoutMovingItsChildren()
    {
        var child = Frame(5, 6);
        var frame = Frame(10, 20, 200, 150) with { ChildIds = [child.Id], Name = "Container" };
        var doc = Make(frame) with { Nodes = [frame, child] };
        var variant = new ScreenVariant(Guid.NewGuid(), "Offset", [new(child.Id, "x", new NodeNumberValue(20))]);
        doc = doc with { Screens = [doc.Screens[0] with { Variants = [variant] }] };
        Assert.Equal("UNSUPPORTED_NODE_KIND", DocumentGroupEditing.Apply(doc, profile, "ungroup", frame.Id).Code);

        var converted = Edit(doc, "convert-group", frame.Id);
        var group = Assert.Single(converted.Nodes, n => n.Id == frame.Id);
        Assert.Equal("Group", group.Kind);
        Assert.Equal(frame.Name, group.Name);
        Assert.Equal(new[] { child.Id }, group.ChildIds);
        Assert.Equal(Box(doc, child.Id).Bounds, Box(converted, child.Id).Bounds);
        Assert.Equal(variant.Overrides.ToArray(), converted.Screens[0].Variants[0].Overrides.ToArray());
    }

    [Fact]
    public void ConversionRejectsStylingLayoutAndExplicitlyEmptyFrames()
    {
        var child = Frame(0, 0);
        var frame = Frame(10, 20, 200, 150) with { ChildIds = [child.Id] };
        var doc = Make(frame) with { Nodes = [frame, child] };

        var styled = DocumentStructureEditor.SetNodeProperty(doc, frame.Id, "backgroundColor", new NodeColorValue(255, 0, 0));
        Assert.Equal("FRAME_CONVERSION_INCOMPATIBLE", DocumentGroupEditing.Apply(styled, profile, "convert-group", frame.Id).Code);
        var variant = new ScreenVariant(Guid.NewGuid(), "Styled", [new(frame.Id, "backgroundColor", new NodeColorValue(255, 0, 0))]);
        var variantStyled = doc with { Screens = [doc.Screens[0] with { Variants = [variant] }] };
        Assert.Null(DocumentGroupEditing.Apply(variantStyled, profile, "convert-group", frame.Id).Document);
        var auto = DocumentStructureEditor.SetNodeProperty(doc, frame.Id, "layout", new NodeEnumValue("Horizontal"));
        Assert.Null(DocumentGroupEditing.Apply(auto, profile, "convert-group", frame.Id).Document);
        var empty = Make(frame with { ChildIds = [] });
        Assert.Equal("FRAME_CONVERSION_EMPTY", DocumentGroupEditing.Apply(empty, profile, "convert-group", frame.Id).Code);

        var centered = DocumentStructureEditor.SetNodeProperties(doc, frame.Id,
            [new("rotation", new NodeNumberValue(90)), new("rotationOrigin", new NodeEnumValue("Center"))]);
        var result = DocumentGroupEditing.Apply(centered, profile, "convert-group", frame.Id);
        Assert.Equal("FRAME_CONVERSION_CHANGES_LAYOUT", result.Code);
        Assert.Null(result.Document);
    }

    [Fact]
    public void DuplicateCopiesSubtreeAndVariantOverridesWithNewIds()
    {
        var a = Frame(10, 20);
        var b = Frame(50, 60);
        var doc = Make(a, b);
        doc = doc with { Screens = [doc.Screens[0] with { Variants = [new ScreenVariant(Guid.NewGuid(), "Other",
            [new(a.Id, "visible", new NodeBooleanValue(false))])] }] };
        var id = Guid.NewGuid();
        var grouped = Edit(doc, "group", id, a.Id, b.Id);
        var copyId = Guid.NewGuid();
        var copied = Edit(grouped, "duplicate-group", copyId, id);
        Assert.Equal(new[] { id, copyId }, copied.Screens[0].ChildIds);
        var copy = Assert.Single(copied.Nodes, n => n.Id == copyId);
        Assert.Equal(2, copy.ChildIds.Count);
        Assert.DoesNotContain(a.Id, copy.ChildIds);
        Assert.Contains(copied.Screens[0].Variants[0].Overrides, o => o.NodeId == copy.ChildIds[0] && o.Property == "visible");
        Assert.Equal(Box(grouped, id).Bounds, Box(copied, copyId).Bounds);
    }
}
