using System.Text.Json;
using FigVam.Domain.Documents;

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
}
