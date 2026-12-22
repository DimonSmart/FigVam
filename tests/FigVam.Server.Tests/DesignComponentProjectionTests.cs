using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;
using System.Collections.Immutable;

namespace FigVam.Server.Tests;

public sealed class DesignComponentProjectionTests
{
    [Fact]
    public void DesignExpandsAnOrdinaryComponentWithoutRuntimeModeAndPreservesAuthoredSlotIdentity()
    {
        var source = Guid.NewGuid(); var label = Guid.NewGuid(); var slot = Guid.NewGuid();
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var slotContent = Guid.NewGuid();
        var definition = Guid.NewGuid(); var parameter = Guid.NewGuid(); var slotId = Guid.NewGuid();
        var screen = Guid.NewGuid(); var page = Guid.NewGuid(); var sourceScreen = Guid.NewGuid();
        static ImmutableSortedDictionary<string, NodePropertyValue> Size(double width,double height) =>
            ImmutableSortedDictionary.Create<string,NodePropertyValue>(StringComparer.Ordinal)
                .Add("width",new NodeNumberValue(width)).Add("height",new NodeNumberValue(height));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(page,[sourceScreen,screen])],
            [new(sourceScreen,[source],new(800,600)),new(screen,[first,second],new(800,600))],
            [
                new NodeStructure(source,"Frame",[label,slot]) { Properties=Size(320,460) },
                new NodeStructure(label,"Text",[]) { Properties=Size(280,40).Add("text",new NodeStringValue("Default")) },
                new NodeStructure(slot,"Frame",[]) { Properties=Size(280,60) },
                new NodeStructure(first,"Frame",[slotContent]),
                new NodeStructure(second,"Frame",[]) { Properties=ImmutableSortedDictionary.Create<string,NodePropertyValue>(StringComparer.Ordinal).Add("x",new NodeNumberValue(400)) },
                new NodeStructure(slotContent,"Text",[]) { Properties=Size(120,30).Add("text",new NodeStringValue("Slot content")) }
            ])
        {
            ComponentDefinitions=[new(definition,"ProductCard","",source,
                [new(parameter,"Title",ComponentParameterType.Text,new ComponentText("Default"))],
                [new(slotId,"Content",slot)],[]) { Bindings=[new(parameter,label,"text")] }],
            ComponentInstances=[
                new(first,definition,null,new Dictionary<Guid,ComponentValue>{{parameter,new ComponentText("First")}},
                    new Dictionary<Guid,IReadOnlyList<Guid>>{{slotId,[slotContent]}}),
                new(second,definition,null,new Dictionary<Guid,ComponentValue>{{parameter,new ComponentText("Second")}},
                    new Dictionary<Guid,IReadOnlyList<Guid>>())]
        };
        var profile=new VisualNodeProfile();
        var diagnostics=new List<LayoutDiagnostic>();
        var design=PreviewTreeProjection.Expand(doc,screen,profile,null,TokenTheme.Light,diagnostics,
            new PreviewProjectionOptions {
            ExpandComponents = false,
            ExpandDesignComponents = true
        });
        var preview=PreviewTreeProjection.Expand(doc,screen,profile,null,TokenTheme.Light,[]);
        Assert.Empty(diagnostics);
        Assert.Equal(preview.Nodes.Select(n=>n.Id).Order().ToArray(),design.Nodes.Select(n=>n.Id).Order().ToArray());
        var firstRoot=design.Nodes.Single(n=>n.Id==first);
        var secondRoot=design.Nodes.Single(n=>n.Id==second);
        Assert.Equal(new NodeStringValue("First"),design.Nodes.Single(n=>n.Id==firstRoot.ChildIds[0]).Properties["text"]);
        Assert.Equal(new NodeStringValue("Second"),design.Nodes.Single(n=>n.Id==secondRoot.ChildIds[0]).Properties["text"]);
        Assert.Contains(slotContent,design.Nodes.Single(n=>n.Id==firstRoot.ChildIds[1]).ChildIds);
        Assert.Equal(new[] {slotContent},doc.Nodes.Single(n=>n.Id==first).ChildIds);
        Assert.Empty(doc.Nodes.Single(n=>n.Id==second).ChildIds);
        Assert.Equal(new NodeStringValue("Default"),doc.Nodes.Single(n=>n.Id==label).Properties["text"]);
        var layout=DocumentScreenLayout.Calculate(doc,screen,profile);
        Assert.True(layout.IsSuccess);
        Assert.Equal(320,layout.Boxes.Single(b=>b.ObjectId==first).Bounds.Width);
        Assert.Equal(460,layout.Boxes.Single(b=>b.ObjectId==second).Bounds.Height);
    }
}
