using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Tests;

public sealed class DocumentCommandHistoryTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "figvam-history-" + Guid.NewGuid());
    private readonly Guid id = Guid.NewGuid();
    private readonly Guid page = Guid.NewGuid();
    private readonly Guid screen = Guid.NewGuid();
    private readonly DocumentActor alice = new("alice"), bob = new("bob");
    private sealed class Profile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool SupportsPreviewEvent(string kind, FigVam.Domain.Preview.PreviewEvent @event) => false;
        public bool SupportsPreviewAction(FigVam.Domain.Preview.PreviewAction action) => false;
        public bool SupportsDemoValue(string kind) => false;
        public NodePropertyDefinition? GetProperty(string kind, string property) => null;
        public bool IsKnownKind(string kind) => kind is "container" or "leaf";
        public bool CanContainChildren(string kind) => kind == "container";
    }
    private sealed class Authorization(bool allowed = true) : IDocumentAuthorization
    {
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken token) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid documentId, CancellationToken cancellationToken) => ValueTask.FromResult(allowed);
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid documentId, CancellationToken cancellationToken) => ValueTask.FromResult(allowed);
    }
    private SqliteDocumentJournal Journal() => new(directory, new Profile());
    private DocumentCommandHandler Handler(bool allowed = true) => new(new Authorization(allowed), Journal(), new Profile());
    private Task Seed() => Journal().InitializeAsync(new(id, [new(page, [screen])], [new(screen, [], new(800, 600))], []));
    private Task<CommandResult> Undo(DocumentActor? actor = null) => Handler().HandleAsync(new UndoDocumentCommand(id, Guid.NewGuid()), actor ?? alice);
    private Task<CommandResult> Redo(DocumentActor? actor = null) => Handler().HandleAsync(new RedoDocumentCommand(id, Guid.NewGuid()), actor ?? alice);
    private Task<CommandResult> Add(Guid node, Guid? parent = null, DocumentActor? actor = null) => Handler().HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), parent ?? screen, node, "container"), actor ?? alice);
    private async Task<DocumentStructure> Document() => (await Journal().ReadAsync(id))!.Document;

    [Fact]
    public async Task DesignIntentsAreOptionalAndJournalHistoryReplaysThemWithoutChangingGeometry()
    {
        await Seed();
        var node = Guid.NewGuid();
        Assert.True((await Add(node)).Accepted);
        var legacy = await Document();
        var oldBytes = DocumentJsonFormat.Serialize(new(1, 1, null, legacy));
        Assert.DoesNotContain("\"intent\"", System.Text.Encoding.UTF8.GetString(oldBytes));
        var parsed = JsonSerializer.Deserialize<DocumentJsonExport>(oldBytes, DocumentJsonFormat.CreateOptions())!;
        Assert.True(DocumentStructuralEquality.Equal(legacy, parsed.Document));
        Assert.Equal(oldBytes, DocumentJsonFormat.Serialize(parsed));
        var first = await Handler().HandleAsync(new SetDesignIntentCommand(id, Guid.NewGuid(), id, "Emergency assistance", null), alice);
        Assert.True(first.Accepted, first.Code);
        Assert.True((await Handler().HandleAsync(new SetDesignIntentCommand(id, Guid.NewGuid(), screen, "One screen", null), alice)).Accepted);
        var set = new SetDesignIntentCommand(id, Guid.NewGuid(), node, "Large red button", "High contrast");
        var result = await Handler().HandleAsync(set, alice);
        Assert.True(result.Accepted, result.Code);
        Assert.Equal(result.Revision, (await Handler().HandleAsync(set, alice)).Revision);
        var current = await Document();
        Assert.Equal("Emergency assistance", current.Intent!.UserIntent);
        Assert.Equal("One screen", current.Screens.Single().Intent!.UserIntent);
        Assert.Equal(new DesignIntent("Large red button", "High contrast"), current.Nodes.Single().Intent);
        Assert.Equal(legacy.Nodes.Single().Properties, current.Nodes.Single().Properties);
        Assert.Equal(legacy.Screens.Single().Dimensions, current.Screens.Single().Dimensions);
        Assert.True((await Undo()).Accepted);
        Assert.Null((await Document()).Nodes.Single().Intent);
        Assert.True((await Redo()).Accepted);
        Assert.Equal("High contrast", (await Document()).Nodes.Single().Intent!.DesignRationale);
        Assert.Equal("INVALID_DESIGN_INTENT", (await Handler().HandleAsync(set with { CommandId = Guid.NewGuid(), UserIntent = new string('a', 1025) }, alice)).Code);
        Assert.Equal("FORBIDDEN", (await Handler(false).HandleAsync(set with { CommandId = Guid.NewGuid() }, bob)).Code);
        Assert.Equal("REVISION_CONFLICT", (await Handler().HandleAsync(set with { CommandId = Guid.NewGuid(), ExpectedRevision = 0 }, alice)).Code);
        Assert.True((await Handler().HandleAsync(set with { CommandId = Guid.NewGuid(), UserIntent = null, DesignRationale = null }, alice)).Accepted);
        Assert.Null((await Document()).Nodes.Single().Intent);
        Assert.Null((await Journal().ReadAsync(id, 1)).State!.Document.Intent);
    }

    [Fact]
    public void EventApplicationIsDeterministicAndRejectsMissingTargets()
    {
        var original = new DocumentStructure(id, [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        var applier = new DocumentEventApplier(new Profile());
        var events = new DocumentEvent[]
        {
            new DocumentRenamed("Renamed document"),
            new PageRenamed(page, "Renamed page"),
            new ScreenRenamed(screen, "Renamed screen"),
            new ScreenResized(screen, new(640, 480))
        };
        DocumentStructure Replay() => events.Aggregate(original, (state, change) =>
            applier.Apply(state, change, id, validateIntermediate: true));
        var replayed = Replay();
        Assert.True(DocumentStructuralEquality.Equal(replayed, Replay()));
        Assert.Equal("Renamed document", replayed.Name);
        Assert.Equal("Renamed page", replayed.Pages.Single().Name);
        Assert.Equal("Renamed screen", replayed.Screens.Single().Name);
        Assert.Equal(new ScreenDimensions(640, 480), replayed.Screens.Single().Dimensions);
        Assert.Throws<InvalidDataException>(() => applier.Apply(original, new PageRenamed(Guid.Empty, "Missing"), id, false));
        Assert.Throws<InvalidDataException>(() => applier.Apply(original, new VersionRestored(Guid.NewGuid(), original with { Id = Guid.NewGuid() }), id, false));
    }

    [Fact]
    public async Task BatchIsOneRecoverableRevisionWithDurableResultAndUndoRedo()
    {
        await Seed();
        var commandId = Guid.NewGuid();
        var node = Guid.NewGuid(); var child = Guid.NewGuid();
        var executor = new DocumentBatchExecutor(new Authorization(), Journal(), new Profile());
        var result = await executor.ExecuteAsync(id, commandId, 0, alice, async scope =>
        {
            Assert.True((await scope.Handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, node, "container"), alice)).Accepted);
            Assert.True((await scope.Handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), node, child, "leaf"), alice)).Accepted);
            return new BatchExecution("ACCEPTED", new(BatchResultKind.CommandSequence, [new("step", NodeId: child)]));
        });
        Assert.True(result.Accepted);
        Assert.Equal(1, result.Revision);
        Assert.Equal(child, Assert.Single(result.Batch!.Steps!).NodeId);
        Assert.Equal(2, (await Document()).Nodes.Count);
        Assert.Empty((await Journal().ReadAsync(id, 0)).State!.Document.Nodes);
        var events = (await Journal().ReadEventsAsync(id, 0)).Events!;
        Assert.Equal("EXECUTE_BATCH", Assert.Single(events).Type);
        Assert.IsType<BatchApplied>(events[0].Payload);
        var reopened = new DocumentBatchExecutor(new Authorization(), Journal(), new Profile());
        Assert.Equal(result, await reopened.ExecuteAsync(id, commandId, 0, alice,
            _ => throw new InvalidOperationException("Replay must not execute the callback.")));
        Assert.True((await Undo()).Accepted);
        Assert.Empty((await Document()).Nodes);
        Assert.True((await Redo()).Accepted);
        Assert.Equal(2, (await Document()).Nodes.Count);
        var before = (await Journal().ReadAsync(id))!.Revision;
        var failed = await reopened.ExecuteAsync(id, Guid.NewGuid(), before, alice, async scope =>
        {
            Assert.True((await scope.Handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, Guid.NewGuid(), "leaf"), alice)).Accepted);
            return new BatchExecution("INVALID_PROPERTY", new(BatchResultKind.CommandSequence, Message: "rejected"));
        });
        Assert.False(failed.Accepted);
        Assert.Equal(before, (await Journal().ReadAsync(id))!.Revision);
        Assert.Equal(2, (await Document()).Nodes.Count);
        Assert.Equal("REVISION_CONFLICT", (await reopened.ExecuteAsync(id, Guid.NewGuid(), 0, alice,
            _ => throw new InvalidOperationException("Stale batch must not execute."))).Code);
    }

    [Fact]
    public async Task AutomaticEditsAreGroupedDurablyWithoutChangingAcknowledgementsOrForeignHistory()
    {
        await Seed();
        var node = Guid.NewGuid();
        await Add(node);
        var group = Guid.NewGuid();
        var first = new SetNodeNameCommand(id, Guid.NewGuid(), node, "First", group);
        var second = first with { CommandId = Guid.NewGuid(), Name = "Second" };
        var result = await Handler().HandleAsync(first, alice);
        Assert.True(result.Accepted);
        Assert.True((await Handler().HandleAsync(second, alice)).Accepted);
        Assert.Equal(result, await Handler().HandleAsync(first, alice));
        Assert.Equal("Second", Assert.Single((await Document()).Nodes).Name);
        Assert.True((await Undo()).Accepted);
        Assert.Equal("", Assert.Single((await Document()).Nodes).Name);
        Assert.True((await Redo()).Accepted);
        Assert.Equal("Second", Assert.Single((await Document()).Nodes).Name);
        var third = first with { CommandId = Guid.NewGuid(), Name = "Third" };
        Assert.True((await Handler().HandleAsync(third, alice)).Accepted);
        Assert.True((await Handler().HandleAsync(new SetNodeNameCommand(id, Guid.NewGuid(), node, "Foreign"), bob)).Accepted);
        Assert.True((await Handler().HandleAsync(first with { CommandId = Guid.NewGuid(), Name = "Fourth" }, alice)).Accepted);
        Assert.True((await Undo()).Accepted);
        Assert.Equal("Foreign", Assert.Single((await Document()).Nodes).Name);
        Assert.Equal("UNDO_NOT_APPLICABLE", (await Undo()).Code);
    }

    [Fact]
    public async Task DocumentRenameIsDurableIdempotentAndSafelyCompensated()
    {
        await Seed();
        var command = new RenameDocumentCommand(id, Guid.NewGuid(), "Design");
        Assert.Equal("FORBIDDEN", (await Handler(false).HandleAsync(command, alice)).Code);
        Assert.Equal("INVALID_DOCUMENT_NAME", (await Handler().HandleAsync(command with { CommandId = Guid.NewGuid(), Name = "  " }, alice)).Code);
        Assert.Equal(0, (await Journal().ReadAsync(id))!.Revision);
        var first = await Handler().HandleAsync(command, alice);
        Assert.True(first.Accepted);
        Assert.Equal(first, await Handler().HandleAsync(command with { Name = "ignored" }, alice));
        Assert.Equal("Design", (await Document()).Name);
        Assert.Equal("Document", (await Journal().ReadAsync(id, 0)).State!.Document.Name);
        var query = new DocumentStructureQueries(new Authorization(), Journal(), new Profile());
        Assert.Equal("Design", Assert.Single((await query.QueryAsync(id, new("document"), alice)).Response!.Items).Name);
        Assert.Equal("Design", Assert.IsType<DocumentRenamed>(Assert.Single((await Journal().ReadEventsAsync(id, 0)).Events!).Payload).Name);
        Assert.True((await Undo()).Accepted);
        Assert.Equal("Document", (await Document()).Name);
        Assert.True((await Redo()).Accepted);
        Assert.Equal("Design", (await Document()).Name);
        Assert.True((await Handler().HandleAsync(new RenameDocumentCommand(id, Guid.NewGuid(), "Other"), bob)).Accepted);
        var revision = (await Journal().ReadAsync(id))!.Revision;
        Assert.Equal("UNDO_NOT_APPLICABLE", (await Undo()).Code);
        Assert.Equal(revision, (await Journal().ReadAsync(id))!.Revision);
    }

    [Fact]
    public async Task PageRenameIsAuthorizedDurableIdempotentAndGuarded()
    {
        await Seed();
        var command = new RenamePageCommand(id, Guid.NewGuid(), page, "Home");
        Assert.Equal("FORBIDDEN", (await Handler(false).HandleAsync(command, alice)).Code);
        Assert.Equal("INVALID_PAGE", (await Handler().HandleAsync(command with { CommandId = Guid.NewGuid(), Name = "  " }, alice)).Code);
        Assert.Equal("PAGE_NOT_FOUND", (await Handler().HandleAsync(command with { CommandId = Guid.NewGuid(), PageId = Guid.NewGuid() }, alice)).Code);
        Assert.Equal(0, (await Journal().ReadAsync(id))!.Revision);
        var first = await Handler().HandleAsync(command, alice);
        Assert.True(first.Accepted);
        Assert.Equal(first, await Handler().HandleAsync(command with { Name = "ignored" }, alice));
        Assert.Equal("Home", Assert.Single((await Journal().ReadAsync(id))!.Document.Pages).Name);
        Assert.Equal("Page", Assert.Single((await Journal().ReadAsync(id, 0)).State!.Document.Pages).Name);
        var query = new DocumentStructureQueries(new Authorization(), Journal(), new Profile());
        Assert.Equal("Home", Assert.Single((await query.QueryAsync(id, new("page", page), alice)).Response!.Items).Name);
        Assert.Equal("Page", Assert.Single((await query.QueryAsync(id, new("page", page, Revision: 0), alice)).Response!.Items).Name);
        var events = await Journal().ReadEventsAsync(id, 0);
        Assert.Equal("Home", Assert.IsType<PageRenamed>(Assert.Single(events.Events!).Payload).Name);
        Assert.True((await Undo()).Accepted);
        Assert.Equal("Page", Assert.Single((await Document()).Pages).Name);
        Assert.True((await Redo()).Accepted);
        Assert.Equal("Home", Assert.Single((await Document()).Pages).Name);
        Assert.True((await Handler().HandleAsync(new RenamePageCommand(id, Guid.NewGuid(), page, "Other"), bob)).Accepted);
        var revision = (await Journal().ReadAsync(id))!.Revision;
        Assert.Equal("UNDO_NOT_APPLICABLE", (await Undo()).Code);
        Assert.Equal(revision, (await Journal().ReadAsync(id))!.Revision);
    }

    [Fact]
    public async Task IndependentUserHistoriesPreserveOtherUsersPagesAndDeliverCompensationEvents()
    {
        await Seed();
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        await Handler().HandleAsync(new AddPageCommand(id, Guid.NewGuid(), a), alice);
        await Handler().HandleAsync(new AddPageCommand(id, Guid.NewGuid(), b), bob);
        Assert.True((await Undo()).Accepted);
        Assert.Contains((await Document()).Pages, p => p.Id == b);
        Assert.DoesNotContain((await Document()).Pages, p => p.Id == a);
        Assert.True((await Redo()).Accepted);
        Assert.True((await Undo(bob)).Accepted);
        var history = await new DocumentCommandHistoryReader(new Authorization(), Journal()).ReadAsync(id, alice);
        Assert.All(history.Entries!, entry => Assert.Equal("alice", entry.Result.ActorId));
        var events = await Journal().ReadEventsAsync(id, 0);
        Assert.Equal(new[] { "ADD_PAGE", "ADD_PAGE", "UNDO", "REDO", "UNDO" }, events.Events!.Select(e => e.Type));
        Assert.IsType<HistoryCompensated>(events.Events![2].Payload);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("screen")]
    [InlineData("node")]
    [InlineData("delete")]
    [InlineData("move")]
    public async Task StructuralCommandsRoundTripAcrossNewJournalInstances(string operation)
    {
        await Seed();
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        if (operation is "delete" or "move") { await Add(a); await Add(b, a); }
        var before = JsonSerializer.Serialize(await Document());
        var handler = Handler();
        var accepted = operation switch
        {
            "page" => await handler.HandleAsync(new AddPageCommand(id, Guid.NewGuid(), a), alice),
            "screen" => await handler.HandleAsync(new AddScreenCommand(id, Guid.NewGuid(), page, a, new(800, 600)), alice),
            "node" => await Add(a),
            "delete" => await handler.HandleAsync(new DeleteNodeCommand(id, Guid.NewGuid(), a), alice),
            _ => await handler.HandleAsync(new MoveNodeCommand(id, Guid.NewGuid(), b, a, screen, 0), alice)
        };
        Assert.True(accepted.Accepted);
        var after = JsonSerializer.Serialize(await Document());
        Assert.True((await Undo()).Accepted);
        Assert.Equal(before, JsonSerializer.Serialize(await Document()));
        Assert.True((await Redo()).Accepted);
        Assert.Equal(after, JsonSerializer.Serialize(await Document()));
    }

    [Fact]
    public async Task NamedCreationReplaysInOneRevisionAndUndoRedoPreservesNames()
    {
        await Seed();
        var namedPage = Guid.NewGuid();
        var namedScreen = Guid.NewGuid();
        var namedNode = Guid.NewGuid();
        var handler = Handler();
        Assert.Equal("INVALID_PAGE", (await handler.HandleAsync(new AddPageCommand(id, Guid.NewGuid(), namedPage, " "), alice)).Code);
        Assert.Equal(0, (await Journal().ReadAsync(id))!.Revision);

        var createPage = new AddPageCommand(id, Guid.NewGuid(), namedPage, "Prototype");
        var pageResult = await handler.HandleAsync(createPage, alice);
        Assert.True(pageResult.Accepted);
        Assert.Equal(1, pageResult.Revision);
        Assert.Equal(pageResult, await Handler().HandleAsync(createPage with { Name = "Ignored retry" }, alice));
        Assert.Equal("INVALID_SCREEN_NAME", (await Handler().HandleAsync(
            new AddScreenCommand(id, Guid.NewGuid(), namedPage, namedScreen, new(800, 600), ""), alice)).Code);
        var screenResult = await Handler().HandleAsync(new AddScreenCommand(id, Guid.NewGuid(), namedPage, namedScreen, new(800, 600), "Login"), alice);
        Assert.True(screenResult.Accepted);
        Assert.Equal(2, screenResult.Revision);
        Assert.Equal("INVALID_NODE_METADATA", (await Handler().HandleAsync(
            new AddNodeCommand(id, Guid.NewGuid(), namedScreen, namedNode, "container", Name: "bad\nname"), alice)).Code);
        var nodeResult = await Handler().HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), namedScreen, namedNode, "container", Name: "Card"), alice);
        Assert.True(nodeResult.Accepted);
        Assert.Equal(3, nodeResult.Revision);

        var state = await Document();
        Assert.Equal("Prototype", state.Pages.Single(p => p.Id == namedPage).Name);
        Assert.Equal("Login", state.Screens.Single(s => s.Id == namedScreen).Name);
        Assert.Equal("Card", state.Nodes.Single(n => n.Id == namedNode).Name);
        var events = (await Journal().ReadEventsAsync(id, 0)).Events!;
        Assert.Equal(3, events.Count);
        Assert.Equal("Prototype", Assert.IsType<PageAdded>(events[0].Payload).Name);
        Assert.Equal("Login", Assert.IsType<ScreenAdded>(events[1].Payload).Name);
        Assert.Equal("Card", Assert.IsType<NodeAdded>(events[2].Payload).Name);
        Assert.True((await Undo()).Accepted);
        Assert.DoesNotContain((await Document()).Nodes, n => n.Id == namedNode);
        Assert.True((await Redo()).Accepted);
        Assert.Equal("Card", (await Document()).Nodes.Single(n => n.Id == namedNode).Name);

        var duplicateId = Guid.NewGuid();
        var revision = (await Journal().ReadAsync(id))!.Revision;
        var duplicate = await Handler().HandleAsync(new DuplicateScreenCommand(id, Guid.NewGuid(), namedScreen, duplicateId, revision, "Login Error"), alice);
        Assert.True(duplicate.Accepted);
        Assert.Equal(revision + 1, duplicate.Revision);
        Assert.Equal("Login Error", (await Document()).Screens.Single(s => s.Id == duplicateId).Name);
        Assert.True((await Undo()).Accepted);
        Assert.DoesNotContain((await Document()).Screens, s => s.Id == duplicateId);
        Assert.True((await Redo()).Accepted);
        Assert.Equal("Login Error", (await Document()).Screens.Single(s => s.Id == duplicateId).Name);
    }

    [Fact]
    public async Task ForeignDescendantEditRejectsUndoWithoutRevisionOrHistoryMutationAndRetriesAreStable()
    {
        await Seed();
        var node = Guid.NewGuid(); await Add(node);
        await Add(Guid.NewGuid(), node, bob);
        var before = await Journal().ReadAsync(id);
        var command = new UndoDocumentCommand(id, Guid.NewGuid());
        var rejected = await Handler().HandleAsync(command, alice);
        Assert.Equal("UNDO_NOT_APPLICABLE", rejected.Code);
        Assert.False(string.IsNullOrWhiteSpace(rejected.Explanation));
        Assert.Equal(before!.Revision, (await Journal().ReadAsync(id))!.Revision);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await Journal().ReadAsync(id)));
        Assert.Equal(rejected, await Handler().HandleAsync(command, alice));
        Assert.Equal("ACTIVE", Assert.Single((await Journal().ReadHistoryAsync(id, alice.Id)).Entries!).Status);
    }

    [Fact]
    public async Task RedoChecksForeignChangesAndNewOwnActionDiscardsRedoChain()
    {
        await Seed(); var node = Guid.NewGuid();
        await Add(node); await Undo();
        await Add(Guid.NewGuid(), actor: bob);
        Assert.Contains((await Journal().ReadHistoryAsync(id, alice.Id)).Entries!, e => e.Status == "DISCARDED");
        var revision = (await Journal().ReadAsync(id))!.Revision;
        Assert.Equal("REDO_NOT_APPLICABLE", (await Redo()).Code);
        Assert.Equal(revision, (await Journal().ReadAsync(id))!.Revision);
        await Add(Guid.NewGuid());
        Assert.Equal("REDO_NOT_APPLICABLE", (await Redo()).Code);
        Assert.Contains((await Journal().ReadHistoryAsync(id, alice.Id)).Entries!, e => e.Status == "DISCARDED");
    }

    [Fact]
    public async Task SaveIsImmutableAndDoesNotConsumeUndoOrClearRedoAndRestoreIsCompensatedSafely()
    {
        await Seed(); var node = Guid.NewGuid(); await Add(node);
        var saved = await Handler().HandleAsync(new SaveDocumentCommand(id, Guid.NewGuid(), "version"), alice);
        await Undo();
        var emptySave = await Handler().HandleAsync(new SaveDocumentCommand(id, Guid.NewGuid()), alice);
        Assert.True((await Redo()).Accepted);
        await Handler().HandleAsync(new RestoreDocumentVersionCommand(id, Guid.NewGuid(), emptySave.VersionId!.Value), alice);
        Assert.Empty((await Document()).Nodes);
        Assert.True((await Undo()).Accepted);
        Assert.Single((await Document()).Nodes);
        Assert.True((await Redo()).Accepted);
        Assert.Empty((await Document()).Nodes);
        Assert.Single((await Journal().ReadVersionAsync(id, saved.VersionId!.Value)).Version!.Snapshot.Document.Nodes);
        Assert.Equal(2, (await Journal().ListVersionsAsync(id, 100, null)).Versions!.Count);
    }

    [Fact]
    public async Task DuplicateUndoRedoAndAuthorizationRemainStableAfterSnapshotRecovery()
    {
        await Seed();
        for (var i = 0; i < 33; i++) await Handler().HandleAsync(new AddPageCommand(id, Guid.NewGuid(), Guid.NewGuid()), alice);
        var undo = new UndoDocumentCommand(id, Guid.NewGuid());
        var result = await Handler().HandleAsync(undo, alice);
        Assert.Equal(result, await Handler().HandleAsync(undo, alice));
        Assert.Equal("FORBIDDEN", (await Handler(false).HandleAsync(undo, alice)).Code);
        var redo = new RedoDocumentCommand(id, Guid.NewGuid());
        var redone = await Handler().HandleAsync(redo, alice);
        Assert.Equal(redone, await Handler().HandleAsync(redo, alice));
        Assert.Equal(35, (await Journal().ReadAsync(id))!.Revision);
        Assert.Equal(34, (await Document()).Pages.Count);
        Assert.Equal("FORBIDDEN", (await new DocumentCommandHistoryReader(new Authorization(false), Journal()).ReadAsync(id, alice)).Code);
    }

    [Fact]
    public async Task MultipleUndoRedoStepsUseStackOrderAndForeignRestoreConflictIsRejected()
    {
        await Seed();
        var saved = await Handler().HandleAsync(new SaveDocumentCommand(id, Guid.NewGuid()), alice);
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        await Add(a); await Add(b, a);
        Assert.True((await Undo()).Accepted);
        Assert.True((await Undo()).Accepted);
        Assert.Empty((await Document()).Nodes);
        Assert.True((await Redo()).Accepted);
        Assert.True((await Redo()).Accepted);
        Assert.Equal(2, (await Document()).Nodes.Count);
        await Handler().HandleAsync(new RestoreDocumentVersionCommand(id, Guid.NewGuid(), saved.VersionId!.Value), alice);
        await Add(a, actor: bob);
        var before = JsonSerializer.Serialize(await Journal().ReadAsync(id));
        Assert.Equal("UNDO_NOT_APPLICABLE", (await Undo()).Code);
        Assert.Equal(before, JsonSerializer.Serialize(await Journal().ReadAsync(id)));
    }

    [Fact]
    public async Task RestoreCompensationPreservesExactCollectionAndChildOrder()
    {
        await Seed(); var a = Guid.NewGuid(); var b = Guid.NewGuid();
        await Add(a); await Add(b);
        var saved = await Handler().HandleAsync(new SaveDocumentCommand(id, Guid.NewGuid()), alice);
        await Handler().HandleAsync(new DeleteNodeCommand(id, Guid.NewGuid(), a), alice);
        await Add(a);
        var before = JsonSerializer.Serialize(await Document());
        await Handler().HandleAsync(new RestoreDocumentVersionCommand(id, Guid.NewGuid(), saved.VersionId!.Value), alice);
        var after = JsonSerializer.Serialize(await Document());
        Assert.True((await Undo()).Accepted);
        Assert.Equal(before, JsonSerializer.Serialize(await Document()));
        Assert.True((await Redo()).Accepted);
        Assert.Equal(after, JsonSerializer.Serialize(await Document()));
    }


    [Theory]
    [InlineData(DocumentCommandChannel.InternalBatch)]
    [InlineData(DocumentCommandChannel.HttpBatch)]
    [InlineData(DocumentCommandChannel.McpBatch)]
    public async Task RegisteredAddNodeProducesSameDocumentInSingleAndBatchModes(DocumentCommandChannel channel)
    {
        await Seed();
        var actor = alice with { Source = "MCP" };
        var node = Guid.NewGuid();
        var single = await Handler().HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, node, "leaf"), actor);
        Assert.True(single.Accepted);
        var expected = await Document();
        Assert.True((await Undo(actor)).Accepted);
        var before = (await Journal().ReadAsync(id))!.Revision;
        var batch = await new DocumentBatchExecutor(new Authorization(), Journal(), new Profile()).ExecuteAsync(
            id, Guid.NewGuid(), before, actor, async scope =>
            {
                var step = await scope.Handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, node, "leaf"), actor);
                Assert.True(step.Accepted);
                Assert.Equal(actor.Source, step.Source);
                return new BatchExecution(step.Code, new(BatchResultKind.CommandSequence));
            }, channel: channel);
        Assert.True(batch.Accepted);
        Assert.Equal(before + 1, batch.Revision);
        Assert.True(DocumentStructuralEquality.Equal(expected, await Document()));
    }

    [Fact]
    public async Task McpStagingPreservesActorSourceForPageRenameAndScreenVariant()
    {
        await Seed();
        var actor = alice with { Source = "MCP" };
        var variant = Guid.NewGuid();
        var result = await new DocumentBatchExecutor(new Authorization(), Journal(), new Profile()).ExecuteAsync(
            id, Guid.NewGuid(), 0, actor, async scope =>
            {
                var rename = await scope.Handler.HandleAsync(new RenamePageCommand(id, Guid.NewGuid(), page, "Renamed"), actor);
                var add = await scope.Handler.HandleAsync(new AddScreenVariantCommand(id, Guid.NewGuid(), screen, variant, "Variant"), actor);
                Assert.True(rename.Accepted);
                Assert.True(add.Accepted);
                Assert.Equal(actor.Source, rename.Source);
                Assert.Equal(actor.Source, add.Source);
                return new BatchExecution("ACCEPTED", new(BatchResultKind.Mcp));
            }, channel: DocumentCommandChannel.McpBatch);
        Assert.True(result.Accepted);
        Assert.Equal(1, result.Revision);
        Assert.Equal("Renamed", Assert.Single((await Document()).Pages).Name);
        Assert.Equal(variant, Assert.Single(Assert.Single((await Document()).Screens).Variants).Id);
    }

    [Fact]
    public async Task PersistenceFailureAfterStagingRollsBackEventAndReceiptAndAllowsRetry()
    {
        await Seed();
        var commandId = Guid.NewGuid();
        var node = Guid.NewGuid();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory, $"{id:N}.sqlite"), Pooling = false
            }.ToString());
        await connection.OpenAsync();
        using var sql = connection.CreateCommand();
        sql.CommandText = "CREATE TRIGGER inject_receipt_failure BEFORE INSERT ON results BEGIN SELECT RAISE(ABORT, 'injected receipt failure'); END;";
        await sql.ExecuteNonQueryAsync();
        async Task<BatchExecution> Apply(DocumentBatchScope scope)
        {
            var step = await scope.Handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, node, "leaf"), alice);
            Assert.True(step.Accepted);
            return new("ACCEPTED", new(BatchResultKind.CommandSequence));
        }
        var executor = new DocumentBatchExecutor(new Authorization(), Journal(), new Profile());
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => executor.ExecuteAsync(id, commandId, 0, alice, Apply));
        Assert.Equal(0, (await Journal().ReadAsync(id))!.Revision);
        Assert.Empty((await Document()).Nodes);
        Assert.Empty((await Journal().ReadEventsAsync(id, 0)).Events!);
        Assert.Null(await Journal().ReadResultAsync(id, commandId, alice));
        sql.CommandText = "DROP TRIGGER inject_receipt_failure;";
        await sql.ExecuteNonQueryAsync();
        var result = await new DocumentBatchExecutor(new Authorization(), Journal(), new Profile()).ExecuteAsync(id, commandId, 0, alice, Apply);
        Assert.True(result.Accepted);
        Assert.Equal(1, result.Revision);
        Assert.Equal(node, Assert.Single((await Document()).Nodes).Id);
    }

    [Fact]
    public async Task CommandIdIsDocumentWideAndCannotCommitTwoDifferentKinds()
    {
        await Seed();
        var commandId = Guid.NewGuid();
        var first = await Handler().HandleAsync(new RenameDocumentCommand(id, commandId, "First"), alice);
        Assert.True(first.Accepted);
        var duplicate = await Handler().HandleAsync(new RenamePageCommand(id, commandId, page, "Other"), alice);
        Assert.Equal(first, duplicate);
        var batch = await new DocumentBatchExecutor(new Authorization(), Journal(), new Profile()).ExecuteAsync(
            id, commandId, 1, alice, _ => throw new InvalidOperationException("Duplicate ID must not execute a second mutation."));
        Assert.Equal(first, batch);
        Assert.Equal(1, (await Journal().ReadAsync(id))!.Revision);
        Assert.Equal("Page", Assert.Single((await Document()).Pages).Name);
        Assert.Single((await Journal().ReadEventsAsync(id, 0)).Events!);
    }


    [Fact]
    public async Task EventStateMismatchIsRejectedBeforeDurableCommit()
    {
        await Seed();
        var commandId = Guid.NewGuid();
        var journal = Journal();
        await Assert.ThrowsAsync<InvalidOperationException>(() => journal.ExecuteAsync(id, commandId, (state, _, _) =>
        {
            var next = new DocumentState(state!.Document with { Name = "Accepted state" }, state.Revision + 1);
            var result = new CommandResult(id, commandId, "ACCEPTED", next.Revision, alice.Id, null, DateTimeOffset.UtcNow);
            return new DocumentChange(result, next, new DocumentRenamed("Inconsistent event"));
        }));
        Assert.Equal(0, (await Journal().ReadAsync(id))!.Revision);
        Assert.Equal("Document", (await Document()).Name);
        Assert.Empty((await Journal().ReadEventsAsync(id, 0)).Events!);
        Assert.Null(await Journal().ReadResultAsync(id, commandId, alice));
        Assert.True((await Handler().HandleAsync(new RenameDocumentCommand(id, commandId, "Retry"), alice)).Accepted);
        Assert.Equal("Retry", (await Document()).Name);
    }

    [Fact]
    public async Task ExceptionAfterSuccessfulStagedOperationLeavesNoDurableMutation()
    {
        await Seed();
        var commandId = Guid.NewGuid();
        var node = Guid.NewGuid();
        var executor = new DocumentBatchExecutor(new Authorization(), Journal(), new Profile());
        await Assert.ThrowsAsync<InvalidDataException>(() => executor.ExecuteAsync(id, commandId, 0, alice, async scope =>
        {
            Assert.True((await scope.Handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, node, "leaf"), alice)).Accepted);
            throw new InvalidDataException("Injected staging failure");
        }));
        Assert.Equal(0, (await Journal().ReadAsync(id))!.Revision);
        Assert.Empty((await Document()).Nodes);
        Assert.Empty((await Journal().ReadEventsAsync(id, 0)).Events!);
        Assert.Null(await Journal().ReadResultAsync(id, commandId, alice));
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
