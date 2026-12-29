using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpDocumentSearchTests
{
    [Fact]
    public async Task SearchesAcrossScreensAndReplacesRichTextAtomicallyAtTheReviewedRevision()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-search-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Search" })).EnsureSuccessStatusCode();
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
        var first = (await Call("create_node", new { parentId = a, kind = "Text", name = "Price label", properties = new { text = "Hello world" } })).GetProperty("nodeId").GetGuid();
        var second = (await Call("create_node", new { parentId = b, kind = "Text" })).GetProperty("nodeId").GetGuid();
        await Call("set_node_properties", new { nodeId = second, properties = new { text = new object[] { new { text = "He", bold = true }, new { text = "llo", italic = true }, new { text = " world", underline = true } } } });
        var variant = Guid.NewGuid();
        (await user.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/add-screen-variant", new { commandId = Guid.NewGuid(), screenId = a, variantId = variant, name = "Alternate" })).EnsureSuccessStatusCode();
        (await user.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/set-screen-variant-override", new { commandId = Guid.NewGuid(), screenId = a, variantId = variant, nodeId = first, property = "text", value = new { type = "string", value = "Hello variant" } })).EnsureSuccessStatusCode();
        Assert.Equal(1, (await Call("search_nodes", new { query = "price", field = "name" })).GetProperty("total").GetInt32());
        var search = await Call("search_nodes", new { query = "HELLO", field = "text", limit = 1 });
        Assert.Equal(3, search.GetProperty("total").GetInt32());
        Assert.Equal(3, search.GetProperty("replaceableTotal").GetInt32());
        var revision = search.GetProperty("revision").GetInt64();
        var other = await Call("search_nodes", new { query = "HELLO", field = "text", limit = 1, offset = 2, revision });
        Assert.NotEqual(search.GetProperty("items")[0].GetProperty("screenId"), other.GetProperty("items")[0].GetProperty("screenId"));
        Assert.Equal(0, (await Call("search_nodes", new { query = "HELLO", field = "text", caseSensitive = true })).GetProperty("total").GetInt32());
        // An identical literal replacement is not an edit, even across formatted runs.
        var unchanged = await Call("replace_document_text", new { query = "Hello", replacement = "Hello", expectedRevision = revision }, rejected: true);
        Assert.Equal("NO_MATCHES", unchanged.GetProperty("code").GetString());
        Assert.Equal(revision, (await Call("search_nodes", new { query = "Hello", field = "text" })).GetProperty("revision").GetInt64());
        var unchangedRuns = (await Call("get_node", new { nodeId = second, fields = "properties" })).GetProperty("items")[0].GetProperty("properties").GetProperty("text").GetProperty("runs");
        Assert.Equal(3, unchangedRuns.GetArrayLength());
        Assert.Equal("He", unchangedRuns[0].GetProperty("text").GetString());
        Assert.True(unchangedRuns[1].GetProperty("italic").GetBoolean());
        var replaced = await Call("replace_document_text", new { query = "HELLO", replacement = "Hi", expectedRevision = revision });
        Assert.Equal(revision + 1, replaced.GetProperty("revision").GetInt64());
        Assert.Equal(2, replaced.GetProperty("affectedCount").GetInt32());
        Assert.Equal("REVISION_CONFLICT", (await Call("replace_document_text", new { query = "HELLO", replacement = "Hi", expectedRevision = revision }, rejected: true)).GetProperty("code").GetString());
        Assert.Equal(3, (await Call("search_nodes", new { query = "Hi", field = "text" })).GetProperty("total").GetInt32());
        var details = (await Call("get_node", new { nodeId = second, fields = "properties" })).GetProperty("items")[0].GetProperty("properties").GetProperty("text");
        var runs = details.GetProperty("runs");
        Assert.Equal("Hi", runs[0].GetProperty("text").GetString());
        Assert.True(runs[0].GetProperty("bold").GetBoolean());
        Assert.Equal(" world", runs[1].GetProperty("text").GetString());
        Assert.True(runs[1].GetProperty("underline").GetBoolean());
        (await user.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/undo", new { commandId = Guid.NewGuid() })).EnsureSuccessStatusCode();
        Assert.Equal(3, (await Call("search_nodes", new { query = "Hello", field = "text" })).GetProperty("total").GetInt32());
        Assert.Equal("Hello world", (await Call("get_node", new { nodeId = first, fields = "properties" })).GetProperty("items")[0].GetProperty("properties").GetProperty("text").GetProperty("value").GetString());
        // Case-insensitive replacement may change one occurrence while leaving another unchanged.
        var mixed = await Call("set_node_properties", new { nodeId = second, properties = new { text = new object[] { new { text = "He", bold = true }, new { text = "llo", italic = true }, new { text = " hello", underline = true } } } });
        var mixedReplacement = await Call("replace_document_text", new { query = "Hello", replacement = "Hello", expectedRevision = mixed.GetProperty("revision").GetInt64() });
        Assert.Equal(1, mixedReplacement.GetProperty("affectedCount").GetInt32());
        var mixedRuns = (await Call("get_node", new { nodeId = second, fields = "properties" })).GetProperty("items")[0].GetProperty("properties").GetProperty("text").GetProperty("runs");
        Assert.Equal(3, mixedRuns.GetArrayLength());
        Assert.Equal("He", mixedRuns[0].GetProperty("text").GetString());
        Assert.Equal("llo", mixedRuns[1].GetProperty("text").GetString());
        Assert.True(mixedRuns[1].GetProperty("italic").GetBoolean());
        Assert.Equal(" Hello", mixedRuns[2].GetProperty("text").GetString());

    }
}
