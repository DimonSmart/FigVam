using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class ComponentUsageIndexTests
{
    [Fact]
    public void RoleReferencesDistinguishFullAndPartAssignments()
    {
        var definition = Guid.NewGuid(); var part = Guid.NewGuid(); var root = Guid.NewGuid();
        var increment = Guid.NewGuid(); var control = Guid.NewGuid(); var screen = Guid.NewGuid();
        var use = new ControlTemplateUse(new ControlTemplateAssignment(definition, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, ComponentValue>());
        var partUse = new ControlTemplateUse(new ControlTemplateAssignment(part, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, ComponentValue>());
        var document = new DocumentStructure(Guid.NewGuid(), [], [new ScreenStructure(screen, [root, increment, control], new(800, 600))],
            [new NodeStructure(root, "Frame", []), new NodeStructure(increment, "Frame", []),
             new NodeStructure(control, "NumericInput", []) { ControlTemplate = new(use, new Dictionary<string, ControlTemplateUse> { ["Increment"] = partUse }) }])
        {
            ComponentDefinitions =
            [
                new ComponentDefinition(definition, "Full", "", root, [], [], []) { ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [root] = "ValueEditor", [increment] = "Increment" }) },
                new ComponentDefinition(part, "Part", "", increment, [], [], []) { ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [increment] = "Increment" }) }
            ]
        };
        var index = ComponentUsageIndex.For(document);
        Assert.Equal("ControlFullTemplate", Assert.Single(index.Dependencies(definition, "role", root)).Kind);
        Assert.Empty(index.Dependencies(definition, "role", increment));
        Assert.Equal("ControlPartTemplate", Assert.Single(index.Dependencies(part, "role", increment)).Kind);
        Assert.Empty(index.Dependencies(part, "role", Guid.NewGuid()));
    }

    [Fact]
    public void AuthoredReferencesHaveStableIdentityAndImpactDoesNotDuplicatePaths()
    {
        var source = Guid.NewGuid(); var owner = Guid.NewGuid(); var sourceRoot = Guid.NewGuid(); var ownerRoot = Guid.NewGuid();
        var nested = Guid.NewGuid(); var direct = Guid.NewGuid(); var indirect = Guid.NewGuid();
        var tab = Guid.NewGuid(); var tabContent = Guid.NewGuid(); var control = Guid.NewGuid();
        var parameter = Guid.NewGuid(); var variant = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var assignment = new ControlTemplateAssignment(source, new Dictionary<Guid, string> { [parameter] = "Title" },
            [new(ControlVisualState.Hover, variant)]);
        var use = new ControlTemplateUse(assignment, new Dictionary<Guid, ComponentValue>());
        ComponentInstance Instance(Guid id, Guid definition) => new(id, definition, null,
            new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var document = new DocumentStructure(Guid.NewGuid(), [new PageStructure(page, [screen]) { Name = "Catalog" }],
            [new ScreenStructure(screen, [sourceRoot, ownerRoot, direct, indirect, tab, control], new(800, 600)) { Name = "Products" }],
            [new NodeStructure(sourceRoot, "Frame", []), new NodeStructure(ownerRoot, "Frame", [nested]),
             new NodeStructure(nested, "Frame", []), new NodeStructure(direct, "Frame", []) { Name = "Featured" },
             new NodeStructure(indirect, "Frame", []), new NodeStructure(tab, "TabControl", [tabContent])
             { TabControl = new([new TabItem(tabContent, "Details", HeaderTemplate: assignment)], tabContent, TabHeaderPlacement.Top, assignment) },
             new NodeStructure(tabContent, "Frame", []), new NodeStructure(control, "NumericInput", [])
             { ControlTemplate = new(use, new Dictionary<string, ControlTemplateUse> { ["Value"] = use }) }])
        {
            ComponentDefinitions = [new(source, "Button", "", sourceRoot, [], [], []), new(owner, "Card", "", ownerRoot, [], [], [])],
            ComponentInstances = [Instance(nested, source), Instance(direct, source), Instance(indirect, owner)]
        };
        var index = ComponentUsageIndex.For(document);
        Assert.Same(index, ComponentUsageIndex.For(document));
        var references = index.Direct(source);
        Assert.Equal(6, references.Count);
        Assert.Equal(6, references.Select(r => r.UsageKey).Distinct().Count());
        Assert.Contains(references, r => r.Kind == "Instance" && r.NodeName == "Featured" && r.PageId == page && r.ScreenId == screen);
        Assert.Contains(references, r => r.Kind == "NestedInstance" && r.OwnerComponentId == owner);
        Assert.Contains(references, r => r.Kind == "TabHeaderTemplate");
        Assert.Contains(references, r => r.Kind == "TabItemTemplate" && r.TargetKey == tabContent.ToString("D"));
        Assert.Contains(references, r => r.Kind == "ControlFullTemplate");
        Assert.Contains(references, r => r.Kind == "ControlPartTemplate" && r.TargetKey == "Value");
        Assert.True(index.HasTemplateReferences(source));
        Assert.True(index.UsesParameter(source, parameter));
        Assert.True(index.UsesVariant(source, variant));
        Assert.False(index.UsesParameter(source, Guid.NewGuid()));
        var affected = Assert.Single(index.Impact(source));
        Assert.Equal(indirect, affected.NodeId);
        Assert.Equal(new[] { source, owner }, affected.Chain);
        Assert.Empty(index.Impact(owner));
    }

    [Fact]
    public void ImpactTraversesThreeDefinitionsAndDeduplicatesConvergingPaths()
    {
        var source = Guid.NewGuid(); var middle = Guid.NewGuid(); var outer = Guid.NewGuid();
        var sourceRoot = Guid.NewGuid(); var middleRoot = Guid.NewGuid(); var outerRoot = Guid.NewGuid();
        var firstPath = Guid.NewGuid(); var secondPath = Guid.NewGuid(); var directOuterPath = Guid.NewGuid();
        var middleInOuter = Guid.NewGuid(); var directSource = Guid.NewGuid(); var firstOuter = Guid.NewGuid(); var secondOuter = Guid.NewGuid();
        var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        ComponentInstance Instance(Guid id, Guid definition) => new(id, definition, null,
            new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [sourceRoot, middleRoot, outerRoot, directSource, firstOuter, secondOuter], new(800, 600))],
            [new(sourceRoot, "Frame", []), new(middleRoot, "Frame", [firstPath, secondPath]),
             new(outerRoot, "Frame", [middleInOuter, directOuterPath]), new(firstPath, "Frame", []),
             new(secondPath, "Frame", []), new(directOuterPath, "Frame", []), new(middleInOuter, "Frame", []),
             new(directSource, "Frame", []), new(firstOuter, "Frame", []), new(secondOuter, "Frame", [])])
        {
            ComponentDefinitions = [
                new(source, "A", "", sourceRoot, [], [], []),
                new(middle, "B", "", middleRoot, [], [], []),
                new(outer, "C", "", outerRoot, [], [], [])
            ],
            ComponentInstances = [
                Instance(firstPath, source), Instance(secondPath, source), Instance(directOuterPath, source),
                Instance(middleInOuter, middle), Instance(directSource, source), Instance(firstOuter, outer), Instance(secondOuter, outer)
            ]
        };

        var index = ComponentUsageIndex.For(document);
        var direct = index.Direct(source);
        var impact = index.Impact(source);
        Assert.Equal(4, direct.Count);
        Assert.Equal(direct.Count, direct.Select(reference => reference.UsageKey).Distinct().Count());
        Assert.Equal(3, impact.Count);
        Assert.Equal(impact.Count, impact.Select(reference => reference.UsageKey).Distinct().Count());
        Assert.Empty(direct.Select(reference => reference.UsageKey).Intersect(impact.Select(reference => reference.UsageKey)));
        Assert.Contains(impact, reference => reference.NodeId == middleInOuter && reference.Chain.SequenceEqual([source, middle]));
        Assert.Contains(impact, reference => reference.NodeId == firstOuter && reference.Chain.SequenceEqual([source, outer]));
        Assert.Contains(impact, reference => reference.NodeId == secondOuter && reference.Chain.SequenceEqual([source, outer]));
    }
}
