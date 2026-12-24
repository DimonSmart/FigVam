using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpSmallModelWorkflowTests
{
    [Fact]
    public async Task DiscoverCreateCoverAndSaveRunnableDemoWithExplicitDocumentTargets()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-model-workflow-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        (await user.PutAsJsonAsync(McpTestAccess.Path, new { enabled = true })).EnsureSuccessStatusCode();
        var grant = await (await user.PostAsJsonAsync(McpTestAccess.Path + "/tokens", new { name = "Small model workflow" })).Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(grant.GetProperty("endpoint").GetString()!), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + grant.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Raw(string name, object? arguments = null, bool error = false)
        {
            var values = JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            values["responseFormat"] = "structured";
            var result = await mcp.CallToolAsync(name, values);
            Assert.True((result.IsError == true) == error, name + ": " + result.StructuredContent?.GetRawText());
            return result;
        }
        async Task<JsonElement> Call(string name, object? arguments = null, bool error = false)
            => (await Raw(name, arguments, error)).StructuredContent!.Value;
        static void Budget(JsonElement result, int bytes) => Assert.True(Encoding.UTF8.GetByteCount(result.GetRawText()) <= bytes, result.GetRawText());
        Assert.Empty((await Call("list_documents")).GetProperty("items").EnumerateArray());
        var initialDiscovery = await Call("list_commands");
        Assert.Equal(10, initialDiscovery.GetProperty("items").GetArrayLength());
        Budget(initialDiscovery, 6144);
        var discovery = await Call("list_commands", new { search = "cover", limit = 5 });
        Assert.Equal("set_document_cover", discovery.GetProperty("items")[0].GetProperty("name").GetString());
        Assert.True((await Call("get_command_schema", new { command = "execute_batch", section = "summary" })).GetProperty("mutatesDocument").GetBoolean());
        Budget(discovery, 4096);
        Budget(await Call("get_command_schema", new { command = "create_document", section = "input" }), 4096);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await Call("create_document", new { newDocumentId = first, name = "First prototype" });
        await Call("create_document", new { newDocumentId = second, name = "Second prototype" });
        Assert.Equal("DOCUMENT_TARGET_REQUIRED", (await Call("get_document", error: true)).GetProperty("code").GetString());
        async Task<long> Revision(Guid document) => (await Call("get_document", new { targetDocumentId = document })).GetProperty("revision").GetInt64();
        var firstAsset = Guid.NewGuid();
        var secondAsset = Guid.NewGuid();
        const string svg = """<svg xmlns="http://www.w3.org/2000/svg" width="160" height="80"><rect width="160" height="80" fill="red"/></svg>""";
        await Call("upload_asset", new { targetDocumentId = first, assetId = firstAsset, svg });
        await Call("upload_asset", new { targetDocumentId = second, assetId = secondAsset, svg });
        var before = await Revision(second);
        await Call("set_document_cover", new { targetDocumentId = second, assetId = firstAsset, expectedRevision = before }, true);
        Assert.Equal(before, await Revision(second));
        await Call("set_document_cover", new { targetDocumentId = second, assetId = secondAsset, expectedRevision = before });
        var firstAssets = await Call("list_assets", new { targetDocumentId = first });
        Assert.False(firstAssets.TryGetProperty("coverAssetId", out var cover) && cover.ValueKind != JsonValueKind.Null);
        Assert.Equal(secondAsset, (await Call("list_assets", new { targetDocumentId = second })).GetProperty("coverAssetId").GetGuid());
        var preview = await Raw("get_asset_preview", new { targetDocumentId = second, assetId = secondAsset, maxSize = 128 });
        Assert.NotNull(preview.StructuredContent);
        Assert.Single(preview.Content.OfType<ImageContentBlock>());
        Assert.Empty(preview.Content.OfType<TextContentBlock>());
        var pageId = (await Call("create_page", new { targetDocumentId = second, name = "Flow" })).GetProperty("pageId").GetGuid();
        var source = (await Call("create_screen", new { targetDocumentId = second, pageId, name = "Start", width = 320, height = 480 })).GetProperty("screenId").GetGuid();
        var done = (await Call("create_screen", new { targetDocumentId = second, pageId, name = "Done", width = 320, height = 480 })).GetProperty("screenId").GetGuid();
        var button = (await Call("create_node", new { targetDocumentId = second, parentId = source, kind = "Button", properties = new { text = "Continue" } })).GetProperty("nodeId").GetGuid();
        await Call("create_scenario", new { targetDocumentId = second, screenId = source, nodeId = button, @event = "Click", actions = new[] { new { type = "navigate", screenId = done } } });
        var start = await Call("simulate_preview", new { targetDocumentId = second, screenId = source, events = Array.Empty<object>() });
        Budget(start, 2048);
        var next = await Call("simulate_preview", new { targetDocumentId = second, sessionId = start.GetProperty("sessionId").GetGuid(), sessionVersion = start.GetProperty("sessionVersion").GetInt64(), operationId = Guid.NewGuid(), events = new[] { new { nodeId = button, @event = "Click" } } });
        Assert.Equal(done, next.GetProperty("activeScreenId").GetGuid());
        Budget(next, 2048);
        const string markdown = "# Demo\n## Continue\n```figvam\nclick @continue\nexpect screen @done\n```\n## Complete\n```figvam\nrequire screen @done\n```";
        var bindings = new { @continue = new { screenId = source, nodeId = button }, done = new { screenId = done } };
        await Call("validate_guided_scenario", new { targetDocumentId = second, startScreenId = source, markdown, bindings });
        var scenarioId = Guid.NewGuid();
        await Call("create_guided_scenario", new { targetDocumentId = second, scenarioId, commandId = Guid.NewGuid(), expectedRevision = await Revision(second), startScreenId = source, markdown, bindings });
        var saved = await Call("list_guided_scenarios", new { targetDocumentId = second });
        Assert.Equal(scenarioId, saved.GetProperty("items")[0].GetProperty("scenarioId").GetGuid());
        var run = await Call("run_guided_scenario", new { targetDocumentId = second, scenarioId });
        Assert.Equal("Completed", run.GetProperty("runStatus").GetString());
        Assert.Equal(done, run.GetProperty("activeScreenId").GetGuid());
        Assert.Equal(0, (await Call("list_guided_scenarios", new { targetDocumentId = first })).GetProperty("total").GetInt32());
    }
}
