using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record ComponentPackageImportAnalysis(string Code, long? Revision,
    ComponentPackageMetadata? Package, IReadOnlyList<ComponentPackageEntry> Entries,
    IReadOnlyList<ComponentPackageConflict> Conflicts, IReadOnlyList<DocumentReadDiagnostic> Diagnostics)
{
    public IReadOnlyList<ComponentPackageAssetReuse> AssetReuseCandidates { get; init; } = [];
}

public sealed record ComponentPackageAssetReuse(Guid SourceId, Guid TargetId, string ContentType, int ByteLength);

public sealed class ComponentPackageImporter(IDocumentAuthorization authorization, IDocumentFileReader files,
    IDocumentStateReader reader, IDocumentCommandJournal journal, INodeProfile profile)
{
    public async Task<ComponentPackageImportAnalysis> ValidateAsync(Guid documentId, Stream content, DocumentActor actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanEditAsync(actor, documentId, ct))
            return new("FORBIDDEN", null, null, [], [], []);
        var read = await files.ReadComponentPackageAsync(content, ct);
        if (read.Document is null || read.Package is null)
            return new("INVALID_PACKAGE", null, null, [], [], read.Diagnostics);
        return new("OK", null, read.Package, ComponentPackageExporter.Describe(read.Document.Document, read.Package.RootComponentIds), [], []);
    }

    public async Task<ComponentPackageImportAnalysis> AnalyzeAsync(Guid documentId, Stream content, IReadOnlyList<Guid>? selectedRoots,
        IReadOnlyDictionary<Guid, Guid>? reuseAssets, DocumentActor actor, CancellationToken ct = default)
    {
        ComponentPackageImportAnalysis Fail(string code) => new(code, null, null, [], [], []);
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanEditAsync(actor, documentId, ct))
            return Fail("FORBIDDEN");
        var read = await files.ReadComponentPackageAsync(content, ct);
        if (read.Document is null || read.Package is null)
            return new("INVALID_PACKAGE", null, null, [], [], read.Diagnostics);
        var current = await reader.ReadAsync(documentId, null, ct);
        if (current.State is not { } state) return Fail(current.Code);
        var roots = (selectedRoots ?? read.Package.RootComponentIds).Distinct().Order().ToArray();
        var plan = ComponentPackageImportPlanner.Plan(state.Document, read, roots, reuseAssets ?? new Dictionary<Guid, Guid>(), profile);
        var projection = ComponentPackageDependencies.Project(read.Document.Document, roots, profile);
        return new(plan.Document is null ? "INVALID_PACKAGE_IMPORT" : "OK", state.Revision, read.Package,
            projection.Document is { } subset ? ComponentPackageExporter.Describe(subset, roots) : [], plan.Conflicts, plan.Diagnostics)
        {
            AssetReuseCandidates = projection.Document is { } projected
                ? (from sourceAsset in projected.Assets
                   where !DocumentFontValidator.IsFontContentType(sourceAsset.ContentType)
                   from targetAsset in state.Document.Assets
                   where DocumentAssetContentFormat.SameContent(sourceAsset, targetAsset)
                   select new ComponentPackageAssetReuse(sourceAsset.Id, targetAsset.Id, sourceAsset.ContentType, sourceAsset.ByteLength)).ToArray()
                : []
        };
    }

    public async Task<CommandResult> ImportAsync(Guid documentId, Guid commandId, long expectedRevision,
        Stream content, IReadOnlyList<Guid>? selectedRoots, IReadOnlyDictionary<Guid, Guid>? reuseAssets, DocumentActor actor,
        CancellationToken ct = default)
    {
        CommandResult Result(string code, long? revision = null, string? explanation = null, IReadOnlyList<Guid>? affected = null)
            => new(documentId, commandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow,
                Explanation: explanation, AffectedIds: affected) { Source = actor.Source };
        if (documentId == Guid.Empty || commandId == Guid.Empty) return Result("INVALID_ID");
        if (expectedRevision < 0) return Result("INVALID_REVISION");
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanEditAsync(actor, documentId, ct))
            return Result("FORBIDDEN");
        // Even a retry is authorized; the journal checks the receipt before the callback.
        // Parse outside the writer transaction to avoid blocking edits on untrusted ZIP input.
        var read = await files.ReadComponentPackageAsync(content, ct);
        return await journal.ExecuteAsync(documentId, commandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != expectedRevision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            if (read.Document is null || read.Package is null)
                return new(Result("INVALID_PACKAGE", state.Revision, read.Diagnostics.FirstOrDefault()?.Message), null);
            var roots = (selectedRoots ?? read.Package.RootComponentIds).Distinct().Order().ToArray();
            var plan = ComponentPackageImportPlanner.Plan(state.Document, read, roots, reuseAssets ?? new Dictionary<Guid, Guid>(), profile);
            if (plan.Document is not { } updated)
                return new(Result("INVALID_PACKAGE_IMPORT", state.Revision, plan.Diagnostics.FirstOrDefault()?.Message), null);
            var patch = DocumentPatch.Between(state.Document, updated);
            var revision = checked(state.Revision + 1);
            return new DocumentChange(Result("ACCEPTED", revision, affected: roots.Select(id => plan.IdentityMap[id]).ToArray()) with { IdentityMap = plan.IdentityMap },
                new(updated, revision), new BatchApplied(patch)) { HistoryPatch = patch, PackageAssetContents = plan.NewAssets };
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, documentId, ct) ? null : Result("FORBIDDEN"));
    }
}
