using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Domain.Documents;
using FigVam.Server.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpPathTests
{
    private static NodePathValue Parse(string text, NodePathValue? previous = null) => McpPathData.Parse(JsonSerializer.SerializeToElement(text), previous);
    [Theory]
    [InlineData("M 0 1 L 0.3 1 C 0.5 0 0.7 0 1 1")]
    [InlineData("M 0 0 L 1 0 L 1 1 Z")]
    [InlineData("M 0 0 L 1 0 L 1 1 C 0.6 1 0 0.4 0 0 Z")]
    [InlineData("M0,0 L1,1")]
    public void PathDataRoundTripsRealGeometry(string input)
    {
        var path = Parse(input);
        Assert.True(path.IsValid());
        Assert.Equal(path, Parse(McpPathData.Format(path)));
    }

    [Theory]
    [InlineData("M 0 0")]
    [InlineData("M 0 0 L 1 1 Z")]
    [InlineData("M 0 0 A 1 1 0 0 1 1 1")]
    [InlineData("M 0 0 L 1.1 1")]
    [InlineData("M 0 0 C 10 0 1 1 1 1")]
    [InlineData("M 0 0 L NaN 1")]
    [InlineData("M 0 0 L 1 1 <script>")]
    [InlineData("M 0 0 L 0.1.2")]
    [InlineData("M 0 0 L 1 1 Z L 0 0")]
    public void InvalidOrUnsupportedPathDataIsRejected(string input) =>
        Assert.Equal("INVALID_PROPERTY_VALUE", Assert.Throws<McpContractException>(() => Parse(input)).Code);

    [Fact]
    public void ReadingAndWritingIdenticalPathPreservesIndependentAlignedHandles()
    {
        var native = new NodePathValue(false, [new(0,0), new(.5,.5,new(.25,.5),new(.75,.5),false),new(1,1)]);
        Assert.Equal(native, Parse(McpPathData.Format(native), native));
        Assert.True(Parse(McpPathData.Format(native)).Points[1].Smooth);
    }

    [Fact]
    public async Task CreateEditConvertAndUndoThroughRealMcpAtConfirmedRevision()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Path editor tests" })).EnsureSuccessStatusCode();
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
            Assert.Equal(error, result.IsError == true);
            return result.StructuredContent!.Value;
        }
        var tools = await mcp.ListToolsAsync();
        Assert.Contains(tools, tool => tool.Name == "convert_shape_to_path");
        foreach (var toolName in new[] { "create_path", "set_path" })
        {
            var tool = Assert.Single(tools, t => t.Name == toolName);
            Assert.Contains(tool.JsonSchema.GetProperty("required").EnumerateArray(), p => p.GetString() == "pathData");
            Assert.Equal("string", tool.JsonSchema.GetProperty("properties").GetProperty("pathData").GetProperty("type").GetString());
        }
        var schema = await Call("get_node_schema", new { kind = "Path", detail = "full", properties = new[] { "pathData" } });
        Assert.Equal("string", schema.GetProperty("properties").GetProperty("pathData").GetProperty("inputSchema").GetProperty("type").GetString());
        var page = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        const string first = "M 0 1 L 0.3 1 C 0.5 0 0.7 0 1 1";
        var created = await Call("create_path", new { parentId = screen, pathData = first, width = 200, height = 100 });
        var id = created.GetProperty("nodeId").GetGuid();
        async Task<string?> Path(Guid node) => (await Call("get_node", new { nodeId = node, depth = 0, propertyNames = new[] { "pathData" } })).GetProperty("items")[0].GetProperty("properties").GetProperty("pathData").GetString();
        Assert.Equal(first, await Path(id));
        var revision = created.GetProperty("revision").GetInt64();
        await Call("set_path", new { nodeId = id, expectedRevision = revision, pathData = "M 0 0 Q 1 1 0 0" }, true);
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());
        const string second = "M 0 1 L 0.3 1 C 0.5 0 0.7 0 1 0.8";
        await Call("set_path", new { nodeId = id, expectedRevision = revision, pathData = second });
        Assert.Equal(second, await Path(id));
        await Call("undo_document", new { documentId = doc, commandId = Guid.NewGuid() }); Assert.Equal(first, await Path(id));
        await Call("redo_document", new { documentId = doc, commandId = Guid.NewGuid() }); Assert.Equal(second, await Path(id));
        var ellipse = await Call("create_node", new { parentId = screen, kind = "Ellipse", properties = new { x = 20, y = 30, width = 120, height = 70, backgroundColor = "#FF3300" } });
        var ellipseId = ellipse.GetProperty("nodeId").GetGuid();
        var converted = await Call("convert_shape_to_path", new { nodeId = ellipseId, expectedRevision = ellipse.GetProperty("revision").GetInt64() });
        Assert.Equal(ellipseId, converted.GetProperty("nodeId").GetGuid());
        var ellipsePath = Parse((await Path(ellipseId))!);
        Assert.True(ellipsePath.Closed); Assert.Equal(4, ellipsePath.Points.Count); Assert.All(ellipsePath.Points, p => Assert.True(p.Smooth));
        var rect = await Call("create_node", new { parentId = screen, kind = "Frame", properties = new { cornerRadius = 10, width = 100, height = 60 } });
        var rectId = rect.GetProperty("nodeId").GetGuid();
        await Call("convert_shape_to_path", new { nodeId = rectId, expectedRevision = rect.GetProperty("revision").GetInt64() });
        Assert.Equal(8, Parse((await Path(rectId))!).Points.Count);
        var arrow = await Call("create_node", new { parentId = screen, kind = "Line", properties = new { endArrow = "Filled" } });
        await Call("convert_shape_to_path", new { nodeId = arrow.GetProperty("nodeId").GetGuid(), expectedRevision = arrow.GetProperty("revision").GetInt64() }, true);
        Assert.Equal(arrow.GetProperty("revision").GetInt64(), (await Call("get_document")).GetProperty("revision").GetInt64());
        var image = await mcp.CallToolAsync("render_screen", new Dictionary<string, object?> { ["screenId"] = screen });
        Assert.True(image.IsError != true, image.StructuredContent?.GetRawText());
        var png = Assert.Single(image.Content.OfType<ImageContentBlock>());
        Assert.Equal("OK", ScreenCaptureResult.FromPng(png.DecodedData.ToArray()).Code);
    }
}
