using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class ComponentContractEditingTests
{
    [Fact]
    public void MetadataBindingsAndVariantsRetainIdentityAndRejectCycles()
    {
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var root = Guid.NewGuid(); var child = Guid.NewGuid(); var component = Guid.NewGuid();
        var parameter = Guid.NewGuid(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var nodes = new[] { new NodeStructure(root, "Frame", [child]), new NodeStructure(child, "Text", []) };
        var definition = new ComponentDefinition(component, "Original", "", root,
            [new(parameter, "Title", ComponentParameterType.Text, new ComponentText("Base"))], [],
            [new(first, "First", ComponentVariantKind.Custom, null, new Dictionary<Guid, ComponentValue>()),
             new(second, "Second", ComponentVariantKind.Custom, first, new Dictionary<Guid, ComponentValue>())])
            { Bindings = [new(parameter, child, "text")] };
        var document = new DocumentStructure(doc, [new PageStructure(page, [screen])], [new ScreenStructure(screen, [root], new(800, 600))], nodes)
            { ComponentDefinitions = [definition] };
        var profile = new VisualNodeProfile();
        DocumentStructure Apply(ComponentContractEdit edit)
        {
            var result = ComponentContractEditing.Apply(document, profile, edit);
            Assert.Null(result.Error);
            return result.Document!;
        }
        document = Apply(new() { Action = "metadata", DefinitionId = component, Name = "Group / Card", Description = "A card" });
        document = Apply(new() { Action = "rename-parameter", DefinitionId = component, TargetId = parameter, Name = "Label" });
        Assert.Equal(component, document.ComponentDefinitions.Single().Id);
        Assert.Equal(parameter, document.ComponentDefinitions.Single().Parameters.Single().Id);
        document = Apply(new() { Action = "set-value", DefinitionId = component, TargetId = parameter, VariantId = first, Value = new ComponentText("Inherited") });
        var edited = document.ComponentDefinitions.Single();
        Assert.Equal(new NodeStringValue("Base"), ComponentContractEditing.EffectiveProperties(edited, null)[child]["text"]);
        Assert.Equal(new NodeStringValue("Inherited"), ComponentContractEditing.EffectiveProperties(edited, second)[child]["text"]);
        Assert.Equal(new ComponentText("Base"), edited.Parameters.Single().DefaultValue);
        Assert.Empty(document.Nodes.Single(n => n.Id == child).Properties);
        var rejected = ComponentContractEditing.Apply(document, profile, new() { Action = "edit-variant", DefinitionId = component, TargetId = first, Name = "First", BaseVariantId = second });
        Assert.NotNull(rejected.Error);
        Assert.Null(rejected.Document);
        rejected = ComponentContractEditing.Apply(document, profile, new() { Action = "delete-parameter", DefinitionId = component, TargetId = parameter });
        Assert.NotNull(rejected.Error);
        Assert.Null(rejected.Document);
        document = Apply(new() { Action = "remove-binding", DefinitionId = component, TargetId = parameter, NodeId = child, Property = "text" });
        Assert.Empty(document.ComponentDefinitions.Single().Bindings);
        Assert.Equal(new NodeStringValue("Base"), document.Nodes.Single(n => n.Id == child).Properties["text"]);
        document = Apply(new() { Action = "reset-variant", DefinitionId = component, TargetId = first });
        document = Apply(new() { Action = "delete-parameter", DefinitionId = component, TargetId = parameter });
        Assert.Empty(document.ComponentDefinitions.Single().Parameters);
    }
}
