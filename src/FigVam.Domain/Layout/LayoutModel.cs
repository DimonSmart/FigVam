namespace FigVam.Domain.Layout;

public enum LayoutFlow { Free, Horizontal, Vertical, Grid, Split }
public enum SplitOrientation { Horizontal, Vertical }
public enum LayoutAnchor { Start, End, Center, Stretch }
public enum LayoutPosition { Auto, Absolute }
public enum LayoutSizeMode { Fixed, Content, Fill }
public enum LayoutAlignment { Start, Center, End, SpaceBetween, SpaceAround, SpaceEvenly }
public enum LayoutOverflow { Visible, Clip, ScrollVertical, ScrollHorizontal, ScrollBoth }
public enum ScrollbarVisibility { Auto, Always, Hidden }

public sealed record LayoutDimension(LayoutSizeMode Mode, double Value = 0, double Min = 0, double? Max = null)
{
    public static LayoutDimension Fixed(double size) => new(LayoutSizeMode.Fixed, size);
    public static LayoutDimension Content(double min = 0, double? max = null) => new(LayoutSizeMode.Content, 0, min, max);
    public static LayoutDimension Fill(double weight = 1, double min = 0, double? max = null) => new(LayoutSizeMode.Fill, weight, min, max);
}

public readonly record struct LayoutSize(double Width, double Height);
public readonly record struct LayoutRect(double X, double Y, double Width, double Height);
public readonly record struct LayoutPadding(double Left, double Top, double Right, double Bottom);

// ChildIds is both flow order and back-to-front paint order. Coordinates are parent-content-relative.
public sealed record LayoutNode(Guid Id, LayoutDimension Width, LayoutDimension Height, IReadOnlyList<Guid> ChildIds)
{
    public bool IsGroup { get; init; }
    public double Rotation { get; init; }
    public bool RotateAroundCenter { get; init; }
    public double TransformScale { get; init; } = 1;
    public LayoutFlow Flow { get; init; } = LayoutFlow.Free;
    public LayoutPadding Padding { get; init; }
    public SplitOrientation SplitOrientation { get; init; }
    public double SplitRatio { get; init; } = 0.5;
    public double SplitterThickness { get; init; } = 6;
    public double Gap { get; init; }
    public bool Wrap { get; init; }
    public double LineGap { get; init; }
    public IReadOnlyList<LayoutDimension> GridColumns { get; init; } = [LayoutDimension.Fill(), LayoutDimension.Fill()];
    public IReadOnlyList<LayoutDimension> GridRows { get; init; } = [LayoutDimension.Content()];
    public double GridColumnGap { get; init; }
    public double GridRowGap { get; init; }
    // Zero denotes automatic placement; explicit coordinates are one-based.
    public int GridColumn { get; init; }
    public int GridRow { get; init; }
    public int GridRowSpan { get; init; } = 1;
    public int GridColumnSpan { get; init; } = 1;
    public LayoutAlignment GridHorizontalAlignment { get; init; }
    public LayoutAlignment GridVerticalAlignment { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public bool OutOfFlow { get; init; }
    public LayoutAnchor HorizontalAnchor { get; init; }
    public LayoutAnchor VerticalAnchor { get; init; }
    public double RightOffset { get; init; }
    public double BottomOffset { get; init; }
    public LayoutAlignment MainAlignment { get; init; }
    public LayoutAlignment CrossAlignment { get; init; }
    public LayoutOverflow Overflow { get; init; }
    public string? Text { get; init; }
    public LayoutSize IntrinsicSize { get; init; }
}

public sealed record LayoutInput(Guid RootId, IReadOnlyList<LayoutNode> Nodes, LayoutSize AvailableSize);
// A null available width requests intrinsic, unwrapped measurement in logical uiUnits.
public delegate LayoutSize MeasureLayoutText(LayoutNode node, double? availableWidth);
public sealed record LayoutDiagnostic(string Code, Guid ObjectId, string Property, string Message);
public readonly record struct PreviewScrollOffset(double X, double Y);
public sealed record PreviewScrollState(double X, double Y, double MinimumX, double MaximumX, double MinimumY, double MaximumY);
public sealed record LayoutBox(Guid ObjectId, LayoutRect Bounds, LayoutRect? Clip)
{
    // Runtime viewport coordinates; Bounds and Clip retain logical layout coordinates.
    public LayoutRect? ViewportBounds { get; init; }
    public LayoutRect? ViewportClip { get; init; }
    public PreviewScrollState? ScrollState { get; init; }
    public double? StickyOffsetX { get; init; }
    public double? StickyOffsetY { get; init; }
    // Logical transform origin relative to the top-left of the intrinsic bounds.
    public double? OriginX { get; init; }
    public double? OriginY { get; init; }
    public IReadOnlyList<LayoutRect>? GridColumnBounds { get; init; }
    public IReadOnlyList<LayoutRect>? GridRowBounds { get; init; }
    // Weight-distributed length shared by each pair of adjacent Fill tracks.
    public IReadOnlyList<double>? GridColumnFillResize { get; init; }
    public IReadOnlyList<double>? GridRowFillResize { get; init; }
    // Container-local separator geometry and permitted first-panel shares.
    public LayoutRect? SplitterBounds { get; init; }
    public double? SplitAvailableLength { get; init; }
    public double? SplitActualRatio { get; init; }
    public double? SplitMinimumRatio { get; init; }
    public double? SplitMaximumRatio { get; init; }
    public int? GridColumn { get; init; }
    public int? GridRow { get; init; }
}
public sealed record LayoutResult(IReadOnlyList<LayoutBox> Boxes, IReadOnlyList<LayoutDiagnostic> Diagnostics)
{
    public bool IsSuccess => Diagnostics.Count == 0;
}
