using System.ComponentModel;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Server.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpCompareTools(IHttpContextAccessor accessor, ScreenComparisonService comparison,
    ExternalImageDownloader downloader)
{
    [McpServerTool(Name = "compare_screen", ReadOnly = true),
     Description("Compare an actual screen or exact Preview session state with a same-size external screenshot. referenceSide External (default) corrects Preview toward the screenshot; Preview corrects the external implementation toward the design. Supply externalAssetId or a transient file (preferred for attachments) or standard Base64 screenshot. Returns compact correction vectors and intersecting Preview node candidates, not proven edits. Reports strict changed counts, motion, likely antialiasing and unexplained residuals separately. includeImage returns a PNG map (blue motion, yellow likely antialiasing, orange residual). No document changes; transient images are not stored.")]
    public async Task<CallToolResult> CompareScreen(Guid? screenId = null, Guid? previewSessionId = null,
        long? previewSessionVersion = null, long? revision = null, string? theme = null,
        Guid? externalAssetId = null, string referenceSide = "External", string? expectedExternalSha256 = null,
        McpAssetFile? file = null, string? contentBase64 = null, string? contentType = null, bool includeImage = false,
        CancellationToken ct = default)
    {
        var http = accessor.HttpContext!;
        var grant = (McpDocumentGrant)http.Items[McpServiceRegistration.GrantKey]!;
        if ((externalAssetId is null ? 0 : 1) + (file is null ? 0 : 1) + (contentBase64 is null ? 0 : 1) != 1)
            return McpReadTools.Result("INVALID_COMPARISON_REQUEST", null, "Supply exactly one external screenshot source.");
        byte[]? bytes = null;
        if (file is not null)
        {
            if (string.IsNullOrWhiteSpace(file.FileId) || file.FileId.Length > 256 ||
                !Uri.TryCreate(file.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                return McpReadTools.Result("INVALID_ASSET_URL", null);
            var downloaded = await downloader.DownloadAsync(file.DownloadUrl, ct);
            if (downloaded.Content is null) return McpReadTools.Result(downloaded.Code, null);
            bytes = downloaded.Content;
            if (contentType is null && file.MimeType is "image/png" or "image/jpeg" or "image/webp") contentType = file.MimeType;
        }
        else if (contentBase64 is not null)
        {
            var decoded = McpAssetTools.DecodeContent(contentBase64);
            if (decoded.Content is null) return McpReadTools.Result(decoded.Code, null);
            bytes = decoded.Content;
        }
        var result = await comparison.CompareAsync(grant, new(new DocumentActor(grant.UserId), grant.PreviewScope),
            new(screenId, previewSessionId, previewSessionVersion, revision, theme, externalAssetId, referenceSide,
                expectedExternalSha256, ContentType: contentType), bytes, includeImage, false, ct);
        if (grant.CaptureRevoked.IsCancellationRequested ||
            !await McpServiceRegistration.CanEditAsync(http.RequestServices, grant.DocumentId, grant.UserId, ct))
            return McpReadTools.Result("FORBIDDEN", null);
        if (result.Receipt is not { } receipt) return McpReadTools.Result(result.Code, null, result.Detail);
        if (includeImage && result.MotionPng is { Length: > ScreenCaptureResult.MaxPngBytes })
            return McpReadTools.Result("IMAGE_TOO_LARGE", null, "Map exceeds image limit; retry without includeImage for numeric evidence.");
        return new CallToolResult
        {
            StructuredContent = JsonSerializer.SerializeToElement(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Content = result.MotionPng is { } png && png.Length <= ScreenCaptureResult.MaxPngBytes
                ? [ImageContentBlock.FromBytes(png, "image/png")] : []
        };
    }
}
