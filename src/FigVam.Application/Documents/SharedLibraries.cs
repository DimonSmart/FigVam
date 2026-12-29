using System.Security.Cryptography;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record LibraryRelease(Guid SourceDocumentId, string Name, string Version, long SourceRevision,
    string Sha256, int ByteCount, DateTimeOffset PublishedAt, string? Description);
public sealed record LibraryPublicationRequest(string Version, long Revision, ComponentPackageMetadata Package);
public sealed record LibraryPublicationResult(string Code, LibraryRelease? Release = null, string? Detail = null);
public sealed record LibraryReleaseContent(LibraryRelease Release, byte[] Content);
public sealed record LibraryCatalogEntry(Guid SourceDocumentId, string DocumentName, IReadOnlyList<LibraryRelease> Versions);
public sealed record LibraryCatalogResponse(IReadOnlyList<LibraryCatalogEntry> Items, Guid? NextCursor);
public sealed record LibraryInstallRequest(Guid SourceDocumentId, string Version, Guid CommandId, long ExpectedRevision);
public sealed record LibraryDetachRequest(Guid SourceDocumentId, Guid CommandId, long ExpectedRevision);
public sealed record LibraryUpdateAnalysis(string Code, long Revision, string? CurrentVersion,
    LibraryRelease? Release, IReadOnlyList<ComponentPackageConflict> Conflicts, IReadOnlyList<DocumentReadDiagnostic> Diagnostics);
public sealed record InstalledLibraryInfo(Guid SourceDocumentId, string Name, string Version, string Sha256, IReadOnlyList<Guid> OwnedIds);
public sealed record InstalledLibraryResponse(long Revision, IReadOnlyList<InstalledLibraryInfo> Items);

public interface ISharedLibraryStore
{
    Task<LibraryPublicationResult> PublishLibraryAsync(LibraryRelease release, byte[] content, DocumentActor actor, CancellationToken ct);
    Task<IReadOnlyList<LibraryRelease>?> ListLibraryReleasesAsync(Guid sourceDocumentId, DocumentActor actor, CancellationToken ct);
    Task<LibraryReleaseContent?> ReadLibraryReleaseAsync(Guid sourceDocumentId, string version, DocumentActor actor, CancellationToken ct);
}

public sealed class SharedLibraries(IDocumentAuthorization authorization, IDocumentListQuery documents,
    IDocumentStateReader reader, IDocumentCommandJournal journal, IDocumentFileReader files,
    ComponentPackageExporter exporter, INodeProfile profile, ISharedLibraryStore store)
{
    public async Task<LibraryPublicationResult> PublishAsync(Guid sourceDocumentId, LibraryPublicationRequest request,
        DocumentActor actor, CancellationToken ct = default)
    {
        if (!InstalledLibraries.ValidVersion(request.Version) || request.Revision < 0 || request.Package is null)
            return new("INVALID_LIBRARY_VERSION");
        var result = await exporter.ExportAsync(sourceDocumentId, request.Revision, request.Package, actor, false, ct);
        if (result.Content is not { } bytes)
            return new(result.Analysis.Code, Detail: result.Analysis.Diagnostics.FirstOrDefault()?.Message);
        using var content = new MemoryStream(bytes, writable: false);
        var snapshot = await files.ReadComponentPackageAsync(content, ct);
        if (snapshot.Document is not { } parsed || snapshot.Diagnostics.Count != 0)
            return new("INVALID_PACKAGE", Detail: snapshot.Diagnostics.FirstOrDefault()?.Message);
        if (parsed.Document.Fonts.Any(font => font.Faces.Any(face => face.ExternalUrl is not null)))
            return new("LIBRARY_EXTERNAL_FONT", Detail: "Upload local font bytes before publishing a self-contained library.");
        return await store.PublishLibraryAsync(new(sourceDocumentId, request.Package.Name, request.Version, request.Revision,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, DateTimeOffset.UtcNow, request.Package.Description), bytes, actor, ct);
    }

    // Existing document permissions and pagination govern discovery.
    public async Task<LibraryCatalogResponse> ListAsync(DocumentActor actor, int limit = 50, Guid? cursor = null,
        IReadOnlyCollection<Guid>? selected = null, CancellationToken ct = default)
    {
        if (limit is < 1 or > 100) return new([], null);
        var page = selected is null ? await documents.ListAsync(actor, limit, cursor, ct) :
            await documents.ListSelectedAsync(actor, selected, limit, cursor, ct);
        var results = new List<LibraryCatalogEntry>();
        foreach (var item in page.Items.Where(item => item.CompatibilityIssue is null && item.Role is "Owner" or "Editor"))
            if (await store.ListLibraryReleasesAsync(item.DocumentId, actor, ct) is { Count: > 0 } releases)
                results.Add(new(item.DocumentId, item.Name, releases));
        return new(results, page.NextCursor);
    }

    public async Task<InstalledLibraryResponse?> InstalledAsync(Guid documentId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await authorization.CanReadAsync(actor, documentId, ct)) return null;
        var read = await reader.ReadAsync(documentId, null, ct);
        return read.State is { } state ? new(state.Revision, InstalledLibraries.Of(state.Document)
            .Select(l => new InstalledLibraryInfo(l.SourceDocumentId, l.Name, l.Version, l.Sha256, l.IdentityMap.Values.Order().ToArray())).ToArray()) : null;
    }

    public async Task<LibraryUpdateAnalysis> AnalyzeAsync(Guid documentId, Guid sourceId, string version,
        DocumentActor actor, CancellationToken ct = default)
    {
        LibraryUpdateAnalysis Fail(string code) => new(code, 0, null, null, [], []);
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Fail("FORBIDDEN");
        if (sourceId == documentId || !InstalledLibraries.ValidVersion(version)) return Fail("INVALID_LIBRARY_VERSION");
        var package = await ReadPackage(sourceId, version, actor, ct);
        if (package is null) return Fail("LIBRARY_VERSION_NOT_FOUND");
        var read = await reader.ReadAsync(documentId, null, ct);
        if (read.State is not { } state) return Fail(read.Code);
        var existing = InstalledLibraries.Of(state.Document).FirstOrDefault(l => l.SourceDocumentId == sourceId);
        var plan = Plan(state.Document, package.Value.Release, package.Value.Read, existing);
        return new(plan.Document is null ? "LIBRARY_UPDATE_CONFLICT" : "OK", state.Revision,
            existing?.Version, package.Value.Release, plan.Conflicts, plan.Diagnostics);
    }

    public async Task<CommandResult> InstallAsync(Guid documentId, LibraryInstallRequest request, DocumentActor actor, CancellationToken ct = default)
    {
        CommandResult Result(string code, long? revision = null, string? detail = null) =>
            new(documentId, request.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow, Explanation: detail)
            { Source = actor.Source, CommandKind = "INSTALL_SHARED_LIBRARY" };
        if (documentId == Guid.Empty || request.CommandId == Guid.Empty || request.SourceDocumentId == Guid.Empty ||
            request.SourceDocumentId == documentId || request.ExpectedRevision < 0 || !InstalledLibraries.ValidVersion(request.Version))
            return Result("INVALID_LIBRARY_VERSION");
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Result("FORBIDDEN");
        var package = await ReadPackage(request.SourceDocumentId, request.Version, actor, ct);
        if (package is null) return Result("LIBRARY_VERSION_NOT_FOUND");
        return await journal.ExecuteAsync(documentId, request.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != request.ExpectedRevision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            var prior = InstalledLibraries.Of(state.Document).FirstOrDefault(l => l.SourceDocumentId == request.SourceDocumentId);
            if (prior?.Version == request.Version && prior.Sha256 == package.Value.Release.Sha256)
                return new(Result("LIBRARY_ALREADY_INSTALLED", state.Revision), null);
            var plan = Plan(state.Document, package.Value.Release, package.Value.Read, prior);
            if (plan.Document is not { } updated)
                return new(Result("LIBRARY_UPDATE_CONFLICT", state.Revision, plan.Diagnostics.FirstOrDefault()?.Message), null);
            var patch = DocumentPatch.Between(state.Document, updated);
            var oldAssets = state.Document.Assets.ToDictionary(a => a.Id);
            var assets = plan.NewAssets.Where(a => !oldAssets.TryGetValue(a.Asset.Id, out var old) || old.Sha256 != a.Asset.Sha256).ToArray();
            var revision = checked(state.Revision + 1);
            return new DocumentChange(Result("ACCEPTED", revision) with
            { IdentityMap = plan.IdentityMap, AffectedIds = package.Value.Read.Package!.RootComponentIds.Select(id => plan.IdentityMap[id]).ToArray() },
                new(updated, revision), new BatchApplied(patch)) { HistoryPatch = patch, PackageAssetContents = assets, IsLibraryMutation = true };
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, documentId, ct) &&
            await authorization.CanEditAsync(actor, request.SourceDocumentId, ct) ? null : Result("FORBIDDEN"));
    }

    public async Task<CommandResult> DetachAsync(Guid documentId, LibraryDetachRequest request, DocumentActor actor, CancellationToken ct = default)
    {
        CommandResult Result(string code, long? revision = null) =>
            new(documentId, request.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow)
            { Source = actor.Source, CommandKind = "DETACH_SHARED_LIBRARY" };
        if (documentId == Guid.Empty || request.CommandId == Guid.Empty || request.SourceDocumentId == Guid.Empty || request.ExpectedRevision < 0)
            return Result("INVALID_ID");
        if (!await authorization.CanEditAsync(actor, documentId, ct)) return Result("FORBIDDEN");
        return await journal.ExecuteAsync(documentId, request.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != request.ExpectedRevision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            var old = InstalledLibraries.Of(state.Document);
            var remaining = old.Where(l => l.SourceDocumentId != request.SourceDocumentId).ToArray();
            if (remaining.Length == old.Count) return new(Result("LIBRARY_NOT_INSTALLED", state.Revision), null);
            var updated = state.Document with { InstalledLibraries = remaining.Length == 0 ? null : remaining };
            var patch = DocumentPatch.Between(state.Document, updated);
            var revision = checked(state.Revision + 1);
            return new DocumentChange(Result("ACCEPTED", revision), new(updated, revision), new BatchApplied(patch))
                { HistoryPatch = patch, IsLibraryMutation = true };
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, documentId, ct) ? null : Result("FORBIDDEN"));
    }

    private async Task<(LibraryRelease Release, DocumentReadResult Read)?> ReadPackage(Guid sourceId, string version, DocumentActor actor, CancellationToken ct)
    {
        var stored = await store.ReadLibraryReleaseAsync(sourceId, version, actor, ct);
        if (stored is null) return null;
        using var content = new MemoryStream(stored.Content, writable: false);
        var read = await files.ReadComponentPackageAsync(content, ct);
        return read.Document is not null && read.Package is not null && read.Diagnostics.Count == 0 ? (stored.Release, read) : null;
    }

    private ComponentPackageImportPlan Plan(DocumentStructure target, LibraryRelease release, DocumentReadResult read, InstalledLibrary? prior)
    {
        ComponentPackageImportPlan Fail(string code, string message) =>
            new(null, new Dictionary<Guid, Guid>(), [new(code, "/document/installedLibraries", message)], []);
        if (prior is null && InstalledLibraries.Of(target).Count >= InstalledLibraries.Limit)
            return Fail("LIBRARY_LIMIT", "Too many installed libraries.");
        var ids = prior?.IdentityMap.Values.ToHashSet() ?? [];
        IReadOnlyList<T> Keep<T>(IReadOnlyList<T> items, Func<T, Guid> key) =>
            ids.Count == 0 ? items : items.Where(item => !ids.Contains(key(item))).ToArray();
        var remaining = InstalledLibraries.Of(target).Where(l => l.SourceDocumentId != release.SourceDocumentId).ToArray();
        // Remove the previous owned closure, retaining consumer nodes, bindings
        // and overrides. The normal planner validates only the final replacement.
        var baseline = target with
        {
            Pages = Keep(target.Pages, p => p.Id), Screens = Keep(target.Screens, s => s.Id),
            Nodes = Keep(target.Nodes, n => n.Id), Assets = Keep(target.Assets, a => a.Id),
            Fonts = Keep(target.Fonts, f => f.Id), Datasets = Keep(target.Datasets, d => d.Id),
            PrototypeVariables = Keep(target.PrototypeVariables, v => v.Id), Scenarios = Keep(target.Scenarios, s => s.Id),
            Tokens = Keep(target.Tokens, t => t.Id), Styles = Keep(target.Styles, s => s.Id),
            ComponentDefinitions = Keep(target.ComponentDefinitions, d => d.Id), ComponentInstances = Keep(target.ComponentInstances, i => i.NodeId),
            InstalledLibraries = remaining.Length == 0 ? null : remaining
        };
        // Font family names participate in rendering, independently of IDs.
        if (prior is not null && target.Fonts.Where(f => ids.Contains(f.Id)).Any(old =>
            !read.Document!.Document.Fonts.Any(next => prior.IdentityMap.TryGetValue(next.Id, out var mapped) &&
                mapped == old.Id && string.Equals(old.Name, next.Name, StringComparison.OrdinalIgnoreCase))))
            return Fail("LIBRARY_FONT_CONFLICT", "The update removes or renames an installed font family; detach or publish a compatible version.");
        var plan = ComponentPackageImportPlanner.Plan(baseline, read, read.Package!.RootComponentIds,
            new Dictionary<Guid, Guid>(), profile, prior?.IdentityMap);
        if (plan.Document is not { } next) return plan;
        next = next with { InstalledLibraries = [.. remaining, new InstalledLibrary(release.SourceDocumentId, release.Name, release.Version, release.Sha256, plan.IdentityMap)] };
        return InstalledLibraries.IsValid(next) ? plan with { Document = next } :
            Fail("LIBRARY_UPDATE_CONFLICT", "Library snapshot ownership is invalid.");
    }
}
