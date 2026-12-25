using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record CreateVariableCommand(Guid DocumentId, Guid CommandId, PrototypeVariable Variable, long ExpectedRevision) : IDocumentCommand;
public sealed record UpdateVariableCommand(Guid DocumentId, Guid CommandId, PrototypeVariable Variable, long ExpectedRevision) : IDocumentCommand;
public sealed record DeleteVariableCommand(Guid DocumentId, Guid CommandId, Guid VariableId, long ExpectedRevision) : IDocumentCommand;
public sealed record SetPropertyBindingCommand(Guid DocumentId, Guid CommandId, Guid NodeId, string Property, BehaviorExpression? Expression, long ExpectedRevision, string? Dsl = null) : IDocumentCommand;
public sealed record RemovePropertyBindingCommand(Guid DocumentId, Guid CommandId, Guid NodeId, string Property, long ExpectedRevision) : IDocumentCommand;

internal sealed partial class DocumentCommandOperations
{
    public Task<CommandResult> HandleAsync(CreateVariableCommand c, DocumentActor actor, CancellationToken ct)
        => ChangeBehavior(c.DocumentId, c.CommandId, c.ExpectedRevision, c.Variable?.Id ?? Guid.Empty, actor, ct,
            document => c.Variable is null ? ("INVALID_BEHAVIOR_VARIABLE", null) :
                document.PrototypeVariables.Any(v => v.Id == c.Variable.Id) ? ("DUPLICATE_ID", null) :
                ("ACCEPTED", document with { PrototypeVariables = [.. document.PrototypeVariables, c.Variable] }));

    public Task<CommandResult> HandleAsync(UpdateVariableCommand c, DocumentActor actor, CancellationToken ct)
        => ChangeBehavior(c.DocumentId, c.CommandId, c.ExpectedRevision, c.Variable?.Id ?? Guid.Empty, actor, ct,
            document => c.Variable is null ? ("INVALID_BEHAVIOR_VARIABLE", null) :
                !document.PrototypeVariables.Any(v => v.Id == c.Variable.Id) ? ("BEHAVIOR_VARIABLE_NOT_FOUND", null) :
                ("ACCEPTED", document with { PrototypeVariables = document.PrototypeVariables.Select(v => v.Id == c.Variable.Id ? c.Variable : v).ToArray() }));

    public Task<CommandResult> HandleAsync(DeleteVariableCommand c, DocumentActor actor, CancellationToken ct)
        => ChangeBehavior(c.DocumentId, c.CommandId, c.ExpectedRevision, c.VariableId, actor, ct,
            document => !document.PrototypeVariables.Any(v => v.Id == c.VariableId) ? ("BEHAVIOR_VARIABLE_NOT_FOUND", null) :
                DocumentBehaviorQueries.Usages(document, c.VariableId).Count != 0 ? ("BEHAVIOR_VARIABLE_IN_USE", null) :
                ("ACCEPTED", document with { PrototypeVariables = document.PrototypeVariables.Where(v => v.Id != c.VariableId).ToArray() }));

    public Task<CommandResult> HandleAsync(SetPropertyBindingCommand c, DocumentActor actor, CancellationToken ct)
        => c.Dsl is not null ? ChangeBehavior(c.DocumentId, c.CommandId, c.ExpectedRevision, c.NodeId, actor, ct, document =>
        {
            if (c.Expression is not null) return ("INVALID_BEHAVIOR_BINDING", null);
            return ("ACCEPTED", BindingDsl.Apply(document, ProfileFor(document), c.NodeId, c.Property, c.Dsl));
        }) : ChangeBinding(c.DocumentId, c.CommandId, c.ExpectedRevision, c.NodeId, c.Property, c.Expression, false, actor, ct);

    public Task<CommandResult> HandleAsync(RemovePropertyBindingCommand c, DocumentActor actor, CancellationToken ct)
        => ChangeBinding(c.DocumentId, c.CommandId, c.ExpectedRevision, c.NodeId, c.Property, null, true, actor, ct);

    private Task<CommandResult> ChangeBinding(Guid documentId, Guid commandId, long revision, Guid nodeId,
        string property, BehaviorExpression? expression, bool remove, DocumentActor actor, CancellationToken ct)
        => ChangeBehavior(documentId, commandId, revision, nodeId, actor, ct, document =>
        {
            var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId);
            if (node is null) return ("NODE_NOT_FOUND", null);
            if (string.IsNullOrEmpty(property) || !remove && expression is null) return ("INVALID_BEHAVIOR_BINDING", null);
            if (remove && !node.PrototypeBindings.ContainsKey(property))
                return BindingDsl.Remove(document, ProfileFor(document), nodeId, property) is { } updated
                    ? ("ACCEPTED", updated) : ("BEHAVIOR_BINDING_NOT_FOUND", null);
            var bindings = remove ? node.PrototypeBindings.Remove(property) : node.PrototypeBindings.SetItem(property, expression!);
            return ("ACCEPTED", document with { Nodes = document.Nodes.Select(n => n.Id == nodeId ? n with { PrototypeBindings = bindings } : n).ToArray() });
        });

    private async Task<CommandResult> ChangeBehavior(Guid documentId, Guid commandId, long revision, Guid objectId,
        DocumentActor actor, CancellationToken ct, Func<DocumentStructure, (string Code, DocumentStructure? Document)> change)
    {
        CommandResult Result(string code, long? current = null, string? message = null) =>
            new(documentId, commandId, code, current, actor.Id, null, DateTimeOffset.UtcNow, Explanation: message,
                AffectedIds: code == "ACCEPTED" ? [objectId] : null) { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Result("FORBIDDEN");
        if (documentId == Guid.Empty || commandId == Guid.Empty || objectId == Guid.Empty) return Result("INVALID_ID");
        if (revision < 0) return Result("INVALID_REVISION");
        // In a batch, stage the document edit directly. The outer batch owns the
        // single durable BatchApplied event; nested BatchApplied events are forbidden.
        if (execution is DocumentBatchScope scope)
        {
            if (!await authorization.CanEditAsync(actor, documentId, ct))
                return Result("FORBIDDEN");
            if (scope.State.Revision != revision)
                return Result("REVISION_CONFLICT", scope.State.Revision);
            var staged = await ((IStagedDocumentCommandExecutionContext)scope).ExecuteStructuralAsync(
                documentId, commandId, actor, document =>
                {
                    string code; DocumentStructure? updated;
                    try { (code, updated) = change(document); }
                    catch (BindingDslException invalidDsl) { return new("INVALID_BINDING_DSL", Diagnostic: new("INVALID_BINDING_DSL", objectId, null, invalidDsl.Message)); }
                    if (updated is null) return new(code);
                    if (DocumentStructureValidator.Validate(updated, profile).FirstOrDefault() is { } error)
                        return new(error.Code, Diagnostic: error);
                    return new("ACCEPTED", updated);
                }, ct);
            return staged.Accepted ? staged with { AffectedIds = [objectId] } : staged;
        }

        return await execution.ExecuteAsync(documentId, commandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != revision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            string code; DocumentStructure? updated;
            try { (code, updated) = change(state.Document); }
            catch (BindingDslException invalidDsl) { return new(Result("INVALID_BINDING_DSL", message: invalidDsl.Message), null); }
            if (updated is null) return new(Result(code), null);
            if (DocumentStructureValidator.Validate(updated, profile).FirstOrDefault() is { } error)
                return new(Result(error.Code, message: error.Message), null);
            var next = new DocumentState(updated, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision), next, new BatchApplied(DocumentPatch.Between(state.Document, updated)));
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, documentId, ct) ? null : Result("FORBIDDEN"));
    }
}
