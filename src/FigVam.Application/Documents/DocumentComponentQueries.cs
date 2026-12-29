using System.Runtime.CompilerServices;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

public sealed record ComponentCatalogItem(Guid Id, string Name, string? TemplateKind, string VisualKey)
{
    public string? LibraryName { get; init; }
    public string? LibraryVersion { get; init; }
}
public sealed record ComponentCatalogResponse(Guid DocumentId, long Revision, IReadOnlyList<ComponentCatalogItem> Items, int Offset, int Limit, int Total);
public sealed record ComponentListResponse(Guid DocumentId, long Revision, IReadOnlyList<ComponentDefinition> Items, int Offset, int Limit, int Total);
public sealed record ComponentResponse(Guid DocumentId, long Revision, ComponentDefinition Component)
{
    public IReadOnlyDictionary<Guid, EffectiveComponentParameter> EffectiveParameters { get; init; } =
        ComponentOperations.ResolveParameterSources(Component, null, new Dictionary<Guid, ComponentValue>());
}
public sealed record ComponentUsagesResponse(Guid DocumentId, long Revision, Guid ComponentId, IReadOnlyList<ComponentInstance> Items, int Offset, int Limit, int Total);
public sealed record ComponentReferencesResponse(Guid DocumentId, long Revision, Guid ComponentId,
    IReadOnlyList<ComponentUsageReference> Items, int Offset, int Limit, int Total,
    int DirectTotal, int IndirectTotal, int AffectedScreenCount, IReadOnlyDictionary<string, int> Counts);
public sealed record ComponentLifecycleValidation(Guid DocumentId, long Revision, Guid ComponentId, bool Compatible,
    int AffectedCount, StructureError? Diagnostic);
public sealed record ComponentInstanceInspection(Guid DocumentId, long Revision, ComponentDefinition Component,
    ComponentInstance Instance, IReadOnlyDictionary<Guid, EffectiveComponentParameter> EffectiveParameters,
    Guid ParentId, int Position, string Name);
public sealed record ComponentVisualResponse(ScreenLayoutResponse Layout,
    IReadOnlyDictionary<Guid, EffectiveComponentParameter> Parameters,
    IReadOnlyDictionary<Guid, string> SlotNames,
    IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> SlotVisualNodes);
public sealed record ComponentQueryResult<T>(string Code, T? Response = default) where T : class;

public interface IDocumentComponentQueries
{
    Task<ComponentQueryResult<ComponentCatalogResponse>> CatalogAsync(Guid documentId, long? revision, string? search, string? kind, int offset, int limit, DocumentActor actor, CancellationToken ct = default);
    Task<ComponentQueryResult<ComponentListResponse>> ListAsync(Guid documentId, long? revision, string? search, int offset, int limit, DocumentActor actor, CancellationToken ct = default, Guid? rootNodeId = null);
    Task<ComponentQueryResult<ComponentResponse>> ReadAsync(Guid documentId, Guid componentId, long? revision, DocumentActor actor, CancellationToken ct = default, Guid? variantId = null);
    Task<ComponentQueryResult<ComponentVisualResponse>> VisualAsync(Guid documentId, Guid componentId, long? revision, Guid? variantId, TokenTheme theme, DocumentActor actor, CancellationToken ct = default, Guid? instanceId = null);
    Task<ComponentQueryResult<ComponentReferencesResponse>> ReferencesAsync(Guid documentId, Guid componentId, long? revision, string? mode, int offset, int limit, DocumentActor actor, CancellationToken ct = default);
    Task<ComponentQueryResult<ComponentLifecycleValidation>> ValidateLifecycleAsync(Guid documentId, Guid componentId, long revision, ComponentContractEdit edit, DocumentActor actor, CancellationToken ct = default);
    Task<ComponentQueryResult<ComponentInstanceInspection>> InstanceAsync(Guid documentId, Guid nodeId, long? revision, DocumentActor actor, CancellationToken ct = default);
    Task<ComponentQueryResult<ComponentUsagesResponse>> UsagesAsync(Guid documentId, Guid componentId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default);
}

public sealed class DocumentComponentQueries(IDocumentAuthorization authorization, IDocumentStateReader reader, INodeProfile? profile = null) : IDocumentComponentQueries
{
    private readonly ConditionalWeakTable<DocumentStructure, ComponentCatalogIndex> catalogIndexes = new();
    private async Task<DocumentStateReadResult> StateAsync(Guid documentId, Guid? componentId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, ct)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || componentId == Guid.Empty) return new("INVALID_ID");
        if (offset < 0 || limit is < 1 or > 100) return new("INVALID_QUERY");
        if (revision < 0) return new("INVALID_REVISION");
        return await reader.ReadAsync(documentId, revision, ct);
    }
    public async Task<ComponentQueryResult<ComponentCatalogResponse>> CatalogAsync(Guid documentId, long? revision, string? search,
        string? kind, int offset, int limit, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, null, revision, offset, limit, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        if (search is { Length: > 256 } || search?.Any(char.IsControl) == true ||
            kind is not (null or "all" or "ordinary" or "template")) return new("INVALID_QUERY");
        var index = catalogIndexes.GetValue(state.Document, d => new ComponentCatalogIndex(d, read.Model!));
        var definitions = state.Document.ComponentDefinitions.Where(d =>
            (kind is null or "all" || (kind == "template") == (index.TemplateKind(d) is not null)) &&
            (search is null || d.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || d.Description.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.Id).ToArray();
        var ownership = InstalledLibraries.Of(state.Document).SelectMany(l => l.IdentityMap.Values.Select(id => (id, l))).ToDictionary(p => p.id, p => p.l);
        var items = new List<ComponentCatalogItem>();
        foreach (var definition in definitions.Skip(offset).Take(limit))
        {
            ct.ThrowIfCancellationRequested();
            var library = ownership.GetValueOrDefault(definition.Id);
            items.Add(new(definition.Id, definition.Name, index.TemplateKind(definition), index.VisualKey(definition))
                { LibraryName = library?.Name, LibraryVersion = library?.Version });
        }
        return new("OK", new(documentId, state.Revision, items, offset, limit, definitions.Length));
    }
    public async Task<ComponentQueryResult<ComponentListResponse>> ListAsync(Guid documentId, long? revision, string? search, int offset, int limit, DocumentActor actor, CancellationToken ct = default, Guid? rootNodeId = null)
    {
        var read = await StateAsync(documentId, null, revision, offset, limit, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        if (search is { Length: > 256 } || search?.Any(char.IsControl) == true) return new("INVALID_QUERY");
        var items = state.Document.ComponentDefinitions.Where(d => (rootNodeId is null || d.RootNodeId == rootNodeId) && (search is null || (d.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || d.Description.Contains(search, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.Id).ToArray();
        return new("OK", new(documentId, state.Revision, items.Skip(offset).Take(limit).ToArray(), offset, limit, items.Length));
    }
    public async Task<ComponentQueryResult<ComponentResponse>> ReadAsync(Guid documentId, Guid componentId, long? revision, DocumentActor actor, CancellationToken ct = default, Guid? variantId = null)
    {
        var read = await StateAsync(documentId, componentId, revision, 0, 1, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        if (!read.Model!.ComponentsById.TryGetValue(componentId, out var component)) return new("COMPONENT_NOT_FOUND");
        if (variantId.HasValue && !component.Variants.Any(v => v.Id == variantId)) return new("INVALID_QUERY");
        return new("OK", new(documentId, state.Revision, component)
        {
            EffectiveParameters = ComponentOperations.ResolveParameterSources(component, variantId, new Dictionary<Guid, ComponentValue>())
        });
    }
    public async Task<ComponentQueryResult<ComponentVisualResponse>> VisualAsync(Guid documentId, Guid componentId, long? revision,
        Guid? variantId, TokenTheme theme, DocumentActor actor, CancellationToken ct = default, Guid? instanceId = null)
    {
        if (!Enum.IsDefined(theme) || variantId == Guid.Empty) return new("INVALID_QUERY");
        var read = await StateAsync(documentId, componentId, revision, 0, 1, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        if (!read.Model!.ComponentsById.TryGetValue(componentId, out var definition)) return new("COMPONENT_NOT_FOUND");
        var instance = instanceId.HasValue ? ComponentUsageIndex.For(state.Document).FindInstance(instanceId.Value) : null;
        if (instanceId.HasValue && (instance is null || instance.DefinitionId != componentId || variantId.HasValue)) return new("INVALID_QUERY");
        if (variantId.HasValue && !definition.Variants.Any(v => v.Id == variantId)) return new("INVALID_QUERY");
        if (profile is null) return new("PROFILE_UNAVAILABLE");
        ct.ThrowIfCancellationRequested();
        var index = catalogIndexes.GetValue(state.Document, d => new ComponentCatalogIndex(d, read.Model!));
        return ComponentVisualProjection.Calculate(state.Document, definition, index.TemplateKind(definition), state.Revision, variantId, theme, profile, ct, instance);
    }
    public async Task<ComponentQueryResult<ComponentReferencesResponse>> ReferencesAsync(Guid documentId, Guid componentId,
        long? revision, string? mode, int offset, int limit, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, componentId, revision, offset, limit, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        var filter = mode?.Split(':');
        var memberId = Guid.Empty;
        var dependency = filter is { Length: 2 } && filter[0] is "parameter" or "variant" or "slot" or "role"
            && Guid.TryParse(filter[1], out memberId);
        if (!dependency && mode is not (null or "summary" or "direct" or "impact")) return new("INVALID_QUERY");
        if (!read.Model!.ComponentsById.ContainsKey(componentId)) return new("COMPONENT_NOT_FOUND");
        var index = ComponentUsageIndex.For(state.Document);
        var direct = index.Direct(componentId);
        var impact = index.Impact(componentId);
        var items = dependency ? index.Dependencies(componentId, filter![0], memberId) : mode == "impact" ? impact : direct;
        var counts = direct.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var screens = direct.Concat(impact).Where(r => r.ScreenId.HasValue).Select(r => r.ScreenId).Distinct().Count();
        ct.ThrowIfCancellationRequested();
        return new("OK", new(documentId, state.Revision, componentId,
            mode == "summary" ? [] : items.Skip(offset).Take(limit).ToArray(), offset, limit, items.Count,
            direct.Count, impact.Count, screens, counts));
    }

    public async Task<ComponentQueryResult<ComponentLifecycleValidation>> ValidateLifecycleAsync(Guid documentId, Guid componentId,
        long revision, ComponentContractEdit edit, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, componentId, revision, 0, 1, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        if (profile is null) return new("PROFILE_UNAVAILABLE");
        if (edit.DefinitionId != componentId || edit.Action is not ("replace-usages" or "replace-and-delete" or "detach-and-delete" or "delete-definition" or "reset-template-usages" or "detach-usages"))
            return new("INVALID_QUERY");
        if (!read.Model!.ComponentsById.ContainsKey(componentId)) return new("COMPONENT_NOT_FOUND");
        ct.ThrowIfCancellationRequested();
        var result = ComponentContractEditing.Apply(state.Document, profile, edit);
        return new("OK", new(documentId, state.Revision, componentId, result.Error is null,
            edit.UsageKeys?.Length ?? ComponentUsageIndex.For(state.Document).Direct(componentId).Count, result.Error));
    }

    public async Task<ComponentQueryResult<ComponentInstanceInspection>> InstanceAsync(Guid documentId, Guid nodeId,
        long? revision, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, nodeId, revision, 0, 1, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        var model = read.Model!;
        if (!model.NodesById.TryGetValue(nodeId, out var anchor)) return new("NODE_NOT_FOUND");
        var instance = ComponentUsageIndex.For(state.Document).FindInstance(nodeId);
        if (instance is null) return new("NOT_COMPONENT_INSTANCE");
        var definition = model.ComponentsById[instance.DefinitionId];
        var parent = model.ParentByNodeId[nodeId];
        var children = model.NodesById.TryGetValue(parent, out var node) ? node.ChildIds : model.ScreensById[parent].ChildIds;
        return new("OK", new(documentId, state.Revision, definition, instance,
            ComponentOperations.ResolveParameterSources(definition, instance.VariantId, instance.ParameterOverrides),
            parent, Array.IndexOf(children.ToArray(), nodeId), anchor.Name));
    }

    public async Task<ComponentQueryResult<ComponentUsagesResponse>> UsagesAsync(Guid documentId, Guid componentId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, componentId, revision, offset, limit, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        if (!read.Model!.ComponentsById.ContainsKey(componentId)) return new("COMPONENT_NOT_FOUND");
        var items = state.Document.ComponentInstances.Where(i => i.DefinitionId == componentId).OrderBy(i => i.NodeId).ToArray();
        return new("OK", new(documentId, state.Revision, componentId, items.Skip(offset).Take(limit).ToArray(), offset, limit, items.Length));
    }
}
