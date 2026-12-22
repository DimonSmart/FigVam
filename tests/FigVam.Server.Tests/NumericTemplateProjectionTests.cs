using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;
using FigVam.Application.Documents;

namespace FigVam.Server.Tests;

public sealed class NumericTemplateProjectionTests
{
    private static readonly VisualNodeProfile Profile = new();

    private static (DocumentStructure Document, Guid Screen, Guid Owner) Setup()
    {
        var screen = Guid.NewGuid(); var owner = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, owner, "NumericInput");
        return (document, screen, owner);
    }

    [Fact]
    public void ImplicitStandardUsesStableFunctionalPartsAndReferenceGeometry()
    {
        var (document, screen, owner) = Setup();
        Assert.Empty(DocumentStructureValidator.Validate(document, Profile));
        var diagnostics = new List<LayoutDiagnostic>();
        var first = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Light, diagnostics);
        var second = PreviewTreeProjection.Expand(document, screen, Profile, null, TokenTheme.Dark, diagnostics,
            new PreviewProjectionOptions {
            NumericValues = new Dictionary<Guid, double> { [owner] = 100 }
        });
        Assert.Empty(diagnostics);
        var parts = first.Nodes.Where(n => n.NumericPart is not null).ToDictionary(n => n.NumericPart!.Role);
        Assert.Equal(3, parts.Count);
        Assert.True(parts["Increment"].NumericPart!.Enabled);
        Assert.False(parts["Decrement"].NumericPart!.Enabled);
        var next = second.Nodes.Where(n => n.NumericPart is not null).ToDictionary(n => n.NumericPart!.Role);
        foreach (var role in parts.Keys) Assert.Equal(parts[role].Id, next[role].Id);
        Assert.False(next["Increment"].NumericPart!.Enabled);
        Assert.True(next["Decrement"].NumericPart!.Enabled);
        Assert.Equal(100d, next["ValueEditor"].NumericPart!.Value);
        var layout = DocumentScreenLayout.Calculate(first, screen, Profile);
        Assert.Empty(layout.Diagnostics);
        Assert.Equal(160, Assert.Single(layout.Boxes, b => b.ObjectId == owner).Bounds.Width);
        Assert.Single(document.Nodes);
        Assert.Empty(document.ComponentDefinitions);
        Assert.Null(document.Nodes[0].ControlTemplate);
    }

    [Fact]
    public void EditableCopyAndPartReplacementPersistAndUndoThroughOrdinaryPatches()
    {
        var (original, screen, owner) = Setup();
        var definitionId = Guid.NewGuid();
        var document = DefaultNumericTemplate.CreateEditableCopy(original, owner, definitionId, Profile);
        Assert.Empty(DocumentStructureValidator.Validate(document, Profile));
        var patch = DocumentPatch.Between(original, document);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(original), System.Text.Json.JsonSerializer.Serialize(patch.Reverse().Apply(document)));
        var definition = Assert.Single(document.ComponentDefinitions);
        var replacementRoot = Guid.NewGuid(); var replacementId = Guid.NewGuid();
        var sourceScreen = document.Screens.Single(s => s.ChildIds.Contains(definition.RootNodeId)).Id;
        document = DocumentStructureEditor.AddNode(document, sourceScreen, replacementRoot, "Ellipse");
        var replacement = new ComponentDefinition(replacementId, "Circle", "", replacementRoot, [], [], [])
        {
            ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [replacementRoot] = "Increment" })
        };
        var config = document.Nodes.Single(n => n.Id == owner).ControlTemplate!;
        var changed = document with
        {
            ComponentDefinitions = [.. document.ComponentDefinitions, replacement],
            Nodes = document.Nodes.Select(n => n.Id == owner ? n with
            {
                ControlTemplate = config with { PartTemplates = new Dictionary<string, ControlTemplateUse>
                {
                    ["Increment"] = new(new(replacementId, new Dictionary<Guid, string>(), []), new Dictionary<Guid, ComponentValue>())
                } }
            } : n).ToArray()
        };
        Assert.Empty(DocumentStructureValidator.Validate(changed, Profile));
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(changed, screen, Profile, null, TokenTheme.Light, diagnostics);
        Assert.Empty(diagnostics);
        var up = Assert.Single(projected.Nodes, n => n.NumericPart?.Role == "Increment");
        Assert.Equal("Ellipse", up.Kind);
        Assert.True(up.TemplateVisual);
        Assert.DoesNotContain(changed.Nodes, n => n.Id == up.Id);
        Assert.Empty(DocumentScreenLayout.Calculate(projected, screen, Profile).Diagnostics);
    }

    [Fact]
    public void IncompleteAssignmentsAndCyclesAreRejected()
    {
        var (original, screen, owner) = Setup();
        var changed = DefaultNumericTemplate.CreateEditableCopy(original, owner, Guid.NewGuid(), Profile);
        var def = Assert.Single(changed.ComponentDefinitions);
        var missing = changed with { ComponentDefinitions = [def with { ControlTemplate = new("NumericInput", new Dictionary<Guid, string>()) }] };
        Assert.Contains(DocumentStructureValidator.Validate(missing, Profile), d => d.Code == "INVALID_CONTROL_TEMPLATE");
        var cycle = DocumentStructureEditor.MoveNode(changed, owner, def.RootNodeId, 0);
        Assert.Contains(DocumentStructureValidator.Validate(cycle, Profile), d => d.Code == "component-cycle");
    }
}
