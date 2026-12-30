using FigVam.Application.Documents;
using FigVam.Domain.Documents;

namespace FigVam.Core.Tests;

internal sealed class InMemoryDocumentJournal(DocumentStructure document) : IDocumentAuthorization, IDocumentCommandJournal
{
    public DocumentState State { get; private set; } = new(document, 0);
    public int Writes { get; private set; }
    public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
    public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
    public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
    public async Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, DocumentChange> apply,
        CancellationToken ct = default, Func<ValueTask<CommandResult?>>? authorize = null)
    {
        if (authorize is not null && await authorize() is { } denied) return denied;
        var change = apply(State, _ => throw new InvalidOperationException(), _ => []);
        if (change.State is { } next) { Writes++; State = next; }
        return change.Result;
    }
}
