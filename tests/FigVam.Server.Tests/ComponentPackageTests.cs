using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Tests;

public sealed class ComponentPackageTests
{
    private sealed class Profile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool SupportsPreviewEvent(string kind, FigVam.Domain.Preview.PreviewEvent @event) => false;
        public bool SupportsPreviewAction(FigVam.Domain.Preview.PreviewAction action) => false;
        public bool SupportsDemoValue(string kind) => false;
        public bool IsKnownKind(string kind) => kind == "test";
        public bool CanContainChildren(string kind) => kind == "test";
        public NodePropertyDefinition? GetProperty(string kind, string property) => null;
    }

    private static ComponentDefinition Component(string name, Guid root) => new(Guid.NewGuid(), name, "", root, [], [], []);
    private static DocumentStructure Sample(out ComponentDefinition first, out ComponentDefinition second, out Guid unrelated)
    {
        var root = Guid.NewGuid(); var child = Guid.NewGuid(); var other = Guid.NewGuid(); unrelated = Guid.NewGuid();
        var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        first = Component("Card", root);
        second = Component("Badge", other);
        return new(Guid.NewGuid(), [new(page, [screen])], [new(screen, [root, other, unrelated], new(800, 600))],
            [new(root, "test", [child]), new(child, "test", []), new(other, "test", []), new(unrelated, "test", [])])
        {
            ComponentDefinitions = [first, second]
        };
    }

    [Fact]
    public void ClosureIsMinimalAndSelectingTwoRootsIncludesBoth()
    {
        var source = Sample(out var first, out var second, out var unrelated);
        var profile = new Profile();
        var one = ComponentPackageDependencies.Project(source, [first.Id], profile);
        Assert.Empty(one.Diagnostics);
        Assert.NotNull(one.Document);
        Assert.Equal(2, one.Document.Nodes.Count);
        Assert.Equal(first.Id, Assert.Single(one.Document.ComponentDefinitions).Id);
        Assert.DoesNotContain(one.Document.Nodes, node => node.Id == unrelated);
        var both = ComponentPackageDependencies.Project(source, [first.Id, second.Id, first.Id], profile);
        Assert.Empty(both.Diagnostics);
        Assert.NotNull(both.Document);
        Assert.Equal(2, both.Document.ComponentDefinitions.Count);
        Assert.Equal(3, both.Document.Nodes.Count);
        Assert.Null(ComponentPackageDependencies.Project(source, [Guid.NewGuid()], profile).Document);
    }

    [Fact]
    public void ImportPlanCopiesIdentityAndRenamesCollidingComponentsWithoutChangingTarget()
    {
        var source = Sample(out var first, out var second, out _);
        var target = Sample(out var targetFirst, out var targetSecond, out _);
        targetFirst = targetFirst with { Id = first.Id };
        target = target with { ComponentDefinitions = [targetFirst, targetSecond] };
        var profile = new Profile();
        var projected = ComponentPackageDependencies.Project(source, [first.Id, second.Id], profile);
        Assert.NotNull(projected.Document);
        var read = new DocumentReadResult(new(1, 0, null, projected.Document), [])
        { Package = new(1, "Coffee", [first.Id, second.Id]) };
        var plan = ComponentPackageImportPlanner.Plan(target, read, [first.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(plan.Diagnostics);
        Assert.NotNull(plan.Document);
        Assert.Equal(2, target.ComponentDefinitions.Count);
        Assert.Equal(3, plan.Document.ComponentDefinitions.Count);
        var imported = plan.Document.ComponentDefinitions.Single(d => d.Id == plan.IdentityMap[first.Id]);
        Assert.Equal("Card (Imported)", imported.Name);
        Assert.NotEqual(first.Id, imported.Id);
        Assert.Equal(plan.IdentityMap[first.RootNodeId], imported.RootNodeId);
        Assert.Contains(plan.Document.ComponentDefinitions, d => d == targetFirst);
        Assert.DoesNotContain(second.Id, plan.IdentityMap.Keys);
        Assert.Empty(DocumentStructureValidator.Validate(plan.Document, profile));
    }

    [Fact]
    public void ExternalFontReferencesAreIncludedInComponentPackagesWithoutBytesAndRemapIdentity()
    {
        const string url = "https://fonts.gstatic.com/s/oswald/v57/TK3_WkUHHAIjg75cFRf3bXL8LICs1_FvsUZiZQ.woff2";
        var profile = new VisualNodeProfile();
        var root = Guid.NewGuid(); var text = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var component = Component("External heading", root);
        var face = new DocumentFontFace(Guid.NewGuid(), null, "Regular", 400, 400, DocumentFontStyle.Normal, url);
        var family = new DocumentFontFamily(Guid.NewGuid(), "Oswald", [face]);
        var doc = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [root], new(640, 480))],
            [new(root, "Frame", [text]), new(text, "Text", []) { Properties = new Dictionary<string, NodePropertyValue> { ["text"] = new NodeStringValue("Headline"), ["fontFamily"] = new NodeStringValue("Oswald") }.ToImmutableSortedDictionary(StringComparer.Ordinal) }])
        { Fonts = [family], ComponentDefinitions = [component] };
        var projected = ComponentPackageDependencies.Project(doc, [component.Id], profile);
        Assert.Empty(projected.Diagnostics);
        Assert.Empty(projected.Document!.Assets);
        Assert.Equal(url, Assert.Single(Assert.Single(projected.Document.Fonts).Faces).ExternalUrl);
        var read = new DocumentReadResult(new(1, 0, null, projected.Document), [])
        { Package = new(1, "Heading", [component.Id]) };
        var plan = ComponentPackageImportPlanner.Plan(new DocumentStructure(Guid.NewGuid(), [], [], []), read,
            [component.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(plan.Diagnostics);
        Assert.Empty(plan.Document!.Assets);
        var imported = Assert.Single(plan.Document.Fonts);
        var importedFace = Assert.Single(imported.Faces);
        Assert.NotEqual(family.Id, imported.Id);
        Assert.NotEqual(face.Id, importedFace.Id);
        Assert.Equal(url, importedFace.ExternalUrl);
        Assert.Null(importedFace.AssetId);
    }

    [Fact]
    public async Task ContainerRoundTripAndJournalImportAreDeterministicAtomicAndUndoable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-packages-" + Guid.NewGuid());
        try
        {
            var source = Sample(out var first, out _, out _);
            var target = Guid.NewGuid();
            var actor = new DocumentActor("owner");
            var profile = new Profile();
            var journal = new SqliteDocumentJournal(directory, profile);
            Assert.Equal("ACCEPTED", (await journal.CreateImportedAsync(source, [], actor)).Code);
            Assert.True((await journal.CreateAsync(new(target), actor)).Accepted);
            var metadata = new ComponentPackageMetadata(1, "Coffee", [first.Id]);
            var exporter = new ComponentPackageExporter(journal, journal, journal, profile);
            var result = await exporter.ExportAsync(source.Id, 0, metadata, actor, false);
            Assert.Equal("OK", result.Analysis.Code);
            Assert.NotNull(result.Content);
            Assert.Equal(result.Content, (await exporter.ExportAsync(source.Id, 0, metadata, actor, false)).Content);
            Assert.Equal("FORBIDDEN", (await exporter.ExportAsync(source.Id, 0, metadata, new("outsider"), false)).Analysis.Code);
            var reader = new DocumentFileReader(profile);
            var read = await reader.ReadComponentPackageAsync(new MemoryStream(result.Content));
            Assert.Empty(read.Diagnostics);
            Assert.NotNull(read.Package);
            Assert.Equal(first.Id, Assert.Single(read.Package.RootComponentIds));
            Assert.Null((await reader.ReadContainerAsync(new MemoryStream(result.Content))).Document);
            var importer = new ComponentPackageImporter(journal, reader, journal, journal, profile);
            var analyze = await importer.AnalyzeAsync(target, new MemoryStream(result.Content), null, null, actor);
            Assert.Equal("OK", analyze.Code);
            Assert.Equal(0, (await journal.ReadAsync(target))!.Revision);
            var commandId = Guid.NewGuid();
            var import = await importer.ImportAsync(target, commandId, 0, new MemoryStream(result.Content), null, null, actor);
            Assert.True(import.Accepted, import.Explanation);
            Assert.Equal(1, import.Revision);
            Assert.NotNull(import.IdentityMap);
            Assert.Equal(Assert.Single(import.AffectedIds!), import.IdentityMap[first.Id]);
            Assert.NotEqual(first.Id, import.IdentityMap[first.Id]);
            var retry = await importer.ImportAsync(target, commandId, 0, new MemoryStream(result.Content), null, null, actor);
            Assert.Equal(JsonSerializer.Serialize(import), JsonSerializer.Serialize(retry));
            var beforeRejection = await journal.ReadAsync(target);
            // Exercise the same package reader on hostile ZIP structure and
            // checksum corruption rather than only on non-ZIP bytes.
            byte[] Mutate(Action<ZipArchive> mutate)
            {
                using var buffer = new MemoryStream();
                buffer.Write(result.Content);
                buffer.Position = 0;
                using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, true)) mutate(zip);
                return buffer.ToArray();
            }
            foreach (var malformed in new[]
            {
                Mutate(zip => zip.CreateEntry("../escape.json")),
                Mutate(zip => zip.CreateEntry("document.json")),
                Mutate(zip => { using var stream = zip.GetEntry("document.json")!.Open(); stream.WriteByte(0); })
            })
            {
                var invalid = await reader.ReadComponentPackageAsync(new MemoryStream(malformed));
                Assert.Null(invalid.Document);
                Assert.NotEmpty(invalid.Diagnostics);
                Assert.Equal("INVALID_PACKAGE", (await importer.ImportAsync(target, Guid.NewGuid(), 1,
                    new MemoryStream(malformed), null, null, actor)).Code);
            }
            Assert.Equal("FORBIDDEN", (await importer.ImportAsync(target, Guid.NewGuid(), 1, new MemoryStream(result.Content), null, null, new("outsider"))).Code);
            Assert.Equal("INVALID_PACKAGE", (await importer.ImportAsync(target, Guid.NewGuid(), 1, new MemoryStream([1, 2, 3]), null, null, actor)).Code);
            Assert.Equal(JsonSerializer.Serialize(beforeRejection), JsonSerializer.Serialize(await journal.ReadAsync(target)));
            var conflict = await importer.ImportAsync(target, Guid.NewGuid(), 0, new MemoryStream(result.Content), null, null, actor);
            Assert.Equal("REVISION_CONFLICT", conflict.Code);
            var reopened = new SqliteDocumentJournal(directory, profile);
            Assert.Single((await reopened.ReadAsync(target))!.Document.ComponentDefinitions);
            var handler = new DocumentCommandHandler(reopened, reopened, profile);
            Assert.True((await handler.HandleAsync(new UndoDocumentCommand(target, Guid.NewGuid()), actor)).Accepted);
            Assert.Empty((await reopened.ReadAsync(target))!.Document.ComponentDefinitions);
            Assert.True((await handler.HandleAsync(new RedoDocumentCommand(target, Guid.NewGuid()), actor)).Accepted);
            Assert.Single((await reopened.ReadAsync(target))!.Document.ComponentDefinitions);
            Assert.Equal(0, (await journal.ReadAsync(source.Id))!.Revision);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task SharedClosureRemapsCompositeResourcesAndStoresAssetBytesAtomically()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-package-resources-" + Guid.NewGuid());
        try
        {
            var profile = new VisualNodeProfile();
            var actor = new DocumentActor("owner");
            var journal = new SqliteDocumentJournal(directory, profile);
            var assetId = Guid.NewGuid();
            var assetBytes = Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><rect width="32" height="32" fill="#795548"/></svg>""");
            var asset = DocumentAssetContentFormat.Inspect(assetId, "image/svg+xml", assetBytes);
            Assert.NotNull(asset);
            var ink = Guid.NewGuid(); var inkAlias = Guid.NewGuid(); var size = Guid.NewGuid(); var type = Guid.NewGuid();
            IReadOnlyDictionary<TokenTheme, TokenExpression> Both(TokenValue light, TokenValue dark) =>
                new Dictionary<TokenTheme, TokenExpression> { [TokenTheme.Light] = new LiteralTokenValue(light), [TokenTheme.Dark] = new LiteralTokenValue(dark) };
            IReadOnlyDictionary<TokenTheme, TokenExpression> Alias(Guid id) =>
                Enum.GetValues<TokenTheme>().ToDictionary(t => t, _ => (TokenExpression)new TokenAlias(id));
            TypographyFieldsValue Typography() => new(new LiteralTokenValue(new FontFamilyValue("Arial")),
                new TokenAlias(size), new LiteralTokenValue(new FontWeightValue(700)), new LiteralTokenValue(new NumberValue(1.2)));
            DesignToken[] tokens = [
                new(ink, "Coffee ink", TokenType.Color, Both(new ColorValue(43, 26, 15), new ColorValue(245, 230, 211))),
                new(inkAlias, "Coffee alias", TokenType.Color, Alias(ink)),
                new(size, "Coffee type size", TokenType.Dimension, Both(new DimensionValue(16), new DimensionValue(20)), TokenCategory.FontSize),
                new(type, "Coffee type", TokenType.Typography, Both(Typography(), Typography())),
                new(Guid.NewGuid(), "Unrelated token", TokenType.Color, Both(new ColorValue(0,0,0), new ColorValue(0,0,0)))];
            var styleBase = Guid.NewGuid(); var styleChild = Guid.NewGuid();
            DesignStyle[] styles = [
                new(styleBase, "Coffee base", DesignStyleType.TextStyle, new Dictionary<string, NodePropertyValue> { ["textColor"] = new NodeTokenValue(inkAlias), ["typography"] = new NodeTokenValue(type) }),
                new(styleChild, "Coffee heading", DesignStyleType.TextStyle, new Dictionary<string, NodePropertyValue>(), styleBase)];
            var sharedRoot = Guid.NewGuid(); var title = Guid.NewGuid(); var image = Guid.NewGuid();
            var firstRoot = Guid.NewGuid(); var secondRoot = Guid.NewGuid(); var firstAnchor = Guid.NewGuid(); var secondAnchor = Guid.NewGuid();
            var screen = Guid.NewGuid(); var unrelated = Guid.NewGuid();
            var shared = Component("Shared tile", sharedRoot); var first = Component("ProductCard", firstRoot); var second = Component("ProductRow", secondRoot);
            NodeStructure Node(Guid id, string kind, Guid[] children, params (string Name, NodePropertyValue Value)[] props) =>
                new(id, kind, children) { Properties = props.ToImmutableSortedDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal) };
            ComponentInstance Instance(Guid id) => new(id, shared.Id, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
            var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [sharedRoot,firstRoot,secondRoot,unrelated], new(800,600))],
                [Node(sharedRoot,"Frame",[title,image]), Node(title,"Text",[],("text",new NodeStringValue("Coffee")),("textStyle",new NodeStyleValue(styleChild))),
                 Node(image,"Image",[],("asset",new NodeAssetValue(assetId))), Node(firstRoot,"Frame",[firstAnchor]), Node(secondRoot,"Frame",[secondAnchor]),
                 Node(firstAnchor,"Frame",[]), Node(secondAnchor,"Frame",[]), Node(unrelated,"Frame",[])])
            { Tokens = tokens, Styles = styles, Assets = [asset], ComponentDefinitions = [shared,first,second],
              ComponentInstances = [Instance(firstAnchor),Instance(secondAnchor)] };
            Assert.Empty(DocumentStructureValidator.Validate(doc, profile));
            Assert.Equal("ACCEPTED", (await journal.CreateImportedAsync(doc, [new(asset,assetBytes)], actor)).Code);
            var target = Guid.NewGuid();
            Assert.True((await journal.CreateAsync(new(target), actor)).Accepted);
            var exporter = new ComponentPackageExporter(journal,journal,journal,profile);
            var result = await exporter.ExportAsync(doc.Id,0,new(1,"Coffee",[first.Id,second.Id]),actor,false);
            Assert.Equal("OK",result.Analysis.Code);
            Assert.NotNull(result.Content);
            Assert.Equal(3,result.Analysis.Entries.Count(e => e.Category == "component"));
            Assert.Equal(4,result.Analysis.Entries.Count(e => e.Category == "token"));
            Assert.Equal(2,result.Analysis.Entries.Count(e => e.Category == "style"));
            Assert.Single(result.Analysis.Entries, e => e.Category == "asset");
            Assert.DoesNotContain(result.Analysis.Entries,e => e.Id == unrelated);
            var reader = new DocumentFileReader(profile);
            var read = await reader.ReadComponentPackageAsync(new MemoryStream(result.Content));
            Assert.Empty(read.Diagnostics);
            var importer = new ComponentPackageImporter(journal,reader,journal,journal,profile);
            var imported = await importer.ImportAsync(target,Guid.NewGuid(),0,new MemoryStream(result.Content),null,null,actor);
            Assert.True(imported.Accepted,imported.Explanation);
            var state = (await journal.ReadAsync(target))!;
            Assert.Equal(1,state.Revision);
            Assert.Empty(DocumentStructureValidator.Validate(state.Document,profile));
            var targetAsset = Assert.Single(state.Document.Assets);
            Assert.NotEqual(assetId,targetAsset.Id);
            Assert.Equal(assetBytes,await journal.ReadAssetContentAsync(target,targetAsset,default));
            var targetShared = state.Document.ComponentDefinitions.Single(d => d.Name == shared.Name);
            Assert.All(state.Document.ComponentInstances,i => Assert.Equal(targetShared.Id,i.DefinitionId));
            var targetTitle = state.Document.Nodes.Single(n => n.Kind == "Text");
            var resolver = new DesignStyleResolver(state.Document,profile);
            Assert.Equal(new NodeNumberValue(16),resolver.EffectiveNode(targetTitle,TokenTheme.Light)["fontSize"]);
            Assert.Equal(new NodeNumberValue(20),resolver.EffectiveNode(targetTitle,TokenTheme.Dark)["fontSize"]);
            var analysis = await importer.AnalyzeAsync(target,new MemoryStream(result.Content),[first.Id],null,actor);
            Assert.Equal("OK",analysis.Code);
            Assert.Contains(analysis.AssetReuseCandidates,c => c.SourceId == assetId && c.TargetId == targetAsset.Id);
            var reuse = new Dictionary<Guid,Guid>{{assetId,targetAsset.Id}};
            var again = await importer.ImportAsync(target,Guid.NewGuid(),1,new MemoryStream(result.Content),[first.Id],reuse,actor);
            Assert.True(again.Accepted,again.Explanation);
            Assert.Single((await journal.ReadAsync(target))!.Document.Assets);
            var reexport = await exporter.ExportAsync(target,2,new(1,"Coffee",[again.AffectedIds!.Single()]),actor,false);
            Assert.Equal("OK",reexport.Analysis.Code);
            Assert.Empty((await reader.ReadComponentPackageAsync(new MemoryStream(reexport.Content!))).Diagnostics);
            // Full-document export/import and named historical snapshots must
            // remain independent of the original package and source document.
            var handler = new DocumentCommandHandler(journal, journal, profile);
            var saved = await handler.HandleAsync(new SaveDocumentCommand(target, Guid.NewGuid(), "Imported catalog"), actor);
            Assert.True(saved.Accepted, saved.Explanation);
            Assert.NotNull(saved.VersionId);
            var full = new DocumentContainerExporter(new DocumentJsonExporter(journal, journal, journal, profile), journal);
            var exportedVersion = await full.ExportAsync(target, null, saved.VersionId, actor);
            Assert.Equal("OK", exportedVersion.Code);
            Assert.NotNull(exportedVersion.Content);
            var roundTrip = await reader.ReadContainerAsync(new MemoryStream(exportedVersion.Content));
            Assert.Empty(roundTrip.Diagnostics);
            Assert.NotNull(roundTrip.Document);
            Assert.Equal((await journal.ReadAsync(target))!.Document.ComponentDefinitions.Count, roundTrip.Document.Document.ComponentDefinitions.Count);
            var restoredJournal = new SqliteDocumentJournal(Path.Combine(directory, "restored"), profile);
            Assert.Equal("ACCEPTED", (await new DocumentFileImporter(reader, restoredJournal).ImportAsync(
                new(DocumentFileFormat.FigVam, new MemoryStream(exportedVersion.Content)), actor)).Code);
            var restored = (await restoredJournal.ReadAsync(target))!.Document;
            Assert.Empty(DocumentStructureValidator.Validate(restored, profile));
            Assert.Equal(assetBytes, await restoredJournal.ReadAssetContentAsync(target, Assert.Single(restored.Assets), default));
            var historical = await journal.ReadAsync(target, 1);
            Assert.Equal(3, historical.State!.Document.ComponentDefinitions.Count);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory,true); }
    }

    [Fact]
    public void FixtureResourcePathsPreserveBusinessIdsAndRemapAllRepeaterRows()
    {
        var profile = new VisualNodeProfile();
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var unrelated = Guid.NewGuid();
        var dataset = Guid.NewGuid(); var screen = Guid.NewGuid();
        var assets = new[] { a, b, unrelated }.Select((id, i) =>
        {
            var bytes = Encoding.UTF8.GetBytes($"""<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><rect width="32" height="32" fill="#{i + 1}00000"/></svg>""");
            return new DocumentAssetContent(DocumentAssetContentFormat.Inspect(id, "image/svg+xml", bytes)!, bytes);
        }).ToArray();
        DataBinding Path(string name, DataExpectedType type) => new([new DataProperty(name)], ExpectedType: type);
        var image = new NodeStructure(Guid.NewGuid(), "Image", [])
        {
            Properties = ImmutableSortedDictionary.Create<string, NodePropertyValue>(StringComparer.Ordinal).Add("asset", new NodeAssetValue(a)),
            DataBindings = ImmutableSortedDictionary.Create<string, NodeDataBinding>(StringComparer.Ordinal)
                .Add("asset", new(dataset, Path("hero", DataExpectedType.Object)))
        };
        var row = new NodeStructure(Guid.NewGuid(), "Image", []) { Properties = image.Properties };
        var empty = new NodeStructure(Guid.NewGuid(), "Text", []);
        var repeater = new NodeStructure(Guid.NewGuid(), "Frame", [row.Id, empty.Id])
        {
            Repeater = new(dataset, Path("rows", DataExpectedType.Array), row.Id, empty.Id,
                [new(row.Id, "asset", Path("photo", DataExpectedType.Object))]) { ItemKey = "id", View = new CollectionView { PageSize = 1 } }
        };
        var root = new NodeStructure(Guid.NewGuid(), "Frame", [image.Id, repeater.Id]);
        var component = Component("Catalog", root.Id);
        var fixture = JsonSerializer.Serialize(new
        {
            hero = new { assetId = a }, business = new { assetId = a, tokenId = unrelated },
            other = new { assetId = unrelated },
            rows = new[] { new { id = 1, photo = new { assetId = a } }, new { id = 2, photo = new { assetId = b } } }
        });
        var source = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [root.Id], new(800,600))],
            [root, image, repeater, row, empty])
        { ComponentDefinitions = [component], Datasets = [new(dataset, "Catalog", fixture)], Assets = assets.Select(x => x.Asset).ToArray() };
        Assert.Empty(DocumentStructureValidator.Validate(source, profile));
        var projected = ComponentPackageDependencies.Project(source, [component.Id], profile);
        Assert.Empty(projected.Diagnostics);
        Assert.NotNull(projected.Document);
        Assert.Equal(2, projected.Document.Assets.Count);
        Assert.DoesNotContain(projected.Document.Assets, x => x.Id == unrelated);
        var read = new DocumentReadResult(new(1, 0, null, projected.Document), [])
        { Package = new(1, "Catalog", [component.Id]), Assets = assets.Where(x => x.Asset.Id != unrelated).ToArray() };
        var target = new DocumentStructure(Guid.NewGuid(), [], [], []);
        var plan = ComponentPackageImportPlanner.Plan(target, read, [component.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(plan.Diagnostics);
        Assert.NotNull(plan.Document);
        using var mapped = JsonDocument.Parse(Assert.Single(plan.Document.Datasets).FixtureJson);
        Assert.Equal(plan.IdentityMap[a], mapped.RootElement.GetProperty("hero").GetProperty("assetId").GetGuid());
        Assert.Equal(a, mapped.RootElement.GetProperty("business").GetProperty("assetId").GetGuid());
        Assert.Equal(unrelated, mapped.RootElement.GetProperty("other").GetProperty("assetId").GetGuid());
        Assert.Equal(plan.IdentityMap[b], mapped.RootElement.GetProperty("rows")[1].GetProperty("photo").GetProperty("assetId").GetGuid());
        var mappedImage = plan.Document.Nodes.Single(n => n.Id == plan.IdentityMap[image.Id]);
        Assert.Equal(new NodeAssetValue(plan.IdentityMap[a]), NodeDataBindingEvaluator.Evaluate(plan.Document, mappedImage,
            "asset", mappedImage.DataBindings["asset"], profile).Value);
        var mappedRepeater = plan.Document.Nodes.Single(n => n.Id == plan.IdentityMap[repeater.Id]);
        var result = NodeRepeaterEvaluator.Evaluate(plan.Document, mappedRepeater,
            mappedRepeater.Repeater! with { View = new CollectionView { PageSize = 1, PageIndex = 1 } }, profile);
        Assert.Null(result.Diagnostic);
        Assert.Equal(new NodeAssetValue(plan.IdentityMap[b]), Assert.Single(Assert.Single(result.Items!)).Value);

        // A nested parent-item repeater must use the parent record's path, not
        // interpret its relative paths against the dataset root.
        var innerEmpty = new NodeStructure(Guid.NewGuid(), "Text", []);
        var inner = new NodeStructure(Guid.NewGuid(), "Frame", [row.Id, innerEmpty.Id])
        { Repeater = repeater.Repeater! with { Items = Path("photos", DataExpectedType.Array), EmptyViewNodeId = innerEmpty.Id, UseParentItem = true } };
        var outer = repeater with { ChildIds = [inner.Id, empty.Id], Repeater = repeater.Repeater! with { TemplateNodeId = inner.Id, Bindings = [] } };
        var nestedFixture = JsonSerializer.Serialize(new
        {
            hero = new { assetId = a }, business = new { assetId = b },
            rows = new[] { new { id = 1, photos = new[] { new { id = 1, photo = new { assetId = b } } } } }
        });
        var nested = source with { Nodes = [root, image, outer, inner, row, innerEmpty, empty],
            Datasets = [new(dataset, "Catalog", nestedFixture)] };
        Assert.Empty(DocumentStructureValidator.Validate(nested, profile));
        var nestedProjection = ComponentPackageDependencies.Project(nested, [component.Id], profile);
        Assert.Empty(nestedProjection.Diagnostics);
        Assert.NotNull(nestedProjection.Document);
        var nestedPlan = ComponentPackageImportPlanner.Plan(target,
            read with { Document = new(1, 0, null, nestedProjection.Document) }, [component.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(nestedPlan.Diagnostics);
        Assert.NotNull(nestedPlan.Document);
        using var mappedNested = JsonDocument.Parse(Assert.Single(nestedPlan.Document.Datasets).FixtureJson);
        Assert.Equal(nestedPlan.IdentityMap[b], mappedNested.RootElement.GetProperty("rows")[0].GetProperty("photos")[0].GetProperty("photo").GetProperty("assetId").GetGuid());
        Assert.Equal(b, mappedNested.RootElement.GetProperty("business").GetProperty("assetId").GetGuid());
    }

    [Fact]
    public void PackageRemapsAssetParameterBindingsAndOnlyReferencedFixturePaths()
    {
        var profile = new VisualNodeProfile();
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var dataset = Guid.NewGuid(); var screen = Guid.NewGuid();
        var assets = new[] { a, b }.Select((id, i) =>
        {
            var bytes = Encoding.UTF8.GetBytes($"""<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><rect width="32" height="32" fill="#{i + 1}00000"/></svg>""");
            return new DocumentAssetContent(DocumentAssetContentFormat.Inspect(id, "image/svg+xml", bytes)!, bytes);
        }).ToArray();
        DataBinding Path(string name, DataExpectedType type) => new([new DataProperty(name)], ExpectedType: type);
        var props = ImmutableSortedDictionary.Create<string, NodePropertyValue>(StringComparer.Ordinal).Add("asset", new NodeAssetValue(a));
        var image = new NodeStructure(Guid.NewGuid(), "Image", []) { Properties = props };
        var parameter = new ComponentParameter(Guid.NewGuid(), "Photo", ComponentParameterType.Asset, new ComponentAsset(a));
        var card = Component("Card", image.Id) with
        { Parameters = [parameter], Bindings = [new(parameter.Id, image.Id, "asset")] };
        var anchor = new NodeStructure(Guid.NewGuid(), "Image", []) { Properties = props,
            PrototypeBindings = ImmutableSortedDictionary.Create<string, BehaviorExpression>(StringComparer.Ordinal)
                .Add(ComponentParameterDataBindings.Key(parameter.Id), new BehaviorItemReference(Path("photo", DataExpectedType.Object))) };
        var empty = new NodeStructure(Guid.NewGuid(), "Text", []);
        var repeater = new NodeStructure(Guid.NewGuid(), "Frame", [anchor.Id, empty.Id])
        { Repeater = new(dataset, Path("rows", DataExpectedType.Array), anchor.Id, empty.Id, []) { ItemKey = "id" } };
        var catalog = Component("Catalog", repeater.Id);
        var source = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [repeater.Id, image.Id], new(800,600))],
            [repeater, anchor, empty, image])
        { ComponentDefinitions = [catalog, card], ComponentInstances = [new(anchor.Id, card.Id, null,
            new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>())],
            Datasets = [new(dataset, "Catalog", JsonSerializer.Serialize(new { rows = new[] { new { id = 1, photo = new { assetId = b }, business = new { assetId = b } } } }))],
            Assets = assets.Select(x => x.Asset).ToArray() };
        Assert.Empty(DocumentStructureValidator.Validate(source, profile));
        var projection = ComponentPackageDependencies.Project(source, [catalog.Id], profile);
        Assert.Empty(projection.Diagnostics);
        Assert.NotNull(projection.Document);
        Assert.Equal(2, projection.Document.Assets.Count);
        var read = new DocumentReadResult(new(1, 0, null, projection.Document), [])
        { Package = new(1, "Catalog", [catalog.Id]), Assets = assets };
        var target = new DocumentStructure(Guid.NewGuid(), [], [], []);
        var plan = ComponentPackageImportPlanner.Plan(target, read, [catalog.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(plan.Diagnostics);
        Assert.NotNull(plan.Document);
        var mappedAnchor = plan.Document.Nodes.Single(n => n.Id == plan.IdentityMap[anchor.Id]);
        Assert.Contains(ComponentParameterDataBindings.Key(plan.IdentityMap[parameter.Id]), mappedAnchor.PrototypeBindings.Keys);
        using var mapped = JsonDocument.Parse(Assert.Single(plan.Document.Datasets).FixtureJson);
        Assert.Equal(plan.IdentityMap[b], mapped.RootElement.GetProperty("rows")[0].GetProperty("photo").GetProperty("assetId").GetGuid());
        Assert.Equal(b, mapped.RootElement.GetProperty("rows")[0].GetProperty("business").GetProperty("assetId").GetGuid());
    }

    [Fact]
    public void PublicInteractionPointIsExportedWithoutConsumerReactionAndRemappedOnImport()
    {
        var profile = new VisualNodeProfile();
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var point = Guid.NewGuid();
        var button = new NodeStructure(Guid.NewGuid(), "Button", []);
        var root = new NodeStructure(Guid.NewGuid(), "Frame", [button.Id]);
        var component = Component("Reusable action", root.Id) with
        { InteractionPoints = [new(point, "Open", button.Id, PreviewEvent.Click)] };
        var anchor = new NodeStructure(Guid.NewGuid(), "Frame", []);
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [root.Id, anchor.Id], new(800,600))], [root, button, anchor])
        {
            ComponentDefinitions = [component],
            ComponentInstances = [new(anchor.Id, component.Id, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>())],
            Scenarios = [new PreviewScenario(Guid.NewGuid(), screen, anchor.Id, PreviewEvent.Click, [new ResetPreview()]) { InteractionPointId = point }]
        };
        Assert.Empty(DocumentStructureValidator.Validate(source, profile));
        var projected = ComponentPackageDependencies.Project(source, [component.Id], profile);
        Assert.Empty(projected.Diagnostics);
        Assert.Empty(projected.Document!.Scenarios);
        var read = new DocumentReadResult(new(1, 0, null, projected.Document), [])
        { Package = new(1, "Reusable action", [component.Id]) };
        var plan = ComponentPackageImportPlanner.Plan(new DocumentStructure(Guid.NewGuid(), [], [], []), read,
            [component.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(plan.Diagnostics);
        var imported = Assert.Single(plan.Document!.ComponentDefinitions);
        var mapped = Assert.Single(imported.InteractionPoints!);
        Assert.Equal(plan.IdentityMap[point], mapped.Id);
        Assert.Equal(plan.IdentityMap[button.Id], mapped.NodeId);
        Assert.Equal("Open", mapped.Name);
        Assert.Empty(plan.Document.Scenarios);
    }

    [Fact]
    public void LocalBehaviorAndBindingsKeepSemanticsAndExternalNavigationIsDiagnosed()
    {
        var profile = new VisualNodeProfile();
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var outside = Guid.NewGuid();
        var dataset = Guid.NewGuid();
        var variable = new PrototypeVariable(Guid.NewGuid(), "Caption", PrototypeValueType.String, PrototypeValue.From("Initial"));
        var unused = new PrototypeVariable(Guid.NewGuid(), "Unrelated", PrototypeValueType.String, PrototypeValue.From("Other"));
        var path = new DataBinding([new DataProperty("title")], ExpectedType: DataExpectedType.String);
        var button = new NodeStructure(Guid.NewGuid(), "Button", []);
        var title = new NodeStructure(Guid.NewGuid(), "Text", [])
        { DataBindings = ImmutableSortedDictionary.Create<string, NodeDataBinding>(StringComparer.Ordinal).Add("text", new(dataset, path)) };
        var status = new NodeStructure(Guid.NewGuid(), "Text", [])
        { PrototypeBindings = ImmutableSortedDictionary.Create<string, BehaviorExpression>(StringComparer.Ordinal).Add("text", new BehaviorVariableReference(variable.Id)) };
        var root = new NodeStructure(Guid.NewGuid(), "Frame", [button.Id, title.Id, status.Id]);
        var component = Component("Interactive", root.Id);
        var scenario = new PreviewScenario(Guid.NewGuid(), screen, button.Id, PreviewEvent.Click,
            [new SetVariable(variable.Id, new BehaviorDatasetReference(dataset, path))]);
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen, outside])],
            [new(screen, [root.Id], new(800,600)), new(outside, [], new(800,600))], [root, button, title, status])
        {
            ComponentDefinitions = [component], PrototypeVariables = [variable, unused],
            Datasets = [new(dataset, "Fixture", """{"title":"Imported title"}""")], Scenarios = [scenario]
        };
        Assert.Empty(DocumentStructureValidator.Validate(source, profile));
        var projected = ComponentPackageDependencies.Project(source, [component.Id], profile);
        Assert.Empty(projected.Diagnostics);
        Assert.NotNull(projected.Document);
        Assert.Single(projected.Document.Screens);
        Assert.Single(projected.Document.PrototypeVariables);
        var read = new DocumentReadResult(new(1, 0, null, projected.Document), [])
        { Package = new(1, "Interactive", [component.Id]) };
        var plan = ComponentPackageImportPlanner.Plan(new DocumentStructure(Guid.NewGuid(), [], [], []), read,
            [component.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(plan.Diagnostics);
        Assert.NotNull(plan.Document);
        var mapped = plan.Document;
        var mappedVariable = plan.IdentityMap[variable.Id]; var mappedDataset = plan.IdentityMap[dataset];
        var mappedScenario = Assert.Single(mapped.Scenarios);
        Assert.Equal(plan.IdentityMap[scenario.Id], mappedScenario.Id);
        var action = Assert.IsType<SetVariable>(Assert.Single(mappedScenario.Actions));
        Assert.Equal(mappedVariable, action.VariableId);
        Assert.Equal(mappedDataset, Assert.IsType<BehaviorDatasetReference>(action.Expression).DatasetId);
        var mappedTitle = mapped.Nodes.Single(n => n.Id == plan.IdentityMap[title.Id]);
        Assert.Equal(new NodeStringValue("Imported title"), NodeDataBindingEvaluator.Evaluate(mapped, mappedTitle,
            "text", mappedTitle.DataBindings["text"], profile).Value);
        var session = PreviewSession.Start(new PreviewDefinition(
            [new(mappedScenario.ScreenId, mapped.Nodes.Select(n => n.Id).ToArray())], [], [mappedDataset], mapped.Scenarios,
            new(mappedScenario.ScreenId, null, null, TokenTheme.Light, new(800,600)))
        { Variables = mapped.PrototypeVariables, DatasetFixtures = mapped.Datasets.ToDictionary(d => d.Id, d => d.FixtureJson) });
        var clicked = session.Trigger(mappedScenario.NodeId, PreviewEvent.Click);
        Assert.Equal(PrototypeValue.From("Imported title"), clicked.VariableValues[mappedVariable]);
        var mappedStatus = mapped.Nodes.Single(n => n.Id == plan.IdentityMap[status.Id]);
        Assert.Equal(new NodeStringValue("Imported title"), clicked.ApplyBehaviorProperties(mappedStatus, mappedStatus.Id, profile).Properties["text"]);

        var external = source with { Scenarios = [scenario with { Actions = [new Navigate(outside)] }] };
        Assert.Empty(DocumentStructureValidator.Validate(external, profile));
        var refusal = ComponentPackageDependencies.Project(external, [component.Id], profile);
        Assert.Null(refusal.Document);
        Assert.Contains(refusal.Diagnostics, d => d.Code == "PACKAGE_EXTERNAL_BEHAVIOR");
        var remote = source with { Datasets = [source.Datasets[0] with { ConnectorId = "remote" }] };
        var connector = ComponentPackageDependencies.Project(remote, [component.Id], profile);
        Assert.Null(connector.Document);
        Assert.Contains(connector.Diagnostics, d => d.Code == "PACKAGE_EXTERNAL_CONNECTOR");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(32)]
    public void ClosureSmokeDoesNotDuplicateSharedDefinitions(int rootCount)
    {
        var profile = new Profile(); var sharedRoot = Guid.NewGuid(); var shared = Component("Shared",sharedRoot);
        var screen = Guid.NewGuid(); var nodes = new List<NodeStructure>{new(sharedRoot,"test",[])};
        var roots = new List<Guid>{sharedRoot}; var definitions = new List<ComponentDefinition>{shared};
        var instances = new List<ComponentInstance>();
        for (var i = 0; i < rootCount; i++)
        {
            var root = Guid.NewGuid(); var anchor = Guid.NewGuid();
            roots.Add(root); nodes.Add(new(root,"test",[anchor])); nodes.Add(new(anchor,"test",[]));
            definitions.Add(Component("Root "+i,root));
            instances.Add(new(anchor,shared.Id,null,new Dictionary<Guid,ComponentValue>(),new Dictionary<Guid,IReadOnlyList<Guid>>()));
        }
        var doc = new DocumentStructure(Guid.NewGuid(),[new(Guid.NewGuid(),[screen])],[new(screen,roots,new(800,600))],nodes)
        { ComponentDefinitions = definitions, ComponentInstances = instances };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var projected = ComponentPackageDependencies.Project(doc,definitions.Skip(1).Select(d => d.Id).ToArray(),profile);
        sw.Stop();
        Assert.Empty(projected.Diagnostics);
        Assert.NotNull(projected.Document);
        Assert.Equal(rootCount+1,projected.Document.ComponentDefinitions.Count);
        Assert.Equal(rootCount*2+1,projected.Document.Nodes.Count);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Closure smoke took {sw.Elapsed}.");
    }
}
