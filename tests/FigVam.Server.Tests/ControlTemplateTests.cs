using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class ControlTemplateTests
{
    [Fact]
    public void SelectedFallbackDoesNotLoseSelectionOnHoverOrFocus()
    {
        var normal = Guid.NewGuid(); var hover = Guid.NewGuid(); var selected = Guid.NewGuid();
        var combined = Guid.NewGuid(); var disabled = Guid.NewGuid();
        var assignment = new ControlTemplateAssignment(Guid.NewGuid(), new Dictionary<Guid, string>(),
            [new(ControlVisualState.Default, normal), new(ControlVisualState.Hover, hover),
             new(ControlVisualState.Selected, selected), new(ControlVisualState.Selected | ControlVisualState.Hover, combined),
             new(ControlVisualState.Disabled, disabled)]);
        Assert.Equal(combined, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Selected | ControlVisualState.Hover));
        Assert.Equal(selected, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Selected | ControlVisualState.Focused));
        Assert.Equal(disabled, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Disabled | ControlVisualState.Hover));
        Assert.Equal(hover, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Hover));
        Assert.Equal(normal, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Pressed));
    }

    [Fact]
    public void NewFunctionalFlagsSurviveTransientStatesAndDisabledFiltering()
    {
        var normal = Guid.NewGuid(); var hover = Guid.NewGuid(); var mixed = Guid.NewGuid();
        var hasValue = Guid.NewGuid(); var disabled = Guid.NewGuid(); var disabledValue = Guid.NewGuid();
        var invalid = Guid.NewGuid(); var invalidValue = Guid.NewGuid();
        var assignment = new ControlTemplateAssignment(Guid.NewGuid(), new Dictionary<Guid, string>(),
            [new(ControlVisualState.Default, normal), new(ControlVisualState.Hover, hover),
             new(ControlVisualState.Indeterminate, mixed), new(ControlVisualState.HasValue, hasValue),
             new(ControlVisualState.Disabled, disabled), new(ControlVisualState.Disabled | ControlVisualState.HasValue, disabledValue),
             new(ControlVisualState.Invalid, invalid), new(ControlVisualState.Invalid | ControlVisualState.HasValue, invalidValue)]);
        Assert.Equal(mixed, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Indeterminate | ControlVisualState.Hover));
        Assert.Equal(hasValue, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.HasValue | ControlVisualState.Focused));
        Assert.Equal(disabledValue, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.HasValue | ControlVisualState.Disabled | ControlVisualState.Hover));
        Assert.Equal(invalidValue, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.HasValue | ControlVisualState.Invalid | ControlVisualState.Focused));
        Assert.False(new ControlPartStateOverride(Guid.NewGuid(), State: "HasValue").TryFlags(out _));
        Assert.False(new ControlPartStateOverride(Guid.NewGuid(), State: "Indeterminate").TryFlags(out _));
    }

    [Fact]
    public void ResolvesOrdinaryComponentBindingsWithoutMutatingSource()
    {
        var root = Guid.NewGuid(); var parameter = Guid.NewGuid(); var variant = Guid.NewGuid();
        var text = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Header", "", root,
            [new(parameter, "Title", ComponentParameterType.Text, new ComponentText("Base"))], [],
            [new(variant, "Selected", ComponentVariantKind.Selected, null,
                new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentText("Variant") })])
            { Bindings = [new(parameter, text, "text")] };
        var source = new NodeStructure(text, "Text", []);
        var document = new DocumentStructure(Guid.NewGuid(), [], [],
            [source, new(Guid.NewGuid(), "Text", []), new(root, "Frame", [text])]);
        var model = new ComponentModel(document, [definition], [], [], []);
        var assignment = new ControlTemplateAssignment(definition.Id,
            new Dictionary<Guid, string> { [parameter] = "Title" }, [new(ControlVisualState.Selected, variant)]);
        var userValues = new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentText("User") };
        var context = new Dictionary<string, ComponentValue> { ["Title"] = new ComponentText("First") };
        var resolved = ControlTemplateResolver.Resolve(model, assignment, context, userValues, ControlVisualState.Selected, new VisualNodeProfile());
        Assert.Equal(variant, resolved.VariantId);
        Assert.Equal(new[] { text, root }, resolved.Nodes.Select(node => node.Id));
        Assert.Equal(new NodeStringValue("First"), resolved.Nodes[0].Properties["text"]);
        context["Title"] = new ComponentText("Second");
        var second = ControlTemplateResolver.Resolve(model, assignment, context, userValues, ControlVisualState.Default, new VisualNodeProfile());
        Assert.Equal(new[] { text, root }, second.Nodes.Select(node => node.Id));
        Assert.Equal(new NodeStringValue("Second"), second.Nodes[0].Properties["text"]);
        Assert.Empty(source.Properties);
        Assert.Empty(model.Instances);
        context["Title"] = new ComponentBool(true);
        Assert.Throws<InvalidOperationException>(() => ControlTemplateResolver.Resolve(model, assignment, context, userValues,
            ControlVisualState.Default, new VisualNodeProfile()));
    }

    [Fact]
    public void RejectsUnknownAndDuplicateStateMappings()
    {
        var assignment = new ControlTemplateAssignment(Guid.NewGuid(), new Dictionary<Guid, string>(),
            [new(ControlVisualState.Hover, Guid.NewGuid()), new(ControlVisualState.Hover, Guid.NewGuid())]);
        Assert.Throws<InvalidOperationException>(() => ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Hover));
    }
}
