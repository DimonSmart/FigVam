using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record SetDocumentCoverCommand(Guid DocumentId, Guid CommandId, long ExpectedRevision, Guid? AssetId) : IDocumentCommand;
public sealed record UpdateImageAssetMetadataCommand(Guid DocumentId, Guid CommandId, long ExpectedRevision, IReadOnlyDictionary<Guid, string> Names) : IDocumentCommand;
public sealed record DeleteImageAssetsCommand(Guid DocumentId, Guid CommandId, long ExpectedRevision, IReadOnlyList<Guid> AssetIds) : IDocumentCommand;
public sealed record ReplaceImageAssetCommand(Guid DocumentId, Guid CommandId, long ExpectedRevision, Guid AssetId, string ContentType, byte[] Content) : IDocumentCommand;

internal sealed partial class DocumentCommandOperations
{
    public Task<CommandResult> HandleAsync(SetDocumentCoverCommand command, DocumentActor actor, CancellationToken ct = default)
        => EditResources(command.DocumentId, command.CommandId, command.ExpectedRevision, actor, ct, document =>
        {
            if (command.AssetId is Guid id && !document.Assets.Any(a => a.Id == id && DocumentAssetValidator.IsImageContentType(a.ContentType)))
                return ("ASSET_NOT_FOUND", null, [], null);
            return ("OK", document with { CoverAssetId = command.AssetId }, [], null);
        });

    public Task<CommandResult> HandleAsync(UpdateImageAssetMetadataCommand command, DocumentActor actor, CancellationToken ct = default)
    {
        var names = command.Names?.ToDictionary(p => p.Key, p => p.Value);
        return EditResources(command.DocumentId, command.CommandId, command.ExpectedRevision, actor, ct, document =>
        {
            if (names is not { Count: > 0 and <= DocumentAssetValidator.MaxAssets } ||
                names.Any(p => !ImageAssetNames.IsValid(p.Value))) return ("INVALID_ASSET_NAME", null, [], null);
            if (names.Keys.Any(id => !document.Assets.Any(a => a.Id == id && DocumentAssetValidator.IsImageContentType(a.ContentType))))
                return ("ASSET_NOT_FOUND", null, [], null);
            var next = document with { Assets = document.Assets.Select(a => names.TryGetValue(a.Id, out var name) ? a with { Name = name } : a).ToArray() };
            if (!DocumentAssetValidator.IsValid(next.Assets)) return ("DUPLICATE_ASSET_NAME", null, [], null);
            if (ResourceFolders.IntroducesConflicts(document, next, ResourceFolders.Images)) return ("RESOURCE_FOLDER_CONFLICT", null, [], null);
            return ("OK", next, names.Keys.ToArray(), null);
        });
    }

    public Task<CommandResult> HandleAsync(DeleteImageAssetsCommand command, DocumentActor actor, CancellationToken ct = default)
    {
        var ids = command.AssetIds?.ToHashSet();
        return EditResources(command.DocumentId, command.CommandId, command.ExpectedRevision, actor, ct, document =>
        {
            if (ids is not { Count: > 0 and <= DocumentAssetValidator.MaxAssets }) return ("INVALID_ID", null, [], null);
            if (ids.Any(id => !document.Assets.Any(a => a.Id == id && DocumentAssetValidator.IsImageContentType(a.ContentType))))
                return ("ASSET_NOT_FOUND", null, [], null);
            if (ids.Any(id => ImageAssetDependencies.HasSavedReference(document, id, ProfileFor(document))))
                return ("ASSET_IN_USE", null, [], null);
            var next = document with
            {
                Assets = document.Assets.Where(a => !ids.Contains(a.Id)).ToArray(),
                CoverAssetId = document.CoverAssetId is Guid cover && ids.Contains(cover) ? null : document.CoverAssetId
            };
            // Validation is the final authority even if a future reference kind is
            // not yet represented by the usage UI.
            if (DocumentStructureValidator.Validate(next, profile).Count != 0) return ("ASSET_IN_USE", null, [], null);
            return ("OK", next, ids.ToArray(), null);
        });
    }

    public Task<CommandResult> HandleAsync(ReplaceImageAssetCommand command, DocumentActor actor, CancellationToken ct = default)
    {
        var bytes = command.Content is { Length: > 0 and <= DocumentAssetValidator.MaxAssetBytes } ? command.Content.ToArray() : null;
        return EditResources(command.DocumentId, command.CommandId, command.ExpectedRevision, actor, ct, document =>
        {
            var old = document.Assets.FirstOrDefault(a => a.Id == command.AssetId && DocumentAssetValidator.IsImageContentType(a.ContentType));
            if (old is null) return ("ASSET_NOT_FOUND", null, [], null);
            if (bytes is null) return (command.Content?.Length > DocumentAssetValidator.MaxAssetBytes ? "ASSET_TOO_LARGE" : "INVALID_ASSET", null, [], null);
            if (!DocumentAssetValidator.IsImageContentType(command.ContentType) ||
                DocumentAssetContentFormat.Inspect(old.Id, command.ContentType, bytes) is not { } inspected)
                return ("INVALID_ASSET", null, [], null);
            var replacement = inspected with { Name = old.Name, IsAnimated = inspected.IsAnimated ?? false };
            var next = document with { Assets = document.Assets.Select(a => a.Id == old.Id ? replacement : a).ToArray() };
            if (!DocumentAssetValidator.IsValid(next.Assets)) return ("ASSET_LIMIT_EXCEEDED", null, [], null);
            return ("OK", next, [old.Id], replacement.Sha256 == old.Sha256 ? null : new DocumentAssetContent(replacement, bytes));
        });
    }

    private Task<CommandResult> EditResources(Guid documentId, Guid commandId, long expectedRevision, DocumentActor actor, CancellationToken ct,
        Func<DocumentStructure, (string Code, DocumentStructure? Document, Guid[] Ids, DocumentAssetContent? Content)> edit)
    {
        CommandResult Result(string code, long? revision = null, Guid[]? ids = null) => new(documentId, commandId, code,
            revision, actor.Id, null, DateTimeOffset.UtcNow, AffectedIds: ids) { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Task.FromResult(Result("FORBIDDEN"));
        if (documentId == Guid.Empty || commandId == Guid.Empty) return Task.FromResult(Result("INVALID_ID"));
        return execution.ExecuteAsync(documentId, commandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != expectedRevision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            var outcome = edit(state.Document);
            if (outcome.Document is not { } next) return new(Result(outcome.Code), null);
            if (DocumentStructureValidator.Validate(next, profile).Count != 0) return new(Result("INVALID_ASSET_MANIFEST"), null);
            var patch = DocumentPatch.Between(state.Document, next);
            var revision = checked(state.Revision + 1);
            return new DocumentChange(Result("ACCEPTED", revision, outcome.Ids), new(next, revision), new BatchApplied(patch))
            {
                HistoryPatch = patch, PackageAssetContents = outcome.Content is { } content ? [content] : []
            };
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, documentId, ct) ? null : Result("FORBIDDEN"));
    }
}
