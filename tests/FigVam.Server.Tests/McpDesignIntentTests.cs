using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpDesignIntentTests
{
    [Fact]
    public async Task FlatToolsReadAndWriteOnlyAuthoredIntentAndSupportBatchAndHistory()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-intents-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "SOS" })).EnsureSuccessStatusCode();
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
            Assert.True(rejected == (result.IsError == true), name + ": " + result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }
        var tools = await mcp.ListToolsAsync();
        foreach (var name in new[] { "set_design_intent", "list_design_intents" })
        {
            var tool = Assert.Single(tools, t => t.Name == name);
            Assert.DoesNotContain("\"$ref\"", tool.JsonSchema.GetRawText());
            Assert.DoesNotContain("\"items\"", tool.JsonSchema.GetRawText());
            Assert.True(tool.JsonSchema.GetRawText().Length < 1400);
        }
        Assert.Equal(0, (await Call("list_design_intents")).GetProperty("total").GetInt32());
        var page = (await Call("create_page", new { name = "Main" })).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, width = 400, height = 800 })).GetProperty("screenId").GetGuid();
        var button = (await Call("create_node", new { parentId = screen, kind = "Button", name = "SOS", properties = new { text = "SOS" } })).GetProperty("nodeId").GetGuid();
        var gear = (await Call("create_node", new { parentId = screen, kind = "Button", name = "Settings" })).GetProperty("nodeId").GetGuid();
        await Call("set_design_intent", new { targetId = doc, userIntent = "Emergency assistance" });
        await Call("set_design_intent", new { targetId = screen, userIntent = "Single clear action" });
        var before = (await Call("get_document")).GetProperty("revision").GetInt64();
        await Call("execute_batch", new { expectedRevision = before, operations = new[]
        {
            new { id = "note", command = "set_design_intent", arguments = new { targetId = button, userIntent = "Large red button", designRationale = "High contrast" } }
        } });
        var all = await Call("list_design_intents");
        Assert.Equal(3, all.GetProperty("total").GetInt32());
        var items = all.GetProperty("items").EnumerateArray().ToArray();
        Assert.DoesNotContain(items, i => i.GetProperty("id").GetGuid() == gear);
        var found = Assert.Single(items, i => i.GetProperty("id").GetGuid() == button);
        Assert.Equal("Large red button", found.GetProperty("intent").GetProperty("userIntent").GetString());
        Assert.False(found.TryGetProperty("properties", out _));
        Assert.Equal(2, (await Call("list_design_intents", new { screenId = screen })).GetProperty("total").GetInt32());
        var node = await Call("get_node", new { nodeId = button, fields = "name,intent" });
        Assert.Equal("High contrast", node.GetProperty("items")[0].GetProperty("intent").GetProperty("designRationale").GetString());
        await Call("set_design_intent", new { targetId = button });
        Assert.Equal(2, (await Call("list_design_intents")).GetProperty("total").GetInt32());
        (await user.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/undo", new { commandId = Guid.NewGuid() })).EnsureSuccessStatusCode();
        Assert.Equal(3, (await Call("list_design_intents")).GetProperty("total").GetInt32());
        var invalid = await Call("set_design_intent", new { targetId = button, userIntent = new string('x', 1025) }, true);
        Assert.Equal("INVALID_DESIGN_INTENT", invalid.GetProperty("code").GetString());
        var old = await Call("list_design_intents", new { revision = before });
        Assert.Equal(2, old.GetProperty("total").GetInt32());
    }
}
