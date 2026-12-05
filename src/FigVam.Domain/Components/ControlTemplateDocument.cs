using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

// Role metadata belongs to the ordinary definition and is shared by every use.
public sealed record ControlTemplateMetadata(string ControlKind, IReadOnlyDictionary<Guid, string> Roles);
public sealed record ControlTemplateUse(ControlTemplateAssignment Assignment,
    IReadOnlyDictionary<Guid, ComponentValue> ParameterOverrides);
public sealed record ControlTemplateConfiguration(ControlTemplateUse Full,
    IReadOnlyDictionary<string, ControlTemplateUse> PartTemplates);

public static class ControlTemplateDocument
{
    public static IEnumerable<Guid> Dependencies(ControlTemplateConfiguration? configuration)
    {
        if (configuration?.Full?.Assignment is { } full) yield return full.DefinitionId;
        if (configuration?.PartTemplates is { } parts)
            foreach (var part in parts.Values)
                if (part?.Assignment is { } assignment) yield return assignment.DefinitionId;
    }

    public static ControlTemplateComposition Composition(ComponentModel model, ControlTemplateConfiguration configuration, string kind)
    {
        if (configuration.Full is null || configuration.PartTemplates is null)
            throw new InvalidOperationException("Full and part template assignments are required.");
        ControlTemplateSource Source(ControlTemplateUse use)
        {
            if (use?.Assignment is null || use.ParameterOverrides is null)
                throw new InvalidOperationException("Template assignment and parameter overrides are required.");
            var definition = model.Definitions.SingleOrDefault(d => d.Id == use.Assignment.DefinitionId);
            if (definition?.ControlTemplate is not { } metadata || metadata.ControlKind != kind || metadata.Roles is null)
                throw new InvalidOperationException("Component must declare roles for this control type.");
            return new(use.Assignment, metadata.Roles, use.ParameterOverrides);
        }
        return new(Source(configuration.Full), configuration.PartTemplates.ToDictionary(p => p.Key, p => Source(p.Value), StringComparer.Ordinal));
    }

    public static IReadOnlyDictionary<string, ComponentValue> NumericContext(NodeStructure node, INodeProfile profile)
    {
        NodePropertyValue? Value(string name) => node.Properties.GetValueOrDefault(name) ?? profile.GetProperty(node.Kind, name)?.DefaultValue;
        double Number(string name) => (Value(name) as NodeNumberValue)?.Value
            ?? throw new InvalidOperationException($"NumericInput requires a numeric '{name}'.");
        return NumericInputTemplateContext.Create(Number("value"), Number("minimum"), Number("maximum"), Number("step"),
            (Value("placeholder") as NodeStringValue)?.Value ?? "", Value("enabled") is not NodeBooleanValue { Value: false },
            Value("invalid") is NodeBooleanValue { Value: true });
    }

    public static IReadOnlyDictionary<string, ComponentValue> Context(NodeStructure node, INodeProfile profile)
    {
        if (node.Kind == "NumericInput") return NumericContext(node, profile);
        if (node.Kind != "Button") throw new InvalidOperationException("Unsupported full control template kind.");
        NodePropertyValue? Value(string name) => node.Properties.GetValueOrDefault(name) ?? profile.GetProperty(node.Kind, name)?.DefaultValue;
        return new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
        {
            ["Text"] = new ComponentText((Value("text") as NodeStringValue)?.Value ?? ""),
            ["Enabled"] = new ComponentBool(Value("enabled") is not NodeBooleanValue { Value: false })
        };
    }

    // Ordinary ComponentSlot continues to append content. Control slots are
    // resolved by semantic name and replace the fallback children.
    public static ComponentSlot? ContentSlot(ComponentDefinition definition, string name) =>
        definition.Slots.SingleOrDefault(slot => slot.Name == name);

    public static void ValidateContent(ControlTemplateContract contract, ComponentDefinition definition, NodeStructure owner)
    {
        if (contract.ControlKind != "Button") return;
        if (definition.Slots.Count > 1 || definition.Slots.Any(slot => slot.Name != "Content"))
            throw new InvalidOperationException("Button templates accept at most one semantic slot named Content.");
        if (owner.ChildIds.Count > 0 && ContentSlot(definition, "Content") is null)
            throw new InvalidOperationException("Button has individual content but the assigned template does not declare Content.");
    }

    internal static IReadOnlyList<ComponentDiagnostic> Validate(ComponentModel model, INodeProfile profile, ComponentNodeIndex sourceNodes)
    {
        var errors = new List<ComponentDiagnostic>();
        foreach (var definition in model.Definitions.Where(d => d.ControlTemplate is not null))
        {
            var metadata = definition.ControlTemplate!;
            var contract = ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == metadata.ControlKind);
            if (contract is null || metadata.Roles is null)
            {
                errors.Add(new("INVALID_CONTROL_TEMPLATE", definition.Id, null, "Unknown control kind or missing role map."));
                continue;
            }
            if (contract.ControlKind == "Button" &&
                (definition.Slots.Count > 1 || definition.Slots.Any(slot => slot.Name != "Content")))
                errors.Add(new("INVALID_CONTROL_TEMPLATE", definition.Id, null,
                    "Button templates accept at most one semantic slot named Content."));
            // Unassigned definitions can be incomplete while being authored.
            // Unknown roles, incompatible nodes, nested roles and duplicates are not accepted.
            var diagnostics = ControlTemplateContracts.ValidateRoles(contract, definition, sourceNodes.ById, metadata.Roles);
            errors.AddRange(diagnostics.Where(e => e.Code != "INVALID_CONTROL_PART_COUNT"));
            foreach (var part in contract.Parts)
                if (metadata.Roles.Values.Count(role => role == part.Name) > part.MaximumCount)
                    errors.Add(new("INVALID_CONTROL_PART_COUNT", definition.Id, null, $"Role '{part.Name}' is duplicated."));
        }
        foreach (var node in model.Structure.Nodes.Where(n => n.ControlTemplate is not null))
        {
            var contract = ControlTemplateContracts.FullControls.FirstOrDefault(c => c.ControlKind == node.Kind);
            if (contract is null)
            {
                errors.Add(new("INVALID_CONTROL_TEMPLATE", node.Id, null, "This control kind does not support full control templates.", "controlTemplate"));
                continue;
            }
            try
            {
                var configuration = node.ControlTemplate!;
                var composition = Composition(model, configuration, node.Kind);
                var context = Context(node, profile);
                var definition = model.Definitions.Single(d => d.Id == composition.Full.Assignment.DefinitionId);
                ValidateContent(contract, definition, node);
                if (node.Kind == "Button" && composition.PartTemplates.Count != 0)
                    throw new InvalidOperationException("Button uses one full ClickSurface template; separate part replacement is not supported.");
                ControlTemplateCompositionResolver.Resolve(model, contract, composition, context,
                    ControlVisualState.Default, new Dictionary<string, ControlVisualState>(), profile, sourceNodes);
                // Check explicitly authored variant combinations without a Cartesian product of part states.
                foreach (var variant in composition.Full.Assignment.StateVariants)
                    ControlTemplateCompositionResolver.Resolve(model, contract, composition, context,
                        variant.State, new Dictionary<string, ControlVisualState>(), profile, sourceNodes);
                foreach (var (role, part) in composition.PartTemplates)
                    foreach (var variant in part.Assignment.StateVariants)
                        ControlTemplateCompositionResolver.Resolve(model, contract, composition, context,
                            ControlVisualState.Default, new Dictionary<string, ControlVisualState> { [role] = variant.State }, profile, sourceNodes);
            }
            catch (InvalidOperationException e)
            {
                errors.Add(new("INVALID_CONTROL_TEMPLATE", node.Id, null, e.Message, "controlTemplate"));
            }
        }
        return errors;
    }
}
