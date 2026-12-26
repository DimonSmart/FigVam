using FigVam.Application.Documents;
using FigVam.Domain.Documents;

namespace FigVam.Server.Documents;

// Coordinate network operations outside the durable document writer transaction.
public sealed class DocumentImageImport(ExternalImageDownloader downloader, IDocumentAuthorization authorization,
    IDocumentCommandHandler handler, IDocumentCommandResultReader results, IDocumentAssetUploadResultReader uploads,
    AssetImportLocks locks)
{
    private static string? SuggestedName(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var segment = uri.Segments.LastOrDefault()?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(segment)) return null;
        var name = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(segment));
        return ImageAssetNames.IsValid(name) ? name : null;
    }

    public async Task<CommandResult> ImportAsync(Guid documentId, Guid commandId, Guid assetId, string? url,
        string? contentType, DocumentActor actor, CancellationToken ct, string? name = null)
    {
        CommandResult Error(string code) => new(documentId, commandId, code, null, actor.Id, null, DateTimeOffset.UtcNow)
            { Source = actor.Source };
        if (documentId == Guid.Empty || commandId == Guid.Empty || assetId == Guid.Empty) return Error("INVALID_ID");
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var commandLease = await locks.EnterCommandAsync(documentId, commandId, deadline.Token);
            if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
            if (await results.ReadResultAsync(documentId, commandId, actor, ct) is { } original)
                return await VerifyAsync(original);
            // An explicit name is not just a filename suggestion. Reject malformed
            // paths before starting network work, while preserving command retries.
            if (name is not null && !ImageAssetNames.IsValid(name)) return Error("INVALID_RESOURCE_PATH");

            using var downloadLease = await locks.EnterDownloadAsync(documentId, deadline.Token);
            if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
            var downloaded = await downloader.DownloadAsync(url, deadline.Token);
            if (downloaded.Content is not { } bytes) return Error(downloaded.Code);
            deadline.Token.ThrowIfCancellationRequested();
            // The registry supplies candidates; the existing bounded validator determines the actual format.
            var candidates = DocumentAssetFormats.SupportedContentTypes
                .Where(t => DocumentAssetFormats.Get(t)?.Kind != DocumentAssetFormatKind.Font)
                .OrderBy(t => t == "image/apng" ? 0 : 1);
            var detected = candidates.FirstOrDefault(t => DocumentAssetContentFormat.Inspect(assetId, t, bytes) is not null);
            if (detected is null) return Error("INVALID_ASSET");
            if (contentType is not null && contentType != detected &&
                !(detected == "image/apng" && contentType == "image/png"))
                return Error("ASSET_CONTENT_TYPE_MISMATCH");
            deadline.Token.ThrowIfCancellationRequested();
            var result = await handler.HandleAsync(new UploadDocumentAssetCommand(documentId, commandId, assetId,
                contentType ?? detected, bytes, Name: name ?? SuggestedName(url)), actor, ct);
            return await VerifyAsync(result);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return Error("ASSET_DOWNLOAD_TIMEOUT"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return Error("ASSET_DOWNLOAD_FAILED"); }

        async Task<CommandResult> VerifyAsync(CommandResult result)
        {
            if (result.DocumentId != documentId || result.CommandId != commandId || result.ActorId != actor.Id)
                return Error("COMMAND_ID_IN_USE");
            if (!result.Accepted) return result;
            if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
            return await uploads.IsAssetUploadResultAsync(result, actor, ct)
                ? result : Error("COMMAND_ID_IN_USE");
        }
    }
}
