using FigVam.Domain.Documents;
using FigVam.Domain.Components;

namespace FigVam.Application.Documents;

// The staging scope is never registered as a service or shared across requests.
// The durable journal sees only the final patch and result.
public sealed record BatchApplied(DocumentPatch Patch) : DocumentEvent;
public interface IDocumentBatchJournal
{
    Task<CommandResult> ExecuteBatchAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Task<DocumentChange>> apply, CancellationToken cancellationToken,
        Func<ValueTask<CommandResult?>> authorize);
}
public enum BatchResultKind { CommandSequence, Mcp, EditNodes, GroupEdit, PathConversion }

public sealed record BatchStepResult(string Id, Guid? PageId = null, Guid? ScreenId = null, Guid? NodeId = null,
    Guid? TokenId = null, Guid? ScenarioId = null, Guid? ComponentId = null, Guid? ParameterId = null, Guid? VariantId = null, Guid? DatasetId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Guid>? ReferenceIds { get; init; }

    public bool Equals(BatchStepResult? other) => other is not null && Id == other.Id &&
        PageId == other.PageId && ScreenId == other.ScreenId && NodeId == other.NodeId &&
        TokenId == other.TokenId && ScenarioId == other.ScenarioId && ComponentId == other.ComponentId &&
        ParameterId == other.ParameterId && VariantId == other.VariantId && DatasetId == other.DatasetId &&
        (ReferenceIds is null ? other.ReferenceIds is null : other.ReferenceIds is not null &&
            ReferenceIds.Count == other.ReferenceIds.Count &&
            ReferenceIds.All(p => other.ReferenceIds.TryGetValue(p.Key, out var value) && value == p.Value));

    public override int GetHashCode() => Id.GetHashCode(StringComparison.Ordinal);
}

public sealed record BatchResult(BatchResultKind Kind, IReadOnlyList<BatchStepResult>? Steps = null,
    string? FailedOperation = null, int? OperationIndex = null, string? Message = null, string? Property = null, Guid? NodeId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Command { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PropertyPath { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Expected { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Actual { get; init; }

    public bool Equals(BatchResult? other) => other is not null && Kind == other.Kind &&
        FailedOperation == other.FailedOperation && OperationIndex == other.OperationIndex &&
        Message == other.Message && Property == other.Property && NodeId == other.NodeId &&
        Command == other.Command && PropertyPath == other.PropertyPath && Expected == other.Expected && Actual == other.Actual &&
        (Steps is null ? other.Steps is null : other.Steps is not null && Steps.SequenceEqual(other.Steps));

    public override int GetHashCode() => HashCode.Combine(Kind, FailedOperation, OperationIndex, Message, Property, NodeId);
}

public sealed record BatchExecution(string Code, BatchResult Result);

public sealed class DocumentBatchExecutor(IDocumentAuthorization authorization, IDocumentBatchJournal journal, INodeProfile profile)
{
    public async Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId, long expectedRevision,
        DocumentActor actor, Func<DocumentBatchScope, Task<BatchExecution>> apply, CancellationToken ct = default,
        DocumentCommandChannel channel = DocumentCommandChannel.InternalBatch)
    {
        CommandResult Result(string code, long? revision = null, BatchResult? response = null) =>
            new(documentId, commandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow)
                { Source = actor.Source, Batch = response };
        if (channel is not (DocumentCommandChannel.InternalBatch or DocumentCommandChannel.HttpBatch or DocumentCommandChannel.McpBatch or DocumentCommandChannel.GroupBatch))
            throw new ArgumentOutOfRangeException(nameof(channel));
        if (documentId == Guid.Empty || commandId == Guid.Empty) return Result("INVALID_ID");
        if (expectedRevision < 0) return Result("INVALID_REVISION");
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Result("FORBIDDEN");
        return await journal.ExecuteBatchAsync(documentId, commandId, async original =>
        {
            if (original is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (original.Revision != expectedRevision) return new(Result("REVISION_CONFLICT", original.Revision), null);
            var scope = new DocumentBatchScope(original, actor, authorization);
            scope.Handler = new DocumentCommandHandler(new DocumentCommandOperations(authorization, scope, profile), channel);
            var outcome = await apply(scope);
            ct.ThrowIfCancellationRequested();
            if (outcome.Code != "ACCEPTED")
                return new(Result(outcome.Code, original.Revision, outcome.Result), null);
            var next = scope.State with { Revision = checked(original.Revision + 1) };
            return new(Result("ACCEPTED", next.Revision, outcome.Result), next,
                new BatchApplied(DocumentPatch.Between(original.Document, next.Document)));
        }, ct, async () => await authorization.CanEditAsync(actor, documentId, ct) ? null : Result("FORBIDDEN"));
    }
}

public sealed class DocumentBatchScope : IStagedDocumentCommandExecutionContext, IDocumentStateReader
{
    private readonly DocumentActor actor;
    public DocumentState State { get; private set; }
    public DocumentCommandHandler Handler { get; internal set; } = null!;
    public IDocumentTokenQueries TokenQueries { get; }

    internal DocumentBatchScope(DocumentState state, DocumentActor actor, IDocumentAuthorization authorization)
    {
        State = state;
        this.actor = actor;
        TokenQueries = new DocumentTokenQueries(authorization, this);
    }

    Task<CommandResult> IStagedDocumentCommandExecutionContext.ExecuteStructuralAsync(Guid documentId, Guid commandId, DocumentActor source,
        Func<DocumentStructure, StructuralEditResult> apply, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (documentId != State.Document.Id || source != actor || commandId == Guid.Empty)
            throw new InvalidOperationException("Batch structural command identity mismatch.");
        var outcome = apply(State.Document);
        if (outcome.Code == "ACCEPTED")
        {
            if (outcome.Document is not { } updated || updated.Id != documentId)
                throw new InvalidOperationException("Invalid structural command change.");
            State = new(updated, checked(State.Revision + 1));
        }
        else if (outcome.Document is not null)
            throw new InvalidOperationException("Rejected structural command changed state.");
        return Task.FromResult(new CommandResult(documentId, commandId, outcome.Code, State.Revision, actor.Id, null,
            DateTimeOffset.UtcNow, Explanation: outcome.Diagnostic?.Message, Property: outcome.Diagnostic?.Property) { Source = actor.Source });
    }

    public Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(documentId == State.Document.Id && (revision is null || revision == State.Revision)
            ? new DocumentStateReadResult("OK", State) : new DocumentStateReadResult("DOCUMENT_NOT_FOUND"));
    }

    async Task<CommandResult> IDocumentCommandExecutionContext.ExecuteAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, DocumentChange> apply,
        CancellationToken cancellationToken, Func<ValueTask<CommandResult?>>? authorize)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (documentId != State.Document.Id) throw new InvalidOperationException("Batch document identity mismatch.");
        if (authorize is not null && await authorize() is { } denial) return denial;
        var change = apply(State, _ => throw new InvalidOperationException("Versions are not available in batches."),
            _ => throw new InvalidOperationException("History is not available in batches."));
        if (change.Result.DocumentId != documentId || change.Result.CommandId != commandId || change.Result.ActorId != actor.Id || change.Result.Source != actor.Source)
            throw new InvalidOperationException("Batch command identity mismatch.");
        if (change.Result.Accepted)
        {
            // A structural command may describe its change with a patch. Staging
            // keeps only the resulting state; the outer batch journals one final patch.
            if (change.State is not { } next || next.Document.Id != documentId || next.Revision != checked(State.Revision + 1) ||
                change.Result.Revision != next.Revision || change.Version is not null || change.AssetContent is not null ||
                change.Event is null or DocumentDeleted or VersionSaved or VersionRestored or HistoryCompensated)
                throw new InvalidOperationException("Unsupported batch command change.");
            State = next;
        }
        return change.Result;
    }
}
