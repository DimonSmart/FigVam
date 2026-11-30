using FigVam.Domain.Layout;

namespace FigVam.Server.Tests;

public sealed class GridLayoutTests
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

    [Fact]
    public void SpansReserveRectanglesAndIncludeGaps()
    {
        var a = Node(0, 0) with { GridRow = 1, GridColumn = 1, GridColumnSpan = 2,
            GridRowSpan = 2, Width = LayoutDimension.Fill(), Height = LayoutDimension.Fill() };
        var b = Node(10, 10);
        var root = Node(100, 100, b.Id, a.Id) with
        {
            Flow = LayoutFlow.Grid, GridColumns = [LayoutDimension.Fixed(30), LayoutDimension.Fixed(40)],
            GridRows = [LayoutDimension.Fixed(20)], GridColumnGap = 5, GridRowGap = 3
        };
        var result = Calculate(root, a, b);
        Assert.Equal(new LayoutRect(0, 0, 75, 23), Bounds(result, a));
        Assert.Equal(new LayoutRect(0, 26, 10, 10), Bounds(result, b));
        Assert.Contains(Calculate(root, a, b with { GridRow = 1, GridColumn = 2 }).Diagnostics,
            d => d.Code == "occupied-grid-cell");
        Assert.Contains(Calculate(root, a with { GridColumn = 2 }, b).Diagnostics,
            d => d.Code == "invalid-grid-cell");
        Assert.Contains(Calculate(root, a with { GridRowSpan = 0 }, b).Diagnostics,
            d => d.Code == "invalid-grid-span");
    }

    [Fact]
    public void SpanningContentDistributesDeficitAfterSingleTrackRequirements()
    {
        var a = Node(30, 10) with { GridRow = 1, GridColumn = 1 };
        var b = Node(90, 10) with { GridRow = 2, GridColumn = 1, GridColumnSpan = 2 };
        var c = Node(0, 10) with { GridRow = 1, GridColumn = 2, Width = LayoutDimension.Fill() };
        var root = Node(100, 100, b.Id, a.Id, c.Id) with
        {
            Flow = LayoutFlow.Grid, Width = LayoutDimension.Content(),
            GridColumns = [LayoutDimension.Content(), LayoutDimension.Content()],
            GridRows = [LayoutDimension.Content(), LayoutDimension.Content()], GridColumnGap = 10
        };
        var result = Calculate(root, a, b, c);
        Assert.Equal(90, Bounds(result, root).Width);
        Assert.Equal(new LayoutRect(65, 0, 25, 10), Bounds(result, c));
    }

    [Fact]
    public void ContentSizedGridDistributesSpanningDeficitToFillWeights()
    {
        var child = Node(100, 10) with { GridColumnSpan = 2 };
        var root = Node(0, 40, child.Id) with
        {
            Flow = LayoutFlow.Grid, Width = LayoutDimension.Content(),
            GridColumns = [LayoutDimension.Fill(1), LayoutDimension.Fill(3)],
            GridRows = [LayoutDimension.Fixed(40)], GridColumnGap = 20
        };
        var result = Calculate(root, child);
        Assert.Equal(100, Bounds(result, root).Width);
        var box = Assert.Single(result.Boxes, b => b.ObjectId == root.Id);
        Assert.Equal(20, box.GridColumnBounds![0].Width);
        Assert.Equal(60, box.GridColumnBounds![1].Width);
        Assert.Equal(80, box.GridColumnFillResize![0]);
    }

    [Fact]
    public void FirstFreeAreaSearchDoesNotSkipEarlierHolesForSmallerSpans()
    {
        var blocked = Node(10, 10) with { GridRow = 1, GridColumn = 2 };
        var wide = Node(10, 10) with { GridColumnSpan = 2 };
        var narrow = Node(10, 10);
        var root = Node(90, 90, wide.Id, narrow.Id, blocked.Id) with
        {
            Flow = LayoutFlow.Grid, GridColumns = [LayoutDimension.Fixed(30), LayoutDimension.Fixed(30), LayoutDimension.Fixed(30)],
            GridRows = [LayoutDimension.Fixed(30)]
        };
        var result = Calculate(root, wide, narrow, blocked);
        Assert.Equal(new LayoutRect(0, 30, 10, 10), Bounds(result, wide));
        Assert.Equal(new LayoutRect(0, 0, 10, 10), Bounds(result, narrow));
    }

    [Fact]
    public void MixedTracksResizeAndAlignInsideCells()
    {
        var a = Node(20, 10);
        var b = Node(40, 10);
        var c = Node(0, 0) with { Width = LayoutDimension.Fill(), Height = LayoutDimension.Fill() };
        var d = Node(0, 0) with { Width = LayoutDimension.Fill(), Height = LayoutDimension.Fill() };
        var root = Node(340, 80, a.Id, b.Id, c.Id, d.Id) with
        {
            Flow = LayoutFlow.Grid, Padding = new(10, 5, 10, 5),
            GridColumns = [LayoutDimension.Fixed(60), LayoutDimension.Content(), LayoutDimension.Fill(), LayoutDimension.Fill(2)],
            GridRows = [LayoutDimension.Fixed(40)],
            GridColumnGap = 10, GridHorizontalAlignment = LayoutAlignment.Center, GridVerticalAlignment = LayoutAlignment.End
        };
        var result = Calculate(root, a, b, c, d);
        Assert.Equal(new LayoutRect(30, 35, 20, 10), Bounds(result, a));
        Assert.Equal(new LayoutRect(80, 35, 40, 10), Bounds(result, b));
        Assert.Equal(130, Bounds(result, c).X);
        Assert.Equal(190d / 3, Bounds(result, c).Width, 8);
        Assert.Equal(380d / 3, Bounds(result, d).Width, 8);
        var resized = Calculate(root with { Width = LayoutDimension.Fixed(400) }, a, b, c, d);
        Assert.Equal(250d / 3, Bounds(resized, c).Width, 8);
    }

    [Fact]
    public void ExplicitCellsAreReservedAndImplicitRowsPreservePaintOrder()
    {
        var a = Node(10, 12);
        var b = Node(10, 20) with { GridRow = 1, GridColumn = 1 };
        var c = Node(10, 8);
        var d = Node(10, 7);
        var absolute = Node(5, 5) with { OutOfFlow = true, X = 3, Y = 4 };
        var root = Node(100, 100, a.Id, absolute.Id, b.Id, c.Id, d.Id) with
        {
            Flow = LayoutFlow.Grid, GridColumns = [LayoutDimension.Fill(), LayoutDimension.Fill()],
            GridRows = [LayoutDimension.Content()], GridRowGap = 5, GridColumnGap = 10,
            Height = LayoutDimension.Content()
        };
        var result = Calculate(root, a, b, c, d, absolute);
        Assert.Equal(new LayoutRect(55, 0, 10, 12), Bounds(result, a));
        Assert.Equal(new LayoutRect(0, 0, 10, 20), Bounds(result, b));
        Assert.Equal(new LayoutRect(0, 25, 10, 8), Bounds(result, c));
        Assert.Equal(new LayoutRect(55, 25, 10, 7), Bounds(result, d));
        Assert.Equal(new LayoutRect(3, 4, 5, 5), Bounds(result, absolute));
        Assert.Equal(33, Bounds(result, root).Height);
        Assert.Equal(new[] { root.Id, a.Id, absolute.Id, b.Id, c.Id, d.Id }, result.Boxes.Select(box => box.ObjectId));
    }

    [Fact]
    public void FillTextUsesCellWidthAndNestedGridUsesAllocatedSize()
    {
        var text = Node(0, 0) with { Text = "text", Width = LayoutDimension.Fill(), Height = LayoutDimension.Content() };
        var leaf = Node(0, 0) with { Width = LayoutDimension.Fill(), Height = LayoutDimension.Fixed(14) };
        var nested = Node(0, 0, leaf.Id) with
        {
            Flow = LayoutFlow.Grid, GridColumns = [LayoutDimension.Fill()], Width = LayoutDimension.Fill(),
            Height = LayoutDimension.Content()
        };
        var root = Node(100, 100, text.Id, nested.Id) with
        {
            Flow = LayoutFlow.Grid, GridColumnGap = 10, Height = LayoutDimension.Content()
        };
        var result = ReferenceLayoutEngine.Calculate(new(root.Id, [root, text, nested, leaf], new(400, 400)),
            (_, width) => new(width ?? 100, width < 50 ? 60 : 20));
        Assert.Equal(new LayoutRect(0, 0, 45, 60), Bounds(result, text));
        Assert.Equal(new LayoutRect(55, 0, 45, 14), Bounds(result, nested));
        Assert.Equal(new LayoutRect(55, 0, 45, 14), Bounds(result, leaf));
        Assert.Equal(60, Bounds(result, root).Height);
    }

    [Fact]
    public void ContentGridCountsEmptyFixedTracksAndGaps()
    {
        var root = Node(0, 0) with
        {
            Flow = LayoutFlow.Grid, Width = LayoutDimension.Content(), Height = LayoutDimension.Content(),
            GridColumns = [LayoutDimension.Fixed(40), LayoutDimension.Fixed(20)], GridRows = [LayoutDimension.Fixed(10)],
            GridColumnGap = 5, Padding = new(2, 3, 4, 5)
        };
        Assert.Equal(new LayoutRect(0, 0, 71, 18), Bounds(Calculate(root), root));
    }

    [Fact]
    public void InvalidCoordinatesAndDuplicateCellsAreDiagnosed()
    {
        var a = Node(20, 20) with { GridRow = 1, GridColumn = 1 };
        var b = Node(20, 20) with { GridRow = 1, GridColumn = 1 };
        var root = Node(100, 100, a.Id, b.Id) with { Flow = LayoutFlow.Grid };
        Assert.Contains(Calculate(root, a, b).Diagnostics, d => d.Code == "occupied-grid-cell");
        Assert.Contains(Calculate(root, a, b with { GridColumn = 3 }).Diagnostics, d => d.Code == "invalid-grid-cell");
    }
}
