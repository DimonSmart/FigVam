using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;
using FigVam.Server.Documents;
using Json.Schema;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed partial class NodeRepeaterTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "figvam-repeater-" + Guid.NewGuid());
    private readonly Guid doc = Guid.NewGuid(), owner = Guid.NewGuid(), template = Guid.NewGuid(), empty = Guid.NewGuid(), dataset = Guid.NewGuid(), screen = Guid.NewGuid();
    private readonly DocumentActor actor = new("owner");
    private sealed class Profile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool SupportsPreviewEvent(string kind, FigVam.Domain.Preview.PreviewEvent @event) => false;
        public bool SupportsPreviewAction(FigVam.Domain.Preview.PreviewAction action) => false;
        public bool SupportsDemoValue(string kind) => false;
        public bool IsKnownKind(string kind) => kind is "container" or "text";
        public bool CanContainChildren(string kind) => kind == "container";
        public NodePropertyDefinition? GetProperty(string kind, string property) => property switch {
            "text" or "text1" or "text2" or "text3" => new(NodePropertyType.String), "visible" => new(NodePropertyType.Boolean), "count" => new(NodePropertyType.Number), _ => null };
    }
    private sealed class Authorization(bool edit = true, bool read = true) : IDocumentAuthorization
    {
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken token) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor a, Guid id, CancellationToken ct) => ValueTask.FromResult(read);
        public ValueTask<bool> CanEditAsync(DocumentActor a, Guid id, CancellationToken ct) => ValueTask.FromResult(edit);
    }
    private SqliteDocumentJournal Journal() => new(directory, new Profile());
    private DocumentCommandHandler Handler(bool edit = true) => new(new Authorization(edit), Journal(), new Profile());
    private DocumentRepeaterQueries Queries(bool read = true) => new(new Authorization(read: read), Journal(), new Profile());
    private NodeRepeater Config() => new(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), template, empty,
        [new(template, "text", new([new DataProperty("person"), new DataProperty("name")], ExpectedType: DataExpectedType.String))]);
    private SetNodeRepeaterCommand Command(long revision = 0, NodeRepeater? config = null) => new(doc, Guid.NewGuid(), owner, revision, config ?? Config());
    private DocumentStructure Document(string fixture) => new(doc, [], [new(screen, [owner], new(800, 600))],
        [new(owner, "container", [template, empty]), new(template, "text", []), new(empty, "text", [])]) { Datasets = [new(dataset, "rows", fixture)] };
    private Task Seed(string fixture = "{\"rows\":[{\"person\":{\"name\":\"Alice\"}},{\"person\":{\"name\":\"Bob\"}}]}") => Journal().InitializeAsync(Document(fixture));

    [Fact]
    public void GroupHeadersUseRecordPaginationAndRejectInvalidTemplates()
    {
        var header = Guid.NewGuid();
        var original = Document("""{"rows":[{"id":"a","status":"Open","person":{"name":"Alice"}},{"id":"b","status":"Open","person":{"name":"Bob"}},{"id":"c","status":"Closed","person":{"name":"Carol"}}]}""");
        var document = original with { Nodes = original.Nodes.Select(n => n.Id == owner
            ? n with { ChildIds = [template, empty, header] } : n).Append(new NodeStructure(header, "text", [])).ToArray() };
        var config = Config() with { ItemKey = "id", GroupHeaderTemplateNodeId = header,
            View = new CollectionView { GroupBy = new([new DataProperty("status")], ExpectedType: DataExpectedType.String), PageSize = 1 } };
        var evaluator = new Profile();
        var node = document.Nodes.Single(n => n.Id == owner);
        var first = NodeRepeaterEvaluator.Evaluate(document, node, config, evaluator);
        Assert.Null(first.Diagnostic);
        Assert.Equal(2, first.Groups.Count);
        Assert.Equal("s:Open", first.Groups[0].Key);
        Assert.Equal(2, first.Groups[0].ItemCount);
        Assert.False(first.Groups[0].IsContinuation);
        Assert.Single(first.Groups[0].PageKeys);
        var second = NodeRepeaterEvaluator.Evaluate(document, node, config with { View = config.View with { PageIndex = 1 } }, evaluator);
        Assert.Null(second.Diagnostic);
        Assert.True(second.Groups[0].IsContinuation);
        Assert.Equal("s:b", Assert.Single(second.Groups[0].PageKeys));
        var collapsed = RepeaterCollectionInfo.From(owner, config, first, _ => false);
        Assert.Empty(collapsed.VisibleKeys);
        Assert.Single(collapsed.PageKeys);
        Assert.Equal(3, collapsed.FilteredCount);
        Assert.NotNull(NodeRepeaterEvaluator.Evaluate(document, node, config with { GroupHeaderTemplateNodeId = template }, evaluator).Diagnostic);
    }

    [Fact]
    public void LargeGroupedCollectionChargesSharedBudgetAndOnlyMaterializesCurrentPage()
    {
        var header = Guid.NewGuid();
        var original = Document(JsonSerializer.Serialize(new
        {
            rows = Enumerable.Range(0, DataBindingEvaluator.MaxRepeaterItems)
                .Select(i => new { id = i, status = "Group " + (i / 100), person = new { name = "Record " + i } })
        }));
        var document = original with { Nodes = original.Nodes.Select(n => n.Id == owner
            ? n with { ChildIds = [template, empty, header] } : n).Append(new NodeStructure(header, "text", [])).ToArray() };
        var config = Config() with { ItemKey = "id", GroupHeaderTemplateNodeId = header,
            View = new CollectionView { GroupBy = new([new DataProperty("status")], ExpectedType: DataExpectedType.String), PageSize = 25, PageIndex = 5 } };
        var node = document.Nodes.Single(n => n.Id == owner);
        var page = NodeRepeaterEvaluator.Evaluate(document, node, config, new Profile());
        Assert.Null(page.Diagnostic);
        Assert.Equal(DataBindingEvaluator.MaxRepeaterItems, page.FilteredCount);
        Assert.Equal(25, page.Items!.Count);
        Assert.Equal(10, page.Groups.Count);
        Assert.Single(page.Groups, group => group.PageKeys.Count > 0);
        Assert.True(page.Groups[1].IsContinuation);
        Assert.InRange(page.Work, 1, (long)DataBindingEvaluator.MaxRepeaterWork);
        var limited = NodeRepeaterEvaluator.Evaluate(document, node, config, new Profile(), budget: 100);
        Assert.Equal("DATA_REPEATER_LIMIT", limited.Diagnostic!.Code);
    }

    [Theory]
    [InlineData("{\"rows\":[]}", 0)]
    [InlineData("{\"rows\":[{\"person\":{\"name\":\"Alice\"}}]}", 1)]
    [InlineData("{\"rows\":[{\"person\":{\"name\":\"Alice\"}},{\"person\":{\"name\":\"Bob\"}}]}", 2)]
    public async Task ZeroOneManyAreStableAndRevisionAware(string fixture, int count)
    {
        await Seed(fixture); var command = Command(); var accepted = await Handler().HandleAsync(command, actor);
        Assert.True(accepted.Accepted);
        Assert.Equal(accepted, await Handler().HandleAsync(command with { ExpectedRevision = 999, Repeater = null }, actor));
        var evaluated = (await Queries().EvaluateAsync(doc, owner, 1, 0, 100, actor)).Response!;
        Assert.Equal(count, evaluated.Total); Assert.Null(evaluated.Diagnostic);
        Assert.Equal(count == 0 ? empty : (Guid?)null, evaluated.EmptyViewNodeId);
        if (count > 0) Assert.Equal(new NodeStringValue("Alice"), Assert.Single(evaluated.Items[0]).Value);
        if (count > 1) Assert.Equal(new NodeStringValue("Bob"), Assert.Single(evaluated.Items[1]).Value);
        Assert.Equal("REPEATER_NOT_FOUND", (await Queries().EvaluateAsync(doc, owner, 0, 0, 100, actor)).Code);
        Assert.Single((await Journal().ReadAsync(doc))!.Document.Nodes, n => n.Repeater is not null);
        var replay = Assert.Single((await Journal().ReadEventsAsync(doc, 0)).Events!);
        Assert.Equal("SET_NODE_REPEATER", replay.Type); Assert.IsType<NodeRepeaterSet>(replay.Payload);
        Assert.True((await Handler().HandleAsync(new SetNodeRepeaterCommand(doc, Guid.NewGuid(), owner, 1, null), actor)).Accepted);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), actor)).Accepted);
        Assert.Equal(count, (await Queries().EvaluateAsync(doc, owner, null, 0, 100, actor)).Response!.Total);
        Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), actor)).Accepted);
        Assert.Equal("REPEATER_NOT_FOUND", (await Queries().EvaluateAsync(doc, owner, null, 0, 100, actor)).Code);
        Assert.Equal(count, (await Queries().EvaluateAsync(doc, owner, 1, 0, 1, actor)).Response!.Total);
        Assert.Equal("repeater", Assert.Single(Assert.Single((await new DocumentRevisionDiff(new Authorization(), Journal()).CompareAsync(doc, 0, 1, 0, 10, actor)).Response!.Items).ChangedProperties));
    }

    [Theory]
    [InlineData("{}", "DATA_MISSING_VALUE")]
    [InlineData("{\"rows\":0}", "DATA_INCOMPATIBLE_TYPE")]
    [InlineData("{\"rows\":[{}]}", "DATA_MISSING_VALUE")]
    [InlineData("{\"rows\":[{\"person\":{\"name\":7}}]}", "DATA_INCOMPATIBLE_TYPE")]
    public async Task InvalidFixtureFieldsRejectConfigurationAndLaterReportDiagnostics(string fixture, string code)
    {
        await Seed(fixture); var rejected = await Handler().HandleAsync(Command(), actor);
        Assert.Equal(code, rejected.Code); Assert.Equal(0, (await Journal().ReadAsync(doc))!.Revision);
        Assert.True((await Handler().HandleAsync(new ReplaceDatasetFixtureCommand(doc, Guid.NewGuid(), dataset, 0, "{\"rows\":[]}"), actor)).Accepted);
        Assert.True((await Handler().HandleAsync(Command(1), actor)).Accepted);
        Assert.True((await Handler().HandleAsync(new ReplaceDatasetFixtureCommand(doc, Guid.NewGuid(), dataset, 2, fixture), actor)).Accepted);
        var evaluation = (await Queries().EvaluateAsync(doc, owner, null, 0, 10, actor)).Response!;
        if (evaluation.Diagnostic is { } fatal)
        {
            Assert.Equal(code, fatal.Code);
            Assert.Empty(evaluation.Items);
        }
        else
        {
            Assert.Equal(code, Assert.Single(evaluation.ItemDiagnostics).Code);
            Assert.Empty(Assert.Single(evaluation.Items));
            Assert.Equal(1, evaluation.Total);
        }
        var diagnostics = (await new DocumentDiagnostics(new Authorization(), Journal(), new Profile()).ReadAsync(doc, screen, null, 0, 100, actor)).Response!;
        Assert.Contains(diagnostics.Items, d => d.Code == code && d.ReferenceId == dataset);
    }

    [Fact]
    public async Task InvalidConfigurationPermissionsAndReferencesNeverChangeRevision()
    {
        await Seed(); var config = Config();
        var invalid = new[] {
            (config with { DatasetId = Guid.NewGuid() }, "DATASET_NOT_FOUND"),
            (config with { TemplateNodeId = empty }, "INVALID_REPEATER"),
            (config with { EmptyViewNodeId = owner }, "INVALID_REPEATER"),
            (config with { Items = new([], ExpectedType: DataExpectedType.Object) }, "INVALID_REPEATER"),
            (config with { Bindings = [new(empty, "text", new([], ExpectedType: DataExpectedType.String))] }, "INVALID_REPEATER"),
            (config with { Bindings = [config.Bindings[0], config.Bindings[0]] }, "INVALID_REPEATER"),
            (config with { Bindings = [new(template, "visible", config.Bindings[0].Binding)] }, "INVALID_PROPERTY_TYPE"),
            (config with { Bindings = [new(template, "text", new([new DataIndex(-1)], ExpectedType: DataExpectedType.String))] }, "INVALID_DATA_BINDING") };
        foreach (var (configuration, code) in invalid) { var command = Command(config: configuration); var result = await Handler().HandleAsync(command, actor); Assert.Equal(code, result.Code); Assert.Equal(result, await Handler().HandleAsync(command with { Repeater = Config() }, actor)); }
        Assert.Equal("FORBIDDEN", (await Handler(false).HandleAsync(Command(), actor)).Code);
        Assert.Equal("FORBIDDEN", (await Queries(false).EvaluateAsync(doc, owner, 0, 0, 1, actor)).Code);
        Assert.Equal("REVISION_CONFLICT", (await Handler().HandleAsync(Command(9), actor)).Code);
        Assert.Equal(0, (await Journal().ReadAsync(doc))!.Revision);
        var unverified = new DocumentCommandHandler(new Authorization(), Journal(), new EmptyNodeProfile());
        Assert.False((await unverified.HandleAsync(Command(), actor)).Accepted);
    }

    [Fact]
    public async Task UsedStructuralElementsDatasetsAndHistoryAreProtected()
    {
        await Seed(); Assert.True((await Handler().HandleAsync(Command(), actor)).Accepted);
        Assert.Equal("DATASET_IN_USE", (await Handler().HandleAsync(new DeleteDatasetCommand(doc, Guid.NewGuid(), dataset, 1), actor)).Code);
        Assert.Equal("INVALID_REPEATER", (await Handler().HandleAsync(new DeleteNodeCommand(doc, Guid.NewGuid(), template), actor)).Code);
        Assert.Equal("INVALID_REPEATER", (await Handler().HandleAsync(new MoveNodeCommand(doc, Guid.NewGuid(), template, owner, screen, 0), actor)).Code);
        Assert.Equal("INVALID_REPEATER", (await Handler().HandleAsync(new BindNodeDataCommand(doc, Guid.NewGuid(), template, "text", new(dataset, new([new DataProperty("rows"), new DataIndex(0), new DataProperty("person"), new DataProperty("name")], ExpectedType: DataExpectedType.String))), actor)).Code);
        Assert.True((await Handler().HandleAsync(new DeleteNodeCommand(doc, Guid.NewGuid(), owner), actor)).Accepted);
        var other = new DocumentActor("other");
        Assert.True((await Handler().HandleAsync(new DeleteDatasetCommand(doc, Guid.NewGuid(), dataset, 2), other)).Accepted);
        Assert.Equal("UNDO_NOT_APPLICABLE", (await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), actor)).Code);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), other)).Accepted);
        Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), actor)).Accepted);
        Assert.Equal(2, (await Queries().EvaluateAsync(doc, owner, null, 0, 1, actor)).Response!.Total);
    }

    [Fact]
    public void NestedRepeaterUsesParentItemAndScopesDuplicateChildKeys()
    {
        var card = Guid.NewGuid(); var noCards = Guid.NewGuid();
        var outer = Config() with { Bindings = [], ItemKey = "id" };
        var inner = new NodeRepeater(dataset, new([new DataProperty("cards")], ExpectedType: DataExpectedType.Array), card, noCards,
            [new(card, "text", new([new DataProperty("name")], ExpectedType: DataExpectedType.String))])
            { ItemKey = "id", UseParentItem = true };
        var document = Document("""{"rows":[{"id":"a","cards":[{"id":1,"name":"Alpha"}]},{"id":"b","cards":[{"id":1,"name":"Beta"}]}]}""");
        document = document with { Nodes = [
            document.Nodes[0] with { Repeater = outer },
            new(template, "container", [card, noCards]) { Repeater = inner },
            document.Nodes[2], new(card, "text", []), new(noCards, "text", [])] };
        var diagnostics = new List<FigVam.Domain.Layout.LayoutDiagnostic>();
        var contexts = new Dictionary<Guid, RepeaterItemContext>();
        var expanded = FigVam.Domain.Layout.PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, diagnostics,
            new FigVam.Domain.Layout.PreviewProjectionOptions {
            RuntimeOccurrence = (_, _, _) => { },
            RuntimeItem = (id, context) => contexts[id] = context
        });
        Assert.Empty(diagnostics);
        var rows = expanded.Nodes.Single(n => n.Id == owner).ChildIds;
        Assert.Equal(2, rows.Count);
        var cards = rows.Select(id => expanded.Nodes.Single(n => n.Id == id).ChildIds.Single()).ToArray();
        Assert.NotEqual(cards[0], cards[1]);
        Assert.Equal(new[] { "s:a", "s:b" }, cards.Select(id => contexts[id].Parent!.Key));
        Assert.Equal(new[] { "Alpha", "Beta" }, cards.Select(id => Assert.IsType<NodeStringValue>(expanded.Nodes.Single(n => n.Id == id).Properties["text"]).Value));
        Assert.Equal(5, document.Nodes.Count);
    }

    [Fact]
    public void RuntimeIndexProjectsTheSameBoundRecordOccurrencesAsLayout()
    {
        var config = Config() with { ItemKey = "id" };
        var document = Document("""{"rows":[{"id":101,"person":{"name":"Alice"}},{"id":102,"person":{"name":"Bob"}}]}""");
        document = document with { Nodes = document.Nodes.Select(n => n.Id == owner ? n with { Repeater = config } : n).ToArray() };
        var diagnostics = new List<FigVam.Domain.Layout.LayoutDiagnostic>();
        var runtimeSources = new Dictionary<Guid, Guid>();
        var runtime = FigVam.Domain.Layout.PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, diagnostics,
            new FigVam.Domain.Layout.PreviewProjectionOptions {
            RuntimeOccurrence = (_, source, id) => runtimeSources[id] = source
        });
        var layout = FigVam.Domain.Layout.PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, diagnostics);
        Assert.Empty(diagnostics);
        var ids = layout.Nodes.Single(n => n.Id == owner).ChildIds;
        Assert.Equal(ids, runtime.Nodes.Single(n => n.Id == owner).ChildIds);
        Assert.DoesNotContain(runtime.Nodes, n => n.Id == template || n.Id == empty);
        Assert.All(ids, id =>
        {
            Assert.Equal(template, runtimeSources[id]);
            Assert.Equal(layout.Nodes.Single(n => n.Id == id).Properties["text"], runtime.Nodes.Single(n => n.Id == id).Properties["text"]);
        });
        Assert.Equal(3, document.Nodes.Count);
    }

    [Fact]
    public void KeyedOccurrencesFollowRecordsAcrossReorder()
    {
        var config = Config() with { ItemKey = "id" };
        var first = Document("""{"rows":[{"id":101,"person":{"name":"Alice"}},{"id":102,"person":{"name":"Bob"}}]}""");
        var second = Document("""{"rows":[{"id":102,"person":{"name":"Bob"}},{"id":101,"person":{"name":"Alice"}}]}""");
        Guid[] Project(DocumentStructure document)
        {
            document = document with { Nodes = document.Nodes.Select(n => n.Id == owner ? n with { Repeater = config } : n).ToArray() };
            var diagnostics = new List<FigVam.Domain.Layout.LayoutDiagnostic>();
            var projected = FigVam.Domain.Layout.PreviewTreeProjection.Expand(document, screen, new Profile(), null,
                default, diagnostics);
            Assert.Empty(diagnostics);
            return projected.Nodes.Single(n => n.Id == owner).ChildIds.ToArray();
        }
        var original = Project(first);
        Assert.Equal(original.Reverse(), Project(second));
        Assert.NotEqual(original[0], original[1]);
    }

    [Theory]
    [InlineData("[{\"id\":1},{\"id\":1.0}]", "DUPLICATE_ITEM_KEY")]
    [InlineData("[{\"id\":\"a\"},{\"id\":\"a\"}]", "DUPLICATE_ITEM_KEY")]
    [InlineData("[{\"id\":null}]", "INVALID_ITEM_KEY")]
    [InlineData("[{\"id\":true}]", "INVALID_ITEM_KEY")]
    [InlineData("[{\"id\":\"\"}]", "INVALID_ITEM_KEY")]
    [InlineData("[{}]", "INVALID_ITEM_KEY")]
    public void KeyErrorsAreExplicit(string rows, string code)
    {
        var document = Document("{\"rows\":" + rows + "}");
        var config = Config() with { ItemKey = "id", Bindings = [] };
        Assert.Equal(code, NodeRepeaterEvaluator.Evaluate(document, document.Nodes[0], config, new Profile()).Diagnostic!.Code);
    }

    [Fact]
    public async Task KeyDiscoveryRespectsPaginationAndPreservesKeyTypes()
    {
        await Seed("""{"rows":[{"id":1},{"id":"1"}]}""");
        Assert.True((await Handler().HandleAsync(Command(config: Config() with { ItemKey = "id", Bindings = [] }), actor)).Accepted);
        var page = (await Queries().EvaluateAsync(doc, owner, 1, 1, 1, actor)).Response!;
        Assert.Equal(2, page.Total);
        Assert.Equal("s:1", Assert.Single(page.ItemKeys));
    }

    [Fact]
    public void CollectionViewFiltersSearchesSortsGroupsAndPagesWithoutMutatingFixture()
    {
        const string fixture = """{"rows":[{"id":1,"name":"Alpha","active":true,"group":"A"},{"id":2,"name":"Beta","active":false,"group":"B"},{"id":3,"name":"Alfred","active":true,"group":"B"},{"id":4,"name":"Alfred","active":true,"group":"A"}]}""";
        var document = Document(fixture);
        var name = new DataBinding([new DataProperty("name")], ExpectedType: DataExpectedType.String);
        var config = Config() with { ItemKey = "id", Bindings = [], View = new()
        {
            Filter = new FigVam.Domain.Preview.BehaviorItemReference(new([new DataProperty("active")], ExpectedType: DataExpectedType.Boolean)),
            SearchText = "AL", SearchFields = [name], Sort = [new(name)],
            GroupBy = new([new DataProperty("group")], ExpectedType: DataExpectedType.String),
            PageSize = 2
        }};
        var result = NodeRepeaterEvaluator.Evaluate(document, document.Nodes[0], config, new Profile());
        Assert.Null(result.Diagnostic);
        Assert.Equal(4, result.SourceCount);
        Assert.Equal(3, result.FilteredCount);
        Assert.Equal(new[] { "n:3", "n:4" }, result.ItemKeys);
        Assert.Equal(new[] { "s:B", "s:A" }, result.ItemContexts.Select(i => i.GroupKey));
        var page2 = NodeRepeaterEvaluator.Evaluate(document, document.Nodes[0], config with { View = config.View with { PageIndex = 1 } }, new Profile());
        Assert.Equal("n:1", Assert.Single(page2.ItemKeys));
        Assert.Equal(2, Assert.Single(page2.ItemContexts).Index);
        Assert.Equal(3, Assert.Single(page2.ItemContexts).Count);
        Assert.Equal(fixture, document.Datasets.Single().FixtureJson);
        Assert.Equal("INVALID_ITEM_KEY", NodeRepeaterEvaluator.Evaluate(document, document.Nodes[0], config with { ItemKey = null }, new Profile()).Diagnostic!.Code);
    }

    [Fact]
    public void SharedBudgetCoversExpansionPathsAndOwnership()
    {
        var config = Config() with { Bindings = [] };
        var document = Document("{\"rows\":[{},{}]}"); var node = document.Nodes[0];
        var chain = Enumerable.Range(0, 6000).Select(_ => Guid.NewGuid()).ToArray();
        document = document with { Nodes = [node, new(template, "container", [chain[0]]), document.Nodes[2], .. chain.Select((id, i) => new NodeStructure(id, "container", i == chain.Length - 1 ? [] : [chain[i + 1]]))] };
        Assert.Equal("DATA_REPEATER_LIMIT", NodeRepeaterEvaluator.Evaluate(document, node, config, new Profile()).Diagnostic!.Code);
        var shared = Document("{\"rows\":[]}"); shared = shared with { Screens = [new(screen, [owner, template], new(800, 600))] };
        Assert.Equal("INVALID_REPEATER", NodeRepeaterEvaluator.Validate(shared, shared.Nodes[0], config, new Profile())!.Code);
        var cycle = Document("{\"rows\":[]}"); cycle = cycle with { Nodes = cycle.Nodes.Select(n => n.Id == template ? n with { ChildIds = [owner] } : n).ToArray() };
        Assert.Equal("INVALID_REPEATER", NodeRepeaterEvaluator.Validate(cycle, cycle.Nodes[0], config, new Profile())!.Code);
    }

    [Fact]
    public async Task PathBudgetAndItemLimitRejectBeforeCommitAndSnapshotsRecover()
    {
        var fixture = JsonSerializer.Serialize(new { rows = Enumerable.Range(0, 1000).Select(_ => new { person = new { name = "x" } }) });
        await Seed(fixture);
        var config = Config();
        config = config with { Bindings = new[] { "text", "text1", "text2", "text3" }.Select(p => config.Bindings[0] with { Property = p }).ToArray() };
        Assert.Equal("DATA_REPEATER_LIMIT", (await Handler().HandleAsync(Command(config: config), actor)).Code);
        Assert.Equal(0, (await Journal().ReadAsync(doc))!.Revision);
        Assert.True((await Handler().HandleAsync(new ReplaceDatasetFixtureCommand(doc, Guid.NewGuid(), dataset, 0, "{\"rows\":[" + string.Join(',', Enumerable.Repeat("{}", 1001)) + "]}"), actor)).Accepted);
        Assert.Equal("DATA_REPEATER_LIMIT", (await Handler().HandleAsync(Command(1, Config() with { Bindings = [] }), actor)).Code);
        Assert.True((await Handler().HandleAsync(new ReplaceDatasetFixtureCommand(doc, Guid.NewGuid(), dataset, 1, "{\"rows\":[]}"), actor)).Accepted);
        for (var revision = 2; revision < 36; revision++) Assert.True((await Handler().HandleAsync(Command(revision), actor)).Accepted);
        Assert.Null((await Queries().EvaluateAsync(doc, owner, 36, 0, 1, actor)).Response!.Diagnostic);
        Assert.Null((await Queries().EvaluateAsync(doc, owner, 3, 0, 1, actor)).Response!.Diagnostic);
        var structure = (await new DocumentStructureQueries(new Authorization(), Journal(), new Profile()).QueryAsync(doc, new("nodes", ObjectId: owner, Fields: "repeater", Revision: 3), actor)).Response!;
        Assert.NotNull(Assert.Single(structure.Items, item => item.Id == owner).Repeater);
    }

    [Fact]
    public async Task PublishedHttpSchemasAndPermissionsAreConsistent()
    {
        using var key = RSA.Create(2048); var config = Production(key); config["Storage__Directory"] = directory;
        await using var server = new ServerProcess(config); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient(); client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        var request = new SetNodeRepeaterRequest { CommandId = Guid.NewGuid(), NodeId = owner, ExpectedRevision = 0, Repeater = Config() };
        var schema = JsonNode.Parse(await client.GetStringAsync("/api/v1/schemas/SetNodeRepeaterRequest.json"))!; schema["$id"] = "urn:test:" + Guid.NewGuid();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.True(JsonSchema.FromText(schema.ToJsonString()).EvaluateNode(JsonSerializer.SerializeToNode(request, options)!).IsValid);
        Assert.IsType<DataProperty>(JsonSerializer.Deserialize<SetNodeRepeaterRequest>(JsonSerializer.Serialize(request, options), options)!.Repeater!.Items.Path[0]);
        var openapi = await client.GetStringAsync("/openapi/v1.json"); Assert.Contains("/commands/set-node-repeater", openapi); Assert.Contains("/nodes/{nodeId}/repeater", openapi);
        Assert.Contains("templateNodes", openapi); Assert.Contains("emptyViewNodes", openapi);
        var componentDocument = ComponentDocument("{\"rows\":[{}]}");
        var resolved = NodeRepeaterEvaluator.Evaluate(componentDocument, componentDocument.Nodes[0], Config() with { Bindings = [] }, new Profile());
        var response = new RepeaterEvaluationResponse(doc, 1, owner, null, resolved.Items!, 0, 100, 1, null) { TemplateNodes = resolved.TemplateNodes };
        var responseSchema = JsonNode.Parse(await client.GetStringAsync("/api/v1/schemas/RepeaterEvaluationResponse.json"))!;
        responseSchema["$id"] = "urn:test:" + Guid.NewGuid();
        Assert.True(JsonSchema.FromText(responseSchema.ToJsonString()).EvaluateNode(JsonSerializer.SerializeToNode(response, options)!).IsValid);
        Assert.Equal(200, (int)(await client.GetAsync("/api/v1/schemas/ExpandedRepeaterNode.json")).StatusCode);
        Assert.Equal(404, (int)(await client.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/set-node-repeater", request)).StatusCode);
        Assert.Equal(404, (int)(await client.GetAsync($"/api/v1/documents/{doc}/nodes/{owner}/repeater")).StatusCode);
        Assert.Equal(400, (int)(await client.GetAsync($"/api/v1/documents/{doc}/nodes/{owner}/repeater?unexpected=1")).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync($"/api/v1/documents/{doc}/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "viewer"));
        Assert.Equal(403, (int)(await client.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/set-node-repeater", request)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "stranger"));
        Assert.Equal(403, (int)(await client.GetAsync($"/api/v1/documents/{doc}/nodes/{owner}/repeater")).StatusCode);
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
