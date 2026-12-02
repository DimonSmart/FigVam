using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class TabControlDocumentTests
{
    private static DocumentStructure Document()
    {
        var screen = Guid.NewGuid();
        return new(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [], new(800, 600))], []);
    }

    [Fact]
    public void AddCreatesEditableThemedHeaderAndDeterministicContent()
    {
        var document = Document();
        var id = Guid.NewGuid();
        var changed = DocumentStructureEditor.AddNode(document, document.Screens[0].Id, id, "TabControl");
        Assert.Empty(DocumentStructureValidator.Validate(changed, new VisualNodeProfile()));
        var control = changed.Nodes.Single(n => n.Id == id);
        Assert.NotNull(control.TabControl);
        var config = control.TabControl!;
        Assert.Equal(3, config.Tabs.Count);
        Assert.Equal(control.ChildIds, config.Tabs.Select(t => t.ContentNodeId));
        Assert.Equal(config.Tabs[0].ContentNodeId, config.DefaultTabId);
        Assert.Equal(config.HeaderTemplate.DefinitionId, Assert.Single(changed.ComponentDefinitions).Id);
        Assert.NotEmpty(changed.Tokens);
        var replay = DocumentStructureEditor.AddNode(document, document.Screens[0].Id, id, "TabControl");
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(changed), System.Text.Json.JsonSerializer.Serialize(replay));
        var second = DocumentStructureEditor.AddNode(changed, document.Screens[0].Id, Guid.NewGuid(), "TabControl");
        Assert.Single(second.ComponentDefinitions);
        Assert.Empty(DocumentStructureValidator.Validate(second, new VisualNodeProfile()));
    }

    [Fact]
    public void StructuralEditsPreserveTabIdentityAndNormalizeDefault()
    {
        var document = Document();
        var id = Guid.NewGuid();
        document = DocumentStructureEditor.AddNode(document, document.Screens[0].Id, id, "TabControl");
        var first = document.Nodes.Single(n => n.Id == id).TabControl!.Tabs[0];
        var second = document.Nodes.Single(n => n.Id == id).TabControl!.Tabs[1];
        document = DocumentStructureEditor.MoveNode(document, first.ContentNodeId, id, 1);
        Assert.Equal(first.ContentNodeId, document.Nodes.Single(n => n.Id == id).TabControl!.DefaultTabId);
        document = DocumentStructureEditor.DeleteNode(document, first.ContentNodeId);
        var config = document.Nodes.Single(n => n.Id == id).TabControl!;
        Assert.DoesNotContain(config.Tabs, t => t.ContentNodeId == first.ContentNodeId);
        Assert.NotNull(config.DefaultTabId);
        Assert.Contains(config.Tabs, t => t.ContentNodeId == second.ContentNodeId);
        Assert.Empty(DocumentStructureValidator.Validate(document, new VisualNodeProfile()));
    }

    [Fact]
    public void MissingTemplateAndTemplateCyclesAreRejected()
    {
        var document = Document();
        var id = Guid.NewGuid();
        document = DocumentStructureEditor.AddNode(document, document.Screens[0].Id, id, "TabControl");
        var node = document.Nodes.Single(n => n.Id == id);
        var config = node.TabControl!;
        var missing = TabControlDocument.SetDefinition(document, id, config with
        {
            HeaderTemplate = config.HeaderTemplate with { DefinitionId = Guid.NewGuid() }
        });
        Assert.Contains(DocumentStructureValidator.Validate(missing, new VisualNodeProfile()), e => e.Code == "INVALID_TAB_TEMPLATE");
        var definition = Assert.Single(document.ComponentDefinitions);
        var cycle = DocumentStructureEditor.MoveNode(document, id, definition.RootNodeId, 1);
        Assert.Contains(DocumentStructureValidator.Validate(cycle, new VisualNodeProfile()), e => e.Code == "component-cycle");
    }
}
