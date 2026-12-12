using FigVam.Domain.Documents;
using System.Text.Json.Serialization;

namespace FigVam.Domain.Components;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ComponentContractEdit
{
    public required string Action { get; init; }
    public required Guid DefinitionId { get; init; }
    public Guid? TargetId { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public Guid? NodeId { get; init; }
    public string? Property { get; init; }
    public Guid? BaseVariantId { get; init; }
    public string[]? EnumValues { get; init; }
    public Guid[]? NodeIds { get; init; }
    public double? Width { get; init; }
    public double? Height { get; init; }
    public Guid? VariantId { get; init; }
    public ComponentValue? Value { get; init; }
}

public static class ComponentContractEditing
{
    // Authoring layout materializes effective values in a transient projection, never the saved source.
    public static IReadOnlyDictionary<Guid, Dictionary<string, NodePropertyValue>> EffectiveProperties(ComponentDefinition definition, Guid? variantId)
    {
        var effective = ComponentOperations.ResolveParameterSources(definition, variantId, new Dictionary<Guid, ComponentValue>());
        return definition.Bindings.GroupBy(b => b.NodeId).ToDictionary(g => g.Key,
            g => g.ToDictionary(b => b.Property, b => ComponentPropertyBindings.Convert(effective[b.ParameterId].Value)!, StringComparer.Ordinal));
    }

    public static (DocumentStructure? Document, StructureError? Error) Apply(DocumentStructure document, INodeProfile profile, ComponentContractEdit edit)
    {
        (DocumentStructure?, StructureError?) Reject(string message, string code = "INVALID_COMPONENT")
            => (null, new(code, edit.DefinitionId, edit.TargetId, message, edit.Property));
        var definition = document.ComponentDefinitions.FirstOrDefault(d => d.Id == edit.DefinitionId);
        if (definition is null) return Reject("Component definition does not exist.", "COMPONENT_NOT_FOUND");
        var parameter = definition.Parameters.FirstOrDefault(p => p.Id == edit.TargetId);
        var variant = definition.Variants.FirstOrDefault(v => v.Id == edit.TargetId);
        var slot = definition.Slots.FirstOrDefault(s => s.Id == edit.TargetId);
        var instances = document.ComponentInstances.Where(i => i.DefinitionId == definition.Id);
        var usedAsTemplate = document.Nodes.Any(n => ControlTemplateDocument.Dependencies(n.ControlTemplate)
            .Concat(TabControlDocument.TemplateDependencies(n.TabControl)).Contains(definition.Id));
        ComponentDefinition updated = definition;
        switch (edit.Action)
        {
            case "metadata" when edit.Name is not null && edit.Description is not null:
                updated = definition with { Name = edit.Name, Description = edit.Description };
                break;
            case "set-value" when parameter is not null && edit.Value is not null:
                if (edit.VariantId is null)
                    updated = definition with { Parameters = definition.Parameters.Select(p => p.Id == parameter.Id ? p with { DefaultValue = edit.Value } : p).ToArray() };
                else
                {
                    if (!definition.Variants.Any(v => v.Id == edit.VariantId)) return Reject("Variant does not exist.");
                    updated = definition with { Variants = definition.Variants.Select(v => v.Id == edit.VariantId ? v with { ParameterChanges = new Dictionary<Guid, ComponentValue>(v.ParameterChanges) { [parameter.Id] = edit.Value } } : v).ToArray() };
                }
                break;
            case "rename-parameter" when parameter is not null && edit.Name is not null:
                updated = definition with { Parameters = definition.Parameters.Select(p => p.Id == parameter.Id ? p with { Name = edit.Name } : p).ToArray() };
                break;
            case "set-enum-values" when parameter?.Type == ComponentParameterType.Enum && edit.EnumValues is not null:
                updated = definition with { Parameters = definition.Parameters.Select(p => p.Id == parameter.Id ? p with { EnumValues = edit.EnumValues } : p).ToArray() };
                break;
            case "set-binding" when parameter is not null && edit.NodeId is Guid target && !string.IsNullOrWhiteSpace(edit.Property):
                updated = definition with { Bindings = [.. definition.Bindings.Where(b => b.NodeId != target || b.Property != edit.Property), new(parameter.Id, target, edit.Property)] };
                break;
            case "remove-binding" when parameter is not null && edit.NodeId is Guid target && !string.IsNullOrWhiteSpace(edit.Property):
                var binding = definition.Bindings.FirstOrDefault(b => b.ParameterId == parameter.Id && b.NodeId == target && b.Property == edit.Property);
                if (binding is null) return Reject("Binding does not exist.");
                if (document.ComponentDefinitions.Any(d => d.Id != definition.Id && d.Bindings.Any(b => b.NodeId == target && b.Property == edit.Property)))
                    return Reject("Another component binds this property. Remove the dependency first.");
                if (ComponentPropertyBindings.Convert(parameter.DefaultValue) is not { } value)
                    return Reject("The Base parameter value cannot be materialized.");
                if (!document.Nodes.Any(n => n.Id == target)) return Reject("Binding target no longer exists.");
                document = DocumentStructureEditor.SetNodeProperty(document, target, edit.Property, value);
                updated = definition with { Bindings = definition.Bindings.Where(b => b != binding).ToArray() };
                break;
            case "delete-parameter" when parameter is not null:
                if (definition.Bindings.Any(b => b.ParameterId == parameter.Id) ||
                    definition.Variants.Any(v => v.ParameterChanges.ContainsKey(parameter.Id)) ||
                    instances.Any(i => i.ParameterOverrides.ContainsKey(parameter.Id)) || usedAsTemplate)
                    return Reject("Parameter has bindings, overrides or template usages. Remove dependencies first.");
                updated = definition with { Parameters = definition.Parameters.Where(p => p.Id != parameter.Id).ToArray() };
                break;
            case "edit-variant" when variant is not null && edit.Name is not null:
                updated = definition with { Variants = definition.Variants.Select(v => v.Id == variant.Id ? v with { Name = edit.Name, BaseVariantId = edit.BaseVariantId } : v).ToArray() };
                break;
            case "reset-variant" when variant is not null:
                updated = definition with { Variants = definition.Variants.Select(v => v.Id == variant.Id ? v with { ParameterChanges = new Dictionary<Guid, ComponentValue>() } : v).ToArray() };
                break;
            case "delete-variant" when variant is not null:
                if (definition.Variants.Any(v => v.BaseVariantId == variant.Id) || instances.Any(i => i.VariantId == variant.Id) || usedAsTemplate)
                    return Reject("Variant has dependent variants, instances or template usages.");
                updated = definition with { Variants = definition.Variants.Where(v => v.Id != variant.Id).ToArray() };
                break;
            case "edit-slot" when slot is not null && edit.Name is not null && edit.NodeId is Guid container:
                if (container != slot.ContainerNodeId && instances.Any(i => i.SlotContent.TryGetValue(slot.Id, out var content) && content.Count != 0))
                    return Reject("Slot contains instance content. Clear the assignments before changing its container.");
                updated = definition with { Slots = definition.Slots.Select(s => s.Id == slot.Id ? s with { Name = edit.Name, ContainerNodeId = container } : s).ToArray() };
                break;
            case "delete-slot" when slot is not null:
                if (instances.Any(i => i.SlotContent.ContainsKey(slot.Id)) || usedAsTemplate)
                    return Reject("Slot has instance content or template usages.");
                updated = definition with { Slots = definition.Slots.Where(s => s.Id != slot.Id).ToArray() };
                break;
            default:
                return Reject("Invalid component contract operation or missing target.");
        }

        var changed = document with { ComponentDefinitions = document.ComponentDefinitions.Select(d => d.Id == updated.Id ? updated : d).ToArray() };
        if (DocumentStructureValidator.Validate(changed, profile).FirstOrDefault() is { } error)
            return (null, error with { Code = "INVALID_COMPONENT" });
        return (changed, null);
    }
}
