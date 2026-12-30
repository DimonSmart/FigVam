using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Core.Tests;

public sealed class DocumentFileReaderTests
{
    private sealed class Profile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool IsKnownKind(string kind) => kind == "frame";
        public bool CanContainChildren(string kind) => kind == "frame";
        public NodePropertyDefinition? GetProperty(string kind, string property) => null;
        public bool SupportsPreviewEvent(string kind, PreviewEvent value) => false;
        public bool SupportsPreviewAction(PreviewAction action) => false;
        public bool SupportsDemoValue(string kind) => false;
    }
    private static readonly DocumentFileReader Reader = new(new Profile());
    private static DocumentJsonExport Export()
    {
        var screen = Guid.NewGuid(); var node = Guid.NewGuid();
        return new(1, 7, null, new(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])],
            [new(screen, [node], new(800, 600))], [new(node, "frame", [])]));
    }
    private static byte[] Bytes() => DocumentJsonFormat.Serialize(Export());
    private static Task<DocumentReadResult> Json(byte[] bytes) => Reader.ReadJsonAsync(new MemoryStream(bytes));
    private static Task<DocumentReadResult> Container(byte[] bytes) => Reader.ReadContainerAsync(new MemoryStream(bytes));
    private static byte[] Zip(byte[] doc, Action<JsonObject>? manifestChange = null,
        Action<ZipArchive>? zipChange = null, bool includeDocument = true)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            var manifest = new JsonObject { ["schemaVersion"] = 1, ["files"] = new JsonArray(new JsonObject {
                ["path"] = "document.json", ["size"] = doc.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(doc)) }) };
            manifestChange?.Invoke(manifest);
            Write(zip, "manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
            if (includeDocument) Write(zip, "document.json", doc);
            zipChange?.Invoke(zip);
        }
        return output.ToArray();
    }
    private static void Write(ZipArchive zip, string path, byte[] bytes)
    { using var stream = zip.CreateEntry(path, CompressionLevel.SmallestSize).Open(); stream.Write(bytes); }
    private static void Error(DocumentReadResult result, string code)
    { Assert.Null(result.Document); Assert.Contains(result.Diagnostics, d => d.Code == code); }

    [Fact]
    public async Task ValidCurrentFormatsReturnIdenticalTypedDocumentWithoutMutation()
    {
        var export = Export(); var bytes = DocumentJsonFormat.Serialize(export);
        var json = await Json(bytes); Assert.Empty(json.Diagnostics);
        Assert.Equal(bytes, DocumentJsonFormat.Serialize(json.Document!));
        var zipped = await Container(Zip(bytes)); Assert.Empty(zipped.Diagnostics);
        Assert.Equal(bytes, DocumentJsonFormat.Serialize(zipped.Document!));
        Assert.Equal(bytes, DocumentJsonFormat.Serialize(export));
        var saved = export with { SavedVersion = new(Guid.NewGuid(), "Review", DateTimeOffset.UtcNow, "owner", export.Revision) };
        Assert.Empty((await Json(DocumentJsonFormat.Serialize(saved))).Diagnostics);
    }

    private sealed class Exporter(byte[] bytes) : IDocumentJsonExporter
    {
        public Task<DocumentJsonExportResult> ExportAsync(Guid id, long? revision, Guid? version,
            DocumentActor actor, CancellationToken cancellationToken = default) => Task.FromResult(new DocumentJsonExportResult("OK", bytes));
    }

    private sealed class EmptyAssetStore : IDocumentAssetStore
    {
        public Task<byte[]?> ReadAssetContentAsync(Guid documentId, DocumentAsset asset, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Asset content was not expected.");
    }

    private sealed class ExportSource(DocumentStructure document) : IDocumentAuthorization, IDocumentStateReader, IDocumentVersionStore
    {
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
        public Task<DocumentStateReadResult> ReadAsync(Guid id, long? revision, CancellationToken ct = default)
            => Task.FromResult(new DocumentStateReadResult("OK", new(document, 7)));
        public Task<DocumentVersionResult> ReadVersionAsync(Guid id, Guid version, CancellationToken ct = default)
            => throw new InvalidOperationException();
        public Task<DocumentVersionListResult> ListVersionsAsync(Guid id, int limit, long? before, CancellationToken ct = default)
            => throw new InvalidOperationException();
    }

    private static IDocumentJsonExporter JsonExporter(DocumentStructure document)
    {
        var source = new ExportSource(document);
        return new DocumentJsonExporter(source, source, source, new Profile());
    }

    private static DocumentStructure WithNodes(int count)
    {
        var document = Export().Document;
        var nodes = Enumerable.Range(0, count).Select(_ => new NodeStructure(Guid.NewGuid(), "frame", [])).ToArray();
        return document with { Nodes = nodes, Screens = [document.Screens[0] with { ChildIds = nodes.Select(n => n.Id).ToArray() }] };
    }

    [Fact]
    public async Task LargeValidDocumentRoundTripsThroughJsonAndContainerExport()
    {
        var document = WithNodes(1001);
        Assert.Empty(DocumentStructureValidator.Validate(document, new Profile()));
        var exporter = JsonExporter(document);
        var exported = await exporter.ExportAsync(document.Id, null, null, new("owner"));
        Assert.Equal("OK", exported.Code);
        var read = await Json(exported.Content!);
        Assert.Empty(read.Diagnostics);
        Assert.Equal(1001, read.Document!.Document.Nodes.Count);
        var container = await new DocumentContainerExporter(exporter, new EmptyAssetStore()).ExportAsync(document.Id, null, null, new("owner"));
        Assert.Equal("OK", container.Code);
        var reopened = await Container(container.Content!);
        Assert.Empty(reopened.Diagnostics);
        Assert.Equal(exported.Content, DocumentJsonFormat.Serialize(reopened.Document!));
    }

    [Fact]
    public async Task LargeComponentPackageUsesSameBudgetAsDocument()
    {
        var document = WithNodes(1001);
        var root = document.Nodes[0];
        var definition = new ComponentDefinition(Guid.NewGuid(), "Large", "", root.Id, [], [], []);
        document = document with
        {
            Nodes = [root with { ChildIds = document.Nodes.Skip(1).Select(n => n.Id).ToArray() }, .. document.Nodes.Skip(1)],
            Screens = [document.Screens[0] with { ChildIds = [root.Id] }],
            ComponentDefinitions = [definition]
        };
        var source = new ExportSource(document);
        var result = await new ComponentPackageExporter(source, source, new EmptyAssetStore(), new Profile())
            .ExportAsync(document.Id, null, new(1, "Large", [definition.Id]), new("owner"), false);
        Assert.Equal("OK", result.Analysis.Code);
        var reopened = await Reader.ReadComponentPackageAsync(new MemoryStream(result.Content!));
        Assert.Empty(reopened.Diagnostics);
        Assert.Equal(1001, reopened.Document!.Document.Nodes.Count);
    }

    [Fact]
    public async Task ExternalFontWithoutBinaryAssetDoesNotPreventJsonExportOrImport()
    {
        var document = Export().Document with { Fonts = [new(Guid.NewGuid(), "Oswald",
            [new(Guid.NewGuid(), null, "Regular", 400, 400, DocumentFontStyle.Normal,
                "https://fonts.gstatic.com/s/oswald/v57/TK3_WkUHHAIjg75cFRf3bXL8LICs1_FvsUZiZQ.woff2")])] };
        Assert.Empty(DocumentStructureValidator.Validate(document, new Profile()));
        var exporter = JsonExporter(document);
        var exported = await exporter.ExportAsync(document.Id, null, null, new("owner"));
        Assert.Equal("OK", exported.Code);
        var read = await Json(exported.Content!);
        Assert.Empty(read.Diagnostics);
        Assert.Equal(document.Fonts[0].Faces[0], read.Document!.Document.Fonts[0].Faces[0]);
        var container = await new DocumentContainerExporter(exporter, new EmptyAssetStore()).ExportAsync(document.Id, null, null, new("owner"));
        Assert.Equal("OK", container.Code);
        Assert.Empty((await Container(container.Content!)).Diagnostics);
    }

    [Fact]
    public async Task ExportRejectsDocumentThatExceedsReaderJsonValueBudget()
    {
        var document = WithNodes(15000);
        var bytes = DocumentJsonFormat.Serialize(new(1, 7, null, document));
        Assert.True(bytes.Length < DocumentJsonFormat.MaxBytes);
        Error(await Json(bytes), "INVALID_JSON");
        var exported = await JsonExporter(document).ExportAsync(document.Id, null, null, new("owner"));
        Assert.Equal("EXPORT_TOO_LARGE", exported.Code);
        Assert.Null(exported.Content);
    }

    [Fact]
    public async Task ReadsContainerProducedByCurrentExporterAndNonSeekableInput()
    {
        var export = Export();
        export = export with { Document = export.Document with { Datasets = [new(Guid.NewGuid(), "Local", "{\"message\":\"hello\"}")] } };
        var bytes = DocumentJsonFormat.Serialize(export);
        var result = await new DocumentContainerExporter(new Exporter(bytes), new EmptyAssetStore()).ExportAsync(export.Document.Id, null, null, new("owner"));
        using var input = new NonSeekable(result.Content!);
        var read = await Reader.ReadContainerAsync(input);
        Assert.Empty(read.Diagnostics); Assert.Equal(bytes, DocumentJsonFormat.Serialize(read.Document!));
    }

    private sealed class NonSeekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    }

    [Theory]
    [InlineData("null", "INVALID_JSON")]
    [InlineData("[]", "INVALID_JSON")]
    [InlineData("{", "INVALID_JSON")]
    [InlineData("{\"schemaVersion\":1,\"schemaVersion\":1}", "INVALID_JSON")]
    [InlineData("{\"schemaVersion\":2}", "UNSUPPORTED_SCHEMA_VERSION")]
    [InlineData("{\"schemaVersion\":1}", "INVALID_SCHEMA")]
    [InlineData("{\"schemaVersion\":1,\"document\":\"invalid\"}", "INVALID_SCHEMA")]
    public async Task MalformedOrUnsupportedJsonIsDiagnosed(string json, string code)
        => Error(await Json(Encoding.UTF8.GetBytes(json)), code);

    [Fact]
    public async Task SchemaRejectsNullsMissingFieldsUnknownTypesAndUnexpectedProperties()
    {
        Action<JsonNode>[] changes = [
            j => j.AsObject().Remove("savedVersion"),
            j => j["document"]!["pages"] = null,
            j => j["document"]!["nodes"]![0] = null,
            j => j["document"]!["nodes"]![0]!["childIds"] = null,
            j => j["document"]!["nodes"]![0]!["properties"] = null,
            j => j["document"]!["nodes"]![0]!["properties"]!["x"] = new JsonObject { ["type"] = "unknown" },
            j => j["revision"] = -1,
            j => j["profileVersion"] = 99,
            j => j["document"]!["id"] = "bad-id"
        ];
        foreach (var change in changes)
        {
            var json = JsonNode.Parse(Bytes())!; change(json);
            Error(await Json(Encoding.UTF8.GetBytes(json.ToJsonString())), "INVALID_SCHEMA");
        }
    }

    [Fact]
    public async Task StructureReferencesCyclesKindsAndSavedMetadataAreValidated()
    {
        var original = Export(); var node = original.Document.Nodes[0];
        var changed = original with { Document = original.Document with { Nodes = [node with { Kind = "unknown" }] } };
        Error(await Json(DocumentJsonFormat.Serialize(changed)), "unknown-node-kind");
        changed = original with { Document = original.Document with { Nodes = [node with { ChildIds = [Guid.NewGuid()] }] } };
        Error(await Json(DocumentJsonFormat.Serialize(changed)), "missing-reference");
        changed = original with { Document = original.Document with { Nodes = [node with { ChildIds = [node.Id] }] } };
        Error(await Json(DocumentJsonFormat.Serialize(changed)), "cycle");
        changed = original with { SavedVersion = new(Guid.NewGuid(), null, DateTimeOffset.UtcNow, "owner", 8) };
        Error(await Json(DocumentJsonFormat.Serialize(changed)), "INVALID_SAVED_VERSION");
        changed = original with { Document = original.Document with { Nodes = [node with { Properties =
            ImmutableSortedDictionary<string, NodePropertyValue>.Empty.Add("image", new NodeAssetValue(Guid.NewGuid())) }] } };
        Error(await Json(DocumentJsonFormat.Serialize(changed)), "MISSING_DEPENDENCY");
    }

    [Fact]
    public async Task EnforcesInputJsonDepthAndTreeDepthBounds()
    {
        Error(await Json([.. Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"x\":\""), 0xff, .. Encoding.UTF8.GetBytes("\"}")]), "INVALID_JSON");
        Error(await Json(new byte[DocumentJsonFormat.MaxBytes + 1]), "FILE_TOO_LARGE");
        Error(await Container(new byte[DocumentFileReader.MaxContainerBytes + 1]), "FILE_TOO_LARGE");
        Error(await Json(Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"x\":" + new string('[', 65) + "0" + new string(']', 65) + "}")), "INVALID_JSON");
        var export = Export();
        var ids = Enumerable.Range(0, DocumentStructureLimits.MaxTreeDepth + 1).Select(_ => Guid.NewGuid()).ToArray();
        var nodes = ids.Select((id, i) => new NodeStructure(id, "frame", i + 1 < ids.Length ? [ids[i + 1]] : [])).ToArray();
        var deep = export with { Document = export.Document with { Nodes = nodes,
            Screens = [export.Document.Screens[0] with { ChildIds = [ids[0]] }] } };
        Error(await Json(DocumentJsonFormat.Serialize(deep)), "DOCUMENT_DEPTH");
        var exported = await JsonExporter(deep.Document).ExportAsync(deep.Document.Id, null, null, new("owner"));
        Assert.Equal("EXPORT_TOO_LARGE", exported.Code);
    }

    [Fact]
    public async Task ManifestRequiresSupportedSchemaExactDependencySizeAndHash()
    {
        var doc = Bytes();
        Assert.Empty((await Container(Zip(doc, m => m["files"]![0]!["size"] = JsonNode.Parse(doc.Length + ".0")))).Diagnostics);
        Error(await Container(Zip(doc, m => m["schemaVersion"] = 2)), "UNSUPPORTED_SCHEMA_VERSION");
        Error(await Container(Zip(doc, m => m["extra"] = true)), "INVALID_SCHEMA");
        Error(await Container(Zip(doc, m => m["files"]![0]!["path"] = "../document.json")), "INVALID_SCHEMA");
        Error(await Container(Zip(doc, m => m["files"]![0]!["size"] = doc.Length + 1)), "SIZE_MISMATCH");
        Error(await Container(Zip(doc, m => m["files"]![0]!["sha256"] = new string('0', 64))), "HASH_MISMATCH");
        Error(await Container(Zip(doc, m => m["files"]![0]!["sha256"] = "invalid")), "INVALID_SCHEMA");
        Error(await Container(Zip(doc, includeDocument: false)), "MISSING_DEPENDENCY");
        Error(await Container([1, 2, 3]), "INVALID_CONTAINER");
    }

    [Theory]
    [InlineData("../document.json", "UNSAFE_ENTRY_PATH")]
    [InlineData("/document.json", "UNSAFE_ENTRY_PATH")]
    [InlineData("a\\b", "UNSAFE_ENTRY_PATH")]
    [InlineData("C:document.json", "UNSAFE_ENTRY_PATH")]
    [InlineData("./document.json", "UNSAFE_ENTRY_PATH")]
    [InlineData("tokens.json", "UNSUPPORTED_ENTRY")]
    [InlineData("MANIFEST.JSON", "DUPLICATE_ENTRY")]
    public async Task RejectsUnsafeUnexpectedAndCaseAliasedPaths(string path, string code)
        => Error(await Container(Zip(Bytes(), zipChange: zip => Write(zip, path, []), includeDocument: false)), code);

    [Fact]
    public async Task RejectsDuplicateEntriesExpansionBombsAndSymlinks()
    {
        Error(await Container(Zip(Bytes(), zipChange: zip => Write(zip, "document.json", []))), "DUPLICATE_ENTRY");
        Error(await Container(Zip(Bytes(), zipChange: zip => Write(zip, "manifest.json", []), includeDocument: false)), "DUPLICATE_ENTRY");
        Error(await Container(Zip(new byte[DocumentJsonFormat.MaxBytes + 1])), "FILE_TOO_LARGE");
        foreach (var attributes in new[] { 0xA000 << 16, 0x1000 << 16, 0x10 })
            Error(await Container(Zip(Bytes(), zipChange: zip => zip.CreateEntry("document.json").ExternalAttributes = attributes, includeDocument: false)), "UNSAFE_ENTRY_TYPE");
    }

    [Fact]
    public async Task DictionaryKeyAliasesCannotSilentlyOverwriteData()
    {
        var id = "abcdef01-2345-6789-abcd-ef0123456789";
        var aliases = "{\"schemaVersion\":1,\"map\":{\"" + id + "\":1,\"" + id.ToUpperInvariant() + "\":2}}";
        Error(await Json(Encoding.UTF8.GetBytes(aliases)), "INVALID_JSON");
        var json = JsonNode.Parse(Bytes())!;
        json["document"]!["tokens"] = new JsonArray(new JsonObject {
            ["id"] = Guid.NewGuid(), ["name"] = "Spacing", ["type"] = "Spacing",
            ["values"] = new JsonObject { ["Light"] = new JsonObject { ["expression"] = "literal", ["value"] = new JsonObject { ["type"] = "spacing", ["value"] = 8 } },
                ["light"] = new JsonObject { ["expression"] = "literal", ["value"] = new JsonObject { ["type"] = "spacing", ["value"] = 9 } } } });
        Error(await Json(Encoding.UTF8.GetBytes(json.ToJsonString())), "INVALID_SCHEMA");
    }

    [Fact]
    public async Task CancellationIsPreserved()
    {
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reader.ReadJsonAsync(new MemoryStream(Bytes()), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reader.ReadContainerAsync(new MemoryStream(Zip(Bytes())), cts.Token));
    }
}

