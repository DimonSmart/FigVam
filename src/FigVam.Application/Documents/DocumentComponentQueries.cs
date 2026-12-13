using System.Runtime.CompilerServices;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

public sealed record ComponentCatalogItem(Guid Id, string Name, string? TemplateKind, string VisualKey);
public sealed record ComponentCatalogResponse(Guid DocumentId, long Revision, IReadOnlyList<ComponentCatalogItem> Items, int Offset, int Limit, int Total);
public sealed record ComponentListResponse(Guid DocumentId, long Revision, IReadOnlyList<ComponentDefinition> Items, int Offset, int Limit, int Total);
public sealed record ComponentResponse(Guid DocumentId, long Revision, ComponentDefinition Component)
{
    public IReadOnlyDictionary<Guid, EffectiveComponentParameter> EffectiveParameters { get; init; } =
        ComponentOperations.ResolveParameterSources(Component, null, new Dictionary<Guid, ComponentValue>());
}
public sealed record ComponentUsagesResponse(Guid DocumentId, long Revision, Guid ComponentId, IReadOnlyList<ComponentInstance> Items, int Offset, int Limit, int Total);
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
    Task<ComponentQueryResult<ComponentVisualResponse>> VisualAsync(Guid documentId, Guid componentId, long? revision, Guid? variantId, TokenTheme theme, DocumentActor actor, CancellationToken ct = default);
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
        var items = new List<ComponentCatalogItem>();
        foreach (var definition in definitions.Skip(offset).Take(limit))
        {
            ct.ThrowIfCancellationRequested();
            items.Add(new(definition.Id, definition.Name, index.TemplateKind(definition), index.VisualKey(definition)));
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
        Guid? variantId, TokenTheme theme, DocumentActor actor, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(theme) || variantId == Guid.Empty) return new("INVALID_QUERY");
        var read = await StateAsync(documentId, componentId, revision, 0, 1, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        if (!read.Model!.ComponentsById.TryGetValue(componentId, out var definition)) return new("COMPONENT_NOT_FOUND");
        if (variantId.HasValue && !definition.Variants.Any(v => v.Id == variantId)) return new("INVALID_QUERY");
        if (profile is null) return new("PROFILE_UNAVAILABLE");
        ct.ThrowIfCancellationRequested();
        var index = catalogIndexes.GetValue(state.Document, d => new ComponentCatalogIndex(d, read.Model!));
        return ComponentVisualProjection.Calculate(state.Document, definition, index.TemplateKind(definition), state.Revision, variantId, theme, profile, ct);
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
