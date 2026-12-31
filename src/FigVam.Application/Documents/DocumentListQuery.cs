namespace FigVam.Application.Documents;

public sealed record DocumentListItem(Guid DocumentId, string Name, string Role)
{
    /// <summary>Size in bytes of the persisted document database file, including history.</summary>
    public long? StorageBytes { get; init; }
    public Guid? CoverAssetId { get; init; }
    public int? StorageSchemaVersion { get; init; }
    public string? ProfileId { get; init; }
    public int? ProfileVersion { get; init; }
    public int CurrentProfileVersion { get; init; }
    public long? Revision { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public string? CompatibilityIssue { get; init; }
}
public sealed record DocumentListResponse(IReadOnlyList<DocumentListItem> Items, Guid? NextCursor)
{
    /// <summary>Immediate virtual folder names at the selected catalog level (first page only).</summary>
    public IReadOnlyList<string>? Folders { get; init; }
    /// <summary>Total database file size charged to the storage owner, including retained tombstones, across all pages.
    /// Null when not requested or a size is unavailable. Used for the quota calculation.</summary>
    public long? OwnedStorageBytes { get; init; }
    public long? UserQuotaBytes { get; init; }
}

public interface IDocumentListQuery
{
    Task<DocumentListResponse> ListSelectedAsync(DocumentActor actor, IReadOnlyCollection<Guid> selected, int limit, Guid? cursor, CancellationToken cancellationToken);
    Task<DocumentListResponse> ListAsync(DocumentActor actor, int limit = 50, Guid? cursor = null, CancellationToken cancellationToken = default, bool includeStorageUsage = false, string? folder = null, string? search = null);
}
