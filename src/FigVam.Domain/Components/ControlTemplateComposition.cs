using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public sealed record ControlTemplateSource(ControlTemplateAssignment Assignment, IReadOnlyDictionary<Guid, string> Roles,
    IReadOnlyDictionary<Guid, ComponentValue>? ParameterOverrides = null);
public sealed record ControlTemplateComposition(ControlTemplateSource Full,
    IReadOnlyDictionary<string, ControlTemplateSource> PartTemplates);

// The placement node belongs to the full definition. A replacement has its own
// source IDs; the projection consumer derives occurrence identities from the owner.
public sealed record ResolvedControlPart(string Role, Guid PlacementNodeId, Guid RoleNodeId,
    ControlVisualState State, ResolvedControlTemplate? Replacement)
{
    public bool UsesNativeState { get; init; } = true;
}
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
            partStates.Any(p => !contract.Parts.Any(role => role.Name == p.Key && role.IsFunctional) || (p.Value & ~contract.States) != 0))
            throw new InvalidOperationException("Unsupported control or part state.");

        var full = composition.Full;
        var definition = Validate(full, null);
        var resolved = Resolve(full, controlState);
        RequireValid(ControlTemplateContracts.ValidateRoles(contract, definition, resolved.Nodes, full.Roles));
        var effectiveNodes = resolved.Nodes.ToDictionary(n => n.Id);
        var parts = new List<ResolvedControlPart>();
        var byState = new Dictionary<ControlVisualState, ResolvedControlTemplate> { [controlState] = resolved };

        var membersByRole = full.Roles.Keys.ToDictionary(id => id,
            id => ComponentValidator.Descendants(effectiveNodes, id));
        bool Functional(string role) => contract.Parts.Single(p => p.Name == role).IsFunctional;
        foreach (var role in composition.PartTemplates.Keys)
        {
            var placement = full.Roles.SingleOrDefault(p => p.Value == role);
            if (placement.Key == Guid.Empty)
                throw new InvalidOperationException($"Cannot replace absent role '{role}'.");
            var descriptor = contract.Parts.Single(p => p.Name == role);
            var members = membersByRole[placement.Key];
            if (!descriptor.SupportsPartTemplate || full.Roles.Keys.Any(id => id != placement.Key && members.Contains(id)) ||
                definition.ControlTemplate?.GeometryBindings.Any(b => b.ReferenceNodeId != placement.Key && members.Contains(b.ReferenceNodeId) || b.TargetNodeId != placement.Key && members.Contains(b.TargetNodeId)) == true ||
                definition.ControlTemplate?.TextBindings.Any(b => members.Contains(b.TargetNodeId)) == true ||
                definition.Slots.Any(slot => contract.ContentSlots.Any(s => s.Name == slot.Name) && members.Contains(slot.ContainerNodeId)))
                throw new InvalidOperationException($"Role '{role}' cannot be replaced without losing nested roles or slots.");
        }

        foreach (var (nodeId, role) in full.Roles)
        {
            var state = controlState;
            if (Functional(role))
                state = partStates.GetValueOrDefault(role, controlState);
            else
            {
                var parent = full.Roles.FirstOrDefault(p => Functional(p.Value) && membersByRole[p.Key].Contains(nodeId));
                if (parent.Key != Guid.Empty) state = partStates.GetValueOrDefault(parent.Value, controlState);
            }
            if (composition.PartTemplates.TryGetValue(role, out var replacement))
            {
                var replacementDefinition = Validate(replacement, role);
                if (replacementDefinition.Slots.Any(slot => contract.ContentSlots.Any(s => s.Name == slot.Name)))
                    throw new InvalidOperationException($"Part template for '{role}' must not introduce slots.");
                var part = Resolve(replacement, state);
                RequireValid(ControlTemplateContracts.ValidateRoles(contract, replacementDefinition, part.Nodes, replacement.Roles, role));
                var roleNode = replacement.Roles.Single().Key;
                parts.Add(new(role, nodeId, roleNode, state, part)
                {
                    UsesNativeState = !ControlTemplateResolver.HasAuthoredStateAppearance(
                        replacementDefinition, replacement.Assignment, part, roleNode, state)
                });
                continue;
            }

            // Resolve once per distinct state, then copy only this role's subtree
            // into the effective full tree. Other parts keep their own variants.
            if (!byState.TryGetValue(state, out var variant))
                byState[state] = variant = Resolve(full, state);
            var variantNodes = variant.Nodes.ToDictionary(n => n.Id);
            var members = membersByRole[nodeId];
            var nestedRoles = full.Roles.Keys.Where(id => id != nodeId && members.Contains(id)).ToArray();
            foreach (var id in members)
                if (!nestedRoles.Any(nested => membersByRole[nested].Contains(id)))
                    effectiveNodes[id] = variantNodes[id];
            parts.Add(new(role, nodeId, nodeId, state, null)
            {
                UsesNativeState = !ControlTemplateResolver.HasAuthoredStateAppearance(
                    definition, full.Assignment, variant, nodeId, state)
            });
        }
        var result = resolved with { Nodes = resolved.Nodes.Select(n => effectiveNodes[n.Id]).ToArray() };
        RequireValid(ControlTemplateContracts.ValidateRoles(contract, definition, result.Nodes, full.Roles));
        RequireValid(NormalizedGeometry.Validate(contract, definition, result.Nodes.ToDictionary(n => n.Id)));
        if (definition.ControlTemplate?.OmitEmptyLabel == true && context.GetValueOrDefault("Text") is ComponentText { Value: "" } &&
            full.Roles.FirstOrDefault(p => p.Value == "Label").Key is var label && label != Guid.Empty)
        {
            var removed = ComponentValidator.Descendants(effectiveNodes, label);
            result = result with { Nodes = result.Nodes.Where(n => !removed.Contains(n.Id)).Select(n =>
                n with { ChildIds = n.ChildIds.Where(id => !removed.Contains(id)).ToArray() }).ToArray() };
            parts.RemoveAll(p => p.Role == "Label");
        }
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
