using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using FigVam.Server.Documents;
using System.Text.Json;
using System.Text.Json.Serialization;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

// ChatGPT's file input contract is a short-lived URL plus file metadata.
public sealed record McpAssetFile(
    [property: JsonPropertyName("download_url")] string DownloadUrl,
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("mime_type")] string? MimeType = null,
    [property: JsonPropertyName("file_name")] string? FileName = null);

[McpServerToolType]
public sealed class McpAssetTools(IHttpContextAccessor accessor, IDocumentAssets assets, IDocumentCommandHandler handler, DocumentImageImport imageImport, IDocumentAssetUploadResultReader uploads)
{
    public const int MaxEncodedAssetLength = ((DocumentAssetValidator.MaxAssetBytes + 2) / 3) * 4;
    public const int MaxRequestBytes = 8 * 1024 * 1024;

    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId) { Source = "MCP" };

    [McpServerTool(Name = "list_assets", ReadOnly = true), Description("List document resource metadata, current coverAssetId (if set), and supported upload MIME types. Use set_document_cover to change or clear the cover. offset/limit independently page assets and font families, in document order. No binary data is returned. Optional revision or versionId, never both.")]
    public async Task<CallToolResult> ListAssets(long? revision = null, Guid? versionId = null, CancellationToken ct = default, int offset = 0, int limit = 50)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalid) return invalid;
        var result = await assets.ListAsync(Grant.DocumentId, Actor, revision, versionId, ct);
        return McpReadTools.Result(result.Code, result.Response is { } response ? new
        {
            response.DocumentId, response.Revision, response.CoverAssetId, assets = response.Assets.Skip(offset).Take(limit).Select(DisplayAsset), fonts = response.Fonts.Skip(offset).Take(limit),
            assetsTotal = response.Assets.Count, fontsTotal = response.Fonts.Count, offset, limit,
            hasMore = (long)offset + limit < Math.Max(response.Assets.Count, response.Fonts.Count),
            supportedContentTypes = DocumentAssetContentFormat.SupportedContentTypes,
            maxAssetBytes = DocumentAssetValidator.MaxAssetBytes,
            maxEncodedAssetLength = MaxEncodedAssetLength
        } : null);
    }

    [McpServerTool(Name = "get_asset_info", ReadOnly = true), Description("Read one image or uploaded font's metadata at a revision or saved version. Set download=true for a short-lived URL to download the exact original bytes (no Base64).")]
    public async Task<CallToolResult> GetAssetInfo(Guid assetId, long? revision = null, Guid? versionId = null, bool download = false, CancellationToken ct = default)
    {
        if (assetId == Guid.Empty) return McpReadTools.Result("INVALID_ID", null);
        var result = await assets.ListAsync(Grant.DocumentId, Actor, revision, versionId, ct);
        if (result.Response is not { } response) return McpReadTools.Result(result.Code, null);
        var asset = response.Assets.FirstOrDefault(a => a.Id == assetId);
        if (asset is null) return McpReadTools.Result("ASSET_NOT_FOUND", null);
        var link = download ? McpAssetDownloads.Create(accessor.HttpContext!, Grant, asset, response.Revision, versionId) : null;
        if (download && link is null)
            return McpReadTools.Result("ASSET_DOWNLOAD_UNAVAILABLE", null, "The public MCP endpoint is not configured.");
        return McpReadTools.Result("OK", new { response.DocumentId, response.Revision, asset = DisplayAsset(asset),
            downloadUrl = link?.Url, downloadExpiresAt = link?.ExpiresAt });
    }

    [McpServerTool(Name = "upload_asset"), Description("Upload exactly one source: file (ChatGPT file reference with download_url and file_id), url (HTTP(S) image URL), svg (raw SVG), or contentBase64 (requires contentType and standard padded Base64 without whitespace or a data URI). Prefer file for images attached in ChatGPT; do not convert the file to text. Use list_assets for supported MIME types and size limits. Original bytes are preserved. Optional name is a slash-separated image path (e.g. Illustration/Coast house); invalid explicit names are rejected. Use commandId for retries; use returned assetId in Image.properties.asset. Fonts require Base64 and font metadata.")]
    public async Task<CallToolResult> UploadAsset(string? contentType = null, string? contentBase64 = null,
        Guid? assetId = null, Guid? commandId = null, FontUploadMetadata? font = null, string? svg = null, string? url = null, string? name = null, McpAssetFile? file = null, CancellationToken ct = default)
    {
        var id = commandId ?? Guid.NewGuid();
        var requestedAsset = assetId ?? Guid.NewGuid();
        CallToolResult Error(string code, string message)
        {
            var data = JsonSerializer.SerializeToElement(new { status = "REJECTED", code, message, commandId = id });
            return new CallToolResult { IsError = true, StructuredContent = data,
                Content = [] };
        }
        if (id == Guid.Empty || requestedAsset == Guid.Empty)
            return Error("INVALID_ID", "commandId and assetId must be nonempty UUIDs.");
        var sources = (svg is null ? 0 : 1) + (url is null ? 0 : 1) + (contentBase64 is null ? 0 : 1) + (file is null ? 0 : 1);
        if (sources == 0) return Error("ASSET_SOURCE_REQUIRED", "Specify file, url, svg or contentBase64.");
        if (sources != 1) return Error("ASSET_SOURCE_CONFLICT", "Specify exactly one source.");
        if (font is not null && contentBase64 is null)
            return Error("INVALID_ASSET", "Font metadata is only valid for Base64 font uploads.");
        // File references use the same bounded, SSRF-protected image downloader as URL imports.
        // Never fetch an invented file ID or use it for authorization; only the supplied URL is downloaded.
        if (file is not null)
        {
            if (string.IsNullOrWhiteSpace(file.FileId) || file.FileId.Length > 256 ||
                !Uri.TryCreate(file.DownloadUrl, UriKind.Absolute, out var fileUri) || fileUri.Scheme != Uri.UriSchemeHttps)
                return Error("INVALID_ASSET_URL", "Expected an HTTPS file download_url and a nonempty file_id.");
            url = file.DownloadUrl;
            if (DocumentAssetValidator.IsImageContentType(file.MimeType ?? string.Empty))
                contentType ??= file.MimeType;
            if (name is null && !string.IsNullOrEmpty(file.FileName))
            {
                var suggested = Path.GetFileNameWithoutExtension(file.FileName.Replace('\\', '/'));
                if (ImageAssetNames.IsValid(suggested)) name = suggested;
            }
        }
        CommandResult result;
        if (url is not null)
        {
            result = await imageImport.ImportAsync(Grant.DocumentId, id, requestedAsset, url, contentType, Actor, ct, name);
        }
        else
        {
            byte[] bytes;
            if (svg is not null)
            {
                if (contentType is not null && contentType != "image/svg+xml")
                    return Error("ASSET_CONTENT_TYPE_MISMATCH", "SVG source requires image/svg+xml.");
                var encoded = EncodeSvg(svg);
                if (encoded.Content is not { } svgBytes)
                    return Error(encoded.Code, "Expected valid UTF-8 SVG source within 5 MiB.");
                bytes = svgBytes;
                contentType = "image/svg+xml";
            }
            else
            {
                if (!DocumentAssetContentFormat.IsSupported(contentType))
                    return Error("INVALID_ASSET", "Unsupported or missing resource MIME type.");
                if (DocumentFontValidator.IsFontContentType(contentType!) != (font is not null))
                    return Error("INVALID_ASSET", "Font uploads require family and face metadata; image uploads do not.");
                var decoded = DecodeContent(contentBase64);
                if (decoded.Content is not { } decodedBytes)
                    return Error(decoded.Code, decoded.Code == "ASSET_TOO_LARGE" ?
                        "Decoded resource exceeds 5 MiB." : "Expected standard padded Base64 without whitespace or a data URI.");
                bytes = decodedBytes;
            }
            result = await handler.HandleAsync(new UploadDocumentAssetCommand(
                Grant.DocumentId, id, requestedAsset, contentType!, bytes, font, name), Actor, ct);
        }
        if (!result.Accepted)
            return Error(result.Code, result.Explanation ?? ApiErrors.Create(400, result.Code).Detail ?? "Resource upload rejected.");
        // Use the original affected ID on command-stream retry, not a newly generated ID.
        if (result.AffectedIds is not { Count: 1 } affected || result.Revision is not { } revision ||
            !await uploads.IsAssetUploadResultAsync(result, Actor, ct))
            return Error("COMMAND_ID_IN_USE", "Use a unique commandId for each resource upload.");
        var manifest = await assets.ListAsync(Grant.DocumentId, Actor, revision, cancellationToken: ct);
        if (manifest.Response is not { } response)
            return Error(manifest.Code, "The command result exists, but its resource manifest could not be read.");
        var asset = response.Assets.FirstOrDefault(a => a.Id == affected[0]);
        if (asset is null)
            return Error("COMMAND_ID_IN_USE", "Use a unique commandId for each resource upload.");
        return McpReadTools.Result(result.Code, new
        {
            status = result.Code, result.DocumentId, result.CommandId, result.Revision, assetId = asset.Id, asset
        });
    }

    [McpServerTool(Name = "set_external_font"), Description("Register, replace or remove a document font face without uploading bytes. Only direct versioned HTTPS fonts.gstatic.com WOFF2 URLs are accepted. Supply FontUploadMetadata with stable family/face IDs; explicit null externalUrl removes an existing external face. Use list_assets to inspect the manifest. The existing per-text fontFallback applies when the CDN is unavailable.")]
    public async Task<CallToolResult> SetExternalFont(FontUploadMetadata font, string? externalUrl, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
    {
        var result = await handler.HandleAsync(new SetExternalFontFaceCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(),
            expectedRevision, font, externalUrl), Actor, ct);
        return result.Accepted ? Mutation(result) : McpReadTools.Result(result.Code, null, ApiErrors.Create(400, result.Code).Detail);
    }

    [McpServerTool(Name = "find_asset_usages", ReadOnly = true), Description("Find direct saved image references and report whether dynamic usage analysis is complete.")]
    public async Task<CallToolResult> FindAssetUsages(Guid assetId, long? revision = null, CancellationToken ct = default)
    {
        var result = await assets.FindUsagesAsync(Grant.DocumentId, assetId, Actor, ct, revision);
        return McpReadTools.Result(result.Code, result.Response);
    }

    [McpServerTool(Name = "edit_resource_folders"), Description("Atomically create, rename, move or delete a virtual folder, or move resources by stable ID. Kind is tokens or images; folder paths use slash separators, root is empty. Actions: create, rename, move-folder, delete, move-resources. For delete with contents pass promote=true.")]
    public async Task<CallToolResult> EditResourceFolders(string kind, string action, long expectedRevision,
        string? source = null, string? destination = null, IReadOnlyList<Guid>? resourceIds = null, bool promote = false,
        Guid? commandId = null, CancellationToken ct = default)
    {
        var result = await handler.HandleAsync(new EditResourceFoldersCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(),
            expectedRevision, kind, action, source, destination, resourceIds, promote), Actor, ct);
        return result.Accepted ? Mutation(result) : McpReadTools.Result(result.Code, null, ApiErrors.Create(409, result.Code).Detail);
    }

    [McpServerTool(Name = "update_asset_metadata"), Description("Atomically rename or move one or more images by stable AssetId and full slash-separated name.")]
    public async Task<CallToolResult> UpdateAssetMetadata(IReadOnlyDictionary<Guid, string> names, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Mutation(await handler.HandleAsync(new UpdateImageAssetMetadataCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), expectedRevision, names), Actor, ct));

    [McpServerTool(Name = "delete_asset"), Description("Atomically delete images only if there are no blocking saved references.")]
    public async Task<CallToolResult> DeleteAsset(IReadOnlyList<Guid> assetIds, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Mutation(await handler.HandleAsync(new DeleteImageAssetsCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), expectedRevision, assetIds), Actor, ct));

    [McpServerTool(Name = "replace_asset"), Description("Replace the verified bytes of an image while preserving its AssetId and name.")]
    public async Task<CallToolResult> ReplaceAsset(Guid assetId, string contentType, string contentBase64, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
    {
        var decoded = DecodeContent(contentBase64);
        if (decoded.Content is not { } bytes) return McpReadTools.Result(decoded.Code, null);
        return Mutation(await handler.HandleAsync(new ReplaceImageAssetCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), expectedRevision, assetId, contentType, bytes), Actor, ct));
    }

    private static DocumentAsset DisplayAsset(DocumentAsset asset) =>
        DocumentAssetValidator.IsImageContentType(asset.ContentType) && asset.Name is null
            ? asset with { Name = ImageAssetNames.EffectiveName(asset) } : asset;

    private static CallToolResult Mutation(CommandResult result) => McpReadTools.Result(result.Code, new
    {
        status = result.Code, result.DocumentId, result.CommandId, result.Revision, result.AffectedIds, result.Explanation
    });

    internal static (string Code, byte[]? Content) EncodeSvg(string svg)
    {
        if (svg.Length == 0) return ("INVALID_ASSET", null);
        var encoding = new UTF8Encoding(false, true);
        try
        {
            if (svg.StartsWith('\uFEFF')) svg = svg[1..];
            if (encoding.GetByteCount(svg) > DocumentAssetValidator.MaxAssetBytes) return ("ASSET_TOO_LARGE", null);
            var declaration = Regex.Match(svg, """\A<\?xml\s+[^?]*?\bencoding\s*=\s*['"]([^'"]+)['"]""",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (declaration.Success && !declaration.Groups[1].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                return ("INVALID_ASSET", null);
            return ("OK", encoding.GetBytes(svg));
        }
        catch (EncoderFallbackException) { return ("INVALID_ASSET", null); }
        catch (RegexMatchTimeoutException) { return ("INVALID_ASSET", null); }
    }

    // Bound allocation before decoding, reject non-Base64 inputs; never resolve client paths.
    internal static (string Code, byte[]? Content) DecodeContent(string? value)
    {
        if (string.IsNullOrEmpty(value)) return ("INVALID_ASSET", null);
        if (value.Length > MaxEncodedAssetLength) return ("ASSET_TOO_LARGE", null);
        if (value.Length % 4 != 0) return ("INVALID_ASSET", null);
        var padding = value.EndsWith("==", StringComparison.Ordinal) ? 2 : value.EndsWith('=') ? 1 : 0;
        var length = value.Length / 4 * 3 - padding;
        if (length > DocumentAssetValidator.MaxAssetBytes) return ("ASSET_TOO_LARGE", null);
        if (length <= 0) return ("INVALID_ASSET", null);
        foreach (var ch in value.AsSpan(0, value.Length - padding))
            if (!(ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/'))
                return ("INVALID_ASSET", null);
        var bytes = new byte[length];
        return Convert.TryFromBase64String(value, bytes, out var written) && written == length
            ? ("OK", bytes) : ("INVALID_ASSET", null);
    }
}
