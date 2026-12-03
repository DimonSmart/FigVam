using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class TabControlSelectionTests
{
    [Fact]
    public void StableIdsSurviveReorderAndFallbackSkipsDisabledTabs()
    {
        var first = new TabItem(Guid.NewGuid(), "First");
        var second = new TabItem(Guid.NewGuid(), "Second");
        var third = new TabItem(Guid.NewGuid(), "Third");
        Assert.Equal(second.ContentNodeId, TabControlSelection.Normalize([third, second, first], second.ContentNodeId));
        Assert.Equal(third.ContentNodeId, TabControlSelection.Normalize([first, second with { Enabled = false }, third], second.ContentNodeId));
        Assert.Equal(third.ContentNodeId, TabControlSelection.Normalize([first, third], second.ContentNodeId, 1));
        Assert.Null(TabControlSelection.Normalize([first with { Enabled = false }], first.ContentNodeId));
        Assert.False(TabControlSelection.CanSelect([first], null));
        Assert.True(TabControlSelection.CanSelect([], null));
    }

    [Fact]
    public void CopiedScenarioValuesReferenceTheCopiedTabOnly()
    {
        var tab = new TabItem(Guid.NewGuid(), "Source");
        var copyId = Guid.NewGuid();
        var template = new ControlTemplateAssignment(Guid.NewGuid(), new Dictionary<Guid, string>(), []);
        var config = new TabControlDefinition([tab], tab.ContentNodeId, TabHeaderPlacement.Top, template);
        Guid Map(Guid id) => id == tab.ContentNodeId ? copyId : throw new InvalidOperationException();
        Assert.Equal(copyId.ToString("D"), TabControlSelection.RemapDemoValue(config, tab.ContentNodeId.ToString("D"), Map));
        Assert.Equal(tab.ContentNodeId.ToString("D"), TabControlSelection.RemapDemoValue(null, tab.ContentNodeId.ToString("D"), Map));
        Assert.Null(TabControlSelection.RemapDemoValue(config, null, Map));
    }

    [Fact]
    public void KeyboardMovementWrapsAndSkipsUnavailableItems()
    {
        var first = new TabItem(Guid.NewGuid(), "First");
        var second = new TabItem(Guid.NewGuid(), "Second", false);
        var third = new TabItem(Guid.NewGuid(), "Third");
        TabItem[] tabs = [first, second, third];
        Assert.Equal(third.ContentNodeId, TabControlSelection.Move(tabs, first.ContentNodeId, 1));
        Assert.Equal(first.ContentNodeId, TabControlSelection.Move(tabs, third.ContentNodeId, 1));
        Assert.Equal(third.ContentNodeId, TabControlSelection.Move(tabs, first.ContentNodeId, -1));
        var context = TabControlSelection.HeaderContext(second, 1, first.ContentNodeId);
        Assert.Equal(new ComponentNumber(1), context["Index"]);
        Assert.Equal(new ComponentBool(false), context["Enabled"]);
        Assert.Equal(new ComponentBool(false), context["Selected"]);
        Assert.Equal(new ComponentText(second.ContentNodeId.ToString("D")), context["Id"]);
    }
}
