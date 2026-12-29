using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record SetDesignIntentCommand(Guid DocumentId, Guid CommandId, Guid TargetId,
    string? UserIntent, string? DesignRationale, long? ExpectedRevision = null) : IDocumentCommand;

internal sealed partial class DocumentCommandOperations
{
    public async Task<CommandResult> HandleAsync(SetDesignIntentCommand command, DocumentActor actor, CancellationToken ct = default)
    {
        CommandResult Result(string code, long? revision = null, string? explanation = null) =>
            new(command.DocumentId, command.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow,
                Explanation: explanation, AffectedIds: code == "ACCEPTED" ? [command.TargetId] : null) { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Result("FORBIDDEN");
        if (command.DocumentId == Guid.Empty || command.CommandId == Guid.Empty || command.TargetId == Guid.Empty) return Result("INVALID_ID");
        if (command.ExpectedRevision < 0) return Result("INVALID_REVISION");

        var intent = DesignIntent.Create(command.UserIntent, command.DesignRationale);
        if (command.UserIntent?.Length > DesignIntent.MaxLength || command.DesignRationale?.Length > DesignIntent.MaxLength ||
            !DesignIntent.IsValid(intent))
            return Result("INVALID_DESIGN_INTENT", explanation: "Use at most 1024 characters per field; omit or pass null to clear.");

        StructuralEditResult Change(DocumentStructure document)
        {
            // A component's root is the single authored owner, never its projected occurrence.
            var target = document.ComponentDefinitions.FirstOrDefault(c => c.Id == command.TargetId)?.RootNodeId ?? command.TargetId;
            if (document.Id == target)
                return new("ACCEPTED", document with { Intent = intent });
            if (document.Screens.Any(s => s.Id == target))
                return new("ACCEPTED", document with { Screens = document.Screens.Select(s => s.Id == target ? s with { Intent = intent } : s).ToArray() });
            if (document.Nodes.Any(n => n.Id == target))
                return new("ACCEPTED", document with { Nodes = document.Nodes.Select(n => n.Id == target ? n with { Intent = intent } : n).ToArray() });
            return new("TARGET_NOT_FOUND");
        }

        // The outer batch owns the sole durable patch event.
        if (execution is DocumentBatchScope scope)
        {
            if (!await authorization.CanEditAsync(actor, command.DocumentId, ct)) return Result("FORBIDDEN");
            if (command.ExpectedRevision is { } batchRevision && batchRevision != scope.State.Revision)
                return Result("REVISION_CONFLICT", scope.State.Revision);
            return await ((IStagedDocumentCommandExecutionContext)scope).ExecuteStructuralAsync(
                command.DocumentId, command.CommandId, actor, Change, ct);
        }

        return await execution.ExecuteAsync(command.DocumentId, command.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (command.ExpectedRevision is { } revision && revision != state.Revision)
                return new(Result("REVISION_CONFLICT", state.Revision), null);
            var outcome = Change(state.Document);
            if (outcome.Document is not { } updated) return new(Result(outcome.Code), null);
            var next = new DocumentState(updated, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision), next, new BatchApplied(DocumentPatch.Between(state.Document, updated)));
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, command.DocumentId, ct) ? null : Result("FORBIDDEN"));
    }
}
