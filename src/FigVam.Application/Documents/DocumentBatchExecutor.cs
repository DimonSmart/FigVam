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
public enum BatchResultKind { CommandSequence, Mcp, EditNodes, GroupEdit }

public sealed record BatchStepResult(string Id, Guid? PageId = null, Guid? ScreenId = null, Guid? NodeId = null,
    Guid? TokenId = null, Guid? ScenarioId = null, Guid? ComponentId = null, Guid? ParameterId = null, Guid? VariantId = null);

public sealed record BatchResult(BatchResultKind Kind, IReadOnlyList<BatchStepResult>? Steps = null,
    string? FailedOperation = null, int? OperationIndex = null, string? Message = null, string? Property = null, Guid? NodeId = null)
{
    public bool Equals(BatchResult? other) => other is not null && Kind == other.Kind &&
        FailedOperation == other.FailedOperation && OperationIndex == other.OperationIndex &&
        Message == other.Message && Property == other.Property && NodeId == other.NodeId &&
        (Steps is null ? other.Steps is null : other.Steps is not null && Steps.SequenceEqual(other.Steps));

    public override int GetHashCode() => HashCode.Combine(Kind, FailedOperation, OperationIndex, Message, Property, NodeId);
}

public sealed record BatchExecution(string Code, BatchResult Result);

public sealed class DocumentBatchExecutor(IDocumentAuthorization authorization, IDocumentBatchJournal journal, INodeProfile profile)
{
    public async Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId, long expectedRevision,
        DocumentActor actor, Func<DocumentBatchScope, Task<BatchExecution>> apply, CancellationToken ct = default)
    {
        CommandResult Result(string code, long? revision = null, BatchResult? response = null) =>
            new(documentId, commandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow)
                { Source = actor.Source, Batch = response };
        if (documentId == Guid.Empty || commandId == Guid.Empty) return Result("INVALID_ID");
        if (expectedRevision < 0) return Result("INVALID_REVISION");
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Result("FORBIDDEN");
        return await journal.ExecuteBatchAsync(documentId, commandId, async original =>
        {
            if (original is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (original.Revision != expectedRevision) return new(Result("REVISION_CONFLICT", original.Revision), null);
            var scope = new DocumentBatchScope(original, actor, authorization, profile);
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

public sealed class DocumentBatchScope : IDocumentCommandJournal, IDocumentStateReader, IDocumentCommandResultReader
{
    private readonly DocumentActor actor;
    private readonly INodeProfile profile;
    public DocumentState State { get; private set; }
    public StructureError? TemplateDiagnostic { get; private set; }
    public IDocumentCommandHandler Handler { get; }
    public IDocumentTokenQueries TokenQueries { get; }

    internal DocumentBatchScope(DocumentState state, DocumentActor actor, IDocumentAuthorization authorization, INodeProfile profile)
    {
        State = state;
        this.actor = actor;
        this.profile = profile;
        Handler = new DocumentCommandHandler(authorization, this, profile);
        TokenQueries = new DocumentTokenQueries(authorization, this);
    }

    public string ApplyGroupEdit(string action, Guid groupId, IReadOnlyList<Guid>? nodeIds = null, string? name = null)
    {
        if (PortableUiProfileResolver.Resolve(State.Document.Profile, profile, out var selected) is { } error)
            return error.Code;
        var result = DocumentGroupEditing.Apply(State.Document, selected!, action, groupId, nodeIds, name);
        if (result.Document is { } document)
            State = new(document, checked(State.Revision + 1));
        return result.Code;
    }

    public string ApplyTabControlEdit(Guid nodeId, TabControlDefinition definition)
    {
        if (PortableUiProfileResolver.Resolve(State.Document.Profile, profile, out var selected) is { } error)
            return error.Code;
        if (!State.Document.Nodes.Any(n => n.Id == nodeId && n.TabControl is not null)) return "NODE_NOT_FOUND";
        try
        {
            var document = TabControlDocument.SetDefinition(State.Document, nodeId, definition);
            if (DocumentStructureValidator.Validate(document, selected!).Count != 0) return "INVALID_TAB_CONTROL";
            State = new(document, checked(State.Revision + 1));
            return "ACCEPTED";
        }
        catch (InvalidOperationException) { return "INVALID_TAB_CONTROL"; }
    }

    public string CreateDefaultControlTemplateCopy(Guid nodeId, Guid componentId)
    {
        if (PortableUiProfileResolver.Resolve(State.Document.Profile, profile, out var selected) is { } error)
            return error.Code;
        var owner = State.Document.Nodes.FirstOrDefault(n => n.Id == nodeId && ControlTemplateContracts.FullControls.Any(c => c.ControlKind == n.Kind));
        if (owner is null) return "NODE_NOT_FOUND";
        if (componentId == Guid.Empty || State.Document.ComponentDefinitions.Any(d => d.Id == componentId)) return "DUPLICATE_ID";
        return ApplyValidatedTemplateDocument(owner.Kind == "Button"
            ? DefaultButtonTemplate.CreateEditableCopy(State.Document, nodeId, componentId, selected!)
            : DefaultNumericTemplate.CreateEditableCopy(State.Document, nodeId, componentId, selected!), selected!);
    }

    public string ApplyControlTemplateEdit(Guid nodeId, ControlTemplateConfiguration? configuration)
    {
        if (PortableUiProfileResolver.Resolve(State.Document.Profile, profile, out var selected) is { } error)
            return error.Code;
        if (!State.Document.Nodes.Any(n => n.Id == nodeId && ControlTemplateContracts.FullControls.Any(c => c.ControlKind == n.Kind))) return "NODE_NOT_FOUND";
        var document = State.Document with
        {
            Nodes = State.Document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = configuration } : n).ToArray()
        };
        return ApplyValidatedTemplateDocument(document, selected!);
    }

    public string ApplyControlTemplateRoles(Guid definitionId, ControlTemplateMetadata? metadata)
    {
        if (PortableUiProfileResolver.Resolve(State.Document.Profile, profile, out var selected) is { } error)
            return error.Code;
        if (!State.Document.ComponentDefinitions.Any(d => d.Id == definitionId)) return "COMPONENT_NOT_FOUND";
        var document = State.Document with
        {
            ComponentDefinitions = State.Document.ComponentDefinitions.Select(d => d.Id == definitionId
                ? d with { ControlTemplate = metadata } : d).ToArray()
        };
        return ApplyValidatedTemplateDocument(document, selected!);
    }

    private string ApplyValidatedTemplateDocument(DocumentStructure document, INodeProfile selected)
    {
        TemplateDiagnostic = DocumentStructureValidator.Validate(document, selected).FirstOrDefault();
        if (TemplateDiagnostic is { } diagnostic) return diagnostic.Code;
        State = new(document, checked(State.Revision + 1));
        return "ACCEPTED";
    }

    public Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(documentId == State.Document.Id && (revision is null || revision == State.Revision)
            ? new DocumentStateReadResult("OK", State) : new DocumentStateReadResult("DOCUMENT_NOT_FOUND"));
    }

    public Task<CommandResult?> ReadResultAsync(Guid documentId, Guid commandId, DocumentActor actor,
        CancellationToken cancellationToken = default) => Task.FromResult<CommandResult?>(null);

    public async Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, DocumentChange> apply,
        CancellationToken cancellationToken = default, Func<ValueTask<CommandResult?>>? authorize = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (documentId != State.Document.Id) throw new InvalidOperationException("Batch document identity mismatch.");
        if (authorize is not null && await authorize() is { } denial) return denial;
        var change = apply(State, _ => throw new InvalidOperationException("Versions are not available in batches."),
            _ => throw new InvalidOperationException("History is not available in batches."));
        if (change.Result.DocumentId != documentId || change.Result.CommandId != commandId || change.Result.ActorId != actor.Id)
            throw new InvalidOperationException("Batch command identity mismatch.");
        if (change.Result.Accepted)
        {
            if (change.State is not { } next || next.Document.Id != documentId || next.Revision != checked(State.Revision + 1) ||
                change.Result.Revision != next.Revision || change.Version is not null || change.AssetContent is not null ||
                change.Event is null or DocumentDeleted or VersionSaved or VersionRestored or HistoryCompensated or BatchApplied)
                throw new InvalidOperationException("Unsupported batch command change.");
            State = next;
        }
        return change.Result;
    }
}
