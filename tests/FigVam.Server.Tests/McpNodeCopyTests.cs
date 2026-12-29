using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpNodeCopyTests
{
    [Fact]
    public async Task CopiesHistoricalSubtreeAcrossScreensWithNewIdsAndOneUndo()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-copy-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Copy" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<JsonElement> Call(string name, object? args = null, bool rejected = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, values);
            Assert.Equal(rejected, result.IsError == true);
            return result.StructuredContent!.Value;
        }
        var page = (await Call("create_page", new { name = "Page" })).GetProperty("pageId").GetGuid();
        var a = (await Call("create_screen", new { pageId = page, width = 400, height = 600 })).GetProperty("screenId").GetGuid();
        var b = (await Call("create_screen", new { pageId = page, width = 400, height = 600 })).GetProperty("screenId").GetGuid();
        var frame = (await Call("create_node", new { parentId = a, kind = "Frame" })).GetProperty("nodeId").GetGuid();
        var child = (await Call("create_node", new { parentId = frame, kind = "Text", properties = new { text = "Original" } })).GetProperty("nodeId").GetGuid();
        var input = (await Call("create_node", new { parentId = frame, kind = "TextInput" })).GetProperty("nodeId").GetGuid();
        var button = (await Call("create_node", new { parentId = a, kind = "Button", properties = new { text = "Action" } })).GetProperty("nodeId").GetGuid();
        await Call("create_scenario", new { screenId = a, nodeId = button, @event = "Click", actions = new[] { new { type = "setDemoValue", nodeId = input, value = "Copied action" } } });
        await Call("set_design_intent", new { targetId = child, userIntent = "Keep original" });
        var rev = (await Call("get_document")).GetProperty("revision").GetInt64();
        await Call("set_node_properties", new { nodeId = child, properties = new { text = "Changed" } });
        var now = (await Call("get_document")).GetProperty("revision").GetInt64();
        var rejected = await Call("copy_nodes", new { nodeIds = new[] { button }, targetParentId = b, expectedRevision = now }, rejected: true);
        Assert.Equal("INVALID_SCENARIO", rejected.GetProperty("code").GetString());
        var commandId = Guid.NewGuid();
        var args = new { nodeIds = new[] { frame, button }, targetParentId = b, sourceRevision = rev, expectedRevision = now, commandId };
        var copied = await Call("copy_nodes", args);
        var ids = copied.GetProperty("nodeIds").EnumerateArray().Select(i => i.GetGuid()).ToArray();
        Assert.Equal(2, ids.Length);
        Assert.DoesNotContain(frame, ids);
        Assert.Equal(now + 1, copied.GetProperty("revision").GetInt64());
        Assert.Equal(copied.GetRawText(), (await Call("copy_nodes", args)).GetRawText());
        var root = await Call("get_node", new { nodeId = ids[0], fields = "name,childCount", depth = 1 });
        var children = root.GetProperty("items")[0].GetProperty("children");
        var nested = children[0].GetProperty("id").GetGuid();
        var copiedInput = children[1].GetProperty("id").GetGuid();
        var scenarios = await Call("list_scenarios", new { screenId = b });
        var reaction = Assert.Single(scenarios.GetProperty("items").EnumerateArray());
        Assert.Equal(ids[1], reaction.GetProperty("nodeId").GetGuid());
        Assert.Equal(copiedInput, reaction.GetProperty("actions")[0].GetProperty("nodeId").GetGuid());
        Assert.NotEqual(child, nested);
        var detail = (await Call("get_node", new { nodeId = nested, fields = "properties,intent" })).GetProperty("items")[0];
        Assert.Equal("Original", detail.GetProperty("properties").GetProperty("text").GetProperty("value").GetString());
        Assert.Equal("Keep original", detail.GetProperty("intent").GetProperty("userIntent").GetString());
        (await user.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/undo", new { commandId = Guid.NewGuid() })).EnsureSuccessStatusCode();
        await Call("get_node", new { nodeId = ids[0] }, rejected: true);
    }
}
