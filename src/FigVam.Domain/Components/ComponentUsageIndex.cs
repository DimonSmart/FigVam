using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public sealed record ComponentUsageReference(string UsageKey, Guid DefinitionId, string Kind, Guid NodeId,
    string NodeName, Guid? PageId, string? PageName, Guid? ScreenId, string? ScreenName,
    Guid? OwnerComponentId, string? OwnerComponentName, Guid? VariantId, string? VariantName,
    string? TargetKey, string? TargetName, Guid? CollectionId, string? CollectionName,
    IReadOnlyList<Guid> Chain);

// A revision-local reverse index of authored references. Runtime occurrences are not references.
public sealed class ComponentUsageIndex
{
    private sealed record Owner(ComponentDefinition Definition, Owner? Parent);
    private sealed record Location(PageStructure? Page, ScreenStructure Screen, Owner? Owner,
        string? CollectionKind, NodeStructure? Collection);
    private sealed record Entry(ComponentUsageReference Reference, ImmutableArray<Guid> Owners,
        ImmutableHashSet<Guid> Parameters, ImmutableHashSet<Guid> Variants, ImmutableHashSet<Guid> Slots, ImmutableHashSet<Guid> Roles);

    private static readonly ConditionalWeakTable<DocumentStructure, ComponentUsageIndex> Indexes = new();
    public static ComponentUsageIndex For(DocumentStructure document) => Indexes.GetValue(document, d => new(d));
    private readonly Dictionary<Guid, ImmutableArray<Entry>> incoming;
    private readonly Dictionary<Guid, ComponentInstance> instances;
    public ComponentInstance? FindInstance(Guid nodeId) => instances.GetValueOrDefault(nodeId);

    private ComponentUsageIndex(DocumentStructure document)
    {
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var roots = document.ComponentDefinitions.ToLookup(d => d.RootNodeId);
        instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var pages = document.Pages.SelectMany(p => p.ScreenIds.Select(s => (Screen: s, Page: p)))
            .ToDictionary(p => p.Screen, p => p.Page);
        var screenNames = document.Screens.Select((s, i) => (s.Id, Name: s.Name ?? $"Screen {i + 1}")).ToDictionary(s => s.Id, s => s.Name);
        var entries = new List<Entry>();
        var visited = new HashSet<Guid>();

        void Add(Guid definitionId, string kind, Guid nodeId, Location? location, Guid? variantId = null,
            string? targetKey = null, string? targetName = null, IEnumerable<Guid>? parameters = null,
            IEnumerable<Guid>? variants = null, IEnumerable<Guid>? slots = null, IEnumerable<Guid>? roles = null)
        {
            var node = nodes.GetValueOrDefault(nodeId);
            var definition = definitions.GetValueOrDefault(definitionId);
            var owners = ImmutableArray.CreateBuilder<Guid>();
            for (var owner = location?.Owner; owner is not null; owner = owner.Parent)
                owners.Add(owner.Definition.Id);
            var key = kind is "Instance" or "NestedInstance" or "CollectionItem" or "CollectionGroupHeader" or "CollectionEmptyView"
                ? $"instance:{nodeId:D}" : $"{kind}:{nodeId:D}:{targetKey ?? ""}";
            var reference = new ComponentUsageReference(key, definitionId, kind, nodeId,
                node is null || string.IsNullOrWhiteSpace(node.Name) ? definition?.Name ?? node?.Kind ?? "Component instance" : node.Name,
                location?.Page?.Id, location?.Page?.Name, location?.Screen.Id, location is null ? null : screenNames[location.Screen.Id],
                location?.Owner?.Definition.Id, location?.Owner?.Definition.Name, variantId,
                definition?.Variants.FirstOrDefault(v => v.Id == variantId)?.Name, targetKey, targetName,
                location?.Collection?.Id, location?.Collection is { } collection
                    ? string.IsNullOrWhiteSpace(collection.Name) ? collection.Kind : collection.Name : null, []);
            entries.Add(new(reference, owners.ToImmutable(), (parameters ?? []).ToImmutableHashSet(),
                (variants ?? []).ToImmutableHashSet(), (slots ?? []).ToImmutableHashSet(), (roles ?? []).ToImmutableHashSet()));
        }

        void AddInstance(ComponentInstance instance, Location? location)
        {
            Add(instance.DefinitionId, location?.CollectionKind ?? (location?.Owner is null ? "Instance" : "NestedInstance"),
                instance.NodeId, location, instance.VariantId, parameters: instance.ParameterOverrides.Keys.Concat(nodes.TryGetValue(instance.NodeId, out var anchor)
                    ? anchor.PrototypeBindings.Keys.Where(k => ComponentParameterDataBindings.TryParse(k, out _)).Select(k => Guid.Parse(k[ComponentParameterDataBindings.Prefix.Length..])) : []),
                variants: instance.VariantId is Guid variant ? [variant] : [],
                slots: instance.SlotContent.Where(s => s.Value.Count != 0).Select(s => s.Key));
        }

        void AddTemplates(NodeStructure node, Location? location)
        {
            void Assignment(ControlTemplateAssignment assignment, string kind, string? key, string? name,
                IEnumerable<Guid> overrides)
                => Add(assignment.DefinitionId, kind, node.Id, location, targetKey: key, targetName: name,
                    parameters: assignment.ContextBindings.Keys.Concat(overrides),
                    variants: assignment.StateVariants.Select(v => v.VariantId),
                    slots: kind == "ControlFullTemplate" && definitions.TryGetValue(assignment.DefinitionId, out var templateDefinition)
                        ? templateDefinition.Slots.Where(slot =>
                            ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == node.Kind)?.ContentSlots
                                .Any(s => s.Name == slot.Name && s.MinimumCount > 0) == true ||
                            node.ChildIds.Any(id => nodes.TryGetValue(id, out var child) &&
                                ((child.Properties.GetValueOrDefault("controlSlot") as NodeStringValue)?.Value ?? "Content") == slot.Name))
                            .Select(s => s.Id) : [],
                    roles: definitions.TryGetValue(assignment.DefinitionId, out var roleDefinition) && roleDefinition.ControlTemplate is { } metadata
                        ? metadata.Roles.Where(pair => kind == "ControlPartTemplate" ? pair.Value == key : kind == "ControlFullTemplate"
                            ? node.ControlTemplate?.PartTemplates.ContainsKey(pair.Value) != true : pair.Value == "Header").Select(pair => pair.Key) : []);

            if (node.TabControl is { } tabs)
            {
                Assignment(tabs.HeaderTemplate, "TabHeaderTemplate", null, null,
                    tabs.Tabs.Where(t => t.HeaderTemplate is null).SelectMany(t => t.HeaderParameters?.Keys ?? []));
                foreach (var tab in tabs.Tabs)
                    if (tab.HeaderTemplate is { } header)
                        Assignment(header, "TabItemTemplate", tab.ContentNodeId.ToString("D"), tab.Title,
                            tab.HeaderParameters?.Keys ?? []);
            }
            if (node.ControlTemplate is { } template)
            {
                Assignment(template.Full.Assignment, "ControlFullTemplate", null, node.Kind, template.Full.ParameterOverrides.Keys);
                foreach (var (role, part) in template.PartTemplates)
                    Assignment(part.Assignment, "ControlPartTemplate", role, role, part.ParameterOverrides.Keys);
            }
        }

        var pending = new Stack<(Guid Id, Location Location)>();
        foreach (var screen in document.Screens)
        {
            var initial = new Location(pages.GetValueOrDefault(screen.Id), screen, null, null, null);
            foreach (var child in screen.ChildIds) pending.Push((child, initial));
            while (pending.TryPop(out var item))
            {
                if (!visited.Add(item.Id) || !nodes.TryGetValue(item.Id, out var node)) continue;
                var location = item.Location;
                foreach (var owner in roots[node.Id].OrderBy(d => d.Id))
                    location = location with { Owner = new(owner, location.Owner) };
                if (instances.TryGetValue(node.Id, out var instance)) AddInstance(instance, location);
                AddTemplates(node, location);
                foreach (var child in node.ChildIds)
                {
                    var childLocation = location;
                    if (node.Repeater is { } repeater)
                    {
                        var kind = child == repeater.TemplateNodeId ? "CollectionItem"
                            : child == repeater.GroupHeaderTemplateNodeId ? "CollectionGroupHeader"
                            : child == repeater.EmptyViewNodeId ? "CollectionEmptyView" : null;
                        if (kind is not null) childLocation = location with { Collection = node, CollectionKind = kind };
                    }
                    pending.Push((child, childLocation));
                }
            }
        }
        // References must still block deletion even if a caller supplies a partially built structure.
        foreach (var instance in document.ComponentInstances)
            if (!visited.Contains(instance.NodeId)) AddInstance(instance, null);
        foreach (var node in document.Nodes)
            if (!visited.Contains(node.Id)) AddTemplates(node, null);

        incoming = entries.GroupBy(e => e.Reference.DefinitionId).ToDictionary(g => g.Key,
            g => g.OrderBy(e => e.Reference.PageName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Reference.ScreenName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Reference.NodeName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Reference.UsageKey, StringComparer.Ordinal).ToImmutableArray());
    }

    private ImmutableArray<Entry> Entries(Guid definitionId)
        => incoming.TryGetValue(definitionId, out var entries) ? entries : [];

    public IReadOnlyList<ComponentUsageReference> Direct(Guid definitionId)
        => Entries(definitionId).Select(e => e.Reference).ToImmutableArray();

    public bool HasTemplateReferences(Guid definitionId) => Entries(definitionId).Any(e => e.Reference.Kind.EndsWith("Template", StringComparison.Ordinal));
    public bool UsesParameter(Guid definitionId, Guid parameterId) => Dependencies(definitionId, "parameter", parameterId).Count != 0;
    public bool UsesVariant(Guid definitionId, Guid variantId) => Dependencies(definitionId, "variant", variantId).Count != 0;
    public IReadOnlyList<ComponentUsageReference> Dependencies(Guid definitionId, string memberKind, Guid memberId) =>
        Entries(definitionId).Where(e => memberKind switch
        {
            "parameter" => e.Parameters.Contains(memberId),
            "variant" => e.Variants.Contains(memberId),
            "slot" => e.Slots.Contains(memberId),
            "role" => e.Roles.Contains(memberId),
            _ => false
        }).Select(e => e.Reference).ToImmutableArray();

    // Breadth-first traversal returns a canonical shortest chain for each affected authored reference.
    // Direct references are excluded from impact; multiple dependency paths do not inflate counts.
    public IReadOnlyList<ComponentUsageReference> Impact(Guid definitionId)
    {
        var result = new List<ComponentUsageReference>();
        var seenReferences = Entries(definitionId).Select(e => e.Reference.UsageKey).ToHashSet(StringComparer.Ordinal);
        var seenDefinitions = new HashSet<Guid> { definitionId };
        var pending = new Queue<(Guid Id, ImmutableArray<Guid> Chain)>();
        pending.Enqueue((definitionId, [definitionId]));
        while (pending.TryDequeue(out var item))
            foreach (var entry in Entries(item.Id))
            {
                if (item.Id != definitionId && seenReferences.Add(entry.Reference.UsageKey))
                    result.Add(entry.Reference with { Chain = item.Chain });
                foreach (var owner in entry.Owners)
                    if (seenDefinitions.Add(owner)) pending.Enqueue((owner, item.Chain.Add(owner)));
            }
        return result.AsReadOnly();
    }
}
