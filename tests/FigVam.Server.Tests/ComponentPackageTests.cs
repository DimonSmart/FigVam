using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Tests;

public sealed class ComponentPackageTests
{
    private sealed class Profile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool SupportsPreviewEvent(string kind, FigVam.Domain.Preview.PreviewEvent @event) => false;
        public bool SupportsPreviewAction(FigVam.Domain.Preview.PreviewAction action) => false;
        public bool SupportsDemoValue(string kind) => false;
        public bool IsKnownKind(string kind) => kind == "test";
        public bool CanContainChildren(string kind) => kind == "test";
        public NodePropertyDefinition? GetProperty(string kind, string property) => null;
    }

    private static ComponentDefinition Component(string name, Guid root) => new(Guid.NewGuid(), name, "", root, [], [], []);
    private static DocumentStructure Sample(out ComponentDefinition first, out ComponentDefinition second, out Guid unrelated)
    {
        var root = Guid.NewGuid(); var child = Guid.NewGuid(); var other = Guid.NewGuid(); unrelated = Guid.NewGuid();
        var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        first = Component("Card", root);
        second = Component("Badge", other);
        return new(Guid.NewGuid(), [new(page, [screen])], [new(screen, [root, other, unrelated], new(800, 600))],
            [new(root, "test", [child]), new(child, "test", []), new(other, "test", []), new(unrelated, "test", [])])
        {
            ComponentDefinitions = [first, second]
        };
    }

    [Fact]
    public void ClosureIsMinimalAndSelectingTwoRootsIncludesBoth()
    {
        var source = Sample(out var first, out var second, out var unrelated);
        var profile = new Profile();
        var one = ComponentPackageDependencies.Project(source, [first.Id], profile);
        Assert.Empty(one.Diagnostics);
        Assert.NotNull(one.Document);
        Assert.Equal(2, one.Document.Nodes.Count);
        Assert.Equal(first.Id, Assert.Single(one.Document.ComponentDefinitions).Id);
        Assert.DoesNotContain(one.Document.Nodes, node => node.Id == unrelated);
        var both = ComponentPackageDependencies.Project(source, [first.Id, second.Id, first.Id], profile);
        Assert.Empty(both.Diagnostics);
        Assert.NotNull(both.Document);
        Assert.Equal(2, both.Document.ComponentDefinitions.Count);
        Assert.Equal(3, both.Document.Nodes.Count);
        Assert.Null(ComponentPackageDependencies.Project(source, [Guid.NewGuid()], profile).Document);
    }

    [Fact]
    public void ImportPlanCopiesIdentityAndRenamesCollidingComponentsWithoutChangingTarget()
    {
        var source = Sample(out var first, out var second, out _);
        var target = Sample(out var targetFirst, out _, out _);
        var profile = new Profile();
        var projected = ComponentPackageDependencies.Project(source, [first.Id, second.Id], profile);
        Assert.NotNull(projected.Document);
        var read = new DocumentReadResult(new(1, 0, null, projected.Document), [])
        { Package = new(1, "Coffee", [first.Id, second.Id]) };
        var plan = ComponentPackageImportPlanner.Plan(target, read, [first.Id], new Dictionary<Guid, Guid>(), profile);
        Assert.Empty(plan.Diagnostics);
        Assert.NotNull(plan.Document);
        Assert.Equal(2, target.ComponentDefinitions.Count);
        Assert.Equal(3, plan.Document.ComponentDefinitions.Count);
        var imported = plan.Document.ComponentDefinitions.Single(d => d.Id == plan.IdentityMap[first.Id]);
        Assert.Equal("Card (Imported)", imported.Name);
        Assert.NotEqual(first.Id, imported.Id);
        Assert.Equal(plan.IdentityMap[first.RootNodeId], imported.RootNodeId);
        Assert.Contains(plan.Document.ComponentDefinitions, d => d == targetFirst);
        Assert.DoesNotContain(second.Id, plan.IdentityMap.Keys);
        Assert.Empty(DocumentStructureValidator.Validate(plan.Document, profile));
    }

    [Fact]
    public async Task ContainerRoundTripAndJournalImportAreDeterministicAtomicAndUndoable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-packages-" + Guid.NewGuid());
        try
        {
            var source = Sample(out var first, out _, out _);
            var target = Guid.NewGuid();
            var actor = new DocumentActor("owner");
            var profile = new Profile();
            var journal = new SqliteDocumentJournal(directory, profile);
            Assert.Equal("ACCEPTED", (await journal.CreateImportedAsync(source, [], actor)).Code);
            Assert.True((await journal.CreateAsync(new(target), actor)).Accepted);
            var metadata = new ComponentPackageMetadata(1, "Coffee", [first.Id]);
            var exporter = new ComponentPackageExporter(journal, journal, journal, profile);
            var result = await exporter.ExportAsync(source.Id, 0, metadata, actor, false);
            Assert.Equal("OK", result.Analysis.Code);
            Assert.NotNull(result.Content);
            Assert.Equal(result.Content, (await exporter.ExportAsync(source.Id, 0, metadata, actor, false)).Content);
            Assert.Equal("FORBIDDEN", (await exporter.ExportAsync(source.Id, 0, metadata, new("outsider"), false)).Analysis.Code);
            var reader = new DocumentFileReader(profile);
            var read = await reader.ReadComponentPackageAsync(new MemoryStream(result.Content));
            Assert.Empty(read.Diagnostics);
            Assert.NotNull(read.Package);
            Assert.Equal(first.Id, Assert.Single(read.Package.RootComponentIds));
            Assert.Null((await reader.ReadContainerAsync(new MemoryStream(result.Content))).Document);
            var importer = new ComponentPackageImporter(journal, reader, journal, journal, profile);
            var analyze = await importer.AnalyzeAsync(target, new MemoryStream(result.Content), null, null, actor);
            Assert.Equal("OK", analyze.Code);
            Assert.Equal(0, (await journal.ReadAsync(target))!.Revision);
            var commandId = Guid.NewGuid();
            var import = await importer.ImportAsync(target, commandId, 0, new MemoryStream(result.Content), null, null, actor);
            Assert.True(import.Accepted, import.Explanation);
            Assert.Equal(1, import.Revision);
            Assert.Equal(import, await importer.ImportAsync(target, commandId, 0, new MemoryStream(result.Content), null, null, actor));
            var conflict = await importer.ImportAsync(target, Guid.NewGuid(), 0, new MemoryStream(result.Content), null, null, actor);
            Assert.Equal("REVISION_CONFLICT", conflict.Code);
            var reopened = new SqliteDocumentJournal(directory, profile);
            Assert.Single((await reopened.ReadAsync(target))!.Document.ComponentDefinitions);
            var handler = new DocumentCommandHandler(reopened, reopened, profile);
            Assert.True((await handler.HandleAsync(new UndoDocumentCommand(target, Guid.NewGuid()), actor)).Accepted);
            Assert.Empty((await reopened.ReadAsync(target))!.Document.ComponentDefinitions);
            Assert.True((await handler.HandleAsync(new RedoDocumentCommand(target, Guid.NewGuid()), actor)).Accepted);
            Assert.Single((await reopened.ReadAsync(target))!.Document.ComponentDefinitions);
            Assert.Equal(0, (await journal.ReadAsync(source.Id))!.Revision);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
