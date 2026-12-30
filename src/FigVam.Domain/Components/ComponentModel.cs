using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Domain.Preview;

namespace FigVam.Domain.Components;

public enum ComponentParameterType { Text, Asset, Bool, Number, TokenReference, Enum, StyleReference }
public enum ComponentVariantKind { Default, Hover, Disabled, Selected, Custom }

[System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = "valueType")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ComponentText), "text")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ComponentAsset), "asset")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ComponentBool), "bool")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ComponentNumber), "number")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ComponentToken), "token")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ComponentStyle), "style")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ComponentEnum), "enum")]
public abstract record ComponentValue;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ComponentText([property: System.Text.Json.Serialization.JsonRequired] string Value) : ComponentValue;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ComponentAsset([property: System.Text.Json.Serialization.JsonRequired] Guid AssetId) : ComponentValue;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ComponentBool([property: System.Text.Json.Serialization.JsonRequired] bool Value) : ComponentValue;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ComponentNumber([property: System.Text.Json.Serialization.JsonRequired] double Value) : ComponentValue;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ComponentToken([property: System.Text.Json.Serialization.JsonRequired] Guid TokenId) : ComponentValue;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ComponentStyle([property: System.Text.Json.Serialization.JsonRequired] Guid StyleId) : ComponentValue;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ComponentEnum([property: System.Text.Json.Serialization.JsonRequired] string Value) : ComponentValue;

public sealed record ComponentParameter(Guid Id, string Name, ComponentParameterType Type,
    ComponentValue DefaultValue, TokenType? TokenType = null, IReadOnlyList<string>? EnumValues = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    TokenCategory? TokenCategory = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DesignStyleType? StyleType = null);
public sealed record ComponentParameterBinding(Guid ParameterId, Guid NodeId, string Property)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BindingMatch? Match { get; init; }
}
public sealed record ComponentSlot(Guid Id, string Name, Guid ContainerNodeId);
public sealed record ComponentInteractionPoint(Guid Id, string Name, Guid NodeId, PreviewEvent Event, string? Description = null);
public sealed record ComponentVariant(Guid Id, string Name, ComponentVariantKind Kind,
    Guid? BaseVariantId, IReadOnlyDictionary<Guid, ComponentValue> ParameterChanges);

// Roots, instance anchors and slot content refer to the document's single structural tree.
public sealed record ComponentDefinition(Guid Id, string Name, string Description, Guid RootNodeId,
    IReadOnlyList<ComponentParameter> Parameters, IReadOnlyList<ComponentSlot> Slots,
    IReadOnlyList<ComponentVariant> Variants)
{
    public IReadOnlyList<ComponentParameterBinding> Bindings { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ComponentInteractionPoint>? InteractionPoints { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ControlTemplateMetadata? ControlTemplate { get; init; }
}
public sealed record ComponentInstance(Guid NodeId, Guid DefinitionId, Guid? VariantId,
    IReadOnlyDictionary<Guid, ComponentValue> ParameterOverrides,
    IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> SlotContent);
public sealed record ComponentModel(DocumentStructure Structure, IReadOnlyList<ComponentDefinition> Definitions,
    IReadOnlyList<ComponentInstance> Instances, IReadOnlyList<DesignToken> Tokens, IReadOnlyList<Guid> AssetIds);
public sealed record ComponentDiagnostic(string Code, Guid ObjectId, Guid? ReferenceId, string Message, string? Property = null);
// Nodes retain definition IDs; resolving does not insert or detach an instance in the document tree.
public sealed record ResolvedComponent(Guid NodeId, Guid DefinitionId,
    IReadOnlyDictionary<Guid, ComponentValue> Parameters,
    IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> SlotContent,
    IReadOnlyList<NodeStructure> Nodes)
{
    public IReadOnlyDictionary<Guid, EffectiveComponentParameter> ParameterSources { get; init; } =
        new Dictionary<Guid, EffectiveComponentParameter>();
}
public sealed record ComponentReplacement(Guid DefinitionId,
    IReadOnlyDictionary<Guid, Guid> ParameterIds, IReadOnlyDictionary<Guid, Guid> SlotIds,
    IReadOnlyDictionary<Guid, Guid> VariantIds);

public static class ComponentValidator
{
    public static IReadOnlyList<ComponentDiagnostic> Validate(ComponentModel model, INodeProfile profile)
        => Validate(model, profile, true);

    internal static IReadOnlyList<ComponentDiagnostic> ValidateWithoutRepeaters(ComponentModel model, INodeProfile profile)
        => Validate(model, profile, false);

    // The document validator has already checked the exact same structure and profile.
    internal static IReadOnlyList<ComponentDiagnostic> ValidateValidatedStructure(ComponentModel model, INodeProfile profile)
        => Validate(model, profile, true, structureAlreadyValidated: true);

    private static IReadOnlyList<ComponentDiagnostic> Validate(ComponentModel model, INodeProfile profile, bool validateRepeaters,
        bool structureAlreadyValidated = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(profile);
        var structure = model.Structure with { ComponentDefinitions = model.Definitions, ComponentInstances = model.Instances };
        var errors = structureAlreadyValidated ? new List<ComponentDiagnostic>() : DocumentStructureValidator.ValidateStructure(structure, profile, validateRepeaters)
            .Select(e => new ComponentDiagnostic(e.Code, e.ObjectId, e.ReferenceId, e.Message, e.Property)).ToList();
        var kinds = new Dictionary<Guid, string>();
        void Register(Guid id, string kind)
        {
            if (id == Guid.Empty) errors.Add(new("empty-id", id, null, $"{kind} ID must be nonempty."));
            if (!kinds.TryAdd(id, kind)) errors.Add(new("duplicate-id", id, null, "ID must identify one object."));
        }
        foreach (var scenario in model.Structure.Scenarios ?? []) if (scenario is not null) Register(scenario.Id, "scenario");
        foreach (var dataset in model.Structure.Datasets) Register(dataset.Id, "dataset");
        Register(model.Structure.Id, "document");
        foreach (var p in model.Structure.Pages) Register(p.Id, "page");
        foreach (var s in model.Structure.Screens)
        {
            Register(s.Id, "screen");
            foreach (var variant in s.Variants ?? [])
                if (variant is not null) Register(variant.Id, "screen variant");
        }
        foreach (var n in model.Structure.Nodes) Register(n.Id, "node");
        foreach (var t in model.Tokens) Register(t.Id, "token");
        foreach (var style in model.Structure.Styles) Register(style.Id, "design style");
        foreach (var a in model.AssetIds) Register(a, "asset");
        foreach (var d in model.Definitions)
        {
            Register(d.Id, "component");
            foreach (var p in d.Parameters) Register(p.Id, "parameter");
            foreach (var s in d.Slots) Register(s.Id, "slot");
            foreach (var v in d.Variants) Register(v.Id, "variant");
            foreach (var point in d.InteractionPoints ?? []) Register(point.Id, "interaction point");
        }
        bool Reference(Guid owner, Guid id, string kind)
        {
            if (!kinds.TryGetValue(id, out var actual))
                errors.Add(new("missing-reference", owner, id, $"Referenced {kind} does not exist."));
            else if (actual != kind)
                errors.Add(new("wrong-reference-type", owner, id, $"Expected {kind}, found {actual}."));
            else return true;
            return false;
        }
        var nodes = model.Structure.Nodes.DistinctBy(n => n.Id).ToDictionary(n => n.Id);
        var definitions = model.Definitions.DistinctBy(d => d.Id).ToDictionary(d => d.Id);
        var tokens = model.Tokens.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        var styles = model.Structure.Styles.DistinctBy(s => s.Id).ToDictionary(s => s.Id);
        var subtrees = definitions.Values.ToDictionary(d => d.Id, d => Descendants(nodes, d.RootNodeId));
        void Value(Guid owner, ComponentParameter parameter, ComponentValue value)
        {
            var matches = (parameter.Type, value) switch
            {
                (ComponentParameterType.Text, ComponentText { Value: not null }) => true,
                (ComponentParameterType.Asset, ComponentAsset) => true,
                (ComponentParameterType.Bool, ComponentBool) => true,
                (ComponentParameterType.Number, ComponentNumber number) => double.IsFinite(number.Value),
                (ComponentParameterType.TokenReference, ComponentToken) => true,
                (ComponentParameterType.StyleReference, ComponentStyle) => true,
                (ComponentParameterType.Enum, ComponentEnum item) => parameter.EnumValues?.Contains(item.Value) == true,
                _ => false
            };
            if (!matches) errors.Add(new("incompatible-value", owner, parameter.Id, "Value is incompatible with the parameter contract."));
            if (value is ComponentAsset asset) Reference(owner, asset.AssetId, "asset");
            if (value is ComponentStyle style && Reference(owner, style.StyleId, "design style") &&
                styles[style.StyleId].Type != parameter.StyleType)
                errors.Add(new("style-type-mismatch", owner, style.StyleId, "Style has an incompatible type."));
            if (value is ComponentToken token && Reference(owner, token.TokenId, "token") &&
                (tokens[token.TokenId].Type != parameter.TokenType ||
                 tokens[token.TokenId].Category != parameter.TokenCategory))
                errors.Add(new("token-type-mismatch", owner, token.TokenId, "Token has an incompatible type."));
        }
        void Changes(Guid owner, ComponentDefinition definition, IReadOnlyDictionary<Guid, ComponentValue> changes)
        {
            foreach (var (id, value) in changes)
            {
                var parameter = definition.Parameters.FirstOrDefault(p => p.Id == id);
                if (parameter is null)
                    errors.Add(new("incompatible-override", owner, id, "Only declared parameters can be overridden."));
                else Value(owner, parameter, value);
            }
        }
        var componentRoots = new HashSet<Guid>();
        foreach (var d in model.Definitions)
        {
            if (Reference(d.Id, d.RootNodeId, "node") && !componentRoots.Add(d.RootNodeId))
                errors.Add(new("component-root-ownership", d.Id, d.RootNodeId, "A root node must not belong to more than one component definition."));
            errors.AddRange(ComponentInteractions.Validate(structure, d, profile));
            if (string.IsNullOrWhiteSpace(d.Name) || !NodeMetadataValidator.IsValidName(d.Name)) errors.Add(new("invalid-name", d.Id, null, "Component name must be nonblank and at most 256 characters without control characters."));
            if (d.Description is null || d.Description.Length > 4096 || d.Description.Any(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t'))
                errors.Add(new("invalid-description", d.Id, null, "Component description must be text of at most 4096 characters."));
            foreach (var p in d.Parameters)
            {
                if (string.IsNullOrWhiteSpace(p.Name) || !NodeMetadataValidator.IsValidName(p.Name))
                    errors.Add(new("invalid-parameter", p.Id, null, "Parameter name must be nonblank and at most 256 characters without control characters."));
                if (!Enum.IsDefined(p.Type) ||
                    (p.Type == ComponentParameterType.TokenReference ? p.TokenType is null || !Enum.IsDefined(p.TokenType.Value) ||
                        !DesignTokenValidator.ValidCategory(p.TokenType.Value, p.TokenCategory) :
                        p.TokenType is not null || p.TokenCategory is not null) ||
                    (p.Type == ComponentParameterType.StyleReference
                       ? p.StyleType is null || !Enum.IsDefined(p.StyleType.Value) : p.StyleType is not null) ||
                    (p.Type == ComponentParameterType.Enum ? p.EnumValues is null || p.EnumValues.Count == 0 ||
                        p.EnumValues.Any(string.IsNullOrWhiteSpace) || p.EnumValues.Distinct().Count() != p.EnumValues.Count : p.EnumValues is not null))
                    errors.Add(new("invalid-parameter", p.Id, null, "Parameter type metadata is inconsistent."));
                Value(p.Id, p, p.DefaultValue);
            }
            foreach (var s in d.Slots)
            {
                if (string.IsNullOrWhiteSpace(s.Name) || !NodeMetadataValidator.IsValidName(s.Name))
                    errors.Add(new("invalid-slot", s.Id, null, "Slot name must be nonblank and at most 256 characters without control characters."));
                if (Reference(s.Id, s.ContainerNodeId, "node") &&
                    (!subtrees[d.Id].Contains(s.ContainerNodeId) || !profile.CanContainChildren(nodes[s.ContainerNodeId].Kind)))
                    errors.Add(new("invalid-slot", s.Id, s.ContainerNodeId, "Slot must target a container in the definition subtree."));
            }
            if (d.Slots.Select(s => s.ContainerNodeId).Distinct().Count() != d.Slots.Count)
                errors.Add(new("duplicate-slot-container", d.Id, null, "A container can expose only one slot."));
            foreach (var v in d.Variants)
            {
                if (!Enum.IsDefined(v.Kind) || string.IsNullOrWhiteSpace(v.Name) || !NodeMetadataValidator.IsValidName(v.Name))
                    errors.Add(new("invalid-variant", v.Id, null, "Variant requires a known kind and a name."));
                if (v.BaseVariantId is Guid baseId && !d.Variants.Any(other => other.Id == baseId))
                    errors.Add(new("invalid-variant-base", v.Id, baseId, "Base variant must belong to the same definition."));
                Changes(v.Id, d, v.ParameterChanges);
            }
            if (d.Variants.Where(v => v.Kind != ComponentVariantKind.Custom).GroupBy(v => v.Kind).Any(g => g.Count() > 1))
                errors.Add(new("duplicate-variant-kind", d.Id, null, "Built-in variant kinds must be unique within a component."));
            Cycles(d.Variants.DistinctBy(v => v.Id).ToDictionary(v => v.Id,
                v => v.BaseVariantId is Guid id ? new[] { id } : Array.Empty<Guid>()), "variant-cycle", errors);
        }
        var instanceNodes = new HashSet<Guid>();
        foreach (var i in model.Instances)
        {
            Reference(i.NodeId, i.NodeId, "node");
            if (!instanceNodes.Add(i.NodeId)) errors.Add(new("duplicate-instance", i.NodeId, null, "Node can have only one component binding."));
            if (!Reference(i.NodeId, i.DefinitionId, "component")) continue;
            var d = definitions[i.DefinitionId];
            if (i.VariantId is Guid variant && !d.Variants.Any(v => v.Id == variant))
                errors.Add(new("invalid-instance-variant", i.NodeId, variant, "Variant must belong to the instance definition."));
            Changes(i.NodeId, d, i.ParameterOverrides);
            var assigned = new HashSet<Guid>();
            foreach (var (slot, content) in i.SlotContent)
            {
                if (!d.Slots.Any(s => s.Id == slot))
                    errors.Add(new("incompatible-slot", i.NodeId, slot, "Slot must be declared by the definition."));
                foreach (var node in content)
                {
                    if (Reference(i.NodeId, node, "node") && (!nodes.TryGetValue(i.NodeId, out var anchor) || !anchor.ChildIds.Contains(node)))
                        errors.Add(new("slot-ownership", i.NodeId, node, "Slot content must be a structural child of the instance anchor."));
                    if (!assigned.Add(node)) errors.Add(new("multiple-slot-assignment", i.NodeId, node, "Content can fill only one slot."));
                }
            }
        }
        Cycles(definitions.Keys.ToDictionary(id => id, id => model.Instances
            .Where(i => subtrees[id].Contains(i.NodeId)).Select(i => i.DefinitionId)
            .Concat(structure.Nodes.Where(n => subtrees[id].Contains(n.Id))
                .SelectMany(n => TabControlDocument.TemplateDependencies(n.TabControl).Concat(ControlTemplateDocument.Dependencies(n.ControlTemplate)))).ToArray()), "component-cycle", errors);
        errors.AddRange(ComponentPropertyBindings.Validate(model, profile));
        if (errors.Count == 0)
        {
            var sourceNodes = new ComponentNodeIndex(structure.Nodes);
            var templateModel = model with { Structure = structure };
            errors.AddRange(TabControlDocument.ValidateTemplates(templateModel, profile, sourceNodes));
            errors.AddRange(ControlTemplateDocument.Validate(templateModel, profile, sourceNodes));
        }
        return errors;
    }

    internal static HashSet<Guid> Descendants(IReadOnlyDictionary<Guid, NodeStructure> nodes, Guid root)
    {
        var found = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(root);
        while (pending.TryPop(out var id))
            if (found.Add(id) && nodes.TryGetValue(id, out var node))
                foreach (var child in node.ChildIds) pending.Push(child);
        return found;
    }

    private static void Cycles(IReadOnlyDictionary<Guid, Guid[]> edges, string code, List<ComponentDiagnostic> errors)
    {
        var colors = new Dictionary<Guid, int>();
        foreach (var start in edges.Keys)
        {
            if (colors.GetValueOrDefault(start) != 0) continue;
            var pending = new Stack<(Guid Id, bool Exit)>();
            pending.Push((start, false));
            while (pending.TryPop(out var item))
            {
                if (item.Exit) { colors[item.Id] = 2; continue; }
                if (colors.GetValueOrDefault(item.Id) == 2) continue;
                if (colors.GetValueOrDefault(item.Id) == 1)
                {
                    errors.Add(new(code, item.Id, item.Id, "Dependencies form a cycle."));
                    continue;
                }
                colors[item.Id] = 1;
                pending.Push((item.Id, true));
                if (edges.TryGetValue(item.Id, out var children))
                    foreach (var child in children.Reverse())
                        if (edges.ContainsKey(child)) pending.Push((child, false));
            }
        }
    }
}

public sealed record EffectiveComponentParameter(ComponentValue Value, string Source, Guid? VariantId = null);

public static class ComponentOperations
{
    public static ComponentModel AddDefinition(ComponentModel model, ComponentDefinition definition, INodeProfile profile)
    {
        var changed = model with { Definitions = [.. model.Definitions, definition] };
        RequireValid(changed, profile);
        return changed;
    }

    public static ComponentModel UpdateDefinition(ComponentModel model, ComponentDefinition definition, INodeProfile profile)
    {
        if (!model.Definitions.Any(d => d.Id == definition.Id)) throw new InvalidOperationException("Component does not exist.");
        var changed = model with { Definitions = model.Definitions.Select(d => d.Id == definition.Id ? definition : d).ToArray() };
        RequireValid(changed, profile);
        return changed;
    }

    public static ComponentModel AddInstance(ComponentModel model, ComponentInstance instance, INodeProfile profile)
    {
        var changed = model with { Instances = [.. model.Instances, instance] };
        RequireValid(changed, profile);
        return changed;
    }

    public static ResolvedComponent Resolve(ComponentModel model, Guid nodeId, INodeProfile profile)
    {
        RequireValid(model, profile);
        return ResolveValidated(model, nodeId);
    }

    internal static ResolvedComponent ResolveValidated(ComponentModel model, Guid nodeId)
    {
        var instance = model.Instances.Single(i => i.NodeId == nodeId);
        var definition = model.Definitions.Single(d => d.Id == instance.DefinitionId);
        var parameterSources = ResolveParameterSources(definition, instance.VariantId, instance.ParameterOverrides);
        var values = parameterSources.ToDictionary(p => p.Key, p => p.Value.Value);
        var definitionNodes = ComponentPropertyBindings.Resolve(model.Structure, definition, values);
        var nodes = model.Structure.Nodes.ToDictionary(n => n.Id);
        var supplied = instance.SlotContent.Values.SelectMany(c => c)
            .SelectMany(id => ComponentValidator.Descendants(nodes, id)).ToHashSet();
        var resolvedNodes = definitionNodes.Select(n =>
        {
            var slot = definition.Slots.SingleOrDefault(s => s.ContainerNodeId == n.Id);
            return slot is not null && instance.SlotContent.TryGetValue(slot.Id, out var content)
                ? n with { ChildIds = [.. n.ChildIds, .. content] } : n;
        }).Concat(model.Structure.Nodes.Where(n => supplied.Contains(n.Id))).ToArray();
        return new(instance.NodeId, definition.Id, values,
            instance.SlotContent.ToDictionary(p => p.Key, p => (IReadOnlyList<Guid>)p.Value.ToArray()),
            resolvedNodes) { ParameterSources = parameterSources };
    }

    internal static IReadOnlyDictionary<Guid, ComponentValue> ResolveParameters(ComponentDefinition definition,
        Guid? selectedVariantId, IReadOnlyDictionary<Guid, ComponentValue> overrides)
        => ResolveParameterSources(definition, selectedVariantId, overrides).ToDictionary(p => p.Key, p => p.Value.Value);

    public static IReadOnlyDictionary<Guid, EffectiveComponentParameter> ResolveParameterSources(ComponentDefinition definition,
        Guid? selectedVariantId, IReadOnlyDictionary<Guid, ComponentValue> overrides)
    {
        var values = definition.Parameters.ToDictionary(p => p.Id, p => new EffectiveComponentParameter(p.DefaultValue, "default"));
        var chain = new Stack<ComponentVariant>();
        var variantId = selectedVariantId;
        while (variantId is Guid id)
        {
            var variant = definition.Variants.Single(v => v.Id == id);
            chain.Push(variant);
            variantId = variant.BaseVariantId;
        }
        foreach (var variant in chain)
            foreach (var (id, value) in variant.ParameterChanges) values[id] = new(value, "variant", variant.Id);
        foreach (var (id, value) in overrides) values[id] = new(value, "override");
        return values;
    }

    public static IReadOnlyList<Guid> FindUsages(ComponentModel model, Guid definitionId) =>
        model.Instances.Where(i => i.DefinitionId == definitionId).Select(i => i.NodeId).ToArray();

    public static ComponentModel Detach(ComponentModel model, Guid nodeId, INodeProfile profile)
    {
        RequireValid(model, profile);
        if (!model.Instances.Any(i => i.NodeId == nodeId))
            throw new InvalidOperationException("Node is not a component instance.");

        var allocated = new HashSet<Guid>([model.Structure.Id,
            .. model.Structure.Pages.Select(p => p.Id), .. model.Structure.Screens.Select(s => s.Id),
            .. model.Structure.Screens.SelectMany(s => s.Variants.Select(v => v.Id)),
            .. model.Structure.Nodes.Select(n => n.Id), .. model.Tokens.Select(t => t.Id), .. model.AssetIds,
            .. model.Definitions.SelectMany(d => new[] { d.Id }.Concat(d.Parameters.Select(p => p.Id))
                .Concat(d.Slots.Select(s => s.Id)).Concat(d.Variants.Select(v => v.Id)))]);
        Guid AllocateNodeId()
        {
            Guid id;
            do id = Guid.NewGuid(); while (id == Guid.Empty || !allocated.Add(id));
            return id;
        }

        // Keep the external anchor identity and structural position. All definition
        // descendants are copies; supplied slot content keeps its existing identity.
        ComponentModel Materialize(ComponentModel source, Guid anchorId)
        {
            var instance = source.Instances.Single(i => i.NodeId == anchorId);
            var definition = source.Definitions.Single(d => d.Id == instance.DefinitionId);
            var resolved = Resolve(source, anchorId, profile);
            var anchor = source.Structure.Nodes.Single(n => n.Id == anchorId);
            if (anchor.PrototypeBindings.Keys.Any(ComponentParameterDataBindings.IsParameter))
                throw new InvalidOperationException("Detach would lose a public parameter binding. Remove the binding first.");
            var definitionNodes = ComponentPropertyBindings.Resolve(source.Structure, definition, resolved.Parameters);
            var ids = definitionNodes.ToDictionary(n => n.Id,
                n => n.Id == definition.RootNodeId ? anchorId : AllocateNodeId());
            // Refuse to copy behavior that would retain references to the original source tree.
            if (source.Structure.Scenarios.Any(s => ids.ContainsKey(s.NodeId)) ||
                definitionNodes.Any(n => n.PrototypeBindings.Count != 0 || n.Repeater?.View is not null))
                throw new InvalidOperationException("Detaching a component with authored prototype behavior or collection views is not supported. Remove these dependencies first.");
            if (anchor.Repeater is not null || anchor.TabControl is not null || anchor.ControlTemplate is not null)
                throw new InvalidOperationException("Detaching this instance would overwrite its own structural configuration.");
            var definitionRoot = definitionNodes.Single(n => n.Id == definition.RootNodeId);
            if (anchor.DataBindings.Any(b => definitionRoot.DataBindings.TryGetValue(b.Key, out var existing) && existing != b.Value))
                throw new InvalidOperationException("Detaching would overwrite a data binding on the source root.");
            var supplied = instance.SlotContent.Values.SelectMany(c => c).ToHashSet();
            static DesignIntent? MergeIntent(DesignIntent? source, DesignIntent? local)
            {
                static string? Join(string? a, string? b) => a is null ? b : b is null || a == b ? a : a + "\n" + b;
                var intent = DesignIntent.Create(Join(source?.UserIntent, local?.UserIntent), Join(source?.DesignRationale, local?.DesignRationale));
                if (!DesignIntent.IsValid(intent)) throw new InvalidOperationException("Resolve the component and instance intent notes before detaching.");
                return intent;
            }
            var copies = definitionNodes.Select(n =>
            {
                var children = n.ChildIds.Select(id => ids[id]).ToList();
                var slot = definition.Slots.SingleOrDefault(s => s.ContainerNodeId == n.Id);
                if (slot is not null && instance.SlotContent.TryGetValue(slot.Id, out var content))
                    children.AddRange(content);
                if (n.Id == definition.RootNodeId)
                    children.AddRange(anchor.ChildIds.Where(id => !supplied.Contains(id)));
                return n with { Id = ids[n.Id], ChildIds = children.ToArray(),
                    Name = n.Id == definition.RootNodeId && !string.IsNullOrWhiteSpace(anchor.Name) ? anchor.Name : n.Name,
                    Properties = n.Id == definition.RootNodeId ? n.Properties.SetItems(anchor.Properties.Where(p =>
                        !definition.Bindings.Any(b => b.NodeId == n.Id && b.Property == p.Key))) : n.Properties,
                    Intent = n.Id == definition.RootNodeId ? MergeIntent(n.Intent, anchor.Intent) : n.Intent,
                    SemanticKey = n.Id == definition.RootNodeId ? anchor.SemanticKey : null,
                    DataBindings = n.Id == definition.RootNodeId ? n.DataBindings.SetItems(anchor.DataBindings) : n.DataBindings,
                    PrototypeBindings = n.Id == definition.RootNodeId ? anchor.PrototypeBindings : n.PrototypeBindings,
                    Repeater = n.Repeater is null ? null : n.Repeater with
                    {
                        TemplateNodeId = ids[n.Repeater.TemplateNodeId],
                        EmptyViewNodeId = ids[n.Repeater.EmptyViewNodeId],
                        GroupHeaderTemplateNodeId = n.Repeater.GroupHeaderTemplateNodeId is Guid group ? ids[group] : null,
                        Bindings = n.Repeater.Bindings.Select(b => b with { NodeId = ids[b.NodeId] }).ToArray()
                    },
                    TabControl = TabControlDocument.Remap(n.TabControl, id => ids[id]) };
            }).ToArray();
            var nested = source.Instances.Where(i => ids.ContainsKey(i.NodeId)).Select(i => i with
            {
                NodeId = ids[i.NodeId],
                ParameterOverrides = i.ParameterOverrides.ToDictionary(p => p.Key, p => p.Value),
                SlotContent = i.SlotContent.ToDictionary(p => p.Key,
                    p => (IReadOnlyList<Guid>)p.Value.Select(id => ids[id]).ToArray())
            });
            var changed = source with
            {
                Structure = source.Structure with
                {
                    Nodes = source.Structure.Nodes.SelectMany(n => n.Id == anchorId ? copies : [n]).ToArray()
                },
                Instances = source.Instances.Where(i => i.NodeId != anchorId).Concat(nested).ToArray()
            };
            RequireValid(changed, profile);
            return changed;
        }

        var result = Materialize(model, nodeId);
        while (true)
        {
            var descendants = ComponentValidator.Descendants(result.Structure.Nodes.ToDictionary(n => n.Id), nodeId);
            var nested = result.Instances.FirstOrDefault(i => descendants.Contains(i.NodeId));
            if (nested is null) return result;
            result = Materialize(result, nested.NodeId);
        }
    }

    public static ComponentModel Rename(ComponentModel model, Guid definitionId, string name, INodeProfile profile)
    {
        if (!model.Definitions.Any(d => d.Id == definitionId)) throw new InvalidOperationException("Component does not exist.");
        var changed = model with { Definitions = model.Definitions.Select(d => d.Id == definitionId ? d with { Name = name } : d).ToArray() };
        RequireValid(changed, profile);
        return changed;
    }

    public static ComponentModel DeleteDefinition(ComponentModel model, Guid definitionId, INodeProfile profile,
        ComponentReplacement? replacement = null)
    {
        RequireValid(model, profile);
        if (!model.Definitions.Any(d => d.Id == definitionId)) throw new InvalidOperationException("Component does not exist.");
        var usages = FindUsages(model, definitionId);
        if (usages.Count > 0 && replacement is null)
            throw new InvalidOperationException("In-use component requires explicit replacement or prior detachment.");
        if (replacement is not null && (replacement.DefinitionId == definitionId || !model.Definitions.Any(d => d.Id == replacement.DefinitionId)))
            throw new InvalidOperationException("Replacement must be a different existing component.");
        var mapping = replacement is null ? null : new ComponentReplacementMapping(
            model.Definitions.Single(d => d.Id == definitionId),
            model.Definitions.Single(d => d.Id == replacement.DefinitionId), replacement);
        ComponentInstance Replace(ComponentInstance instance) =>
            instance.DefinitionId == definitionId && mapping is not null ? mapping.Instance(instance) : instance;
        var changed = model with
        {
            Definitions = model.Definitions.Where(d => d.Id != definitionId).ToArray(),
            Instances = model.Instances.Select(Replace).ToArray()
        };
        RequireValid(changed, profile);
        return changed;
    }

    private static void RequireValid(ComponentModel model, INodeProfile profile)
    {
        var errors = ComponentValidator.Validate(model, profile);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors.Select(e => $"{e.ObjectId}: {e.Code}: {e.Message}")));
    }
}
