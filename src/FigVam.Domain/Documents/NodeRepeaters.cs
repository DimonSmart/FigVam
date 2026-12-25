using System.Text.Json;
using System.Globalization;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;

namespace FigVam.Domain.Documents;

public sealed record RepeaterItemBinding(Guid NodeId, string Property, DataBinding Binding)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BindingMatch? Match { get; init; }
}
public sealed record NodeRepeater(Guid DatasetId, DataBinding Items, Guid TemplateNodeId, Guid EmptyViewNodeId,
    IReadOnlyList<RepeaterItemBinding> Bindings)
{
    // Null retains positional identity for existing documents.
    public string? ItemKey { get; init; }
    public CollectionView? View { get; init; }
    public bool UseParentItem { get; init; }
    public Guid? GroupHeaderTemplateNodeId { get; init; }
}
// A read-only occurrence context, never persisted as a document node.
public sealed record RepeaterItemContext(JsonElement Item, string Key, int Index, int Count, RepeaterItemContext? Parent = null)
{
    public string? GroupKey { get; init; }
    public Guid RepeaterId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public RuntimeItemAddress? RuntimeAddress { get; init; }
}

// Group identity uses the typed canonical key, independently of position and page.
public sealed record RepeaterGroupInfo(string Key, string Label, int Index, int GroupCount,
    IReadOnlyList<string> FilteredKeys, IReadOnlyList<string> PageKeys, bool IsContinuation)
{
    public bool IsExpanded { get; init; } = true;
    public int ItemCount => FilteredKeys.Count;
    public int VisibleItemCount => IsExpanded ? PageKeys.Count : 0;
}

public sealed record RepeaterGroupContext(Guid RepeaterId, RepeaterGroupInfo Group);

// Compact discovery metadata. Keys are canonical and never contain entire records.
public sealed record RepeaterCollectionInfo(Guid SourceNodeId, bool Keyed, CollectionSelectionMode SelectionMode,
    int SourceCount, int FilteredCount, int VisibleCount, int PageIndex, int? PageSize, DataDiagnostic? Diagnostic)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public RuntimeCollectionAddress? RuntimeAddress { get; init; }
    public IReadOnlyList<string> SourceKeys { get; init; } = [];
    public IReadOnlyList<string> FilteredKeys { get; init; } = [];
    public IReadOnlyList<string> VisibleKeys { get; init; } = [];

    public IReadOnlyList<string> PageKeys { get; init; } = [];
    public IReadOnlyList<RepeaterGroupInfo> Groups { get; init; } = [];

    public static RepeaterCollectionInfo From(Guid source, NodeRepeater config, NodeRepeaterResult evaluation, Func<string, bool>? expanded = null)
    {
        var groups = evaluation.Groups.Select(group => group with
        { IsExpanded = config.GroupHeaderTemplateNodeId is null || expanded?.Invoke(group.Key) != false }).ToArray();
        var collapsed = groups.Where(group => !group.IsExpanded).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var pageKeys = evaluation.ItemContexts.Select(item => item.Key).ToArray();
        var visible = evaluation.ItemContexts.Where(item => item.GroupKey is null || !collapsed.Contains(item.GroupKey)).Select(item => item.Key).ToArray();
        return new(source, config.ItemKey is not null, config.View?.Selection ?? CollectionSelectionMode.None,
            evaluation.SourceCount, evaluation.FilteredCount, evaluation.FullPageItemCount ?? visible.Length,
            evaluation.EffectivePageIndex, config.View?.PageSize, evaluation.Diagnostic)
        {
            RuntimeAddress = evaluation.RuntimeAddress,
            SourceKeys = evaluation.SourceKeys, FilteredKeys = evaluation.FilteredKeys,
            PageKeys = pageKeys, VisibleKeys = visible, Groups = groups
        };
    }
}

public sealed record RepeaterPropertyValue(Guid NodeId, string Property, NodePropertyValue? Value);
public sealed record RepeaterItemDiagnostic(int Index, string ItemKey, Guid NodeId, string Property, string Code, string Message);
public sealed record NodeRepeaterResult(Guid? EmptyViewNodeId, IReadOnlyList<IReadOnlyList<RepeaterPropertyValue>>? Items, DataDiagnostic? Diagnostic)
{
    public IReadOnlyList<string> ItemKeys { get; init; } = [];
    public IReadOnlyList<RepeaterItemDiagnostic> ItemDiagnostics { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public long Work { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int? FullPageItemCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public RuntimeCollectionAddress? RuntimeAddress { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> SourceKeys { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> FilteredKeys { get; init; } = [];
    public int SourceCount { get; init; }
    public int FilteredCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectivePageIndex { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<RepeaterItemContext> ItemContexts { get; init; } = [];
    public IReadOnlyList<ExpandedRepeaterNode> TemplateNodes { get; init; } = [];
    public IReadOnlyList<ExpandedRepeaterNode> EmptyViewNodes { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ExpandedRepeaterNode> GroupHeaderNodes { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<RepeaterGroupInfo> Groups { get; init; } = [];
}

public static class NodeRepeaterEvaluator
{
    public static DataDiagnostic? Validate(DocumentStructure document, NodeStructure owner, NodeRepeater config, INodeProfile profile)
        => ValidateCore(document, owner, config, profile, new HashSet<Guid>(), 0);

    private static DataDiagnostic? ValidateCore(DocumentStructure document, NodeStructure owner, NodeRepeater config, INodeProfile profile,
        HashSet<Guid> ancestors, int depth)
    {
        if (depth >= 8 || !ancestors.Add(owner.Id)) return new("INVALID_REPEATER", "Cyclic or excessively deep nested repeater.");
        DataDiagnostic Invalid(string message) => new("INVALID_REPEATER", message);
        if (!profile.IsKnownKind(owner.Kind)) return new("UNSUPPORTED_NODE_KIND", "The current profile does not support the repeater container kind.");
        if (!profile.CanContainChildren(owner.Kind)) return Invalid("A repeater requires a container.");
        if (!document.Datasets.Any(d => d.Id == config.DatasetId)) return new("DATASET_NOT_FOUND", "The repeater dataset does not exist.");
        var roots = new[] { config.TemplateNodeId, config.EmptyViewNodeId }
            .Concat(config.GroupHeaderTemplateNodeId is Guid header ? [header] : Array.Empty<Guid>()).ToArray();
        if (roots.Distinct().Count() != roots.Length || owner.ChildIds.Count != roots.Length || !roots.All(owner.ChildIds.Contains))
            return Invalid("Item template, empty view and optional group header must be distinct, exclusively owned direct children.");
        if (config.GroupHeaderTemplateNodeId is not null && (config.ItemKey is null || config.View?.GroupBy is null))
            return Invalid("A group header requires stable item keys and a GroupBy binding.");
        if (config.Items is null || config.Items.Operation != DataOperation.Value || config.Items.ExpectedType != DataExpectedType.Array ||
            DataBindingEvaluator.Validate(config.Items) is not null || config.Bindings is null || config.Bindings.Count > DataBindingEvaluator.MaxRepeaterBindings)
            return Invalid("A bounded array path and bounded relative bindings are required.");
        if (config.ItemKey is { } key && (string.IsNullOrWhiteSpace(key) || key.Length > DataBindingEvaluator.MaxPropertyLength || key.Any(char.IsControl)))
            return new("INVALID_ITEM_KEY", "An item key must name a nonempty property.");
        if (config.View is not null && config.ItemKey is null)
            return new("INVALID_ITEM_KEY", "Collection views require stable item keys.");
        if (CollectionViewEvaluator.Validate(config.View, document.PrototypeVariables) is { } viewError) return viewError;
        var nodes = document.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        HashSet<Guid>? Subtree(Guid root)
        {
            var visited = new HashSet<Guid>(); var pending = new Stack<Guid>(); pending.Push(root);
            while (pending.TryPop(out var id))
            {
                if (!visited.Add(id) || !nodes.TryGetValue(id, out var node)) return null;
                foreach (var child in node.ChildIds) pending.Push(child);
            }
            return visited;
        }
        var template = Subtree(config.TemplateNodeId); var empty = Subtree(config.EmptyViewNodeId);
        if (template is null || empty is null || template.Overlaps(empty) || template.Contains(owner.Id) || empty.Contains(owner.Id))
            return Invalid("Repeater subtrees must exist without cycles or shared ownership.");
        var owned = template.Concat(empty).ToHashSet();
        if (config.GroupHeaderTemplateNodeId is Guid groupRoot)
        {
            var group = Subtree(groupRoot);
            if (group is null || group.Contains(owner.Id) || group.Overlaps(owned))
                return Invalid("Group header subtree must exist without cycles or shared ownership.");
            owned.UnionWith(group);
        }
        var parents = document.Nodes.SelectMany(n => n.ChildIds).Concat(document.Screens.SelectMany(s => s.ChildIds))
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        foreach (var id in owned)
        {
            if (parents.GetValueOrDefault(id) != 1) return Invalid("Repeater subtrees must have exactly one structural parent.");
        }
        if (document.ComponentDefinitions?.Any(d => d is not null && owned.Contains(d.RootNodeId)) == true)
            return Invalid("Component definitions must live outside repeater subtrees; insert instances for reuse.");
        var targets = new HashSet<(Guid, string)>();
        foreach (var binding in config.Bindings)
        {
            if (binding is null || !template.Contains(binding.NodeId) || string.IsNullOrWhiteSpace(binding.Property) || binding.Property.Length > 256 ||
                !targets.Add((binding.NodeId, binding.Property)) || nodes[binding.NodeId].DataBindings is null || nodes[binding.NodeId].DataBindings.ContainsKey(binding.Property))
                return Invalid("Relative bindings require distinct properties in the template without another data binding.");
            if (NodeDataBindingEvaluator.Validate(document, nodes[binding.NodeId], binding.Property, new NodeDataBinding(config.DatasetId, binding.Binding) { Match = binding.Match }, profile) is { } error)
                return error;
        }
        if (document.ComponentDefinitions is null || document.ComponentInstances is null ||
            document.ComponentDefinitions.Any(d => d is null || d.Parameters is null || d.Slots is null || d.Variants is null || d.Bindings is null) ||
            document.ComponentInstances.Any(i => i is null || i.ParameterOverrides is null || i.SlotContent is null || i.SlotContent.Values.Any(v => v is null)))
            return new("INVALID_REPEATER", "Component contracts are required.");
        // Avoid re-entering this validator through component structure validation.
        if (ComponentValidator.ValidateWithoutRepeaters(new(document, document.ComponentDefinitions, document.ComponentInstances, document.Tokens, document.Assets.Select(a => a.Id).ToArray()), profile).FirstOrDefault() is { } componentError)
            return new(componentError.Code, componentError.Message) { ComponentError = componentError };
        foreach (var root in roots)
        {
            var expanded = RepeaterComponentExpansion.Expand(document, root);
            if (expanded.Diagnostic is { } expansionError) return expansionError;
            foreach (var nested in expanded.Nodes.Select(n => nodes[n.SourceNodeId]).Where(n => n.Repeater is not null).DistinctBy(n => n.Id))
            {
                if (ValidateCore(document, nested, nested.Repeater!, profile, new HashSet<Guid>(ancestors), depth + 1) is { } nestedError)
                    return nestedError;
            }
            if (root != config.TemplateNodeId) continue;
            foreach (var binding in config.Bindings)
            {
                var target = BindingTarget(expanded.Nodes, binding.NodeId);
                if (target is null) return Invalid("A relative binding must address a visible expanded template node.");
                if (NodeDataBindingEvaluator.Validate(document, nodes[binding.NodeId] with { Kind = target.Kind }, binding.Property,
                    new NodeDataBinding(config.DatasetId, binding.Binding) { Match = binding.Match }, profile) is { } error) return error;
            }
        }
        return null;
    }

    public static NodeRepeaterResult Evaluate(DocumentStructure document, NodeStructure owner, NodeRepeater config, INodeProfile profile,
        Func<Guid, PrototypeValue>? variableValue = null, long budget = DataBindingEvaluator.MaxRepeaterWork, RepeaterItemContext? parent = null,
        int? displayLimit = null, int? sampleIndex = null)
    {
        NodeRepeaterResult Error(DataDiagnostic error) => new(null, null, error);
        if (Validate(document, owner, config, profile) is { } invalid) return Error(invalid);
        if (config.UseParentItem) return Error(new("PARENT_ITEM_REQUIRED", "Evaluate the nested repeater in a parent record occurrence."));
        using var json = JsonDocument.Parse(document.Datasets.Single(d => d.Id == config.DatasetId).FixtureJson);
        return Evaluate(document, owner, config, profile, json.RootElement, parent, budget, variableValue, displayLimit, sampleIndex);
    }

    public static NodeRepeaterResult Evaluate(DocumentStructure document, NodeStructure owner, NodeRepeater config,
        INodeProfile profile, JsonElement data, RepeaterItemContext? parent = null, long budget = DataBindingEvaluator.MaxRepeaterWork, Func<Guid, PrototypeValue>? variableValue = null,
        int? displayLimit = null, int? sampleIndex = null)
    {
        NodeRepeaterResult Error(DataDiagnostic error) => new(null, null, error);
        if (Validate(document, owner, config, profile) is { } invalid) return Error(invalid);
        if (config.UseParentItem && parent is null) return Error(new("PARENT_ITEM_REQUIRED", "A parent record occurrence is required."));
        var array = DataBindingEvaluator.Evaluate(config.UseParentItem ? parent!.Item : data, config.Items);
        if (array.Diagnostic is { } error) return Error(DataError(error));
        var count = array.Value!.Value.GetArrayLength();
        var template = RepeaterComponentExpansion.Expand(document, config.TemplateNodeId).Nodes;
        var empty = RepeaterComponentExpansion.Expand(document, config.EmptyViewNodeId).Nodes;
        var groupHeader = config.GroupHeaderTemplateNodeId is Guid groupRoot ? RepeaterComponentExpansion.Expand(document, groupRoot).Nodes : [];
        var work = (long)config.Items.Path.Count + 1 + (config.ItemKey is null ? 0 : count);
        if (count > DataBindingEvaluator.MaxRepeaterItems || work > budget)
            return Error(new("DATA_REPEATER_LIMIT", "Repeater source exceeds the shared work budget."));
        var runtimeAddress = RuntimeCollectionAddress.From(config, parent);
        var keys = new List<string>(count);
        var contexts = new List<RepeaterItemContext>(count);
        var uniqueKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array.Value.Value.EnumerateArray())
        {
            if (config.ItemKey is { } field)
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(field, out var raw) || CanonicalKey(raw) is not { } key)
                    return Error(new("INVALID_ITEM_KEY", "Each record must have a nonempty string or decimal number in its key field."));
                if (!uniqueKeys.Add(key))
                    return Error(new("DUPLICATE_ITEM_KEY", "Record keys must be unique within the repeater."));
                keys.Add(key);
            }
            var keyValue = config.ItemKey is null ? "i:" + contexts.Count.ToString(CultureInfo.InvariantCulture) : keys[^1];
            contexts.Add(new(item.Clone(), keyValue, contexts.Count, count, parent)
            {
                RuntimeAddress = runtimeAddress is null ? null : new(runtimeAddress, keyValue)
            });
        }
        var view = CollectionViewEvaluator.Evaluate(contexts, config.View, document.PrototypeVariables, budget - work, variableValue);
        if (view.Diagnostic is { } viewError) return Error(viewError);
        IReadOnlyList<RepeaterItemContext> displayed = sampleIndex is int sample && view.Items.Count > 0
            ? [view.Items[Math.Clamp(sample, 0, view.Items.Count - 1)]]
            : displayLimit is int limit ? view.Items.Take(Math.Max(1, limit)).ToArray() : view.Items;
        var displayedGroups = displayed.Select(item => item.GroupKey).Where(key => key is not null).Distinct().Count();
        work += view.Work + (view.Items.Count == 0 ? empty.Count : (long)displayed.Count *
            (template.Count + config.Bindings.Sum(b => (long)b.Binding.Path.Count + 1 + (b.Match?.Cases.Length ?? 0)))) +
            (long)displayedGroups * groupHeader.Count;
        if (work > budget)
            return Error(new("DATA_REPEATER_LIMIT", "Expanded template nodes and all relative paths exceed the shared work budget."));
        var tokens = new FigVam.Domain.Tokens.DesignTokenResolver(document.Tokens);
        var bindingTargets = config.Bindings.Select(binding => BindingTarget(template, binding.NodeId)!.Kind).ToArray();
        var output = new List<IReadOnlyList<RepeaterPropertyValue>>(displayed.Count);
        var itemDiagnostics = new List<RepeaterItemDiagnostic>();
        foreach (var context in displayed)
        {
            var item = context.Item;
            var values = new List<RepeaterPropertyValue>();
            for (var bindingIndex = 0; bindingIndex < config.Bindings.Count; bindingIndex++)
            {
                var binding = config.Bindings[bindingIndex];
                var result = NodeDataBindingEvaluator.EvaluateValue(document, bindingTargets[bindingIndex],
                    binding.Property, binding.Binding, profile, item, tokens, binding.Match);
                if (result.Diagnostic is { } diagnostic)
                {
                    itemDiagnostics.Add(new(output.Count, context.Key, binding.NodeId, binding.Property, diagnostic.Code, diagnostic.Message));
                    continue; // An omitted override retains the expanded template value.
                }
                values.Add(new(binding.NodeId, binding.Property, result.Value));
            }
            output.Add(values);
        }
        return new(view.Items.Count == 0 ? config.EmptyViewNodeId : null, output, null)
        {
            Work = work,
            RuntimeAddress = runtimeAddress,
            ItemDiagnostics = itemDiagnostics,
            ItemKeys = config.ItemKey is null ? [] : displayed.Select(item => item.Key).ToArray(),
            ItemContexts = displayed,
            FullPageItemCount = displayLimit is not null || sampleIndex is not null ? view.Items.Count : null,
            SourceKeys = contexts.Select(item => item.Key).ToArray(),
            FilteredKeys = view.FilteredKeys,
            SourceCount = count,
            FilteredCount = view.FilteredCount,
            EffectivePageIndex = view.PageIndex,
            TemplateNodes = view.Items.Count == 0 ? [] : template,
            EmptyViewNodes = view.Items.Count == 0 ? empty : [],
            GroupHeaderNodes = groupHeader,
            Groups = view.Groups
        };
    }

    internal static string? CanonicalKey(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String when value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) &&
            text.Length <= DataBindingEvaluator.MaxPropertyLength && !text.Any(char.IsControl) => "s:" + text,
        JsonValueKind.Number when value.TryGetDecimal(out var number) => "n:" + number.ToString("G29", CultureInfo.InvariantCulture),
        _ => null
    };

    private static DataDiagnostic DataError(DataDiagnostic error) => new("DATA_" + error.Code.Replace('-', '_').ToUpperInvariant(), error.Message);

    internal static ExpandedRepeaterNode? BindingTarget(IReadOnlyList<ExpandedRepeaterNode> nodes, Guid id)
        => nodes.FirstOrDefault(n => n.BindingNodeId == id || n.InstancePath.Count == 0 && n.SourceNodeId == id)
            ?? nodes.FirstOrDefault(n => n.SourceNodeId == id);
}
