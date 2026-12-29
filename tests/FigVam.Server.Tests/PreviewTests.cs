using FigVam.Domain.Tokens;
using FigVam.Domain.Preview;

namespace FigVam.Server.Tests;

public class PreviewTests
{
    private static PreviewDefinition Definition()
    {
        var screen = Guid.NewGuid(); var node = Guid.NewGuid(); var next = Guid.NewGuid(); var nextNode = Guid.NewGuid();
        var variant = Guid.NewGuid(); var dataset = Guid.NewGuid();
        return new([new(screen, [node]), new(next, [nextNode])], [new(variant, screen)], [dataset],
        [
            new(Guid.NewGuid(), screen, node, PreviewEvent.Click, [new SetDemoValue(node, "demo"), new SelectDataset(dataset), new OpenOverlay(next)]),
            new(Guid.NewGuid(), next, nextNode, PreviewEvent.Leave, [new CloseOverlay()]),
            new(Guid.NewGuid(), screen, node, PreviewEvent.Hover, [new ShowVariant(variant), new Navigate(next)]),
            new(Guid.NewGuid(), next, nextNode, PreviewEvent.Change, [new ResetPreview()])
        ], new(screen, null, null, TokenTheme.Light, new(800, 600)));
    }

    [Fact]
    public void EventsApplyActionsAtomicallyAndBackRestoresCompleteState()
    {
        var d = Definition(); var start = PreviewSession.Start(d); var node = d.Screens[0].NodeIds[0];
        var clicked = start.Trigger(node, PreviewEvent.Click);
        Assert.Equal(d.DatasetIds[0], clicked.Selection.DatasetId);
        Assert.Null(clicked.Selection.VariantId);
        Assert.Equal("demo", clicked.Values[node]);
        Assert.Equal(d.Screens[1].Id, Assert.Single(clicked.Overlays));
        Assert.Empty(start.Values);
        var closed = clicked.Trigger(d.Screens[1].NodeIds[0], PreviewEvent.Leave);
        Assert.Empty(closed.Overlays);
        Assert.Single(closed.Back().Overlays);
        var back = closed.Back().Back();
        Assert.Equal(d.InitialSelection, back.Selection);
        Assert.Empty(back.Values); Assert.False(back.CanGoBack);
    }

    [Fact]
    public void SelectionAxesAreIndependentAndFlowCanBeReplayedAndReset()
    {
        var d = Definition(); var node = d.Screens[0].NodeIds[0];
        var start = PreviewSession.Start(d);
        var datasetOnly = start.Select(start.Selection with { DatasetId = d.DatasetIds[0] });
        Assert.Equal(start.Selection.ScreenId, datasetOnly.Selection.ScreenId);
        Assert.Equal(start.Selection.VariantId, datasetOnly.Selection.VariantId);
        var first = datasetOnly.Trigger(node, PreviewEvent.Hover);
        var second = PreviewSession.Start(d).Select(d.InitialSelection with { DatasetId = d.DatasetIds[0] }).Trigger(node, PreviewEvent.Hover);
        Assert.Equal(first.Selection, second.Selection);
        Assert.Null(first.Selection.VariantId);
        Assert.Equal(d.DatasetIds[0], first.Selection.DatasetId);
        Assert.Equal(d.InitialSelection, first.RestartFlow().Selection);
        Assert.False(first.RestartFlow().CanGoBack);
        var resetAction = first.Trigger(d.Screens[1].NodeIds[0], PreviewEvent.Change);
        Assert.Equal(d.InitialSelection, resetAction.Selection);
        Assert.Equal(first.Selection, resetAction.Back().Selection);
        Assert.Equal(d.InitialSelection, first.Reset().Selection);
    }

    [Fact]
    public void DiagnosticsRejectInvalidReferencesAndViewportBeforeExecution()
    {
        var d = Definition(); var missing = Guid.NewGuid(); var scenario = d.Scenarios[0];
        d = d with { InitialSelection = d.InitialSelection with { Viewport = new(double.NaN, 0) },
            Scenarios = [scenario with { NodeId = d.Screens[1].NodeIds[0], Actions = [new Navigate(missing), new SelectDataset(d.Screens[0].Id)] }] };
        var errors = PreviewValidator.Validate(d);
        Assert.Contains(errors, e => e.Code == "missing-reference" && e.ReferenceId == missing);
        Assert.Contains(errors, e => e.Code == "wrong-reference-type" && e.ReferenceId == d.Screens[0].Id);
        Assert.Contains(errors, e => e.Code == "node-screen-mismatch");
        Assert.Contains(errors, e => e.Code == "invalid-viewport");
        Assert.Throws<InvalidOperationException>(() => PreviewSession.Start(d));
    }

    [Fact]
    public void BackHistoryIsBoundedAndPresentationSurvivesBackAndReset()
    {
        var d = Definition();
        var start = PreviewSession.Start(d);
        var session = start;
        for (var i = 0; i < 300; i++)
            session = session.Select(session.Selection with { DatasetId = i % 2 == 0 ? d.DatasetIds[0] : null });
        Assert.Equal(256, session.HistoryDepth());
        var viewport = new PreviewViewport(420, 300);
        session = session.WithPresentation(TokenTheme.Dark, viewport);
        var reset = session.Reset();
        Assert.Equal(TokenTheme.Dark, reset.Selection.Theme);
        Assert.Equal(viewport, reset.Selection.Viewport);
        Assert.False(reset.CanGoBack);
        for (var i = 0; i < 256; i++)
        {
            Assert.True(session.CanGoBack);
            session = session.Back();
            Assert.Equal(TokenTheme.Dark, session.Selection.Theme);
            Assert.Equal(viewport, session.Selection.Viewport);
        }
        Assert.False(session.CanGoBack);
        Assert.Same(session, session.Back());
        Assert.Equal(TokenTheme.Light, start.Selection.Theme);
    }

    [Fact]
    public void SelectionAndSameScreenNavigationPreserveDistinctTransitionSemantics()
    {
        var d = Definition();
        var screen = d.Screens[0].Id;
        var node = d.Screens[0].NodeIds[0];
        var popup = d.Screens[1].Id;
        var variant = d.Variants[0].Id;
        d = d with { Scenarios =
        [
            new(Guid.NewGuid(), screen, node, PreviewEvent.Click,
                [new SetDemoValue(node, "base"), new OpenOverlay(popup) { Configuration = new() { Modal = false } }]),
            new(Guid.NewGuid(), screen, node, PreviewEvent.Hover, [new Navigate(screen)])
        ] };
        var opened = PreviewSession.Start(d).Select(d.InitialSelection with { VariantId = variant }).Trigger(node, PreviewEvent.Click);
        var surface = Assert.Single(opened.OverlayInstances).Id;
        var selected = opened.Select(opened.Selection with { DatasetId = d.DatasetIds[0] });
        Assert.Equal(surface, Assert.Single(selected.OverlayInstances).Id);
        var navigated = selected.Trigger(node, PreviewEvent.Hover);
        Assert.Empty(navigated.OverlayInstances);
        Assert.Equal(variant, navigated.Selection.VariantId);
        Assert.Equal(d.DatasetIds[0], navigated.Selection.DatasetId);
        Assert.Equal("base", navigated.Values[node]);
        Assert.Equal(surface, Assert.Single(navigated.Back().OverlayInstances).Id);
        Assert.Equal(surface, Assert.Single(opened.OverlayInstances).Id);
    }

    [Fact]
    public void ScreenDependenciesIncludeBothConditionalBranchesAndTransitiveOverlays()
    {
        var d = Definition();
        var screen = d.Screens[0].Id;
        var node = d.Screens[0].NodeIds[0];
        var next = d.Screens[1].Id;
        var nextNode = d.Screens[1].NodeIds[0];
        var other = Guid.NewGuid(); var overlay = Guid.NewGuid(); var unused = Guid.NewGuid();
        d = d with
        {
            Screens = [.. d.Screens, new(other, []), new(overlay, []), new(unused, [])],
            Scenarios =
            [
                new(Guid.NewGuid(), screen, node, PreviewEvent.Click,
                    [new ConditionalAction(new BehaviorLiteral(PrototypeValue.From(true)), [new Navigate(next)], [new Navigate(other)])]),
                new(Guid.NewGuid(), next, nextNode, PreviewEvent.Hover, [new OpenOverlay(overlay)])
            ]
        };
        var session = PreviewSession.Start(d);
        Assert.True(session.DependentScreenIds().SetEquals([screen, next, other, overlay]));
        var navigated = session.Trigger(node, PreviewEvent.Click);
        Assert.Equal(next, navigated.Selection.ScreenId);
        Assert.True(navigated.DependentScreenIds().SetEquals([screen, next, other, overlay]));
    }
}
