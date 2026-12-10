using FigVam.Domain.Layout;
using System.Text.Json.Serialization;

namespace FigVam.Domain.Preview;

public enum OverlayOutsideClickPolicy { Ignore, DismissAndConsume, DismissAndPassThrough }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OverlayConfiguration
{
    public OverlayPlacementMode PlacementMode { get; init; } = OverlayPlacementMode.Center;
    public OverlayPlacement Placement { get; init; } = OverlayPlacement.Center;
    public OverlayOverflowStrategy OverflowStrategy { get; init; } = OverlayOverflowStrategy.FlipAndShift;
    public Guid? AnchorNodeId { get; init; }
    public bool UseEventPoint { get; init; }
    public double? PointX { get; init; }
    public double? PointY { get; init; }
    public LayoutSizeMode WidthMode { get; init; }
    public LayoutSizeMode HeightMode { get; init; }
    public double? Width { get; init; }
    public double? Height { get; init; }
    public double MinWidth { get; init; }
    public double MinHeight { get; init; }
    public double? MaxWidth { get; init; }
    public double? MaxHeight { get; init; }
    public bool MatchAnchorWidth { get; init; }
    public string? BackdropColor { get; init; }
    public Guid? BackdropTokenId { get; init; }
    public double OffsetX { get; init; }
    public double OffsetY { get; init; }
    public bool Modal { get; init; } = true;
    public bool Interactive { get; init; } = true;
    public bool DismissOnEscape { get; init; } = true;
    public bool DismissOnAnchorLeave { get; init; }
    public OverlayOutsideClickPolicy OutsideClickPolicy { get; init; }

    internal static OverlayConfiguration Legacy { get; } = new()
    {
        OverflowStrategy = OverlayOverflowStrategy.None,
        DismissOnEscape = false
    };

    public string? ValidationError()
    {
        if (!Enum.IsDefined(PlacementMode) || !Enum.IsDefined(Placement) ||
            !Enum.IsDefined(OverflowStrategy) || !Enum.IsDefined(OutsideClickPolicy))
            return "Unsupported overlay configuration.";
        if (!Enum.IsDefined(WidthMode) || !Enum.IsDefined(HeightMode) ||
            !ValidDimension(Width, MinWidth, MaxWidth) || !ValidDimension(Height, MinHeight, MaxHeight))
            return "Overlay sizes must be finite, nonnegative and respect their limits.";
        if (MatchAnchorWidth && PlacementMode != OverlayPlacementMode.Anchor)
            return "Matching anchor width requires Anchor placement.";
        if (UseEventPoint && PlacementMode != OverlayPlacementMode.Point)
            return "Event point requires Point placement.";
        if (PlacementMode == OverlayPlacementMode.Point && !UseEventPoint &&
            (PointX is not double x || !double.IsFinite(x) || PointY is not double y || !double.IsFinite(y)))
            return "Point placement requires finite viewport coordinates.";
        if ((PlacementMode != OverlayPlacementMode.Point || UseEventPoint) && (PointX is not null || PointY is not null))
            return "Point coordinates require Point placement.";
        if (BackdropTokenId == Guid.Empty || BackdropTokenId is not null && BackdropColor is not null)
            return "Backdrop accepts either a color token or a literal color.";
        if (BackdropColor is not null && !System.Text.RegularExpressions.Regex.IsMatch(BackdropColor, "^#[0-9a-fA-F]{8}$"))
            return "Backdrop color must use #RRGGBBAA.";
        if (!double.IsFinite(OffsetX) || !double.IsFinite(OffsetY))
            return "Overlay offsets must be finite.";
        if (AnchorNodeId == Guid.Empty || AnchorNodeId is not null && PlacementMode != OverlayPlacementMode.Anchor)
            return "An explicit anchor requires Anchor placement and a nonempty ID.";
        if (Modal && (!Interactive || OutsideClickPolicy == OverlayOutsideClickPolicy.DismissAndPassThrough))
            return "A modal overlay must be interactive and cannot pass through an outside click.";
        if (DismissOnAnchorLeave && PlacementMode != OverlayPlacementMode.Anchor)
            return "Anchor leave dismissal requires Anchor placement.";
        return null;
    }

    private static bool ValidDimension(double? value, double minimum, double? maximum) =>
        double.IsFinite(minimum) && minimum >= 0 &&
        (value is not double v || double.IsFinite(v) && v >= 0) &&
        (maximum is not double max || double.IsFinite(max) && max >= minimum);
}

public sealed record PreviewOverlayInstance(Guid Id, Guid ScreenId, Guid? ParentId, Guid TriggerNodeId,
    Guid? AnchorNodeId, OverlayConfiguration? Configuration)
{
    public PreviewControlPopupContent? ControlPopup { get; init; }

    [JsonIgnore]
    public OverlayConfiguration EffectiveConfiguration => Configuration ?? OverlayConfiguration.Legacy;
}
