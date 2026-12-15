using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Server.Tests;

public sealed class DatasetItemUsageTests
{
    private static DataBinding Field(string name, DataExpectedType type = DataExpectedType.String)
        => new([new DataProperty(name)], ExpectedType: type);

    private static NodeStructure Bind(NodeStructure node, string property, BehaviorExpression expression)
        => node with { PrototypeBindings = node.PrototypeBindings.Add(property, expression) };

    private static NodeStructure Collection(Guid id, Guid dataset, Guid template, Guid empty, string path,
        BehaviorExpression? filter = null, bool parent = false)
        => new(id, "Frame", [template, empty])
        {
            Repeater = new(dataset, Field(path, DataExpectedType.Array), template, empty, [])
            {
                ItemKey = "id", UseParentItem = parent, View = new() { Filter = filter }
            }
        };

    [Fact]
    public void ReportsComponentParameterItemPathsAndFiltersForTheirOwnDataset()
    {
        var dataset = Guid.NewGuid(); var unrelated = Guid.NewGuid(); var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid(); var instance = Guid.NewGuid(); var otherInstance = Guid.NewGuid();
        var empty = Guid.NewGuid(); var otherEmpty = Guid.NewGuid(); var definition = Guid.NewGuid();
        var root = Guid.NewGuid(); var parameter = Guid.NewGuid();
        var title = Field("title"); var excerpt = Field("excerpt"); var location = Field("location");
        var key = "parameter:" + parameter;
        var card = Bind(new(instance, "ComponentInstance", []), key, new BehaviorItemReference(title));
        var other = Bind(new(otherInstance, "ComponentInstance", []), key, new BehaviorItemReference(Field("unrelated")));
        var shared = Bind(new(root, "Text", []), "text", new BehaviorItemReference(excerpt));
        var document = new DocumentStructure(Guid.NewGuid(), [], [],
        [
            Collection(owner, dataset, instance, empty, "topics", new BehaviorItemReference(location)),
            Collection(otherOwner, unrelated, otherInstance, otherEmpty, "records"),
            card, other, shared, new(empty, "Text", []), new(otherEmpty, "Text", [])
        ])
        {
            ComponentDefinitions = [new(definition, "News card", "", root, [], [], [])],
            ComponentInstances =
            [
                new(instance, definition, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()),
                new(otherInstance, definition, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>())
            ]
        };

        var uses = DatasetDependencies.Find(document, dataset).ToArray();
        var parameterUse = Assert.Single(uses.Where(u => u.Kind == "ComponentParameterBinding"));
        Assert.Equal(instance, parameterUse.NodeId); Assert.Equal(key, parameterUse.Property);
        Assert.Equal(title, parameterUse.Binding);
        Assert.Equal(new DataProperty("topics"), Assert.Single(parameterUse.ItemSource!.Path));
        Assert.Equal(DataExpectedType.Array, parameterUse.ItemSource.ExpectedType);
        var sharedUse = Assert.Single(uses.Where(u => u.Kind == "PrototypeBinding"));
        Assert.Equal(root, sharedUse.NodeId); Assert.Equal(excerpt, sharedUse.Binding);
        Assert.Equal(location, Assert.Single(uses.Where(u => u.Kind == "CollectionFilter")).Binding);
        Assert.DoesNotContain(uses, u => u.NodeId == otherInstance || u.NodeId == otherOwner);
        var otherUses = DatasetDependencies.Find(document, unrelated).ToArray();
        Assert.Equal(otherInstance, Assert.Single(otherUses.Where(u => u.Kind == "ComponentParameterBinding")).NodeId);
        Assert.Equal(new DataProperty("records"), Assert.Single(Assert.Single(otherUses.Where(u => u.Kind == "PrototypeBinding")).ItemSource!.Path));
    }

    [Fact]
    public void NestedScopesDistinguishParentAndCurrentAndDoNotVisitEmptyViewAsRecord()
    {
        var outer = Guid.NewGuid(); var inner = Guid.NewGuid(); var outerOwner = Guid.NewGuid(); var innerOwner = Guid.NewGuid();
        var outerEmpty = Guid.NewGuid(); var innerEmpty = Guid.NewGuid(); var child = Guid.NewGuid();
        var inheritedOwner = Guid.NewGuid(); var inheritedChild = Guid.NewGuid(); var inheritedEmpty = Guid.NewGuid();
        var parentField = Field("outerTitle"); var currentField = Field("innerTitle");
        var outerTemplate = Guid.NewGuid();
        var current = Bind(Bind(new(child, "Text", []), "text", new BehaviorItemReference(currentField)),
            "visible", new BehaviorItemReference(parentField, Parent: true));
        var document = new DocumentStructure(Guid.NewGuid(), [], [],
        [
            Collection(outerOwner, outer, outerTemplate, outerEmpty, "topics"),
            new(outerTemplate, "Frame", [innerOwner, inheritedOwner]),
            Collection(innerOwner, inner, child, innerEmpty, "items"),
            Collection(inheritedOwner, inner, inheritedChild, inheritedEmpty, "children", parent: true),
            current,
            Bind(new(inheritedChild, "Text", []), "text", new BehaviorItemReference(currentField)),
            Bind(new(outerEmpty, "Text", []), "text", new BehaviorItemReference(currentField)),
            new(innerEmpty, "Text", []), new(inheritedEmpty, "Text", [])
        ]);

        var outerUses = DatasetDependencies.Find(document, outer).Where(u => u.Kind == "PrototypeBinding").ToArray();
        var outerRead = Assert.Single(outerUses.Where(u => u.NodeId == child));
        Assert.Equal(parentField, outerRead.Binding);
        Assert.Equal(new DataProperty("topics"), Assert.Single(outerRead.ItemSource!.Path));
        var inherited = Assert.Single(outerUses.Where(u => u.NodeId == inheritedChild));
        Assert.Null(inherited.Binding); Assert.Null(inherited.ItemSource);
        Assert.DoesNotContain(outerUses, u => u.NodeId == outerEmpty);
        var innerRead = Assert.Single(DatasetDependencies.Find(document, inner).Where(u => u.Kind == "PrototypeBinding"));
        Assert.Equal(child, innerRead.NodeId); Assert.Equal(currentField, innerRead.Binding);
        Assert.Equal(new DataProperty("items"), Assert.Single(innerRead.ItemSource!.Path));
    }
}
