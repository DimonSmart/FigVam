using System.Text.Json;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class ComponentLifecycleTests
{
    [Fact]
    public void PartialReplacementPreservesAnchorAndOverridesAndMassDeleteIsAtomic()
    {
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var root = Guid.NewGuid(); var otherRoot = Guid.NewGuid(); var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var source = Guid.NewGuid(); var target = Guid.NewGuid(); var p = Guid.NewGuid(); var q = Guid.NewGuid();
        ComponentDefinition Definition(Guid id, Guid node, Guid parameter) => new(id, "Card " + id, "", node,
            [new(parameter, "Title", ComponentParameterType.Text, new ComponentText("Base"))], [], [])
            { Bindings = [new(parameter, node, "text")] };
        ComponentInstance Instance(Guid id) => new(id, source, null,
            new Dictionary<Guid, ComponentValue> { [p] = new ComponentText("Override") }, new Dictionary<Guid, IReadOnlyList<Guid>>());
        var document = new DocumentStructure(doc, [new PageStructure(page, [screen])],
            [new ScreenStructure(screen, [root, otherRoot, a, b], new(800, 600))],
            [new NodeStructure(root, "Text", []), new NodeStructure(otherRoot, "Text", []), new NodeStructure(a, "Text", []), new NodeStructure(b, "Text", [])])
        {
            ComponentDefinitions = [Definition(source, root, p), Definition(target, otherRoot, q)], ComponentInstances = [Instance(a), Instance(b)]
        };
        var profile = new VisualNodeProfile();
        var replacement = new ComponentReplacement(target, new Dictionary<Guid, Guid> { [p] = q }, new Dictionary<Guid, Guid>(), new Dictionary<Guid, Guid>());
        var before = JsonSerializer.Serialize(document);
        var rejected = ComponentContractEditing.Apply(document, profile, new()
        {
            Action = "replace-and-delete", DefinitionId = source, Replacement = replacement with { ParameterIds = new Dictionary<Guid, Guid>() }
        });
        Assert.NotNull(rejected.Error); Assert.Null(rejected.Document); Assert.Equal(before, JsonSerializer.Serialize(document));
        var replaced = ComponentContractEditing.Apply(document, profile, new()
        {
            Action = "replace-usages", DefinitionId = source, Replacement = replacement, UsageKeys = [$"instance:{a:D}"]
        });
        Assert.Null(replaced.Error);
        var changed = replaced.Document!;
        Assert.Equal(target, changed.ComponentInstances.Single(i => i.NodeId == a).DefinitionId);
        Assert.Equal(new ComponentText("Override"), changed.ComponentInstances.Single(i => i.NodeId == a).ParameterOverrides[q]);
        Assert.Equal(source, changed.ComponentInstances.Single(i => i.NodeId == b).DefinitionId);
        Assert.Equal(document.Screens[0].ChildIds, changed.Screens[0].ChildIds);
        var blocked = ComponentContractEditing.Apply(changed, profile, new() { Action = "delete-definition", DefinitionId = source });
        Assert.Null(blocked.Document); Assert.NotNull(blocked.Error);
        var deleted = ComponentContractEditing.Apply(changed, profile, new()
        {
            Action = "replace-and-delete", DefinitionId = source, Replacement = replacement
        });
        Assert.Null(deleted.Error);
        Assert.All(deleted.Document!.ComponentInstances, i => Assert.Equal(target, i.DefinitionId));
        Assert.DoesNotContain(deleted.Document.ComponentDefinitions, d => d.Id == source);
        Assert.Contains(deleted.Document.Nodes, n => n.Id == root);
    }
}
