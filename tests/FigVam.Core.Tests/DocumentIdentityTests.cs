using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Core.Tests;

public sealed class DocumentIdentityTests
{
    private static readonly VisualNodeProfile Profile = new();

    private static DocumentGuide Guide(Guid id, Guid screen) => new(id, JsonSerializer.SerializeToElement(new
    {
        id, startScreenId = screen, name = "Guide",
        steps = new[] { new { screenId = screen, action = "note", text = "View" } }
    }));

    private static DocumentStructure Document()
    {
        var root = new NodeStructure(Guid.NewGuid(), "Frame", []);
        var screen = new ScreenStructure(Guid.NewGuid(), [root.Id], new(800, 600))
            { Guides = [new(Guid.NewGuid(), "x", 10)] };
        return new(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [root])
        {
            ComponentDefinitions = [new(Guid.NewGuid(), "Component", "", root.Id, [], [], [])],
            PrototypeVariables = [new(Guid.NewGuid(), "Flag", PrototypeValueType.Boolean, PrototypeValue.From(false))],
            Guides = [Guide(Guid.NewGuid(), screen.Id)],
            Fonts = [new(Guid.NewGuid(), "Oswald", [new(Guid.NewGuid(), null, "Regular", 400, 400,
                DocumentFontStyle.Normal, "https://fonts.gstatic.com/s/oswald/v57/TK3_WkUHHAIjg75cFRf3bXL8LICs1_FvsUZiZQ.woff2")])]
        };
    }

    [Theory]
    [InlineData("variable")]
    [InlineData("guide")]
    [InlineData("screenGuide")]
    [InlineData("fontFamily")]
    [InlineData("fontFace")]
    public async Task ComponentIdCannotCollideWithAnyDocumentObject(string kind)
    {
        var document = Document();
        Assert.Empty(DocumentStructureValidator.Validate(document, Profile));
        var collision = kind switch
        {
            "variable" => document.PrototypeVariables[0].Id,
            "guide" => document.Guides[0].Id,
            "screenGuide" => document.Screens[0].Guides[0].Id,
            "fontFamily" => document.Fonts[0].Id,
            _ => document.Fonts[0].Faces[0].Id
        };
        document = document with { ComponentDefinitions = [document.ComponentDefinitions[0] with { Id = collision }] };
        Assert.Contains(DocumentStructureValidator.Validate(document, Profile), e => e.Code == "duplicate-id" && e.ObjectId == collision);
        var model = new ComponentModel(document, document.ComponentDefinitions, document.ComponentInstances, document.Tokens, []);
        Assert.Contains(ComponentValidator.Validate(model, Profile), e => e.Code == "duplicate-id" && e.ObjectId == collision);
        var read = await new DocumentFileReader(Profile).ReadJsonAsync(new MemoryStream(DocumentJsonFormat.Serialize(new(1, 0, null, document))));
        Assert.Null(read.Document);
        Assert.Contains(read.Diagnostics, e => e.Code == "duplicate-id" && e.ObjectId == collision);
    }

    [Fact]
    public void GuidedScenarioCannotSharePageId()
    {
        var document = Document();
        var page = document.Pages[0].Id;
        document = document with { Guides = [Guide(page, document.Screens[0].Id)] };
        Assert.Contains(DocumentStructureValidator.Validate(document, Profile), e => e.Code == "duplicate-id" && e.ObjectId == page);
    }

    [Fact]
    public async Task FastCreationCommandsRejectCrossKindCollisionBeforeWriting()
    {
        var doc = Document();
        var journal = new Journal(doc);
        var handler = new DocumentCommandHandler(journal, journal, Profile);
        var actor = new DocumentActor("owner");
        var id = doc.PrototypeVariables[0].Id;
        Assert.Equal("DUPLICATE_ID", (await handler.HandleAsync(new AddPageCommand(doc.Id, Guid.NewGuid(), id), actor)).Code);
        Assert.Equal("DUPLICATE_ID", (await handler.HandleAsync(new AddScreenCommand(doc.Id, Guid.NewGuid(), doc.Pages[0].Id, id, new(800, 600)), actor)).Code);
        Assert.Equal("DUPLICATE_ID", (await handler.HandleAsync(new AddNodeCommand(doc.Id, Guid.NewGuid(), doc.Screens[0].Id, id, "Frame"), actor)).Code);
        Assert.Equal("DUPLICATE_ID", (await handler.HandleAsync(new AddDatasetCommand(doc.Id, Guid.NewGuid(), id, "Data", "{}"), actor)).Code);
        Assert.Equal("DUPLICATE_ID", (await handler.HandleAsync(new EditGuidesCommand(doc.Id, Guid.NewGuid(), 0, [new(id, Guide(id, doc.Screens[0].Id).Definition)]), actor)).Code);
        Assert.Equal("DUPLICATE_ID", (await handler.HandleAsync(new CreateVariableCommand(doc.Id, Guid.NewGuid(),
            new(doc.ComponentDefinitions[0].Id, "Other", PrototypeValueType.Boolean, PrototypeValue.From(false)), 0), actor)).Code);
        Assert.Equal("GUIDE_NOT_FOUND", (await handler.HandleAsync(new EditGuidesCommand(doc.Id, Guid.NewGuid(), 0, [new(id, null)]), actor)).Code);
        Assert.Equal(0, journal.Writes);
        var guide = doc.Guides[0];
        Assert.True((await handler.HandleAsync(new EditGuidesCommand(doc.Id, Guid.NewGuid(), 0, [new(guide.Id, guide.Definition)]), actor)).Accepted);
        Assert.Equal(1, journal.Writes);
        Assert.True((await handler.HandleAsync(new AddPageCommand(doc.Id, Guid.NewGuid(), Guid.NewGuid()), actor)).Accepted);
        Assert.Equal(2, journal.Writes);
    }

    private sealed class Journal(DocumentStructure document) : IDocumentAuthorization, IDocumentCommandJournal
    {
        private DocumentState state = new(document, 0);
        public int Writes { get; private set; }
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
        public async Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId,
            Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, DocumentChange> apply,
            CancellationToken ct = default, Func<ValueTask<CommandResult?>>? authorize = null)
        {
            if (authorize is not null && await authorize() is { } denied) return denied;
            var change = apply(state, _ => throw new InvalidOperationException(), _ => []);
            if (change.State is { } next) { Writes++; state = next; }
            return change.Result;
        }
    }
}
