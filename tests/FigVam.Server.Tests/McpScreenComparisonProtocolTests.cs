using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Application.Documents;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpScreenComparisonProtocolTests
{
    [Fact]
    public async Task CompareSavedAndTransientScreenshotsInBothDirectionsWithExactSessionState()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(ServerTestIdentity.Production(key));
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Compare" })).EnsureSuccessStatusCode();
        var grant = await (await user.GrantDocumentAsync(doc)).Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(grant.GetProperty("endpoint").GetString()!), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + grant.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Call(string name, object? args = null, bool error = false)
        {
            var r = await mcp.CallToolAsync(name, JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value));
            Assert.True((r.IsError == true) == error, $"{name}: {r.StructuredContent}");
            return r;
        }
        static JsonElement Data(CallToolResult r) => r.StructuredContent!.Value;
        static string Png(CallToolResult r) => Convert.ToBase64String(Assert.Single(r.Content.OfType<ImageContentBlock>()).DecodedData.ToArray());
        var tools = await mcp.ListToolsAsync();
        Assert.True(tools.Single(t => t.Name == "compare_screen").ProtocolTool.Annotations?.ReadOnlyHint);
        var pageId = Data(await Call("create_page", new { name = "Page" })).GetProperty("pageId").GetGuid();
        var screenId = Data(await Call("create_screen", new { pageId, name = "Screen", width = 420, height = 260 })).GetProperty("screenId").GetGuid();
        var nodeId = Data(await Call("create_node", new { parentId = screenId, kind = "Text", name = "Heading",
            properties = new { x = 35, y = 50, width = 340, height = 50, text = "Workspace overview", fontSize = 26, fontWeight = "Bold" } })).GetProperty("nodeId").GetGuid();
        var reference = Png(await Call("render_screen", new { screenId }));
        var externalAssetId = Guid.NewGuid();
        await Call("upload_asset", new { assetId = externalAssetId, contentType = "image/png", contentBase64 = reference, name = "References/Initial" });
        var equal = Data(await Call("compare_screen", new { screenId, externalAssetId }));
        Assert.Equal(0, equal.GetProperty("exactChangedPixels").GetInt32());
        Assert.Equal(0, equal.GetProperty("antialiasingPixels").GetInt32());
        Assert.Equal(0, equal.GetProperty("renderDiagnostics").GetArrayLength());
        await Call("set_node_properties", new { nodeId, properties = new { y = 57 } });
        var documentRevision = Data(await Call("get_document")).GetProperty("revision").GetInt64();
        var preview = Data(await Call("simulate_preview", new { screenId, events = Array.Empty<object>() }));
        var previewSessionId = preview.GetProperty("sessionId").GetGuid();
        var previewSessionVersion = preview.GetProperty("sessionVersion").GetInt64();
        var forward = await Call("compare_screen", new { previewSessionId, previewSessionVersion, externalAssetId, includeImage = true });
        Assert.Single(forward.Content.OfType<ImageContentBlock>());
        var f = Data(forward);
        Assert.Equal(documentRevision, f.GetProperty("revision").GetInt64());
        Assert.True(f.GetProperty("exactChangedPixels").GetInt32() > 0);
        Assert.Equal(f.GetProperty("changedPixels").GetInt32(), f.GetProperty("motionExplainedPixels").GetInt32() +
            f.GetProperty("antialiasingPixels").GetInt32() + f.GetProperty("residualPixels").GetInt32());
        var fm = f.GetProperty("motions").EnumerateArray().Single(m => m.GetProperty("dx").GetInt32() == 0 && m.GetProperty("dy").GetInt32() == -7);
        Assert.Contains(fm.GetProperty("previewNodes").EnumerateArray(), n => n.GetProperty("nodeId").GetGuid() == nodeId);
        var inverse = Data(await Call("compare_screen", new { previewSessionId, previewSessionVersion,
            contentType = "image/png", contentBase64 = reference, referenceSide = "Preview" }));
        Assert.Equal("Preview", inverse.GetProperty("referenceSide").GetString());
        Assert.Contains(inverse.GetProperty("motions").EnumerateArray(), m => m.GetProperty("dx").GetInt32() == 0 && m.GetProperty("dy").GetInt32() == 7);
        Assert.Equal(f.GetProperty("exactChangedPixels").GetInt32(), inverse.GetProperty("exactChangedPixels").GetInt32());
        Assert.Equal(f.GetProperty("externalSha256").GetString(), inverse.GetProperty("externalSha256").GetString());
        var wrongSize = Convert.ToBase64String(SafeRasterImage.EncodeRgbaPng(1, 1, [255, 255, 255, 255], CancellationToken.None));
        Assert.Equal("COMPARISON_SIZE_MISMATCH", Data(await Call("compare_screen", new { screenId, contentBase64 = wrongSize, contentType = "image/png" }, true)).GetProperty("code").GetString());
        Assert.Equal("COMPARISON_REFERENCE_CHANGED", Data(await Call("compare_screen", new { screenId, externalAssetId, expectedExternalSha256 = new string('0',64) }, true)).GetProperty("code").GetString());
        Assert.Equal("PREVIEW_VERSION_CONFLICT", Data(await Call("compare_screen", new { previewSessionId, previewSessionVersion = previewSessionVersion + 1, externalAssetId }, true)).GetProperty("code").GetString());
        var rest = await user.PostAsJsonAsync($"/api/v1/documents/{doc}/preview/compare", new { previewSessionId, previewSessionVersion, externalAssetId });
        Assert.Equal(HttpStatusCode.NotFound, rest.StatusCode); // MCP session is not the browser owner's session.
        Assert.Equal(documentRevision, Data(await Call("get_document")).GetProperty("revision").GetInt64());
        Assert.Equal(1, Data(await Call("list_assets")).GetProperty("assetsTotal").GetInt32());
    }
}
