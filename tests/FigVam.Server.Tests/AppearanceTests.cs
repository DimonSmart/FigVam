using System.Text.Json;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class AppearanceTests
{
    [Fact]
    public void ListRoundTripIsStructuralAndOrderMatters()
    {
        NodePropertyValue original = new NodeFillsValue([
            new(Guid.NewGuid(), new LinearPaint(90, [
                new(0, new(1, 2, 3)), new(1, TokenId: Guid.NewGuid())
            ])),
            new(Guid.NewGuid(), new SolidPaint(new(5, 6, 7)), Enabled: false)
        ]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var restored = JsonSerializer.Deserialize<NodePropertyValue>(JsonSerializer.Serialize(original, options), options);
        Assert.True(DocumentStructuralEquality.Equal(original, restored));
        var fills = Assert.IsType<NodeFillsValue>(restored);
        Assert.True(AppearanceValidation.ValidFills(fills.Layers));
        Assert.False(DocumentStructuralEquality.Equal(original, fills with { Layers = fills.Layers.Reverse().ToArray() }));
        Assert.False(AppearanceValidation.ValidFills([fills.Layers[0], fills.Layers[0]]));
    }

    [Fact]
    public void InvalidPaintAndEffectInputsAreRejected()
    {
        Assert.False(new SolidPaint().IsValid());
        Assert.False(new SolidPaint(new(1, 2, 3), Guid.NewGuid()).IsValid());
        Assert.False(new RadialPaint([new(0, new(1, 2, 3))]).IsValid());
        Assert.False(new ImagePaint(Guid.NewGuid(), "Tile").IsValid());
        Assert.False(new BlurEffect(false, 257).IsValid());
        Assert.False(new ShadowEffect(false).IsValid());
        Assert.True(new BlurEffect(true, TokenId: Guid.NewGuid()).IsValid());
        Assert.True(AppearanceValidation.ValidFills([]));
    }

    [Fact]
    public void CompactMcpPaintAndEffectsRoundTripAndExposeSchemas()
    {
        JsonElement Parse(string input) => JsonSerializer.Deserialize<JsonElement>(input);
        var fillTokenId = Guid.NewGuid();
        var fills = McpAppearanceInput.Fills(Parse("""
            [{"kind":"solid","color":"#FFFF00"},{"kind":"linear","angle":90,"stops":[{"position":0,"color":"#001122"},{"position":1,"color":"#CCDDEE"}]},{"tokenId":"TOKEN"}]
            """.Replace("TOKEN", fillTokenId.ToString())));
        Assert.True(AppearanceValidation.ValidFills(fills.Layers));
        Assert.Equal(fillTokenId, fills.Layers[2].TokenId);
        Assert.IsType<LinearPaint>(fills.Layers[1].Paint);
        var effects = McpAppearanceInput.Effects(Parse("""
            [{"kind":"shadow","offsetX":0,"offsetY":4,"blurRadius":8,"spreadRadius":0,"color":"#00000040"},{"kind":"blur","radius":3,"background":true}]
            """));
        Assert.True(AppearanceValidation.ValidEffects(effects.Layers));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (NodePropertyValue value in new NodePropertyValue[] { fills, effects })
        {
            var json = JsonSerializer.SerializeToElement(value, options);
            NodePropertyValue parsed = value is NodeFillsValue ? McpAppearanceInput.Fills(json) : McpAppearanceInput.Effects(json);
            Assert.True(DocumentStructuralEquality.Equal(value, parsed));
        }
        var token = McpPropertyAdapter.Token(TokenType.Fill, Parse("""{"kind":"solid","color":"#123456"}"""));
        Assert.IsType<SolidPaint>(Assert.IsType<FillValue>(Assert.IsType<LiteralTokenValue>(token).Value).Paint);
        Assert.Throws<JsonException>(() => McpAppearanceInput.Fills(Parse("""[{"kind":"solid","color":"#000000","radius":3}]""")));
        Assert.NotEmpty(McpPropertyContracts.InputSchema(new(NodePropertyType.Fills)).ToJsonString());
        Assert.NotEmpty(McpPropertyContracts.InputSchema(new(NodePropertyType.Effects)).ToJsonString());
        Assert.NotEmpty(McpPropertyContracts.TokenInputSchema(TokenType.Fill).ToJsonString());
    }
    [Fact]
    public async Task FillTokensAndLayersAreValidatedAndRoundTripThroughRealMcp()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Appearance workflow" })).EnsureSuccessStatusCode();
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
        var page = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var color = (await Call("create_token", new { name = "brand.base", type = "Color", light = "#4466AA", dark = "#AACCFF" })).GetProperty("tokenId").GetGuid();
        var paint = new { kind = "solid", colorTokenId = color };
        var fill = (await Call("create_token", new { name = "brand.paint", type = "Fill", light = paint, dark = paint })).GetProperty("tokenId").GetGuid();
        var node = (await Call("create_node", new { parentId = screen, kind = "Frame", properties = new { backgroundColor = "#000000", fills = new object[] { new { tokenId = fill }, new { kind = "solid", color = "#FFFF00" } }, effects = new object[] { new { kind = "shadow", offsetX = 0, offsetY = 4, blurRadius = 8, spreadRadius = 0, color = "#00000040" }, new { kind = "blur", radius = 3 } } } })).GetProperty("nodeId").GetGuid();
        async Task<JsonElement> Read() => (await Call("get_node", new { nodeId = node })).GetProperty("items")[0].GetProperty("properties");
        var props = await Read();
        var first = props.GetProperty("fills");
        Assert.Equal(fill, first.GetProperty("layers")[0].GetProperty("tokenId").GetGuid());
        Assert.NotEqual(Guid.Empty, first.GetProperty("layers")[0].GetProperty("id").GetGuid());
        await Call("set_node_properties", new { nodeId = node, properties = new { fills = first, effects = props.GetProperty("effects") } });
        Assert.Equal(first.GetRawText(), (await Read()).GetProperty("fills").GetRawText());
        var revision = (await Call("get_document")).GetProperty("revision").GetInt64();
        await Call("set_node_properties", new { nodeId = node, properties = new { fills = new[] { new { kind = "solid", color = "#FF0000", colorTokenId = color } } } }, true);
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());
        await Call("delete_token", new { tokenId = color, expectedRevision = revision }, true);
        await Call("delete_token", new { tokenId = fill, expectedRevision = revision }, true);
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());
        await Call("set_node_properties", new { nodeId = node, properties = new { fills = Array.Empty<object>() } });
        Assert.Empty((await Read()).GetProperty("fills").GetProperty("layers").EnumerateArray());
        await Call("undo_document", new { documentId = doc, commandId = Guid.NewGuid() });
        Assert.Equal(first.GetRawText(), (await Read()).GetProperty("fills").GetRawText());
    }
}
