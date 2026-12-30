using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Components;

[Flags]
public enum ControlVisualState
{
    Default = 0, Hover = 1, Pressed = 2, Focused = 4, Selected = 8, Disabled = 16, Invalid = 32, Indeterminate = 64, HasValue = 128, Expanded = 256, Active = 512, Today = 1024, AdjacentMonth = 2048
}

public sealed record ControlTemplateVariant(ControlVisualState State, Guid VariantId);

// The parameter key is a stable component parameter ID; the value is a
// named, typed field from the owning control's context.
public sealed record ControlTemplateAssignment(Guid DefinitionId,
    IReadOnlyDictionary<Guid, string> ContextBindings,
    IReadOnlyList<ControlTemplateVariant> StateVariants);

public sealed record ResolvedControlTemplate(Guid DefinitionId, Guid? VariantId,
    IReadOnlyDictionary<Guid, ComponentValue> Parameters, IReadOnlyList<NodeStructure> Nodes)
{
    public IReadOnlyDictionary<Guid, EffectiveComponentParameter> ParameterSources { get; init; } =
        new Dictionary<Guid, EffectiveComponentParameter>();
}

public static class ControlTemplateResolver
{
    private const ControlVisualState AllStates = ControlVisualState.Hover | ControlVisualState.Pressed |
        ControlVisualState.Focused | ControlVisualState.Selected | ControlVisualState.Disabled | ControlVisualState.Invalid |
        ControlVisualState.Indeterminate | ControlVisualState.HasValue | ControlVisualState.Expanded | ControlVisualState.Active |
        ControlVisualState.Today | ControlVisualState.AdjacentMonth;

    public static Guid? SelectVariant(ControlTemplateAssignment assignment, ControlVisualState state)
    {
        if ((state & ~AllStates) != 0 ||
            assignment.StateVariants.Any(v => (v.State & ~AllStates) != 0) ||
            assignment.StateVariants.Select(v => v.State).Distinct().Count() != assignment.StateVariants.Count)
            throw new InvalidOperationException("Template visual state mappings must be known and unique.");

        // Disabled ignores transient pointer/focus states. Selection must not
        // disappear on hover/focus merely because a combined variant is absent.
        if (state.HasFlag(ControlVisualState.Disabled))
            state &= ControlVisualState.Disabled | ControlVisualState.Selected | ControlVisualState.Invalid |
                ControlVisualState.Indeterminate | ControlVisualState.HasValue;
        var candidates = assignment.StateVariants.Where(v => (v.State & state) == v.State);
        if (state.HasFlag(ControlVisualState.Disabled) && candidates.Any(v => v.State.HasFlag(ControlVisualState.Disabled)))
            candidates = candidates.Where(v => v.State.HasFlag(ControlVisualState.Disabled));
        else if (state.HasFlag(ControlVisualState.Invalid) && candidates.Any(v => v.State.HasFlag(ControlVisualState.Invalid)))
            candidates = candidates.Where(v => v.State.HasFlag(ControlVisualState.Invalid));
        else if (state.HasFlag(ControlVisualState.Indeterminate))
            candidates = candidates.Where(v => v.State.HasFlag(ControlVisualState.Indeterminate) || v.State == ControlVisualState.Default);
        else if (state.HasFlag(ControlVisualState.HasValue) && candidates.Any(v => v.State.HasFlag(ControlVisualState.HasValue)))
            candidates = candidates.Where(v => v.State.HasFlag(ControlVisualState.HasValue));
        else if (state.HasFlag(ControlVisualState.Selected))
            candidates = candidates.Where(v => v.State.HasFlag(ControlVisualState.Selected) || v.State == ControlVisualState.Default);
        return candidates.OrderByDescending(v => System.Numerics.BitOperations.PopCount((uint)v.State))
            .ThenByDescending(v => (int)v.State).FirstOrDefault()?.VariantId;
    }

    // A standard/default variant still uses the portable native state chrome.
    // Once a state variant explicitly owns appearance, the renderer must not
    // paint an additional native state over those resolved properties.
    internal static bool HasAuthoredStateAppearance(ComponentDefinition definition,
        ControlTemplateAssignment assignment, ResolvedControlTemplate resolved, Guid nodeId, ControlVisualState state)
    {
        if (resolved.VariantId is not Guid variantId ||
            !assignment.StateVariants.Any(v => v.VariantId == variantId &&
                v.State != ControlVisualState.Default && (state & v.State) == v.State))
            return false;
        return definition.Bindings.Any(binding => binding.NodeId == nodeId &&
            VisualNodeProfile.IsStateAppearanceProperty(binding.Property) &&
            resolved.ParameterSources.GetValueOrDefault(binding.ParameterId)?.Source == "variant");
    }

    // Resolves ordinary component nodes, not persistent copies or new instances.
    // Occurrence identity and expansion of nested components belong to the
    // consumer's transient tree projection.
    public static ResolvedControlTemplate Resolve(ComponentModel model, ControlTemplateAssignment assignment,
        IReadOnlyDictionary<string, ComponentValue> context,
        IReadOnlyDictionary<Guid, ComponentValue> userValues, ControlVisualState state, INodeProfile profile)
        => Resolve(model, assignment, context, userValues, state, profile, new ComponentNodeIndex(model.Structure.Nodes));

    internal static ResolvedControlTemplate Resolve(ComponentModel model, ControlTemplateAssignment assignment,
        IReadOnlyDictionary<string, ComponentValue> context,
        IReadOnlyDictionary<Guid, ComponentValue> userValues, ControlVisualState state, INodeProfile profile,
        ComponentNodeIndex sourceNodes)
    {
        var definition = model.Definitions.SingleOrDefault(d => d.Id == assignment.DefinitionId)
            ?? throw new InvalidOperationException("Template component does not exist.");
        if (assignment.StateVariants.Any(v => !definition.Variants.Any(variant => variant.Id == v.VariantId)))
            throw new InvalidOperationException("Template variant must belong to its component.");
        var variantId = SelectVariant(assignment, state);
        // Keep malformed variant chains from hanging resolution.
        var seen = new HashSet<Guid>();
        for (var current = variantId; current is Guid id;)
        {
            if (!seen.Add(id)) throw new InvalidOperationException("Template variant dependencies form a cycle.");
            current = (definition.Variants.SingleOrDefault(v => v.Id == id)
                ?? throw new InvalidOperationException("Template variant base does not exist.")).BaseVariantId;
        }

        var overrides = userValues.ToDictionary(p => p.Key, p => p.Value);
        foreach (var (parameterId, field) in assignment.ContextBindings)
        {
            if (string.IsNullOrEmpty(field) || !context.TryGetValue(field, out var value))
                throw new InvalidOperationException("Template context field does not exist.");
            overrides[parameterId] = value;
        }
        foreach (var (id, value) in overrides)
        {
            var parameter = definition.Parameters.SingleOrDefault(p => p.Id == id)
                ?? throw new InvalidOperationException("Template override must target a declared parameter.");
            if (!Matches(model, parameter, value))
                throw new InvalidOperationException("Template value is incompatible with its parameter.");
        }
        var parameterSources = ComponentOperations.ResolveParameterSources(definition, variantId, overrides);
        var values = parameterSources.ToDictionary(p => p.Key, p => p.Value.Value);
        var nodes = ComponentPropertyBindings.Resolve(sourceNodes, definition, values);
        var tokens = new DesignTokenResolver(model.Tokens);
        foreach (var binding in definition.Bindings)
        {
            var node = nodes.Single(n => n.Id == binding.NodeId);
            var property = profile.GetProperty(node.Kind, binding.Property);
            var value = node.Properties.GetValueOrDefault(binding.Property);
            // BindingMatch deliberately removes an optional property on a null result.
            if (value is null && binding.Match is not null && property is { Required: false }) continue;
            if (NodePropertyValidator.Validate(profile, node.Kind, binding.Property, value) is { } error)
                throw new InvalidOperationException(error.Reason);
            if (value is not null && NodePropertyValidator.ValidateReference(model.Structure, tokens,
                property, binding.Property, value) is { } reference)
                throw new InvalidOperationException(reference.Reason);
        }
        return new(definition.Id, variantId, values, nodes) { ParameterSources = parameterSources };
    }

    private static bool Matches(ComponentModel model, ComponentParameter parameter, ComponentValue value) =>
        (parameter.Type, value) switch
        {
            (ComponentParameterType.Text, ComponentText { Value: not null }) => true,
            (ComponentParameterType.Bool, ComponentBool) => true,
            (ComponentParameterType.Number, ComponentNumber number) => double.IsFinite(number.Value),
            (ComponentParameterType.Enum, ComponentEnum item) => parameter.EnumValues?.Contains(item.Value) == true,
            (ComponentParameterType.Asset, ComponentAsset asset) => model.AssetIds.Contains(asset.AssetId),
            (ComponentParameterType.TokenReference, ComponentToken token) => model.Tokens.Any(t =>
                t.Id == token.TokenId && t.Type == parameter.TokenType && t.Category == parameter.TokenCategory),
            (ComponentParameterType.StyleReference, ComponentStyle style) => model.Structure.Styles.Any(s =>
                s.Id == style.StyleId && s.Type == parameter.StyleType),
            _ => false
        };
}
