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
