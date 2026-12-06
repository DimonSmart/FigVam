using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using FigVam.Infrastructure.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Server.Tests;

public sealed class DocumentStateCacheTests : IDisposable
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"figvam-state-cache-{Guid.NewGuid():N}");
    private readonly DocumentActor owner = new("owner");

    [Fact]
    public async Task CurrentAndHistoricalReadersShareRecoveryWhenTheFirstReaderCancels()
    {
        using var profile = new PausingNodeProfile();
        var journal = new SqliteDocumentJournal(directory, profile);
        var documentId = Guid.NewGuid();
        var pageId = Guid.NewGuid();
        var screenId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        await journal.InitializeAsync(new(documentId, [new(pageId, [screenId])],
            [new(screenId, [nodeId], new(400, 300))], [new(nodeId, "Frame", [])]));
        var checksPerValidation = profile.ValidationCalls;
        profile.PauseRecovery = true;

        using var cancellation = new CancellationTokenSource();
        var first = journal.ReadAsync(documentId, cancellation.Token);
        try
        {
            await profile.Entered.Task.WaitAsync(TestTimeout);
            var concurrent = Enumerable.Range(0, 8).Select(_ => journal.ReadAsync(documentId, revision: 0)).ToArray();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TestTimeout));
            profile.Release.Set();

            var results = await Task.WhenAll(concurrent).WaitAsync(TestTimeout);
            var state = Assert.IsType<DocumentState>(results[0].State);
            var model = Assert.IsType<DocumentReadModel>(results[0].Model);
            Assert.All(results, result => Assert.Same(state, result.State));
            Assert.All(results, result => Assert.Same(model, result.Model));
            Assert.Same(state.Document.Nodes[0], model.NodesById[nodeId]);
            Assert.Same(model.NodesById[nodeId], Assert.Single(model.NodesByScreenId[screenId]).Node);
            Assert.Same(model, (await journal.ReadAsync(documentId, revision: null)).Model);
            Assert.Same(state, await journal.ReadAsync(documentId));
            Assert.Equal("EVENTS", (await journal.ReadEventsAsync(documentId, 0)).Code);
            Assert.True(checksPerValidation > 0);
            Assert.Equal(2 * checksPerValidation, profile.ValidationCalls);
        }
        finally { profile.Release.Set(); }
    }

    [Fact]
    public async Task ConcurrentReadersShareFailureAndTheNextReadRetries()
    {
        var cache = new DocumentStateCache();
        var id = Guid.NewGuid();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var failure = new InvalidDataException("recovery failed");
        var first = Task.Run(() => cache.GetOrRecover(id, 0, () =>
        {
            entered.SetResult();
            Assert.True(release.Wait(TestTimeout));
            throw failure;
        }));
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            var second = cache.GetOrRecover(id, 0, () => throw new InvalidOperationException("duplicate recovery"));
            release.Set();
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidDataException>(() => first));
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidDataException>(() => second));
            var recovered = await cache.GetOrRecover(id, 0, () => new(new(id, [], [], []), 0));
            Assert.NotNull(recovered);
            Assert.Same(recovered, await cache.GetOrRecover(id, 0, () => throw new InvalidOperationException("cache miss")));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task CacheEvictsLeastRecentlyReadEntriesAndDoesNotRetainOversizeStates()
    {
        var first = new DocumentState(new(Guid.NewGuid(), [], [], []), 0);
        var second = new DocumentState(new(Guid.NewGuid(), [], [], []), 0);
        var third = first with { Revision = 1 };
        var smallStateSize = JsonSerializer.SerializeToUtf8Bytes(first.Document).Length;
        var smallEntrySize = smallStateSize + new DocumentStateReadResult("OK", first).Model!.EstimatedIndexBytes;

        foreach (var cache in new[] { new DocumentStateCache(maxEntries: 2), new DocumentStateCache(maxEstimatedBytes: smallEntrySize * 2) })
        {
            Task<DocumentStateReadResult?> Read(DocumentState state) => cache.GetOrRecover(state.Document.Id, state.Revision, () => state);
            var oldest = await Read(first);
            var next = await Read(second);
            Assert.Same(oldest, await Read(first));
            var latest = await Read(third);
            Assert.Same(oldest, await Read(first));
            Assert.Same(latest, await Read(third));
            Assert.NotSame(next!.Model, (await Read(second))!.Model);
        }

        var smallCache = new DocumentStateCache(maxEstimatedBytes: smallStateSize);
        var readOnce = await smallCache.GetOrRecover(first.Document.Id, 0, () => first);
        var readAgain = await smallCache.GetOrRecover(first.Document.Id, 0, () => first);
        Assert.NotSame(readOnce!.Model, readAgain!.Model);
    }

    [Fact]
    public async Task ScreenQueriesKeepTreeOrderAndTheirOwnMembershipAcrossCommittedRevisions()
    {
        var profile = new VisualNodeProfile();
        var journal = new SqliteDocumentJournal(directory, profile);
        var commands = new DocumentCommandHandler(journal, journal, profile);
        var queries = new DocumentStructureQueries(journal, journal, profile);
        var id = Guid.NewGuid();
        var page = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var other = Guid.NewGuid();
        var first = Guid.NewGuid();
        var nested = Guid.NewGuid();
        var last = Guid.NewGuid();
        var dimensions = new ScreenDimensions(400, 300);
        Assert.True((await journal.CreateAsync(new(id), owner)).Accepted);
        Assert.True((await commands.HandleAsync(new AddPageCommand(id, Guid.NewGuid(), page), owner)).Accepted);
        Assert.True((await commands.HandleAsync(new AddScreenCommand(id, Guid.NewGuid(), page, screen, dimensions), owner)).Accepted);
        Assert.True((await commands.HandleAsync(new AddScreenCommand(id, Guid.NewGuid(), page, other, dimensions), owner)).Accepted);
        Assert.True((await commands.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, first, "Frame"), owner)).Accepted);
        Assert.True((await commands.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), first, nested, "Text"), owner)).Accepted);
        Assert.True((await commands.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, last, "Text"), owner)).Accepted);
        var before = await journal.ReadAsync(id, revision: null);
        var move = await commands.HandleAsync(new MoveNodeCommand(id, Guid.NewGuid(), nested, first, other, 0), owner);
        Assert.True(move.Accepted);
        var after = await journal.ReadAsync(id, revision: null);

        Assert.NotSame(before.Model, after.Model);
        Assert.Equal(first, before.Model!.ParentByNodeId[nested]);
        Assert.Equal(other, after.Model!.ParentByNodeId[nested]);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<Guid, NodeStructure>)after.Model.NodesById).Clear());
        var query = new StructureQuery("nodes", ScreenId: screen, Fields: "parentId", Limit: 1, Offset: 1);
        var tasks = new[]
        {
            queries.QueryAsync(id, query with { Revision = before.State!.Revision }, owner),
            queries.QueryAsync(id, query, owner),
            queries.QueryAsync(id, query with { Offset = 0, Limit = 100, MaxDepth = 1, Revision = before.State.Revision }, owner),
            queries.QueryAsync(id, query with { Offset = 0, ScreenId = other, Kind = "Text" }, owner)
        };
        var results = await Task.WhenAll(tasks).WaitAsync(TestTimeout);
        Assert.All(results, result => Assert.Equal("OK", result.Code));
        var historical = results[0].Response!;
        Assert.Equal(3, historical.Total);
        var historicalNode = Assert.Single(historical.Items);
        Assert.Equal(nested, historicalNode.Id);
        Assert.Equal(first, historicalNode.ParentId);
        Assert.Equal(2, results[1].Response!.Total);
        Assert.Equal(last, Assert.Single(results[1].Response!.Items).Id);
        Assert.Equal(new[] { first, last }, results[2].Response!.Items.Select(item => item.Id));
        var movedNode = Assert.Single(results[3].Response!.Items);
        Assert.Equal(nested, movedNode.Id);
        Assert.Equal(other, movedNode.ParentId);
        Assert.Same(before.Model, (await journal.ReadAsync(id, before.State.Revision)).Model);
        Assert.Same(after.Model, (await journal.ReadAsync(id, after.State!.Revision)).Model);
    }

    [Fact]
    public async Task ReadsObserveOnlyCommittedRevisionsAcrossJournalInstances()
    {
        var profile = new EmptyNodeProfile();
        var writer = new SqliteDocumentJournal(directory, profile);
        var reader = new SqliteDocumentJournal(directory, profile);
        var id = Guid.NewGuid();
        Assert.True((await writer.CreateAsync(new(id), owner)).Accepted);
        var initial = Assert.IsType<DocumentState>(await reader.ReadAsync(id));
        var pendingCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowCommit = new TaskCompletionSource<CommandResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commandId = Guid.NewGuid();
        int checks = 0;
        var batch = writer.ExecuteBatchAsync(id, commandId, state =>
        {
            var next = state!.Document with { Name = "Rolled back" };
            return Task.FromResult(new DocumentChange(new(id, commandId, "ACCEPTED", 1, owner.Id, null, DateTimeOffset.UtcNow),
                new(next, 1), new BatchApplied(DocumentPatch.Between(state.Document, next))));
        }, default, () =>
        {
            if (++checks == 1) return ValueTask.FromResult<CommandResult?>(null);
            pendingCommit.SetResult();
            return new(allowCommit.Task);
        });
        var rejected = new CommandResult(id, commandId, "FORBIDDEN", null, owner.Id, null, DateTimeOffset.UtcNow);
        try
        {
            await pendingCommit.Task.WaitAsync(TestTimeout);
            Assert.Same(initial, await reader.ReadAsync(id).WaitAsync(TestTimeout));
            Assert.Equal("INVALID_REVISION", (await reader.ReadAsync(id, 1).WaitAsync(TestTimeout)).Code);
        }
        finally
        {
            allowCommit.TrySetResult(rejected);
            await batch.WaitAsync(TestTimeout);
        }
        Assert.Equal(rejected, await batch);
        Assert.Same(initial, await reader.ReadAsync(id));
        Assert.Equal("INVALID_REVISION", (await reader.ReadAsync(id, 1)).Code);

        var handler = new DocumentCommandHandler(writer, writer, profile);
        Assert.True((await handler.HandleAsync(new RenameDocumentCommand(id, Guid.NewGuid(), "Committed"), owner)).Accepted);
        var current = Assert.IsType<DocumentState>(await reader.ReadAsync(id));
        Assert.Equal(1, current.Revision);
        Assert.Equal("Committed", current.Document.Name);
        Assert.Same(current, (await reader.ReadAsync(id, 1)).State);
        Assert.Same(initial, (await reader.ReadAsync(id, 0)).State);
        Assert.Equal("Document", initial.Document.Name);
    }

    [Fact]
    public async Task CachedStatesDoNotGrantAccessAfterMembershipChangesOrDeletion()
    {
        var profile = new EmptyNodeProfile();
        var reader = new SqliteDocumentJournal(directory, profile);
        var writer = new SqliteDocumentJournal(directory, profile);
        var queries = new DocumentStructureQueries(reader, reader, profile);
        var id = Guid.NewGuid();
        var viewer = new DocumentActor("viewer");
        Assert.True((await writer.CreateAsync(new(id), owner)).Accepted);
        Assert.True((await writer.SetMemberAsync(id, viewer.Id, DocumentRole.Viewer, owner)).Accepted);
        var historical = new StructureQuery("pages", Revision: 0);
        Assert.Equal("OK", (await queries.QueryAsync(id, historical, viewer)).Code);
        Assert.True((await writer.RemoveMemberAsync(id, viewer.Id, owner)).Accepted);
        Assert.Equal("FORBIDDEN", (await queries.QueryAsync(id, historical, viewer)).Code);
        Assert.Equal("OK", (await queries.QueryAsync(id, historical, owner)).Code);

        Assert.True((await writer.DeleteAsync(new(id, Guid.NewGuid(), 0), owner)).Accepted);
        Assert.Equal("FORBIDDEN", (await queries.QueryAsync(id, historical, owner)).Code);
        Assert.Equal("DOCUMENT_NOT_FOUND", (await reader.ReadAsync(id, 0)).Code);
        Assert.Null(await reader.ReadAsync(id));
    }

    [Fact]
    public async Task CommandsAndPreviewCannotMutateSharedDocumentCollections()
    {
        var profile = new VisualNodeProfile();
        var journal = new SqliteDocumentJournal(directory, profile);
        var id = Guid.NewGuid();
        var pageId = Guid.NewGuid();
        var screenId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        var guideId = Guid.NewGuid();
        await journal.InitializeAsync(new(id, [new(pageId, [screenId])],
            [new(screenId, [nodeId], new(400, 300)) { Guides = [new(guideId, "x", 100)] }],
            [new(nodeId, "NumericInput", [])]));
        var state = Assert.IsType<DocumentState>(await journal.ReadAsync(id));
        var page = Assert.Single(state.Document.Pages);
        var screen = Assert.Single(state.Document.Screens);
        Assert.Throws<NotSupportedException>(() => ((IList<Guid>)page.ScreenIds)[0] = Guid.NewGuid());
        Assert.Throws<NotSupportedException>(() => ((IList<ScreenGuide>)screen.Guides).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<NodeStructure>)state.Document.Nodes).Clear());
        var projection = PreviewTreeProjection.Expand(state.Document, screenId, profile, null, TokenTheme.Light, []);
        Assert.True(projection.Nodes.Count > state.Document.Nodes.Count);

        var commandId = Guid.NewGuid();
        var result = await journal.ExecuteAsync(id, commandId, (privateState, _, _) =>
        {
            Assert.Throws<NotSupportedException>(() => ((IList<Guid>)privateState!.Document.Pages[0].ScreenIds)[0] = Guid.NewGuid());
            return new(new(id, commandId, "FORBIDDEN", null, owner.Id, null, DateTimeOffset.UtcNow), null);
        });
        Assert.Equal("FORBIDDEN", result.Code);
        Assert.Same(state, await journal.ReadAsync(id));
        Assert.Equal(screenId, Assert.Single(page.ScreenIds));
        Assert.Equal(nodeId, Assert.Single(state.Document.Nodes).Id);
        Assert.Equal(guideId, Assert.Single(screen.Guides).Id);
    }

    [Fact]
    public async Task AssetBytesAreCheckedOnFirstRecoveryAndOnEveryDelivery()
    {
        var profile = new EmptyNodeProfile();
        var writer = new SqliteDocumentJournal(directory, profile);
        var reader = new SqliteDocumentJournal(directory, profile);
        var id = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var png = DocumentAssetTests.Png();
        Assert.True((await writer.CreateAsync(new(id), owner)).Accepted);
        var handler = new DocumentCommandHandler(writer, writer, profile);
        Assert.True((await handler.HandleAsync(new UploadDocumentAssetCommand(id, Guid.NewGuid(), assetId, "image/png", png), owner)).Accepted);

        void SetContent(byte[] bytes)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(directory, $"{id:N}.sqlite")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE asset_content SET content=$content";
            command.Parameters.AddWithValue("$content", bytes);
            command.ExecuteNonQuery();
        }

        SetContent([0]);
        Assert.Equal("REVISION_UNAVAILABLE", (await reader.ReadAsync(id, 1)).Code);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(id));
        SetContent(png);
        var state = Assert.IsType<DocumentState>(await reader.ReadAsync(id));
        var asset = Assert.Single(state.Document.Assets);
        Assert.Same(asset, (await reader.ReadAsync(id, 1)).Model!.AssetsById[assetId]);
        var assets = new DocumentAssets(reader, reader, reader, reader);
        Assert.Equal(png, (await assets.ReadAsync(id, assetId, owner, revision: 1)).Content!.Content);
        Assert.Equal(png, await reader.ReadAssetContentAsync(id, asset));
        SetContent([0]);
        Assert.Same(state, await reader.ReadAsync(id));
        Assert.Null(await reader.ReadAssetContentAsync(id, asset));
        Assert.Equal("ASSET_CONTENT_UNAVAILABLE", (await assets.ReadAsync(id, assetId, owner, revision: 1)).Code);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private sealed class PausingNodeProfile : INodeProfile, IDisposable
    {
        private readonly VisualNodeProfile profile = new();
        private int validationCalls;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new();
        public bool PauseRecovery { get; set; }
        public int ValidationCalls => Volatile.Read(ref validationCalls);
        public PortableUiProfileReference Identity => profile.Identity;
        public bool IsKnownKind(string kind)
        {
            Interlocked.Increment(ref validationCalls);
            if (PauseRecovery)
            {
                Entered.TrySetResult();
                Assert.True(Release.Wait(TestTimeout));
            }
            return profile.IsKnownKind(kind);
        }
        public bool CanContainChildren(string kind) => profile.CanContainChildren(kind);
        public NodePropertyDefinition? GetProperty(string kind, string property) => profile.GetProperty(kind, property);
        public bool SupportsPreviewEvent(string kind, PreviewEvent @event) => profile.SupportsPreviewEvent(kind, @event);
        public bool SupportsPreviewAction(PreviewAction action) => profile.SupportsPreviewAction(action);
        public bool SupportsDemoValue(string kind) => profile.SupportsDemoValue(kind);
        public void Dispose() => Release.Dispose();
    }
}
