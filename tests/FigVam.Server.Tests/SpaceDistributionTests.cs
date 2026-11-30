using FigVam.Domain.Documents;
using FigVam.Domain.Layout;

namespace FigVam.Server.Tests;

public sealed class SpaceDistributionTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var flow in new[] { LayoutFlow.Horizontal, LayoutFlow.Vertical })
        {
            yield return [flow, LayoutAlignment.SpaceBetween, 10d, 100d, 190d];
            yield return [flow, LayoutAlignment.SpaceAround, 30d, 100d, 170d];
            yield return [flow, LayoutAlignment.SpaceEvenly, 40d, 100d, 160d];
        }
    }

    private static LayoutNode Node(double size = 20, params Guid[] children) =>
        new(Guid.NewGuid(), LayoutDimension.Fixed(size), LayoutDimension.Fixed(size), children);

    private static LayoutResult Calculate(LayoutNode root, params LayoutNode[] children) =>
        ReferenceLayoutEngine.Calculate(new(root.Id, [root, .. children], new(300, 300)));

    private static LayoutRect Bounds(LayoutResult result, LayoutNode node)
    {
        Assert.Empty(result.Diagnostics);
        return Assert.Single(result.Boxes, b => b.ObjectId == node.Id).Bounds;
    }

    private static double Position(LayoutRect bounds, LayoutFlow flow) =>
        flow == LayoutFlow.Horizontal ? bounds.X : bounds.Y;

    private static LayoutNode Along(LayoutNode node, LayoutFlow flow, LayoutDimension dimension) =>
        flow == LayoutFlow.Horizontal ? node with { Width = dimension } : node with { Height = dimension };

    [Theory]
    [MemberData(nameof(Cases))]
    public void DistributionUsesFinalSizesPaddingGapAndOnlyFlowChildren(
        LayoutFlow flow, LayoutAlignment alignment, double first, double middle, double last)
    {
        var fixedChild = Node();
        var content = Along(Node() with { IntrinsicSize = new(20, 20) }, flow, LayoutDimension.Content());
        var fill = Along(Node(), flow, LayoutDimension.Fill(min: 15, max: 20));
        var absolute = Node(200) with { OutOfFlow = true, X = 3, Y = 4 };
        var root = Node(220, fixedChild.Id, absolute.Id, content.Id, fill.Id) with
        {
            Flow = flow, MainAlignment = alignment, Padding = new(10, 10, 10, 10), Gap = 10,
            CrossAlignment = LayoutAlignment.End
        };
        var result = Calculate(root, fixedChild, content, fill, absolute);
        foreach (var (child, offset) in new[] { (fixedChild, first), (content, middle), (fill, last) })
        {
            var bounds = Bounds(result, child);
            Assert.Equal(flow == LayoutFlow.Horizontal ? new LayoutRect(offset, 190, 20, 20)
                : new LayoutRect(190, offset, 20, 20), bounds);
        }
        Assert.Equal(new LayoutRect(13, 14, 200, 200), Bounds(result, absolute));
        Assert.Equal(new[] { root.Id, fixedChild.Id, absolute.Id, content.Id, fill.Id },
            result.Boxes.Select(b => b.ObjectId));
    }

    [Theory]
    [InlineData(LayoutFlow.Horizontal, LayoutAlignment.SpaceBetween)]
    [InlineData(LayoutFlow.Horizontal, LayoutAlignment.SpaceAround)]
    [InlineData(LayoutFlow.Horizontal, LayoutAlignment.SpaceEvenly)]
    [InlineData(LayoutFlow.Vertical, LayoutAlignment.SpaceBetween)]
    [InlineData(LayoutFlow.Vertical, LayoutAlignment.SpaceAround)]
    [InlineData(LayoutFlow.Vertical, LayoutAlignment.SpaceEvenly)]
    public void EmptySingleExactFitOverflowAndUncappedFill(LayoutFlow flow, LayoutAlignment alignment)
    {
        var a = Node();
        var b = Node();
        var root = Node(100, a.Id) with
        {
            Flow = flow, MainAlignment = alignment, Gap = 10, Padding = new(10, 10, 10, 10)
        };
        Assert.Single(Calculate(root with { ChildIds = [] }).Boxes);
        var single = Calculate(root, a);
        Assert.Equal(alignment == LayoutAlignment.SpaceBetween ? 10 : 40, Position(Bounds(single, a), flow));

        foreach (var size in new[] { 70d, 60d })
        {
            var tight = Along(root with { ChildIds = [a.Id, b.Id] }, flow, LayoutDimension.Fixed(size));
            var result = Calculate(tight, a, b);
            Assert.Equal(10, Position(Bounds(result, a), flow));
            Assert.Equal(40, Position(Bounds(result, b), flow));
        }

        root = root with { ChildIds = [a.Id, b.Id] };
        b = Along(b, flow, LayoutDimension.Fill());
        var filled = Calculate(root, a, b);
        Assert.Equal(10, Position(Bounds(filled, a), flow));
        Assert.Equal(40, Position(Bounds(filled, b), flow));
        var bounds = Bounds(filled, b);
        Assert.Equal(50, flow == LayoutFlow.Horizontal ? bounds.Width : bounds.Height);

        b = Along(b, flow, LayoutDimension.Fill(min: 65));
        var overflow = Calculate(root, a, b);
        Assert.Equal(40, Position(Bounds(overflow, b), flow));
        bounds = Bounds(overflow, b);
        Assert.Equal(65, flow == LayoutFlow.Horizontal ? bounds.Width : bounds.Height);
    }

    [Theory]
    [InlineData(LayoutAlignment.SpaceBetween, 5d, 70.5d, 146d)]
    [InlineData(LayoutAlignment.SpaceAround, 21.8333333333333d, 70.5d, 129.166666666667d)]
    [InlineData(LayoutAlignment.SpaceEvenly, 30.25d, 70.5d, 120.75d)]
    public void UnequalChildrenKeepFractionalSpaceAndAsymmetricPadding(
        LayoutAlignment alignment, double first, double middle, double last)
    {
        var a = Node(15);
        var b = Node(25);
        var c = Node(35);
        var root = Node(190, a.Id, b.Id, c.Id) with
        {
            Flow = LayoutFlow.Horizontal, MainAlignment = alignment,
            Padding = new(5, 2, 9, 3), Gap = 0
        };
        var result = Calculate(root, a, b, c);
        Assert.Equal(first, Bounds(result, a).X, 10);
        Assert.Equal(middle, Bounds(result, b).X, 10);
        Assert.Equal(last, Bounds(result, c).X, 10);
    }

    [Theory]
    [InlineData(LayoutAlignment.SpaceBetween)]
    [InlineData(LayoutAlignment.SpaceAround)]
    [InlineData(LayoutAlignment.SpaceEvenly)]
    public void FreePositioningIsUnchangedAndCrossAndTextRejectDistribution(LayoutAlignment alignment)
    {
        var a = Node() with { X = 7, Y = 13 };
        var root = Node(100, a.Id) with { MainAlignment = alignment };
        Assert.Equal(new LayoutRect(7, 13, 20, 20), Bounds(Calculate(root, a), a));
        var invalid = Calculate(root with { Flow = LayoutFlow.Horizontal, CrossAlignment = alignment }, a);
        Assert.Contains(invalid.Diagnostics, d => d.Property == "CrossAlignment");
        Assert.Empty(invalid.Boxes);

        var profile = new VisualNodeProfile();
        var value = new NodeEnumValue(alignment.ToString());
        Assert.Null(NodePropertyValidator.Validate(profile, "Frame", "mainAlignment", value));
        Assert.NotNull(NodePropertyValidator.Validate(profile, "Frame", "crossAlignment", value));
        Assert.NotNull(NodePropertyValidator.Validate(profile, "Text", "textAlignment", value));
        Assert.Equal(new NodeEnumValue("Start"), profile.GetProperty("Frame", "mainAlignment")!.DefaultValue);
    }
}
