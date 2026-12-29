using System.Collections.Immutable;
using System.Text;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Tests;

public sealed class SharedLibraryTests
{
    [Fact]
    public async Task PublishedSnapshotIsPinnedPortableReadOnlyAndExplicitlyUpdatable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-shared-library-" + Guid.NewGuid());
        try
        {
            var profile = new VisualNodeProfile();
            var journal = new SqliteDocumentJournal(directory, profile);
            var files = new DocumentFileReader(profile);
            var handler = new DocumentCommandHandler(journal, journal, profile);
            var service = new SharedLibraries(journal, journal, journal, journal, files,
                new ComponentPackageExporter(journal, journal, journal, profile), profile, journal);
            var owner = new DocumentActor("owner");
            var root = Guid.NewGuid(); var text = Guid.NewGuid();
            var colorId = Guid.NewGuid(); var paintId = Guid.NewGuid(); var imagePaintId = Guid.NewGuid();
            var screen = Guid.NewGuid(); var parameter = Guid.NewGuid(); var assetId = Guid.NewGuid();
            var bytes = Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><rect width="32" height="32" fill="#795548"/></svg>""");
            var asset = DocumentAssetContentFormat.Inspect(assetId, "image/svg+xml", bytes)!;
            NodeStructure Node(Guid id, string kind, Guid[] children, params (string Name, NodePropertyValue Value)[] props) =>
                new(id, kind, children) { Properties = props.ToImmutableSortedDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal) };
            var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "", root,
                [new(parameter, "Title", ComponentParameterType.Text, new ComponentText("v1"))], [], [])
                { Bindings = [new(parameter, text, "text")] };
            DesignToken Token(Guid id, string name, TokenType type, TokenValue value) => new(id, name, type,
                new Dictionary<TokenTheme, TokenExpression> { [TokenTheme.Light] = new LiteralTokenValue(value), [TokenTheme.Dark] = new LiteralTokenValue(value) });
            // Resources reachable only through nested appearance values must be
            // included and remapped in the immutable shared-library dependency closure.
            var source = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [root], new(640, 480))],
                [Node(root, "Frame", [text], ("fills", new NodeFillsValue([new(Guid.NewGuid(), TokenId: paintId), new(Guid.NewGuid(), TokenId: imagePaintId)]))),
                 Node(text, "Text", [], ("text", new NodeStringValue("v1"))) with { Intent = new("Expose readable label", null) }])
                { Assets = [asset], ComponentDefinitions = [definition], Tokens =
                    [Token(colorId, "Brand color", TokenType.Color, new ColorValue(0,0,255,128)),
                     Token(paintId, "Brand fill", TokenType.Fill, new FillValue(new SolidPaint(ColorTokenId: colorId))),
                     Token(imagePaintId, "Photo fill", TokenType.Fill, new FillValue(new ImagePaint(assetId)))] };
            var parent = Guid.NewGuid(); var targetScreen = Guid.NewGuid();
            var target = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [targetScreen])],
                [new(targetScreen, [parent], new(640, 480))], [Node(parent, "Frame", [])]);
            Assert.Empty(DocumentStructureValidator.Validate(source, profile));
            Assert.Equal("ACCEPTED", (await journal.CreateImportedAsync(source, [new(asset, bytes)], owner)).Code);
            Assert.Equal("ACCEPTED", (await journal.CreateImportedAsync(target, [], owner)).Code);
            var meta = new ComponentPackageMetadata(1, "Cards", [definition.Id]);
            Task<LibraryPublicationResult> Publish(string version, long revision) => service.PublishAsync(source.Id, new(version, revision, meta), owner);
            async Task<DocumentState> Read() => (await journal.ReadAsync(target.Id))!;
            async Task<CommandResult> Install(string version) => await service.InstallAsync(target.Id,
                new(source.Id, version, Guid.NewGuid(), (await Read()).Revision), owner);
            Assert.Equal("OK", (await Publish("1.0", 0)).Code);
            Assert.Equal("OK", (await Publish("1.0", 0)).Code);
            Assert.Equal("OK", (await service.AnalyzeAsync(target.Id, source.Id, "1.0", owner)).Code);
            var initial = await Install("1.0");
            Assert.True(initial.Accepted, initial.Explanation ?? initial.Code);
            var owned = Assert.Single((await Read()).Document.InstalledLibraries!);
            var localDefinition = owned.IdentityMap[definition.Id]; var localParam = owned.IdentityMap[parameter];
            var localAsset = owned.IdentityMap[assetId];
            var localPaint = owned.IdentityMap[paintId]; var localColor = owned.IdentityMap[colorId];
            var localImagePaint = owned.IdentityMap[imagePaintId];
            var installedDocument = (await Read()).Document;
            Assert.Equal("Expose readable label", installedDocument.Nodes.Single(n => n.Id == owned.IdentityMap[text]).Intent!.UserIntent);
            Assert.Equal("LIBRARY_READ_ONLY", (await handler.HandleAsync(new SetDesignIntentCommand(target.Id, Guid.NewGuid(), owned.IdentityMap[text], "Alter library note", null), owner)).Code);
            var rootFills = Assert.IsType<NodeFillsValue>(installedDocument.Nodes.Single(n => n.Id == owned.IdentityMap[root]).Properties["fills"]);
            Assert.Equal(new[] { localPaint, localImagePaint }, rootFills.Layers.Select(l => l.TokenId!.Value));
            Assert.Equal(localColor, Assert.IsType<SolidPaint>(Assert.IsType<FillValue>(Assert.IsType<LiteralTokenValue>(installedDocument.Tokens.Single(t => t.Id == localPaint).Values[TokenTheme.Light]).Value).Paint).ColorTokenId);
            Assert.Equal(localAsset, Assert.IsType<ImagePaint>(Assert.IsType<FillValue>(Assert.IsType<LiteralTokenValue>(installedDocument.Tokens.Single(t => t.Id == localImagePaint).Values[TokenTheme.Light]).Value).Paint).AssetId);
            Assert.Equal(bytes, await journal.ReadAssetContentAsync(target.Id, Assert.Single((await Read()).Document.Assets), default));
            var anchor = Guid.NewGuid();
            Assert.True((await handler.HandleAsync(new InsertComponentInstanceCommand(target.Id, Guid.NewGuid(), anchor, localDefinition, parent, 0), owner)).Accepted);
            Assert.True((await handler.HandleAsync(new SetComponentParameterOverrideCommand(target.Id, Guid.NewGuid(), anchor, localParam, new ComponentText("Custom")), owner)).Accepted);
            async Task<ComponentValue> Resolved()
            {
                var d = (await Read()).Document;
                return ComponentOperations.Resolve(new(d, d.ComponentDefinitions, d.ComponentInstances, d.Tokens, d.Assets.Select(a => a.Id).ToArray()), anchor, profile).Parameters[localParam];
            }
            Assert.Equal(new ComponentText("Custom"), await Resolved());
            var unchanged = (await Read()).Revision;
            Assert.Equal("LIBRARY_READ_ONLY", (await handler.HandleAsync(new SetNodeNameCommand(target.Id, Guid.NewGuid(), owned.IdentityMap[text], "Modified"), owner)).Code);
            Assert.Equal(unchanged, (await Read()).Revision);
            Assert.True((await handler.HandleAsync(new SetComponentParameterDefaultCommand(source.Id, Guid.NewGuid(), definition.Id, parameter, new ComponentText("v2")), owner)).Accepted);
            Assert.Equal("LIBRARY_VERSION_EXISTS", (await Publish("1.0", 1)).Code);
            Assert.Equal("OK", (await Publish("2.0", 1)).Code);
            Assert.Equal(new ComponentText("v1"), Assert.Single(Assert.Single((await Read()).Document.ComponentDefinitions).Parameters).DefaultValue);
            Assert.Equal("1.0", Assert.Single((await Read()).Document.InstalledLibraries!).Version);
            Assert.Equal("OK", (await service.AnalyzeAsync(target.Id, source.Id, "2.0", owner)).Code);
            var upgrade = await Install("2.0");
            Assert.True(upgrade.Accepted, upgrade.Explanation ?? upgrade.Code);
            var newOwned = Assert.Single((await Read()).Document.InstalledLibraries!);
            Assert.Equal(localDefinition, newOwned.IdentityMap[definition.Id]);
            Assert.Equal(localParam, newOwned.IdentityMap[parameter]);
            Assert.Equal(localAsset, newOwned.IdentityMap[assetId]);
            Assert.Equal(localPaint, newOwned.IdentityMap[paintId]);
            Assert.Equal(localImagePaint, newOwned.IdentityMap[imagePaintId]);
            Assert.Equal(localColor, newOwned.IdentityMap[colorId]);
            Assert.Equal(new ComponentText("v2"), Assert.Single(Assert.Single((await Read()).Document.ComponentDefinitions).Parameters).DefaultValue);
            Assert.Equal(new ComponentText("Custom"), await Resolved());
            Assert.True((await handler.HandleAsync(new UndoDocumentCommand(target.Id, Guid.NewGuid()), owner)).Accepted);
            Assert.Equal("1.0", Assert.Single((await Read()).Document.InstalledLibraries!).Version);
            Assert.True((await handler.HandleAsync(new RedoDocumentCommand(target.Id, Guid.NewGuid()), owner)).Accepted);
            Assert.Equal("2.0", Assert.Single((await Read()).Document.InstalledLibraries!).Version);
            var batches = new DocumentBatchExecutor(journal, journal, profile);
            var remove = await batches.ExecuteAsync(source.Id, Guid.NewGuid(), 1, owner, async scope =>
            {
                var unbind = await scope.Handler.HandleAsync(new EditComponentContractCommand(source.Id, Guid.NewGuid(),
                    new() { DefinitionId = definition.Id, Action = "remove-binding", TargetId = parameter, NodeId = text, Property = "text" }), owner);
                Assert.True(unbind.Accepted, unbind.Code);
                var step = await scope.Handler.HandleAsync(new EditComponentContractCommand(source.Id, Guid.NewGuid(),
                    new() { DefinitionId = definition.Id, Action = "delete-parameter", TargetId = parameter }), owner);
                return new(step.Code, new(BatchResultKind.CommandSequence));
            });
            Assert.True(remove.Accepted, remove.Code);
            Assert.Equal("OK", (await Publish("3.0", 2)).Code);
            var before = (await Read()).Revision;
            Assert.Equal("LIBRARY_UPDATE_CONFLICT", (await service.AnalyzeAsync(target.Id, source.Id, "3.0", owner)).Code);
            Assert.Equal("LIBRARY_UPDATE_CONFLICT", (await Install("3.0")).Code);
            Assert.Equal(before, (await Read()).Revision);
            Assert.Equal(new ComponentText("Custom"), await Resolved());
            Assert.Empty((await service.ListAsync(new("outsider"))).Items);
            Assert.Null(await journal.ReadLibraryReleaseAsync(source.Id, "2.0", new("outsider"), default));
            Assert.True((await handler.HandleAsync(new DeleteDocumentCommand(source.Id, Guid.NewGuid(), 2), owner)).Accepted);
            Assert.Empty((await service.ListAsync(owner)).Items);
            Assert.Equal(new ComponentText("Custom"), await Resolved());
            var full = new DocumentContainerExporter(new DocumentJsonExporter(journal, journal, journal, profile), journal);
            var exported = await full.ExportAsync(target.Id, null, null, owner);
            Assert.Equal("OK", exported.Code);
            var restoredJournal = new SqliteDocumentJournal(Path.Combine(directory, "restored"), profile);
            Assert.Equal("ACCEPTED", (await new DocumentFileImporter(files, restoredJournal).ImportAsync(
                new(DocumentFileFormat.FigVam, new MemoryStream(exported.Content!)), owner)).Code);
            var restored = (await restoredJournal.ReadAsync(target.Id))!.Document;
            Assert.Equal("2.0", Assert.Single(restored.InstalledLibraries!).Version);
            Assert.Equal(bytes, await restoredJournal.ReadAssetContentAsync(target.Id, Assert.Single(restored.Assets), default));
            Assert.Empty(DocumentStructureValidator.Validate(restored, profile));
            Assert.True((await service.DetachAsync(target.Id, new(source.Id, Guid.NewGuid(), (await Read()).Revision), owner)).Accepted);
            Assert.Empty(InstalledLibraries.Of((await Read()).Document));
            Assert.True((await handler.HandleAsync(new SetNodeNameCommand(target.Id, Guid.NewGuid(), owned.IdentityMap[text], "Modified"), owner)).Accepted);
            Assert.Equal(new ComponentText("Custom"), await Resolved());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
