using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace FigVam.Server.Documents;

public sealed record ImportImageRequest(Guid CommandId, string Url, string? ContentType = null, string? Name = null);
public sealed record UpdateImageAssetMetadataRequest(Guid CommandId, long ExpectedRevision, IReadOnlyDictionary<Guid, string> Names);
public sealed record SetExternalFontFaceRequest(Guid CommandId, long ExpectedRevision, FontUploadMetadata Font, [property: System.Text.Json.Serialization.JsonRequired] string? ExternalUrl);
public sealed record DeleteImageAssetsRequest(Guid CommandId, long ExpectedRevision, IReadOnlyList<Guid> AssetIds);

[ApiController, Authorize, Route("api/v1/documents/{documentId}/assets")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403)]
[ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(409), ProducesResponseType<ApiError>(413)]
[ProducesResponseType<ApiError>(415), ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class DocumentAssetController(IDocumentCommandHandler handler, IDocumentAssets assets, IDocumentAuthorization authorization, DocumentImageImport imageImport) : ControllerBase
{
    // Permit one sentinel byte so a boundary-size upload receives HTTP 413 after body completion.
    // The application still rejects every asset above MaxAssetBytes.
    [HttpPut("{assetId}"), RequestSizeLimit(DocumentAssetValidator.MaxAssetBytes + 1)]
    [ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Upload a safe image asset through the document command stream")]
    [EndpointDescription("Raw PNG/APNG, JPEG, GIF, WebP or SVG image body, at most 5 MiB; commandId and assetId must be nonempty UUIDs. Raster images are validated with bounded decoding, including animation frames. SVG must be well-formed XML without DTDs and is displayed only through HTML img. Maximum dimension 4096, 4194304 pixels, 256 assets and 64 MiB per document. Editor or Owner required. Content, SHA-256, manifest, revision and event commit atomically. commandId retries return the original result; undo removes an asset only if references remain valid. Retained blobs are never collected in this version.")]
    public async Task<IActionResult> Upload(Guid documentId, Guid assetId, [FromQuery] Guid commandId, [FromQuery] string? name, [FromQuery] long? expectedRevision, [FromQuery] bool? replace, CancellationToken ct)
    {
        var actor = User.GetDocumentActor();
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
        if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var contentType) ||
            !DocumentAssetValidator.IsImageContentType(contentType.MediaType.ToString().ToLowerInvariant()))
        {
            await Request.Body.CopyToAsync(Stream.Null, ct);
            return StatusCode(415, ApiErrors.Create(415));
        }
        // Kestrel caps the request at MaxAssetBytes + one sentinel byte.
        // Finish reading the bounded request before returning 413: responding while
        // the client is still uploading can turn a valid rejection into a TCP reset.
        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, ct);
        if (body.Length > DocumentAssetValidator.MaxAssetBytes) return Error("ASSET_TOO_LARGE");
        var mime = contentType.MediaType.ToString().ToLowerInvariant();
        if (replace == true && expectedRevision is null) return Error("INVALID_REVISION");
        var result = replace == true
            ? await handler.HandleAsync(new ReplaceImageAssetCommand(documentId, commandId, expectedRevision!.Value, assetId, mime, body.ToArray()), actor, ct)
            : await handler.HandleAsync(new UploadDocumentAssetCommand(documentId, commandId, assetId, mime, body.ToArray(), Name: name), actor, ct);
        return result.Accepted ? Ok(new CommandResponse(result.Code, documentId, commandId, result.Revision!.Value,
            null, null, null, null, result.AffectedIds!)) : Error(result.Code);
    }

    [HttpPut("{assetId}/font"), RequestSizeLimit(DocumentAssetValidator.MaxAssetBytes + 1)]
    [ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Upload a font face to a document font family")]
    [EndpointDescription("Raw WOFF2, WOFF, TrueType, or OpenType body, at most 5 MiB. Supply a new familyId to create a family or its existing ID and exact name to add a face. Requires Editor or Owner. Font bytes and manifest are validated and saved atomically.")]
    public async Task<IActionResult> UploadFont(Guid documentId, Guid assetId, [FromQuery] Guid commandId,
        [FromQuery] Guid familyId, [FromQuery] string familyName, [FromQuery] Guid faceId,
        [FromQuery] string faceName, [FromQuery] int weightFrom, [FromQuery] int weightTo,
        [FromQuery] DocumentFontStyle style, CancellationToken ct)
    {
        var actor = User.GetDocumentActor();
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
        if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var contentType) ||
            !DocumentFontValidator.IsFontContentType(contentType.MediaType.ToString().ToLowerInvariant()))
        {
            await Request.Body.CopyToAsync(Stream.Null, ct);
            return StatusCode(415, ApiErrors.Create(415));
        }

        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, ct);
        if (body.Length > DocumentAssetValidator.MaxAssetBytes) return Error("ASSET_TOO_LARGE");

        var font = new FontUploadMetadata(familyId, familyName, faceId, faceName, weightFrom, weightTo, style);
        var result = await handler.HandleAsync(new UploadDocumentAssetCommand(
            documentId, commandId, assetId, contentType.MediaType.ToString().ToLowerInvariant(), body.ToArray(), Font: font), actor, ct);
        return CommandResultResponse(result, documentId, commandId);
    }

    [HttpPost("external-font"), RequestSizeLimit(16384)]
    [ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Register, replace or remove an external font face without storing font bytes")]
    [EndpointDescription("Only direct versioned HTTPS fonts.gstatic.com WOFF2 URLs are supported. Explicit null removes an existing external face. Editor or Owner required; expectedRevision is required.")]
    public async Task<IActionResult> SetExternalFont(Guid documentId, SetExternalFontFaceRequest request, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetExternalFontFaceCommand(documentId, request.CommandId,
            request.ExpectedRevision, request.Font, request.ExternalUrl), User.GetDocumentActor(), ct);
        return CommandResultResponse(result, documentId, request.CommandId);
    }

    [HttpPost("{assetId}/import"), RequestSizeLimit(16384)]
    [ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Import an external image as an autonomous document asset")]
    public async Task<IActionResult> Import(Guid documentId, Guid assetId, ImportImageRequest request, CancellationToken ct)
    {
        var result = await imageImport.ImportAsync(documentId, request.CommandId, assetId, request.Url,
            request.ContentType, User.GetDocumentActor(), ct, request.Name);
        return result.Accepted ? Ok(new CommandResponse(result.Code, documentId, request.CommandId, result.Revision!.Value,
            null, null, null, null, result.AffectedIds!)) : Error(result.Code);
    }

    [HttpPost("metadata"), ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Atomically rename or move image assets")]
    public async Task<IActionResult> UpdateMetadata(Guid documentId, UpdateImageAssetMetadataRequest request, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new UpdateImageAssetMetadataCommand(documentId, request.CommandId, request.ExpectedRevision, request.Names), User.GetDocumentActor(), ct);
        return CommandResultResponse(result, documentId, request.CommandId);
    }

    [HttpPost("delete"), ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Atomically delete unused image assets")]
    public async Task<IActionResult> Delete(Guid documentId, DeleteImageAssetsRequest request, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new DeleteImageAssetsCommand(documentId, request.CommandId, request.ExpectedRevision, request.AssetIds), User.GetDocumentActor(), ct);
        return CommandResultResponse(result, documentId, request.CommandId);
    }

    [HttpGet("{assetId}/usages"), ProducesResponseType<ImageAssetUsageReport>(200)]
    [EndpointSummary("Find saved image asset references")]
    public async Task<IActionResult> Usages(Guid documentId, Guid assetId, [FromQuery] long? revision, CancellationToken ct)
    {
        var result = await assets.FindUsagesAsync(documentId, assetId, User.GetDocumentActor(), ct, revision);
        return result.Response is { } response ? Ok(response) : Error(result.Code);
    }

    private IActionResult CommandResultResponse(CommandResult result, Guid documentId, Guid commandId) =>
        result.Accepted ? Ok(new CommandResponse(result.Code, documentId, commandId, result.Revision!.Value,
            null, null, null, null, result.AffectedIds!)) : Error(result.Code);

    [HttpGet, ProducesResponseType<DocumentAssetsResponse>(200)]
    [EndpointSummary("Read a bounded asset manifest at a revision or saved version")]
    [EndpointDescription("Omit selectors for current draft; supply revision or versionId, never both. Returns at most 256 immutable manifest entries, without content. Current document read permission is required, including for saved versions.")]
    public async Task<IActionResult> List(Guid documentId, [FromQuery] long? revision, [FromQuery] Guid? versionId, CancellationToken ct)
    {
        var result = await assets.ListAsync(documentId, User.GetDocumentActor(), revision, versionId, ct);
        return result.Response is { } response ? Ok(response) : Error(result.Code);
    }

    [HttpGet("{assetId}"), DocumentAssetProduces, ProducesResponseType<FileContentResult>(200)]
    [EndpointSummary("Read verified image or font bytes from a document snapshot")]
    [EndpointDescription("Requires current document read permission and asset membership in the selected draft revision or saved version. revision and versionId are mutually exclusive. Returns the asset MIME type with no-store, nosniff, sandbox CSP and SHA-256 ETag; no public storage URLs or redirects. At most 5 MiB.")]
    public async Task<IActionResult> Read(Guid documentId, Guid assetId, [FromQuery] long? revision, [FromQuery] Guid? versionId, [FromQuery] bool? thumbnail, CancellationToken ct)
    {
        var result = await assets.ReadAsync(documentId, assetId, User.GetDocumentActor(), revision, versionId, ct);
        if (result.Content is not { } content) return Error(result.Code);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.ETag = "\"" + content.Asset.Sha256 + "\"";
        Response.Headers["X-Document-Revision"] = result.Revision!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (thumbnail == true && content.Asset.ContentType != "image/svg+xml")
        {
            if (!DocumentAssetValidator.IsImageContentType(content.Asset.ContentType)) return Error("INVALID_ASSET");
            var png = SafeRasterImage.Thumbnail(content.Asset, content.Content, ct);
            if (png is null) return Error("ASSET_CONTENT_UNAVAILABLE");
            Response.Headers.ETag = "\"" + content.Asset.Sha256 + "-thumb256\"";
            return File(png, "image/png");
        }
        return File(content.Content, content.Asset.ContentType);
    }

    private ObjectResult Error(string code)
    {
        var status = code switch
        {
            "FORBIDDEN" => 403,
            "DOCUMENT_NOT_FOUND" or "ASSET_NOT_FOUND" or "FONT_FACE_NOT_FOUND" or "VERSION_NOT_FOUND" or "REVISION_UNAVAILABLE" => 404,
            "STORAGE_QUOTA_EXCEEDED" or "RESOURCE_FOLDER_CONFLICT" or "DUPLICATE_ID" or "ASSET_LIMIT_EXCEEDED" or "COMMAND_ID_IN_USE" or "REVISION_CONFLICT" or "DUPLICATE_ASSET_NAME" or "ASSET_IN_USE" => 409,
            "ASSET_TOO_LARGE" => 413,
            "ASSET_CONTENT_UNAVAILABLE" => 500,
            _ => 400
        };
        return StatusCode(status, ApiErrors.Create(status, code));
    }
}

internal sealed class DocumentAssetProducesAttribute : ProducesAttribute
{
    public DocumentAssetProducesAttribute()
        : base("application/json", DocumentAssetContentFormat.SupportedContentTypes.ToArray()) { }
}
