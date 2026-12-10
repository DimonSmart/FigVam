using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

// Role metadata belongs to the ordinary definition and is shared by every use.
public sealed record ControlTemplateMetadata(string ControlKind, IReadOnlyDictionary<Guid, string> Roles)
{
    public IReadOnlyList<NormalizedGeometryBinding> GeometryBindings { get; init; } = [];
    public IReadOnlyList<RangeTextBinding> TextBindings { get; init; } = [];
    public bool OmitEmptyLabel { get; init; }
}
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
        if (ControlTemplateContracts.IsToggle(node.Kind))
            return TogglePartOccurrence.Create(node, profile, null).Context();
        if (node.Kind == "TextInput") return TextInputPartOccurrence.Create(node, profile, null).Context();
        if (ControlTemplateContracts.IsRange(node.Kind)) return RangePartOccurrence.Create(node, profile, null).Context();
        if (ControlTemplateContracts.IsDisclosure(node.Kind)) return DisclosureControlPartOccurrence.Create(node, profile, null).Context();
        if (node.Kind != "Button") throw new InvalidOperationException("Unsupported full control template kind.");
        NodePropertyValue? Value(string name) => node.Properties.GetValueOrDefault(name) ?? profile.GetProperty(node.Kind, name)?.DefaultValue;
        return new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
        {
            ["Text"] = new ComponentText((Value("text") as NodeStringValue)?.Value ?? ""),
            ["Enabled"] = new ComponentBool(Value("enabled") is not NodeBooleanValue { Value: false })
        };
    }

    // Ordinary ComponentSlot continues to append content. Control slots replace
    // fallback children and match by semantic name, not component-local IDs.
    public static void ValidateSlots(ControlTemplateContract contract, ComponentDefinition definition,
        IReadOnlyDictionary<Guid, NodeStructure>? nodes = null)
    {
        // Legacy contracts with no semantic content slots retain their behavior.
        if (contract.ContentSlots.Count == 0) return;
        foreach (var slot in definition.Slots)
            if (!contract.ContentSlots.Any(s => s.Name == slot.Name))
                throw new InvalidOperationException($"Unknown semantic content slot '{slot.Name}'.");
        if (nodes is not null && definition.Slots.Count > 1)
            foreach (var slot in definition.Slots)
                if (ComponentValidator.Descendants(nodes, slot.ContainerNodeId).Any(id =>
                    definition.Slots.Any(other => other.Id != slot.Id && other.ContainerNodeId == id)))
                    throw new InvalidOperationException("Semantic content slot containers cannot contain another slot.");
        if (contract.ControlKind == "TextInput" && nodes is not null && definition.ControlTemplate is { } metadata)
            foreach (var slot in definition.Slots)
            {
                var subtree = ComponentValidator.Descendants(nodes, slot.ContainerNodeId);
                if (metadata.Roles.Any(p => subtree.Contains(p.Key) && contract.Parts.Any(r => r.Name == p.Value && r.IsFunctional)))
                    throw new InvalidOperationException("TextInput content slots must not contain a functional role.");
            }
        foreach (var slot in contract.ContentSlots)
        {
            var count = definition.Slots.Count(s => s.Name == slot.Name);
            if (count < slot.MinimumCount || count > slot.MaximumCount)
                throw new InvalidOperationException($"Semantic slot '{slot.Name}' requires {slot.MinimumCount} to {slot.MaximumCount} containers.");
        }
    }

    public static IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> ResolveContent(ControlTemplateContract contract,
        ComponentDefinition definition, NodeStructure owner, Func<Guid, NodeStructure> lookup,
        Action<string>? missingSlot = null)
    {
        if (contract.ContentSlots.Count == 0) return new Dictionary<Guid, IReadOnlyList<Guid>>();
        ValidateSlots(contract, definition);
        var supplied = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        foreach (var child in owner.ChildIds)
        {
            // The slot name belongs to the structural child, so it survives
            // copying, moving, undo, persistence and template reassignment.
            var name = (lookup(child).Properties.GetValueOrDefault("controlSlot") as NodeStringValue)?.Value;
            if (string.IsNullOrEmpty(name) && contract.ContentSlots.Any(s => s.Name == "Content")) name = "Content";
            if (!contract.ContentSlots.Any(s => s.Name == name))
                throw new InvalidOperationException($"'{name}' is not a content slot of {contract.ControlKind}.");
            if (!supplied.TryGetValue(name!, out var children)) supplied[name!] = children = [];
            children.Add(child);
        }
        var result = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var (name, children) in supplied)
        {
            var slot = definition.Slots.SingleOrDefault(s => s.Name == name);
            if (slot is null)
            {
                if (contract.ControlKind != "TextInput")
                    throw new InvalidOperationException($"{contract.ControlKind} has individual content but the assigned template does not declare '{name}'.");
                missingSlot?.Invoke(name);
                continue;
            }
            result.Add(slot.ContainerNodeId, children);
        }
        return result;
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
            try { ValidateSlots(contract, definition, sourceNodes.ById); }
            catch (InvalidOperationException e)
            { errors.Add(new("INVALID_CONTROL_TEMPLATE", definition.Id, null, e.Message)); }
            errors.AddRange(NormalizedGeometry.Validate(contract, definition, sourceNodes.ById));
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
                _ = ResolveContent(contract, definition, node, child => sourceNodes.ById[child]);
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
                            contract.Parts.Single(p => p.Name == role).IsFunctional ? ControlVisualState.Default : variant.State,
                            contract.Parts.Single(p => p.Name == role).IsFunctional
                                ? new Dictionary<string, ControlVisualState> { [role] = variant.State }
                                : new Dictionary<string, ControlVisualState>(), profile, sourceNodes);
            }
            catch (InvalidOperationException e)
            {
                errors.Add(new("INVALID_CONTROL_TEMPLATE", node.Id, null, e.Message, "controlTemplate"));
            }
        }
        return errors;
    }
}
