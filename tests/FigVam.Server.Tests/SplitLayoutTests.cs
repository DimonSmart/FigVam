using FigVam.Domain.Layout;

namespace FigVam.Server.Tests;

public sealed class SplitLayoutTests
{
    private static LayoutNode Node(double width, double height, params Guid[] children) =>
        new(Guid.NewGuid(), LayoutDimension.Fixed(width), LayoutDimension.Fixed(height), children);

    private static LayoutResult Calculate(LayoutNode root, params LayoutNode[] children) =>
        ReferenceLayoutEngine.Calculate(new(root.Id, [root, .. children], new(400, 400)));

    private static LayoutRect Bounds(LayoutResult result, LayoutNode node)
    {
        Assert.Empty(result.Diagnostics);
        return Assert.Single(result.Boxes, box => box.ObjectId == node.Id).Bounds;
    }

    [Theory]
    [InlineData(SplitOrientation.Horizontal)]
    [InlineData(SplitOrientation.Vertical)]
    public void SplitOverridesPanelSizesAndRespectsPadding(SplitOrientation orientation)
    {
        var a = Node(1, 1);
        var b = Node(2, 2);
        var root = Node(220, 220, a.Id, b.Id) with
        {
            Flow = LayoutFlow.Split, SplitOrientation = orientation, SplitRatio = 0.25,
            SplitterThickness = 8, Padding = new(10, 10, 10, 10)
        };
        var result = Calculate(root, a, b);
        var horizontal = orientation == SplitOrientation.Horizontal;
        Assert.Equal(horizontal ? new LayoutRect(10, 10, 48, 200) : new LayoutRect(10, 10, 200, 48), Bounds(result, a));
        Assert.Equal(horizontal ? new LayoutRect(66, 10, 144, 200) : new LayoutRect(10, 66, 200, 144), Bounds(result, b));
        var box = Assert.Single(result.Boxes, x => x.ObjectId == root.Id);
        Assert.Equal(horizontal ? new LayoutRect(58, 10, 8, 200) : new LayoutRect(10, 58, 200, 8), box.SplitterBounds);
    }

    [Fact]
    public void ClampedRatioIsNotPersistentlyChangedAndNestedLayoutReflows()
    {
        var a = Node(20, 20) with { Width = new(LayoutSizeMode.Fixed, 20, 80) };
        var c = Node(1, 1);
        var d = Node(1, 1);
        var b = Node(1, 1, c.Id, d.Id) with { Flow = LayoutFlow.Split, SplitOrientation = SplitOrientation.Vertical };
        var root = Node(206, 106, a.Id, b.Id) with { Flow = LayoutFlow.Split, SplitRatio = 0.25 };
        var result = Calculate(root, a, b, c, d);
        Assert.Equal(80, Bounds(result, a).Width);
        Assert.Equal(new LayoutRect(86, 56, 120, 50), Bounds(result, d));
        Assert.Equal(100, Bounds(Calculate(root with { Width = LayoutDimension.Fixed(406) }, a, b, c, d), a).Width);
        Assert.Equal(0.25, root.SplitRatio);
        Assert.Contains(Calculate(root with { Width = LayoutDimension.Fixed(50) }, a, b, c, d).Diagnostics,
            diagnostic => diagnostic.Code == "impossible-constraint");
    }

    [Fact]
    public void OnePanelFillsAndThirdPanelIsInvalid()
    {
        var a = Node(1, 1);
        var b = Node(1, 1);
        var c = Node(1, 1);
        var root = Node(100, 100, a.Id) with { Flow = LayoutFlow.Split };
        Assert.Equal(new LayoutRect(0, 0, 100, 100), Bounds(Calculate(root, a), a));
        Assert.Contains(Calculate(root with { ChildIds = [a.Id, b.Id, c.Id] }, a, b, c).Diagnostics,
            diagnostic => diagnostic.Code == "invalid-split-panels");
    }
    [Fact]
    public void BothPanelLimitsConstrainTheActualRatio()
    {
        var a = Node(1, 1) with { Width = new(LayoutSizeMode.Fixed, 1, 20, 100) };
        var b = Node(1, 1) with { Width = new(LayoutSizeMode.Fixed, 1, 40, 120) };
        var root = Node(166, 100, a.Id, b.Id) with { Flow = LayoutFlow.Split, SplitRatio = 0 };
        var result = Calculate(root, a, b);
        Assert.Equal(40, Bounds(result, a).Width);
        var box = Assert.Single(result.Boxes, x => x.ObjectId == root.Id);
        Assert.Equal(0.25, box.SplitMinimumRatio);
        Assert.Equal(0.625, box.SplitMaximumRatio);
        Assert.Equal(0.25, box.SplitActualRatio);
        Assert.Equal(160, box.SplitAvailableLength);
        Assert.Equal(100, Bounds(Calculate(root with { SplitRatio = 1 }, a, b), a).Width);
    }
}
