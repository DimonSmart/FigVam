using System.Text.Json.Serialization;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record ComponentPackageMetadata(int FormatVersion, string Name, IReadOnlyList<Guid> RootComponentIds,
    string? Description = null)
{
    public const int CurrentVersion = 1;
    public const int MaxRootComponents = 1000;
    public bool IsValid() => FormatVersion == CurrentVersion && !string.IsNullOrWhiteSpace(Name) &&
        Name.Length <= 256 && !Name.Any(char.IsControl) && Description?.Length is not > 4096 &&
        RootComponentIds is { Count: > 0 and <= MaxRootComponents } &&
        RootComponentIds.All(id => id != Guid.Empty) && RootComponentIds.Distinct().Count() == RootComponentIds.Count;
}

public sealed record ComponentPackageAnalysis(string Code, long? Revision,
    ComponentPackageMetadata? Package, IReadOnlyList<DocumentReadDiagnostic> Diagnostics)
{
    public IReadOnlyList<ComponentPackageEntry> Entries { get; init; } = [];
    public long EstimatedBytes { get; init; }
}

public sealed record ComponentPackageEntry(string Category, Guid Id, string Name, bool Root = false);

public sealed record ComponentPackageExportResult(ComponentPackageAnalysis Analysis, byte[]? Content = null);

public sealed class ComponentPackageExporter(IDocumentAuthorization authorization, IDocumentStateReader reader,
    IDocumentAssetStore assets, INodeProfile profile)
{
    public async Task<ComponentPackageExportResult> ExportAsync(Guid documentId, long? revision,
        ComponentPackageMetadata package, DocumentActor actor, bool analyzeOnly, CancellationToken ct = default)
    {
        ComponentPackageExportResult Fail(string code) => new(new(code, null, null, []));
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanEditAsync(actor, documentId, ct))
            return Fail("FORBIDDEN");
        if (documentId == Guid.Empty || revision < 0 || !package.IsValid()) return Fail("INVALID_PACKAGE_METADATA");
        var read = await reader.ReadAsync(documentId, revision, ct);
        if (read.State is not { } state) return Fail(read.Code);
        package = package with { RootComponentIds = package.RootComponentIds.Order().ToArray() };
        var projection = ComponentPackageDependencies.Project(state.Document, package.RootComponentIds, profile);
        if (projection.Document is not { } document)
            return new(new("INVALID_PACKAGE_DEPENDENCIES", state.Revision, package, projection.Diagnostics));
        ct.ThrowIfCancellationRequested();
        var snapshot = new DocumentJsonExport(DocumentJsonFormat.SchemaVersion, state.Revision, null, document);
        var bytes = DocumentJsonFormat.Serialize(snapshot);
        var analysis = new ComponentPackageAnalysis("OK", state.Revision, package, [])
        {
            Entries = Describe(document, package.RootComponentIds),
            EstimatedBytes = bytes.LongLength + document.Assets.Sum(a => (long)a.ByteLength)
        };
        if (bytes.Length > DocumentJsonFormat.MaxBytes ||
            DocumentJsonFormat.ParseBoundedJson(bytes) is null || DocumentJsonFormat.ExceedsTreeDepth(document))
            return new(analysis with { Code = "EXPORT_TOO_LARGE" });
        if (analyzeOnly) return new(analysis);
        var result = await DocumentContainerExporter.WriteAsync(documentId, snapshot, bytes, assets, package, ct);
        return new(analysis with { Code = result.Code }, result.Content);
    }

    public static IReadOnlyList<ComponentPackageEntry> Describe(DocumentStructure document, IReadOnlyList<Guid> roots)
    {
        var rootSet = roots.ToHashSet();
        return document.ComponentDefinitions.Select(d => new ComponentPackageEntry("component", d.Id, d.Name, rootSet.Contains(d.Id)))
            .Concat(document.Nodes.Select(n => new ComponentPackageEntry("node", n.Id, n.Name)))
            .Concat(document.Tokens.Select(t => new ComponentPackageEntry("token", t.Id, t.Name)))
            .Concat(document.Styles.Select(s => new ComponentPackageEntry("style", s.Id, s.Name)))
            .Concat(document.Assets.Select(a => new ComponentPackageEntry("asset", a.Id, a.ContentType)))
            .Concat(document.Fonts.Select(f => new ComponentPackageEntry("font", f.Id, f.Name)))
            .Concat(document.Datasets.Select(d => new ComponentPackageEntry("dataset", d.Id, d.Name)))
            .Concat(document.PrototypeVariables.Select(v => new ComponentPackageEntry("variable", v.Id, v.Name)))
            .Concat(document.Scenarios.Select(s => new ComponentPackageEntry("scenario", s.Id, s.Event.ToString())))
            .OrderBy(e => e.Category, StringComparer.Ordinal).ThenBy(e => e.Id).ToArray();
    }
}
