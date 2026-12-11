using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using System.Text.Json;

namespace FigVam.Server.Tests;

public class OverlaySessionTests
{
    private static PreviewDefinition Definition(bool modal, bool interactive = true, bool escape = true)
    {
        var main = Guid.NewGuid(); var button = Guid.NewGuid();
        var popup = Guid.NewGuid(); var popupButton = Guid.NewGuid();
        var child = Guid.NewGuid(); var childButton = Guid.NewGuid();
        return new(
            [new(main, [button]), new(popup, [popupButton]), new(child, [childButton])],
            [], [],
            [
                new(Guid.NewGuid(), main, button, PreviewEvent.Click,
                    [new OpenOverlay(popup) { Configuration = new() { Modal = modal, Interactive = interactive, DismissOnEscape = escape, PlacementMode = OverlayPlacementMode.Anchor, Placement = OverlayPlacement.BottomStart } }]),
                new(Guid.NewGuid(), popup, popupButton, PreviewEvent.Click,
                    [new OpenOverlay(child) { Configuration = new() { Modal = false } }]),
                new(Guid.NewGuid(), main, button, PreviewEvent.Hover, [new SetDemoValue(button, "background")]),
                new(Guid.NewGuid(), child, childButton, PreviewEvent.Click, [new CloseOverlay()])
            ], new(main, null, null, TokenTheme.Light, new(800, 600)));
    }

    [Fact]
    public void NonModalDoesNotBlockBackgroundAndCapturesAnchor()
    {
        var d = Definition(false);
        var main = d.Screens[0]; var trigger = main.NodeIds[0];
        var opened = PreviewSession.Start(d).Trigger(trigger, PreviewEvent.Click);
        var overlay = Assert.Single(opened.OverlayInstances);
        Assert.Equal(trigger, overlay.AnchorNodeId);
        Assert.Equal(trigger, overlay.TriggerNodeId);
        Assert.Null(overlay.ParentId);
        Assert.Equal(new[] { d.Screens[1].Id, main.Id }, opened.InteractiveScreenIds);
        var clicked = opened.Trigger(trigger, PreviewEvent.Hover);
        Assert.Equal("background", clicked.Values[trigger]);
        Assert.Equal(overlay.Id, Assert.Single(clicked.OverlayInstances).Id);
    }

    [Fact]
    public void NonInteractiveDoesNotInterceptBackground()
    {
        var d = Definition(false, false);
        var opened = PreviewSession.Start(d).Trigger(d.Screens[0].NodeIds[0], PreviewEvent.Click);
        Assert.Equal(d.Screens[0].Id, Assert.Single(opened.InteractiveScreenIds));
        Assert.Throws<InvalidOperationException>(() => opened.Trigger(d.Screens[1].NodeIds[0], PreviewEvent.Click));
    }

    [Fact]
    public void NestedNonModalCannotUnlockModalBackground()
    {
        var d = Definition(true);
        var opened = PreviewSession.Start(d).Trigger(d.Screens[0].NodeIds[0], PreviewEvent.Click);
        var modal = Assert.Single(opened.OverlayInstances);
        var nested = opened.Trigger(d.Screens[1].NodeIds[0], PreviewEvent.Click);
        Assert.Equal(modal.Id, nested.OverlayInstances[1].ParentId);
        Assert.Equal(new[] { d.Screens[2].Id, d.Screens[1].Id }, nested.InteractiveScreenIds);
        Assert.Throws<InvalidOperationException>(() => nested.Trigger(d.Screens[0].NodeIds[0], PreviewEvent.Hover));
        var escaped = nested.DismissOverlayOnEscape();
        Assert.Equal(modal.Id, Assert.Single(escaped.OverlayInstances).Id);
        Assert.Empty(nested.CloseOverlayInstance(modal.Id).OverlayInstances);
        Assert.Equal(nested.OverlayInstances, nested.CloseOverlayInstance(modal.Id).Back().OverlayInstances);
    }

    [Fact]
    public void EscapeDoesNotSkipTopInteractiveDismissalOptOut()
    {
        var d = Definition(true);
        var childScenario = d.Scenarios[1];
        var child = (OpenOverlay)childScenario.Actions[0];
        var scenarios = d.Scenarios.ToArray();
        scenarios[1] = childScenario with
        {
            Actions = [child with { Configuration = child.Configuration! with { DismissOnEscape = false } }]
        };
        d = d with { Scenarios = scenarios };

        var opened = PreviewSession.Start(d)
            .Trigger(d.Screens[0].NodeIds[0], PreviewEvent.Click)
            .Trigger(d.Screens[1].NodeIds[0], PreviewEvent.Click);
        Assert.Equal(2, opened.OverlayInstances.Count);
        Assert.Same(opened, opened.DismissOverlayOnEscape());
    }

    [Fact]
    public void NonInteractiveOverlayDoesNotConsumeEscape()
    {
        var d = Definition(false, false);
        var opened = PreviewSession.Start(d).Trigger(d.Screens[0].NodeIds[0], PreviewEvent.Click);
        Assert.Same(opened, opened.DismissOverlayOnEscape());
    }

    [Fact]
    public void RepeatedOpenHasDistinctRuntimeIdentity()
    {
        var d = Definition(false);
        var trigger = d.Screens[0].NodeIds[0];
        var opened = PreviewSession.Start(d).Trigger(trigger, PreviewEvent.Click).Trigger(trigger, PreviewEvent.Click);
        Assert.Equal(2, opened.OverlayInstances.Count);
        Assert.NotEqual(opened.OverlayInstances[0].Id, opened.OverlayInstances[1].Id);
        Assert.Null(opened.OverlayInstances[1].ParentId);
        Assert.Equal(opened.OverlayInstances[1].Id,
            Assert.Single(opened.CloseOverlayInstance(opened.OverlayInstances[0].Id).OverlayInstances).Id);
    }

    [Fact]
    public void LegacyActionRoundTripsWithoutConfiguration()
    {
        PreviewAction old = new OpenOverlay(Guid.NewGuid());
        var json = JsonSerializer.Serialize(old);
        Assert.DoesNotContain("Configuration", json);
        Assert.Equal(old, JsonSerializer.Deserialize<PreviewAction>(json));
        PreviewAction configured = new OpenOverlay(Guid.NewGuid()) { Configuration = new() { Modal = false, OffsetX = 7 } };
        Assert.Equal(configured, JsonSerializer.Deserialize<PreviewAction>(JsonSerializer.Serialize(configured)));
    }

    [Fact]
    public void TooltipClosesOnAnchorLeaveWithoutBlockingBackground()
    {
        var d = Definition(false, false);
        var trigger = d.Screens[0].NodeIds[0];
        var opening = (OpenOverlay)d.Scenarios[0].Actions[0];
        d = d with { Scenarios = [d.Scenarios[0] with {
            Event = PreviewEvent.Hover,
            Actions = [opening with { Configuration = opening.Configuration! with { DismissOnAnchorLeave = true } }]
        }] };
        var session = PreviewSession.Start(d).Trigger(trigger, PreviewEvent.Hover);
        Assert.Single(session.OverlayInstances);
        Assert.True(session.IsInteractiveNode(trigger));
        Assert.Empty(session.Trigger(trigger, PreviewEvent.Leave).OverlayInstances);
    }

    [Fact]
    public void OutsideClickUsesRuntimeSurfaceIdentityWhenScreenIsRepeated()
    {
        var screen = Guid.NewGuid(); var trigger = Guid.NewGuid();
        var definition = new PreviewDefinition(
            [new(screen, [trigger])], [], [],
            [new(Guid.NewGuid(), screen, trigger, PreviewEvent.Click,
                [new OpenOverlay(screen) { Configuration = new()
                {
                    Modal = false, PlacementMode = OverlayPlacementMode.Anchor,
                    OutsideClickPolicy = OverlayOutsideClickPolicy.DismissAndPassThrough
                }}])],
            new(screen, null, null, TokenTheme.Light, new(400, 300)));
        var opened = PreviewSession.Start(definition).Trigger(trigger, PreviewEvent.Click);
        var overlay = Assert.Single(opened.OverlayInstances);

        var fromBase = opened.DismissOverlayOnOutsideClick(trigger, Guid.Empty);
        Assert.True(fromBase.PassThrough);
        Assert.Empty(fromBase.Session.OverlayInstances);

        var insideOverlay = opened.DismissOverlayOnOutsideClick(trigger, overlay.Id);
        Assert.False(insideOverlay.PassThrough);
        Assert.Same(opened, insideOverlay.Session);
    }

    [Fact]
    public void ScenarioParentUsesSourceSurfaceIdentityWhenScreenIsRepeated()
    {
        var screen = Guid.NewGuid(); var trigger = Guid.NewGuid();
        var definition = new PreviewDefinition(
            [new(screen, [trigger])], [], [],
            [new(Guid.NewGuid(), screen, trigger, PreviewEvent.Click,
                [new OpenOverlay(screen) { Configuration = new()
                {
                    Modal = false, PlacementMode = OverlayPlacementMode.Anchor
                }}])],
            new(screen, null, null, TokenTheme.Light, new(400, 300)));
        var opened = PreviewSession.Start(definition).Trigger(trigger, PreviewEvent.Click, sourceSurfaceId: Guid.Empty);
        var parent = Assert.Single(opened.OverlayInstances);

        var sibling = opened.Trigger(trigger, PreviewEvent.Click, sourceSurfaceId: Guid.Empty);
        Assert.Null(sibling.OverlayInstances[1].ParentId);

        var nested = opened.Trigger(trigger, PreviewEvent.Click, sourceSurfaceId: parent.Id);
        Assert.Equal(parent.Id, nested.OverlayInstances[1].ParentId);
    }


    [Fact]
    public void RepeatedOverlayValuesAndDisclosureStateAreIsolatedByRuntimeAddress()
    {
        var d = Definition(false);
        var trigger = d.Screens[0].NodeIds[0];
        var input = d.Screens[1].NodeIds[0];
        var opened = PreviewSession.Start(d).Trigger(trigger, PreviewEvent.Click).Trigger(trigger, PreviewEvent.Click);
        var first = opened.OverlayInstances[0].Id;
        var second = opened.OverlayInstances[1].Id;
        Assert.Throws<InvalidOperationException>(() => opened.WithInput(input, "ambiguous"));
        var changed = opened.ForSurface(first).WithInput(input, "first")
            .WithDisclosureState(input, new PreviewDisclosureState { Expanded = true })
            .ForSurface(second).WithInput(input, "second").WithoutSurfaceScope();
        Assert.Equal("first", changed.ForSurface(first).Values[input]);
        Assert.Equal("second", changed.ForSurface(second).Values[input]);
        Assert.True(changed.ForSurface(first).DisclosureState(input).Expanded);
        Assert.False(changed.ForSurface(second).DisclosureState(input).Expanded);
        Assert.False(changed.Values.ContainsKey(input));
        var closed = changed.CloseOverlayInstance(first);
        Assert.Equal("second", closed.ForSurface(second).Values[input]);
        Assert.Equal("first", closed.Back().ForSurface(first).Values[input]);
        Assert.Empty(opened.ForSurface(first).Values);
    }

    [Fact]
    public void ConfigurationRejectsInvalidCombinations()
    {
        Assert.NotNull(new OverlayConfiguration { Modal = true, Interactive = false }.ValidationError());
        Assert.NotNull(new OverlayConfiguration { Modal = true, OutsideClickPolicy = OverlayOutsideClickPolicy.DismissAndPassThrough }.ValidationError());
        Assert.NotNull(new OverlayConfiguration { OffsetX = double.NaN }.ValidationError());
        Assert.NotNull(new OverlayConfiguration { AnchorNodeId = Guid.NewGuid() }.ValidationError());
        Assert.NotNull(new OverlayConfiguration { BackdropTokenId = Guid.NewGuid(), BackdropColor = "#00000066" }.ValidationError());
        Assert.NotNull(new OverlayConfiguration { UseEventPoint = true }.ValidationError());
    }
}
