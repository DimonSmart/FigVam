using System.Collections.Concurrent;
using FigVam.Application.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

public sealed partial class SqliteDocumentJournal : IDocumentStorage
{
    // One hosted server process; independent storage owners may write in parallel.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> storageLocks = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim transferLock = new(1, 1);
    private readonly long? quotaBytes;
    private const string QuotaExceeded = "STORAGE_QUOTA_EXCEEDED";
    private string DatabasePath(Guid id) => Path.Combine(directory, $"{id:N}.sqlite");

    private IEnumerable<Guid> DocumentIds() => Directory.EnumerateFiles(directory, "*.sqlite")
        .Select(Path.GetFileNameWithoutExtension)
        .Where(name => Guid.TryParseExact(name, "N", out var id) && id != Guid.Empty && name == id.ToString("N"))
        .Select(name => Guid.ParseExact(name!, "N"));

    private static string? ReadStorageOwner(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='storage_owner')";
        if ((long)command.ExecuteScalar()! != 0)
        {
            command.CommandText = "SELECT actor_id FROM storage_owner WHERE singleton=1";
            if (command.ExecuteScalar() is string owner) return owner;
        }
        // Existing databases did not record the creator separately. The earliest
        // surviving Owner is the deterministic migration default.
        command.CommandText = "SELECT actor_id FROM members WHERE role='Owner' ORDER BY rowid LIMIT 1";
        return command.ExecuteScalar() as string;
    }

    private static void EnsureStorageOwner(SqliteConnection connection, SqliteTransaction transaction, string? owner)
    {
        if (owner is null) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='storage_owner')";
        if ((long)command.ExecuteScalar()! != 0)
        {
            command.CommandText = "SELECT actor_id FROM storage_owner WHERE singleton=1";
            if (command.ExecuteScalar() is string) return;
        }
        command.CommandText = "CREATE TABLE IF NOT EXISTS storage_owner(singleton INTEGER PRIMARY KEY CHECK(singleton=1), actor_id TEXT NOT NULL); INSERT OR IGNORE INTO storage_owner VALUES(1,$owner)";
        command.Parameters.AddWithValue("$owner", owner);
        command.ExecuteNonQuery();
    }

    private string? ReadStorageOwner(Guid id)
    {
        if (!File.Exists(DatabasePath(id))) return null;
        try
        {
            using var connection = OpenRead(id, validateSchema: false);
            return ReadStorageOwner(connection);
        }
        catch (Exception error) when (IsCatalogReadError(error)) { return null; }
    }

    private long? OwnedBytes(string owner, Guid? excluding = null)
    {
        long? total = 0;
        foreach (var id in DocumentIds())
            if (id != excluding && ReadStorageOwner(id) == owner)
                total += ReadStorageBytes(id);
        return total;
    }

    // One catalog pass for the admin view. Charge bytes exactly as the quota
    // does (including history and any retained deleted databases), but count
    // only non-deleted documents. Shared documents belong to their storage owner.
    public Task<IReadOnlyDictionary<string, OwnerStorageUsage>> ReadOwnerUsageAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<string, OwnerStorageUsage>>(() =>
        {
            var byOwner = new Dictionary<string, List<OwnerDocumentStorageUsage>>(StringComparer.Ordinal);
            foreach (var id in DocumentIds())
            {
                ct.ThrowIfCancellationRequested();
                string? owner;
                bool? deleted = null;
                string? name = null;
                try
                {
                    using var connection = OpenRead(id, validateSchema: false);
                    using var transaction = connection.BeginTransaction(deferred: true);
                    owner = ReadStorageOwner(connection, transaction);
                    try { deleted = IsDeleted(connection, transaction); }
                    catch (Exception error) when (IsCatalogReadError(error)) { }
                    if (deleted == false)
                    {
                        try
                        {
                            if (ReadMetadata(connection, transaction) is { } metadata)
                            {
                                ValidateCatalogIdentity(id, metadata);
                                name = metadata.Name;
                            }
                        }
                        catch (Exception error) when (IsCatalogReadError(error)) { }
                    }
                }
                catch (Exception error) when (IsCatalogReadError(error)) { continue; }
                if (owner is null) continue;
                if (!byOwner.TryGetValue(owner, out var documents)) byOwner[owner] = documents = [];
                documents.Add(new(name, ReadStorageBytes(id), deleted));
            }
            return byOwner.ToDictionary(pair => pair.Key, pair => new OwnerStorageUsage(
                pair.Value.Any(document => document.IsDeleted is null) ? null : pair.Value.Count(document => document.IsDeleted == false),
                pair.Value.Any(document => document.StorageBytes is null) ? null : pair.Value.Sum(document => document.StorageBytes),
                pair.Value.OrderByDescending(document => document.StorageBytes).ThenBy(document => document.Name, StringComparer.Ordinal).ToArray()),
                StringComparer.Ordinal);
        }, ct);

    // Creation can remove an uncommitted database on failure. Hold a directory-wide
    // file lease across the existence check, SQLite transaction and cleanup, including
    // when another journal instance or process opens the same storage directory.
    // The lock file is permanent: unlinking it would allow overlapping leases.
    private async Task<FileStream> EnterCreationAsync(CancellationToken ct)
    {
        var path = Path.Combine(directory, ".document-creation.lock");
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(50, ct);
            }
        }
    }

    private sealed class GateLease : IDisposable
    {
        private readonly SemaphoreSlim? gate;
        public GateLease(SemaphoreSlim? gate, CancellationToken ct) { this.gate = gate; gate?.Wait(ct); }
        public void Dispose() => gate?.Release();
    }

    private sealed class WriteLease(GateLease gate, string? owner, long? limit, bool denied) : IDisposable
    {
        public string? Owner { get; } = owner;
        public long? Limit { get; } = limit;
        public bool Denied { get; } = denied;
        public void Dispose() => gate.Dispose();
    }

    private WriteLease EnterWrite(Guid id, CancellationToken ct, string? creator = null, bool maintenance = false)
    {
        while (true)
        {
            var owner = ReadStorageOwner(id) ?? creator;
            var gate = new GateLease(owner is null ? null : storageLocks.GetOrAdd(owner, _ => new(1, 1)), ct);
            try
            {
                // A waiting write must not charge a former owner after an ownership transfer.
                if ((ReadStorageOwner(id) ?? creator) != owner) { gate.Dispose(); continue; }
                return Budget(id, owner, gate, maintenance);
            }
            catch { gate.Dispose(); throw; }
        }
    }

    private WriteLease EnterSuccessorWrite(Guid id, string owner, CancellationToken ct)
    {
        var gate = new GateLease(storageLocks.GetOrAdd(owner, _ => new(1, 1)), ct);
        try { return Budget(id, owner, gate, false); }
        catch { gate.Dispose(); throw; }
    }

    private WriteLease Budget(Guid id, string? owner, GateLease gate, bool maintenance)
    {
        if (quotaBytes is null || owner is null || maintenance) return new(gate, owner, null, false);
        long? otherBytes = OwnedBytes(owner, id);
        var current = File.Exists(DatabasePath(id)) ? ReadStorageBytes(id) : 0;
        long? limit = quotaBytes - otherBytes;
        return new(gate, owner, limit, limit is null || current is null || current >= limit);
    }

    private static void ApplyPageLimit(SqliteConnection connection, long? limit)
    {
        if (limit is null) return;
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA page_size";
        var size = (long)command.ExecuteScalar()!;
        long pages = limit.Value / size;
        if (pages < 1) throw new StorageQuotaException();
        command.CommandText = $"PRAGMA max_page_count={pages}";
        if ((long)command.ExecuteScalar()! > pages) throw new StorageQuotaException();
    }

    private sealed class StorageQuotaException : Exception { }
    private static bool IsQuotaFailure(Exception error, WriteLease lease)
        => error is StorageQuotaException || lease.Limit is not null && error is SqliteException { SqliteErrorCode: 13 };

    public Task<DocumentStorageUsage> ReadStorageUsageAsync(DocumentActor actor, Guid? documentId = null, CancellationToken ct = default)
        => Task.Run(() =>
        {
            if (documentId is not Guid id) return Usage(actor.Id, true);
            if (!File.Exists(DatabasePath(id))) return new DocumentStorageUsage("FORBIDDEN", null, quotaBytes, false, false);
            string? owner;
            long freePageBytes;
            int versionCount;
            using (var connection = OpenRead(id, validateSchema: false))
            using (var transaction = connection.BeginTransaction(deferred: true))
            {
                if (IsDeleted(connection, transaction) || ReadRole(connection, transaction, actor.Id) is null)
                    return new DocumentStorageUsage("FORBIDDEN", null, quotaBytes, false, false);
                owner = ReadStorageOwner(connection, transaction);
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "PRAGMA page_size";
                var pageSize = (long)command.ExecuteScalar()!;
                command.CommandText = "PRAGMA freelist_count";
                freePageBytes = checked(pageSize * (long)command.ExecuteScalar()!);
                command.CommandText = "SELECT COUNT(*) FROM user_versions";
                versionCount = checked((int)(long)command.ExecuteScalar()!);
            }
            var own = owner == actor.Id;
            return Usage(owner, own) with { DocumentBytes = ReadStorageBytes(id), FreePageBytes = own ? freePageBytes : null, SavedVersionCount = own ? versionCount : null };
        }, ct);

    private DocumentStorageUsage Usage(string? owner, bool own)
    {
        var used = owner is null ? null : OwnedBytes(owner);
        return new("OK", own ? used : null, quotaBytes, quotaBytes is not null && (used is null || used >= quotaBytes), own);
    }
}
