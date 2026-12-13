namespace FigVam.Domain.Components;

internal sealed class ComponentReplacementMapping
{
    private readonly ComponentReplacement contract;
    private readonly Dictionary<Guid, string> sourceMembers;
    public ComponentReplacementMapping(ComponentDefinition source, ComponentDefinition target, ComponentReplacement replacement)
    {
        contract = replacement;
        sourceMembers = source.Parameters.Select(p => (p.Id, Name: $"parameter '{p.Name}'"))
            .Concat(source.Variants.Select(v => (v.Id, Name: $"variant '{v.Name}'")))
            .Concat(source.Slots.Select(s => (s.Id, Name: $"slot '{s.Name}'")))
            .ToDictionary(p => p.Id, p => p.Name);
    void ValidateMapping(IReadOnlyDictionary<Guid, Guid>? mapping, IEnumerable<Guid> sourceIds, IEnumerable<Guid> targetIds)
    {
        if (mapping is null || mapping.Values.Distinct().Count() != mapping.Count ||
            mapping.Any(p => !sourceIds.Contains(p.Key) || !targetIds.Contains(p.Value)))
            throw new InvalidOperationException("Replacement mappings must reference distinct members of the source and target definitions.");
    }
    ValidateMapping(contract.ParameterIds, source.Parameters.Select(p => p.Id), target.Parameters.Select(p => p.Id));
    ValidateMapping(contract.SlotIds, source.Slots.Select(p => p.Id), target.Slots.Select(p => p.Id));
    ValidateMapping(contract.VariantIds, source.Variants.Select(p => p.Id), target.Variants.Select(p => p.Id));
    foreach (var (sourceId, targetId) in contract.ParameterIds)
    {
        var before = source.Parameters.Single(p => p.Id == sourceId);
        var after = target.Parameters.Single(p => p.Id == targetId);
        if (before.Type != after.Type || before.TokenType != after.TokenType ||
            before.TokenCategory != after.TokenCategory || before.StyleType != after.StyleType ||
            (before.Type == ComponentParameterType.Enum && before.EnumValues!.Except(after.EnumValues!).Any()))
            throw new InvalidOperationException("Mapped parameters must have compatible types and allowed values.");
    }
    }
    private Guid Map(Guid source, IReadOnlyDictionary<Guid, Guid> mapping) => mapping.TryGetValue(source, out var target) ? target : throw new InvalidOperationException($"Replacement requires an explicit mapping for {sourceMembers.GetValueOrDefault(source, source.ToString())}.");
    public IReadOnlyDictionary<Guid,T> Parameters<T>(IReadOnlyDictionary<Guid,T> values) => values.ToDictionary(p => Map(p.Key, contract.ParameterIds), p => p.Value);
    public ComponentInstance Instance(ComponentInstance instance) => instance with
    {
        DefinitionId = contract.DefinitionId,
        VariantId = instance.VariantId is Guid variant ? Map(variant, contract.VariantIds) : null,
        ParameterOverrides = Parameters(instance.ParameterOverrides),
        SlotContent = instance.SlotContent.ToDictionary(p => Map(p.Key, contract.SlotIds), p => p.Value)
    };
    public ControlTemplateAssignment Assignment(ControlTemplateAssignment assignment) => assignment with
    {
        DefinitionId = contract.DefinitionId,
        ContextBindings = Parameters(assignment.ContextBindings),
        StateVariants = assignment.StateVariants.Select(v => v with { VariantId = Map(v.VariantId, contract.VariantIds) }).ToArray()
    };
    public ControlTemplateUse Use(ControlTemplateUse use) => use with { Assignment = Assignment(use.Assignment), ParameterOverrides = Parameters(use.ParameterOverrides) };
}
