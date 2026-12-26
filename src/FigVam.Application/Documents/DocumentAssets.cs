using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record FontUploadMetadata(Guid FamilyId, string FamilyName, Guid FaceId, string FaceName, int WeightFrom, int WeightTo, DocumentFontStyle Style);
public sealed record UploadDocumentAssetCommand(Guid DocumentId, Guid CommandId, Guid AssetId, string ContentType, byte[] Content, FontUploadMetadata? Font = null, string? Name = null) : IDocumentCommand;
public sealed record AssetAdded(DocumentAsset Asset, DocumentFontFamily? FontFamily = null) : DocumentEvent
{
    public DocumentStructure Apply(DocumentStructure document) => document with
    {
        Assets = [.. document.Assets, Asset],
        Fonts = FontFamily is null ? document.Fonts : document.Fonts.Any(f => f.Id == FontFamily.Id)
            ? document.Fonts.Select(f => f.Id == FontFamily.Id ? FontFamily : f).ToArray()
            : [.. document.Fonts, FontFamily]
    };
}
public sealed record DocumentAssetContent(DocumentAsset Asset, byte[] Content);
// Validate a durable receipt without recovering or scanning document history.
public interface IDocumentAssetUploadResultReader
{
    Task<bool> IsAssetUploadResultAsync(CommandResult result, DocumentActor actor, CancellationToken cancellationToken = default);
}

public interface IDocumentAssetStore
{
    Task<byte[]?> ReadAssetContentAsync(Guid documentId, DocumentAsset asset, CancellationToken cancellationToken = default);
}
public sealed record DocumentAssetsResponse(Guid DocumentId, long Revision, IReadOnlyList<DocumentAsset> Assets)
{
    public IReadOnlyList<DocumentFontFamily> Fonts { get; init; } = [];
    public Guid? CoverAssetId { get; init; }
}
public sealed record DocumentAssetsResult(string Code, DocumentAssetsResponse? Response = null);
public sealed record DocumentAssetReadResult(string Code, long? Revision = null, DocumentAssetContent? Content = null);
public interface IDocumentAssets
{
    Task<DocumentAssetsResult> ListAsync(Guid documentId, DocumentActor actor, long? revision = null, Guid? versionId = null, CancellationToken cancellationToken = default);
    Task<DocumentAssetUsageResult> FindUsagesAsync(Guid documentId, Guid assetId, DocumentActor actor, CancellationToken cancellationToken = default, long? revision = null);
    Task<DocumentAssetReadResult> ReadAsync(Guid documentId, Guid assetId, DocumentActor actor, long? revision = null, Guid? versionId = null, CancellationToken cancellationToken = default);
}

public sealed class DocumentAssets(IDocumentAuthorization authorization, IDocumentStateReader reader,
    IDocumentVersionStore versions, IDocumentAssetStore store, INodeProfile? profile = null) : IDocumentAssets
{
    public async Task<DocumentAssetsResult> ListAsync(Guid documentId, DocumentActor actor, long? revision = null, Guid? versionId = null, CancellationToken cancellationToken = default)
    {
        var read = await ReadStateAsync(documentId, actor, revision, versionId, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        return new("OK", new(documentId, state.Revision, state.Document.Assets) { Fonts = state.Document.Fonts, CoverAssetId = state.Document.CoverAssetId });
    }

    public async Task<DocumentAssetReadResult> ReadAsync(Guid documentId, Guid assetId, DocumentActor actor, long? revision = null, Guid? versionId = null, CancellationToken cancellationToken = default)
    {
        var read = await ReadStateAsync(documentId, actor, revision, versionId, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        if (assetId == Guid.Empty) return new("INVALID_ID");
        var asset = versionId is null ? read.Model!.AssetsById.GetValueOrDefault(assetId)
            : state.Document.Assets.FirstOrDefault(a => a.Id == assetId);
        if (asset is null) return new("ASSET_NOT_FOUND");
        var content = await store.ReadAssetContentAsync(documentId, asset, cancellationToken);
        return content is null ? new("ASSET_CONTENT_UNAVAILABLE") : new("OK", state.Revision, new(asset, content));
    }

    public async Task<DocumentAssetUsageResult> FindUsagesAsync(Guid documentId, Guid assetId, DocumentActor actor, CancellationToken cancellationToken = default, long? revision = null)
    {
        var read = await ReadStateAsync(documentId, actor, revision, null, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        if (!state.Document.Assets.Any(a => a.Id == assetId && DocumentAssetValidator.IsImageContentType(a.ContentType)))
            return new("ASSET_NOT_FOUND");
        if (profile is null) return new("PROFILE_UNAVAILABLE");
        return new("OK", ImageAssetDependencies.Find(state.Document, assetId, PortableUiProfileResolver.Require(state.Document.Profile, profile)));
    }

    private async Task<DocumentStateReadResult> ReadStateAsync(Guid documentId, DocumentActor actor, long? revision,
        Guid? versionId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || versionId == Guid.Empty) return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        if (revision is not null && versionId is not null) return new("INVALID_QUERY");
        if (versionId is not { } version)
            return await reader.ReadAsync(documentId, revision, cancellationToken);

        var saved = await versions.ReadVersionAsync(documentId, version, cancellationToken);
        return new(saved.Code, saved.Version?.Snapshot);
    }
}

internal sealed partial class DocumentCommandOperations
{
    public async Task<CommandResult> HandleAsync(UploadDocumentAssetCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command); ArgumentNullException.ThrowIfNull(actor);
        CommandResult Result(string code, long? revision = null, string? explanation = null) => new(command.DocumentId,
            command.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow, Explanation: explanation,
            AffectedIds: code == "ACCEPTED" ? [command.AssetId] : null) { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Result("FORBIDDEN");
        if (command.DocumentId == Guid.Empty || command.CommandId == Guid.Empty) return Result("INVALID_ID");
        // Bound allocation even for internal clients. Freeze bytes before asynchronous execution.
        var content = command.Content is { Length: <= DocumentAssetValidator.MaxAssetBytes } ? command.Content.ToArray() : null;
        return await execution.ExecuteAsync(command.DocumentId, command.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (command.AssetId == Guid.Empty) return new(Result("INVALID_ID"), null);
            if (content is null) return new(Result(command.Content is null ? "INVALID_ASSET" : "ASSET_TOO_LARGE"), null);
            if (!DocumentAssetContentFormat.IsSupported(command.ContentType))
                return new(Result("INVALID_ASSET", explanation: "Unsupported or missing resource MIME type."), null);
            if (DocumentAssetContentFormat.Inspect(command.AssetId, command.ContentType, content) is not { } asset)
                return new(Result("INVALID_ASSET", explanation: "Resource content is invalid for the declared MIME type, damaged, or exceeds format-specific limits."), null);
            if (DocumentFontValidator.IsFontContentType(asset.ContentType) != (command.Font is not null))
                return new(Result("INVALID_FONT_MANIFEST"), null);
            if (DocumentAssetValidator.IsImageContentType(asset.ContentType))
            {
                if (command.Name is not null && !ImageAssetNames.IsValid(command.Name))
                    return new(Result("INVALID_RESOURCE_PATH", explanation: ResourceFolders.InvalidPathMessage) with { Property = "name" }, null);
                asset = asset with { IsAnimated = asset.IsAnimated ?? false, Name = ImageAssetNames.Allocate(command.Name, asset.Id,
                    state.Document.Assets.Where(a => DocumentAssetValidator.IsImageContentType(a.ContentType)).Select(ImageAssetNames.EffectiveName)) };
            }
            DocumentFontFamily? family = null;
            if (command.Font is { } font)
            {
                var existing = state.Document.Fonts.FirstOrDefault(f => f.Id == font.FamilyId);
                if (existing is not null && existing.Name != font.FamilyName)
                    return new(Result("INVALID_FONT_MANIFEST"), null);
                var face = new DocumentFontFace(font.FaceId, asset.Id, font.FaceName, font.WeightFrom, font.WeightTo, font.Style);
                family = new(font.FamilyId, font.FamilyName, [.. (existing?.Faces ?? []), face]);
            }
            var added = new AssetAdded(asset, family);
            var document = added.Apply(state.Document);
            if (!DocumentAssetValidator.IsValid(document.Assets)) return new(Result(state.Document.Assets.Any(a => a.Id == asset.Id) ? "DUPLICATE_ID" : "ASSET_LIMIT_EXCEEDED"), null);
            if (!DocumentFontValidator.IsValid(document.Fonts, document.Assets)) return new(Result("INVALID_FONT_MANIFEST"), null);
            var errors = DocumentStructureValidator.Validate(document, profile);
            if (errors.Count != 0) return new(Result(errors.Any(e => e.Code == "duplicate-id") ? "DUPLICATE_ID" : "INVALID_ASSET_MANIFEST"), null);
            if (ResourceFolders.IntroducesConflicts(state.Document, document, ResourceFolders.Images)) return new(Result("RESOURCE_FOLDER_CONFLICT"), null);
            var next = new DocumentState(document, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision), next, added, AssetContent: new(asset, content));
        }, cancellationToken, authorize: async () => await authorization.CanEditAsync(actor, command.DocumentId, cancellationToken) ? null : Result("FORBIDDEN"));
    }
}
