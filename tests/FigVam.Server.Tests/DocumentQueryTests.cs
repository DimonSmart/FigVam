using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Server.Documents;
using FigVam.Infrastructure.Documents;
using Microsoft.Data.Sqlite;
using Json.Schema;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class DocumentQueryTests
{
    private sealed class Access : IDocumentAuthorization
    {
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken token) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid documentId, CancellationToken ct) => ValueTask.FromResult(actor.Id == "reader");
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid documentId, CancellationToken ct) => ValueTask.FromResult(false);
    }
    private sealed class Reader(DocumentState state) : IDocumentStateReader
    {
        public Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken ct = default)
            => Task.FromResult(state.Document.Id != documentId ? new DocumentStateReadResult("DOCUMENT_NOT_FOUND") :
                revision is not null && revision != state.Revision ? new DocumentStateReadResult("REVISION_UNAVAILABLE") : new DocumentStateReadResult("OK", state));
    }

    [Fact]
    public async Task MetadataFiltersComposeBeforePaginationAndAllowDuplicateNames()
    {
        var doc = Guid.NewGuid(); var screen = Guid.NewGuid(); var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        var structure = new DocumentStructure(doc, [], [new(screen, [c, b, a], new(800, 600))], [
            new(a, "Text", []) { Name = "Button", SemanticKey = "submit" },
            new(b, "Text", []) { Name = "Button", SemanticKey = "submit" },
            new(c, "Text", []) { Name = "button", SemanticKey = "other" }]);
        var service = new DocumentStructureQueries(new Access(), new Reader(new(structure, 4)), new EmptyNodeProfile());
        var actor = new DocumentActor("reader");
        var query = new StructureQuery("children", screen, Limit: 1, Fields: "name,semanticKey", SemanticKey: "submit", NamePrefix: "But");
        var result = (await service.QueryAsync(doc, query, actor)).Response!;
        Assert.Equal(2, result.Total); var item = Assert.Single(result.Items);
        Assert.Equal(b, item.Id); Assert.Equal("Button", item.Name); Assert.Equal("submit", item.SemanticKey); Assert.Null(item.Kind);
        Assert.Equal(a, Assert.Single((await service.QueryAsync(doc, query with { Offset = 1 }, actor)).Response!.Items).Id);
        var canonical = query with { Tag = "submit", SemanticKey = null, Fields = "name,tag", Limit = 10 };
        var tagged = (await service.QueryAsync(doc, canonical, actor)).Response!;
        Assert.Equal(new[] { b, a }, tagged.Items.Select(n => n.Id));
        Assert.All(tagged.Items, n => { Assert.Equal("submit", n.Tag); Assert.Null(n.SemanticKey); });
        var compatible = (await service.QueryAsync(doc, canonical with { Fields = "tag,semanticKey", SemanticKey = "submit" }, actor)).Response!;
        Assert.All(compatible.Items, n => Assert.Equal(n.Tag, n.SemanticKey));
        Assert.Equal("INVALID_QUERY", (await service.QueryAsync(doc, canonical with { SemanticKey = "other" }, actor)).Code);
        Assert.Equal(2, (await service.QueryAsync(doc, query with { Resource = "nodes", ObjectId = null, ScreenId = screen, Kind = "Text" }, actor)).Response!.Total);
        Assert.Null(Assert.Single((await service.QueryAsync(doc, new("node", a, Fields: "kind"), actor)).Response!.Items).Name);
        Assert.Equal("FORBIDDEN", (await service.QueryAsync(doc, query, new("other"))).Code);
        Assert.Equal("INVALID_QUERY", (await service.QueryAsync(doc, query with { NamePrefix = new string('x', 257) }, actor)).Code);
        Assert.Equal("INVALID_QUERY", (await service.QueryAsync(doc, new("pages", SemanticKey: "submit"), actor)).Code);
    }

    [Fact]
    public async Task PageScreensAreOrderedPaginatedAndAuthorized()
    {
        var doc = Guid.NewGuid(); var page = Guid.NewGuid();
        var ids = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray();
        var structure = new DocumentStructure(doc, [new(page, ids)], ids.Select(id => new ScreenStructure(id, [], new(800, 600))).ToArray(), []);
        var service = new DocumentStructureQueries(new Access(), new Reader(new(structure, 7)), new EmptyNodeProfile());
        var first = (await service.QueryAsync(doc, new("page-screens", page, Limit: 100, Fields: "dimensions"), new("reader"))).Response!;
        Assert.Equal(101, first.Total); Assert.Equal(ids.Take(100), first.Items.Select(i => i.Id));
        var last = (await service.QueryAsync(doc, new("page-screens", page, Offset: 100), new("reader"))).Response!;
        Assert.Equal(ids[100], Assert.Single(last.Items).Id); Assert.Equal(7, last.Revision);
        Assert.Equal("PAGE_NOT_FOUND", (await service.QueryAsync(doc, new("page-screens", Guid.NewGuid()), new("reader"))).Code);
        Assert.Equal("FORBIDDEN", (await service.QueryAsync(doc, new("page-screens", page), new("other"))).Code);
    }

    [Fact]
    public async Task QueriesBoundDepthAndFieldsAndPreserveChildOrder()
    {
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        var structure = new DocumentStructure(doc, [new(page, [screen])], [new(screen, [b, a], new(800, 600))], [new(a, "Text", []), new(b, "Frame", [c]), new(c, "Text", [])]);
        var service = new DocumentStructureQueries(new Access(), new Reader(new(structure, 9)), new EmptyNodeProfile());
        var actor = new DocumentActor("reader");
        var children = (await service.QueryAsync(doc, new("children", screen, 0, 1), actor)).Response!;
        Assert.Equal(9, children.Revision); Assert.Equal(2, children.Total); Assert.Equal(b, Assert.Single(children.Items).Id);
        var next = (await service.QueryAsync(doc, new("children", screen, 1, 1), actor)).Response!;
        Assert.Equal(a, Assert.Single(next.Items).Id);
        var filtered = (await service.QueryAsync(doc, new("nodes", ScreenId: screen, Kind: "Text"), actor)).Response!;
        Assert.Equal(new[] { c, a }, filtered.Items.Select(x => x.Id));
        var structurePage = new StructureQuery("nodes", ScreenId: screen, Limit: 1, Fields: "parentId,canContainChildren");
        var root = Assert.Single((await service.QueryAsync(doc, structurePage, actor)).Response!.Items);
        Assert.Equal(screen, root.ParentId);
        Assert.False(root.CanContainChildren);
        var descendant = Assert.Single((await service.QueryAsync(doc, structurePage with { Revision = 9, Offset = 1 }, actor)).Response!.Items);
        Assert.Equal(c, descendant.Id);
        Assert.Equal(b, descendant.ParentId);
        Assert.Null(Assert.Single(children.Items).CanContainChildren);
        var nested = (await service.QueryAsync(doc, new("screen", screen, Depth: 2, Fields: "childCount"), actor)).Response!;
        var first = Assert.Single(nested.Items).Children![0]; Assert.Null(first.Kind); Assert.Equal(c, Assert.Single(first.Children!).Id);
        Assert.Equal("INVALID_QUERY", (await service.QueryAsync(doc, new("nodes", Limit: 101), actor)).Code);
        Assert.Equal("INVALID_QUERY", (await service.QueryAsync(doc, new("node", a, Depth: 3), actor)).Code);
        Assert.Equal("INVALID_QUERY", (await service.QueryAsync(doc, new("nodes", Fields: "secret"), actor)).Code);
        Assert.Equal("FORBIDDEN", (await service.QueryAsync(doc, new("node", a), new("other"))).Code);
        Assert.Equal("NODE_NOT_FOUND", (await service.QueryAsync(doc, new("node", Guid.NewGuid()), actor)).Code);
    }

    [Fact]
    public async Task HttpHistoricalQueriesShareRevisionContractAndCheckCurrentAccess()
    {
        using var key = RSA.Create(2048);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-revision-api-" + Guid.NewGuid());
        var config = Production(key); config["Storage__Directory"] = directory;
        await using var server = new ServerProcess(config); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        void Actor(string id) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: id));
        Actor("owner"); var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var missing = Guid.NewGuid();
        var root = $"/api/v1/documents/{doc}";
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-page", new { commandId = Guid.NewGuid(), pageId = page })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen , dimensions = new { width = 800, height = 600 } })).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync(root + "/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        Actor("viewer");
        var routes = new[] { "", "/pages", $"/pages/{page}", $"/pages/{page}/screens", "/screens", $"/screens/{screen}", "/nodes", $"/nodes/{missing}", $"/children/{screen}" };
        foreach (var route in routes)
        {
            using var response = await client.GetAsync(root + route + "?revision=2");
            Assert.Equal(route == $"/nodes/{missing}" ? 404 : 200, (int)response.StatusCode);
            if (response.IsSuccessStatusCode) Assert.Equal(2, (await response.Content.ReadFromJsonAsync<StructureResponse>())!.Revision);
        }
        Assert.Empty((await client.GetFromJsonAsync<StructureResponse>(root + "/screens?revision=1"))!.Items);
        Assert.Empty((await client.GetFromJsonAsync<StructureResponse>(root + "/pages?revision=0"))!.Items);
        Assert.Equal(404, (int)(await client.GetAsync(root + $"/screens/{screen}?revision=1")).StatusCode);
        foreach (var value in new[] { "-1", "3", long.MaxValue.ToString(), "", "1&revision=2" })
        {
            using var response = await client.GetAsync(root + "/pages?revision=" + value);
            Assert.Equal(400, (int)response.StatusCode);
            Assert.Equal("INVALID_REVISION", (await response.Content.ReadFromJsonAsync<ApiError>())!.Code);
        }
        foreach (var value in new[] { "bad", "9223372036854775808" })
        {
            using var response = await client.GetAsync(root + "/pages?revision=" + value);
            Assert.Equal(400, (int)response.StatusCode);
            Assert.Equal("INVALID_REQUEST", (await response.Content.ReadFromJsonAsync<ApiError>())!.Code);
        }
        Actor("owner");
        Assert.Equal(200, (int)(await client.DeleteAsync(root + "/members/viewer")).StatusCode);
        Actor("viewer");
        foreach (var route in routes) Assert.Equal(403, (int)(await client.GetAsync(root + route + "?revision=0")).StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(401, (int)(await client.GetAsync(root + "?revision=0")).StatusCode);
        Actor("owner");
        var api = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        foreach (var route in new[] { "", "/pages", "/pages/{pageId}", "/pages/{pageId}/screens", "/screens", "/screens/{screenId}", "/nodes", "/nodes/{nodeId}", "/children/{parentId}" })
        {
            var operation = api["paths"]!["/api/v1/documents/{documentId}" + route]!["get"]!;
            var revision = operation["parameters"]!.AsArray().Single(p => p!["name"]!.GetValue<string>().Equals("revision", StringComparison.OrdinalIgnoreCase))!;
            Assert.Contains("integer", revision["schema"]!["type"]!.ToJsonString());
            Assert.Equal("int64", revision["schema"]!["format"]!.GetValue<string>());
            Assert.False(revision["required"]?.GetValue<bool>() ?? false);
        }
        var schema = JsonNode.Parse(await client.GetStringAsync("/api/v1/schemas/QueryOptions.json"))!;
        Assert.NotNull(schema["properties"]!["revision"]);
        using var schemaDoc = System.Text.Json.JsonDocument.Parse(schema.ToJsonString());
        var contract = JsonSchema.Build(schemaDoc.RootElement.Clone());
        Assert.True(contract.EvaluateNode(JsonNode.Parse("{\"revision\":0}")!).IsValid);
        Assert.False(contract.EvaluateNode(JsonNode.Parse("{\"revision\":\"bad\"}")!).IsValid);

        // Simulate retention after a sufficient recovery snapshot exists.
        var profile = new VisualNodeProfile();
        var journal = new SqliteDocumentJournal(directory, profile);
        var handler = new DocumentCommandHandler(journal, journal, profile);
        for (var i = 0; i < 30; i++) Assert.True((await handler.HandleAsync(new AddPageCommand(doc, Guid.NewGuid(), Guid.NewGuid()), new("owner"))).Accepted);
        using var connection = new SqliteConnection($"Data Source={Path.Combine(directory, $"{doc:N}.sqlite")};Pooling=False");
        await connection.OpenAsync();
        using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM snapshots WHERE revision=0"; await command.ExecuteNonQueryAsync();
        using var unavailable = await client.GetAsync(root + "?revision=1");
        Assert.Equal(404, (int)unavailable.StatusCode);
        Assert.Equal("REVISION_UNAVAILABLE", (await unavailable.Content.ReadFromJsonAsync<ApiError>())!.Code);
        Assert.Equal(32, (await client.GetFromJsonAsync<StructureResponse>(root))!.Revision);
    }

    [Fact]
    public async Task LayoutQueryReturnsDiagnosticsOnlyToAuthorizedReaders()
    {
        var doc = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var node = new NodeStructure(Guid.NewGuid(), "Text", []);
        node = node with { Properties = node.Properties.Add("minWidth", new NodeNumberValue(200)).Add("maxWidth", new NodeNumberValue(100)) };
        var document = new DocumentStructure(doc, [], [new(screen, [node.Id], new(800, 600))], [node])
        {
            Profile = PortableUiProfileReference.Current
        };
        var service = new DocumentStructureQueries(new Access(), new Reader(new(document, 7)), new VisualNodeProfile());
        var query = new ScreenLayoutQuery(screen, Revision: 7);
        var denied = await service.ReadScreenLayoutAsync(doc, query, new("other"));
        Assert.Equal("FORBIDDEN", denied.Code);
        Assert.Null(denied.Response);

        var layout = (await service.ReadScreenLayoutAsync(doc, query, new("reader"))).Response!;
        Assert.Equal(7, layout.Revision);
        Assert.Equal(0, layout.Total);
        Assert.Empty(layout.Boxes);
        Assert.Equal(new LayoutDiagnostic("impossible-constraint", node.Id, "Width",
            "Maximum is less than minimum."), Assert.Single(layout.Diagnostics));
    }

    [Fact]
    public async Task HttpLayoutUsesCommittedScreenSizeAndCurrentReadAccess()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(Production(key));
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        void Actor(string id) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: id));
        Actor("owner");
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var node = Guid.NewGuid();
        var root = $"/api/v1/documents/{doc}";
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-page", new { commandId = Guid.NewGuid(), pageId = page })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen, dimensions = new { width = 100, height = 80 } })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-node", new
        {
            commandId = Guid.NewGuid(), parentId = screen, nodeId = node, kind = "Text",
            properties = new { x = new { type = "number", value = 90 } }
        })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/resize-screen", new { commandId = Guid.NewGuid(), screenId = screen, dimensions = new { width = 200, height = 150 } })).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync(root + "/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);

        var url = root + $"/screens/{screen}/layout";
        Actor("viewer");
        var before = (await client.GetFromJsonAsync<ScreenLayoutResponse>(url + "?revision=3&offset=1&limit=1"))!;
        Assert.Equal(3, before.Revision);
        Assert.Equal(2, before.Total);
        Assert.Equal(new LayoutBox(node, new(90, 0, 160, 36), new LayoutRect(0, 0, 100, 80)), Assert.Single(before.Boxes));
        Assert.Empty(before.Diagnostics);
        var after = (await client.GetFromJsonAsync<ScreenLayoutResponse>(url))!;
        Assert.Equal(4, after.Revision);
        Assert.Equal(new LayoutRect(0, 0, 200, 150), after.Boxes[0].Bounds);
        Assert.Equal(new LayoutRect(0, 0, 200, 150), after.Boxes[1].Clip);
        Assert.Equal(before.Boxes[0].Bounds, after.Boxes[1].Bounds);
        Assert.Equal(404, (int)(await client.GetAsync(url + "?revision=1")).StatusCode);
        Assert.Equal(400, (int)(await client.GetAsync(url + "?limit=101")).StatusCode);

        Actor("owner");
        var api = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        Assert.Contains("ScreenLayoutResponse", api["paths"]!["/api/v1/documents/{documentId}/screens/{screenId}/layout"]!["get"]!["responses"]!["200"]!.ToJsonString());
        using var schema = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/v1/schemas/ScreenLayoutResponse.json"));
        var contract = JsonSchema.Build(schema.RootElement.Clone());
        Assert.True(contract.EvaluateNode(JsonNode.Parse(await client.GetStringAsync(url))!).IsValid);

        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/set-node-properties", new
        {
            commandId = Guid.NewGuid(), nodeId = node, properties = new
            {
                widthMode = new { type = "enum", value = "Fill" },
                heightMode = new { type = "enum", value = "Content" },
                maxWidth = new { type = "number", value = 180 },
                widthWeight = new { type = "number", value = 2 }
            }
        })).StatusCode);
        var auto = (await client.GetFromJsonAsync<ScreenLayoutResponse>(url))!;
        Assert.Equal(5, auto.Revision);
        Assert.Empty(auto.Diagnostics);
        Assert.Equal(new LayoutRect(90, 0, 180, 20), auto.Boxes[1].Bounds);
        var preview = (await client.GetFromJsonAsync<ScreenLayoutResponse>(url + "?previewWidth=200&previewHeight=150"))!;
        Assert.Equal(auto.Boxes.ToArray(), preview.Boxes.ToArray());
        Assert.Equal(200, (int)(await client.DeleteAsync(root + "/members/viewer")).StatusCode);
        Actor("viewer");
        Assert.Equal(403, (int)(await client.GetAsync(url + "?revision=3")).StatusCode);
    }

    [Fact]
    public async Task SplitLayoutTransientRatiosNeverChangeTheCommittedRevision()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(Production(key));
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var split = Guid.NewGuid(); var left = Guid.NewGuid(); var right = Guid.NewGuid();
        var root = $"/api/v1/documents/{doc}";
        async Task Command(string name, object body) =>
            Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/" + name, body)).StatusCode);
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        await Command("add-page", new { commandId = Guid.NewGuid(), pageId = page });
        await Command("add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen, dimensions = new { width = 400, height = 300 } });
        await Command("add-node", new
        {
            commandId = Guid.NewGuid(), parentId = screen, nodeId = split, kind = "Frame",
            properties = new { width = new { type = "number", value = 206 }, height = new { type = "number", value = 100 },
                layout = new { type = "enum", value = "Split" } }
        });
        foreach (var panel in new[] { left, right })
            await Command("add-node", new { commandId = Guid.NewGuid(), parentId = split, nodeId = panel, kind = "Frame" });
        var url = root + $"/screens/{screen}/layout";
        async Task<ScreenLayoutResponse> Layout(string query = "") =>
            (await client.GetFromJsonAsync<ScreenLayoutResponse>(url + query))!;
        string Transient(Guid id, double ratio) => "?splitRatios=" + Uri.EscapeDataString(
            System.Text.Json.JsonSerializer.Serialize(new Dictionary<Guid, double> { [id] = ratio }));
        var original = await Layout();
        Assert.Empty(original.Diagnostics);
        Assert.Equal(100, original.Boxes.Single(b => b.ObjectId == left).Bounds.Width);
        var temporary = await Layout(Transient(split, 0.75));
        Assert.Empty(temporary.Diagnostics);
        Assert.Equal(original.Revision, temporary.Revision);
        Assert.Equal(150, temporary.Boxes.Single(b => b.ObjectId == left).Bounds.Width);
        Assert.Equal(50, temporary.Boxes.Single(b => b.ObjectId == right).Bounds.Width);
        Assert.Equal(0.75, temporary.Boxes.Single(b => b.ObjectId == split).SplitActualRatio);
        Assert.Equal(original.Boxes.ToArray(), (await Layout()).Boxes.ToArray());
        Assert.Equal(400, (int)(await client.GetAsync(url + Transient(split, 1.1))).StatusCode);
        Assert.Equal(400, (int)(await client.GetAsync(url + Transient(left, 0.5))).StatusCode);
        Assert.Equal(409, (int)(await client.PostAsJsonAsync(root + "/commands/add-node",
            new { commandId = Guid.NewGuid(), parentId = split, nodeId = Guid.NewGuid(), kind = "Frame" })).StatusCode);
        await Command("set-node-properties", new { commandId = Guid.NewGuid(), nodeId = split,
            properties = new { splitRatio = new { type = "number", value = 0.25 } } });
        Assert.Equal(50, (await Layout()).Boxes.Single(b => b.ObjectId == left).Bounds.Width);
        await Command("undo", new { commandId = Guid.NewGuid() });
        Assert.Equal(100, (await Layout()).Boxes.Single(b => b.ObjectId == left).Bounds.Width);
        await Command("redo", new { commandId = Guid.NewGuid() });
        Assert.Equal(50, (await Layout()).Boxes.Single(b => b.ObjectId == left).Bounds.Width);

        var variant = Guid.NewGuid();
        await Command("add-screen-variant", new { commandId = Guid.NewGuid(), screenId = screen, variantId = variant, name = "Wide explorer" });
        await Command("set-screen-variant-override", new { commandId = Guid.NewGuid(), screenId = screen, variantId = variant,
            nodeId = split, property = "splitRatio", value = new { type = "number", value = 0.6 } });
        var alternate = await Layout("?variantId=" + variant);
        Assert.Equal(120, alternate.Boxes.Single(b => b.ObjectId == left).Bounds.Width);
        Assert.Equal(50, (await Layout()).Boxes.Single(b => b.ObjectId == left).Bounds.Width);
        var alternatePreview = await Layout(Transient(split, 0.3) + "&variantId=" + variant);
        Assert.Equal(60, alternatePreview.Boxes.Single(b => b.ObjectId == left).Bounds.Width);
        Assert.Equal(alternate.Boxes.ToArray(), (await Layout("?variantId=" + variant)).Boxes.ToArray());

        // Preview expands two occurrences with independent stable IDs. A ratio
        // change targets one occurrence, never the source or its sibling.
        var component = Guid.NewGuid();
        await Command("add-component-definition", new { commandId = Guid.NewGuid(), componentId = component,
            rootNodeId = split, name = "Split component", description = "" });
        var instance1 = Guid.NewGuid(); var instance2 = Guid.NewGuid();
        foreach (var instance in new[] { instance1, instance2 })
            await Command("insert-component-instance", new { commandId = Guid.NewGuid(), nodeId = instance,
                definitionId = component, parentId = screen, position = 0 });
        const string viewport = "previewWidth=400&previewHeight=300";
        var expanded = await Layout("?" + viewport);
        Assert.Empty(expanded.Diagnostics);
        var secondRatio = expanded.Boxes.Single(b => b.ObjectId == instance2).SplitActualRatio;
        Assert.NotNull(secondRatio);
        var changed = await Layout(Transient(instance1, 0.8) + "&" + viewport);
        Assert.Empty(changed.Diagnostics);
        Assert.Equal(0.8, changed.Boxes.Single(b => b.ObjectId == instance1).SplitActualRatio);
        Assert.Equal(secondRatio, changed.Boxes.Single(b => b.ObjectId == instance2).SplitActualRatio);
        Assert.Equal(0.25, changed.Boxes.Single(b => b.ObjectId == split).SplitActualRatio);
        Assert.Equal(expanded.Revision, changed.Revision);
        Assert.Equal(expanded.Boxes.ToArray(), (await Layout("?" + viewport)).Boxes.ToArray());
    }

    [Fact]
    public async Task HttpReadsCommittedRevisionAndPublishesContracts()
    {
        using var key = RSA.Create(2048); await using var server = new ServerProcess(Production(key)); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        void Actor(string id) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: id));
        Actor("owner"); var doc = Guid.NewGuid(); var other = Guid.NewGuid(); var page = Guid.NewGuid();
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = other })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/add-page", new { commandId = Guid.NewGuid(), pageId = page })).StatusCode);
        var result = (await client.GetFromJsonAsync<StructureResponse>($"/api/v1/documents/{doc}/pages"))!;
        Assert.Equal(1, result.Revision); Assert.Equal(page, Assert.Single(result.Items).Id);
        Assert.Equal(404, (int)(await client.GetAsync($"/api/v1/documents/{other}/pages/{page}")).StatusCode);
        Assert.Equal(400, (int)(await client.GetAsync($"/api/v1/documents/{doc}/pages?limit=101")).StatusCode);
        Actor("stranger"); Assert.Equal(403, (int)(await client.GetAsync($"/api/v1/documents/{doc}/pages/{page}")).StatusCode);
        Actor("owner");
        Assert.Empty((await client.GetFromJsonAsync<StructureResponse>($"/api/v1/documents/{doc}/nodes?semanticKey=submit&namePrefix=But&fields=name,semanticKey"))!.Items);
        var api = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        Assert.NotNull(api["paths"]!["/api/v1/documents/{documentId}/nodes"]!["get"]!["responses"]!["200"]);
        var parameters = api["paths"]!["/api/v1/documents/{documentId}/nodes"]!["get"]!["parameters"]!.ToJsonString();
        Assert.Contains("SemanticKey", parameters, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tag", parameters, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NamePrefix", parameters, StringComparison.OrdinalIgnoreCase);
        var itemSchema = JsonNode.Parse(await client.GetStringAsync("/api/v1/schemas/StructureItem.json"))!;
        Assert.NotNull(itemSchema["properties"]!["name"]); Assert.NotNull(itemSchema["properties"]!["semanticKey"]); Assert.NotNull(itemSchema["properties"]!["tag"]);
        Assert.NotNull(itemSchema["properties"]!["parentId"]); Assert.NotNull(itemSchema["properties"]!["canContainChildren"]);
        var schema = JsonNode.Parse(await client.GetStringAsync("/api/v1/schemas/StructureResponse.json"))!;
        Assert.NotNull(schema["properties"]!["revision"]);
        using var schemaDocument = System.Text.Json.JsonDocument.Parse(schema.ToJsonString());
        var contract = JsonSchema.Build(schemaDocument.RootElement.Clone());
        var payload = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)))!;
        Assert.True(contract.EvaluateNode(payload).IsValid);
    }
}

