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
        var events = DocumentChangeImpact.Annotate([change], State(true), State(false));
        Assert.Equal(new[] { source, target }.Order(), events[0].AffectedScreenIds!);
    }

    [Fact]
    public void AStructuralChangePreventsUsingFinalParentIndexForEarlierEvents()
    {
        var documentId = Guid.NewGuid();
        var page = Guid.NewGuid();
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var node = Guid.NewGuid();
        var state = new DocumentStateReadResult("OK", new DocumentState(
            new DocumentStructure(documentId, [new(page, [before, after])],
                [new(before, [], new(100, 100)), new(after, [node], new(100, 100))],
                [new(node, "Button", [])]), 3));
        CommittedDocumentEvent Event(long revision, string type, DocumentEvent payload) =>
            new(documentId, revision, Guid.NewGuid(), "actor", type, payload);
        var change = new NodePropertySet(node, "text", new NodeStringValue("changed"));
        var events = DocumentChangeImpact.Annotate([
            Event(1, "SET_NODE_PROPERTY", change),
            Event(2, "MOVE_NODE", new NodeMoved(node, after, 0)),
            Event(3, "SET_NODE_PROPERTY", change),
        ], state);
        Assert.Null(events[0].AffectedScreenIds);
        Assert.Null(events[1].AffectedScreenIds);
        Assert.Equal(new[] { after }, events[2].AffectedScreenIds!);
    }
}
