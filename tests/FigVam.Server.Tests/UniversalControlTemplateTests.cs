using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class UniversalControlTemplateTests
{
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
}
