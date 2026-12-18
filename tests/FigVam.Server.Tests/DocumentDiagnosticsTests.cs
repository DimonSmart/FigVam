using System.Collections.Immutable;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Server.Documents;
using Json.Schema;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class DocumentDiagnosticsTests
{
    private sealed class Access : IDocumentAuthorization
    {
        public bool Enabled { get; set; } = true;
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken token) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(Enabled && actor.Id == "reader");
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
    }
    private sealed class Reader(DocumentStructure document) : IDocumentStateReader
    {
        public int Calls;
        public Task<DocumentStateReadResult> ReadAsync(Guid id, long? revision, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(revision is null or 2 ? new DocumentStateReadResult("OK", new(document, 2)) : new DocumentStateReadResult("REVISION_UNAVAILABLE"));
        }
    }

    private sealed class RevisionReader(params DocumentStateReadResult[] revisions) : IDocumentStateReader
    {
        public DocumentStateReadResult[] Revisions { get; set; } = revisions;

        public Task<DocumentStateReadResult> ReadAsync(Guid id, long? revision, CancellationToken ct = default)
        {
            var read = revision is null ? Revisions.LastOrDefault() :
                Revisions.FirstOrDefault(item => item.State!.Revision == revision);
            return Task.FromResult(read ?? new(Revisions.Length == 0 ? "DOCUMENT_NOT_FOUND" : "REVISION_UNAVAILABLE"));
        }
    }

    private sealed class CountingProfile : INodeProfile
    {
        private readonly VisualNodeProfile profile = new();
        private int resolutions;
        public int Resolutions => Volatile.Read(ref resolutions);
        public Action? BeforeFirstResolution { get; init; }
        public PortableUiProfileReference Identity
        {
            get
            {
                if (Interlocked.Increment(ref resolutions) == 1) BeforeFirstResolution?.Invoke();
                return profile.Identity;
            }
        }
        public IReadOnlyList<NodeKindDefinition> Kinds => profile.Kinds;
        public bool SupportsPreviewEvent(string kind, PreviewEvent @event) => profile.SupportsPreviewEvent(kind, @event);
        public bool SupportsPreviewAction(PreviewAction action) => profile.SupportsPreviewAction(action);
        public bool SupportsDemoValue(string kind) => profile.SupportsDemoValue(kind);
        public NodePropertyDefinition? GetProperty(string kind, string property) => profile.GetProperty(kind, property);
        public bool IsKnownKind(string kind) => profile.IsKnownKind(kind);
        public bool CanContainChildren(string kind) => profile.CanContainChildren(kind);
    }

    private sealed class DiagnosticDocument
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Guid FirstScreen { get; } = Guid.NewGuid();
        public Guid SecondScreen { get; } = Guid.NewGuid();
        public Guid Text { get; } = Guid.NewGuid();
        public Guid Repeater { get; } = Guid.NewGuid();
        public Guid Dataset { get; } = Guid.NewGuid();

        public DocumentStateReadResult Revision(long revision, string fixture, string datasetName = "Rows", bool itemBinding = false)
        {
            var template = Guid.NewGuid();
            var empty = Guid.NewGuid();
            var document = new DocumentStructure(Id, [],
                [new(FirstScreen, [Text], new(800, 600)), new(SecondScreen, [Repeater], new(800, 600))],
                [
                    new(Text, "Text", [])
                    {
                        Name = "Bound title",
                        DataBindings = ImmutableSortedDictionary<string, NodeDataBinding>.Empty.Add("text",
                            new(Dataset, new([new DataProperty("title")], ExpectedType: DataExpectedType.String)))
                    },
                    new(Repeater, "Frame", [template, empty])
                    {
                        Name = "Audit repeater",
                        Repeater = new(Dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), template, empty,
                            itemBinding ? [new(template, "text", new([new DataProperty("nested.name"), new DataIndex(0)], ExpectedType: DataExpectedType.String))] : [])
                    },
                    new(template, "Text", []),
                    new(empty, "Text", [])
                ]) { Datasets = [new(Dataset, datasetName, fixture)] };
            Assert.Empty(DocumentStructureValidator.Validate(document, new VisualNodeProfile()));
            return DocumentStateReadResult.FromValidatedImmutableRevision(new(document, revision));
        }
    }
    [Fact]
    public async Task MapsScopesAndPagesDiagnosticsAtSelectedRevision()
    {
        var doc = Guid.NewGuid(); var s1 = Guid.NewGuid(); var s2 = Guid.NewGuid();
        var nodes = Enumerable.Range(0, 105).Select(_ => new NodeStructure(Guid.NewGuid(), "Unverified", [])).ToArray();
        var structure = new DocumentStructure(doc, [], [new(s1, nodes.Take(104).Select(n => n.Id).ToArray(), new(800, 600)), new(s2, [nodes[104].Id], new(800, 600))], nodes);
        var reader = new Reader(structure); var service = new DocumentDiagnostics(new Access(), reader, new EmptyNodeProfile());
        var all = (await service.ReadAsync(doc, null, 2, 0, 100, new("reader"))).Response!;
        Assert.Equal(2, all.Revision); Assert.Equal(105, all.Total); Assert.Equal(100, all.Items.Count);
        Assert.All(all.Items, item => { Assert.Equal("unknown-node-kind", item.Code); Assert.Contains("/nodes/", item.Path); });
        var scope = (await service.ReadAsync(doc, s2, null, 0, 10, new("reader"))).Response!;
        Assert.Equal(2, scope.Revision); Assert.Equal(1, scope.Total); Assert.EndsWith(nodes[104].Id.ToString(), Assert.Single(scope.Items).Path);
        Assert.Equal("SCREEN_NOT_FOUND", (await service.ReadAsync(doc, Guid.NewGuid(), null, 0, 10, new("reader"))).Code);
        Assert.Equal("REVISION_UNAVAILABLE", (await service.ReadAsync(doc, null, 1, 0, 10, new("reader"))).Code);
        Assert.Equal("INVALID_QUERY", (await service.ReadAsync(doc, null, null, 0, 101, new("reader"))).Code);
        var calls = reader.Calls; Assert.Equal("FORBIDDEN", (await service.ReadAsync(doc, null, null, 0, 10, new("other"))).Code); Assert.Equal(calls, reader.Calls);
    }

    [Fact]
    public async Task ReusesRevisionAcrossScopesAndPagesWithFreshAccessAndStateChecks()
    {
        var document = new DiagnosticDocument();
        var revision = document.Revision(2, "{}");
        var reader = new RevisionReader(revision);
        var access = new Access();
        var profile = new CountingProfile();
        var service = new DocumentDiagnostics(access, reader, profile);
        Task<StructureDiagnosticsResult> Read(Guid? screen = null, long? selected = null, int offset = 0, int limit = 100) =>
            service.ReadAsync(document.Id, screen, selected, offset, limit, new("reader"));

        var first = (await Read(document.FirstScreen)).Response!;
        var resolutions = profile.Resolutions;
        Assert.True(resolutions > 0);
        var binding = Assert.Single(first.Items);
        Assert.Equal("DATA_MISSING_VALUE", binding.Code);
        Assert.Equal($"/documents/{document.Id}/nodes/{document.Text}/properties/text", binding.Path);
        Assert.Equal(document.Dataset, binding.ReferenceId);
        Assert.Equal(document.Text, binding.NodeId);
        Assert.Equal("Bound title", binding.NodeName);
        Assert.Equal(document.Dataset, binding.DatasetId);
        Assert.Equal("Rows", binding.DatasetName);
        Assert.Equal("$.title", binding.DataPath);
        var repeater = Assert.Single((await Read(document.SecondScreen, 2)).Response!.Items);
        Assert.Equal("DATA_MISSING_VALUE", repeater.Code);
        Assert.Equal($"/documents/{document.Id}/nodes/{document.Repeater}/properties/repeater", repeater.Path);
        Assert.Equal(document.Repeater, repeater.NodeId);
        Assert.Equal("Audit repeater", repeater.NodeName);
        Assert.Equal(document.Dataset, repeater.DatasetId);
        Assert.Equal("Rows", repeater.DatasetName);
        Assert.Equal("$.rows", repeater.DataPath);
        Assert.Null(repeater.ItemKey);
        var page = (await Read(offset: 1, limit: 1)).Response!;
        Assert.Equal(2, page.Total);
        Assert.Equal(repeater, Assert.Single(page.Items));
        Assert.Equal(resolutions, profile.Resolutions);

        access.Enabled = false;
        Assert.Equal("FORBIDDEN", (await Read()).Code);
        access.Enabled = true;
        reader.Revisions = [revision, document.Revision(3, """{"title":"Title","rows":[]}""")];
        var current = (await Read()).Response!;
        Assert.Equal(3, current.Revision);
        Assert.Empty(current.Items);
        Assert.Equal(binding, Assert.Single((await Read(document.FirstScreen, 2)).Response!.Items));
        reader.Revisions = [];
        Assert.Equal("DOCUMENT_NOT_FOUND", (await Read()).Code);
        reader.Revisions = [document.Revision(2, """{"title":"Replacement","rows":[]}""")];
        Assert.Empty((await Read(selected: 2)).Response!.Items);
    }

    [Fact]
    public async Task DescribesRelativeItemBindingAndUsesNamesFromRequestedRevision()
    {
        var document = new DiagnosticDocument();
        var reader = new RevisionReader(document.Revision(2, """{"rows":[{}]}""", itemBinding: true),
            document.Revision(3, """{"rows":[{}]}""", "Renamed rows", itemBinding: true));
        var service = new DocumentDiagnostics(new Access(), reader, new VisualNodeProfile());
        var old = Assert.Single((await service.ReadAsync(document.Id, document.SecondScreen, 2, 0, 100, new("reader"))).Response!.Items);
        var current = Assert.Single((await service.ReadAsync(document.Id, document.SecondScreen, 3, 0, 100, new("reader"))).Response!.Items);
        Assert.Equal("DATA_MISSING_VALUE", old.Code);
        Assert.Equal(document.Repeater, old.NodeId);
        Assert.Equal("Rows", old.DatasetName);
        Assert.Equal("Renamed rows", current.DatasetName);
        Assert.Equal("$[\"nested.name\"][0]", old.DataPath);
        Assert.Equal("i:0", old.ItemKey);
        Assert.Equal("text", old.BindingProperty);
        Assert.Contains("Record i:0", old.Message);
    }

    [Fact]
    public async Task ConcurrentScopesShareCalculationWhenFirstReaderCancels()
    {
        var document = new DiagnosticDocument();
        using var started = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var profile = new CountingProfile
        {
            BeforeFirstResolution = () =>
            {
                started.Set();
                if (!proceed.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            }
        };
        var service = new DocumentDiagnostics(new Access(), new RevisionReader(document.Revision(2, "{}")), profile);
        var first = service.ReadAsync(document.Id, document.FirstScreen, null, 0, 100, new("reader"), cancellation.Token);
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(15)));
            var second = service.ReadAsync(document.Id, document.SecondScreen, 2, 0, 100, new("reader"));
            Assert.False(second.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            proceed.Set();
            Assert.Equal("repeater", Assert.Single((await second).Response!.Items).Property);

            var oneReadProfile = new CountingProfile();
            var oneReadService = new DocumentDiagnostics(new Access(),
                new RevisionReader(document.Revision(2, "{}")), oneReadProfile);
            await oneReadService.ReadAsync(document.Id, null, 2, 0, 100, new("reader"));
            Assert.Equal(oneReadProfile.Resolutions, profile.Resolutions);
        }
        finally
        {
            proceed.Set();
        }
    }
    [Fact]
    public async Task HttpContractsAndAccess()
    {
        using var key = RSA.Create(2048); await using var server = new ServerProcess(Production(key)); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient(TimeSpan.FromSeconds(45)); var doc = Guid.NewGuid(); var route = $"/api/v1/documents/{doc}/diagnostics";
        Assert.Equal(401, (int)(await client.GetAsync(route)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        var response = await client.GetAsync(route + "?revision=0"); Assert.Equal(200, (int)response.StatusCode);
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var schema = JsonNode.Parse(await client.GetStringAsync("/api/v1/schemas/StructureDiagnosticsResponse.json"))!;
        using var json = JsonDocument.Parse(schema.ToJsonString()); Assert.True(JsonSchema.Build(json.RootElement.Clone()).EvaluateNode(payload).IsValid);
        var openapi = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        Assert.NotNull(openapi["paths"]!["/api/v1/documents/{documentId}/diagnostics"]!["get"]!["responses"]!["200"]);
        Assert.Equal(400, (int)(await client.GetAsync(route + "?limit=101")).StatusCode);
        Assert.Equal(404, (int)(await client.GetAsync(route + "?screenId=" + Guid.NewGuid())).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "stranger"));
        Assert.Equal(403, (int)(await client.GetAsync(route)).StatusCode);
    }
}
