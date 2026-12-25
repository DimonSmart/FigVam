using System.Collections.Immutable;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;

namespace FigVam.Server.Tests;

public sealed class BindingMatchTests
{
    private static readonly VisualNodeProfile Profile = new();
    private static NodeStructure Node(string kind, Guid[] children, params (string Name, NodePropertyValue Value)[] props) =>
        new(Guid.NewGuid(), kind, children) { Properties = ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal,
            props.Select(p => new KeyValuePair<string, NodePropertyValue>(p.Name, p.Value))) };
    private static DocumentStructure Doc(NodeStructure[] nodes, Guid[] roots, Guid a, Guid b) =>
        new(Guid.NewGuid(), [], [new(Guid.NewGuid(), roots, new(800, 600))], nodes)
        {
            Profile = Profile.Identity,
            Assets = [new(a, "image/png", new string('a',64), 100, 40, 40), new(b, "image/png", new string('b',64), 100, 40, 40)]
        };
    private static string Table(Guid a, Guid b) => $"{{ \"Q\": @asset:{a}, \"K\": @asset:{b}, else: none }}";

    [Fact]
    public void MappedComponentUsesStableIdsAndExplicitEmptyImage()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var image = Node("Image", [], ("asset", new NodeAssetValue(a)));
        var anchor = Node("Image", []);
        var value = new ComponentParameter(Guid.NewGuid(), "Value", ComponentParameterType.Text, new ComponentText("Q"));
        var suit = new ComponentParameter(Guid.NewGuid(), "Suit", ComponentParameterType.Text, new ComponentText("S"));
        var faceDown = new ComponentParameter(Guid.NewGuid(), "FaceDown", ComponentParameterType.Bool, new ComponentBool(false));
        var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "", image.Id, [value, suit, faceDown], [], []);
        var instance = new ComponentInstance(anchor.Id, definition.Id, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var doc = Doc([image, anchor], [image.Id, anchor.Id], a, b) with { ComponentDefinitions = [definition], ComponentInstances = [instance] };
        doc = BindingDsl.Apply(doc, Profile, image.Id, "asset", "param.Value " + Table(a,b));
        doc = BindingDsl.Apply(doc, Profile, image.Id, "altText", "param.Suit");
        doc = BindingDsl.Apply(doc, Profile, image.Id, "visible", "param.FaceDown { true: false, else: true }");
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        Assert.Contains(value.Id.ToString(), BindingDsl.Describe(doc, image.Id)["asset"]);
        foreach (var rank in new[] {"A","2","3","4","5","6","7","8","9","10","J","Q","K"})
        foreach (var cardSuit in new[] {"S","H","D","C"})
        foreach (bool down in new[] { false, true })
        {
            var current = doc with { ComponentInstances = [instance with { ParameterOverrides = new Dictionary<Guid, ComponentValue>
                { [value.Id] = new ComponentText(rank), [suit.Id] = new ComponentText(cardSuit), [faceDown.Id] = new ComponentBool(down) } }] };
            var resolved = ComponentOperations.Resolve(new(current, current.ComponentDefinitions, current.ComponentInstances, current.Tokens, [a,b]), anchor.Id, Profile);
            var properties = resolved.Nodes.Single(n => n.Id == image.Id).Properties;
            Assert.Equal(rank == "Q" ? new NodeAssetValue(a) : rank == "K" ? new NodeAssetValue(b) : null, properties.GetValueOrDefault("asset"));
            Assert.Equal(new NodeStringValue(cardSuit), properties["altText"]);
            Assert.Equal(new NodeBooleanValue(!down), properties["visible"]);
        }
        Assert.True(ImageAssetDependencies.HasSavedReference(doc, b, Profile));
        Assert.Throws<BindingDslException>(() => BindingDsl.Apply(doc, Profile, image.Id, "asset", $"param.Value {{ \"Q\": @asset:{Guid.NewGuid()}, else: none }}"));
        Assert.Throws<BindingDslException>(() => BindingDsl.Apply(doc, Profile, image.Id, "asset", $"param.Value {{ \"Q\": @asset:{a}, \"Q\": @asset:{b}, else: none }}"));
        var snapshot = JsonSerializer.Deserialize<DocumentStructure>(JsonSerializer.Serialize(doc))!;
        Assert.True(DocumentStructuralEquality.Equal(doc, snapshot));
        var removed = BindingDsl.Remove(doc, Profile, image.Id, "asset")!;
        Assert.DoesNotContain(removed.ComponentDefinitions[0].Bindings,b=>b.Property=="asset");
        Assert.Equal(new NodeAssetValue(a), removed.Nodes.Single(n => n.Id == image.Id).Properties["asset"]);
    }

    [Fact]
    public void DatasetAndRepeaterShareMatchSemanticsAndClearWithoutErrors()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var image = Node("Image", [], ("asset", new NodeAssetValue(a)));
        var item = Node("Image", [], ("asset", new NodeAssetValue(a)));
        var empty = Node("Text", []);
        var owner = Node("Frame", [item.Id, empty.Id]) with { Repeater = new(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), item.Id, empty.Id, []) { ItemKey = "id" } };
        var doc = Doc([image, owner, item, empty], [image.Id, owner.Id], a, b) with
        { Datasets = [new(dataset,"Cards","{\"rank\":\"K\",\"rows\":[{\"id\":1,\"rank\":\"Q\"},{\"id\":2,\"rank\":\"7\"},{\"id\":3,\"rank\":\"K\"}]}")] };
        doc = BindingDsl.Apply(doc, Profile, image.Id, "asset", "dataset.Cards.rank " + Table(a,b));
        doc = BindingDsl.Apply(doc, Profile, item.Id, "asset", "item.rank " + Table(a,b));
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        var bound = doc.Nodes.Single(n => n.Id == image.Id);
        Assert.Equal(new NodeAssetValue(b), NodeDataBindingEvaluator.Evaluate(doc, bound, "asset", bound.DataBindings["asset"], Profile).Value);
        var updatedOwner = doc.Nodes.Single(n => n.Id == owner.Id);
        var evaluation = NodeRepeaterEvaluator.Evaluate(doc, updatedOwner, updatedOwner.Repeater!, Profile);
        Assert.Null(evaluation.Diagnostic);
        Assert.Empty(evaluation.ItemDiagnostics);
        Assert.Equal(new NodeAssetValue(a), Assert.Single(evaluation.Items![0]).Value);
        Assert.Null(Assert.Single(evaluation.Items![1]).Value);
        Assert.Equal(new NodeAssetValue(b), Assert.Single(evaluation.Items![2]).Value);
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(doc, doc.Screens[0].Id, Profile, null, default, diagnostics);
        Assert.Empty(diagnostics);
        var occurrences = projected.Nodes.Single(n => n.Id == owner.Id).ChildIds;
        Assert.False(projected.Nodes.Single(n => n.Id == occurrences[1]).Properties.ContainsKey("asset"));
        Assert.Equal(new NodeAssetValue(b), projected.Nodes.Single(n => n.Id == occurrences[2]).Properties["asset"]);
        Assert.True(ImageAssetDependencies.HasSavedReference(doc, b, Profile));
    }

    [Fact]
    public void DynamicRepeaterParameterIsMappedAfterStaticResolution()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var image = Node("Image", [], ("asset", new NodeAssetValue(a)));
        var parameter = new ComponentParameter(Guid.NewGuid(), "Value", ComponentParameterType.Text, new ComponentText("Q"));
        var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "", image.Id, [parameter], [], []);
        var anchor = Node("Image", []);
        var empty = Node("Text", []);
        var owner = Node("Frame", [anchor.Id, empty.Id]) with { Repeater = new(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), anchor.Id, empty.Id, []) { ItemKey = "id" } };
        var instance = new ComponentInstance(anchor.Id, definition.Id, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var doc = Doc([owner, anchor, empty, image], [owner.Id, image.Id], a, b) with
        { ComponentDefinitions = [definition], ComponentInstances = [instance], Datasets = [new(dataset,"Cards","{\"rows\":[{\"id\":1,\"rank\":\"Q\"},{\"id\":2,\"rank\":\"7\"},{\"id\":3,\"rank\":\"K\"}]}")] };
        doc = BindingDsl.Apply(doc, Profile, image.Id, "asset", "param.Value " + Table(a,b));
        doc = BindingDsl.Apply(doc, Profile, anchor.Id, ComponentParameterDataBindings.Key(parameter.Id), "item.rank");
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(doc, doc.Screens[0].Id, Profile, null, default, diagnostics);
        Assert.Empty(diagnostics);
        var occurrences = projected.Nodes.Single(n => n.Id == owner.Id).ChildIds;
        Assert.Equal(new NodeAssetValue(a), projected.Nodes.Single(n => n.Id == occurrences[0]).Properties["asset"]);
        Assert.False(projected.Nodes.Single(n => n.Id == occurrences[1]).Properties.ContainsKey("asset"));
        Assert.Equal(new NodeAssetValue(b), projected.Nodes.Single(n => n.Id == occurrences[2]).Properties["asset"]);
    }

    [Fact]
    public void PackageIncludesInactiveMatchBranchesAndRemapsTheirIds()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var assets = new[] {a,b}.Select((id,i) =>
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes($"""<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><rect width="32" height="32" fill="#{i+1}00000"/></svg>""");
            return new DocumentAssetContent(DocumentAssetContentFormat.Inspect(id,"image/svg+xml",bytes)!,bytes);
        }).ToArray();
        var image = Node("Image", []);
        var root = Node("Frame", [image.Id]);
        var parameter = new ComponentParameter(Guid.NewGuid(), "Value", ComponentParameterType.Text, new ComponentText("7"));
        var definition = new ComponentDefinition(Guid.NewGuid(),"Card","",root.Id,[parameter],[],[]);
        var doc = Doc([root,image],[root.Id],a,b) with { Assets = assets.Select(x=>x.Asset).ToArray(), ComponentDefinitions = [definition] };
        doc = doc with { Pages = [new(Guid.NewGuid(),[doc.Screens[0].Id])] };
        doc = BindingDsl.Apply(doc,Profile,image.Id,"asset","param.Value "+Table(a,b));
        var projected = ComponentPackageDependencies.Project(doc,[definition.Id],Profile);
        Assert.Empty(projected.Diagnostics);
        Assert.Equal(2,projected.Document!.Assets.Count);
        var read = new DocumentReadResult(new(1,0,null,projected.Document),[]) { Package = new(1,"Card",[definition.Id]), Assets=assets };
        var plan = ComponentPackageImportPlanner.Plan(new DocumentStructure(Guid.NewGuid(),[],[],[]),read,[definition.Id],new Dictionary<Guid,Guid>(),Profile);
        Assert.Empty(plan.Diagnostics);
        var match=Assert.Single(Assert.Single(plan.Document!.ComponentDefinitions).Bindings).Match!;
        Assert.Equal(new NodeAssetValue(plan.IdentityMap[a]),match.Resolve(new NodeStringValue("Q")));
        Assert.Equal(new NodeAssetValue(plan.IdentityMap[b]),match.Resolve(new NodeStringValue("K")));
    }

    [Fact]
    public void DslEscapingAndCanonicalRoundTrip()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid(); var target=Profile.GetProperty("Image","asset")!;
        var parsed=BindingDsl.Parse("item[\"first.name\"][0] " + Table(a,b), target);
        Assert.Equal(new DataProperty("first.name"), parsed.Path[0]);
        Assert.Equal(new DataIndex(0), parsed.Path[1]);
        var formatted=BindingDsl.Format(parsed.Source,null,parsed.Path,parsed.Match);
        Assert.Equal(formatted,BindingDsl.Format("item",null,BindingDsl.Parse(formatted,target).Path,BindingDsl.Parse(formatted,target).Match));
        Assert.Throws<BindingDslException>(()=>BindingDsl.Parse("item.rank { \"Q\": none }",target));
        Assert.Throws<BindingDslException>(()=>BindingDsl.Parse("item.rank { \"Q\": none, else: none } trailing",target));
    }
}
