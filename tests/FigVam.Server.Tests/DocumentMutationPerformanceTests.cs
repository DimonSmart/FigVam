using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Tests;

public sealed class DocumentMutationPerformanceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "figvam-mutations-" + Guid.NewGuid());
    private readonly DocumentActor owner = new("owner");

    [Fact]
    public void PatchesRoundTripOrderedCollectionsAndPreserveUnrelatedEdits()
    {
        var random = new Random(1729);
        var original = Enumerable.Range(0, 40).Select(i => new NodeStructure(Guid.NewGuid(), "Text", []) { Name = i.ToString() }).ToArray();
        var before = new DocumentStructure(Guid.NewGuid(), [], [], original);
        for (var trial = 0; trial < 80; trial++)
        {
            var nodes = original.Where(_ => random.Next(4) != 0).OrderBy(_ => random.Next())
                .Select(n => random.Next(3) == 0 ? n with { Name = "Updated" } : n).ToList();
            nodes.Insert(random.Next(nodes.Count + 1), new(Guid.NewGuid(), "Text", []));
            var after = before with { Nodes = nodes };
            var patch = JsonSerializer.Deserialize<DocumentPatch>(JsonSerializer.Serialize(DocumentPatch.Between(before, after)))!;
            Assert.True(DocumentStructuralEquality.Equal(after, patch.Apply(before)));
            Assert.True(DocumentStructuralEquality.Equal(before, patch.Reverse().Apply(after)));
        }

        var edited = before with { Nodes = original.Select((n, i) => i == 0 ? n with { Name = "New" } : n).ToArray() };
        var local = DocumentPatch.Between(before, edited);
        var foreign = before with { Nodes = original.Select((n, i) => i == 1 ? n with { Name = "Foreign" } : n).ToArray() };
        Assert.Equal("Foreign", local.Apply(foreign)!.Nodes[1].Name);
        Assert.Null(local.Apply(edited));
        Assert.Empty(DocumentPatch.Between(before, JsonSerializer.Deserialize<DocumentStructure>(JsonSerializer.Serialize(before))!).Nodes);
    }

    [Fact]
    public void StructuralEqualityIncludesNestedCollectionsAndPropertyValues()
    {
        var node = new NodeStructure(Guid.NewGuid(), "Frame", [Guid.NewGuid(), Guid.NewGuid()])
        {
            Properties = System.Collections.Immutable.ImmutableSortedDictionary<string, NodePropertyValue>.Empty
                .Add("text", new NodeStringValue("one"))
        };
        var copy = JsonSerializer.Deserialize<NodeStructure>(JsonSerializer.Serialize(node))!;
        Assert.True(DocumentStructuralEquality.Equal(node, copy));
        Assert.False(DocumentStructuralEquality.Equal(node, copy with { ChildIds = copy.ChildIds.Reverse().ToArray() }));
        Assert.False(DocumentStructuralEquality.Equal(node, copy with { Properties = copy.Properties.SetItem("text", new NodeStringValue("two")) }));
    }

    [Fact]
    public async Task CachedWriterSharesUnchangedNodesAndObservesExternalCommits()
    {
        var profile = new VisualNodeProfile();
        var journal = new SqliteDocumentJournal(directory, profile);
        var other = new SqliteDocumentJournal(directory, profile);
        var handler = new DocumentCommandHandler(journal, journal, profile);
        var external = new DocumentCommandHandler(other, other, profile);
        var id = Guid.NewGuid();
        var page = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.True((await journal.CreateAsync(new(id), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddPageCommand(id, Guid.NewGuid(), page), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddScreenCommand(id, Guid.NewGuid(), page, screen, new(800, 600)), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, a, "Text"), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddNodeCommand(id, Guid.NewGuid(), screen, b, "Text"), owner)).Accepted);
        var before = (await journal.ReadAsync(id))!;
        var edit = new SetNodePropertyCommand(id, Guid.NewGuid(), a, "text", new NodeStringValue("First"));
        var result = await handler.HandleAsync(edit, owner);
        Assert.True(result.Accepted);
        var after = (await journal.ReadAsync(id))!;
        Assert.Same(before.Document.Nodes.Single(n => n.Id == b), after.Document.Nodes.Single(n => n.Id == b));
        Assert.Equal(result, await handler.HandleAsync(edit with { Value = new NodeStringValue("Duplicate") }, owner));
        Assert.Same(after, await journal.ReadAsync(id));
        Assert.False((await handler.HandleAsync(edit with { CommandId = Guid.NewGuid(), Property = "fontSize", Value = new NodeNumberValue(-1) }, owner)).Accepted);
        Assert.Same(after, await journal.ReadAsync(id));

        Assert.True((await external.HandleAsync(new SetNodePropertyCommand(id, Guid.NewGuid(), b, "text", new NodeStringValue("External")), owner)).Accepted);
        Assert.True((await handler.HandleAsync(edit with { CommandId = Guid.NewGuid(), Value = new NodeStringValue("Last") }, owner)).Accepted);
        var final = (await journal.ReadAsync(id))!;
        Assert.Equal(new NodeStringValue("External"), final.Document.Nodes.Single(n => n.Id == b).Properties["text"]);
        var reopened = (await new SqliteDocumentJournal(directory, profile).ReadAsync(id))!;
        Assert.Equal(final.Revision, reopened.Revision);
        Assert.True(DocumentStructuralEquality.Equal(final.Document, reopened.Document));
    }

    [Fact]
    public async Task LargeBatchRechecksRealAuthorizationInsideWriteTransaction()
    {
        var profile = new VisualNodeProfile();
        var journal = new SqliteDocumentJournal(directory, profile);
        var id = Guid.NewGuid();
        var page = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var nodes = Enumerable.Range(0, 800).Select(_ => new NodeStructure(Guid.NewGuid(), "Text", [])
        {
            Properties = System.Collections.Immutable.ImmutableSortedDictionary<string, NodePropertyValue>.Empty
                .Add("text", new NodeStringValue(new string('a', 2000)))
        }).ToArray();
        var initial = new DocumentStructure(id, [new(page, [screen])], [new(screen, nodes.Select(n => n.Id).ToArray(), new(800, 600))], nodes);
        Assert.Equal("ACCEPTED", (await journal.CreateImportedAsync(initial, [], owner)).Code);
        var commandId = Guid.NewGuid();
        var checks = 0;
        var result = await journal.ExecuteBatchAsync(id, commandId, previous =>
        {
            var next = previous!.Document with { Nodes = previous.Document.Nodes.Select(n => n with
            {
                Properties = n.Properties.SetItem("text", new NodeStringValue(new string('b', 2000)))
            }).ToArray() };
            return Task.FromResult(new DocumentChange(new(id, commandId, "ACCEPTED", 1, owner.Id, null, DateTimeOffset.UtcNow),
                new(next, 1), new BatchApplied(DocumentPatch.Between(previous.Document, next))));
        }, default, async () =>
        {
            checks++;
            Assert.True(await journal.CanEditAsync(owner, id, default));
            return null;
        });
        Assert.True(result.Accepted);
        Assert.Equal(2, checks);
        Assert.Equal(1, (await new SqliteDocumentJournal(directory, profile).ReadAsync(id))!.Revision);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
