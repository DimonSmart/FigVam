using System.Text.Json;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

public sealed record PackageFixtureReference(Guid DatasetId, IReadOnlyList<DataPathSegment> Path, NodePropertyValue Value);
public sealed record PackageFixtureDiagnostic(Guid OwnerId, Guid? DatasetId, string Code, string Message);
public sealed record PackageFixtureScan(IReadOnlyList<PackageFixtureReference> References, IReadOnlyList<PackageFixtureDiagnostic> Diagnostics);

// A resource reference in a fixture is meaningful only at a path consumed by
// a typed node property binding. Arbitrary business record IDs are not references.
public static class ComponentPackageFixtureReferences
{
    private const int MaxWork = 1_000_000;
    private sealed record RelativeBinding(string Kind, string Property, DataBinding Binding, bool Parent = false);
    private sealed record RepeaterScope(NodeRepeater Config, IReadOnlyList<RelativeBinding> Bindings, IReadOnlyList<Guid> Nested);

    public static PackageFixtureScan Scan(DocumentStructure document, IReadOnlySet<Guid> selectedNodes,
        IReadOnlySet<Guid> selectedDatasets, INodeProfile profile)
    {
        var references = new List<PackageFixtureReference>();
        var diagnostics = new List<PackageFixtureDiagnostic>();
        var unique = new HashSet<(Guid Dataset, string Path, NodePropertyValue Value)>();
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var selected = document.Nodes.Where(n => selectedNodes.Contains(n.Id)).ToArray();
        var tokens = new DesignTokenResolver(document.Tokens);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var parameterAssets = document.ComponentInstances.Where(i => selectedNodes.Contains(i.NodeId))
            .ToDictionary(i => i.NodeId, i => nodes[i.NodeId].PrototypeBindings
                .Where(b => ComponentParameterDataBindings.TryParse(b.Key, out var parameterId) &&
                    definitions[i.DefinitionId].Parameters.Any(p => p.Id == parameterId && p.Type == ComponentParameterType.Asset))
                .ToArray());
        var coveredItemBindings = new HashSet<(Guid Owner, string Key)>();
        var scopes = new Dictionary<Guid, RepeaterScope>();
        var work = 0;
        bool Charge(int amount) => (work += amount) <= MaxWork;

        bool IsResourceBinding(string kind, string property, DataBinding binding) =>
            binding.Operation == DataOperation.Value && (property == "fontFamily" ||
                binding.ExpectedType == DataExpectedType.Object && profile.GetProperty(kind, property) is { } definition &&
                (definition.TokenType is not null || definition.Type is NodePropertyType.Asset or NodePropertyType.StyleReference));

        foreach (var owner in selected.Where(n => n.Repeater is not null))
        {
            var config = owner.Repeater!;
            var expanded = RepeaterComponentExpansion.Expand(document, config.TemplateNodeId);
            if (expanded.Diagnostic is { } error)
            {
                diagnostics.Add(new(owner.Id, config.DatasetId, error.Code, error.Message));
                continue;
            }
            if (!Charge(expanded.Nodes.Count + 1)) return Limit(config.DatasetId);
            var bindings = config.Bindings.Where(b => b.Match is null).Select(b => new RelativeBinding(
                NodeRepeaterEvaluator.BindingTarget(expanded.Nodes, b.NodeId)!.Kind, b.Property, b.Binding))
                .Where(b => IsResourceBinding(b.Kind, b.Property, b.Binding)).ToList();
            foreach (var instanceId in expanded.Nodes.SelectMany(n => n.InstancePath).Distinct())
                if (parameterAssets.TryGetValue(instanceId, out var assets))
                    foreach (var (key, expression) in assets)
                        if (expression is BehaviorItemReference item)
                        {
                            coveredItemBindings.Add((instanceId, key));
                            if (item.Parent && !config.UseParentItem)
                                diagnostics.Add(new(instanceId, config.DatasetId, "PACKAGE_EXTERNAL_REPEATER_CONTEXT",
                                    "Parent asset parameter requires a transferable parent-record context."));
                            else bindings.Add(new("Image", "asset", item.Binding, item.Parent));
                        }
            var nested = expanded.Nodes.Select(n => n.SourceNodeId).Distinct()
                .Where(id => nodes[id].Repeater is { UseParentItem: true }).ToArray();
            scopes[owner.Id] = new(config, bindings, nested);
        }
        foreach (var (instance, assets) in parameterAssets)
            foreach (var (key, expression) in assets)
                if (expression is BehaviorItemReference && !coveredItemBindings.Contains((instance, key)))
                    diagnostics.Add(new(instance, null, "PACKAGE_EXTERNAL_REPEATER_CONTEXT",
                        "Asset parameter binding needs a collection record context inside the selected closure."));
        var reachable = new HashSet<Guid>();
        var pending = new Stack<Guid>(scopes.Where(p => !p.Value.Config.UseParentItem).Select(p => p.Key));
        while (pending.TryPop(out var id))
            if (reachable.Add(id) && scopes.TryGetValue(id, out var scope))
                foreach (var nested in scope.Nested) pending.Push(nested);
        foreach (var (id, scope) in scopes)
            if (!reachable.Contains(id) && scope.Bindings.Count > 0)
                diagnostics.Add(new(id, scope.Config.DatasetId, "PACKAGE_EXTERNAL_REPEATER_CONTEXT",
                    "A resource-bound nested repeater needs a parent record context inside the selected closure."));
        if (diagnostics.Count != 0) return new(references, diagnostics);

        var direct = selected.SelectMany(n => n.DataBindings.Where(b => b.Value.Match is null && IsResourceBinding(n.Kind, b.Key, b.Value.Binding))
            .Select(b => (Owner: n.Id, Kind: n.Kind, Property: b.Key, Binding: b.Value.Binding))).ToArray();
        // Runtime dataset selection can substitute any included local fixture. Inspect
        // all rows, including filtered/paged-out rows that can become visible later.
        foreach (var dataset in document.Datasets.Where(d => selectedDatasets.Contains(d.Id)))
        {
            using var json = JsonDocument.Parse(dataset.FixtureJson);
            var root = json.RootElement;
            foreach (var (owner, assets) in parameterAssets)
                foreach (var (_, expression) in assets)
                    if (expression is BehaviorDatasetReference data && data.DatasetId == dataset.Id &&
                        !Inspect(owner, dataset.Id, root, [], "Image", "asset", data.Binding))
                        return Limit(dataset.Id);
            foreach (var b in direct)
                if (!Inspect(b.Owner, dataset.Id, root, [], b.Kind, b.Property, b.Binding))
                    return Limit(dataset.Id);
            foreach (var (id, scope) in scopes)
                if (!scope.Config.UseParentItem && !Walk(id, dataset.Id, root, [], 0))
                    return Limit(dataset.Id);
        }
        return new(references, diagnostics);

        PackageFixtureScan Limit(Guid dataset) => new([], [new(document.Id, dataset, "PACKAGE_FIXTURE_LIMIT",
            "Resource binding analysis exceeds the portable fixture work limit.")]);

        bool Walk(Guid owner, Guid dataset, JsonElement context, IReadOnlyList<DataPathSegment> prefix, int depth)
        {
            if (!scopes.TryGetValue(owner, out var scope)) return true;
            if (depth > DocumentStructureLimits.MaxTreeDepth || !Charge(scope.Config.Items.Path.Count + 1)) return false;
            if (DataBindingEvaluator.Evaluate(context, scope.Config.Items with { ExpectedType = DataExpectedType.Array }).Value is not { } items ||
                items.ValueKind != JsonValueKind.Array) return true;
            var index = 0;
            foreach (var item in items.EnumerateArray())
            {
                if (!Charge(1)) return false;
                DataPathSegment[] path = [.. prefix, .. scope.Config.Items.Path, new DataIndex(index++)];
                foreach (var b in scope.Bindings)
                    if (!Inspect(owner, dataset, b.Parent ? context : item, b.Parent ? prefix : path, b.Kind, b.Property, b.Binding)) return false;
                foreach (var child in scope.Nested)
                    if (!Walk(child, dataset, item, path, depth + 1)) return false;
            }
            return true;
        }

        bool Inspect(Guid owner, Guid dataset, JsonElement context, IReadOnlyList<DataPathSegment> prefix,
            string kind, string property, DataBinding binding)
        {
            if (!Charge(binding.Path.Count + 1)) return false;
            if (DataBindingEvaluator.Evaluate(context, binding).Value is not { } raw) return true;
            var definition = profile.GetProperty(kind, property)!;
            var evaluated = NodeDataBindingEvaluator.EvaluateValue(document, kind, property, binding, profile, context, tokens);
            var key = evaluated.Value switch
            {
                NodeAssetValue => "assetId",
                NodeTokenValue => "tokenId",
                NodeStyleValue => "styleId",
                _ when raw.ValueKind == JsonValueKind.Object =>
                    definition.TokenType is not null && raw.TryGetProperty("tokenId", out var token) &&
                        token.ValueKind == JsonValueKind.String && token.TryGetGuid(out _) ? "tokenId"
                    : definition.Type == NodePropertyType.Asset ? "assetId"
                    : definition.Type == NodePropertyType.StyleReference ? "styleId" : null,
                _ => null
            };
            if (evaluated.Value is not (NodeAssetValue or NodeTokenValue or NodeStyleValue) &&
                !(property == "fontFamily" && evaluated.Value is NodeStringValue))
            {
                // A well-formed but unresolved resource ID cannot safely be left
                // behind: it might accidentally resolve in the receiving document.
                if (key is not null && raw.TryGetProperty(key, out var field) &&
                    field.ValueKind == JsonValueKind.String && field.TryGetGuid(out _))
                    diagnostics.Add(new(owner, dataset, "PACKAGE_INVALID_FIXTURE_REFERENCE",
                        "A resource-valued binding contains an invalid or unresolved reference."));
                return true;
            }
            DataPathSegment[] path = key is null ? [.. prefix, .. binding.Path] : [.. prefix, .. binding.Path, new DataProperty(key)];
            var pathKey = string.Join("/", path.Select(p => p switch
            {
                DataProperty prop => "p:" + prop.Name.Replace("~", "~0").Replace("/", "~1"),
                DataIndex i => "i:" + i.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => throw new InvalidOperationException("Unexpected path segment.")
            }));
            if (unique.Add((dataset, pathKey, evaluated.Value!)))
                references.Add(new(dataset, path, evaluated.Value!));
            return true;
        }
    }
}
