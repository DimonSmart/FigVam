using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Tests;

public sealed class AtomicNodeCommandTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "figvam-atomic-node-" + Guid.NewGuid());
    private readonly Guid documentId = Guid.NewGuid();
    private readonly Guid pageId = Guid.NewGuid();
    private readonly Guid screenId = Guid.NewGuid();
    private readonly Guid nodeId = Guid.NewGuid();
    private readonly DocumentActor owner = new("owner");
    private readonly DocumentActor viewer = new("viewer");
    private readonly DocumentActor editor = new("editor");
    private readonly VisualNodeProfile profile = new();

    [Fact]
    public async Task ImageCreationValidatesAllPropertiesAndRecoversAsOneUndoableEvent()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        var assetId = Guid.NewGuid();
        var create = new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "Image");
        var properties = Geometry(10, 20, 100, 50);
        properties["asset"] = new NodeAssetValue(assetId);
        properties["fit"] = new NodeEnumValue("Cover");

        var dangling = create with { CommandId = Guid.NewGuid(), Properties = properties };
        var absent = await handler.HandleAsync(dangling, owner);
        Assert.Equal("ASSET_NOT_FOUND", absent.Code);
        Assert.Equal(nodeId, absent.NodeId);
        Assert.Equal("asset", absent.Property);
        Assert.Equal("FORBIDDEN", (await handler.HandleAsync(dangling, viewer)).Code);
        var rejected = (await journal.ReadAsync(documentId))!;
        Assert.Equal(2, rejected.Revision);
        Assert.Empty(rejected.Document.Nodes);
        Assert.Empty(Assert.Single(rejected.Document.Screens).ChildIds);

        var upload = await handler.HandleAsync(
            new UploadDocumentAssetCommand(documentId, Guid.NewGuid(), assetId, "image/png", DocumentAssetTests.Png()), owner);
        Assert.True(upload.Accepted);
        Assert.Equal(absent, await handler.HandleAsync(dangling, owner));
        var valid = dangling with { CommandId = Guid.NewGuid() };
        var accepted = await handler.HandleAsync(valid, owner);
        Assert.Equal(4, accepted.Revision);
        Assert.Equal(accepted, await handler.HandleAsync(valid with { Properties = null }, owner));

        var reopened = Journal();
        var restored = (await reopened.ReadAsync(documentId))!;
        Assert.Equal(4, restored.Revision);
        var image = Assert.Single(restored.Document.Nodes);
        Assert.Equal(nodeId, image.Id);
        Assert.Equal(nodeId, Assert.Single(Assert.Single(restored.Document.Screens).ChildIds));
        Assert.Equal(properties.OrderBy(p => p.Key, StringComparer.Ordinal), image.Properties);
        var addEvent = Assert.Single((await reopened.ReadEventsAsync(documentId, 3)).Events!);
        Assert.Equal("ADD_NODE", addEvent.Type);
        Assert.Equal(image.Properties, Assert.IsType<NodeAdded>(addEvent.Payload).Properties);

        var child = create with { CommandId = Guid.NewGuid(), NodeId = Guid.NewGuid(), ParentId = nodeId, Kind = "Text" };
        handler = new(reopened, reopened, profile);
        Assert.Equal("CHILDREN_NOT_ALLOWED", (await handler.HandleAsync(child, owner)).Code);
        Assert.Equal(accepted, await handler.HandleAsync(valid, owner));
        Assert.Equal(5, (await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Revision);
        Assert.Empty((await Journal().ReadAsync(documentId))!.Document.Nodes);
        Assert.Equal(6, (await handler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), owner)).Revision);
        Assert.Equal(image.Properties, Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties);
    }

    [Fact]
    public async Task ImageWithoutAssetIsValidAndCanBeAssignedAndCleared()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        var created = await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "Image"), owner);
        Assert.True(created.Accepted, created.Code);
        Assert.False(Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties.ContainsKey("asset"));
        var assetId = Guid.NewGuid();
        Assert.True((await handler.HandleAsync(new UploadDocumentAssetCommand(documentId, Guid.NewGuid(), assetId,
            "image/png", DocumentAssetTests.Png()), owner)).Accepted);
        var assigned = await handler.HandleAsync(new SetNodePropertyCommand(documentId, Guid.NewGuid(), nodeId,
            "asset", new NodeAssetValue(assetId)), owner);
        Assert.True(assigned.Accepted, assigned.Code);
        Assert.Equal(new NodeAssetValue(assetId), Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties["asset"]);
        var cleared = await handler.HandleAsync(new RemoveNodePropertiesCommand(documentId, Guid.NewGuid(), nodeId,
            ["asset"], assigned.Revision!.Value), owner);
        Assert.True(cleared.Accepted, cleared.Code);
        Assert.False(Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties.ContainsKey("asset"));
    }

    [Fact]
    public async Task GeometryEditCommitsAllValuesTogetherAndRejectsInvalidOrStaleChanges()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        var original = Geometry(10, 20, 100, 50);
        Assert.Equal(3, (await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "Frame", original), owner)).Revision);
        var invalidProperties = Geometry(50, 60, 120, -1);
        var invalid = new SetNodePropertiesCommand(documentId, Guid.NewGuid(), nodeId, invalidProperties, screenId, 3);
        var bad = await handler.HandleAsync(invalid, owner);
        Assert.Equal("INVALID_PROPERTY_VALUE", bad.Code);
        Assert.Equal("height", bad.Property);
        Assert.Equal(bad, await handler.HandleAsync(invalid with { Properties = original }, owner));
        var edit = new SetNodePropertiesCommand(documentId, Guid.NewGuid(), nodeId, Geometry(70, 80, 130, 90), screenId, 3);
        Assert.Equal("FORBIDDEN", (await handler.HandleAsync(edit, viewer)).Code);
        Assert.Equal(3, (await journal.ReadAsync(documentId))!.Revision);
        Assert.Equal(original.OrderBy(p => p.Key, StringComparer.Ordinal),
            Assert.Single((await journal.ReadAsync(documentId))!.Document.Nodes).Properties);

        var other = edit with { CommandId = Guid.NewGuid(), Properties = Geometry(1, 2, 3, 4) };
        var reopened = Journal();
        var secondHandler = new DocumentCommandHandler(reopened, reopened, profile);
        var results = await Task.WhenAll(
            Task.Run(() => handler.HandleAsync(edit, owner)),
            Task.Run(() => secondHandler.HandleAsync(other, editor)));
        Assert.Equal(4, Assert.Single(results, r => r.Accepted).Revision);
        Assert.Equal("REVISION_CONFLICT", Assert.Single(results, r => !r.Accepted).Code);
        var (winner, actor) = results[0].Accepted ? (edit, owner) : (other, editor);
        var state = (await Journal().ReadAsync(documentId))!;
        Assert.Equal(4, state.Revision);
        Assert.Equal(winner.Properties.OrderBy(p => p.Key, StringComparer.Ordinal), Assert.Single(state.Document.Nodes).Properties);
        var propertiesEvent = Assert.Single((await Journal().ReadEventsAsync(documentId, 3)).Events!);
        Assert.Equal("SET_NODE_PROPERTIES", propertiesEvent.Type);
        Assert.Equal(winner.Properties.OrderBy(p => p.Key, StringComparer.Ordinal), Assert.IsType<NodePropertiesSet>(propertiesEvent.Payload).Properties);
        Assert.Equal(Assert.Single(results, r => r.Accepted), await secondHandler.HandleAsync(winner, actor));

        Assert.Equal(5, (await secondHandler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), actor)).Revision);
        Assert.Equal(original.OrderBy(p => p.Key, StringComparer.Ordinal), Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties);
        Assert.Equal(6, (await secondHandler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), actor)).Revision);
        Assert.Equal(winner.Properties.OrderBy(p => p.Key, StringComparer.Ordinal), Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties);

        var newParent = Guid.NewGuid();
        Assert.Equal(7, (await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, newParent, "Frame"), owner)).Revision);
        Assert.Equal(8, (await secondHandler.HandleAsync(new MoveNodeCommand(documentId, Guid.NewGuid(), nodeId, screenId, newParent, 0), editor)).Revision);
        var stale = edit with { CommandId = Guid.NewGuid(), ExpectedRevision = null };
        Assert.Equal("INVALID_LAYOUT_CONTEXT", (await handler.HandleAsync(stale, owner)).Code);
        Assert.Equal(9, (await handler.HandleAsync(new DeleteNodeCommand(documentId, Guid.NewGuid(), nodeId), editor)).Revision);
        Assert.Equal("NODE_NOT_FOUND", (await handler.HandleAsync(stale with { CommandId = Guid.NewGuid() }, owner)).Code);
        Assert.Equal(9, (await journal.ReadAsync(documentId))!.Revision);
    }

    [Fact]
    public async Task SpacingCommandsPreserveReferencesAndRejectInvalidValuesAndTokenEdits()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        async Task<Guid> AddToken(string name, TokenType type, TokenExpression light, TokenExpression dark)
        {
            var token = new DesignToken(Guid.NewGuid(), name, type, new Dictionary<TokenTheme, TokenExpression>
                { [TokenTheme.Light] = light, [TokenTheme.Dark] = dark });
            Assert.True((await handler.HandleAsync(new AddTokenCommand(documentId, Guid.NewGuid(), token), owner)).Accepted);
            return token.Id;
        }
        var spacing = new LiteralTokenValue(new SpacingValue(8));
        var outOfRange = new LiteralTokenValue(new SpacingValue(1_000_001));
        var valid = await AddToken("Spacing", TokenType.Spacing, spacing, spacing);
        var alias = await AddToken("Semantic gap", TokenType.Spacing, new TokenAlias(valid), new TokenAlias(valid));
        var invalid = await AddToken("Large spacing", TokenType.Spacing, spacing, outOfRange);
        var black = new LiteralTokenValue(new ColorValue(0, 0, 0));
        var color = await AddToken("Color", TokenType.Color, black, black);
        Dictionary<string, NodePropertyValue> Gap(Guid id) => new() { ["gap"] = new NodeTokenValue(id) };
        var created = await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "Frame", Gap(valid)), owner);
        Assert.True(created.Accepted);
        var initial = (await journal.ReadAsync(documentId))!;

        foreach (var (code, tokenId) in new[] { ("TOKEN_NOT_FOUND", Guid.NewGuid()), ("INVALID_PROPERTY_VALUE", color), ("INVALID_PROPERTY_VALUE", invalid) })
        {
            var result = await handler.HandleAsync(new SetNodePropertiesCommand(documentId, Guid.NewGuid(), nodeId, Gap(tokenId)), owner);
            Assert.Equal((code, "gap", nodeId), (result.Code, result.Property, result.NodeId));
            if (tokenId == invalid) Assert.Contains("Dark", result.Explanation);
        }
        Assert.Equal(initial.Revision, (await journal.ReadAsync(documentId))!.Revision);

        var edit = await handler.HandleAsync(new SetNodePropertiesCommand(documentId, Guid.NewGuid(), nodeId, Gap(alias)), owner);
        Assert.True(edit.Accepted);
        var tokenEdit = await handler.HandleAsync(new SetTokenValueCommand(documentId, Guid.NewGuid(), valid, TokenTheme.Dark, outOfRange), owner);
        Assert.Equal("INVALID_TOKEN", tokenEdit.Code);
        Assert.Contains("gap", tokenEdit.Explanation);
        Assert.Equal(edit.Revision, (await journal.ReadAsync(documentId))!.Revision);
        var save = await handler.HandleAsync(new SaveDocumentCommand(documentId, Guid.NewGuid(), "Spacing reference"), owner);
        Assert.True(save.Accepted);
        var restored = (await Journal().ReadAsync(documentId))!;
        Assert.Equal(save.Revision, restored.Revision);
        Assert.Equal(new NodeTokenValue(alias), Assert.Single(restored.Document.Nodes).Properties["gap"]);
    }

    [Fact]
    public async Task ShadowCommandsPersistReplayAndRoundTripWithoutSpecialCommands()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        Assert.True((await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "Frame"), owner)).Accepted);
        var shadow = new NodeShadowValue(0, 4, 8, -2, new(0, 0, 0, 38));
        var added = await handler.HandleAsync(new SetNodePropertyCommand(documentId, Guid.NewGuid(), nodeId, "shadow", shadow), owner);
        Assert.True(added.Accepted, added.Code);
        var updated = shadow with { OffsetY = 12, BlurRadius = 32 };
        var edited = await handler.HandleAsync(new SetNodePropertiesCommand(documentId, Guid.NewGuid(), nodeId,
            new Dictionary<string, NodePropertyValue> { ["shadow"] = updated }), editor);
        Assert.True(edited.Accepted, edited.Code);
        var reopened = Journal();
        var snapshot = (await reopened.ReadAsync(documentId))!;
        Assert.Equal(updated, Assert.Single(snapshot.Document.Nodes).Properties["shadow"]);
        var change = Assert.Single((await reopened.ReadEventsAsync(documentId, added.Revision!.Value)).Events!);
        Assert.Equal(updated, Assert.IsType<NodePropertiesSet>(change.Payload).Properties["shadow"]);
        var exporter = new DocumentJsonExporter(reopened, reopened, reopened, profile);
        var json = await exporter.ExportAsync(documentId, null, null, owner);
        Assert.Equal("OK", json.Code);
        var reader = new DocumentFileReader(profile);
        var imported = await reader.ReadJsonAsync(new MemoryStream(json.Content!));
        Assert.Empty(imported.Diagnostics);
        Assert.Equal(updated, Assert.Single(imported.Document!.Document.Nodes).Properties["shadow"]);
        var container = await new DocumentContainerExporter(exporter, reopened).ExportAsync(documentId, null, null, owner);
        Assert.Equal("OK", container.Code);
        var readContainer = await reader.ReadContainerAsync(new MemoryStream(container.Content!));
        Assert.Empty(readContainer.Diagnostics);
        Assert.Equal(updated, Assert.Single(readContainer.Document!.Document.Nodes).Properties["shadow"]);

        foreach (var (format, bytes) in new[] { (DocumentFileFormat.Json, json.Content!), (DocumentFileFormat.FigVam, container.Content!) })
        {
            var path = Path.Combine(directory, "import-" + format);
            var importedJournal = new SqliteDocumentJournal(path, profile);
            var result = await new DocumentFileImporter(reader, importedJournal)
                .ImportAsync(new(format, new MemoryStream(bytes)), owner);
            Assert.Equal("ACCEPTED", result.Code);
            Assert.Equal(updated, Assert.Single((await new SqliteDocumentJournal(path, profile)
                .ReadAsync(result.DocumentId))!.Document.Nodes).Properties["shadow"]);
        }
        var saved = await handler.HandleAsync(new SaveDocumentCommand(documentId, Guid.NewGuid(), "Shadow version"), owner);
        Assert.True(saved.Accepted);
        Assert.Equal(updated, Assert.Single((await Journal().ReadVersionAsync(documentId, saved.VersionId!.Value))
            .Version!.Snapshot.Document.Nodes).Properties["shadow"]);
        var remove = await handler.HandleAsync(new RemoveNodePropertiesCommand(documentId, Guid.NewGuid(), nodeId, ["shadow"], saved.Revision!.Value), owner);
        Assert.True(remove.Accepted, remove.Code);
        Assert.False(Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties.ContainsKey("shadow"));
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(updated, Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties["shadow"]);
        Assert.True((await handler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.False(Assert.Single((await Journal().ReadAsync(documentId))!.Document.Nodes).Properties.ContainsKey("shadow"));
    }

    [Fact]
    public async Task GroupAndUngroupAreSingleUndoableDurableRevisions()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        var second = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        Assert.True((await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "Frame", Geometry(10, 20, 30, 40)), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, second, "Frame", Geometry(20, 30, 30, 40)), owner)).Accepted);
        var before = (await journal.ReadAsync(documentId))!;
        var executor = new DocumentBatchExecutor(journal, journal, profile);
        var grouped = await executor.ExecuteAsync(documentId, Guid.NewGuid(), before.Revision, owner,
            async scope => new BatchExecution((await scope.Handler.HandleAsync(new GroupEditCommand(documentId, Guid.NewGuid(), "group", groupId, [nodeId, second]), owner)).Code, new(BatchResultKind.CommandSequence)));
        Assert.True(grouped.Accepted, grouped.Code);
        Assert.Equal(before.Revision + 1, grouped.Revision);
        await AssertScreenImpact(before.Revision);
        var restored = (await Journal().ReadAsync(documentId))!;
        Assert.Equal("Group", Assert.Single(restored.Document.Nodes, n => n.Id == groupId).Kind);
        Assert.Equal(new[] { groupId }, restored.Document.Screens[0].ChildIds);
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        var undo = (await Journal().ReadAsync(documentId))!;
        await AssertScreenImpact(restored.Revision);
        Assert.Equal(before.Document.Screens[0].ChildIds, undo.Document.Screens[0].ChildIds);
        Assert.Equal(before.Document.Nodes[0].Properties, undo.Document.Nodes[0].Properties);
        Assert.True((await handler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        var redo = (await Journal().ReadAsync(documentId))!;
        await AssertScreenImpact(undo.Revision);
        Assert.Equal(new[] { groupId }, redo.Document.Screens[0].ChildIds);
        var ungrouped = await executor.ExecuteAsync(documentId, Guid.NewGuid(), redo.Revision, owner,
            async scope => new BatchExecution((await scope.Handler.HandleAsync(new GroupEditCommand(documentId, Guid.NewGuid(), "ungroup", groupId), owner)).Code, new(BatchResultKind.CommandSequence)));
        Assert.True(ungrouped.Accepted, ungrouped.Code);
        Assert.Equal(redo.Revision + 1, ungrouped.Revision);
        await AssertScreenImpact(redo.Revision);
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(new[] { groupId }, (await Journal().ReadAsync(documentId))!.Document.Screens[0].ChildIds);

        async Task AssertScreenImpact(long since)
        {
            var change = Assert.Single((await Journal().ReadEventsAsync(documentId, since)).Events!);
            Assert.Equal(new[] { screenId }, change.AffectedScreenIds);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemplatePageIsSharedWithTabHeaderAndSurvivesJournalReplayAndUndo(bool batched)
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        Assert.True((await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "NumericInput"), owner)).Accepted);
        var revision = (await journal.ReadAsync(documentId))!.Revision;
        var templateId = Guid.NewGuid();
        var executor = new DocumentBatchExecutor(journal, journal, profile);
        Assert.True((await executor.ExecuteAsync(documentId, Guid.NewGuid(), revision, owner,
            async scope => new BatchExecution((await scope.Handler.HandleAsync(new CopyDefaultControlTemplateCommand(documentId, Guid.NewGuid(), nodeId, templateId), owner)).Code,
                new(BatchResultKind.CommandSequence)))).Accepted);
        var before = (await Journal().ReadAsync(documentId))!.Document;
        var original = Assert.Single(before.Pages, p => p.Name == "Control Templates");
        var tab = new AddNodeCommand(documentId, Guid.NewGuid(), screenId, Guid.NewGuid(), "TabControl");
        async Task<CommandResult> AddTab() => batched
            ? await executor.ExecuteAsync(documentId, tab.CommandId, revision + 1, owner,
                async scope => new BatchExecution((await scope.Handler.HandleAsync(tab with { CommandId = Guid.NewGuid() }, owner)).Code,
                    new(BatchResultKind.CommandSequence)))
            : await handler.HandleAsync(tab, owner);
        var added = await AddTab();
        Assert.True(added.Accepted, added.Code);
        if (!batched) Assert.Equal(tab.NodeId, added.NodeId);
        Assert.Equal(added, await AddTab());
        var after = (await Journal().ReadAsync(documentId))!.Document;
        var shared = Assert.Single(after.Pages, p => p.Name == "Control Templates");
        Assert.Equal(original.Id, shared.Id);
        Assert.Equal(2, shared.ScreenIds.Count);
        Assert.Equal(original.ScreenIds[0], shared.ScreenIds[0]);
        Assert.Empty(DocumentStructureValidator.Validate(after, profile));
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.True(DocumentStructuralEquality.Equal(before, (await Journal().ReadAsync(documentId))!.Document));
        Assert.True((await handler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.True(DocumentStructuralEquality.Equal(after, (await Journal().ReadAsync(documentId))!.Document));
    }

    [Fact]
    public async Task TabConfigurationAndDuplicationAreDurableAndUndoable()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        var add = await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "TabControl"), owner);
        Assert.True(add.Accepted, add.Code);
        var initial = (await Journal().ReadAsync(documentId))!;
        var config = initial.Document.Nodes.Single(n => n.Id == nodeId).TabControl!;
        Assert.Equal(3, config.Tabs.Count);
        Assert.Single(initial.Document.ComponentDefinitions);
        var edited = config with
        {
            Placement = TabHeaderPlacement.Left,
            Tabs = [config.Tabs[2], config.Tabs[0] with { Title = "Renamed", Enabled = false }, config.Tabs[1]],
            DefaultTabId = config.Tabs[2].ContentNodeId
        };
        var executor = new DocumentBatchExecutor(journal, journal, profile);
        var result = await executor.ExecuteAsync(documentId, Guid.NewGuid(), initial.Revision, owner,
            async scope => new BatchExecution((await scope.Handler.HandleAsync(new EditTabControlCommand(documentId, Guid.NewGuid(), nodeId, edited), owner)).Code, new(BatchResultKind.CommandSequence)));
        Assert.True(result.Accepted, result.Code);
        var saved = (await Journal().ReadAsync(documentId))!;
        var stored = saved.Document.Nodes.Single(n => n.Id == nodeId);
        Assert.Equal(edited.DefaultTabId, stored.TabControl!.DefaultTabId);
        Assert.Equal(edited.Tabs.Select(t => t.ContentNodeId), stored.ChildIds);
        Assert.Equal("Renamed", stored.TabControl.Tabs[1].Title);
        Assert.Equal(TabHeaderPlacement.Left, stored.TabControl.Placement);
        var copyId = Guid.NewGuid();
        var duplicated = await executor.ExecuteAsync(documentId, Guid.NewGuid(), saved.Revision, owner,
            async scope => new BatchExecution((await scope.Handler.HandleAsync(new GroupEditCommand(documentId, Guid.NewGuid(), "duplicate-tab-control", copyId, [nodeId]), owner)).Code, new(BatchResultKind.CommandSequence)));
        Assert.True(duplicated.Accepted, duplicated.Code);
        var duplicateState = (await Journal().ReadAsync(documentId))!;
        var duplicate = duplicateState.Document.Nodes.Single(n => n.Id == copyId).TabControl!;
        Assert.Equal(edited.HeaderTemplate.DefinitionId, duplicate.HeaderTemplate.DefinitionId);
        Assert.Equal(edited.Tabs.Select(t => t.Title), duplicate.Tabs.Select(t => t.Title));
        Assert.Empty(duplicate.Tabs.Select(t => t.ContentNodeId).Intersect(edited.Tabs.Select(t => t.ContentNodeId)));
        Assert.Equal(duplicate.Tabs[0].ContentNodeId, duplicate.DefaultTabId);
        Assert.Empty(DocumentStructureValidator.Validate(duplicateState.Document, profile));
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.DoesNotContain((await Journal().ReadAsync(documentId))!.Document.Nodes, n => n.Id == copyId);
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        var restored = (await Journal().ReadAsync(documentId))!.Document.Nodes.Single(n => n.Id == nodeId).TabControl!;
        Assert.Equal(config.DefaultTabId, restored.DefaultTabId);
        Assert.Equal(config.Tabs.Select(t => t.ContentNodeId), restored.Tabs.Select(t => t.ContentNodeId));
        Assert.True((await handler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        var redone = (await Journal().ReadAsync(documentId))!.Document;
        Assert.Equal(duplicate.Tabs.Select(t => t.ContentNodeId),
            redone.Nodes.Single(n => n.Id == copyId).TabControl!.Tabs.Select(t => t.ContentNodeId));
        Assert.Empty(DocumentStructureValidator.Validate(redone, profile));
    }

    [Fact]
    public async Task ButtonContentAndTemplateSurviveUndoRedoDuplicateAndReopening()
    {
        var journal = Journal();
        var handler = await Initialize(journal);
        var iconId = Guid.NewGuid();
        var labelId = Guid.NewGuid();
        Assert.True((await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), screenId, nodeId, "Button",
            new Dictionary<string, NodePropertyValue> { ["text"] = new NodeStringValue("Fallback") }), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), nodeId, iconId, "Icon",
            new Dictionary<string, NodePropertyValue> { ["controlSlot"] = new NodeStringValue("Content") }), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddNodeCommand(documentId, Guid.NewGuid(), nodeId, labelId, "Text"), owner)).Accepted);
        var revision = (await journal.ReadAsync(documentId))!.Revision;
        var templateId = Guid.NewGuid();
        var executor = new DocumentBatchExecutor(journal, journal, profile);
        Assert.True((await executor.ExecuteAsync(documentId, Guid.NewGuid(), revision, owner,
            async scope => new BatchExecution((await scope.Handler.HandleAsync(new CopyDefaultControlTemplateCommand(documentId, Guid.NewGuid(), nodeId, templateId), owner)).Code, new(BatchResultKind.CommandSequence)))).Accepted);
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        Assert.Null((await Journal().ReadAsync(documentId))!.Document.Nodes.Single(n => n.Id == nodeId).ControlTemplate);
        Assert.True((await handler.HandleAsync(new RedoDocumentCommand(documentId, Guid.NewGuid()), owner)).Accepted);
        var current = (await Journal().ReadAsync(documentId))!;
        var button = current.Document.Nodes.Single(n => n.Id == nodeId);
        Assert.Equal(new[] { iconId, labelId }, button.ChildIds);
        Assert.Equal(templateId, button.ControlTemplate!.Full.Assignment.DefinitionId);
        var duplicateScreenId = Guid.NewGuid();
        Assert.True((await handler.HandleAsync(new DuplicateScreenCommand(documentId, Guid.NewGuid(), screenId, duplicateScreenId, current.Revision), owner)).Accepted);
        var reopened = (await Journal().ReadAsync(documentId))!.Document;
        var copyId = reopened.Screens.Single(s => s.Id == duplicateScreenId).ChildIds.Single();
        var copy = reopened.Nodes.Single(n => n.Id == copyId);
        Assert.Equal(templateId, copy.ControlTemplate!.Full.Assignment.DefinitionId);
        Assert.Equal(2, copy.ChildIds.Count);
        Assert.Empty(copy.ChildIds.Intersect(button.ChildIds));
        Assert.Equal(new NodeStringValue("Content"), reopened.Nodes.Single(n => n.Id == copy.ChildIds[0]).Properties["controlSlot"]);
        Assert.Equal(new NodeStringValue("Fallback"), copy.Properties["text"]);
        Assert.Empty(DocumentStructureValidator.Validate(reopened, profile));
    }

    private static Dictionary<string, NodePropertyValue> Geometry(double x, double y, double width, double height) => new()
    {
        ["x"] = new NodeNumberValue(x),
        ["y"] = new NodeNumberValue(y),
        ["width"] = new NodeNumberValue(width),
        ["height"] = new NodeNumberValue(height)
    };

    private SqliteDocumentJournal Journal() => new(directory, profile);

    private async Task<DocumentCommandHandler> Initialize(SqliteDocumentJournal journal)
    {
        Assert.True((await journal.CreateAsync(new(documentId), owner)).Accepted);
        await journal.SetMemberAsync(documentId, viewer.Id, DocumentRole.Viewer, owner);
        await journal.SetMemberAsync(documentId, editor.Id, DocumentRole.Editor, owner);
        var handler = new DocumentCommandHandler(journal, journal, profile);
        Assert.True((await handler.HandleAsync(new AddPageCommand(documentId, Guid.NewGuid(), pageId), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddScreenCommand(documentId, Guid.NewGuid(), pageId, screenId, new(800, 600)), owner)).Accepted);
        return handler;
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
