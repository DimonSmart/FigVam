using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record StyleListResponse(Guid DocumentId, long Revision, IReadOnlyList<DesignStyle> Items,
    int Offset, int Limit, int Total);
public sealed record StyleUsagesResponse(Guid DocumentId, long Revision, Guid StyleId,
    IReadOnlyList<DesignResourceUse> Items, int Offset, int Limit, int Total);
public sealed record StyleQueryResult<T>(string Code, T? Response = null) where T : class;

public sealed class DocumentStyleQueries(IDocumentAuthorization authorization, IDocumentStateReader reader)
{
    public async Task<StyleQueryResult<StyleListResponse>> ListAsync(Guid documentId, DocumentActor actor,
        long? revision, int offset, int limit, CancellationToken ct, Guid? styleId = null, string? search = null)
    {
        if (documentId == Guid.Empty || styleId == Guid.Empty || offset < 0 || limit is < 1 or > 100 || revision < 0 || search?.Length > 256)
            return new("INVALID_QUERY");
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, ct))
            return new("FORBIDDEN");
        var read = await reader.ReadAsync(documentId, revision, ct);
        if (read.State is not { } state) return new(read.Code);
        var styles = state.Document.Styles.Where(s => (styleId is null || s.Id == styleId) &&
            (search is null || s.Name.Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (styleId.HasValue && styles.Length == 0) return new("STYLE_NOT_FOUND");
        return new("OK", new(documentId, state.Revision, styles.Skip(offset).Take(limit).ToArray(), offset, limit, styles.Length));
    }

    public async Task<StyleQueryResult<StyleUsagesResponse>> UsagesAsync(Guid documentId, Guid styleId, DocumentActor actor,
        long? revision, int offset, int limit, CancellationToken ct)
    {
        if (documentId == Guid.Empty || styleId == Guid.Empty || offset < 0 || limit is < 1 or > 100 || revision < 0)
            return new("INVALID_QUERY");
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, ct))
            return new("FORBIDDEN");
        var read = await reader.ReadAsync(documentId, revision, ct);
        if (read.State is not { } state) return new(read.Code);
        if (!state.Document.Styles.Any(s => s.Id == styleId)) return new("STYLE_NOT_FOUND");
        var usages = new DesignResourceDependencies(state.Document).Usages("style", styleId);
        return new("OK", new(documentId, state.Revision, styleId, usages.Skip(offset).Take(limit).ToArray(), offset, limit, usages.Count));
    }
}
