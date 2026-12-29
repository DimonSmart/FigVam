using System.Collections.Immutable;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class DesignInspectionTests
{
    private sealed class AllowRead : IDocumentAuthorization
    {
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
    }
    private sealed class Reader(DocumentStateReadResult read) : IDocumentStateReader
    {
        public Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken ct = default)
            => Task.FromResult(read);
    }
    private sealed class NoRender : IDesignInspectionRender
    {
        public Task<DesignInspectionRenderResult> InspectAsync(Guid documentId, Guid screenId, long revision,
            DocumentActor actor, string theme, int width, int height, CancellationToken ct)
            => throw new InvalidOperationException("Layout inspection must not invoke a browser.");
    }

    [Fact]
    public async Task ThousandNodesAndSolidContrastWithoutBrowser()
    {
        static NodeStructure Make(string kind, Guid[] children, params (string Name, NodePropertyValue Value)[] props) =>
            new(Guid.NewGuid(), kind, children) { Properties = props.ToImmutableSortedDictionary(p => p.Name, p => p.Value) };
        var text = Make("Text", [], ("text", new NodeStringValue("Low contrast")),
            ("width", new NodeNumberValue(200)), ("height", new NodeNumberValue(32)),
            ("textColor", new NodeColorValue(240, 240, 240)));
        var parent = Make("Frame", [text.Id], ("backgroundColor", new NodeColorValue(255,255,255)),
            ("width", new NodeNumberValue(240)), ("height", new NodeNumberValue(80)));
        var nodes = Enumerable.Range(0, 1000).Select(i => Make("Frame", [],
            ("x", new NodeNumberValue(i % 40 * 20)), ("y", new NodeNumberValue(i / 40 * 20)),
            ("width", new NodeNumberValue(18)), ("height", new NodeNumberValue(18)),
            ("backgroundColor", new NodeColorValue(100, 50, 25)))).ToArray();
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var large = Guid.NewGuid(); var contrast = Guid.NewGuid();
        var document = new DocumentStructure(doc, [new(page, [large, contrast])],
            [new(large, nodes.Select(n => n.Id).ToArray(), new(800, 600)), new(contrast, [parent.Id], new(400, 300))],
            [.. nodes, parent, text]);
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));
        var read = DocumentStateReadResult.FromValidatedImmutableRevision(new(document, 1));
        var authorization = new AllowRead();
        var reader = new Reader(read);
        var service = new DesignInspectionService(authorization, reader, profile,
            new DocumentStructureQueries(authorization, reader, profile),
            new DocumentDiagnostics(authorization, reader, profile), new NoRender());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var largeReport = (await service.InspectAsync(doc, new(large), new("reader"))).Report!;
        var coldMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var repeated = (await service.InspectAsync(doc, new(large), new("reader"))).Report!;
        System.Console.WriteLine($"1000 authored nodes: cold {coldMs:F1} ms, repeat {watch.Elapsed.TotalMilliseconds:F1} ms; {JsonSerializer.SerializeToUtf8Bytes(largeReport).Length} bytes");
        Assert.Equal(0, largeReport.Summary.Errors);
        var group = Assert.Single(largeReport.Items, i => i.Code == "REPEATED_LITERAL_COLOR");
        Assert.Equal(1000, group.Evidence!.AffectedCount);
        Assert.Equal(5, group.Evidence.ExampleNodeIds!.Count);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(largeReport), JsonSerializer.SerializeToElement(repeated)));
        var small = (await service.InspectAsync(doc, new(contrast), new("reader"))).Report!;
        var low = Assert.Single(small.Items, i => i.Code == "LOW_TEXT_CONTRAST");
        Assert.Equal(text.Id, low.NodeId);
        Assert.InRange(low.Evidence!.ContrastRatio!.Value, 1.0, 1.2);
    }

    [Fact]
    public async Task ExplicitAppearanceCollectionsDoNotReportInactiveLegacyContrastOrColors()
    {
        var text = new NodeStructure(Guid.NewGuid(), "Text", []) { Properties = new Dictionary<string, NodePropertyValue>
        {
            ["text"] = new NodeStringValue("White text on black"), ["textColor"] = new NodeColorValue(240,240,240),
            ["width"] = new NodeNumberValue(200), ["height"] = new NodeNumberValue(32)
        }.ToImmutableSortedDictionary() };
        var frame = new NodeStructure(Guid.NewGuid(), "Frame", [text.Id]) { Properties = new Dictionary<string, NodePropertyValue>
        {
            ["backgroundColor"] = new NodeColorValue(255,255,255), ["width"] = new NodeNumberValue(240), ["height"] = new NodeNumberValue(80),
            ["fills"] = new NodeFillsValue([new(Guid.NewGuid(), new SolidPaint(new(0,0,0)))])
        }.ToImmutableSortedDictionary() };
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var document = new DocumentStructure(doc, [new(page, [screen])], [new(screen, [frame.Id], new(400,300))], [frame,text]);
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));
        var read = DocumentStateReadResult.FromValidatedImmutableRevision(new(document, 1));
        var authorization = new AllowRead(); var reader = new Reader(read);
        var service = new DesignInspectionService(authorization, reader, profile,
            new DocumentStructureQueries(authorization, reader, profile), new DocumentDiagnostics(authorization, reader, profile), new NoRender());
        var report = (await service.InspectAsync(doc, new(screen), new("reader"))).Report!;
        Assert.DoesNotContain(report.Items, i => i.Code == "LOW_TEXT_CONTRAST");
        Assert.Contains(report.Coverage, c => c.Rule == "LOW_TEXT_CONTRAST" && c.Status == "NotEvaluated");
        Assert.Contains(report.Coverage, c => c.Rule == "LITERAL_COLOR_HAS_TOKEN" && c.Status == "Partial");
    }

    [Fact]
    public async Task InspectRealScreenThroughMcpAndHttpAndFixFindings()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(ServerTestIdentity.Production(key));
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Design inspection" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<JsonElement> Call(string name, object? arguments = null, bool error = false)
        {
            var args = JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, args);
            Assert.True((result.IsError == true) == error, name + ": " + result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }
        async Task<Guid> Node(Guid parent, string kind, object properties) =>
            (await Call("create_node", new { parentId = parent, kind, properties })).GetProperty("nodeId").GetGuid();
        static JsonElement[] Items(JsonElement result) => result.GetProperty("items").EnumerateArray().ToArray();
        static bool Has(JsonElement report, string code, Guid? id = null) =>
            Items(report).Any(i => i.GetProperty("code").GetString() == code &&
                (id is null || i.TryGetProperty("nodeId", out var n) && n.ValueKind == JsonValueKind.String && n.GetGuid() == id));
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        var tools = await mcp.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "inspect_design");
        var page = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var bad = await Node(screen, "Button", new { x = 370, y = 30, width = 54, height = 30, text = "Outside" });
        var hidden = await Node(screen, "Button", new { x = 500, y = 30, width = 54, height = 30, visible = false });
        var scroll = await Node(screen, "Frame", new { x = 10, y = 90, width = 80, height = 50, overflow = "ScrollVertical" });
        var scrolled = await Node(scroll, "Button", new { x = 0, y = 600, width = 35, height = 30 });
        var token = (await Call("create_token", new { name = "Brand/Primary", type = "Color", light = "#6750A4", dark = "#112233" })).GetProperty("tokenId").GetGuid();
        var colors = new List<Guid>();
        for (var i = 0; i < 3; i++)
            colors.Add(await Node(screen, "Frame", new { x = 100 + i * 40, y = 100, width = 30, height = 30, backgroundColor = "#6750A4" }));
        var tokenized = await Node(screen, "Frame", new { x = 100, y = 150, width = 30, height = 30, backgroundColor = new { tokenId = token } });
        var revision = await Revision();
        var report = await Call("inspect_design", new { screenId = screen, revision, limit = 100 });
        Assert.True(Has(report, "NODE_OUTSIDE_SCREEN", bad), report.GetRawText());
        var outside = Assert.Single(Items(report), i => i.GetProperty("code").GetString() == "NODE_OUTSIDE_SCREEN" && i.GetProperty("nodeId").GetGuid() == bad);
        Assert.Equal(24d, outside.GetProperty("evidence").GetProperty("outsideRight").GetDouble(), 4);
        Assert.False(Has(report, "NODE_OUTSIDE_SCREEN", hidden));
        Assert.False(Has(report, "NODE_OUTSIDE_SCREEN", scrolled));
        Assert.True(Has(report, "REPEATED_LITERAL_COLOR"));
        foreach (var color in colors) Assert.True(Has(report, "LITERAL_COLOR_HAS_TOKEN", color));
        Assert.False(Has(report, "LITERAL_COLOR_HAS_TOKEN", tokenized));
        Assert.Equal("Partial", report.GetProperty("status").GetString());
        Assert.Contains(report.GetProperty("coverage").EnumerateArray(), c => c.GetProperty("rule").GetString() == "TEXT_OVERFLOW" && c.GetProperty("status").GetString() == "NotEvaluated");
        using var http = await user.GetAsync($"/api/v1/documents/{doc}/design-inspection?screenId={screen}&revision={revision}&limit=100");
        http.EnsureSuccessStatusCode();
        var rest = await http.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(JsonElement.DeepEquals(report.GetProperty("items"), rest.GetProperty("items")));
        Assert.Equal(revision, await Revision());
        var first = await Call("inspect_design", new { screenId = screen, revision, limit = 2 });
        var second = await Call("inspect_design", new { screenId = screen, revision, limit = 2, offset = 2 });
        Assert.True(JsonElement.DeepEquals(Items(report)[2], Items(second)[0]));
        Assert.True(JsonElement.DeepEquals(Items(report)[0], Items(first)[0]));
        var dark = await Call("inspect_design", new { screenId = screen, theme = "Dark", limit = 100 });
        Assert.False(Has(dark, "LITERAL_COLOR_HAS_TOKEN"));
        var only = await Call("inspect_design", new { screenId = screen, nodeId = bad, limit = 100 });
        Assert.Single(Items(only));
        await Call("inspect_design", new { screenId = screen, nodeId = Guid.NewGuid() }, true);
        await Call("inspect_design", new { screenId = screen, limit = 101 }, true);
        var mobile = Guid.NewGuid();
        await Call("create_screen_variant", new { screenId = screen, variantId = mobile, name = "Mobile", widthRange = new { maxWidth = 350 } });
        await Call("set_screen_variant_properties", new { screenId = screen, variantId = mobile, nodeId = bad,
            properties = new { x = 20 }, expectedRevision = await Revision() });
        var responsive = await Call("inspect_design", new { screenId = screen, viewportWidth = 320, limit = 100 });
        Assert.Equal(mobile, responsive.GetProperty("activeBreakpointId").GetGuid());
        Assert.False(Has(responsive, "NODE_OUTSIDE_SCREEN", bad));
        var baseWidth = await Call("inspect_design", new { screenId = screen, viewportWidth = 350, limit = 100 });
        Assert.True(Has(baseWidth, "NODE_OUTSIDE_SCREEN", bad));
        await Call("set_node_properties", new { nodeId = bad, properties = new { x = 20 } });
        await Call("set_node_properties", new { nodeId = colors[0], properties = new { backgroundColor = new { tokenId = token } } });
        var fixedRevision = await Revision();
        var corrected = await Call("inspect_design", new { screenId = screen, limit = 100 });
        Assert.False(Has(corrected, "NODE_OUTSIDE_SCREEN", bad));
        Assert.False(Has(corrected, "REPEATED_LITERAL_COLOR"));
        Assert.False(Has(corrected, "LITERAL_COLOR_HAS_TOKEN", colors[0]));
        Assert.Equal(fixedRevision, await Revision());
        using var forbidden = server.CreateClient();
        var denied = await forbidden.GetAsync($"/api/v1/documents/{doc}/design-inspection?screenId={screen}");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }
}
