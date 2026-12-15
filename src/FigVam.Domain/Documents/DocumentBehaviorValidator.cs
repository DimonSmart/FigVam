using FigVam.Domain.Preview;
using FigVam.Domain.Components;

namespace FigVam.Domain.Documents;

// Authoring validation shares the expression type system with the Preview runtime.
public static class DocumentBehaviorValidator
{
    public const int MaxBindings = 512;

    public static PrototypeValueType? PropertyType(INodeProfile profile, string kind, string property)
        => PropertyType(kind, property, profile.GetProperty(kind, property));

    public static PrototypeValueType? PropertyType(string kind, string property, NodePropertyDefinition? definition)
    {
        if (property is not ("visible" or "enabled" or "text" or "invalid") &&
            !(property == "value" && PreviewDemoValues.KindForNode(kind) is not null) &&
            !(kind == "Checkbox" && property is ("checked" or "indeterminate")) &&
            !(property == "checked" && kind is ("RadioButton" or "Switch"))) return null;
        return definition?.Type switch
        {
            NodePropertyType.Boolean => PrototypeValueType.Boolean,
            NodePropertyType.String => PrototypeValueType.String,
            NodePropertyType.Number => PrototypeValueType.Number,
            _ => null
        };
    }

    public static PrototypeValueType? ControlValueType(string kind)
        => PreviewDemoValues.KindForNode(kind) is PreviewValueKind valueKind ? PrototypeBehavior.ControlType(valueKind) : null;

    public static IReadOnlyDictionary<Guid, Guid> OwningScreens(DocumentStructure document)
    {
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var owners = new Dictionary<Guid, Guid>();
        foreach (var screen in document.Screens)
        {
            var pending = new Stack<Guid>(screen.ChildIds);
            while (pending.TryPop(out var id))
                if (owners.TryAdd(id, screen.Id) && nodes.TryGetValue(id, out var node))
                    foreach (var child in node.ChildIds) pending.Push(child);
        }
        return owners;
    }

    // Structural template descendants (the empty view has no current item).
    public static IReadOnlySet<Guid> ItemContextSources(DocumentStructure document)
    {
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var result = new HashSet<Guid>();
        var instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var pending = new Stack<Guid>(document.Nodes.Where(n => n.Repeater is not null).Select(n => n.Repeater!.TemplateNodeId));
        while (pending.TryPop(out var id))
            if (result.Add(id) && nodes.TryGetValue(id, out var node))
            {
                // A nested repeater owner has the outer context; its item and empty
                // templates are separate scopes. The item template is seeded above.
                if (node.Repeater is null) foreach (var child in node.ChildIds) pending.Push(child);
                if (instances.TryGetValue(id, out var instance) && definitions.TryGetValue(instance.DefinitionId, out var definition))
                    pending.Push(definition.RootNodeId);
            }
        // An overlay opened from a record carries the stable item context.
        // Discover transitively so authored overlay expressions can be type checked.
        var screens = document.Screens.ToDictionary(screen => screen.Id);
        var capturedScreens = new HashSet<Guid>();
        bool changed;
        do
        {
            changed = false;
            foreach (var scenario in document.Scenarios.Where(scenario => result.Contains(scenario.NodeId)))
            foreach (var overlay in PrototypeBehavior.AllActions(scenario.Actions).OfType<OpenOverlay>())
                if (capturedScreens.Add(overlay.ScreenId) && screens.TryGetValue(overlay.ScreenId, out var screen))
                    foreach (var root in screen.ChildIds) pending.Push(root);
            while (pending.TryPop(out var id))
                if (result.Add(id) && nodes.TryGetValue(id, out var node))
                {
                    changed = true;
                    foreach (var child in node.ChildIds) pending.Push(child);
                    if (instances.TryGetValue(id, out var instance) && definitions.TryGetValue(instance.DefinitionId, out var definition))
                        pending.Push(definition.RootNodeId);
                }
        } while (changed);
        return result;
    }

    public static IReadOnlySet<Guid> GroupContextSources(DocumentStructure document)
    {
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var result = new HashSet<Guid>();
        var pending = new Stack<Guid>(document.Nodes.Where(n => n.Repeater?.View?.GroupBy is not null)
            .SelectMany(n => n.Repeater!.GroupHeaderTemplateNodeId is Guid header ? new[] { n.Repeater.TemplateNodeId, header } : [n.Repeater.TemplateNodeId]));
        while (pending.TryPop(out var id))
            if (result.Add(id) && nodes.TryGetValue(id, out var node))
            {
                if (node.Repeater is null) foreach (var child in node.ChildIds) pending.Push(child);
                if (instances.TryGetValue(id, out var instance) && definitions.TryGetValue(instance.DefinitionId, out var definition))
                    pending.Push(definition.RootNodeId);
            }
        return result;
    }

    public static IReadOnlySet<Guid> ProtectedSources(DocumentStructure document)
    {
        var ids = document.Nodes.Where(n => n.Kind == "TextInput" &&
            (n.Properties.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" } ||
             n.DataBindings.ContainsKey("inputType"))).Select(n => n.Id).ToHashSet();
        ids.UnionWith(document.Screens.SelectMany(s => s.Variants).SelectMany(v => v.Overrides)
            .Where(o => o.Property == "inputType" && o.Value is NodeEnumValue { Value: "Password" }).Select(o => o.NodeId));
        ids.UnionWith(document.ComponentDefinitions.SelectMany(d => d.Bindings)
            .Where(b => b.Property == "inputType").Select(b => b.NodeId));
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        // Any instance whose root is protected must be treated conservatively.
        bool changed;
        do
        {
            changed = false;
            foreach (var instance in document.ComponentInstances)
                if (definitions.TryGetValue(instance.DefinitionId, out var definition) && ids.Contains(definition.RootNodeId))
                    changed |= ids.Add(instance.NodeId);
        } while (changed);
        return ids;
    }

    public static IReadOnlyList<StructureError> Validate(DocumentStructure document, INodeProfile profile)
    {
        var errors = new List<StructureError>();
        try { PrototypeVariable.ValidateDefinitions(document.PrototypeVariables); }
        catch (BehaviorEvaluationException error) { return [new(error.Code, document.Id, null, error.Message)]; }
        if (document.Nodes.Any(n => n.PrototypeBindings is null))
            return [new("INVALID_BEHAVIOR_BINDING", document.Id, null, "Prototype bindings are required.")];
        if (document.Nodes.Sum(n => (long)n.PrototypeBindings.Count) > MaxBindings)
            return [new("BEHAVIOR_BINDING_LIMIT", document.Id, null, "Too many prototype property bindings.")];

        try { document = BindingContexts.Compile(document, profile); }
        catch (BehaviorEvaluationException error) { return [new(error.Code, error.NodeId ?? document.Id, null, error.Message, error.Property)]; }

        var hasBehavior = document.PrototypeVariables.Count > 0 || document.Nodes.Any(n => n.PrototypeBindings.Count > 0) ||
            document.Scenarios.Any(s => s.Actions.Any(a => a is SetVariable or ResetVariable or ConditionalAction or CollectionAction or SetDemoValue { Expression: not null }));
        if (!hasBehavior) return errors;

        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var variables = document.PrototypeVariables.ToDictionary(v => v.Id);
        var protectedIds = ProtectedSources(document);
        var datasets = document.Datasets.Select(d => d.Id).ToHashSet();
        var owners = OwningScreens(document);
        var itemSources = ItemContextSources(document);
        var groupSources = GroupContextSources(document);

        PrototypeValueType VariableType(Guid id, bool hasItem) => variables.TryGetValue(id, out var variable) ? variable.TypeForContext(hasItem)
            : throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_NOT_FOUND", "Variable does not exist.");
        PrototypeValueType ControlType(Guid id) => !protectedIds.Contains(id) && nodes.TryGetValue(id, out var node) &&
            ControlValueType(node.Kind) is { } type ? type
            : throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "Control value is unavailable or protected.");
        PrototypeValueType DatasetType(Guid id, DataBinding binding) => datasets.Contains(id) ? PrototypeBehavior.DatasetType(binding)
            : throw new BehaviorEvaluationException("BEHAVIOR_DATASET_NOT_FOUND", "Dataset does not exist.");
        var parameterBindings = document.ComponentDefinitions.SelectMany(d => d.Bindings).Select(b => (b.NodeId, b.Property)).ToHashSet();
        var repeaterBindings = document.Nodes.Where(n => n.Repeater is not null).SelectMany(n => n.Repeater!.Bindings)
            .Select(b => (b.NodeId, b.Property)).ToHashSet();
        var templateParts = new HashSet<Guid>();
        foreach (var component in document.ComponentDefinitions.Where(d => d.ControlTemplate is not null))
        {
            var pending = new Stack<Guid>(); pending.Push(component.RootNodeId);
            while (pending.TryPop(out var id))
                if (templateParts.Add(id) && nodes.TryGetValue(id, out var node))
                    foreach (var child in node.ChildIds) pending.Push(child);
        }

        foreach (var node in document.Nodes)
        foreach (var (property, expression) in node.PrototypeBindings)
        {
            try
            {
                var parameterAddress = ComponentParameterDataBindings.IsParameter(property);
                if (!parameterAddress && (PropertyType(profile, node.Kind, property) is null || templateParts.Contains(node.Id)))
                    throw new BehaviorEvaluationException("BEHAVIOR_PROPERTY_UNSUPPORTED", "Property is not supported on this functional node.");
                if (!parameterAddress && (node.DataBindings.ContainsKey(property) || parameterBindings.Contains((node.Id, property)) || repeaterBindings.Contains((node.Id, property))))
                    throw new BehaviorEvaluationException("BEHAVIOR_BINDING_CONFLICT", "The property already has a data or component binding.");
                PrototypeValueType LocalControl(Guid id)
                {
                    if (!owners.TryGetValue(id, out var owner) || owner != owners.GetValueOrDefault(node.Id))
                        throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_SCOPE", "A property binding must reference a control in its own screen or component occurrence.");
                    return ControlType(id);
                }
                var context = new BehaviorTypeContext(id => VariableType(id, itemSources.Contains(node.Id)), LocalControl, DatasetType, HasItemContext: itemSources.Contains(node.Id), Collection: id => nodes.GetValueOrDefault(id)?.Repeater?.ItemKey is not null, HasGroupContext: groupSources.Contains(node.Id), SingleSelection: id => nodes.GetValueOrDefault(id)?.Repeater?.View?.Selection == CollectionSelectionMode.Single);
                if (parameterAddress)
                {
                    if (!ComponentParameterDataBindings.TryParse(property, out var parameterId) ||
                        document.ComponentInstances.FirstOrDefault(i => i.NodeId == node.Id) is not { } instance ||
                        document.ComponentDefinitions.FirstOrDefault(d => d.Id == instance.DefinitionId)?.Parameters.FirstOrDefault(p => p.Id == parameterId) is not { } parameter)
                        throw new BehaviorEvaluationException("BEHAVIOR_PARAMETER_NOT_FOUND", "Binding target must be a public parameter of this component instance.");
                    ComponentParameterDataBindings.Validate(parameter, expression, context, datasets);
                }
                else PrototypeBehavior.RequireType(BehaviorExpressions.Infer(expression, context), PropertyType(profile, node.Kind, property)!.Value);
            }
            catch (BehaviorEvaluationException error)
            { errors.Add(new(error.Code, node.Id, null, error.Message, property)); }
        }

        foreach (var scenario in document.Scenarios)
        {
            try
            {
                var eventSourceId = scenario.InteractionPointId is Guid pointId
                    ? ComponentInteractions.Find(document, scenario.NodeId, pointId)?.NodeId ?? scenario.NodeId : scenario.NodeId;
                var eventType = PrototypeBehavior.EventHasValue(scenario.Event) && !protectedIds.Contains(eventSourceId) &&
                    nodes.TryGetValue(eventSourceId, out var source) && ControlValueType(source.Kind) is { } type
                    ? type : (PrototypeValueType?)null;
                var context = new BehaviorTypeContext(id => VariableType(id, itemSources.Contains(scenario.NodeId)), ControlType, DatasetType, eventType, itemSources.Contains(scenario.NodeId), id => nodes.GetValueOrDefault(id)?.Repeater?.ItemKey is not null, groupSources.Contains(scenario.NodeId), id => nodes.GetValueOrDefault(id)?.Repeater?.View?.Selection == CollectionSelectionMode.Single);
                foreach (var action in PrototypeBehavior.AllActions(scenario.Actions))
                    switch (action)
                    {
                        case SetVariable set:
                            PrototypeBehavior.RequireType(BehaviorExpressions.Infer(set.Expression, context), context.Variable(set.VariableId));
                            break;
                        case ResetVariable reset: _ = context.Variable(reset.VariableId); break;
                        case SetDemoValue { Expression: { } expression } set:
                            PrototypeBehavior.RequireType(BehaviorExpressions.Infer(expression, context), context.Control(set.NodeId));
                            break;
                        case CollectionAction collection: collection.Validate(context, document.PrototypeVariables); break;
                        case ConditionalAction conditional:
                            PrototypeBehavior.RequireType(BehaviorExpressions.Infer(conditional.Condition, context), PrototypeValueType.Boolean);
                            break;
                    }
            }
            catch (BehaviorEvaluationException error)
            { errors.Add(new(error.Code, scenario.Id, null, error.Message)); }
        }

        if (errors.Count != 0) return errors;
        // Only bound functional values can feed another expression. Other bound
        // properties (text, visible, enabled, invalid) are not readable sources.
        var valueBindings = document.Nodes.Where(n => n.PrototypeBindings.Keys.Any(key => key is "value" or "checked" or "indeterminate"))
            .ToDictionary(n => n.Id, n => n.PrototypeBindings.Where(p => p.Key is "value" or "checked" or "indeterminate").Select(p => p.Value).ToArray());
        var dependencies = valueBindings.ToDictionary(p => p.Key, p => p.Value.SelectMany(BehaviorExpressions.Descendants)
            .OfType<BehaviorControlReference>().Select(r => r.NodeId).Where(valueBindings.ContainsKey).Distinct().ToArray());
        var visiting = new HashSet<Guid>(); var visited = new HashSet<Guid>();
        bool Cycle(Guid id)
        {
            if (visited.Contains(id)) return false;
            if (!visiting.Add(id)) return true;
            foreach (var dependency in dependencies[id]) if (Cycle(dependency)) return true;
            visiting.Remove(id); visited.Add(id); return false;
        }
        foreach (var id in dependencies.Keys)
            if (Cycle(id)) { errors.Add(new("BEHAVIOR_BINDING_CYCLE", id, null, "Cyclic functional value bindings are not permitted.", "value")); break; }
        return errors;
    }
}
