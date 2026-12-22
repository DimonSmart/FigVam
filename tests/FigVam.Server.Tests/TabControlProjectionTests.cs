using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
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

    [Theory]
    [InlineData(TabHeaderPlacement.Top, "heightMode")]
    [InlineData(TabHeaderPlacement.Left, "widthMode")]
    public void HeaderPanelUsesOrdinarySizingAndOverflowProperties(TabHeaderPlacement placement, string axis)
    {
        var (document, screen, control) = Setup();
        var config = document.Nodes.Single(n => n.Id == control).TabControl!;
        document = TabControlDocument.SetDefinition(document, control, config with { Placement = placement });
        foreach (var mode in new[] { "Fixed", "Content", "Fill" })
        {
            var configured = document with
            {
                Nodes = document.Nodes.Select(n => n.Id == control ? n with
                {
                    Properties = n.Properties.SetItem("headerSizeMode", new NodeEnumValue(mode))
                        .SetItem("headerOverflow", new NodeEnumValue("Clip"))
                        .SetItem("headerCrossAlignment", new NodeEnumValue("End"))
                } : n).ToArray()
            };
            Assert.Empty(DocumentStructureValidator.Validate(configured, Profile));
            var diagnostics = new List<LayoutDiagnostic>();
            var projected = PreviewTreeProjection.Expand(configured, screen, Profile, null, TokenTheme.Light, diagnostics);
            Assert.Empty(diagnostics);
            var panel = Assert.Single(projected.Nodes, n => n.TabHeaderPanel);
            Assert.Equal(new NodeEnumValue(mode), panel.Properties[axis]);
            Assert.Equal(new NodeEnumValue("Clip"), panel.Properties["overflow"]);
            Assert.Equal(new NodeEnumValue("End"), panel.Properties["crossAlignment"]);
        }
    }

    [Fact]
    public void TemporarySelectionChangesContentWithoutPersistingAndKeepsHeaderIds()
    {
        var (document, screen, control) = Setup();
        var config = document.Nodes.Single(n => n.Id == control).TabControl!;
        var diagnostics = new List<LayoutDiagnostic>();
        var before = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics);
        var next = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics,
            new PreviewProjectionOptions {
            TabSelections = new Dictionary<Guid, Guid?> { [control] = config.Tabs[1].ContentNodeId }
        });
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
        var design = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics, new PreviewProjectionOptions {
            TabSelections = requested,
            ExpandComponents = false
        });
        Assert.Empty(diagnostics);
        Assert.Contains(design.Nodes, n => n.Id == disabled.ContentNodeId);
        var preview = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics, new PreviewProjectionOptions {
            TabSelections = requested
        });
        Assert.DoesNotContain(preview.Nodes, n => n.Id == disabled.ContentNodeId);
        Assert.Contains(diagnostics, d => d.Code == "INVALID_TAB_SELECTION");
    }

    [Fact]
    public void TypedTabSelectionRunsChangeOnceAndSupportsProgrammaticSelection()
    {
        var (document, screen, control) = Setup();
        var config = document.Nodes.Single(n => n.Id == control).TabControl!;
        var button = Guid.NewGuid();
        var other = Guid.NewGuid();
        var definition = new PreviewDefinition(
            [new(screen, [control, button, other])], [], [],
            [
                new(Guid.NewGuid(), screen, control, PreviewEvent.Change, [new SetDemoValue(other, "changed")]),
                new(Guid.NewGuid(), screen, button, PreviewEvent.Click, [new SetDemoValue(control, config.Tabs[2].ContentNodeId.ToString("D"))])
            ],
            new(screen, null, null, TokenTheme.Light, new(800, 600)))
        {
            TabDefaults = new Dictionary<Guid, Guid?> { [control] = config.DefaultTabId },
            ValueKinds = new Dictionary<Guid, PreviewValueKind> { [control] = PreviewValueKind.OptionId },
            ValueConstraints = new Dictionary<Guid, PreviewValueConstraint>
            {
                [control] = VisualNodeProfile.DemoValueConstraint(Profile, document.Nodes.Single(n => n.Id == control))!
            }
        };
        var session = PreviewSession.Start(definition);
        Assert.Same(session, session.SelectTab(control, config.DefaultTabId!.Value));
        var selected = session.SelectTab(control, config.Tabs[1].ContentNodeId);
        Assert.Equal(config.Tabs[1].ContentNodeId.ToString("D"), Assert.IsType<PreviewOptionValue>(selected.TypedValues[control]).Id);
        Assert.Equal("changed", selected.Values[other]);
        Assert.Same(selected, selected.SelectTab(control, config.Tabs[1].ContentNodeId));
        Assert.Throws<InvalidOperationException>(() => session.SelectTab(control, Guid.NewGuid()));
        var programmatic = session.Trigger(button, PreviewEvent.Click);
        Assert.Equal(config.Tabs[2].ContentNodeId.ToString("D"), programmatic.Values[control]);
        Assert.DoesNotContain(other, programmatic.Values.Keys);
        Assert.Empty(selected.Reset().Values);
        Assert.Empty(selected.Back().Values);
    }

}
