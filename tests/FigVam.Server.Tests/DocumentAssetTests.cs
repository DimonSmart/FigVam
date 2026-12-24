using System.Buffers.Binary;
using System.Net;
using FigVam.Server.Documents;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Infrastructure.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Server.Tests;

public sealed class DocumentAssetTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "figvam-assets-" + Guid.NewGuid());
    private readonly Guid doc = Guid.NewGuid(), other = Guid.NewGuid(), asset = Guid.NewGuid();
    private readonly DocumentActor owner = new("owner"), viewer = new("viewer"), editor = new("editor");
    private readonly Profile profile = new();
    private SqliteDocumentJournal Journal() => new(directory, profile);
    private DocumentCommandHandler Handler() => new(Journal(), Journal(), profile);
    private DocumentAssets Assets() => new(Journal(), Journal(), Journal(), Journal(), profile);
    private UploadDocumentAssetCommand Upload(Guid? command = null) => new(doc, command ?? Guid.NewGuid(), asset, "image/png", Png());
    private async Task Initialize()
    {
        Assert.Equal("ACCEPTED", (await Journal().CreateAsync(new(doc), owner)).Code);
        Assert.Equal("ACCEPTED", (await Journal().CreateAsync(new(other), new("other-owner"))).Code);
        await Journal().SetMemberAsync(doc, viewer.Id, DocumentRole.Viewer, owner);
        await Journal().SetMemberAsync(doc, editor.Id, DocumentRole.Editor, owner);
    }

    [Fact]
    public async Task ExternalImageImportUsesDurableCommandAndDoesNotDownloadTwice()
    {
        await Initialize();
        int downloads = 0;
        var original = Png();
        using var downloader = new ExternalImageDownloader(new ImageResponseHandler(async (_, ct) =>
        {
            Interlocked.Increment(ref downloads);
            await Task.Delay(100, ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(original) { Headers = { ContentType = new("application/octet-stream") } }
            };
        }));
        DocumentImageImport Importer()
        {
            var journal = Journal();
            return new(downloader, journal, Handler(), journal, journal, new AssetImportLocks(directory));
        }

        var commandId = Guid.NewGuid();
        var first = Importer().ImportAsync(doc, commandId, asset, "https://example.com/image", null, owner, default);
        var second = Importer().ImportAsync(doc, commandId, Guid.NewGuid(), "https://example.com/image", null, owner, default);
        var receipts = await Task.WhenAll(first, second);
        Assert.True(receipts[0].Accepted, receipts[0].Code);
        Assert.Equal(receipts[0], receipts[1]);
        Assert.Equal(1, downloads);
        Assert.Equal(original, (await Assets().ReadAsync(doc, Assert.Single(receipts[0].AffectedIds!), owner)).Content!.Content);
        Assert.Equal(1, (await Assets().ListAsync(doc, owner)).Response!.Revision);
        Assert.Equal(receipts[0], await Importer().ImportAsync(doc, commandId, Guid.NewGuid(),
            "https://example.com/no-longer-exists", null, owner, default));
        Assert.Equal(1, downloads);
        Assert.Equal("FORBIDDEN", (await Importer().ImportAsync(doc, Guid.NewGuid(), Guid.NewGuid(),
            "https://example.com/image", null, viewer, default)).Code);
        Assert.Equal(1, downloads);
        Assert.Equal("ASSET_CONTENT_TYPE_MISMATCH", (await Importer().ImportAsync(doc, Guid.NewGuid(), Guid.NewGuid(),
            "https://example.com/image", "image/jpeg", owner, default)).Code);
        Assert.Equal(1, (await Assets().ListAsync(doc, owner)).Response!.Revision);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(original, (await Assets().ReadAsync(doc, Assert.Single(receipts[0].AffectedIds!), owner)).Content!.Content);
    }

    [Theory]
    [MemberData(nameof(AnimatedImageAssetsTests.Formats), MemberType = typeof(AnimatedImageAssetsTests))]
    public async Task UrlImportPreservesRegisteredImageFormats(string mimeType, string extension, byte[] bytes)
    {
        await Initialize();
        using var downloader = new ExternalImageDownloader(new ImageResponseHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("application/octet-stream") } }
            })));
        var journal = Journal();
        var importer = new DocumentImageImport(downloader, journal, Handler(), journal, journal, new AssetImportLocks(directory));
        var accepted = await importer.ImportAsync(doc, Guid.NewGuid(), asset, "https://example.com/image" + extension, null, owner, default);
        Assert.True(accepted.Accepted, accepted.Code);
        var saved = (await Assets().ReadAsync(doc, asset, owner)).Content!;
        Assert.Equal(mimeType == "image/png" ? "image/apng" : mimeType, saved.Asset.ContentType);
        Assert.Equal(bytes, saved.Content);
    }

    [Fact]
    public async Task UrlImportFailureDoesNotChangeDocument()
    {
        await Initialize();
        using var downloader = new ExternalImageDownloader(new ImageResponseHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>not an image</html>")
            })));
        var journal = Journal();
        var importer = new DocumentImageImport(downloader, journal, Handler(), journal, journal, new AssetImportLocks(directory));
        var result = await importer.ImportAsync(doc, Guid.NewGuid(), asset, "https://example.com/image", null, owner, default);
        Assert.Equal("INVALID_ASSET", result.Code);
        Assert.Equal(0, (await Assets().ListAsync(doc, owner)).Response!.Revision);
        Assert.Empty((await Assets().ListAsync(doc, owner)).Response!.Assets);
    }

    private sealed class ImageResponseHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }

    [Fact]
    public async Task UploadRecoveryVersionsRevisionsEventsAndSafeHistoryShareOneStream()
    {
        await Initialize(); var command = Upload();
        var accepted = await Handler().HandleAsync(command, owner);
        Assert.True(accepted.Accepted); Assert.Equal(1, accepted.Revision); Assert.Equal(new[] { asset }, accepted.AffectedIds);
        Assert.Equal(accepted, await Handler().HandleAsync(command with { AssetId = Guid.Empty, Content = [1], ContentType = "text/html" }, owner));
        var manifest = (await Assets().ListAsync(doc, viewer)).Response!; var item = Assert.Single(manifest.Assets);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Png())), item.Sha256);
        Assert.Equal(2, item.Width); Assert.Equal(1, item.Height); Assert.Equal(Png().Length, item.ByteLength);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        Assert.Equal("ASSET_NOT_FOUND", (await Assets().ReadAsync(doc, asset, viewer, revision: 0)).Code);
        var evt = Assert.Single((await Journal().ReadEventsAsync(doc, 0)).Events!);
        Assert.Equal("UPLOAD_ASSET", evt.Type); Assert.Equal(command.CommandId, evt.CommandId); Assert.IsType<AssetAdded>(evt.Payload);
        var saved = await Handler().HandleAsync(new SaveDocumentCommand(doc, Guid.NewGuid(), "With image"), owner);
        Assert.True(saved.Accepted);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Empty((await Assets().ListAsync(doc, viewer)).Response!.Assets);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, viewer, versionId: saved.VersionId)).Content!.Content);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, viewer, revision: 1)).Content!.Content);
        Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        for (var i = 0; i < 33; i++) Assert.True((await Handler().HandleAsync(new AddPageCommand(doc, Guid.NewGuid(), Guid.NewGuid()), editor)).Accepted);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        Assert.True((await Handler().HandleAsync(new RestoreDocumentVersionCommand(doc, Guid.NewGuid(), saved.VersionId!.Value), owner)).Accepted);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        Assert.Equal("INVALID_QUERY", (await Assets().ListAsync(doc, owner, 1, saved.VersionId)).Code);
    }

    [Fact]
    public async Task ImageMetadataAndReplacementPreserveIdentityAndHistoricalBytes()
    {
        await Initialize();
        Assert.True((await Handler().HandleAsync(Upload() with { Name = "Brand/Logo" }, owner)).Accepted);
        var first = (await Assets().ListAsync(doc, owner)).Response!;
        Assert.Equal("Brand/Logo", Assert.Single(first.Assets).Name);
        var rename = await Handler().HandleAsync(new UpdateImageAssetMetadataCommand(doc, Guid.NewGuid(), first.Revision,
            new Dictionary<Guid,string> { [asset] = "Products/Logo" }), owner);
        Assert.True(rename.Accepted, rename.Code);
        var bytes = Png(raw: [0, 0, 0, 255, 0, 255, 0]);
        var replaced = await Handler().HandleAsync(new ReplaceImageAssetCommand(doc, Guid.NewGuid(), rename.Revision!.Value, asset, "image/png", bytes), owner);
        Assert.True(replaced.Accepted, replaced.Code);
        Assert.Equal("Products/Logo", (await Assets().ReadAsync(doc, asset, viewer)).Content!.Asset.Name);
        Assert.Equal(bytes, (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, viewer, first.Revision)).Content!.Content);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(bytes, (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        var revision = (await Assets().ListAsync(doc, owner)).Response!.Revision;
        Assert.Equal("FORBIDDEN", (await Handler().HandleAsync(new DeleteImageAssetsCommand(doc, Guid.NewGuid(), revision, [asset]), viewer)).Code);
        Assert.True((await Handler().HandleAsync(new DeleteImageAssetsCommand(doc, Guid.NewGuid(), revision, [asset]), owner)).Accepted);
        Assert.Equal("ASSET_NOT_FOUND", (await Assets().ReadAsync(doc, asset, owner)).Code);
        Assert.Equal(bytes, (await Assets().ReadAsync(doc, asset, owner, revision)).Content!.Content);
    }

    [Fact]
    public async Task DocumentCoverIsVersionedAndCatalogProjectionTracksUndoAndDeletion()
    {
        await Initialize();
        Assert.Null(Assert.Single((await Journal().ListAsync(owner)).Items).CoverAssetId);
        Assert.True((await Handler().HandleAsync(Upload(), owner)).Accepted);
        var set = new SetDocumentCoverCommand(doc, Guid.NewGuid(), 1, asset);
        Assert.Equal("FORBIDDEN", (await Handler().HandleAsync(set with { CommandId = Guid.NewGuid() }, viewer)).Code);
        Assert.Equal("ASSET_NOT_FOUND", (await Handler().HandleAsync(set with { AssetId = Guid.NewGuid(), CommandId = Guid.NewGuid() }, editor)).Code);
        Assert.Equal("REVISION_CONFLICT", (await Handler().HandleAsync(set with { ExpectedRevision = 0, CommandId = Guid.NewGuid() }, editor)).Code);
        var receipt = await Handler().HandleAsync(set, owner);
        Assert.True(receipt.Accepted, receipt.Code);
        Assert.Equal(receipt, await Handler().HandleAsync(set, owner));
        Assert.Equal(asset, Assert.Single((await Journal().ListAsync(viewer)).Items).CoverAssetId);
        Assert.Empty((await Journal().ListAsync(new("outsider"))).Items);
        Assert.Equal(asset, (await Assets().ListAsync(doc, viewer)).Response!.CoverAssetId);
        Assert.Null((await Assets().ListAsync(doc, viewer, 1)).Response!.CoverAssetId);
        Assert.Single((await Assets().ListAsync(doc, owner)).Response!.Assets);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Null(Assert.Single((await Journal().ListAsync(owner)).Items).CoverAssetId);
        Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(asset, Assert.Single((await Journal().ListAsync(owner)).Items).CoverAssetId);
        var current = (await Assets().ListAsync(doc, owner)).Response!;
        Assert.True((await Handler().HandleAsync(new DeleteImageAssetsCommand(doc, Guid.NewGuid(), current.Revision, [asset]), owner)).Accepted);
        Assert.Null(Assert.Single((await Journal().ListAsync(owner)).Items).CoverAssetId);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(asset, Assert.Single((await Journal().ListAsync(owner)).Items).CoverAssetId);
        current = (await Assets().ListAsync(doc, owner)).Response!;
        var clear = await Handler().HandleAsync(new SetDocumentCoverCommand(doc, Guid.NewGuid(), current.Revision, null), editor);
        Assert.True(clear.Accepted, clear.Code);
        Assert.Null(Assert.Single((await Journal().ListAsync(owner)).Items).CoverAssetId);
        Assert.Single((await Assets().ListAsync(doc, viewer)).Response!.Assets);
    }

    [Fact]
    public async Task AuthorizationIsolationAndIdCollisionsDoNotChangeRevision()
    {
        await Initialize();
        Assert.Equal("FORBIDDEN", (await Handler().HandleAsync(Upload(), viewer)).Code);
        Assert.Equal("FORBIDDEN", (await Handler().HandleAsync(Upload(), new("other-owner"))).Code);
        Assert.Equal(0, (await Journal().ReadAsync(doc))!.Revision);
        Assert.True((await Handler().HandleAsync(Upload(), editor)).Accepted);
        Assert.Equal("FORBIDDEN", (await Assets().ReadAsync(doc, asset, new("other-owner"))).Code);
        Assert.Equal("ASSET_NOT_FOUND", (await Assets().ReadAsync(other, asset, new("other-owner"))).Code);
        Assert.Equal("DUPLICATE_ID", (await Handler().HandleAsync(Upload(), owner)).Code);
        Assert.Equal("DUPLICATE_ID", (await Handler().HandleAsync(Upload() with { AssetId = doc }, owner)).Code);
        Assert.Equal("DUPLICATE_ID", (await Handler().HandleAsync(new AddPageCommand(doc, Guid.NewGuid(), asset), owner)).Code);
        Assert.Equal(1, (await Journal().ReadAsync(doc))!.Revision);
    }

    [Fact]
    public async Task ReferencesInNodesComponentValuesAndScreenVariantsUseSnapshotManifest()
    {
        await Initialize(); Assert.True((await Handler().HandleAsync(Upload(), owner)).Accepted);
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var node = Guid.NewGuid(); var component = Guid.NewGuid(); var parameter = Guid.NewGuid(); var variant = Guid.NewGuid();
        Assert.True((await Handler().HandleAsync(new AddPageCommand(doc, Guid.NewGuid(), page), editor)).Accepted);
        Assert.True((await Handler().HandleAsync(new AddScreenCommand(doc, Guid.NewGuid(), page, screen, new(100,100)), editor)).Accepted);
        Assert.True((await Handler().HandleAsync(new AddNodeCommand(doc, Guid.NewGuid(), screen, node, "image"), editor)).Accepted);
        Assert.False((await Handler().HandleAsync(new SetNodePropertyCommand(doc, Guid.NewGuid(), node, "source", new NodeAssetValue(Guid.NewGuid())), editor)).Accepted);
        Assert.True((await Handler().HandleAsync(new SetNodePropertyCommand(doc, Guid.NewGuid(), node, "source", new NodeAssetValue(asset)), editor)).Accepted);
        Assert.Equal("UNDO_NOT_APPLICABLE", (await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Code);
        Assert.True((await Handler().HandleAsync(new AddComponentDefinitionCommand(doc, Guid.NewGuid(), component, "Image", "", node), editor)).Accepted);
        Assert.True((await Handler().HandleAsync(new AddComponentParameterCommand(doc, Guid.NewGuid(), component, new(parameter, "source", ComponentParameterType.Asset, new ComponentAsset(asset)), node, "source"), editor)).Accepted);
        Assert.True((await Handler().HandleAsync(new AddScreenVariantCommand(doc, Guid.NewGuid(), screen, variant, "Alternate"), editor)).Accepted);
        Assert.True((await Handler().HandleAsync(new SetScreenVariantOverrideCommand(doc, Guid.NewGuid(), screen, variant, node, "source", new NodeAssetValue(asset)), editor)).Accepted);
        var current = (await Journal().ReadAsync(doc))!;
        Assert.Empty(DocumentStructureValidator.Validate(current.Document, profile));
        Assert.Contains(DocumentStructureValidator.Validate(current.Document with { Assets = [] }, profile), e => e.Code == "missing-reference");
        var usage = (await Assets().FindUsagesAsync(doc, asset, viewer)).Response!;
        Assert.Contains(usage.Usages, u => u.Kind == "nodeProperty" && u.OwnerId == node);
        Assert.Contains(usage.Usages, u => u.Kind == "componentParameterDefault" && u.OwnerId == component);
        Assert.Contains(usage.Usages, u => u.Kind == "screenVariantAssetOverride" && u.OwnerId == node);
        var revision = (await Assets().ListAsync(doc, owner)).Response!.Revision;
        Assert.Equal("ASSET_IN_USE", (await Handler().HandleAsync(new DeleteImageAssetsCommand(doc, Guid.NewGuid(), revision, [asset]), owner)).Code);
        Assert.Equal(revision, (await Assets().ListAsync(doc, owner)).Response!.Revision);
        Assert.Empty((await Journal().ReadAsync(doc, 0)).State!.Document.Assets);
        Assert.Equal(Png(), (await Assets().ReadAsync(doc, asset, owner)).Content!.Content);
    }

    [Fact]
    public async Task InvalidUploadsLeaveNoManifestContentOrEventsAndTamperingIsDetected()
    {
        await Initialize();
        foreach (var bytes in InvalidPngs()) Assert.Equal("INVALID_ASSET", (await Handler().HandleAsync(Upload() with { Content = bytes }, owner)).Code);
        Assert.Equal("INVALID_ASSET", (await Handler().HandleAsync(Upload() with { ContentType = "image/jpeg" }, owner)).Code);
        Assert.Equal("ASSET_TOO_LARGE", (await Handler().HandleAsync(Upload() with { Content = new byte[DocumentAssetValidator.MaxAssetBytes + 1] }, owner)).Code);
        Assert.Empty((await Journal().ReadEventsAsync(doc, 0)).Events!); Assert.Empty((await Assets().ListAsync(doc, owner)).Response!.Assets);
        Assert.True((await Handler().HandleAsync(Upload(), owner)).Accepted);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(directory, $"{doc:N}.sqlite")};Pooling=False"))
        {
            connection.Open(); using var corrupt = connection.CreateCommand(); corrupt.CommandText = "UPDATE asset_content SET content=X'00'"; corrupt.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => Journal().ReadAsync(doc));
        Assert.NotNull(await Journal().ReadAsync(other));
    }

    [Fact]
    public async Task FontCatalogAndBytesRecoverUndoAndRedoTogether()
    {
        await Initialize();
        var bytes = Convert.FromBase64String("d09GMgABAAAAAAHIAA4AAAAABGgAAAFuAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP0hWQVIqBmA/U1RBVBwANC8kChg2MC4BNgIkAwYLBgAEIAWCfQcmG4QDIC4ObDrPQjtGVGhWnI3Qu774EM9TS/f+7iaUWoyFU/EIW4XE1vF04ZGa8Zxx8Xmu+a/E755HYYVVYPSqgIcbjWwNA2BUv2LS8h9Yzc/d820nHj2ggFJtJW0HlElL4zyBAsnDM8sw/STw3cZmHsFRiEN+31DAKgAgmBUsIlBArb0bjAYmoIsrgo5T83FQr/wAAIcgYlKwCqA83G9PAqCgYhUlWEU7BE0TdGO0LLBbRIpVMBn3OzCBG6ivEKCAhqBhAGiAtMxMTPs5/AGCgG0k2AZMP8a0yUeX8Njlm7fXNwTh9/My2y7on6y1h3+jARV+6mFQFRAKk740NzapPUgpYqQQk9kADTGDgGLCzIpqwTKaFRwNWVOEoRFK2pRYF60o5l2j2ndDc+5DQ/6fw6y/Xev+lN4vw/wtqzyOPNBiTfEaXmA9CUI7q1rvJHV3MZjlZquXo96dc3gyiWToZ8XUjLkxz4LNE0nekk4BAAAA");
        var metadata = new FontUploadMetadata(Guid.NewGuid(), "FigVamProbe", Guid.NewGuid(), "Variable", 100, 900, DocumentFontStyle.Normal);
        var command = new UploadDocumentAssetCommand(doc, Guid.NewGuid(), asset, "font/woff2", bytes, metadata);
        Assert.Equal("FORBIDDEN", (await Handler().HandleAsync(command, viewer)).Code);
        Assert.True((await Handler().HandleAsync(command, owner)).Accepted);
        var response = (await Assets().ListAsync(doc, viewer)).Response!;
        Assert.Equal(metadata.FamilyId, Assert.Single(response.Fonts).Id);
        Assert.Equal(metadata.FaceId, Assert.Single(Assert.Single(response.Fonts).Faces).Id);
        Assert.Equal(bytes, (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        Assert.Empty((await Assets().ListAsync(doc, viewer, revision: 0)).Response!.Fonts);
        Assert.Equal("FORBIDDEN", (await Assets().ReadAsync(doc, asset, new("other-owner"))).Code);
        var overlap = command with { CommandId = Guid.NewGuid(), AssetId = Guid.NewGuid(), Font = metadata with { FaceId = Guid.NewGuid() } };
        Assert.False((await Handler().HandleAsync(overlap, owner)).Accepted);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Empty((await Assets().ListAsync(doc, viewer)).Response!.Fonts);
        Assert.Empty((await Assets().ListAsync(doc, viewer)).Response!.Assets);
        Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(metadata.FamilyId, Assert.Single((await Assets().ListAsync(doc, viewer)).Response!.Fonts).Id);
        Assert.Equal(bytes, (await Assets().ReadAsync(doc, asset, viewer)).Content!.Content);
        Assert.Null(SafeFontAsset.Inspect(Guid.NewGuid(), "font/woff2", bytes[..^1]));
    }

    public static IEnumerable<byte[]> InvalidPngs()
    {
        yield return Encoding.UTF8.GetBytes("<svg><script>alert(1)</script><image href='https://example.com/x'/></svg>");
        yield return Png()[..^1]; yield return [.. Png(), .. Encoding.UTF8.GetBytes("<script>evil</script>")];
        var crc = Png(); crc[29] ^= 1; yield return crc;
        yield return Png(filter: 5); yield return Png(width: 4097); yield return Png(width: 4096, height: 4096);
        yield return Png(raw: [0, 1]); yield return Png(raw: [0, 255,0,0,0,255,0, 1]);
        yield return Png(extra: Chunk("acTL", new byte[8]));
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true)) zlib.Write(new byte[] { 0,255,0,0,0,255,0 });
            var bytes = compressed.ToArray();
            yield return Png(compressed: [.. bytes, 0,1,2,3, .. bytes[^4..]]);
        }
        var badZlib = new byte[] { 0x78, 0x9c, 0, 1, 2, 3, 4, 5 }; yield return Png(compressed: badZlib);
    }
    public static byte[] Png(int width = 2, int height = 1, byte filter = 0, byte[]? raw = null, byte[]? extra = null, byte[]? compressed = null)
    {
        var header = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(header, width); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height); header[8] = 8; header[9] = 2;
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.SmallestSize, true)) zlib.Write(raw ?? [filter, 255, 0, 0, 0, 255, 0]);
        return [137,80,78,71,13,10,26,10, .. Chunk("IHDR", header), .. extra ?? [], .. Chunk("IDAT", compressed ?? data.ToArray()), .. Chunk("IEND", [])];
    }
    private static byte[] Chunk(string type, byte[] data)
    {
        var result = new byte[data.Length + 12]; BinaryPrimitives.WriteInt32BigEndian(result, data.Length); Encoding.ASCII.GetBytes(type).CopyTo(result, 4); data.CopyTo(result, 8);
        uint crc = 0xffffffff;
        foreach (var b in result.AsSpan(4, data.Length + 4)) { crc ^= b; for (var i=0;i<8;i++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u); }
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(data.Length + 8), ~crc); return result;
    }
    private sealed class Profile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool IsKnownKind(string kind) => kind == "image";
        public bool CanContainChildren(string kind) => false;
        public NodePropertyDefinition? GetProperty(string kind, string property) => property == "source" ? new(NodePropertyType.Asset) : null;
        public bool SupportsPreviewEvent(string kind, PreviewEvent e) => false;
        public bool SupportsPreviewAction(PreviewAction action) => false;
        public bool SupportsDemoValue(string kind) => false;
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
