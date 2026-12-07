using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class DocumentChangeImpactTests
{
    [Fact]
    public void ScalarChangesFollowTransitiveComponentConsumers()
    {
        var documentId = Guid.NewGuid();
        var page = Guid.NewGuid();
        var source = Guid.NewGuid();
        var middle = Guid.NewGuid();
        var target = Guid.NewGuid();
        var independent = Guid.NewGuid();
        var sourceDefinition = Guid.NewGuid();
        var middleDefinition = Guid.NewGuid();
        var middleRoot = Guid.NewGuid();
        var targetRoot = Guid.NewGuid();
        var definitionRoot = Guid.NewGuid();
        var leaf = Guid.NewGuid();
        var node = new NodeStructure(leaf, "Button", []);
        var state = new DocumentStateReadResult("OK", new DocumentState(
            new DocumentStructure(documentId, [new(page, [source, middle, target, independent])],
                [new(source, [definitionRoot], new(100, 100)), new(middle, [middleRoot], new(100, 100)),
                    new(target, [targetRoot], new(100, 100)), new(independent, [leaf], new(100, 100))],
                [new(definitionRoot, "Frame", []), node, new(middleRoot, "Frame", []), new(targetRoot, "Frame", [])])
            {
                ComponentDefinitions = [new ComponentDefinition(sourceDefinition, "Source", "", definitionRoot, [], [], []),
                    new ComponentDefinition(middleDefinition, "Middle", "", middleRoot, [], [], [])],
                ComponentInstances = [new ComponentInstance(middleRoot, sourceDefinition, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()),
                    new ComponentInstance(targetRoot, middleDefinition, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>())]
            }, 3));
        CommittedDocumentEvent Event(long revision, string type, DocumentEvent payload) =>
            new(documentId, revision, Guid.NewGuid(), "actor", type, payload);
        var property = new NodePropertySet(leaf, "text", new NodeStringValue("changed"));
        var patched = node with { Properties = node.Properties.SetItem("text", new NodeStringValue("new")) };
        var patch = new DocumentPatch([], [], [new(leaf, node, patched, 1, 1)]);
        var events = DocumentChangeImpact.Annotate([
            Event(1, "SET_NODE_PROPERTY", new NodePropertySet(definitionRoot, "width", new NodeNumberValue(50))),
            Event(2, "SET_NODE_PROPERTY", property),
            Event(3, "EXECUTE_BATCH", new BatchApplied(patch)),
        ], state);
        Assert.Equal(new[] { source, middle, target }.Order(), events[0].AffectedScreenIds!);
        Assert.Equal(new[] { independent }, events[1].AffectedScreenIds!);
        Assert.Equal(new[] { independent }, events[2].AffectedScreenIds!);
    }

    [Fact]
    public void MoveInvalidatesBothScreenOwnersWhenPreviousStateIsAvailable()
    {
        var documentId = Guid.NewGuid();
        var page = Guid.NewGuid();
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var node = Guid.NewGuid();
        DocumentStateReadResult State(bool moved) => new("OK", new DocumentState(
            new DocumentStructure(documentId, [new(page, [source, target])],
                [new(source, moved ? [] : [node], new(100, 100)), new(target, moved ? [node] : [], new(100, 100))],
                [new(node, "Button", [])]), moved ? 2 : 1));
        var change = new CommittedDocumentEvent(documentId, 2, Guid.NewGuid(), "actor", "MOVE_NODE", new NodeMoved(node, target, 0));
        var result = new DocumentChangeImpact.RevisionImpact(State(true)).Annotate(change, new(State(false)));
        Assert.Equal(new[] { source, target }.Order(), result.AffectedScreenIds!);
    }

    [Theory]
    [InlineData("ADD_NODE", false)]
    [InlineData("DELETE_NODE", false)]
    [InlineData("MOVE_NODE", false)]
    [InlineData("DELETE_NODE", true)]
    [InlineData("MOVE_NODE", true)]
    public void StructuralChangesFollowComponentAndTemplateConsumers(string type, bool atomic)
    {
        var documentId = Guid.NewGuid();
        var source = Guid.NewGuid();
        var destination = Guid.NewGuid();
        var middle = Guid.NewGuid();
        var target = Guid.NewGuid();
        var independent = Guid.NewGuid();
        var root = Guid.NewGuid();
        var leaf = Guid.NewGuid();
        var control = Guid.NewGuid();
        var anchor = Guid.NewGuid();
        var independentRoot = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var componentId = Guid.NewGuid();
        var independentComponent = Guid.NewGuid();
        var template = new ControlTemplateUse(new(templateId, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, ComponentValue>());
        static ComponentInstance Instance(Guid node, Guid definition) => new(node, definition, null,
            new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var document = new DocumentStructure(documentId, [new(Guid.NewGuid(), [source, destination, middle, target, independent])],
            [new(source, [root], new(100, 100)), new(destination, [], new(100, 100)),
                new(middle, [control], new(100, 100)), new(target, [anchor], new(100, 100)), new(independent, [independentRoot], new(100, 100))],
            [new(root, "Frame", []), new NodeStructure(control, "Button", [])
                { ControlTemplate = new(template, new Dictionary<string, ControlTemplateUse>()) }, new(anchor, "Button", []),
                new(independentRoot, "Text", [])])
        {
            ComponentDefinitions = [new(templateId, "Template", "", root, [], [], []), new(componentId, "Component", "", control, [], [], []),
                new(independentComponent, "Independent", "", independentRoot, [], [], [])],
            ComponentInstances = [Instance(anchor, componentId)]
        };
        var withInstance = DocumentStructureEditor.InsertComponentInstance(document, root, 0,
            new(leaf, "Text", []), Instance(leaf, independentComponent));
        var withLeaf = DocumentStructureEditor.AddNode(document, root, leaf, "Text");
        var (before, after, payload) = type switch
        {
            "ADD_NODE" => (document, withLeaf, (DocumentEvent)new NodeAdded(root, leaf, "Text")),
            "DELETE_NODE" => (withInstance, DocumentStructureEditor.DeleteNode(withInstance, leaf), new NodeDeleted(leaf)),
            _ => (withLeaf, DocumentStructureEditor.MoveNode(withLeaf, leaf, destination, 0), new NodeMoved(leaf, destination, 0))
        };
        var change = new CommittedDocumentEvent(documentId, 2, Guid.NewGuid(), "actor",
            atomic ? "EXECUTE_BATCH" : type, atomic ? new BatchApplied(DocumentPatch.Between(before, after)) : payload);
        var result = new DocumentChangeImpact.RevisionImpact(new("OK", new(after, 2)))
            .Annotate(change, new(new("OK", new(before, 1))));
        Guid[] expected = type == "MOVE_NODE" ? [source, destination, middle, target] : [source, middle, target];
        Assert.Equal(expected.Order(), result.AffectedScreenIds!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddingFirstTabControlRequiresBroadRefreshForNewCatalogs(bool atomic)
    {
        var screen = Guid.NewGuid();
        var node = Guid.NewGuid();
        var before = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [], new(100, 100))], []);
        var after = DocumentStructureEditor.AddNode(before, screen, node, "TabControl");
        var change = new CommittedDocumentEvent(before.Id, 2, Guid.NewGuid(), "actor",
            atomic ? "EXECUTE_BATCH" : "ADD_NODE",
            atomic ? new BatchApplied(DocumentPatch.Between(before, after)) : new NodeAdded(screen, node, "TabControl"));

        var result = new DocumentChangeImpact.RevisionImpact(new("OK", new(after, 2)))
            .Annotate(change, new(new("OK", new(before, 1))));
        Assert.Null(result.AffectedScreenIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStructuralChangePreventsUsingFinalParentIndexForEarlierEvents(bool atomic)
    {
        var documentId = Guid.NewGuid();
        var page = Guid.NewGuid();
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var node = Guid.NewGuid();
        var oldDocument = new DocumentStructure(documentId, [new(page, [before, after])],
            [new(before, [node], new(100, 100)), new(after, [], new(100, 100))], [new(node, "Button", [])]);
        var document = DocumentStructureEditor.MoveNode(oldDocument, node, after, 0);
        var state = new DocumentStateReadResult("OK", new DocumentState(document, 3));
        CommittedDocumentEvent Event(long revision, string type, DocumentEvent payload) =>
            new(documentId, revision, Guid.NewGuid(), "actor", type, payload);
        var change = new NodePropertySet(node, "text", new NodeStringValue("changed"));
        var events = DocumentChangeImpact.Annotate([
            Event(1, "SET_NODE_PROPERTY", change),
            atomic ? Event(2, "UNDO", new HistoryCompensated(Guid.NewGuid(), false, DocumentPatch.Between(oldDocument, document)))
                : Event(2, "MOVE_NODE", new NodeMoved(node, after, 0)),
            Event(3, "SET_NODE_PROPERTY", change),
        ], state);
        Assert.Null(events[0].AffectedScreenIds);
        Assert.Null(events[1].AffectedScreenIds);
        Assert.Equal(new[] { after }, events[2].AffectedScreenIds!);
    }
}
