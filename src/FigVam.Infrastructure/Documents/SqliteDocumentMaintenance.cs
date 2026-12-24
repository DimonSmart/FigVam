using System.Text.Json;
using FigVam.Application.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

public sealed partial class SqliteDocumentJournal
{
    // Commands never use this path. The storage owner explicitly authorizes
    // history removal; maintenance is allowed even when the ordinary quota is full.
    public Task<DocumentStorageMaintenanceResult> MaintainAsync(Guid documentId, DocumentActor actor, long expectedRevision,
        bool clearHistory, bool deleteSavedVersions, CancellationToken ct = default)
        => Task.Run(() =>
        {
            if (documentId == Guid.Empty || expectedRevision < 0 || deleteSavedVersions && !clearHistory)
                return new DocumentStorageMaintenanceResult("INVALID_REQUEST");
            if (!File.Exists(DatabasePath(documentId))) return new DocumentStorageMaintenanceResult("FORBIDDEN");
            using var lease = EnterWrite(documentId, ct, maintenance: true);
            if (lease.Owner != actor.Id) return new DocumentStorageMaintenanceResult("FORBIDDEN");
            var before = ReadStorageBytes(documentId) ?? 0;
            using var connection = OpenMaintenance(documentId);
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                if (IsDeleted(connection, transaction) || ReadRole(connection, transaction, actor.Id) != DocumentRole.Owner)
                    return new DocumentStorageMaintenanceResult("FORBIDDEN");
                if (ReadActiveRevision(connection, transaction, documentId) != expectedRevision)
                    return new DocumentStorageMaintenanceResult("REVISION_CONFLICT");
                EnsureStorageOwner(connection, transaction, lease.Owner);
                if (clearHistory)
                {
                    var current = Recover(connection, transaction, documentId)
                        ?? throw new InvalidDataException("Current document is unavailable.");
                    var keep = current.Document.Assets.Select(a => a.Sha256).ToHashSet(StringComparer.Ordinal);
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    if (deleteSavedVersions)
                    {
                        command.CommandText = "DELETE FROM user_versions";
                        command.ExecuteNonQuery();
                    }
                    else
                    {
                        command.CommandText = "SELECT version_id,payload,sha256,storage_schema_version FROM user_versions";
                        using var reader = command.ExecuteReader();
                        while (reader.Read())
                        {
                            RequireStorageSchemaVersion(reader.GetInt64(3));
                            var version = VerifyVersion(reader.GetString(1), (byte[])reader[2], documentId, Guid.Parse(reader.GetString(0)));
                            keep.UnionWith(version.Snapshot.Document.Assets.Select(a => a.Sha256));
                        }
                    }
                    command.CommandText = "INSERT OR REPLACE INTO snapshots(revision,document,storage_schema_version) VALUES($rev,$doc,$schema); DELETE FROM snapshots WHERE revision<>$rev";
                    command.Parameters.AddWithValue("$rev", current.Revision);
                    command.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(current.Document));
                    command.Parameters.AddWithValue("$schema", StorageSchemaVersion);
                    command.ExecuteNonQuery();
                    ClearJournalPayloads(connection, transaction);
                    command.CommandText = "SELECT sha256 FROM asset_content";
                    var obsolete = new List<string>();
                    using (var reader = command.ExecuteReader())
                        while (reader.Read())
                            if (!keep.Contains(reader.GetString(0))) obsolete.Add(reader.GetString(0));
                    command.CommandText = "DELETE FROM asset_content WHERE sha256=$hash";
                    command.Parameters.AddWithValue("$hash", "");
                    foreach (var hash in obsolete)
                    {
                        ct.ThrowIfCancellationRequested();
                        command.Parameters["$hash"].Value = hash;
                        command.ExecuteNonQuery();
                    }
                }
                ct.ThrowIfCancellationRequested();
                transaction.Commit();
            }
            if (clearHistory) readStates.RemoveDocument(documentId);
            bool compacted = TryVacuum(connection, documentId);
            return new("OK", before, ReadStorageBytes(documentId) ?? before, compacted);
        }, ct);

    private static void ClearJournalPayloads(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Keep command receipts and a small upload receipt index for retry validation.
        // No retained snapshot references these obsolete payloads.
        command.CommandText = """
            DELETE FROM command_history_groups;
            DELETE FROM command_history;
            DELETE FROM compensation_events;
            DELETE FROM screen_events;
            DELETE FROM node_events;
            DELETE FROM restore_events;
            DELETE FROM payload_events;
            DELETE FROM property_events;
            DELETE FROM move_events;
            CREATE TABLE IF NOT EXISTS asset_upload_receipts(command_id TEXT PRIMARY KEY, actor_id TEXT NOT NULL, revision INTEGER NOT NULL, subject_id TEXT NOT NULL);
            INSERT OR IGNORE INTO asset_upload_receipts SELECT command_id,actor_id,revision,subject_id FROM events WHERE type='UPLOAD_ASSET';
            DELETE FROM events;
            """;
        command.ExecuteNonQuery();
    }

    private bool TryVacuum(SqliteConnection connection, Guid id, bool automatic = false)
    {
        using var command = connection.CreateCommand();
        command.CommandTimeout = 2;
        command.CommandText = "PRAGMA freelist_count";
        var freePages = (long)command.ExecuteScalar()!;
        if (freePages == 0) return true;
        var size = ReadStorageBytes(id) ?? 0;
        command.CommandText = "PRAGMA page_size";
        if (automatic && freePages * (long)command.ExecuteScalar()! < Math.Min(16L * 1024 * 1024, size / 10)) return false;
        // VACUUM may require twice the main database size in additional temporary space.
        if (new DriveInfo(Path.GetPathRoot(DatabasePath(id))!).AvailableFreeSpace < size * 2 + 16 * 1024 * 1024) return false;
        try
        {
            command.CommandText = "VACUUM";
            command.ExecuteNonQuery();
            return true;
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6 or 13)
        {
            // Freed pages remain reusable. The idle maintenance pass retries.
            return false;
        }
    }

    // Only physical compaction is automatic. A tombstoned document was already
    // irreversibly deleted by its owner, so retain its ID and receipts but purge data.
    public Task CompactIdleDocumentsAsync(CancellationToken ct)
        => Task.Run(() =>
        {
            foreach (var id in DocumentIds())
            {
                ct.ThrowIfCancellationRequested();
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(DatabasePath(id)) < TimeSpan.FromMinutes(2)) continue;
                try
                {
                    using var lease = EnterWrite(id, ct, maintenance: true);
                    if (lease.Owner is null) continue;
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(DatabasePath(id)) < TimeSpan.FromMinutes(2)) continue;
                    using var connection = OpenMaintenance(id);
                    bool deleted;
                    using (var transaction = connection.BeginTransaction(deferred: false))
                    {
                        EnsureStorageOwner(connection, transaction, lease.Owner);
                        deleted = IsDeleted(connection, transaction);
                        if (deleted)
                        {
                            using var command = connection.CreateCommand();
                            command.Transaction = transaction;
                            command.CommandText = "SELECT EXISTS(SELECT 1 FROM snapshots)";
                            if ((long)command.ExecuteScalar()! != 0)
                            {
                                ClearJournalPayloads(connection, transaction);
                                command.CommandText = "DELETE FROM snapshots; DELETE FROM user_versions; DELETE FROM asset_content";
                                command.ExecuteNonQuery();
                            }
                        }
                        transaction.Commit();
                    }
                    TryVacuum(connection, id, automatic: !deleted);
                }
                catch (Exception error) when (IsCatalogReadError(error) || error is DocumentPersistenceVersionException or IOException ||
                    error is SqliteException { SqliteErrorCode: 5 or 6 or 13 })
                {
                    System.Diagnostics.Trace.TraceWarning("Idle document maintenance skipped {0}: {1}", id, error.GetType().Name);
                }
            }
        }, ct);
}
