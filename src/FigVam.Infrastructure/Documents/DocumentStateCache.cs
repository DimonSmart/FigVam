using System.Text.Json;
using FigVam.Application.Documents;

namespace FigVam.Infrastructure.Documents;

internal sealed class DocumentStateCache(int maxEntries = 16, long maxEstimatedBytes = 32 * 1024 * 1024)
{
    private sealed record Entry((Guid DocumentId, long Revision) Key, DocumentStateReadResult Read, long EstimatedBytes);

    private readonly object gate = new();
    private readonly LinkedList<Entry> recency = new();
    private readonly Dictionary<(Guid DocumentId, long Revision), LinkedListNode<Entry>> entries = [];
    private readonly Dictionary<(Guid DocumentId, long Revision), TaskCompletionSource<DocumentStateReadResult?>> pending = [];
    private long estimatedBytes;

    // The first caller owns recovery in its read transaction. Other callers only await its result.
    public Task<DocumentStateReadResult?> GetOrRecover(Guid documentId, long revision, Func<DocumentState?> recover, FigVam.Domain.Documents.DocumentStructure? previous = null)
    {
        var key = (documentId, revision);
        TaskCompletionSource<DocumentStateReadResult?> completion;
        lock (gate)
        {
            if (entries.TryGetValue(key, out var existing))
            {
                recency.Remove(existing);
                recency.AddFirst(existing);
                return Task.FromResult<DocumentStateReadResult?>(existing.Value.Read);
            }
            if (pending.TryGetValue(key, out var running)) return running.Task;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Add(key, completion);
        }

        try
        {
            var state = recover();
            DocumentStateReadResult? read = null;
            long size = 0;
            if (state is not null)
            {
                state = state with { Document = ImmutableDocumentStructure.Copy(state.Document, previous) };
                read = DocumentStateReadResult.FromValidatedImmutableRevision(state);
                // Serialized size is a proxy for the retained graph. Asset binaries are never held here.
                using var writer = new Utf8JsonWriter(Stream.Null);
                JsonSerializer.Serialize(writer, state.Document);
                writer.Flush();
                size = writer.BytesCommitted + DocumentReadModel.EstimateIndexBytes(state.Document);
            }
            lock (gate)
            {
                if (pending.TryGetValue(key, out var registered) && registered == completion)
                {
                    if (read is not null && size <= maxEstimatedBytes)
                    {
                        entries.Add(key, recency.AddFirst(new Entry(key, read, size)));
                        estimatedBytes += size;
                        while (entries.Count > maxEntries || estimatedBytes > maxEstimatedBytes)
                            Remove(recency.Last!);
                    }
                    pending.Remove(key);
                }
                completion.SetResult(read);
            }
        }
        catch (Exception error)
        {
            lock (gate)
            {
                if (pending.TryGetValue(key, out var registered) && registered == completion)
                    pending.Remove(key);
                completion.SetException(error);
                // All consumers may have stopped waiting before recovery failed.
                _ = completion.Task.Exception;
            }
        }
        return completion.Task;
    }

    // Called only after SQLite has successfully committed this exact revision.
    // GetOrRecover handles concurrent readers and observes any cache preparation error.
    public void Publish(DocumentState state, FigVam.Domain.Documents.DocumentStructure? previous)
        => _ = GetOrRecover(state.Document.Id, state.Revision, () => state, previous);

    public void RemoveDocument(Guid documentId)
    {
        lock (gate)
        {
            foreach (var key in entries.Keys.Where(key => key.DocumentId == documentId).ToArray())
                Remove(entries[key]);
            foreach (var key in pending.Keys.Where(key => key.DocumentId == documentId).ToArray())
                pending.Remove(key);
        }
    }

    private void Remove(LinkedListNode<Entry> entry)
    {
        recency.Remove(entry);
        entries.Remove(entry.Value.Key);
        estimatedBytes -= entry.Value.EstimatedBytes;
    }
}
