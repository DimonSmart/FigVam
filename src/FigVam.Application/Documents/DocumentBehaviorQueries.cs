using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record BehaviorUsage(Guid ObjectId, string Kind, string? Property = null);
public sealed record BehaviorVariablesResponse(long Revision, IReadOnlyList<PrototypeVariable> Items, int Total, int Offset, int Limit);
public sealed record BehaviorUsagesResponse(long Revision, IReadOnlyList<BehaviorUsage> Items, int Total, int Offset, int Limit);
public sealed record BehaviorControlSource(Guid NodeId, string Kind, PrototypeValueType ValueType);
public sealed record BehaviorBindingResponse(long Revision, Guid NodeId, IReadOnlyDictionary<string, BehaviorExpression> Bindings,
    IReadOnlyDictionary<string, PrototypeValueType> SupportedProperties)
{
    public IReadOnlyDictionary<string, string> DslBindings { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> DslSupportedProperties { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<ComponentParameter> DslParameterSources { get; init; } = [];
    public IReadOnlyDictionary<string, BindingDsl.EditorBinding> DslEditorBindings { get; init; } = new Dictionary<string, BindingDsl.EditorBinding>();
    public bool CanSetBindingContext { get; init; }
    public Guid? BindingContextOwnerId { get; init; }
    public BehaviorExpression? BindingContextSource { get; init; }
    public IReadOnlyDictionary<string, ComponentParameter> SupportedParameters { get; init; } =
        new Dictionary<string, ComponentParameter>();
}

public static class DocumentBehaviorQueries
{
    public static IReadOnlyList<BehaviorUsage> Usages(DocumentStructure document, Guid variableId)
    {
        bool Reads(BehaviorExpression expression) => BehaviorExpressions.Descendants(expression).OfType<BehaviorVariableReference>().Any(r => r.VariableId == variableId);
        var results = new List<BehaviorUsage>();
        foreach (var node in document.Nodes)
        foreach (var (property, expression) in node.PrototypeBindings)
            if (Reads(expression)) results.Add(new(node.Id, "binding", property));
        foreach (var scenario in document.Scenarios)
            if (PrototypeBehavior.AllActions(scenario.Actions).Any(a => a switch
            {
                SetVariable s => s.VariableId == variableId || Reads(s.Expression),
                ResetVariable r => r.VariableId == variableId,
                ConditionalAction c => Reads(c.Condition),
                SetDemoValue { Expression: { } expression } => Reads(expression),
                CollectionAction c => c.Expression is { } expression && Reads(expression) || c.View?.Filter is { } filter && Reads(filter) || c.MutationExpressions().Any(Reads),
                _ => false
            })) results.Add(new(scenario.Id, "scenario"));
        return results;
    }

    public static IReadOnlyList<BehaviorControlSource> ControlSources(DocumentStructure document, Guid nodeId)
    {
        var owners = DocumentBehaviorValidator.OwningScreens(document);
        if (!owners.TryGetValue(nodeId, out var owner)) return [];
        var protectedIds = DocumentBehaviorValidator.ProtectedSources(document);
        var sources = new List<BehaviorControlSource>();
        foreach (var node in document.Nodes)
            if (owners.TryGetValue(node.Id, out var screen) && screen == owner && !protectedIds.Contains(node.Id) &&
                DocumentBehaviorValidator.ControlValueType(node.Kind) is { } type)
                sources.Add(new(node.Id, node.Kind, type));
        return sources;
    }

    public static BehaviorBindingResponse? Binding(DocumentState state, Guid nodeId, INodeProfile profile)
    {
        var node = state.Document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return null;
        var selected = PortableUiProfileResolver.Require(state.Document.Profile, profile);
        var properties = new Dictionary<string, PrototypeValueType>();
        var conflicts = state.Document.ComponentDefinitions.SelectMany(d => d.Bindings)
            .Where(b => b.NodeId == nodeId).Select(b => b.Property).ToHashSet(StringComparer.Ordinal);
        conflicts.UnionWith(state.Document.Nodes.Where(n => n.Repeater is not null).SelectMany(n => n.Repeater!.Bindings)
            .Where(b => b.NodeId == nodeId).Select(b => b.Property));
        var nodes = state.Document.Nodes.ToDictionary(n => n.Id);
        var pending = new Stack<Guid>(state.Document.ComponentDefinitions.Where(d => d.ControlTemplate is not null).Select(d => d.RootNodeId));
        var parts = new HashSet<Guid>();
        while (pending.TryPop(out var part))
            if (parts.Add(part) && nodes.TryGetValue(part, out var templateNode))
                foreach (var child in templateNode.ChildIds) pending.Push(child);
        foreach (var property in new[] { "visible", "enabled", "text", "invalid", "value", "checked", "indeterminate" })
            if (!parts.Contains(nodeId) && !node.DataBindings.ContainsKey(property) && !conflicts.Contains(property) &&
                DocumentBehaviorValidator.PropertyType(selected, node.Kind, property) is { } type)
                properties.Add(property, type);
        var parameters = new Dictionary<string, ComponentParameter>();
        if (state.Document.ComponentInstances.FirstOrDefault(i => i.NodeId == nodeId) is { } instance &&
            state.Document.ComponentDefinitions.FirstOrDefault(d => d.Id == instance.DefinitionId) is { } definition)
            foreach (var parameter in definition.Parameters)
                if (ComponentParameterDataBindings.ScalarType(parameter.Type) is not null || parameter.Type == ComponentParameterType.Asset)
                    parameters.Add(ComponentParameterDataBindings.Key(parameter.Id), parameter);
        var context = BindingContexts.Resolve(state.Document, selected).GetValueOrDefault(nodeId);
        return new(state.Revision, nodeId, node.PrototypeBindings, properties)
        {
            SupportedParameters = parameters,
            DslBindings = BindingDsl.Describe(state.Document, nodeId, selected),
            DslEditorBindings = BindingDsl.EditorBindings(state.Document, nodeId, selected),
            DslParameterSources = BindingDsl.ParameterSources(state.Document, nodeId),
            DslSupportedProperties = (selected.Kinds.FirstOrDefault(k => k.Kind == node.Kind)?.Properties
                .Where(p => NodeDataBindingEvaluator.ExpectedTypes(p.Value).Count > 0 && !node.PrototypeBindings.ContainsKey(p.Key))
                .ToDictionary(p => p.Key, p => p.Value.Type.ToString(), StringComparer.Ordinal) ?? new())
                .Concat(parameters.Where(p => BindingDsl.ParameterType(p.Value) is not null).Select(p => new KeyValuePair<string,string>(p.Key, BindingDsl.ParameterType(p.Value)!.Value.ToString())))
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            CanSetBindingContext = selected.CanContainChildren(node.Kind) && !parts.Contains(nodeId),
            BindingContextOwnerId = context?.OwnerId,
            BindingContextSource = context?.Source
        };
    }
}
