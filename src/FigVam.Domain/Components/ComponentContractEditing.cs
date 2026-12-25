using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using System.Text.Json.Serialization;

namespace FigVam.Domain.Components;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ComponentContractEdit
{
    public required string Action { get; init; }
    public required Guid DefinitionId { get; init; }
    public Guid? TargetId { get; init; }
    public PreviewEvent? InteractionEvent { get; init; }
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
    public BindingMatch? Match { get; init; }
    public ComponentReplacement? Replacement { get; init; }
    public string[]? UsageKeys { get; init; }
}

public static class ComponentContractEditing
{
    // Authoring layout materializes effective values in a transient projection, never the saved source.
    public static IReadOnlyDictionary<Guid, Dictionary<string, NodePropertyValue?>> EffectiveProperties(ComponentDefinition definition, Guid? variantId)
    {
        var effective = ComponentOperations.ResolveParameterSources(definition, variantId, new Dictionary<Guid, ComponentValue>());
        return definition.Bindings.GroupBy(b => b.NodeId).ToDictionary(g => g.Key,
            g => g.ToDictionary(b => b.Property, b => ComponentPropertyBindings.ResolveValue(b, effective[b.ParameterId].Value), StringComparer.Ordinal));
    }

    public static (DocumentStructure? Document, StructureError? Error) Apply(DocumentStructure document, INodeProfile profile, ComponentContractEdit edit)
    {
        (DocumentStructure?, StructureError?) Reject(string message, string code = "INVALID_COMPONENT")
            => (null, new(code, edit.DefinitionId, edit.TargetId, message, edit.Property));
        var definition = document.ComponentDefinitions.FirstOrDefault(d => d.Id == edit.DefinitionId);
        if (definition is null) return Reject("Component definition does not exist.", "COMPONENT_NOT_FOUND");
        if (edit.Action is "replace-usages" or "replace-and-delete" or "detach-and-delete" or "delete-definition" or "reset-template-usages" or "detach-usages")
            return ComponentLifecycle.Apply(document, profile, definition, edit);
        var parameter = definition.Parameters.FirstOrDefault(p => p.Id == edit.TargetId);
        var variant = definition.Variants.FirstOrDefault(v => v.Id == edit.TargetId);
        var slot = definition.Slots.FirstOrDefault(s => s.Id == edit.TargetId);
        var usages = new Lazy<ComponentUsageIndex>(() => ComponentUsageIndex.For(document));
        if (edit.Action is "set-instance-value" or "set-instance-variant" or "reset-instance-overrides" or "set-instance-slot")
        {
            var instance = document.ComponentInstances.FirstOrDefault(i => i.NodeId == edit.NodeId && i.DefinitionId == definition.Id);
            if (instance is null) return Reject("Instance no longer refers to this component.", "NOT_COMPONENT_INSTANCE");
            var anchor = document.Nodes.Single(n => n.Id == instance.NodeId);
            var modified = instance;
            switch (edit.Action)
            {
                case "set-instance-value":
                    if (parameter is null) return Reject("Parameter does not exist.");
                    var values = instance.ParameterOverrides.ToDictionary(p => p.Key, p => p.Value);
                    if (edit.Value is null) values.Remove(parameter.Id); else values[parameter.Id] = edit.Value;
                    modified = instance with { ParameterOverrides = values };
                    break;
                case "set-instance-variant":
                    if (edit.VariantId is Guid id && !definition.Variants.Any(v => v.Id == id))
                        return Reject("Variant does not exist.");
                    modified = instance with { VariantId = edit.VariantId };
                    break;
                case "reset-instance-overrides":
                    modified = instance with { ParameterOverrides = new Dictionary<Guid, ComponentValue>() };
                    break;
                case "set-instance-slot":
                    if (slot is null || edit.NodeIds is not { } ids || ids.Distinct().Count() != ids.Length ||
                        ids.Any(id => !anchor.ChildIds.Contains(id)))
                        return Reject("Slot content must be distinct direct children of the instance.");
                    var assigned = ids.ToHashSet();
                    var slots = instance.SlotContent.Where(p => p.Key != slot.Id)
                        .Select(p => (p.Key, Content: (IReadOnlyList<Guid>)p.Value.Where(id => !assigned.Contains(id)).ToArray()))
                        .Where(p => p.Content.Count != 0).ToDictionary(p => p.Key, p => p.Content);
                    if (ids.Length != 0) slots[slot.Id] = ids;
                    modified = instance with { SlotContent = slots };
                    break;
            }
            var next = document with { ComponentInstances = document.ComponentInstances.Select(i => i.NodeId == instance.NodeId ? modified : i).ToArray() };
            if (DocumentStructureValidator.Validate(next, profile).FirstOrDefault() is { } failure)
                return (null, failure with { Code = "INVALID_COMPONENT" });
            return (next, null);
        }
        ComponentDefinition updated = definition;
        switch (edit.Action)
        {
            case "set-interaction-point" when edit.TargetId is Guid pointId && edit.NodeId is Guid pointNode && edit.Name is not null && edit.InteractionEvent is PreviewEvent pointEvent:
                var points = definition.InteractionPoints ?? [];
                var point = new ComponentInteractionPoint(pointId, edit.Name, pointNode, pointEvent, edit.Description);
                updated = definition with { InteractionPoints = points.Any(p => p.Id == pointId)
                    ? points.Select(p => p.Id == pointId ? point : p).ToArray() : [.. points, point] };
                break;
            case "delete-interaction-point" when edit.TargetId is Guid deletedPoint && definition.InteractionPoints?.Any(p => p.Id == deletedPoint) == true:
                if (document.Scenarios.Any(s => s.InteractionPointId == deletedPoint))
                    return Reject("Interaction point has assigned reactions. Remove them first.");
                updated = definition with { InteractionPoints = definition.InteractionPoints.Where(p => p.Id != deletedPoint).ToArray() };
                break;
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
                updated = definition with { Bindings = [.. definition.Bindings.Where(b => b.NodeId != target || b.Property != edit.Property), new ComponentParameterBinding(parameter.Id, target, edit.Property) { Match = edit.Match }] };
                break;
            case "remove-binding" when parameter is not null && edit.NodeId is Guid target && !string.IsNullOrWhiteSpace(edit.Property):
                var binding = definition.Bindings.FirstOrDefault(b => b.ParameterId == parameter.Id && b.NodeId == target && b.Property == edit.Property);
                if (binding is null) return Reject("Binding does not exist.");
                if (document.ComponentDefinitions.Any(d => d.Id != definition.Id && d.Bindings.Any(b => b.NodeId == target && b.Property == edit.Property)))
                    return Reject("Another component binds this property. Remove the dependency first.");
                var value = ComponentPropertyBindings.ResolveValue(binding, parameter.DefaultValue);
                if (value is null && binding.Match is null) return Reject("The Base parameter value cannot be materialized.");
                if (!document.Nodes.Any(n => n.Id == target)) return Reject("Binding target no longer exists.");
                document = document with { Nodes = document.Nodes.Select(n => n.Id == target ? n with { Properties = BindingMatch.Apply(n.Properties, edit.Property, value) } : n).ToArray() };
                updated = definition with { Bindings = definition.Bindings.Where(b => b != binding).ToArray() };
                break;
            case "delete-parameter" when parameter is not null:
                if (definition.Bindings.Any(b => b.ParameterId == parameter.Id) ||
                    definition.Variants.Any(v => v.ParameterChanges.ContainsKey(parameter.Id)) ||
                    usages.Value.UsesParameter(definition.Id, parameter.Id))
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
                if (definition.Variants.Any(v => v.BaseVariantId == variant.Id) || usages.Value.UsesVariant(definition.Id, variant.Id))
                    return Reject("Variant has dependent variants, instances or template usages.");
                updated = definition with { Variants = definition.Variants.Where(v => v.Id != variant.Id).ToArray() };
                break;
            case "edit-slot" when slot is not null && edit.Name is not null && edit.NodeId is Guid container:
                if (container != slot.ContainerNodeId && usages.Value.Dependencies(definition.Id, "slot", slot.Id).Count != 0)
                    return Reject("Slot has assigned content or a template dependency. Clear assignments before changing its container.");
                updated = definition with { Slots = definition.Slots.Select(s => s.Id == slot.Id ? s with { Name = edit.Name, ContainerNodeId = container } : s).ToArray() };
                break;
            case "delete-slot" when slot is not null:
                if (usages.Value.Dependencies(definition.Id, "slot", slot.Id).Count != 0)
                    return Reject("Slot has assigned content or is required by a control template. Clear dependencies first.");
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
