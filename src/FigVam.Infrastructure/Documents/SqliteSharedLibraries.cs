using System.Security.Cryptography;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

// Releases live in the source database. Existing owner, quota, ACL and
// deletion lifecycle apply, including on old databases.
public sealed partial class SqliteDocumentJournal : ISharedLibraryStore
{
    private static bool HasLibraryTable(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='library_releases')";
        return (long)cmd.ExecuteScalar()! != 0;
    }
    private static LibraryRelease ReadLibraryMetadata(Guid source, SqliteDataReader row) => new(source,
        row.GetString(0), row.GetString(1), row.GetInt64(2), row.GetString(3), row.GetInt32(4),
        DateTimeOffset.Parse(row.GetString(5), System.Globalization.CultureInfo.InvariantCulture), row.IsDBNull(6) ? null : row.GetString(6));
    private static bool CanUseLibrary(SqliteConnection db, SqliteTransaction tx, DocumentActor actor) =>
        !IsDeleted(db, tx) && ReadRole(db, tx, actor.Id) is DocumentRole.Owner or DocumentRole.Editor;

    public Task<LibraryPublicationResult> PublishLibraryAsync(LibraryRelease release, byte[] content, DocumentActor actor, CancellationToken ct) =>
        Task.Run<LibraryPublicationResult>(() =>
        {
            var id = release.SourceDocumentId;
            if (id == Guid.Empty || !InstalledLibraries.ValidVersion(release.Version) ||
                !DocumentNameValidator.IsValid(release.Name) || release.SourceRevision < 0 ||
                content.Length is < 1 or > DocumentFileReader.MaxContainerBytes || content.Length != release.ByteCount ||
                Convert.ToHexStringLower(SHA256.HashData(content)) != release.Sha256 || release.Description?.Length is > 4096)
                return new("INVALID_LIBRARY_VERSION");
            if (string.IsNullOrWhiteSpace(actor.Id) || !File.Exists(DatabasePath(id))) return new("FORBIDDEN");
            using var lease = EnterWrite(id, ct);
            if (lease.Denied) return new(QuotaExceeded);
            try
            {
                using var db = OpenWrite(id, lease.Limit);
                using var tx = db.BeginTransaction(deferred: false);
                if (!CanUseLibrary(db, tx, actor)) return new("FORBIDDEN");
                if (ReadActiveRevision(db, tx, id) is not long active || release.SourceRevision > active) return new("REVISION_UNAVAILABLE");
                EnsureStorageOwner(db, tx, lease.Owner);
                using var cmd = db.CreateCommand(); cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS library_releases(
                        version TEXT PRIMARY KEY, name TEXT NOT NULL, source_revision INTEGER NOT NULL,
                        sha256 TEXT NOT NULL, byte_count INTEGER NOT NULL, published_utc TEXT NOT NULL,
                        description TEXT, package BLOB NOT NULL)
                    """;
                cmd.ExecuteNonQuery();
                cmd.CommandText = "SELECT name,version,source_revision,sha256,byte_count,published_utc,description FROM library_releases WHERE version=$version";
                cmd.Parameters.AddWithValue("$version", release.Version);
                using (var row = cmd.ExecuteReader())
                    if (row.Read())
                    {
                        var existing = ReadLibraryMetadata(id, row);
                        return existing.Sha256 == release.Sha256 ? new("OK", existing) : new("LIBRARY_VERSION_EXISTS");
                    }
                cmd.CommandText = "SELECT COUNT(*) FROM library_releases";
                if ((long)cmd.ExecuteScalar()! >= 100) return new("LIBRARY_VERSION_LIMIT");
                cmd.CommandText = """
                    INSERT INTO library_releases(name,version,source_revision,sha256,byte_count,published_utc,description,package)
                    VALUES($name,$version,$revision,$hash,$size,$published,$description,$package)
                    """;
                cmd.Parameters.AddWithValue("$name", release.Name); cmd.Parameters.AddWithValue("$revision", release.SourceRevision);
                cmd.Parameters.AddWithValue("$hash", release.Sha256); cmd.Parameters.AddWithValue("$size", release.ByteCount);
                cmd.Parameters.AddWithValue("$published", release.PublishedAt.ToUniversalTime().ToString("O"));
                cmd.Parameters.AddWithValue("$description", (object?)release.Description ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$package", content);
                cmd.ExecuteNonQuery(); ct.ThrowIfCancellationRequested(); tx.Commit();
                return new("OK", release);
            }
            catch (Exception error) when (IsQuotaFailure(error, lease)) { return new(QuotaExceeded); }
        }, ct);

    public Task<IReadOnlyList<LibraryRelease>?> ListLibraryReleasesAsync(Guid id, DocumentActor actor, CancellationToken ct) =>
        Task.Run<IReadOnlyList<LibraryRelease>?>(() =>
        {
            if (string.IsNullOrWhiteSpace(actor.Id) || id == Guid.Empty || !File.Exists(DatabasePath(id))) return null;
            using var db = OpenRead(id); using var tx = db.BeginTransaction(deferred: true);
            if (!CanUseLibrary(db, tx, actor)) return null;
            if (!HasLibraryTable(db, tx)) return [];
            using var cmd = db.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "SELECT name,version,source_revision,sha256,byte_count,published_utc,description FROM library_releases ORDER BY published_utc DESC, version DESC LIMIT 100";
            using var rows = cmd.ExecuteReader(); var result = new List<LibraryRelease>();
            while (rows.Read()) { ct.ThrowIfCancellationRequested(); result.Add(ReadLibraryMetadata(id, rows)); }
            return result;
        }, ct);

    public Task<LibraryReleaseContent?> ReadLibraryReleaseAsync(Guid id, string version, DocumentActor actor, CancellationToken ct) =>
        Task.Run<LibraryReleaseContent?>(() =>
        {
            if (string.IsNullOrWhiteSpace(actor.Id) || id == Guid.Empty || !InstalledLibraries.ValidVersion(version) || !File.Exists(DatabasePath(id))) return null;
            using var db = OpenRead(id); using var tx = db.BeginTransaction(deferred: true);
            if (!CanUseLibrary(db, tx, actor) || !HasLibraryTable(db, tx)) return null;
            using var cmd = db.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "SELECT name,version,source_revision,sha256,byte_count,published_utc,description,package FROM library_releases WHERE version=$version";
            cmd.Parameters.AddWithValue("$version", version);
            using var row = cmd.ExecuteReader();
            if (!row.Read()) return null;
            var metadata = ReadLibraryMetadata(id, row);
            if (metadata.ByteCount is < 1 or > DocumentFileReader.MaxContainerBytes || row[7] is not byte[] package ||
                package.Length != metadata.ByteCount || Convert.ToHexStringLower(SHA256.HashData(package)) != metadata.Sha256) return null;
            ct.ThrowIfCancellationRequested();
            return new(metadata, package);
        }, ct);
}
