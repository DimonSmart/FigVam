using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

internal static class ScreenLayoutPreview
{
    public static DocumentStructure Project(DocumentStructure document, ScreenStructure screen, ScreenVariant? variant,
        Guid? datasetId, INodeProfile profile, Dictionary<Guid, Dictionary<string, NodePropertyValue>> overrides,
        List<LayoutDiagnostic> diagnostics, TokenTheme theme = TokenTheme.Light,
        Action<Guid, string, PreviewPropertyOrigin>? propertyOrigin = null, ScreenVariant? breakpoint = null)
    {
        var nodes = document.Nodes.ToLookup(node => node.Id);
        var visited = new HashSet<Guid>();
        var cleared = new Dictionary<Guid, HashSet<string>>();
        var pending = new Stack<Guid>(screen.ChildIds);
        var styles = new DesignStyleResolver(document, profile);
        var breakpointKeys = (breakpoint?.Overrides ?? []).Select(o => (o.NodeId, o.Property)).ToHashSet();
        var variants = ResponsiveScreen.Merge(variant, breakpoint).GroupBy(change => change.NodeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyDictionary<string, NodePropertyValue>)group.ToDictionary(
                change => change.Property, change => change.Value, StringComparer.Ordinal));

        var styleBindingTargets = document.Nodes.Where(n => n.Repeater is not null)
            .SelectMany(n => n.Repeater!.Bindings)
            .Where(b => b.Property is "textStyle" or "borderStyle" or "typography")
            .Select(b => b.NodeId).ToHashSet();

        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id) || nodes[id].FirstOrDefault() is not { } node)
                continue;
            foreach (var child in node.ChildIds)
                pending.Push(child);
            var variantFields = variants.GetValueOrDefault(id);
            // Keep authored values in occurrence templates until relative bindings are applied.
            var boundStyle = styleBindingTargets.Contains(id);
            foreach (var (property, binding) in node.DataBindings)
            {
                var evaluated = NodeDataBindingEvaluator.Evaluate(document, node, property,
                    datasetId is { } selected ? binding with { DatasetId = selected } : binding, profile);
                if (evaluated.Value is { } value)
                    Set(id, property, value, new("dataBinding", datasetId ?? binding.DatasetId,
                        property, Detail: DescribeBinding(binding.Binding)));
                if (evaluated.Diagnostic is null && evaluated.Value is null)
                {
                    if (!cleared.TryGetValue(id, out var fieldsToClear)) cleared.Add(id, fieldsToClear = []);
                    fieldsToClear.Add(property);
                    propertyOrigin?.Invoke(id, property, new("dataBinding", datasetId ?? binding.DatasetId, property, Detail: "match=none"));
                }
                if (evaluated.Diagnostic is { } error)
                    diagnostics.Add(new(error.Code, id, property, error.Message));
            }
            var fields = variantFields?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)
                ?? new Dictionary<string, NodePropertyValue>(StringComparer.Ordinal);
            if (overrides.TryGetValue(id, out var dataFields))
                foreach (var (property, value) in dataFields)
                    fields[property] = value;
            try
            {
                if (boundStyle)
                {
                    foreach (var (property, value) in fields)
                        Set(id, property, value, FieldOrigin(id, property, value, variantFields));
                }
                else if (node.Properties.ContainsKey("textStyle") || node.Properties.ContainsKey("borderStyle") ||
                    node.Properties.ContainsKey("typography") || fields.Count > 0)
                {
                    foreach (var (property, value) in styles.EffectiveNode(node, theme, fields,
                        (name, origin) =>
                        {
                            propertyOrigin?.Invoke(id, name, origin);
                            if (origin.Detail?.Contains("input=screenVariant", StringComparison.Ordinal) == true)
                                propertyOrigin?.Invoke(id, name, LayerOrigin(id, origin.Name ?? name, origin.Detail));
                        }, variantFields?.Keys.ToHashSet(StringComparer.Ordinal)))
                        Set(id, property, value);
                    // Preserve reference properties themselves, not just resolved style fields.
                    foreach (var (property, value) in fields.Where(p => p.Value is NodeStyleValue))
                        Set(id, property, value, FieldOrigin(id, property, value, variantFields));
                    foreach (var (property, value) in fields.Where(p => p.Value is not NodeStyleValue && p.Key is not ("typography" or "textStyle" or "borderStyle")))
                        if (variantFields?.ContainsKey(property) == true)
                            propertyOrigin?.Invoke(id, property, LayerOrigin(id, property));
                }
            }
            catch (DesignStyleException error)
            {
                diagnostics.Add(new(error.Code, id, error.Field, error.Message));
            }
        }

        foreach (var (nodeId, properties) in cleared)
            if (overrides.TryGetValue(nodeId, out var fields))
                foreach (var property in properties) fields.Remove(property);

        return document with
        {
            Nodes = document.Nodes.Select(node =>
            {
                var properties = overrides.TryGetValue(node.Id, out var values) ? node.Properties.SetItems(values) : node.Properties;
                if (cleared.TryGetValue(node.Id, out var removed)) properties = properties.RemoveRange(removed);
                return ReferenceEquals(properties, node.Properties) ? node : node with { Properties = properties };
            }).ToArray()
        };

        PreviewPropertyOrigin FieldOrigin(Guid nodeId, string property, NodePropertyValue value,
            IReadOnlyDictionary<string, NodePropertyValue>? variantFields) => variantFields?.ContainsKey(property) == true
            ? LayerOrigin(nodeId, property)
            : overrides.TryGetValue(nodeId, out var fields) && fields.ContainsKey(property)
                ? new("layoutOverride", nodeId, property)
                : value is NodeTokenValue token ? new("designToken", token.TokenId, property, Detail: $"theme={theme}")
                : new("authored", nodeId, property);

        PreviewPropertyOrigin LayerOrigin(Guid nodeId, string property, string? detail = null) =>
            breakpointKeys.Contains((nodeId, property))
                ? new("screenBreakpoint", breakpoint!.Id, property, Detail: detail)
                : new("screenVariant", (variant ?? breakpoint)!.Id, property, Detail: detail);

        string DescribeBinding(DataBinding binding) =>
            $"operation={binding.Operation}; path={string.Join('.', binding.Path.Select(segment => segment switch
            {
                DataProperty property => property.Name,
                DataIndex index => $"[{index.Index}]",
                _ => "?"
            }))}";

        void Set(Guid id, string property, NodePropertyValue value, PreviewPropertyOrigin? origin = null)
        {
            if (!overrides.TryGetValue(id, out var properties))
                overrides.Add(id, properties = new(StringComparer.Ordinal));
            properties[property] = value;
            if (origin is not null) propertyOrigin?.Invoke(id, property, origin);
        }
    }
}
