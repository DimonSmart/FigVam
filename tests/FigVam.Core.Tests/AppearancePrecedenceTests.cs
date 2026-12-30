using FigVam.Application.Documents;
using FigVam.Domain.Documents;

namespace FigVam.Core.Tests;

public sealed class AppearancePrecedenceTests
{
    private static readonly VisualNodeProfile Profile = new();
    private static readonly DocumentActor Actor = new("owner") { Source = "MCP" };

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LegacyWritesAreRejectedWhileACollectionIsPresentAndResetRestoresLegacy(bool effects, bool empty)
    {
        var stack = effects ? "effects" : "fills";
        var legacy = effects ? "layerBlur" : "backgroundColor";
        NodePropertyValue oldValue = effects ? new NodeNumberValue(2) : new NodeColorValue(20, 30, 40);
        NodePropertyValue newValue = effects ? new NodeNumberValue(6) : new NodeColorValue(200, 30, 40);
        NodePropertyValue collection = effects
            ? new NodeEffectsValue(empty ? [] : [new(Guid.NewGuid(), new BlurEffect(false, 4))])
            : new NodeFillsValue(empty ? [] : [new(Guid.NewGuid(), new SolidPaint(new(5, 6, 7)))]);
        NodePropertyValue emptyCollection = effects ? new NodeEffectsValue([]) : new NodeFillsValue([]);
        var node = new NodeStructure(Guid.NewGuid(), "Frame", []);
        node = node with { Properties = node.Properties.Add(legacy, oldValue).Add(stack, collection) };
        var screen = new ScreenStructure(Guid.NewGuid(), [node.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [node]);
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        var read = await new DocumentFileReader(Profile).ReadJsonAsync(new MemoryStream(DocumentJsonFormat.Serialize(new(1, 0, null, doc))));
        Assert.Empty(read.Diagnostics);
        var journal = new InMemoryDocumentJournal(doc);
        var handler = new DocumentCommandHandler(journal, journal, Profile);
        var rejected = await handler.HandleAsync(new SetNodePropertiesCommand(doc.Id, Guid.NewGuid(), node.Id,
            new Dictionary<string, NodePropertyValue> { [legacy] = newValue, ["opacity"] = new NodeNumberValue(.5) }), Actor);
        Assert.Equal("INVALID_PROPERTY_VALUE", rejected.Code);
        Assert.Equal(legacy, rejected.Property);
        Assert.Contains(stack, rejected.Explanation!);
        Assert.Equal("INVALID_PROPERTY_VALUE", (await handler.HandleAsync(new SetNodePropertyCommand(doc.Id, Guid.NewGuid(), node.Id, legacy, newValue), Actor)).Code);
        Assert.Equal(0, journal.Writes);
        Assert.Equal(oldValue, journal.State.Document.Nodes[0].Properties[legacy]);
        Assert.False(journal.State.Document.Nodes[0].Properties.ContainsKey("opacity"));
        Assert.True((await handler.HandleAsync(new SetNodePropertiesCommand(doc.Id, Guid.NewGuid(), node.Id,
            new Dictionary<string, NodePropertyValue> { [stack] = emptyCollection }), Actor)).Accepted);
        Assert.True((await handler.HandleAsync(new RemoveNodePropertiesCommand(doc.Id, Guid.NewGuid(), node.Id, [stack], 1), Actor)).Accepted);
        Assert.Equal(oldValue, journal.State.Document.Nodes[0].Properties[legacy]);
        Assert.False(journal.State.Document.Nodes[0].Properties.ContainsKey(stack));
        Assert.True((await handler.HandleAsync(new SetNodePropertyCommand(doc.Id, Guid.NewGuid(), node.Id, legacy, newValue), Actor)).Accepted);
        Assert.Equal(newValue, journal.State.Document.Nodes[0].Properties[legacy]);
    }

    [Fact]
    public async Task VariantCannotWriteMaskedLegacyPropertyButCanOverrideTheCollection()
    {
        var node = new NodeStructure(Guid.NewGuid(), "Frame", []);
        node = node with { Properties = node.Properties.Add("fills", new NodeFillsValue([])) };
        var variant = new ScreenVariant(Guid.NewGuid(), "Alternative", []);
        var screen = new ScreenStructure(Guid.NewGuid(), [node.Id], new(800, 600)) { Variants = [variant] };
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [node]);
        var journal = new InMemoryDocumentJournal(doc);
        var handler = new DocumentCommandHandler(journal, journal, Profile);
        var ink = new NodeColorValue(255, 0, 0);
        var rejected = await handler.HandleAsync(new SetScreenVariantPropertiesCommand(doc.Id, Guid.NewGuid(), screen.Id, variant.Id, node.Id,
            new Dictionary<string, NodePropertyValue> { ["backgroundColor"] = ink }, 0), Actor);
        Assert.Equal("INVALID_PROPERTY_VALUE", rejected.Code);
        Assert.Equal("backgroundColor", rejected.Property);
        Assert.Equal("INVALID_PROPERTY_VALUE", (await handler.HandleAsync(new SetScreenVariantOverrideCommand(doc.Id, Guid.NewGuid(), screen.Id, variant.Id, node.Id, "backgroundColor", ink), Actor)).Code);
        Assert.Equal(0, journal.Writes);
        Assert.True((await handler.HandleAsync(new SetScreenVariantPropertiesCommand(doc.Id, Guid.NewGuid(), screen.Id, variant.Id, node.Id,
            new Dictionary<string, NodePropertyValue> { ["fills"] = new NodeFillsValue([new(Guid.NewGuid(), new SolidPaint(ink))]) }, 0), Actor)).Accepted);
        Assert.Equal("fills", Assert.Single(journal.State.Document.Screens[0].Variants[0].Overrides).Property);
    }

    [Fact]
    public async Task OneWriteCannotAddACollectionAndAnIneffectiveLegacyField()
    {
        var node = new NodeStructure(Guid.NewGuid(), "Frame", []);
        var screen = new ScreenStructure(Guid.NewGuid(), [node.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [node]);
        var journal = new InMemoryDocumentJournal(doc);
        var handler = new DocumentCommandHandler(journal, journal, Profile);
        var rejected = await handler.HandleAsync(new SetNodePropertiesCommand(doc.Id, Guid.NewGuid(), node.Id,
            new Dictionary<string, NodePropertyValue> { ["fills"] = new NodeFillsValue([]), ["backgroundColor"] = new NodeColorValue(1, 2, 3) }), Actor);
        Assert.Equal("INVALID_PROPERTY_VALUE", rejected.Code);
        Assert.Equal(0, journal.Writes);
    }
}
