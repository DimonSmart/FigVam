using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using Microsoft.AspNetCore.DataProtection;

namespace FigVam.Server.Mcp;

// A short-lived, read-only capability for exactly one existing resource.
// The URL contains no account credential, raw bytes or public storage path.
internal static class McpAssetDownloads
{
    internal const string Route = "/api/v1/mcp-asset-download";
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    internal sealed record Ticket(string UserId, Guid ConnectionId, Guid DocumentId, Guid Scope,
        Guid AssetId, long? Revision, Guid? VersionId);
    internal sealed record Link(string Url, DateTimeOffset ExpiresAt);

    internal static ITimeLimitedDataProtector Protector(IDataProtectionProvider provider) =>
        provider.CreateProtector("FigVam.Mcp.AssetDownload.v1").ToTimeLimitedDataProtector();

    internal static Link? Create(HttpContext http, McpDocumentGrant grant, DocumentAsset asset, long revision, Guid? versionId)
    {
        if (McpServiceRegistration.PublicEndpoint(http.RequestServices) is not { } endpoint) return null;
        var expires = DateTimeOffset.UtcNow.Add(Lifetime);
        var ticket = new Ticket(grant.UserId, grant.SelectionId, grant.DocumentId, grant.PreviewScope,
            asset.Id, versionId is null ? revision : null, versionId);
        var proof = Protector(http.RequestServices.GetRequiredService<IDataProtectionProvider>())
            .Protect(JsonSerializer.Serialize(ticket), expires);
        return new(new Uri(endpoint, Route + "?ticket=" + Uri.EscapeDataString(proof)).AbsoluteUri, expires);
    }

    internal static Ticket? Unprotect(IDataProtectionProvider protection, string? proof)
    {
        if (string.IsNullOrEmpty(proof) || proof.Length > 4096) return null;
        try { return JsonSerializer.Deserialize<Ticket>(Protector(protection).Unprotect(proof)); }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException or ArgumentException)
        { return null; }
    }

    internal static async Task<IResult> ReadAsync(HttpContext context, string? ticket, IDataProtectionProvider protection,
        McpAccessRegistry registry, IDocumentAssets assets, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        if (Unprotect(protection, ticket) is not { } grant) return Results.NotFound();
        using var lease = await registry.LockAccountAsync(grant.UserId, ct);
        if (!registry.CanDownloadAsset(grant.UserId, grant.ConnectionId, grant.DocumentId, grant.Scope) ||
            !await McpServiceRegistration.CanEditAsync(context.RequestServices, grant.DocumentId, grant.UserId, ct))
            return Results.NotFound();
        var result = await assets.ReadAsync(grant.DocumentId, grant.AssetId, new DocumentActor(grant.UserId) { Source = "MCP" },
            grant.Revision, grant.VersionId, ct);
        if (result.Content is not { } content) return Results.NotFound();
        context.Response.Headers.ETag = "\"" + content.Asset.Sha256 + "\"";
        context.Response.Headers["X-Document-Revision"] = result.Revision!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var fileName = content.Asset.Id.ToString("D") + DocumentAssetContentFormat.Extension(content.Asset.ContentType);
        return Results.File(content.Content, content.Asset.ContentType, fileName);
    }
}
