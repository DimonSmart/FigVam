using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Tests;

public sealed class TabControlProjectionTests
{
    private static readonly VisualNodeProfile Profile = new();

    private static (DocumentStructure Document, Guid Screen, Guid Control) Setup()
    {
        var screen = Guid.NewGuid();
        var control = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, control, "TabControl");
        return (document, screen, control);
    }

    [Theory]
    [InlineData(TabHeaderPlacement.Top)]
    [InlineData(TabHeaderPlacement.Bottom)]
    [InlineData(TabHeaderPlacement.Left)]
    [InlineData(TabHeaderPlacement.Right)]
    public void HeaderAndSelectedContentUseAuthoritativeLayout(TabHeaderPlacement placement)
    {
        var (document, screen, control) = Setup();
        var config = document.Nodes.Single(n => n.Id == control).TabControl!;
        document = TabControlDocument.SetDefinition(document, control, config with { Placement = placement });
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics);
        Assert.Empty(diagnostics);
        var headers = projected.Nodes.Where(n => n.TabHeader is not null).ToArray();
        Assert.Equal(3, headers.Length);
        Assert.Equal(config.DefaultTabId, Assert.Single(headers, n => n.TabHeader!.Selected).TabHeader!.TabId);
        Assert.Contains(projected.Nodes, n => n.Id == config.Tabs[0].ContentNodeId);
        Assert.DoesNotContain(projected.Nodes, n => n.Id == config.Tabs[1].ContentNodeId);
        var layout = DocumentScreenLayout.Calculate(projected, screen, Profile);
        Assert.Empty(layout.Diagnostics);
        var owner = Assert.Single(layout.Boxes, b => b.ObjectId == control).Bounds;
        var panel = Assert.Single(layout.Boxes, b => b.ObjectId == Assert.Single(projected.Nodes, n => n.TabHeaderPanel).Id).Bounds;
        Assert.Equal(420, owner.Width);
        Assert.Equal(300, owner.Height);
        Assert.Equal(placement == TabHeaderPlacement.Right ? owner.X + owner.Width - panel.Width : owner.X, panel.X);
        Assert.Equal(placement == TabHeaderPlacement.Bottom ? owner.Y + owner.Height - panel.Height : owner.Y, panel.Y);
    }

    [Fact]
    public void TemporarySelectionChangesContentWithoutPersistingAndKeepsHeaderIds()
    {
        var (document, screen, control) = Setup();
        var config = document.Nodes.Single(n => n.Id == control).TabControl!;
        var diagnostics = new List<LayoutDiagnostic>();
        var before = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics);
        var next = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics,
            new Dictionary<Guid, Guid?> { [control] = config.Tabs[1].ContentNodeId });
        Assert.Empty(diagnostics);
        Assert.Equal(before.Nodes.Where(n => n.TabHeader is not null).Select(n => n.Id),
            next.Nodes.Where(n => n.TabHeader is not null).Select(n => n.Id));
        Assert.Contains(next.Nodes, n => n.Id == config.Tabs[1].ContentNodeId);
        Assert.DoesNotContain(next.Nodes, n => n.Id == config.Tabs[0].ContentNodeId);
        Assert.Equal(config.DefaultTabId, document.Nodes.Single(n => n.Id == control).TabControl!.DefaultTabId);
    }

    [Fact]
    public void DisabledContentCanBeEditedButCannotBeSelectedInPreview()
    {
        var (document, screen, control) = Setup();
        var config = document.Nodes.Single(n => n.Id == control).TabControl!;
        var disabled = config.Tabs[1] with { Enabled = false };
        document = TabControlDocument.SetDefinition(document, control, config with { Tabs = [config.Tabs[0], disabled, config.Tabs[2]] });
        var requested = new Dictionary<Guid, Guid?> { [control] = disabled.ContentNodeId };
        var diagnostics = new List<LayoutDiagnostic>();
        var design = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics, requested, expandComponents: false);
        Assert.Empty(diagnostics);
        Assert.Contains(design.Nodes, n => n.Id == disabled.ContentNodeId);
        var preview = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics, requested);
        Assert.DoesNotContain(preview.Nodes, n => n.Id == disabled.ContentNodeId);
        Assert.Contains(diagnostics, d => d.Code == "INVALID_TAB_SELECTION");
    }
}
