using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

// A revision-local dependency projection, not a second component model.
// Keys are derived from authored dependency content, so unrelated screen
// changes do not invalidate already rendered component visuals.
internal sealed class ComponentCatalogIndex
{
    private readonly DocumentStructure document;
    private readonly HashSet<Guid> tabHeaders;
    private readonly DocumentReadModel model;
    private readonly Dictionary<Guid, ComponentInstance> instances;
    private readonly Dictionary<Guid, List<string>> resourceHashesByOwner = [];
    private readonly Dictionary<Guid, string> fingerprints = [];
    private readonly Dictionary<Guid, string> nodeHashes = [];
    private readonly Dictionary<Guid, string> instanceHashes = [];
    private readonly Dictionary<Guid, string> assetHashes;
    private readonly string commonHash;
    private readonly string dataHash;
    private readonly object gate = new();

    internal ComponentCatalogIndex(DocumentStructure document, DocumentReadModel model)
    {
        this.document = document;
        this.model = model;
        tabHeaders = document.Nodes.SelectMany(n => TabControlDocument.TemplateDependencies(n.TabControl)).ToHashSet();
        instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        assetHashes = document.Assets.ToDictionary(a => a.Id, a => Hash(a));
        commonHash = Hash(new { document.Profile, document.Fonts,
            FontAssets = document.Fonts.SelectMany(f => f.Faces).Select(f => f.AssetId is Guid id ? assetHashes.GetValueOrDefault(id) : null).ToArray() });
        dataHash = Hash(new { document.Datasets, document.Assets, document.Tokens, document.Styles });
        var dependencies = new DesignResourceDependencies(document);
        foreach (var token in document.Tokens) Register("token", token.Id, Hash(token));
        foreach (var style in document.Styles) Register("style", style.Id, Hash(style));
        foreach (var asset in document.Assets) Register("asset", asset.Id, assetHashes[asset.Id]);

        void Register(string kind, Guid resourceId, string hash)
        {
            foreach (var (_, ownerId) in dependencies.AffectedOwners(kind, resourceId))
            {
                if (!resourceHashesByOwner.TryGetValue(ownerId, out var hashes)) resourceHashesByOwner[ownerId] = hashes = [];
                hashes.Add(hash);
            }
        }
    }

    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    public string? TemplateKind(ComponentDefinition definition) => definition.ControlTemplate?.ControlKind ?? (tabHeaders.Contains(definition.Id) ? "TabControl" : null);

    public string VisualKey(ComponentDefinition definition)
    {
        lock (gate) return Fingerprint(definition, []);
    }

    private string Fingerprint(ComponentDefinition definition, HashSet<Guid> path)
    {
        if (fingerprints.TryGetValue(definition.Id, out var known)) return known;
        if (!path.Add(definition.Id)) return "cycle";
        var parts = new List<string> { commonHash, Hash(definition), TemplateKind(definition) ?? "ordinary" };
        if (TemplateKind(definition) is not null && ComponentVisualProjection.DemoAssignment(document, definition.Id) is { } assignment)
            parts.Add(Hash(assignment.ContextBindings));
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(definition.RootNodeId);
        AddOwner(definition.Id);
        foreach (var parameter in definition.Parameters) AddValue(parameter.DefaultValue);
        foreach (var variant in definition.Variants)
        {
            AddOwner(variant.Id);
            foreach (var value in variant.ParameterChanges.Values) AddValue(value);
        }
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id) || !model.NodesById.TryGetValue(id, out var node)) continue;
            if (!nodeHashes.TryGetValue(id, out var hash)) nodeHashes[id] = hash = Hash(node);
            parts.Add(hash);
            AddOwner(id);
            if (node.DataBindings.Count > 0 || node.Repeater is not null) parts.Add(dataHash);
            foreach (var value in node.Properties.Values.OfType<NodeAssetValue>()) AddAsset(value.AssetId);
            if (instances.TryGetValue(id, out var instance))
            {
                if (!instanceHashes.TryGetValue(id, out var instanceHash)) instanceHashes[id] = instanceHash = Hash(instance);
                parts.Add(instanceHash);
                AddDefinition(instance.DefinitionId);
                foreach (var value in instance.ParameterOverrides.Values) AddValue(value);
            }
            foreach (var dependency in TabControlDocument.TemplateDependencies(node.TabControl).Concat(ControlTemplateDocument.Dependencies(node.ControlTemplate)))
                AddDefinition(dependency);
            foreach (var tab in node.TabControl?.Tabs ?? [])
            {
                AddOwner(tab.ContentNodeId);
                foreach (var value in tab.HeaderParameters?.Values ?? Enumerable.Empty<ComponentValue>()) AddValue(value);
            }
            if (node.ControlTemplate is { } template)
                foreach (var use in template.PartTemplates.Values.Prepend(template.Full))
                    foreach (var value in use.ParameterOverrides.Values) AddValue(value);
            foreach (var child in node.ChildIds) pending.Push(child);
        }
        path.Remove(definition.Id);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts.Distinct().Order(StringComparer.Ordinal)))));
        fingerprints[definition.Id] = key;
        return key;

        void AddDefinition(Guid id)
        {
            if (model.ComponentsById.TryGetValue(id, out var dependency)) parts.Add(Fingerprint(dependency, path));
        }
        void AddOwner(Guid id)
        {
            if (resourceHashesByOwner.TryGetValue(id, out var hashes)) parts.AddRange(hashes);
        }
        void AddAsset(Guid id)
        {
            if (assetHashes.TryGetValue(id, out var hash)) parts.Add(hash);
        }
        void AddValue(ComponentValue value)
        {
            if (value is ComponentAsset asset) AddAsset(asset.AssetId);
        }
    }
}
