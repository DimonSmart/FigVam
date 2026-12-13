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

    [Fact]
    public void ResettingStandardTabHeaderPreservesTabsAndFreesOldDefinition()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var control = Guid.NewGuid();
        var document = TabControlDocument.Initialize(new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [control], new(800, 600))], [new(control, "TabControl", [])]), control);
        var original = document.Nodes.Single(n => n.Id == control).TabControl!;
        var source = original.HeaderTemplate.DefinitionId;
        var profile = new VisualNodeProfile();
        var result = ComponentContractEditing.Apply(document, profile, new()
        { Action = "reset-template-usages", DefinitionId = source });
        Assert.Null(result.Error);
        var next = result.Document!;
        var tabs = next.Nodes.Single(n => n.Id == control).TabControl!;
        Assert.Equal(original.Tabs.Select(t => t.ContentNodeId), tabs.Tabs.Select(t => t.ContentNodeId));
        Assert.Equal(original.DefaultTabId, tabs.DefaultTabId);
        Assert.NotEqual(source, tabs.HeaderTemplate.DefinitionId);
        Assert.Empty(ComponentUsageIndex.For(next).Direct(source));
        Assert.Contains(next.ComponentDefinitions, d => d.Id == source);
        var deletion = ComponentContractEditing.Apply(next, profile, new() { Action = "delete-definition", DefinitionId = source });
        Assert.Null(deletion.Error);
    }

    [Fact]
    public void ResettingOneTabItemRequiresTheSharedHeaderToBeResetFirst()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var control = Guid.NewGuid();
        var document = TabControlDocument.Initialize(new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [control], new(800, 600))], [new(control, "TabControl", [])]), control);
        var original = document.Nodes.Single(n => n.Id == control).TabControl!;
        var customized = original with { Tabs = original.Tabs.Select((tab, index) => index == 0
            ? tab with { HeaderTemplate = original.HeaderTemplate }
            : tab).ToArray() };
        document = document with { Nodes = document.Nodes.Select(n => n.Id == control ? n with { TabControl = customized } : n).ToArray() };
        var source = original.HeaderTemplate.DefinitionId;
        var profile = new VisualNodeProfile();
        var references = ComponentUsageIndex.For(document).Direct(source);
        var common = Assert.Single(references, reference => reference.Kind == "TabHeaderTemplate");
        var item = Assert.Single(references, reference => reference.Kind == "TabItemTemplate");
        var tabIds = customized.Tabs.Select(tab => tab.ContentNodeId).ToArray();
        var before = JsonSerializer.Serialize(document);

        var refused = ComponentContractEditing.Apply(document, profile, new()
        { Action = "reset-template-usages", DefinitionId = source, UsageKeys = [item.UsageKey] });
        Assert.NotNull(refused.Error);
        Assert.Contains("common header", refused.Error!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, JsonSerializer.Serialize(document));

        var commonReset = ComponentContractEditing.Apply(document, profile, new()
        { Action = "reset-template-usages", DefinitionId = source, UsageKeys = [common.UsageKey] });
        Assert.Null(commonReset.Error);
        var afterCommon = commonReset.Document!;
        Assert.NotEqual(source, afterCommon.Nodes.Single(n => n.Id == control).TabControl!.HeaderTemplate.DefinitionId);
        Assert.Contains(ComponentUsageIndex.For(afterCommon).Direct(source), reference => reference.UsageKey == item.UsageKey);

        var itemReset = ComponentContractEditing.Apply(afterCommon, profile, new()
        { Action = "reset-template-usages", DefinitionId = source, UsageKeys = [item.UsageKey] });
        Assert.Null(itemReset.Error);
        var afterItem = itemReset.Document!;
        var tabs = afterItem.Nodes.Single(n => n.Id == control).TabControl!;
        Assert.Null(tabs.Tabs[0].HeaderTemplate);
        Assert.Equal(tabIds, tabs.Tabs.Select(tab => tab.ContentNodeId));
        Assert.Empty(ComponentUsageIndex.For(afterItem).Direct(source));
        Assert.Null(ComponentContractEditing.Apply(afterItem, profile, new() { Action = "delete-definition", DefinitionId = source }).Error);
    }

    [Fact]
    public void ResettingFullControlTemplateCannotImplicitlyDiscardAnAssignedPart()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var owner = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, owner, "NumericInput");
        var profile = new VisualNodeProfile();
        var fullId = Guid.NewGuid();
        document = DefaultNumericTemplate.CreateEditableCopy(document, owner, fullId, profile);
        var full = document.ComponentDefinitions.Single(definition => definition.Id == fullId);
        var sourceScreen = document.Screens.Single(item => item.ChildIds.Contains(full.RootNodeId)).Id;
        var partRoot = Guid.NewGuid(); var partId = Guid.NewGuid();
        document = DocumentStructureEditor.AddNode(document, sourceScreen, partRoot, "Ellipse");
        var part = new ComponentDefinition(partId, "Increment part", "", partRoot, [], [], [])
        { ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [partRoot] = "Increment" }) };
        var configuration = document.Nodes.Single(node => node.Id == owner).ControlTemplate!;
        document = document with
        {
            ComponentDefinitions = [.. document.ComponentDefinitions, part],
            Nodes = document.Nodes.Select(node => node.Id == owner ? node with
            {
                ControlTemplate = configuration with { PartTemplates = new Dictionary<string, ControlTemplateUse>
                {
                    ["Increment"] = new(new(partId, new Dictionary<Guid, string>(), []), new Dictionary<Guid, ComponentValue>())
                } }
            } : node).ToArray()
        };
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));

        var references = ComponentUsageIndex.For(document);
        var fullReference = Assert.Single(references.Direct(fullId));
        var partReference = Assert.Single(references.Direct(partId));
        var before = JsonSerializer.Serialize(document);
        var refused = ComponentContractEditing.Apply(document, profile, new()
        { Action = "reset-template-usages", DefinitionId = fullId, UsageKeys = [fullReference.UsageKey] });
        Assert.NotNull(refused.Error);
        Assert.Contains("custom parts", refused.Error!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, JsonSerializer.Serialize(document));

        var resetPart = ComponentContractEditing.Apply(document, profile, new()
        { Action = "reset-template-usages", DefinitionId = partId, UsageKeys = [partReference.UsageKey] });
        Assert.Null(resetPart.Error);
        var afterPart = resetPart.Document!;
        Assert.Equal(fullId, afterPart.Nodes.Single(node => node.Id == owner).ControlTemplate!.Full.Assignment.DefinitionId);
        Assert.Empty(ComponentUsageIndex.For(afterPart).Direct(partId));
        var resetFull = ComponentContractEditing.Apply(afterPart, profile, new()
        { Action = "reset-template-usages", DefinitionId = fullId, UsageKeys = [fullReference.UsageKey] });
        Assert.Null(resetFull.Error);
        Assert.Null(resetFull.Document!.Nodes.Single(node => node.Id == owner).ControlTemplate);
        Assert.Empty(ComponentUsageIndex.For(resetFull.Document).Direct(fullId));
        Assert.Empty(DocumentStructureValidator.Validate(resetFull.Document, profile));
    }

    [Fact]
    public void FullTemplateReplacementCannotDropAFunctionalRole()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var sourceOwner = Guid.NewGuid(); var targetOwner = Guid.NewGuid();
        var sourceId = Guid.NewGuid(); var targetId = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [sourceOwner, targetOwner], new(800, 600))],
            [new(sourceOwner, "Button", []), new(targetOwner, "Button", [])]);
        var profile = new VisualNodeProfile();
        document = DefaultButtonTemplate.CreateEditableCopy(document, sourceOwner, sourceId, profile);
        document = DefaultButtonTemplate.CreateEditableCopy(document, targetOwner, targetId, profile);
        document = document with
        {
            Nodes = document.Nodes.Select(node => node.Id == targetOwner
                ? node with { ControlTemplate = null } : node).ToArray(),
            ComponentDefinitions = document.ComponentDefinitions.Select(definition => definition.Id == targetId
                ? definition with { ControlTemplate = definition.ControlTemplate! with { Roles = new Dictionary<Guid, string>() } }
                : definition).ToArray()
        };
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));

        var source = document.ComponentDefinitions.Single(definition => definition.Id == sourceId);
        var target = document.ComponentDefinitions.Single(definition => definition.Id == targetId);
        var replacement = new ComponentReplacement(target.Id,
            source.Parameters.ToDictionary(parameter => parameter.Id,
                parameter => target.Parameters.Single(candidate => candidate.Name == parameter.Name).Id),
            source.Slots.ToDictionary(slot => slot.Id, slot => target.Slots.Single(candidate => candidate.Name == slot.Name).Id),
            source.Variants.ToDictionary(variant => variant.Id,
                variant => target.Variants.Single(candidate => candidate.Name == variant.Name).Id));
        var reference = Assert.Single(ComponentUsageIndex.For(document).Direct(sourceId));
        Assert.Equal("ControlFullTemplate", reference.Kind);
        var before = JsonSerializer.Serialize(document);

        var refused = ComponentContractEditing.Apply(document, profile, new()
        { Action = "replace-usages", DefinitionId = sourceId, Replacement = replacement });

        Assert.Null(refused.Document);
        Assert.Contains("functional role 'ClickSurface'", refused.Error!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, JsonSerializer.Serialize(document));
    }

    [Fact]
    public void DetachAndDeleteDoesNotMaterializeSafeUsagesBeforeAnUnsafeUsageIsRejected()
    {
        var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var safeAnchor = Guid.NewGuid();
        var unsafeAnchor = Guid.NewGuid(); var child = Guid.NewGuid(); var definitionId = Guid.NewGuid();
        var definition = new ComponentDefinition(definitionId, "Leaf component", "", root, [], [], []);
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [root, safeAnchor, unsafeAnchor], new(800, 600))],
            [new(root, "Text", []), new(safeAnchor, "Text", []) { Name = "A safe instance" },
             new(unsafeAnchor, "Frame", [child]) { Name = "Z unsafe instance" }, new(child, "Text", [])])
        {
            ComponentDefinitions = [definition],
            ComponentInstances =
            [
                new(safeAnchor, definitionId, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()),
                new(unsafeAnchor, definitionId, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>())
            ]
        };
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));
        var references = ComponentUsageIndex.For(document).Direct(definitionId);
        Assert.Collection(references,
            reference => Assert.Equal(safeAnchor, reference.NodeId),
            reference => Assert.Equal(unsafeAnchor, reference.NodeId));
        var before = JsonSerializer.Serialize(document);

        var refused = ComponentContractEditing.Apply(document, profile, new()
        {
            Action = "detach-and-delete",
            DefinitionId = definitionId,
            UsageKeys = references.Select(reference => reference.UsageKey).ToArray()
        });

        Assert.Null(refused.Document);
        Assert.NotNull(refused.Error);
        Assert.Equal(before, JsonSerializer.Serialize(document));
    }
}
