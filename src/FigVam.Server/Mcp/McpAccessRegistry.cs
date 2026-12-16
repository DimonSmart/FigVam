using FigVam.Application.Documents;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace FigVam.Server.Mcp;

// Secrets exist exclusively in this process. Never serialize or log a grant.
public sealed class McpDocumentGrant
{
    internal McpDocumentGrant(Guid documentId, string userId, bool workspaceAccess = false)
    {
        DocumentId = documentId;
        UserId = userId;
        WorkspaceAccess = workspaceAccess;
        Token = "fvm_" + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        CreatedAt = DateTimeOffset.UtcNow;
    }

    // A request-local view of the same explicitly authorized workspace grant.
    // It never becomes a registered token or changes the origin selection.
    private McpDocumentGrant(McpDocumentGrant origin, Guid documentId)
    {
        DocumentId = documentId; UserId = origin.UserId; WorkspaceAccess = origin.WorkspaceAccess;
        Token = origin.Token; CreatedAt = origin.CreatedAt; PreviewScope = origin.PreviewScope;
        captureRevocation = origin.captureRevocation;
        PackageUpload = origin.PackageUpload;
    }
    internal McpDocumentGrant ForDocument(Guid documentId) => documentId == DocumentId ? this :
        WorkspaceAccess ? new(this, documentId) : throw new InvalidOperationException("Document scope mismatch.");
    internal McpPackageUpload PackageUpload { get; } = new();
    public bool WorkspaceAccess { get; }
    public Guid DocumentId { get; }
    public string UserId { get; }
    public string Token { get; }
    public DateTimeOffset CreatedAt { get; }
    internal Guid PreviewScope { get; } = Guid.NewGuid();
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal volatile bool Revoking;
    private readonly CancellationTokenSource captureRevocation = new();
    public CancellationToken CaptureRevoked => captureRevocation.Token;
    internal void CancelCapture() => captureRevocation.Cancel();
}

public sealed class McpAccessRegistry(PreviewSessionStore? sessions = null)
{
    private readonly object sync = new();
    private readonly Dictionary<(Guid, string), McpDocumentGrant> grants = new();
    private readonly Dictionary<string, McpDocumentGrant> tokens = new(StringComparer.Ordinal);
    private McpDocumentGrant? tunnelGrant;

    public McpDocumentGrant? GetTunnelGrant()
    {
        lock (sync) return tunnelGrant;
    }

    // Exactly one explicit selection, independent of direct client grants.
    public McpDocumentGrant? GrantTunnel(Guid documentId, string userId, bool workspaceAccess = false)
    {
        lock (sync)
        {
            if (tunnelGrant is not null)
                return !tunnelGrant.Revoking && tunnelGrant.DocumentId == documentId && tunnelGrant.UserId == userId && tunnelGrant.WorkspaceAccess == workspaceAccess ? tunnelGrant : null;
            return tunnelGrant = new McpDocumentGrant(documentId, userId, workspaceAccess);
        }
    }

    public async Task RevokeTunnelAsync(Guid documentId, string userId, CancellationToken ct)
    {
        var grant = GetTunnelGrant();
        if (grant is not null && grant.DocumentId == documentId && grant.UserId == userId)
            await RevokeAsync(grant, ct);
    }

    private static string Fingerprint(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public McpDocumentGrant Grant(Guid documentId, string userId, bool workspaceAccess = false)
    {
        lock (sync)
        {
            if (grants.TryGetValue((documentId, userId), out var existing))
                return existing;
            var grant = new McpDocumentGrant(documentId, userId, workspaceAccess);
            tokens.Add(Fingerprint(grant.Token), grant);
            grants.Add((documentId, userId), grant);
            return grant;
        }
    }

    public McpDocumentGrant? GetStatus(Guid documentId, string userId)
    {
        lock (sync) return grants.GetValueOrDefault((documentId, userId)) is { Revoking: false } grant ? grant : null;
    }

    public McpDocumentGrant? Resolve(string token)
    {
        if (token.Length != 47 || !token.StartsWith("fvm_", StringComparison.Ordinal)) return null;
        lock (sync) return tokens.GetValueOrDefault(Fingerprint(token)) is { Revoking: false } grant ? grant : null;
    }

    // Hold the lease until the domain operation has completed, including its durable commit.
    // Revocation waits for an admitted operation and prevents queued operations from starting.
    public async Task<IDisposable?> EnterAsync(McpDocumentGrant grant, CancellationToken ct)
    {
        if (grant.Revoking) return null;
        await grant.Gate.WaitAsync(ct);
        lock (sync)
        {
            if (!grant.Revoking && (ReferenceEquals(tunnelGrant, grant) || ReferenceEquals(grants.GetValueOrDefault((grant.DocumentId, grant.UserId)), grant)))
                return new Lease(grant.Gate);
        }
        grant.Gate.Release();
        return null;
    }

    // Membership changes revoke both kinds of access. The direct UI uses RevokeDirectAsync.
    public Task RevokeAsync(Guid documentId, string userId, CancellationToken ct) =>
        RevokeMatchingAsync(g => g.UserId == userId && (g.DocumentId == documentId || g.WorkspaceAccess), ct);

    public async Task RevokeDirectAsync(Guid documentId, string userId, CancellationToken ct)
    {
        McpDocumentGrant? grant;
        lock (sync) grant = grants.GetValueOrDefault((documentId, userId));
        if (grant is not null) await RevokeAsync(grant, ct);
    }

    public async Task RevokeAsync(McpDocumentGrant grant, CancellationToken ct)
    {
        // Once revocation starts, finish even if the HTTP caller disconnects.
        // Mark before waiting so queued operations cannot acquire a new lease.
        lock (sync)
        {
            ct.ThrowIfCancellationRequested();
            grant.Revoking = true;
        }
        await DrainRevocationAsync(grant);
    }

    private async Task DrainRevocationAsync(McpDocumentGrant grant)
    {
        try { grant.CancelCapture(); }
        finally
        {
            await grant.Gate.WaitAsync(CancellationToken.None);
            try { Remove(grant); }
            finally { grant.Gate.Release(); }
        }
    }

    public Task RevokeDocumentAsync(Guid documentId, CancellationToken ct) => RevokeMatchingAsync(g => g.DocumentId == documentId, ct);

    public Task RevokeUserAsync(string userId, CancellationToken ct) => RevokeMatchingAsync(g => g.UserId == userId, ct);

    private async Task RevokeMatchingAsync(Func<McpDocumentGrant, bool> matches, CancellationToken ct)
    {
        McpDocumentGrant[] snapshot;
        lock (sync)
        {
            var active = grants.Values.AsEnumerable();
            if (tunnelGrant is { } tunnel) active = active.Append(tunnel);
            ct.ThrowIfCancellationRequested();
            snapshot = active.Where(matches).ToArray();
            foreach (var grant in snapshot) grant.Revoking = true;
        }
        await Task.WhenAll(snapshot.Select(DrainRevocationAsync));
    }

    // Only call while holding this grant's operation lease.
    internal void Remove(McpDocumentGrant grant)
    {
        grant.Revoking = true;
        grant.CancelCapture();
        // No operation with this grant can register a new session after the lease drains.
        sessions?.ReleaseScope(grant.PreviewScope);
        grant.PackageUpload.Clear();
        lock (sync)
        {
            if (ReferenceEquals(tunnelGrant, grant))
            {
                tunnelGrant = null;
                return;
            }
            if (!ReferenceEquals(grants.GetValueOrDefault((grant.DocumentId, grant.UserId)), grant))
                return;
            grants.Remove((grant.DocumentId, grant.UserId));
            tokens.Remove(Fingerprint(grant.Token));
        }
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? held = gate;
        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
