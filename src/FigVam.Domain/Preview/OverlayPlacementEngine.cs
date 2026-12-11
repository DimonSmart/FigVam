using FigVam.Domain.Layout;

namespace FigVam.Domain.Preview;

public enum OverlayPlacementMode { Center, ViewportEdge, Anchor, Point }
public enum OverlayPlacement
{
    Center,
    TopStart, Top, TopEnd,
    BottomStart, Bottom, BottomEnd,
    LeftStart, Left, LeftEnd,
    RightStart, Right, RightEnd
}
public enum OverlayOverflowStrategy { None, Shift, Flip, FlipAndShift }

public sealed record OverlayPlacementResult(
    LayoutRect Bounds, OverlayPlacement RequestedPlacement, OverlayPlacement ActualPlacement);

// Placement consumes already measured layout geometry in viewport-relative logical units.
public static class OverlayPlacementEngine
{
    public static OverlayPlacementResult Calculate(
        LayoutSize viewport, LayoutSize measuredSize, OverlayPlacementMode mode,
        OverlayPlacement placement, OverlayOverflowStrategy overflowStrategy,
        LayoutRect? anchor = null, double offsetX = 0, double offsetY = 0, bool constrainToAvailable = false)
    {
        if (!ValidSize(viewport) || viewport.Width == 0 || viewport.Height == 0 ||
            !ValidSize(measuredSize) || !double.IsFinite(offsetX) || !double.IsFinite(offsetY) ||
            !Enum.IsDefined(mode) || !Enum.IsDefined(placement) || !Enum.IsDefined(overflowStrategy))
            throw new ArgumentException("Overlay placement requires finite geometry and supported options.");

        var viewportRect = new LayoutRect(0, 0, viewport.Width, viewport.Height);
        LayoutRect reference;
        if (mode is OverlayPlacementMode.Anchor or OverlayPlacementMode.Point)
        {
            if (anchor is not { } target || !ValidRect(target) ||
                (mode == OverlayPlacementMode.Point && (target.Width != 0 || target.Height != 0)))
                throw new ArgumentException("Overlay placement requires valid anchor bounds or a zero-size point.", nameof(anchor));
            reference = target;
        }
        else
        {
            reference = viewportRect;
        }

        var requested = mode == OverlayPlacementMode.Center ? OverlayPlacement.Center : placement;
        var actual = requested;
        var inside = mode is OverlayPlacementMode.Center or OverlayPlacementMode.ViewportEdge;
        var bounds = Position(reference, measuredSize, requested, inside, offsetX, offsetY);
        if (!ValidRect(bounds)) throw new ArgumentException("Overlay placement exceeds supported geometry.");
        if (overflowStrategy is OverlayOverflowStrategy.Flip or OverlayOverflowStrategy.FlipAndShift)
        {
            var opposite = Opposite(requested);
            if (opposite != requested && PrimaryOverflow(bounds, viewport, requested) > 0)
            {
                var alternative = Position(reference, measuredSize, opposite, inside, offsetX, offsetY);
                if (ValidRect(alternative) &&
                    PrimaryOverflow(alternative, viewport, opposite) < PrimaryOverflow(bounds, viewport, requested))
                {
                    bounds = alternative;
                    actual = opposite;
                }
            }
        }

        // A disclosure popup can scroll its contents. Keep its actual placement
        // next to the anchor instead of shifting an oversized surface over it.
        // Authored screen overlays retain their existing overflow policy.
        if (constrainToAvailable && overflowStrategy == OverlayOverflowStrategy.FlipAndShift)
        {
            var width = Math.Min(measuredSize.Width, viewport.Width);
            var height = Math.Min(measuredSize.Height, viewport.Height);
            if (!inside)
            {
                var availableHeight = actual switch
                {
                    OverlayPlacement.TopStart or OverlayPlacement.Top or OverlayPlacement.TopEnd => reference.Y + offsetY,
                    OverlayPlacement.BottomStart or OverlayPlacement.Bottom or OverlayPlacement.BottomEnd =>
                        viewport.Height - reference.Y - reference.Height - offsetY,
                    _ => viewport.Height
                };
                var availableWidth = actual switch
                {
                    OverlayPlacement.LeftStart or OverlayPlacement.Left or OverlayPlacement.LeftEnd => reference.X + offsetX,
                    OverlayPlacement.RightStart or OverlayPlacement.Right or OverlayPlacement.RightEnd =>
                        viewport.Width - reference.X - reference.Width - offsetX,
                    _ => viewport.Width
                };
                // A zero-size side has no usable surface. Fall back to the
                // viewport and the regular shift policy in this degenerate case.
                if (availableWidth > 0) width = Math.Min(width, availableWidth);
                if (availableHeight > 0) height = Math.Min(height, availableHeight);
            }
            bounds = Position(reference, new(width, height), actual, inside, offsetX, offsetY);
        }

        if (overflowStrategy is OverlayOverflowStrategy.Shift or OverlayOverflowStrategy.FlipAndShift)
        {
            bounds = bounds with
            {
                X = Math.Clamp(bounds.X, 0, Math.Max(0, viewport.Width - bounds.Width)),
                Y = Math.Clamp(bounds.Y, 0, Math.Max(0, viewport.Height - bounds.Height))
            };
        }

        return new(bounds, requested, actual);
    }

    private static LayoutRect Position(LayoutRect reference, LayoutSize size, OverlayPlacement placement,
        bool inside, double offsetX, double offsetY)
    {
        var x = reference.X + (reference.Width - size.Width) / 2;
        var y = reference.Y + (reference.Height - size.Height) / 2;
        switch (placement)
        {
            case OverlayPlacement.TopStart:
            case OverlayPlacement.Top:
            case OverlayPlacement.TopEnd:
            case OverlayPlacement.BottomStart:
            case OverlayPlacement.Bottom:
            case OverlayPlacement.BottomEnd:
                y = placement is OverlayPlacement.TopStart or OverlayPlacement.Top or OverlayPlacement.TopEnd
                    ? reference.Y - (inside ? 0 : size.Height)
                    : reference.Y + reference.Height - (inside ? size.Height : 0);
                x = placement switch
                {
                    OverlayPlacement.TopStart or OverlayPlacement.BottomStart => reference.X,
                    OverlayPlacement.TopEnd or OverlayPlacement.BottomEnd => reference.X + reference.Width - size.Width,
                    _ => x
                };
                break;
            case OverlayPlacement.LeftStart:
            case OverlayPlacement.Left:
            case OverlayPlacement.LeftEnd:
            case OverlayPlacement.RightStart:
            case OverlayPlacement.Right:
            case OverlayPlacement.RightEnd:
                x = placement is OverlayPlacement.LeftStart or OverlayPlacement.Left or OverlayPlacement.LeftEnd
                    ? reference.X - (inside ? 0 : size.Width)
                    : reference.X + reference.Width - (inside ? size.Width : 0);
                y = placement switch
                {
                    OverlayPlacement.LeftStart or OverlayPlacement.RightStart => reference.Y,
                    OverlayPlacement.LeftEnd or OverlayPlacement.RightEnd => reference.Y + reference.Height - size.Height,
                    _ => y
                };
                break;
        }
        return new(x + offsetX, y + offsetY, size.Width, size.Height);
    }

    private static OverlayPlacement Opposite(OverlayPlacement placement) => placement switch
    {
        OverlayPlacement.TopStart => OverlayPlacement.BottomStart,
        OverlayPlacement.Top => OverlayPlacement.Bottom,
        OverlayPlacement.TopEnd => OverlayPlacement.BottomEnd,
        OverlayPlacement.BottomStart => OverlayPlacement.TopStart,
        OverlayPlacement.Bottom => OverlayPlacement.Top,
        OverlayPlacement.BottomEnd => OverlayPlacement.TopEnd,
        OverlayPlacement.LeftStart => OverlayPlacement.RightStart,
        OverlayPlacement.Left => OverlayPlacement.Right,
        OverlayPlacement.LeftEnd => OverlayPlacement.RightEnd,
        OverlayPlacement.RightStart => OverlayPlacement.LeftStart,
        OverlayPlacement.Right => OverlayPlacement.Left,
        OverlayPlacement.RightEnd => OverlayPlacement.LeftEnd,
        _ => placement
    };

    private static double PrimaryOverflow(LayoutRect bounds, LayoutSize viewport, OverlayPlacement placement) =>
        placement is OverlayPlacement.TopStart or OverlayPlacement.Top or OverlayPlacement.TopEnd or
            OverlayPlacement.BottomStart or OverlayPlacement.Bottom or OverlayPlacement.BottomEnd
            ? Math.Max(0, -bounds.Y) + Math.Max(0, bounds.Y + bounds.Height - viewport.Height)
            : Math.Max(0, -bounds.X) + Math.Max(0, bounds.X + bounds.Width - viewport.Width);

    private static bool ValidSize(LayoutSize size) =>
        double.IsFinite(size.Width) && size.Width >= 0 && double.IsFinite(size.Height) && size.Height >= 0;

    private static bool ValidRect(LayoutRect rect) =>
        double.IsFinite(rect.X) && double.IsFinite(rect.Y) && ValidSize(new(rect.Width, rect.Height)) &&
        double.IsFinite(rect.X + rect.Width) && double.IsFinite(rect.Y + rect.Height);
}
