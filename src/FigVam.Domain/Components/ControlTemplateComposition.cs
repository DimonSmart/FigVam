using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public sealed record ControlTemplateSource(ControlTemplateAssignment Assignment, IReadOnlyDictionary<Guid, string> Roles,
    IReadOnlyDictionary<Guid, ComponentValue>? ParameterOverrides = null);
public sealed record ControlTemplateComposition(ControlTemplateSource Full,
    IReadOnlyDictionary<string, ControlTemplateSource> PartTemplates);

// The placement node belongs to the full definition. A replacement has its own
// source IDs; the projection consumer derives occurrence identities from the owner.
public sealed record ResolvedControlPart(string Role, Guid PlacementNodeId, Guid RoleNodeId,
    ControlVisualState State, ResolvedControlTemplate? Replacement);
public sealed record ResolvedControlComposition(ResolvedControlTemplate Full,
    IReadOnlyList<ResolvedControlPart> Parts);

public static class ControlTemplateCompositionResolver
{
    public static ResolvedControlComposition Resolve(ComponentModel model, ControlTemplateContract contract,
        ControlTemplateComposition composition, IReadOnlyDictionary<string, ComponentValue> context,
        ControlVisualState controlState, IReadOnlyDictionary<string, ControlVisualState> partStates,
        INodeProfile profile)
        => Resolve(model, contract, composition, context, controlState, partStates, profile,
            new ComponentNodeIndex(model.Structure.Nodes));

    internal static ResolvedControlComposition Resolve(ComponentModel model, ControlTemplateContract contract,
        ControlTemplateComposition composition, IReadOnlyDictionary<string, ComponentValue> context,
        ControlVisualState controlState, IReadOnlyDictionary<string, ControlVisualState> partStates,
        INodeProfile profile, ComponentNodeIndex sourceNodes)
    {
        if ((controlState & ~contract.States) != 0 ||
            partStates.Any(p => !contract.Parts.Any(role => role.Name == p.Key) || (p.Value & ~contract.States) != 0))
            throw new InvalidOperationException("Unsupported control or part state.");

        var full = composition.Full;
        var definition = Validate(full, null);
        var resolved = Resolve(full, controlState);
        RequireValid(ControlTemplateContracts.ValidateRoles(contract, definition, resolved.Nodes, full.Roles));
        var effectiveNodes = resolved.Nodes.ToDictionary(n => n.Id);
        var parts = new List<ResolvedControlPart>();
        var byState = new Dictionary<ControlVisualState, ResolvedControlTemplate> { [controlState] = resolved };

        foreach (var role in composition.PartTemplates.Keys)
            if (!full.Roles.Values.Contains(role))
                throw new InvalidOperationException($"Cannot replace absent role '{role}'.");

        foreach (var (nodeId, role) in full.Roles)
        {
            var state = partStates.GetValueOrDefault(role, controlState);
            if (composition.PartTemplates.TryGetValue(role, out var replacement))
            {
                var replacementDefinition = Validate(replacement, role);
                var part = Resolve(replacement, state);
                RequireValid(ControlTemplateContracts.ValidateRoles(contract, replacementDefinition, part.Nodes, replacement.Roles, role));
                parts.Add(new(role, nodeId, replacement.Roles.Single().Key, state, part));
                continue;
            }

            // Resolve once per distinct state, then copy only this role's subtree
            // into the effective full tree. Other parts keep their own variants.
            if (!byState.TryGetValue(state, out var variant))
                byState[state] = variant = Resolve(full, state);
            var variantNodes = variant.Nodes.ToDictionary(n => n.Id);
            var members = ComponentValidator.Descendants(variantNodes, nodeId);
            foreach (var id in members) effectiveNodes[id] = variantNodes[id];
            parts.Add(new(role, nodeId, nodeId, state, null));
        }
        var result = resolved with { Nodes = resolved.Nodes.Select(n => effectiveNodes[n.Id]).ToArray() };
        RequireValid(ControlTemplateContracts.ValidateRoles(contract, definition, result.Nodes, full.Roles));
        return new(result, parts);

        ComponentDefinition Validate(ControlTemplateSource source, string? role)
        {
            var target = model.Definitions.SingleOrDefault(d => d.Id == source.Assignment.DefinitionId)
                ?? throw new InvalidOperationException("Template component does not exist.");
            RequireValid(ControlTemplateContracts.ValidateAssignment(contract, target, source.Assignment));
            RequireValid(ControlTemplateContracts.ValidateRoles(contract, target, sourceNodes.ById, source.Roles, role));
            return target;
        }

        ResolvedControlTemplate Resolve(ControlTemplateSource source, ControlVisualState state) =>
            ControlTemplateResolver.Resolve(model, source.Assignment, context,
                source.ParameterOverrides ?? new Dictionary<Guid, ComponentValue>(), state, profile, sourceNodes);
    }

    private static void RequireValid(IReadOnlyList<ComponentDiagnostic> errors)
    {
        if (errors.Count != 0)
            throw new InvalidOperationException(string.Join("; ", errors.Select(e => e.Message)));
    }
}
