using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class UniversalControlTemplateTests
{
    [Theory]
    [InlineData("Checkbox", "CheckMark")]
    [InlineData("RadioButton", "SelectionMark")]
    [InlineData("Switch", "Thumb")]
    public void ToggleContractsDistinguishFunctionalAndVisualRoles(string kind, string visual)
    {
        var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == kind);
        Assert.Equal("ClickSurface", contract.PrimaryVisualRole);
        Assert.True(contract.Parts.Single(p => p.Name == "ClickSurface").IsFunctional);
        Assert.False(contract.Parts.Single(p => p.Name == visual).IsFunctional);
        Assert.Empty(ControlTemplateContracts.ActionsForRole(contract, visual));
        Assert.Contains("Change", ControlTemplateContracts.ActionsForRole(contract, "ClickSurface"));
        Assert.DoesNotContain("Change", ControlTemplateContracts.ActionsForRole(ControlTemplateContracts.Button, "ClickSurface"));
        var profile = new VisualNodeProfile();
        var owner = new NodeStructure(Guid.NewGuid(), kind, []);
        var occurrence = TogglePartOccurrence.Create(owner, profile, "true");
        Assert.True(occurrence.Checked);
        Assert.Equal(ControlVisualState.Selected | ControlVisualState.Hover, occurrence.ResolveState(ControlVisualState.Hover));
        Assert.Equal(ControlVisualState.Selected | ControlVisualState.Disabled,
            (occurrence with { Enabled = false }).ResolveState(ControlVisualState.Hover));
        var standard = DefaultToggleTemplate.Create(Guid.NewGuid(), owner, profile);
        Assert.Empty(ControlTemplateContracts.ValidateAssignment(contract, standard.Definition, standard.Configuration.Full.Assignment));
        Assert.Empty(ControlTemplateContracts.ValidateRoles(contract, standard.Definition, standard.Nodes, standard.Definition.ControlTemplate!.Roles));
    }

    [Fact]
    public void FullTemplateRequiresOnlyOneEditorAndAllowsArbitraryButtonShapes()
    {
        var root = Guid.NewGuid(); var field = Guid.NewGuid(); var up = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Stepper", "", root, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [field, up]), new(field, "TextInput", []), new(up, "Ellipse", [])];
        var roles = new Dictionary<Guid, string> { [field] = "ValueEditor", [up] = "Increment" };
        Assert.Empty(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles));
        roles.Remove(up);
        Assert.Empty(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles));
        roles.Clear();
        Assert.Contains(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles),
            d => d.Code == "INVALID_CONTROL_PART_COUNT");
        roles[up] = "ValueEditor";
        Assert.Contains(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles),
            d => d.Code == "INVALID_CONTROL_PART_KIND");
        roles[field] = "ValueEditor";
        Assert.Contains(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles),
            d => d.Code == "INVALID_CONTROL_PART_COUNT");
    }

    [Fact]
    public void DecorativeRolesMayNestButFunctionalRolesMayNot()
    {
        var root = Guid.NewGuid(); var surface = Guid.NewGuid(); var indicator = Guid.NewGuid(); var mark = Guid.NewGuid();
        var contract = new ControlTemplateContract("Example",
            [new("Surface", 1, 1, []), new("Indicator", 0, 1, []) { IsFunctional = false },
             new("Mark", 0, 1, []) { IsFunctional = false }, new("Other", 0, 1, [])],
            new Dictionary<string, ComponentParameterType>(), ControlVisualState.Hover);
        var definition = new ComponentDefinition(Guid.NewGuid(), "Example", "", root, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [surface]), new(surface, "Frame", [indicator]),
            new(indicator, "Frame", [mark]), new(mark, "Ellipse", [])];
        var roles = new Dictionary<Guid, string> { [surface] = "Surface", [indicator] = "Indicator", [mark] = "Mark" };
        Assert.Empty(ControlTemplateContracts.ValidateRoles(contract, definition, nodes, roles));
        roles[mark] = "Other";
        Assert.Contains(ControlTemplateContracts.ValidateRoles(contract, definition, nodes, roles), d => d.Code == "NESTED_CONTROL_PART");
    }

    [Fact]
    public void NestedVisualRolesInheritStateWithoutOverwritingIndependentFunctionalParts()
    {
        var root = Guid.NewGuid(); var field = Guid.NewGuid(); var decoration = Guid.NewGuid(); var parameter = Guid.NewGuid();
        var hovered = Guid.NewGuid(); var replacementId = Guid.NewGuid(); var replacementRoot = Guid.NewGuid();
        var contract = new ControlTemplateContract("Example",
            [new("Container", 1, 1, []) { IsFunctional = false }, new("Editor", 1, 1, []),
             new("Mark", 0, 1, []) { IsFunctional = false }], new Dictionary<string, ComponentParameterType>(), ControlVisualState.Hover);
        var definition = new ComponentDefinition(Guid.NewGuid(), "Example", "", root,
            [new(parameter, "Opacity", ComponentParameterType.Number, new ComponentNumber(1))], [],
            [new(hovered, "Hover", ComponentVariantKind.Hover, null,
                new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentNumber(0.5) })])
        { Bindings = [new(parameter, field, "opacity"), new(parameter, decoration, "opacity"), new(parameter, root, "opacity")] };
        var replacement = new ComponentDefinition(replacementId, "Replacement", "", replacementRoot, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [field]), new(field, "Frame", [decoration]),
            new(decoration, "Ellipse", []), new(replacementRoot, "Frame", [])];
        var document = new DocumentStructure(Guid.NewGuid(), [], [], nodes);
        var model = new ComponentModel(document, [definition, replacement], [], [], []);
        var assignment = new ControlTemplateAssignment(definition.Id, new Dictionary<Guid, string>(), [new(ControlVisualState.Hover, hovered)]);
        var roles = new Dictionary<Guid, string> { [root] = "Container", [field] = "Editor", [decoration] = "Mark" };
        var states = new Dictionary<string, ControlVisualState> { ["Editor"] = ControlVisualState.Hover };
        var context = new Dictionary<string, ComponentValue>();
        var profile = new VisualNodeProfile();
        foreach (var order in new[] { roles, roles.Reverse().ToDictionary(p => p.Key, p => p.Value) })
        {
            var result = ControlTemplateCompositionResolver.Resolve(model, contract,
                new(new(assignment, order), new Dictionary<string, ControlTemplateSource>()),
                context, ControlVisualState.Default, states, profile);
            Assert.Equal(new NodeNumberValue(1), result.Full.Nodes.Single(n => n.Id == root).Properties["opacity"]);
            Assert.Equal(new NodeNumberValue(0.5), result.Full.Nodes.Single(n => n.Id == field).Properties["opacity"]);
            Assert.Equal(new NodeNumberValue(0.5), result.Full.Nodes.Single(n => n.Id == decoration).Properties["opacity"]);
        }
        var part = new ControlTemplateSource(new(replacementId, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, string> { [replacementRoot] = "Container" });
        Assert.Throws<InvalidOperationException>(() => ControlTemplateCompositionResolver.Resolve(model, contract,
            new(new(assignment, roles), new Dictionary<string, ControlTemplateSource> { ["Container"] = part }),
            context, ControlVisualState.Default, states, profile));
        Assert.Throws<InvalidOperationException>(() => ControlTemplateCompositionResolver.Resolve(model, contract,
            new(new(assignment, roles), new Dictionary<string, ControlTemplateSource>()),
            context, ControlVisualState.Default, new Dictionary<string, ControlVisualState> { ["Mark"] = ControlVisualState.Hover }, profile));
    }

    [Fact]
    public void PartTemplateDoesNotRequireOtherRoles()
    {
        var root = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Round button", "", root, [], [], []);
        Assert.Empty(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition,
            [new(root, "Ellipse", [])], new Dictionary<Guid, string> { [root] = "Increment" }, "Increment"));
    }

    [Fact]
    public void NumericContextAndPartStatesAreIndependent()
    {
        var context = NumericInputTemplateContext.Create(10, 0, 10, 1, "", true, false);
        Assert.Equal(new ComponentBool(false), context["CanIncrement"]);
        Assert.Equal(new ComponentBool(true), context["CanDecrement"]);
        Assert.True(NumericInputTemplateContext.PartState("Increment", ControlVisualState.Hover, 10, 0, 10, true, false)
            .HasFlag(ControlVisualState.Disabled));
        Assert.Equal(ControlVisualState.Hover,
            NumericInputTemplateContext.PartState("Decrement", ControlVisualState.Hover, 10, 0, 10, true, false));
        Assert.Equal(ControlVisualState.Invalid,
            NumericInputTemplateContext.PartState("ValueEditor", ControlVisualState.Default, 5, 0, 10, true, true));
    }

    [Fact]
    public void InvalidFallbackSurvivesFocusAndDisabledWins()
    {
        var normal = Guid.NewGuid(); var invalid = Guid.NewGuid(); var disabled = Guid.NewGuid(); var focus = Guid.NewGuid();
        var assignment = new ControlTemplateAssignment(Guid.NewGuid(), new Dictionary<Guid, string>(),
            [new(ControlVisualState.Default, normal), new(ControlVisualState.Invalid, invalid),
             new(ControlVisualState.Disabled, disabled), new(ControlVisualState.Focused, focus)]);
        Assert.Equal(invalid, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Invalid | ControlVisualState.Focused));
        Assert.Equal(disabled, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Invalid | ControlVisualState.Disabled));
    }

    [Fact]
    public void ContextAndStateContractsAreControlSpecific()
    {
        var parameter = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Template", "", Guid.NewGuid(),
            [new(parameter, "Value", ComponentParameterType.Text, new ComponentText(""))], [], []);
        var assignment = new ControlTemplateAssignment(definition.Id, new Dictionary<Guid, string> { [parameter] = "Value" },
            [new(ControlVisualState.Selected, Guid.NewGuid())]);
        var errors = ControlTemplateContracts.ValidateAssignment(ControlTemplateContracts.NumericInput, definition, assignment);
        Assert.Contains(errors, e => e.Code == "INVALID_CONTROL_TEMPLATE_CONTEXT");
        Assert.Contains(errors, e => e.Code == "INVALID_CONTROL_TEMPLATE_STATE");
    }

    [Fact]
    public void StepAvailabilityUsesTheExistingPreviewNumberContract()
    {
        Assert.Null(NumericInputTemplateContext.TryStep(9, 0, 10, 3, 1));
        Assert.Equal(6d, NumericInputTemplateContext.TryStep(9, 0, 10, 3, -1));
        Assert.Equal(0.3d, NumericInputTemplateContext.TryStep(0.2, 0, 0.3, 0.1, 1));
        Assert.Equal(new ComponentBool(false), NumericInputTemplateContext.Create(9, 0, 10, 3, "", true, false)["CanIncrement"]);
    }

    [Fact]
    public void CompositionResolvesIndependentPartVariantsAndReplacementWithoutCopyingDocument()
    {
        var root = Guid.NewGuid(); var field = Guid.NewGuid(); var up = Guid.NewGuid(); var down = Guid.NewGuid();
        var replacementRoot = Guid.NewGuid(); var parameter = Guid.NewGuid(); var disabled = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Stepper", "", root,
            [new(parameter, "Opacity", ComponentParameterType.Number, new ComponentNumber(1))], [],
            [new(disabled, "Disabled", ComponentVariantKind.Disabled, null,
                new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentNumber(0.5) })])
            { Bindings = [new(parameter, up, "opacity"), new(parameter, down, "opacity")] };
        var replacement = new ComponentDefinition(Guid.NewGuid(), "Round", "", replacementRoot, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [field, up, down]), new(field, "TextInput", []),
            new(up, "Ellipse", []), new(down, "Ellipse", []), new(replacementRoot, "Ellipse", [])];
        var document = new DocumentStructure(Guid.NewGuid(), [], [], nodes);
        var model = new ComponentModel(document, [definition, replacement], [], [], []);
        var full = new ControlTemplateSource(new(definition.Id, new Dictionary<Guid, string>(), [new(ControlVisualState.Disabled, disabled)]),
            new Dictionary<Guid, string> { [field] = "ValueEditor", [up] = "Increment", [down] = "Decrement" });
        var part = new ControlTemplateSource(new(replacement.Id, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, string> { [replacementRoot] = "Decrement" });
        var context = NumericInputTemplateContext.Create(10, 0, 10, 1, "", true, false);
        var states = new Dictionary<string, ControlVisualState> { ["Increment"] = ControlVisualState.Disabled };
        var resolved = ControlTemplateCompositionResolver.Resolve(model, ControlTemplateContracts.NumericInput,
            new(full, new Dictionary<string, ControlTemplateSource>()), context, ControlVisualState.Default, states, new VisualNodeProfile());
        Assert.Equal(new NodeNumberValue(0.5), resolved.Full.Nodes.Single(n => n.Id == up).Properties["opacity"]);
        Assert.Equal(new NodeNumberValue(1), resolved.Full.Nodes.Single(n => n.Id == down).Properties["opacity"]);
        var replaced = ControlTemplateCompositionResolver.Resolve(model, ControlTemplateContracts.NumericInput,
            new(full, new Dictionary<string, ControlTemplateSource> { ["Decrement"] = part }), context,
            ControlVisualState.Default, states, new VisualNodeProfile());
        var decrement = replaced.Parts.Single(p => p.Role == "Decrement");
        Assert.Equal(down, decrement.PlacementNodeId);
        Assert.Equal(replacementRoot, decrement.RoleNodeId);
        Assert.Equal(replacement.Id, decrement.Replacement!.DefinitionId);
        Assert.Empty(nodes.Single(n => n.Id == up).Properties);
        Assert.Empty(model.Instances);
    }
}
