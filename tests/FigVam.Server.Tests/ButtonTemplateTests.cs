using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Tests;

public sealed class ButtonTemplateTests
{
    private static readonly VisualNodeProfile Profile = new();

    [Fact]
    public void SharedTemplateReplacesFallbackAndPreservesContentAcrossAssignments()
    {
        var icon = new NodeStructure(Guid.NewGuid(), "Icon", []);
        var text = new NodeStructure(Guid.NewGuid(), "Text", []);
        var first = new NodeStructure(Guid.NewGuid(), "Button", [icon.Id]);
        var second = new NodeStructure(Guid.NewGuid(), "Button", [text.Id]);
        var screen = new ScreenStructure(Guid.NewGuid(), [first.Id, second.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [first, second, icon, text]);
        var definitionId = Guid.NewGuid();
        doc = DefaultButtonTemplate.CreateEditableCopy(doc, first.Id, definitionId, Profile);
        var config = doc.Nodes.Single(n => n.Id == first.Id).ControlTemplate!;
        doc = doc with { Nodes = doc.Nodes.Select(n => n.Id == second.Id ? n with { ControlTemplate = config } : n).ToArray() };
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));

        DocumentStructure Expand(DocumentStructure source)
        {
            var diagnostics = new List<LayoutDiagnostic>();
            var result = PreviewTreeProjection.Expand(source, screen.Id, Profile, null, TokenTheme.Light, diagnostics);
            Assert.Empty(diagnostics);
            return result;
        }

        var projection = Expand(doc);
        var root1 = projection.Nodes.Single(n => n.Id == projection.Nodes.Single(n => n.Id == first.Id).ChildIds.Single());
        var root2 = projection.Nodes.Single(n => n.Id == projection.Nodes.Single(n => n.Id == second.Id).ChildIds.Single());
        Assert.NotEqual(root1.Id, root2.Id);
        Assert.True(root1.TemplateVisual);
        Assert.Equal(new[] { icon.Id }, root1.ChildIds);
        Assert.Equal(new[] { text.Id }, root2.ChildIds);
        Assert.False(projection.Nodes.Single(n => n.Id == icon.Id).TemplateVisual);
        Assert.Equal(new[] { icon.Id }, doc.Nodes.Single(n => n.Id == first.Id).ChildIds);
        var incompatible = doc with { ComponentDefinitions = doc.ComponentDefinitions.Select(d => d.Id == definitionId ? d with { Slots = [] } : d).ToArray() };
        Assert.Contains(DocumentStructureValidator.Validate(incompatible, Profile), e => e.Code == "INVALID_CONTROL_TEMPLATE");

        doc = DefaultButtonTemplate.CreateEditableCopy(doc, first.Id, Guid.NewGuid(), Profile);
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        projection = Expand(doc);
        Assert.Contains(projection.Nodes, n => n.TemplateVisual && n.ChildIds.SequenceEqual(new[] { icon.Id }));
        doc = doc with { Nodes = doc.Nodes.Select(n => n.Id == first.Id ? n with { ControlTemplate = null } : n).ToArray() };
        Assert.Equal(new[] { icon.Id }, Expand(doc).Nodes.Single(n => n.Id == first.Id).ChildIds);
    }

    [Fact]
    public void EmptyContentUsesTextContextAndPressedVariant()
    {
        var owner = new NodeStructure(Guid.NewGuid(), "Button", []);
        owner = owner with { Properties = owner.Properties.SetItem("text", new NodeStringValue("Saved text")) };
        var screen = new ScreenStructure(Guid.NewGuid(), [owner.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [owner]);
        doc = DefaultButtonTemplate.CreateEditableCopy(doc, owner.Id, Guid.NewGuid(), Profile);
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        var diagnostics = new List<LayoutDiagnostic>();
        var projection = PreviewTreeProjection.Expand(doc, screen.Id, Profile, null, TokenTheme.Light, diagnostics,
            controlPartStates: new Dictionary<Guid, ControlVisualState> { [owner.Id] = ControlVisualState.Pressed });
        Assert.Empty(diagnostics);
        var root = projection.Nodes.Single(n => n.Id == projection.Nodes.Single(n => n.Id == owner.Id).ChildIds.Single());
        Assert.Equal(new NodeNumberValue(0.75), root.Properties["opacity"]);
        Assert.Equal(new NodeStringValue("Saved text"), projection.Nodes.Single(n => n.Id == root.ChildIds.Single()).Properties["text"]);
    }
}
