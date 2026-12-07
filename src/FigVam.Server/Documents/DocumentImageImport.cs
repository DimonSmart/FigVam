using FigVam.Application.Documents;
using FigVam.Domain.Documents;

namespace FigVam.Server.Documents;

// Coordinate network operations outside the durable document writer transaction.
public sealed class DocumentImageImport(ExternalImageDownloader downloader, IDocumentAuthorization authorization,
    IDocumentCommandHandler handler, IDocumentCommandResultReader results, IDocumentCommandHistoryStore history)
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> documents = [];
    private sealed class Entry
    {
        public readonly SemaphoreSlim Downloads = new(2);
        public readonly Dictionary<Guid, SemaphoreSlim> Commands = [];
        public int Users;
    }

    public async Task<CommandResult> ImportAsync(Guid documentId, Guid commandId, Guid assetId, string? url,
        string? contentType, DocumentActor actor, CancellationToken ct)
    {
        CommandResult Error(string code) => new(documentId, commandId, code, null, actor.Id, null, DateTimeOffset.UtcNow)
            { Source = actor.Source };
        if (documentId == Guid.Empty || commandId == Guid.Empty || assetId == Guid.Empty) return Error("INVALID_ID");
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
        Entry entry;
        SemaphoreSlim command;
        lock (gate)
        {
            if (!documents.TryGetValue(documentId, out entry!)) documents.Add(documentId, entry = new());
            if (!entry.Commands.TryGetValue(commandId, out command!)) entry.Commands.Add(commandId, command = new(1));
            entry.Users++;
        }
        try
        {
            await command.WaitAsync(ct);
            try
            {
                if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
                if (await results.ReadResultAsync(documentId, commandId, actor, ct) is { } original)
                    return await VerifyAsync(original);
                await entry.Downloads.WaitAsync(ct);
                try
                {
                    if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
                    var downloaded = await downloader.DownloadAsync(url, ct);
                    if (downloaded.Content is not { } bytes) return Error(downloaded.Code);
                    // The registry supplies candidates; the existing bounded validator determines the actual format.
                    var candidates = DocumentAssetFormats.SupportedContentTypes
                        .Where(t => DocumentAssetFormats.Get(t)?.Kind != DocumentAssetFormatKind.Font)
                        .OrderBy(t => t == "image/apng" ? 0 : 1);
                    var detected = candidates.FirstOrDefault(t => DocumentAssetContentFormat.Inspect(assetId, t, bytes) is not null);
                    if (detected is null) return Error("INVALID_ASSET");
                    if (contentType is not null && contentType != detected &&
                        !(detected == "image/apng" && contentType == "image/png"))
                        return Error("ASSET_CONTENT_TYPE_MISMATCH");
                    var result = await handler.HandleAsync(new UploadDocumentAssetCommand(documentId, commandId, assetId,
                        contentType ?? detected, bytes), actor, ct);
                    return await VerifyAsync(result);
                }
                finally { entry.Downloads.Release(); }
            }
            finally { command.Release(); }
        }
        finally
        {
            lock (gate)
            {
                if (--entry.Users == 0)
                {
                    documents.Remove(documentId);
                    entry.Downloads.Dispose();
                    foreach (var semaphore in entry.Commands.Values) semaphore.Dispose();
                }
            }
        }

        async Task<CommandResult> VerifyAsync(CommandResult result)
        {
            if (result.DocumentId != documentId || result.CommandId != commandId || result.ActorId != actor.Id)
                return Error("COMMAND_ID_IN_USE");
            if (!result.Accepted) return result;
            if (!await authorization.CanEditAsync(actor, documentId, ct)) return Error("FORBIDDEN");
            var entries = await history.ReadHistoryAsync(documentId, actor.Id, ct);
            return entries.Entries?.Any(e => e.Result.CommandId == commandId && e.Type == "UPLOAD_ASSET") == true
                ? result : Error("COMMAND_ID_IN_USE");
        }
    }
}
