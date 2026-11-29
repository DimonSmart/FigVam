using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Tests;

public sealed class ScreenGuideTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "figvam-guides-" + Guid.NewGuid());
    private readonly DocumentActor owner = new("owner");

    [Fact]
    public async Task GuideCommandsAreRevisionedReplayableUndoableAndCopied()
    {
        var profile = new VisualNodeProfile();
        var journal = new SqliteDocumentJournal(directory, profile);
        var handler = new DocumentCommandHandler(journal, journal, profile);
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var guide = new ScreenGuide(Guid.NewGuid(), "y", 12.5);
        Assert.True((await journal.CreateAsync(new(doc), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddPageCommand(doc, Guid.NewGuid(), page), owner)).Accepted);
        Assert.True((await handler.HandleAsync(new AddScreenCommand(doc, Guid.NewGuid(), page, screen, new(800, 600)), owner)).Accepted);
        async Task<DocumentState> State() => (await journal.ReadAsync(doc))!;
        async Task<ScreenGuide[]> Guides() => (await State()).Document.Screens.Single(s => s.Id == screen).Guides.ToArray();
        async Task<CommandResult> Edit(string action, params ScreenGuide[] guides) =>
            await handler.HandleAsync(new EditScreenGuidesCommand(doc, Guid.NewGuid(), screen, (await State()).Revision, action, guides), owner);
        Assert.Empty(await Guides());
        var create = new EditScreenGuidesCommand(doc, Guid.NewGuid(), screen, (await State()).Revision, "create", [guide]);
        var accepted = await handler.HandleAsync(create, owner);
        Assert.True(accepted.Accepted, accepted.Code);
        var replay = await handler.HandleAsync(create, owner);
        Assert.Equal(accepted.Revision, replay.Revision);
        Assert.Equal(accepted.CommandId, replay.CommandId);
        Assert.Equal(guide, Assert.Single(await Guides()));
        Assert.Equal("REVISION_CONFLICT", (await handler.HandleAsync(create with { CommandId = Guid.NewGuid() }, owner)).Code);
        Assert.Equal("INVALID_GUIDE", (await Edit("create", guide with { Id = Guid.NewGuid(), Position = -1 })).Code);
        Assert.True((await Edit("import", guide, guide with { Id = Guid.NewGuid() })).Accepted);
        Assert.Single(await Guides());
        Assert.True((await Edit("move", guide with { Axis = "x", Position = 47.25 })).Accepted);
        Assert.Equal(guide with { Position = 47.25 }, Assert.Single(await Guides()));
        Assert.True((await Edit("delete", guide)).Accepted);
        Assert.Empty(await Guides());
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Equal(47.25, Assert.Single(await Guides()).Position);
        Assert.True((await handler.HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        Assert.Empty(await Guides());
        Assert.True((await handler.HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), owner)).Accepted);
        var copy = Guid.NewGuid();
        Assert.True((await handler.HandleAsync(new DuplicateScreenCommand(doc, Guid.NewGuid(), screen, copy, (await State()).Revision), owner)).Accepted);
        var reopened = new SqliteDocumentJournal(directory, new VisualNodeProfile());
        var restored = (await reopened.ReadAsync(doc))!.Document;
        var copied = Assert.Single(restored.Screens.Single(s => s.Id == copy).Guides);
        Assert.NotEqual(guide.Id, copied.Id);
        Assert.Equal("y", copied.Axis);
        Assert.Equal(47.25, copied.Position);
        Assert.Empty(restored.Nodes);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
