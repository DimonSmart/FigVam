using FigVam.Application.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

public sealed partial class SqliteDocumentJournal : IDocumentListQuery
{
    public Task<DocumentListResponse> ListSelectedAsync(DocumentActor actor, IReadOnlyCollection<Guid> selected, int limit, Guid? cursor, CancellationToken cancellationToken)
    {
        var items = new List<DocumentListItem>();
        foreach (var id in selected.OrderBy(id => id.ToString("N"), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cursor is Guid after && string.CompareOrdinal(id.ToString("N"), after.ToString("N")) <= 0) continue;
            if (ReadCatalogItem(id, actor.Id) is not { Role: "Owner" or "Editor" } item) continue;
            if (items.Count == limit) return Task.FromResult(new DocumentListResponse(items, items[^1].DocumentId));
            items.Add(item);
        }
        return Task.FromResult(new DocumentListResponse(items, null));
    }
    public Task<DocumentListResponse> ListAsync(DocumentActor actor, int limit = 50, Guid? cursor = null, CancellationToken cancellationToken = default, bool includeStorageUsage = false, string? folder = null, string? search = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        if (cursor == Guid.Empty) throw new ArgumentException("Cursor must be a non-empty document ID.", nameof(cursor));
        return Task.Run(() =>
        {
            var items = new List<DocumentListItem>();
            long? ownedStorageBytes = includeStorageUsage ? OwnedBytes(actor.Id) : null;
            Guid? nextCursor = null;
            if (string.IsNullOrWhiteSpace(actor.Id)) return new DocumentListResponse(items, null);
            var after = cursor?.ToString("N");
            // Null preserves the legacy flat catalog. "/" explicitly selects the root.
            string[]? parent = folder is null ? null : folder == "/" ? [] : folder.Split('/');
            var grouped = parent is not null && string.IsNullOrWhiteSpace(search);
            var collectFolders = grouped && cursor is null;
            var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var paths = Directory.EnumerateFiles(directory, "*.sqlite")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => name is not null && Guid.TryParseExact(name, "N", out var id) && id != Guid.Empty &&
                    string.Equals(name, id.ToString("N"), StringComparison.Ordinal) &&
                    (collectFolders || after is null || string.CompareOrdinal(name, after) > 0))
                .Order(StringComparer.Ordinal);
            foreach (var name in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = Guid.ParseExact(name!, "N");
                var item = ReadCatalogItem(id, actor.Id);
                if (item is null) continue;
                if (!string.IsNullOrWhiteSpace(search) && !item.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                if (grouped && parent is not null)
                {
                    var segments = item.Name.Split('/');
                    // Malformed legacy names remain visible, unchanged, in the root.
                    if (segments.Any(string.IsNullOrWhiteSpace)) segments = [item.Name];
                    if (segments.Length <= parent.Length ||
                        !parent.SequenceEqual(segments.Take(parent.Length), StringComparer.OrdinalIgnoreCase)) continue;
                    if (segments.Length > parent.Length + 1)
                    {
                        if (collectFolders) folders.Add(segments[parent.Length]);
                        continue;
                    }
                }
                if (after is not null && string.CompareOrdinal(name, after) <= 0) continue;
                if (items.Count == limit)
                {
                    nextCursor = items[^1].DocumentId;
                    if (!collectFolders) break;
                    continue;
                }
                items.Add(item with { StorageBytes = ReadStorageBytes(id) });
            }
            return new DocumentListResponse(items, nextCursor) { OwnedStorageBytes = ownedStorageBytes, Folders = grouped ? folders.ToArray() : null };
        }, cancellationToken);
    }

    // SQLite keeps document contents, resources and history in this file. Transient
    // transaction journals are not part of this informational, non-quota measurement.
    private long? ReadStorageBytes(Guid id)
    {
        try { return new FileInfo(Path.Combine(directory, $"{id:N}.sqlite")).Length; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Could not read document size for {0}: {1}", id, error.GetType().Name);
            return null;
        }
    }

    private DocumentListItem? ReadCatalogItem(Guid id, string actorId)
    {
        DocumentRole? role = null;
        long? revision = null;
        try
        {
            using var connection = OpenRead(id, validateSchema: false);
            using var transaction = connection.BeginTransaction(deferred: true);
            if (IsDeleted(connection, transaction)) return null;
            role = ReadRole(connection, transaction, actorId);
            if (role is null) return null;
            RequireSqliteSchemaVersion(ReadSqliteSchemaVersion(connection, transaction));
            try
            {
                if (ReadMetadata(connection, transaction) is { } metadata)
                {
                    var item = CatalogItem(id, role.Value, metadata);
                    return item.CompatibilityIssue is null ? item with { CoverAssetId = ReadCoverProjection(connection, transaction) } : item;
                }
            }
            catch (Exception error) when (IsCatalogReadError(error))
            {
                revision = ReadCatalogRevision(connection, transaction);
                throw;
            }
            return UnreadableCatalogItem(id, role.Value, ReadCatalogRevision(connection, transaction));
        }
        catch (DocumentPersistenceVersionException error)
        {
            return role is null ? null : UnreadableCatalogItem(id, role.Value, revision) with { CompatibilityIssue = error.Code };
        }
        catch (Exception error) when (IsCatalogReadError(error))
        {
            System.Diagnostics.Trace.TraceWarning("Could not read document catalog metadata for {0}: {1}", id, error.GetType().Name);
            // Never expose a file whose membership and deletion status could not be established.
            return role is null ? null : UnreadableCatalogItem(id, role.Value, revision);
        }
    }

    private static bool IsCatalogReadError(Exception error) =>
        error is FormatException or InvalidCastException or OverflowException or InvalidDataException ||
        error is SqliteException { SqliteErrorCode: 1 or 10 or 11 or 14 or 26 };

    private DocumentListItem UnreadableCatalogItem(Guid id, DocumentRole role, long? revision)
        => new(id, id.ToString(), role.ToString())
        {
            CurrentProfileVersion = profile.Identity.Version, Revision = revision, CompatibilityIssue = "METADATA_UNAVAILABLE"
        };
}
