using System.Text.Json;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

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
}
