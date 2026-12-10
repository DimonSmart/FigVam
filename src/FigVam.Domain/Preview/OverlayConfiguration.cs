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
}

public sealed record PreviewOverlayInstance(Guid Id, Guid ScreenId, Guid? ParentId, Guid TriggerNodeId,
    Guid? AnchorNodeId, OverlayConfiguration? Configuration)
{
    [JsonIgnore]
    public OverlayConfiguration EffectiveConfiguration => Configuration ?? OverlayConfiguration.Legacy;
}
