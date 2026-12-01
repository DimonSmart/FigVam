using FigVam.Domain.Layout;

namespace FigVam.Server.Tests;

public sealed class WrapLayoutTests
{
    private static LayoutNode Node(double main, double cross, bool horizontal, params Guid[] children) =>
        new(Guid.NewGuid(), LayoutDimension.Fixed(horizontal ? main : cross),
            LayoutDimension.Fixed(horizontal ? cross : main), children);

    private static LayoutResult Calculate(LayoutNode root, params LayoutNode[] children) =>
        ReferenceLayoutEngine.Calculate(new(root.Id, [root, .. children], new(400, 400)));

    private static LayoutRect Bounds(LayoutResult result, LayoutNode node)
    {
        Assert.Empty(result.Diagnostics);
        return Assert.Single(result.Boxes, b => b.ObjectId == node.Id).Bounds;
    }

    private static LayoutRect Rect(bool horizontal, double main, double cross, double mainSize, double crossSize) =>
        horizontal ? new(main, cross, mainSize, crossSize) : new(cross, main, crossSize, mainSize);

    private static LayoutNode Along(LayoutNode node, bool horizontal, LayoutDimension dimension) =>
        horizontal ? node with { Width = dimension } : node with { Height = dimension };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExactFitResizeOverflowAndAbsoluteChildrenPreserveOrder(bool horizontal)
    {
        var a = Node(40, 20, horizontal);
        var b = Node(40, 30, horizontal);
        var c = Node(91, 10, horizontal);
        var d = Node(30, 15, horizontal);
        var absolute = Node(200, 200, horizontal) with { OutOfFlow = true, X = 7, Y = 8 };
        var root = Node(100, 200, horizontal, a.Id, absolute.Id, b.Id, c.Id, d.Id) with
        {
            Flow = horizontal ? LayoutFlow.Horizontal : LayoutFlow.Vertical, Wrap = true,
            Gap = 10, LineGap = 5, Padding = new(5, 5, 5, 5), CrossAlignment = LayoutAlignment.End
        };
        var result = Calculate(root, a, b, c, d, absolute);
        Assert.Equal(Rect(horizontal, 5, 15, 40, 20), Bounds(result, a));
        Assert.Equal(Rect(horizontal, 55, 5, 40, 30), Bounds(result, b));
        Assert.Equal(Rect(horizontal, 5, 40, 91, 10), Bounds(result, c));
        Assert.Equal(Rect(horizontal, 5, 55, 30, 15), Bounds(result, d));
        Assert.Equal(new LayoutRect(12, 13, 200, 200), Bounds(result, absolute));
        Assert.Equal(new[] { root.Id, a.Id, absolute.Id, b.Id, c.Id, d.Id }, result.Boxes.Select(box => box.ObjectId));

        var resized = Calculate(Along(root, horizontal, LayoutDimension.Fixed(99)), a, b, c, d, absolute);
        Assert.Equal(Rect(horizontal, 5, 30, 40, 30), Bounds(resized, b));
        var disabled = Calculate(root with { Wrap = false }, a, b, c, d, absolute);
        Assert.Equal(105, horizontal ? Bounds(disabled, c).X : Bounds(disabled, c).Y);
        Assert.Single(Calculate(root with { ChildIds = [] }).Boxes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WeightedFillIsAllocatedIndependentlyAndCrossFillUsesLineSize(bool horizontal)
    {
        var a = Along(Node(20, 30, horizontal), horizontal, LayoutDimension.Fill(1, 20, 35));
        var b = Along(Node(20, 15, horizontal), horizontal, LayoutDimension.Fill(3, 20));
        b = Along(b, !horizontal, LayoutDimension.Fill(min: 5, max: 25));
        var c = Node(70, 10, horizontal);
        var d = Along(Node(10, 5, horizontal), horizontal, LayoutDimension.Fill(min: 10, max: 15));
        var root = Node(100, 100, horizontal, a.Id, b.Id, c.Id, d.Id) with
        {
            Flow = horizontal ? LayoutFlow.Horizontal : LayoutFlow.Vertical, Wrap = true, Gap = 10, LineGap = 7,
            MainAlignment = LayoutAlignment.SpaceBetween, CrossAlignment = LayoutAlignment.End
        };
        var result = Calculate(root, a, b, c, d);
        Assert.Equal(Rect(horizontal, 0, 0, 22.5, 30), Bounds(result, a));
        Assert.Equal(Rect(horizontal, 32.5, 5, 67.5, 25), Bounds(result, b));
        Assert.Equal(Rect(horizontal, 0, 37, 70, 10), Bounds(result, c));
        Assert.Equal(Rect(horizontal, 85, 42, 15, 5), Bounds(result, d));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContentUsesNaturalMainSizeOrMaximumAndSumOfLineSizes(bool horizontal)
    {
        var a = Node(40, 20, horizontal);
        var b = Node(40, 30, horizontal);
        var c = Node(40, 10, horizontal);
        var root = Node(200, 200, horizontal, a.Id, b.Id, c.Id) with
        {
            Flow = horizontal ? LayoutFlow.Horizontal : LayoutFlow.Vertical, Wrap = true,
            Gap = 10, LineGap = 5, Padding = new(5, 5, 5, 5)
        };
        root = Along(Along(root, horizontal, LayoutDimension.Content()), !horizontal, LayoutDimension.Content());
        Assert.Equal(Rect(horizontal, 0, 0, 150, 40), Bounds(Calculate(root, a, b, c), root));
        root = Along(root, horizontal, LayoutDimension.Content(max: 100));
        var result = Calculate(root, a, b, c);
        Assert.Equal(Rect(horizontal, 0, 0, 100, 55), Bounds(result, root));
        Assert.Equal(Rect(horizontal, 5, 40, 40, 10), Bounds(result, c));
        var empty = root with { ChildIds = [] };
        Assert.Equal(Rect(horizontal, 0, 0, 10, 10), Bounds(Calculate(empty), empty));
    }

    [Theory]
    [InlineData(LayoutAlignment.Start, 0, 50, 0)]
    [InlineData(LayoutAlignment.Center, 5, 55, 30)]
    [InlineData(LayoutAlignment.End, 10, 60, 60)]
    [InlineData(LayoutAlignment.SpaceBetween, 0, 60, 0)]
    [InlineData(LayoutAlignment.SpaceAround, 2.5, 57.5, 30)]
    [InlineData(LayoutAlignment.SpaceEvenly, 10d / 3, 50 + 20d / 3, 30)]
    public void MainAlignmentIsIndependentInEachLine(LayoutAlignment alignment, double first, double second, double last)
    {
        foreach (var horizontal in new[] { true, false })
        {
            var a = Node(40, 20, horizontal);
            var b = Node(40, 30, horizontal);
            var c = Node(40, 10, horizontal);
            var root = Node(100, 100, horizontal, a.Id, b.Id, c.Id) with
            {
                Flow = horizontal ? LayoutFlow.Horizontal : LayoutFlow.Vertical, Wrap = true,
                MainAlignment = alignment, CrossAlignment = LayoutAlignment.Center, Gap = 10, LineGap = 5
            };
            var result = Calculate(root, a, b, c);
            foreach (var (child, main, cross) in new[] { (a, first, 5d), (b, second, 0d), (c, last, 35d) })
            {
                var bounds = Bounds(result, child);
                Assert.Equal(main, horizontal ? bounds.X : bounds.Y, 9);
                Assert.Equal(cross, horizontal ? bounds.Y : bounds.X, 9);
            }
        }
    }

    [Fact]
    public void FinalFillWidthDeterminesTextHeightAndNestedWrapUsesAllocatedSize()
    {
        var text = Node(20, 10, true) with { Width = LayoutDimension.Fill(min: 20), Height = LayoutDimension.Content(), Text = "text" };
        var leaf1 = Node(40, 10, true);
        var leaf2 = Node(40, 20, true);
        var nested = Node(60, 10, true, leaf1.Id, leaf2.Id) with
        {
            Flow = LayoutFlow.Horizontal, Wrap = true, Width = LayoutDimension.Fill(min: 60),
            Height = LayoutDimension.Content(), LineGap = 3
        };
        var root = Node(100, 100, true, text.Id, nested.Id) with
        {
            Flow = LayoutFlow.Horizontal, Wrap = true, Height = LayoutDimension.Content(), Gap = 10
        };
        var result = ReferenceLayoutEngine.Calculate(new(root.Id, [root, text, nested, leaf1, leaf2], new(400, 400)),
            (_, width) => new(width ?? 100, width < 50 ? 60 : 20));
        Assert.Equal(new LayoutRect(0, 0, 100, 60), Bounds(result, root));
        Assert.Equal(60, Bounds(result, text).Height);
        Assert.Equal(new LayoutRect(40, 0, 60, 33), Bounds(result, nested));
        Assert.Equal(new LayoutRect(40, 13, 40, 20), Bounds(result, leaf2));
    }

    [Fact]
    public void VerticalWrapMeasuresTextAndNestedContentAtFinalColumnWidth()
    {
        var anchor = Node(20, 40, false);
        var text = Node(20, 10, false) with { Width = LayoutDimension.Fill(min: 10), Height = LayoutDimension.Content(), Text = "text" };
        var inner = Node(20, 10, false) with { Width = LayoutDimension.Fill(), Height = LayoutDimension.Content(), Text = "inner" };
        var nested = Node(20, 10, false, inner.Id) with
        {
            Flow = LayoutFlow.Vertical, Width = LayoutDimension.Fill(min: 10), Height = LayoutDimension.Content()
        };
        var root = Node(60, 100, false, anchor.Id, text.Id, nested.Id) with
        {
            Flow = LayoutFlow.Vertical, Wrap = true, Width = LayoutDimension.Content(),
            Height = LayoutDimension.Content(max: 60), Gap = 5, LineGap = 7
        };
        var result = ReferenceLayoutEngine.Calculate(new(root.Id, [root, anchor, text, nested, inner], new(400, 400)),
            (_, width) => new(width ?? 100, width < 40 ? 50 : 20));
        Assert.Equal(new LayoutRect(0, 0, 57, 60), Bounds(result, root));
        Assert.Equal(new LayoutRect(0, 25, 40, 20), Bounds(result, text));
        Assert.Equal(new LayoutRect(47, 0, 10, 50), Bounds(result, nested));
        Assert.Equal(new LayoutRect(47, 0, 10, 50), Bounds(result, inner));
    }

    [Fact]
    public void FillContainerAndCrossMinimumsUseViewportAndDiagnoseUnresolvableCycles()
    {
        var a = Node(20, 0, true) with { Height = LayoutDimension.Fill(min: 8) };
        var b = Node(20, 0, true) with { Height = LayoutDimension.Fill(min: 12, max: 12) };
        var root = Node(100, 100, true, a.Id, b.Id) with
        {
            Flow = LayoutFlow.Horizontal, Wrap = true,
            Width = LayoutDimension.Fill(max: 45), Height = LayoutDimension.Content(), Gap = 5
        };
        var result = Calculate(root, a, b);
        Assert.Equal(new LayoutRect(0, 0, 45, 12), Bounds(result, root));
        Assert.Equal(new LayoutRect(0, 0, 20, 12), Bounds(result, a));
        Assert.Equal(new LayoutRect(25, 0, 20, 12), Bounds(result, b));
        var absolute = a with { OutOfFlow = true, Width = LayoutDimension.Fill() };
        // An absolute Fill child consumes the final available size but cannot
        // feed that size back into its automatic Content parent.
        var overlay = Calculate(root with { Width = LayoutDimension.Content(), ChildIds = [absolute.Id] }, absolute);
        Assert.Equal(new LayoutRect(0, 0, 0, 0), Bounds(overlay, root));
        Assert.Equal(new LayoutRect(0, 0, 0, 8), Bounds(overlay, absolute));
    }

    [Fact]
    public void FractionalExactFitDoesNotWrap()
    {
        var a = Node(0.1, 1, true);
        var b = Node(0.2, 1, true);
        var root = Node(0.3, 10, true, a.Id, b.Id) with { Flow = LayoutFlow.Horizontal, Wrap = true };
        Assert.Equal(0, Bounds(Calculate(root, a, b), b).Y);
    }
}
