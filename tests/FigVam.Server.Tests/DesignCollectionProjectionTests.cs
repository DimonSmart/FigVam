using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using System.Text.Json;

namespace FigVam.Server.Tests;

public sealed partial class NodeRepeaterTests
{
    [Fact]
    public void DesignProjectionMatchesPreviewWithoutChangingAuthoringTree()
    {
        var document = Document("""{"rows":[{"person":{"name":"Alice"}},{"person":{"name":"Bob"}}]}""");
        document = document with { Nodes = document.Nodes.Select(n => n.Id == owner ? n with { Repeater = Config() } : n).ToArray() };
        var diagnostics = new List<LayoutDiagnostic>();
        var design = PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, diagnostics, new PreviewProjectionOptions {
            ExpandComponents = false,
            DesignCollectionLimit = 20
        });
        var preview = PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, []);
        var designIds = design.Nodes.Single(n => n.Id == owner).ChildIds;
        Assert.Equal(preview.Nodes.Single(n => n.Id == owner).ChildIds.ToArray(), designIds.ToArray());
        Assert.Equal(new[] { "Alice", "Bob" }, designIds.Select(id => Assert.IsType<NodeStringValue>(design.Nodes.Single(n => n.Id == id).Properties["text"]).Value));
        Assert.Equal(new[] { template, empty }, document.Nodes.Single(n => n.Id == owner).ChildIds.ToArray());
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void DesignLimitAndSampleEvaluateOnlyRequestedRecords()
    {
        var document = Document(JsonSerializer.Serialize(new { rows = Enumerable.Range(0, 40).Select(i => new { person = new { name = "Record " + i } }) }));
        var node = document.Nodes.Single(n => n.Id == owner);
        var result = NodeRepeaterEvaluator.Evaluate(document, node, Config(), new Profile(), displayLimit: 20);
        Assert.Null(result.Diagnostic);
        Assert.Equal(40, result.FullPageItemCount);
        Assert.Equal(20, result.Items!.Count);
        var sample = NodeRepeaterEvaluator.Evaluate(document, node, Config(), new Profile(), sampleIndex: 25);
        Assert.Null(sample.Diagnostic);
        Assert.Equal(new NodeStringValue("Record 25"), Assert.Single(Assert.Single(sample.Items!)).Value);
    }

    [Fact]
    public void SampleUsesAuthoringIdentityAndDoesNotPersistBoundValue()
    {
        var document = Document("""{"rows":[{"person":{"name":"Alice"}},{"person":{"name":"Bob"}}]}""");
        document = document with { Nodes = document.Nodes.Select(n => n.Id == owner ? n with { Repeater = Config() } : n).ToArray() };
        var sample = PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, [], new PreviewProjectionOptions {
            ExpandComponents = false,
            DesignSampleTemplate = template,
            DesignSampleIndex = 1
        });
        Assert.Equal(template, Assert.Single(sample.Nodes.Single(n => n.Id == owner).ChildIds));
        Assert.Equal(new NodeStringValue("Bob"), sample.Nodes.Single(n => n.Id == template).Properties["text"]);
        Assert.False(document.Nodes.Single(n => n.Id == template).Properties.ContainsKey("text"));
    }

    [Fact]
    public void InitialVariableAndCollectionBindingsUseSavedValues()
    {
        var variable = Guid.NewGuid();
        var document = Document("""{"rows":[{"person":{"name":"Alice"}}]}""");
        document = document with { PrototypeVariables = [new(variable, "Title", PrototypeValueType.String, PrototypeValue.From("Initial"))],
            Nodes = document.Nodes.Select(n => n.Id == owner ? n with { Repeater = Config() with { Bindings = [] } } : n.Id == template
                ? n with { PrototypeBindings = n.PrototypeBindings.SetItem("text", new BehaviorVariableReference(variable)) } : n).ToArray() };
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, diagnostics, new PreviewProjectionOptions {
            ExpandComponents = false,
            DesignCollectionLimit = 20
        });
        var item = Assert.Single(projected.Nodes.Single(n => n.Id == owner).ChildIds);
        Assert.Equal(new NodeStringValue("Initial"), projected.Nodes.Single(n => n.Id == item).Properties["text"]);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void EmptyDesignCollectionUsesEmptyTemplate()
    {
        var document = Document("""{"rows":[]}""");
        document = document with { Nodes = document.Nodes.Select(n => n.Id == owner ? n with { Repeater = Config() } : n).ToArray() };
        var design = PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, [], new PreviewProjectionOptions {
            ExpandComponents = false,
            DesignCollectionLimit = 20
        });
        var preview = PreviewTreeProjection.Expand(document, screen, new Profile(), null, default, []);
        Assert.Equal(Assert.Single(preview.Nodes.Single(n => n.Id == owner).ChildIds), Assert.Single(design.Nodes.Single(n => n.Id == owner).ChildIds));
    }
}
