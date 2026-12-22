using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record EditResourceFoldersCommand(Guid DocumentId, Guid CommandId, long ExpectedRevision,
    string Kind, string Action, string? Source = null, string? Destination = null,
    IReadOnlyList<Guid>? ResourceIds = null, bool Promote = false) : IDocumentCommand;

public sealed record ResourceFolderTreeResponse(Guid DocumentId, long Revision, string Kind,
    IReadOnlyList<string> ExplicitPaths, ResourceFolderNode Root);
public sealed record ResourceFolderQueryResult(string Code, ResourceFolderTreeResponse? Response = null);

public static class ResourceFolderQueries
{
    public static async Task<ResourceFolderQueryResult> ReadAsync(IDocumentAuthorization authorization, IDocumentStateReader reader,
        Guid documentId, string kind, long? revision, DocumentActor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, ct)) return new("FORBIDDEN");
        if (!ResourceFolders.IsKind(kind)) return new("INVALID_RESOURCE_KIND");
        if (revision < 0) return new("INVALID_REVISION");
        var read = await reader.ReadAsync(documentId, revision, ct);
        if (read.State is not { } state) return new(read.Code);
        return new("OK", new(documentId, state.Revision, kind, ResourceFolders.Explicit(state.Document, kind), ResourceFolders.Tree(state.Document, kind)));
    }
}

internal sealed partial class DocumentCommandOperations
{
    public Task<CommandResult> HandleAsync(EditResourceFoldersCommand command, DocumentActor actor, CancellationToken ct = default)
    {
        CommandResult Result(string code, long? revision = null, Guid[]? ids = null) =>
            new(command.DocumentId, command.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow, AffectedIds: ids)
            { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Task.FromResult(Result("FORBIDDEN"));
        if (command.DocumentId == Guid.Empty || command.CommandId == Guid.Empty) return Task.FromResult(Result("INVALID_ID"));
        var ids = command.ResourceIds?.ToArray();
        return execution.ExecuteAsync(command.DocumentId, command.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (command.ExpectedRevision < 0) return new(Result("INVALID_REVISION"), null);
            if (state.Revision != command.ExpectedRevision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            var outcome = ResourceFolders.Edit(state.Document, command.Kind, command.Action, command.Source, command.Destination, ids, command.Promote);
            if (outcome.Document is not { } next) return new(Result(outcome.Code), null);
            if (DocumentStructureValidator.Validate(next, profile).Count != 0) return new(Result("INVALID_RESOURCE_PATH"), null);
            var patch = DocumentPatch.Between(state.Document, next);
            var revision = checked(state.Revision + 1);
            return new DocumentChange(Result("ACCEPTED", revision, outcome.AffectedIds), new(next, revision), new BatchApplied(patch))
            { HistoryPatch = patch };
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, command.DocumentId, ct) ? null : Result("FORBIDDEN"));
    }
}
