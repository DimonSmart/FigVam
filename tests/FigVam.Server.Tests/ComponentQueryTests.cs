using System.Net.Http.Json;
using System.Collections.Immutable;
using FigVam.Domain.Tokens;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using Json.Schema;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class ComponentQueryTests
{
    private sealed class Access : IDocumentAuthorization
    {
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken token) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(actor.Id == "reader");
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
    }
    private sealed class Reader(DocumentStructure current, DocumentStructure historical) : IDocumentStateReader
    {
        public int Calls;
        public Task<DocumentStateReadResult> ReadAsync(Guid id, long? revision, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(id != current.Id ? new DocumentStateReadResult("DOCUMENT_NOT_FOUND") : revision switch {
                null or 2 => new DocumentStateReadResult("OK", new(current, 2)), 1 => new DocumentStateReadResult("OK", new(historical, 1)), _ => new DocumentStateReadResult("REVISION_UNAVAILABLE") });
        }
    }
    [Fact]
    public async Task SearchAndUsagesAreOrderedPagedRevisionSpecificAndAuthorized()
    {
        var doc = Guid.NewGuid(); var a = Guid.NewGuid(); var b = Guid.NewGuid(); var n1 = Guid.NewGuid(); var n2 = Guid.NewGuid();
        ComponentDefinition Definition(Guid id, string name) => new(id, name, "Description", Guid.NewGuid(), [], [], []);
        ComponentInstance Instance(Guid node, Guid definition) => new(node, definition, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var historical = new DocumentStructure(doc, [], [], []) { ComponentDefinitions = [Definition(a, "Card")] };
        var current = historical with { ComponentDefinitions = [Definition(b, "card large"), historical.ComponentDefinitions[0]], ComponentInstances = [Instance(n2, a), Instance(n1, a)] };
        var reader = new Reader(current, historical); var service = new DocumentComponentQueries(new Access(), reader); var actor = new DocumentActor("reader");
        var page = (await service.ListAsync(doc, null, "CARD", 0, 1, actor)).Response!;
        Assert.Equal(2, page.Total); Assert.Equal(a, Assert.Single(page.Items).Id); Assert.Equal("Description", page.Items[0].Description);
        Assert.Equal(b, Assert.Single((await service.ListAsync(doc, null, "card", 1, 1, actor)).Response!.Items).Id);
        Assert.Empty((await service.ListAsync(doc, null, "missing", 0, 10, actor)).Response!.Items);
        Assert.Equal(a, (await service.ReadAsync(doc, a, 1, actor)).Response!.Component.Id);
        Assert.Equal("COMPONENT_NOT_FOUND", (await service.ReadAsync(doc, b, 1, actor)).Code);
        var usages = (await service.UsagesAsync(doc, a, null, 0, 1, actor)).Response!;
        Assert.Equal(2, usages.Total); Assert.Equal(new[] { n1, n2 }.Order().First(), Assert.Single(usages.Items).NodeId);
        Assert.Equal(new[] { n1, n2 }.Order().Last(), Assert.Single((await service.UsagesAsync(doc, a, null, 1, 1, actor)).Response!.Items).NodeId);
        Assert.Empty((await service.UsagesAsync(doc, a, 1, 0, 10, actor)).Response!.Items);
        Assert.Equal("COMPONENT_NOT_FOUND", (await service.UsagesAsync(doc, b, 1, 0, 10, actor)).Code);
        Assert.Equal("INVALID_QUERY", (await service.ListAsync(doc, null, new string('x', 257), 0, 1, actor)).Code);
        Assert.Equal("INVALID_QUERY", (await service.UsagesAsync(doc, a, null, 0, 101, actor)).Code);
        Assert.Equal("INVALID_REVISION", (await service.ListAsync(doc, -1, null, 0, 1, actor)).Code);
        var calls = reader.Calls;
        Assert.Equal("FORBIDDEN", (await service.ListAsync(doc, null, null, 0, 1, new("stranger"))).Code);
        Assert.Equal("FORBIDDEN", (await service.ReadAsync(doc, a, null, new("stranger"))).Code);
        Assert.Equal("FORBIDDEN", (await service.UsagesAsync(doc, a, null, 0, 1, new("stranger"))).Code);
        Assert.Equal(calls, reader.Calls);
        var summary = (await service.ReferencesAsync(doc, a, 2, "summary", 0, 10, actor)).Response!;
        Assert.Empty(summary.Items); Assert.Equal(2, summary.DirectTotal);
        var references = (await service.ReferencesAsync(doc, a, 2, "direct", 0, 10, actor)).Response!;
        Assert.Equal(2, references.Items.Count);
        Assert.Empty((await service.ReferencesAsync(doc, a, 2, "parameter:" + Guid.NewGuid(), 0, 10, actor)).Response!.Items);
        Assert.Equal("FORBIDDEN", (await service.ReferencesAsync(doc, a, 2, "direct", 0, 10, new("stranger"))).Code);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(500)]
    public async Task CatalogEnumeratesLargeLibrariesWithoutDuplicates(int count)
    {
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var nodes = Enumerable.Range(0, count).Select(i => new NodeStructure(Guid.NewGuid(), "Frame", []) { Name = $"Component {i:D4}" }).ToArray();
        var defs = nodes.Select(n => new ComponentDefinition(Guid.NewGuid(), "Library / " + n.Name, "Demo", n.Id, [], [], [])).ToArray();
        var document = new DocumentStructure(doc, [new PageStructure(page, [screen])], [new ScreenStructure(screen, nodes.Select(n=>n.Id).ToArray(), new(1000, 1000))], nodes) { ComponentDefinitions = defs };
        var service = new DocumentComponentQueries(new Access(), new Reader(document, document));
        var ids = new HashSet<Guid>();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (var offset = 0; offset < count; offset += 20)
        {
            var result = (await service.CatalogAsync(doc, 2, null, "ordinary", offset, 20, new("reader"))).Response!;
            Assert.Equal(count, result.Total);
            Assert.Equal(2, result.Revision);
            foreach (var item in result.Items) { Assert.True(ids.Add(item.Id)); Assert.NotEmpty(item.VisualKey); }
        }
        Assert.Equal(count, ids.Count);
        Console.WriteLine($"COMPONENT_LIBRARY_BENCHMARK count={count} catalogMs={timer.ElapsedMilliseconds}");
        var last = (await service.CatalogAsync(doc, 2, $"Component {count-1:D4}", "all", 0, 20, new("reader"))).Response!;
        Assert.Single(last.Items);
    }

    [Fact]
    public async Task VisualUsesInheritedParametersAndDoesNotMutateSource()
    {
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid();
        var component = Guid.NewGuid(); var parameter = Guid.NewGuid(); var parent = Guid.NewGuid(); var child = Guid.NewGuid();
        var node = new NodeStructure(root, "Text", []) { Name = "Label", Properties = ImmutableSortedDictionary<string, NodePropertyValue>.Empty
            .Add("text", new NodeStringValue("Default")).Add("width", new NodeNumberValue(120)).Add("height", new NodeNumberValue(32)) };
        var def = new ComponentDefinition(component, "Labels / Sample", "Demo", root,
            [new(parameter, "Label", ComponentParameterType.Text, new ComponentText("Default"))], [],
            [new(parent, "Parent", ComponentVariantKind.Custom, null, new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentText("Inherited") }),
             new(child, "Child", ComponentVariantKind.Custom, parent, new Dictionary<Guid, ComponentValue>())])
            { Bindings = [new(parameter, root, "text")] };
        var document = new DocumentStructure(doc, [new PageStructure(page, [screen])], [new ScreenStructure(screen, [root], new(800, 600))], [node]) { ComponentDefinitions = [def] };
        var reader = new Reader(document, document);
        var service = new DocumentComponentQueries(new Access(), reader, new VisualNodeProfile());
        var before = JsonSerializer.Serialize(document);
        foreach (var theme in new[] { TokenTheme.Light, TokenTheme.Dark })
        {
            var result = await service.VisualAsync(doc, component, 2, child, theme, new("reader"));
            Assert.Equal("OK", result.Code);
            Assert.Equal(new ComponentText("Inherited"), result.Response!.Parameters[parameter].Value);
            Assert.Equal(parent, result.Response.Parameters[parameter].VariantId);
            Assert.Equal(2, result.Response.Layout.Revision);
        }
        var authoring = (await service.ReadAsync(doc, component, 2, new("reader"), variantId: child)).Response!;
        Assert.Equal(new ComponentText("Inherited"), authoring.EffectiveParameters[parameter].Value);
        Assert.Equal(parent, authoring.EffectiveParameters[parameter].VariantId);
        Assert.Equal(new ComponentText("Default"), (await service.ReadAsync(doc, component, 2, new("reader"))).Response!.EffectiveParameters[parameter].Value);
        Assert.Equal("INVALID_QUERY", (await service.ReadAsync(doc, component, 2, new("reader"), variantId: Guid.NewGuid())).Code);
        Assert.Equal(before, JsonSerializer.Serialize(document));
        var calls = reader.Calls;
        Assert.Equal("FORBIDDEN", (await service.VisualAsync(doc, component, 2, null, TokenTheme.Light, new("stranger"))).Code);
        Assert.Equal(calls, reader.Calls);
    }

    [Fact]
    public async Task InstanceVisualUsesOverridesAndSlotsInIsolation()
    {
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var root = Guid.NewGuid(); var label = Guid.NewGuid(); var slotNode = Guid.NewGuid();
        var parent = Guid.NewGuid(); var anchor = Guid.NewGuid(); var supplied = Guid.NewGuid();
        var component = Guid.NewGuid(); var parameter = Guid.NewGuid(); var slot = Guid.NewGuid();
        var definition = new ComponentDefinition(component, "Card", "", root,
            [new(parameter, "Title", ComponentParameterType.Text, new ComponentText("Base"))],
            [new(slot, "Content", slotNode)], []) { Bindings = [new(parameter, label, "text")] };
        var instance = new ComponentInstance(anchor, component, null,
            new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentText("Instance title") },
            new Dictionary<Guid, IReadOnlyList<Guid>> { [slot] = new[] { supplied } });
        var document = new DocumentStructure(doc, [new(page, [screen])], [new(screen, [root, parent], new(800, 600))],
            [new(root, "Frame", [label, slotNode]), new(label, "Text", []), new(slotNode, "Frame", []),
             new(parent, "Frame", [anchor]), new(anchor, "Frame", [supplied]), new(supplied, "Text", [])])
            { ComponentDefinitions = [definition], ComponentInstances = [instance] };
        var service = new DocumentComponentQueries(new Access(), new Reader(document, document), new VisualNodeProfile());
        var before = JsonSerializer.Serialize(document);
        var visual = await service.VisualAsync(doc, component, 2, null, TokenTheme.Light, new("reader"), instanceId: anchor);
        Assert.Equal("OK", visual.Code);
        Assert.Equal(new ComponentText("Instance title"), visual.Response!.Parameters[parameter].Value);
        Assert.NotEmpty(visual.Response.SlotVisualNodes[slot]);
        Assert.Equal(before, JsonSerializer.Serialize(document));
    }

    [Fact]
    public async Task HttpPublishesContractsAndEnforcesIsolation()
    {
        using var key = RSA.Create(2048); var directory = Path.Combine(Path.GetTempPath(), "figvam-components-" + Guid.NewGuid()); var config = Production(key); config["Storage__Directory"] = directory; await using var server = new ServerProcess(config); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient(); var doc = Guid.NewGuid(); var node = Guid.NewGuid(); var component = Guid.NewGuid();
        var root = $"/api/v1/documents/{doc}"; var route = root + "/components";
        Assert.Equal(401, (int)(await client.GetAsync(route)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        var listPayload = JsonNode.Parse(await client.GetStringAsync(route + "?search=ard&limit=1"))!;
        var samples = new (JsonNode Payload, string Name)[] {
            (listPayload, "ComponentListResponse"),
            (JsonSerializer.SerializeToNode(new ComponentResponse(doc, 0, new(component, "Card", "Description", node, [], [], [])), new JsonSerializerOptions(JsonSerializerDefaults.Web))!, "ComponentResponse"),
            (JsonSerializer.SerializeToNode(new ComponentUsagesResponse(doc, 0, component, [], 0, 50, 0), new JsonSerializerOptions(JsonSerializerDefaults.Web))!, "ComponentUsagesResponse") };
        foreach (var (payload, schemaName) in samples)
        {
            using var schema = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/schemas/{schemaName}.json"));
            Assert.True(JsonSchema.Build(schema.RootElement.Clone()).EvaluateNode(payload).IsValid);
        }
        Assert.Equal(404, (int)(await client.GetAsync(route + "/" + component)).StatusCode);
        Assert.Equal(404, (int)(await client.GetAsync(route + "/" + component + "/usages")).StatusCode);
        Assert.Equal(400, (int)(await client.GetAsync(route + "?limit=101")).StatusCode);
        var api = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        Assert.NotNull(api["paths"]!["/api/v1/documents/{documentId}/components/{componentId}/usages"]!["get"]!["responses"]!["200"]);
        Assert.Contains("COMPONENT_NOT_FOUND", api["info"]!["description"]!.ToString());
        Assert.Equal(200, (int)(await client.PutAsJsonAsync(root + "/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "viewer"));
        Assert.Equal(200, (int)(await client.GetAsync(route)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "stranger"));
        foreach (var path in new[] { route, route + "/" + component, route + "/" + component + "/usages" }) Assert.Equal(403, (int)(await client.GetAsync(path)).StatusCode);
    }
}



