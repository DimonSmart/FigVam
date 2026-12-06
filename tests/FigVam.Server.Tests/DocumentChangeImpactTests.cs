using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class DocumentChangeImpactTests
{
    [Fact]
    public void ScalarChangesInIndependentScreenAreLocalButSharedSourceIsBroad()
    {
        var documentId = Guid.NewGuid();
        var page = Guid.NewGuid();
        var source = Guid.NewGuid();
        var independent = Guid.NewGuid();
        var definitionRoot = Guid.NewGuid();
        var leaf = Guid.NewGuid();
        var node = new NodeStructure(leaf, "Button", []);
        var state = new DocumentStateReadResult("OK", new DocumentState(
            new DocumentStructure(documentId, [new(page, [source, independent])],
                [new(source, [definitionRoot], new(100, 100)), new(independent, [leaf], new(100, 100))],
                [new(definitionRoot, "Frame", []), node])
            {
                ComponentDefinitions = [new ComponentDefinition(Guid.NewGuid(), "Source", "", definitionRoot, [], [], [])]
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
        Assert.Null(events[0].AffectedScreenId);
        Assert.Equal(independent, events[1].AffectedScreenId);
        Assert.Equal(independent, events[2].AffectedScreenId);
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
        Assert.Null(events[0].AffectedScreenId);
        Assert.Null(events[1].AffectedScreenId);
        Assert.Equal(after, events[2].AffectedScreenId);
    }
}
