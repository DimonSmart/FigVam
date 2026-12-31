using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Core.Tests;

public sealed class ControlTemplatePageTests
{
    private static readonly VisualNodeProfile Profile = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AllTemplateKindsShareOnePageRegardlessOfCreationOrder(bool tabsFirst)
    {
        var screen = Guid.NewGuid();
        var originalPage = new PageStructure(Guid.NewGuid(), [screen]);
        var document = new DocumentStructure(Guid.NewGuid(), [originalPage], [new(screen, [], new(800, 600))], []);
        var kinds = ControlTemplateContracts.FullControls.Select(c => c.ControlKind).ToArray();
        if (tabsFirst) document = DocumentStructureEditor.AddNode(document, screen, Guid.NewGuid(), "TabControl");
        foreach (var kind in kinds)
        {
            var owner = Guid.NewGuid();
            var component = Guid.NewGuid();
            document = DocumentStructureEditor.AddNode(document, screen, owner, kind);
            document = kind switch
            {
                "Button" => DefaultButtonTemplate.CreateEditableCopy(document, owner, component, Profile),
                "TextInput" => DefaultTextInputTemplate.CreateEditableCopy(document, owner, component, Profile),
                "NumericInput" => DefaultNumericTemplate.CreateEditableCopy(document, owner, component, Profile),
                _ when ControlTemplateContracts.IsToggle(kind) => DefaultToggleTemplate.CreateEditableCopy(document, owner, component, Profile),
                _ when ControlTemplateContracts.IsRange(kind) => DefaultRangeTemplate.CreateEditableCopy(document, owner, component, Profile),
                _ => DefaultDisclosureTemplate.CreateEditableCopy(document, owner, component, Profile)
            };
            Assert.Empty(DocumentStructureValidator.Validate(document, Profile));
        }
        if (!tabsFirst) document = DocumentStructureEditor.AddNode(document, screen, Guid.NewGuid(), "TabControl");
        var page = Assert.Single(document.Pages, p => p.Name == "Control Templates");
        Assert.Equal(2, document.Pages.Count);
        Assert.Equal(originalPage, document.Pages[0]);
        Assert.Equal(kinds.Length + 1, page.ScreenIds.Count);
        Assert.Equal(document.ComponentDefinitions.Select(c => c.RootNodeId).Order(),
            document.Screens.Where(s => page.ScreenIds.Contains(s.Id)).Select(s => Assert.Single(s.ChildIds)).Order());
        Assert.Empty(DocumentStructureValidator.Validate(document, Profile));
    }

    [Fact]
    public void LegacyNodeAddedReplayKeepsOriginalTemplatePageIdentity()
    {
        var screen = Guid.NewGuid();
        var existingPageId = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen]), new(existingPageId, []) { Name = "Control Templates" }],
            [new(screen, [], new(800, 600))], []);
        var node = Guid.NewGuid();
        var legacy = new DocumentEventApplier(Profile).Apply(document, new NodeAdded(screen, node, "TabControl"), document.Id, true);
        Assert.Equal(2, legacy.Pages.Count(p => p.Name == "Control Templates"));
        Assert.Empty(legacy.Pages.Single(p => p.Id == existingPageId).ScreenIds);
        var originalTemplatePage = legacy.Pages.Last();
        var renamed = new DocumentEventApplier(Profile).Apply(legacy,
            new PageRenamed(originalTemplatePage.Id, "Legacy header"), document.Id, true);
        Assert.Equal("Legacy header", renamed.Pages.Last().Name);

        var current = DocumentStructureEditor.AddNode(document, screen, node, "TabControl");
        Assert.Single(current.Pages, p => p.Name == "Control Templates");
        Assert.Equal(originalTemplatePage.ScreenIds, current.Pages.Single(p => p.Id == existingPageId).ScreenIds);
        var patch = DocumentPatch.Between(document, current);
        Assert.True(DocumentStructuralEquality.Equal(current,
            new DocumentEventApplier(Profile).Apply(document, new BatchApplied(patch), document.Id, true)));
        Assert.True(DocumentStructuralEquality.Equal(document, patch.Reverse().Apply(current)!));
    }
}
