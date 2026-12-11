using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Tests;

public class OverlayPlacementTests
{
    [Theory]
    [InlineData(OverlayOverflowStrategy.None, OverlayPlacement.BottomStart, 270, 180)]
    [InlineData(OverlayOverflowStrategy.Shift, OverlayPlacement.BottomStart, 200, 120)]
    [InlineData(OverlayOverflowStrategy.Flip, OverlayPlacement.TopStart, 270, 80)]
    [InlineData(OverlayOverflowStrategy.FlipAndShift, OverlayPlacement.TopStart, 200, 80)]
    public void AnchorPlacementAppliesRequestedOverflowPolicy(
        OverlayOverflowStrategy strategy, OverlayPlacement actual, double x, double y)
    {
        var result = OverlayPlacementEngine.Calculate(new(300, 200), new(100, 80),
            OverlayPlacementMode.Anchor, OverlayPlacement.BottomStart, strategy,
            new LayoutRect(270, 160, 20, 20));
        Assert.Equal(OverlayPlacement.BottomStart, result.RequestedPlacement);
        Assert.Equal(actual, result.ActualPlacement);
        Assert.Equal(new LayoutRect(x, y, 100, 80), result.Bounds);
    }

    [Theory]
    [InlineData(OverlayPlacement.TopStart, 100, 40)]
    [InlineData(OverlayPlacement.Top, 85, 40)]
    [InlineData(OverlayPlacement.TopEnd, 70, 40)]
    [InlineData(OverlayPlacement.BottomStart, 100, 100)]
    [InlineData(OverlayPlacement.Bottom, 85, 100)]
    [InlineData(OverlayPlacement.BottomEnd, 70, 100)]
    [InlineData(OverlayPlacement.LeftStart, 20, 70)]
    [InlineData(OverlayPlacement.Left, 20, 70)]
    [InlineData(OverlayPlacement.LeftEnd, 20, 70)]
    [InlineData(OverlayPlacement.RightStart, 150, 70)]
    [InlineData(OverlayPlacement.Right, 150, 70)]
    [InlineData(OverlayPlacement.RightEnd, 150, 70)]
    public void AnchorPlacementSupportsAllSides(OverlayPlacement placement, double x, double y)
    {
        var result = OverlayPlacementEngine.Calculate(new(400, 300), new(80, 30),
            OverlayPlacementMode.Anchor, placement, OverlayOverflowStrategy.None,
            new LayoutRect(100, 70, 50, 30));
        Assert.Equal(new LayoutRect(x, y, 80, 30), result.Bounds);
    }

    [Fact]
    public void CenterDrawerAndBottomSheetUseViewport()
    {
        var center = OverlayPlacementEngine.Calculate(new(300, 200), new(100, 80),
            OverlayPlacementMode.Center, OverlayPlacement.Center, OverlayOverflowStrategy.None);
        var drawer = OverlayPlacementEngine.Calculate(new(300, 200), new(100, 200),
            OverlayPlacementMode.ViewportEdge, OverlayPlacement.Right, OverlayOverflowStrategy.None);
        var sheet = OverlayPlacementEngine.Calculate(new(300, 200), new(300, 80),
            OverlayPlacementMode.ViewportEdge, OverlayPlacement.Bottom, OverlayOverflowStrategy.None);
        Assert.Equal(new LayoutRect(100, 60, 100, 80), center.Bounds);
        Assert.Equal(new LayoutRect(200, 0, 100, 200), drawer.Bounds);
        Assert.Equal(new LayoutRect(0, 120, 300, 80), sheet.Bounds);
    }

    [Fact]
    public void PointAndOffsetsAreInViewportCoordinates()
    {
        var result = OverlayPlacementEngine.Calculate(new(300, 200), new(100, 80),
            OverlayPlacementMode.Point, OverlayPlacement.BottomStart, OverlayOverflowStrategy.None,
            new LayoutRect(60, 30, 0, 0), 5, 7);
        Assert.Equal(new LayoutRect(65, 37, 100, 80), result.Bounds);
    }

    [Fact]
    public void OversizeShiftPreservesMeasuredSizeAndPinsToOrigin()
    {
        var result = OverlayPlacementEngine.Calculate(new(300, 200), new(400, 250),
            OverlayPlacementMode.Center, OverlayPlacement.Center, OverlayOverflowStrategy.Shift);
        Assert.Equal(new LayoutRect(0, 0, 400, 250), result.Bounds);
    }

    [Theory]
    [InlineData(30, OverlayPlacement.BottomStart, 70, 130)]
    [InlineData(150, OverlayPlacement.TopStart, 0, 150)]
    public void ScrollablePopupFitsAvailableSideWithoutCoveringAnchor(double anchorY,
        OverlayPlacement expectedPlacement, double expectedY, double expectedHeight)
    {
        var result = OverlayPlacementEngine.Calculate(new(300, 200), new(400, 240),
            OverlayPlacementMode.Anchor, OverlayPlacement.BottomStart, OverlayOverflowStrategy.FlipAndShift,
            new LayoutRect(260, anchorY, 40, 40), constrainToAvailable: true);
        Assert.Equal(expectedPlacement, result.ActualPlacement);
        Assert.Equal(new LayoutRect(0, expectedY, 300, expectedHeight), result.Bounds);
    }

    [Fact]
    public void ResizeAndMovingAnchorRecalculateWithoutRetainedState()
    {
        var first = OverlayPlacementEngine.Calculate(new(300, 200), new(100, 80),
            OverlayPlacementMode.Anchor, OverlayPlacement.BottomStart, OverlayOverflowStrategy.FlipAndShift,
            new LayoutRect(100, 30, 50, 20));
        var moved = OverlayPlacementEngine.Calculate(new(300, 120), new(100, 80),
            OverlayPlacementMode.Anchor, OverlayPlacement.BottomStart, OverlayOverflowStrategy.FlipAndShift,
            new LayoutRect(150, 90, 50, 20));
        Assert.Equal(new LayoutRect(100, 50, 100, 80), first.Bounds);
        Assert.Equal(new LayoutRect(150, 10, 100, 80), moved.Bounds);
        Assert.Equal(OverlayPlacement.TopStart, moved.ActualPlacement);
    }

    [Fact]
    public void InvalidGeometryIsRejected()
    {
        Assert.Throws<ArgumentException>(() => OverlayPlacementEngine.Calculate(new(300, 200), new(100, 80),
            OverlayPlacementMode.Anchor, OverlayPlacement.BottomStart, OverlayOverflowStrategy.None));
        Assert.Throws<ArgumentException>(() => OverlayPlacementEngine.Calculate(new(double.NaN, 200), new(100, 80),
            OverlayPlacementMode.Center, OverlayPlacement.Center, OverlayOverflowStrategy.None));
        Assert.Throws<ArgumentException>(() => OverlayPlacementEngine.Calculate(new(300, 200), new(100, 80),
            OverlayPlacementMode.Point, OverlayPlacement.BottomStart, OverlayOverflowStrategy.None,
            new LayoutRect(50, 50, 1, 0)));
    }

    [Fact]
    public void OverlayLimitRejectsEntireScenarioWithoutChangingSession()
    {
        var screen = Guid.NewGuid();
        var trigger = Guid.NewGuid();
        var overlay = Guid.NewGuid();
        var node = Guid.NewGuid();
        var definition = new PreviewDefinition(
            [new(screen, [trigger]), new(overlay, [node])], [], [],
            [
                new(Guid.NewGuid(), screen, trigger, PreviewEvent.Click, [new OpenOverlay(overlay)]),
                new(Guid.NewGuid(), overlay, node, PreviewEvent.Click, [new SetDemoValue(node, "pending"), new OpenOverlay(overlay)]),
                new(Guid.NewGuid(), overlay, node, PreviewEvent.Hover, [new SetDemoValue(node, "rejected"), new OpenOverlay(overlay)])
            ], new(screen, null, null, TokenTheme.Light, new(800, 600)));
        var session = PreviewSession.Start(definition).Trigger(trigger, PreviewEvent.Click);
        for (var i = 1; i < PreviewSession.MaxOpenOverlays; i++)
            session = session.Trigger(node, PreviewEvent.Click);
        Assert.Equal(PreviewSession.MaxOpenOverlays, session.Overlays.Count);
        var before = session.Overlays;
        var instances = session.OverlayInstances.ToArray();
        var values = instances.Select(instance => session.ForSurface(instance.Id).Values.ToArray()).ToArray();
        Assert.Equal("pending", session.ForSurface(instances[^2].Id).Values[node]);
        Assert.Empty(session.ForSurface(instances[^1].Id).Values);
        var rejected = Assert.Throws<InvalidOperationException>(() =>
            session.Trigger(node, PreviewEvent.Hover, sourceSurfaceId: instances[^1].Id));
        Assert.Contains("overlay limit", rejected.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, session.Overlays);
        for (var i = 0; i < instances.Length; i++)
            Assert.Equal(values[i], session.ForSurface(instances[i].Id).Values.ToArray());
        Assert.Empty(session.Reset().Overlays);
    }
}
