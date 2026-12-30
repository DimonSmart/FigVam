using FigVam.Application.Documents;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FigVam.Server.Mcp;

// A credential has an independent runtime scope per document. No secret is retained here.
public sealed class McpDocumentGrant(Guid documentId, string userId)
{
    public Guid DocumentId { get; } = documentId;
    public string UserId { get; } = userId;
    public Guid SelectionId { get; init; } = Guid.NewGuid();
    internal DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    internal Guid PreviewScope { get; } = Guid.NewGuid();
    internal McpPackageUpload PackageUpload { get; } = new();
    private readonly CancellationTokenSource captureRevocation = new();
    public CancellationToken CaptureRevoked => captureRevocation.Token;
    internal void CancelCapture() => captureRevocation.Cancel();
    private readonly Dictionary<Guid, McpDocumentGrant> documents = new();

    // Called only under the account operation lease.
    internal McpDocumentGrant ForDocument(Guid id) =>
        documents.TryGetValue(id, out var grant) ? grant :
        documents[id] = new(id, UserId) { SelectionId = SelectionId };

    internal bool HasDocumentScope(Guid documentId, Guid scope) =>
        documents.TryGetValue(documentId, out var grant) && grant.PreviewScope == scope && !grant.CaptureRevoked.IsCancellationRequested;

    internal void ReleaseDocument(Guid id, PreviewSessionStore? sessions)
    {
        if (documents.Remove(id, out var grant)) grant.Release(sessions);
    }

    internal void Release(PreviewSessionStore? sessions)
    {
        CancelCapture();
        sessions?.ReleaseScope(PreviewScope);
        PackageUpload.Clear();
        foreach (var grant in documents.Values) grant.Release(sessions);
        documents.Clear();
    }
}

public sealed record McpConnectionInfo(Guid Id, string Name, string Kind, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt);
public sealed record McpIssuedToken(McpConnectionInfo Connection, string Token, string? Endpoint = null);

internal sealed record StoredMcpConnection(McpConnectionInfo Info, string? TokenHash);
internal sealed record StoredMcpAccount(bool Enabled, Guid[] Documents, StoredMcpConnection[] Connections, int? DocumentLimitOverride = null)
{
    public static StoredMcpAccount Empty { get; } = new(false, [], []);
}

// Single-server account state lives in SQLite, independent of the document databases.
// Each account's lease serializes MCP calls and permission changes. The database never
// contains a recoverable API token; the local tunnel remains process-scoped.
public sealed class McpAccessRegistry
{
    public const int InitialDocumentLimit = 8;
    public const int MaximumDocumentLimit = 1000;
    private int defaultDocumentLimit = InitialDocumentLimit;
    private readonly object sync = new();
    private readonly Dictionary<string, Account> accounts = new(StringComparer.Ordinal);
    private readonly string? connectionString;
    private readonly PreviewSessionStore? sessions;
    private McpDocumentGrant? tunnel;

    private sealed class Account(StoredMcpAccount state)
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal StoredMcpAccount State = state;
        internal readonly Dictionary<Guid, McpDocumentGrant> Grants = new();
    }

    public McpAccessRegistry(string? databasePath = null, PreviewSessionStore? sessions = null)
    {
        this.sessions = sessions;
        if (databasePath is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS McpAccounts (UserId TEXT PRIMARY KEY, State TEXT NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "CREATE TABLE IF NOT EXISTS McpSettings (Id INTEGER PRIMARY KEY CHECK(Id=1), DefaultDocumentLimit INTEGER NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT DefaultDocumentLimit FROM McpSettings WHERE Id=1";
        if (command.ExecuteScalar() is long savedLimit && savedLimit is >= 0 and <= MaximumDocumentLimit)
            defaultDocumentLimit = (int)savedLimit;
        command.CommandText = "SELECT UserId, State FROM McpAccounts";
        using var rows = command.ExecuteReader();
        while (rows.Read())
            accounts.Add(rows.GetString(0), new(JsonSerializer.Deserialize<StoredMcpAccount>(rows.GetString(1))!));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private Account Get(string userId)
    {
        lock (sync)
            return accounts.TryGetValue(userId, out var account) ? account : accounts[userId] = new(StoredMcpAccount.Empty);
    }

    private void Save(string userId, Account account, StoredMcpAccount state)
    {
        // Publish only after successful storage. All callers hold the account lease.
        if (connectionString is not null)
        {
            using var db = Open();
            using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO McpAccounts (UserId, State) VALUES ($user, $state) ON CONFLICT(UserId) DO UPDATE SET State=excluded.State";
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$state", JsonSerializer.Serialize(state));
            command.ExecuteNonQuery();
        }
        lock (sync) account.State = state;
    }

    public static bool ValidDocumentLimit(int limit) => limit is >= 0 and <= MaximumDocumentLimit;

    public int DefaultDocumentLimit { get { lock (sync) return defaultDocumentLimit; } }

    public (int? Override, int Effective, int Selected) DocumentLimits(string userId)
    {
        lock (sync)
        {
            var state = Get(userId).State;
            return (state.DocumentLimitOverride, state.DocumentLimitOverride ?? defaultDocumentLimit, state.Documents.Length);
        }
    }

    public void SetDefaultDocumentLimit(int limit)
    {
        if (!ValidDocumentLimit(limit)) throw new ArgumentOutOfRangeException(nameof(limit));
        lock (sync)
        {
            if (connectionString is not null)
            {
                using var db = Open();
                using var command = db.CreateCommand();
                command.CommandText = "INSERT INTO McpSettings (Id, DefaultDocumentLimit) VALUES (1, $limit) ON CONFLICT(Id) DO UPDATE SET DefaultDocumentLimit=excluded.DefaultDocumentLimit";
                command.Parameters.AddWithValue("$limit", limit);
                command.ExecuteNonQuery();
            }
            defaultDocumentLimit = limit;
        }
    }

    public async Task SetDocumentLimitOverrideAsync(string userId, int? limit, CancellationToken ct)
    {
        if (limit is int value && !ValidDocumentLimit(value)) throw new ArgumentOutOfRangeException(nameof(limit));
        using var lease = await LockAccountAsync(userId, ct);
        var account = Get(userId);
        Save(userId, account, account.State with { DocumentLimitOverride = limit });
    }

    public bool IsEnabled(string userId) { lock (sync) return Get(userId).State.Enabled; }
    public Guid[] Documents(string userId) { lock (sync) return [.. Get(userId).State.Documents]; }
    public McpConnectionInfo[] Connections(string userId)
    {
        lock (sync)
        {
            var entries = Get(userId).State.Connections.Select(c => c.Info);
            if (tunnel?.UserId == userId)
                entries = entries.Append(new(tunnel.SelectionId, "ChatGPT Tunnel (local)", "tunnel", tunnel.CreatedAt, null));
            return entries.ToArray();
        }
    }

    public async Task<IDisposable> LockAccountAsync(string userId, CancellationToken ct)
    {
        var gate = Get(userId).Gate;
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    public async Task SetEnabledAsync(string userId, bool enabled, CancellationToken ct)
    {
        using var lease = await LockAccountAsync(userId, ct);
        var account = Get(userId);
        Save(userId, account, account.State with { Enabled = enabled, Connections = enabled ? account.State.Connections : [] });
        if (!enabled) ReleaseAll(userId, account);
    }

    // Existing selections are not revoked by a quota change. While above the
    // effective limit, only keeping/removing previously selected documents is allowed.
    internal bool CanSetDocuments(string userId, Guid[] documents)
    {
        if (documents.Contains(Guid.Empty) || documents.Distinct().Count() != documents.Length) return false;
        lock (sync)
        {
            var state = Get(userId).State;
            return documents.Length <= (state.DocumentLimitOverride ?? defaultDocumentLimit) ||
                documents.All(state.Documents.Contains);
        }
    }

    // The controller checks editor rights within the account lease before calling this.
    internal bool SetDocuments(string userId, Guid[] documents)
    {
        if (!CanSetDocuments(userId, documents)) return false;
        var account = Get(userId);
        var removed = account.State.Documents.Except(documents).ToArray();
        Save(userId, account, account.State with { Documents = [.. documents] });
        foreach (var id in removed) ReleaseDocument(userId, account, id);
        return true;
    }

    internal bool AddDocument(string userId, Guid documentId) =>
        Documents(userId).Contains(documentId) || SetDocuments(userId, [.. Documents(userId), documentId]);

    internal bool CanAddDocument(string userId, Guid id)
    {
        lock (sync)
        {
            var state = Get(userId).State;
            return state.Documents.Contains(id) || state.Documents.Length < (state.DocumentLimitOverride ?? defaultDocumentLimit);
        }
    }

    // Creation/duplication is admitted via CanAddDocument under the same account
    // lease. A concurrent change of the global default must not strand the
    // already-created document outside the selection.
    internal void AddAdmittedDocument(string userId, Guid documentId)
    {
        var account = Get(userId);
        if (!account.State.Documents.Contains(documentId))
            Save(userId, account, account.State with { Documents = [.. account.State.Documents, documentId] });
    }

    public async Task<McpIssuedToken?> IssueTokenAsync(string userId, string name, CancellationToken ct)
    {
        using var lease = await LockAccountAsync(userId, ct);
        var account = Get(userId);
        if (!account.State.Enabled) return null;
        var token = "fvm_" + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var info = new McpConnectionInfo(Guid.NewGuid(), name, "token", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(90));
        Save(userId, account, account.State with { Connections = [.. account.State.Connections, new(info, Fingerprint(token))] });
        return new(info, token);
    }

    public async Task<McpConnectionInfo?> IssueOAuthAsync(string userId, string name, CancellationToken ct)
    {
        using var lease = await LockAccountAsync(userId, ct);
        var account = Get(userId);
        if (!account.State.Enabled) return null;
        var info = new McpConnectionInfo(Guid.NewGuid(), name, "oauth", DateTimeOffset.UtcNow, null);
        Save(userId, account, account.State with { Connections = [.. account.State.Connections, new(info, null)] });
        return info;
    }

    private static string Fingerprint(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static bool Active(StoredMcpConnection c) => c.Info.ExpiresAt is null || c.Info.ExpiresAt > DateTimeOffset.UtcNow;
    private McpDocumentGrant ResolveGrant(Account account, string userId, Guid id) =>
        account.Grants.TryGetValue(id, out var grant) ? grant :
        account.Grants[id] = new(Guid.Empty, userId) { SelectionId = id };

    public McpDocumentGrant? Resolve(string token)
    {
        if (token.Length != 47 || !token.StartsWith("fvm_", StringComparison.Ordinal)) return null;
        var hash = Fingerprint(token);
        lock (sync)
        {
            foreach (var (id, account) in accounts)
                if (account.State.Enabled && account.State.Connections.FirstOrDefault(c => c.TokenHash == hash && Active(c)) is { } connection)
                    return ResolveGrant(account, id, connection.Info.Id);
            return null;
        }
    }

    public McpDocumentGrant? ResolveOAuth(string userId, Guid id)
    {
        lock (sync)
        {
            var account = Get(userId);
            return account.State.Enabled && account.State.Connections.Any(c => c.Info.Id == id && c.Info.Kind == "oauth" && Active(c))
                ? ResolveGrant(account, userId, id) : null;
        }
    }

    public McpDocumentGrant? GetTunnelGrant()
    {
        lock (sync) return tunnel;
    }

    public async Task<bool> ConnectTunnelAsync(string userId, CancellationToken ct)
    {
        using var lease = await LockAccountAsync(userId, ct);
        lock (sync)
        {
            if (!Get(userId).State.Enabled || (tunnel is not null && tunnel.UserId != userId)) return false;
            tunnel ??= new(Guid.Empty, userId);
            return true;
        }
    }

    public async Task<IDisposable?> EnterAsync(McpDocumentGrant grant, CancellationToken ct)
    {
        var lease = await LockAccountAsync(grant.UserId, ct);
        lock (sync)
        {
            var account = Get(grant.UserId);
            if (account.State.Enabled && (ReferenceEquals(tunnel, grant) ||
                account.State.Connections.Any(c => c.Info.Id == grant.SelectionId && Active(c)) &&
                ReferenceEquals(account.Grants.GetValueOrDefault(grant.SelectionId), grant)))
                return lease;
        }
        lease.Dispose();
        return null;
    }

    // Call while holding the account lease. A removed/re-added document or
    // revoked connection never reactivates tickets from its previous scope.
    internal bool CanDownloadAsset(string userId, Guid connectionId, Guid documentId, Guid scope)
    {
        lock (sync)
        {
            var account = Get(userId);
            if (!account.State.Enabled || !account.State.Documents.Contains(documentId)) return false;
            var grant = tunnel?.UserId == userId && tunnel.SelectionId == connectionId ? tunnel :
                account.State.Connections.Any(c => c.Info.Id == connectionId && Active(c))
                    ? account.Grants.GetValueOrDefault(connectionId) : null;
            return grant?.HasDocumentScope(documentId, scope) == true;
        }
    }

    public async Task RevokeConnectionAsync(string userId, Guid id, CancellationToken ct)
    {
        using var lease = await LockAccountAsync(userId, ct);
        var account = Get(userId);
        Save(userId, account, account.State with { Connections = account.State.Connections.Where(c => c.Info.Id != id).ToArray() });
        lock (sync)
        {
            if (account.Grants.Remove(id, out var grant)) grant.Release(sessions);
            if (tunnel?.UserId == userId && tunnel.SelectionId == id)
            {
                tunnel.Release(sessions);
                tunnel = null;
            }
        }
    }

    public async Task RevokeAllAsync(string userId, CancellationToken ct)
    {
        using var lease = await LockAccountAsync(userId, ct);
        var account = Get(userId);
        Save(userId, account, account.State with { Connections = [] });
        ReleaseAll(userId, account);
    }

    private void ReleaseAll(string userId, Account account)
    {
        lock (sync)
        {
            foreach (var grant in account.Grants.Values) grant.Release(sessions);
            account.Grants.Clear();
            if (tunnel?.UserId == userId) { tunnel.Release(sessions); tunnel = null; }
        }
    }

    private void ReleaseDocument(string userId, Account account, Guid documentId)
    {
        lock (sync)
        {
            foreach (var grant in account.Grants.Values) grant.ReleaseDocument(documentId, sessions);
            if (tunnel?.UserId == userId) tunnel.ReleaseDocument(documentId, sessions);
        }
    }

    public async Task RevokeAsync(Guid documentId, string userId, CancellationToken ct)
    {
        using var lease = await LockAccountAsync(userId, ct);
        SetDocuments(userId, Documents(userId).Where(id => id != documentId).ToArray());
    }

    public async Task RevokeDocumentAsync(Guid documentId, CancellationToken ct)
    {
        string[] users;
        lock (sync) users = accounts.Where(pair => pair.Value.State.Documents.Contains(documentId)).Select(pair => pair.Key).ToArray();
        foreach (var user in users) await RevokeAsync(documentId, user, ct);
    }

    public Task RevokeUserAsync(string userId, CancellationToken ct) => SetEnabledAsync(userId, false, ct);

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? held = gate;
        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
