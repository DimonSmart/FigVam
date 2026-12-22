using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record EditScreenGuidesCommand(Guid DocumentId, Guid CommandId, Guid ScreenId,
    long ExpectedRevision, string Action, IReadOnlyList<ScreenGuide> Guides) : IDocumentCommand;

internal sealed partial class DocumentCommandOperations
{
    public async Task<CommandResult> HandleAsync(EditScreenGuidesCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        CommandResult Result(string code, long? revision = null) =>
            new(command.DocumentId, command.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow,
                ScreenId: command.ScreenId, AffectedIds: command.Guides?.Where(g => g is not null).Select(g => g.Id).ToArray()) { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Result("FORBIDDEN");
        if (command.DocumentId == Guid.Empty || command.CommandId == Guid.Empty || command.ScreenId == Guid.Empty)
            return Result("INVALID_ID");
        if (command.ExpectedRevision < 0) return Result("INVALID_REVISION");

        return await execution.ExecuteAsync(command.DocumentId, command.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != command.ExpectedRevision) return new(Result("REVISION_CONFLICT"), null);
            var screen = state.Document.Screens.FirstOrDefault(s => s.Id == command.ScreenId);
            if (screen is null) return new(Result("SCREEN_NOT_FOUND"), null);
            if (command.Action is not ("create" or "move" or "delete" or "import") ||
                command.Guides is null || command.Guides.Count is < 1 or > ScreenGuide.MaxCount ||
                (command.Action != "import" && command.Guides.Count != 1) ||
                command.Guides.Any(g => !ScreenGuide.IsValid(g)))
                return new(Result("INVALID_GUIDE"), null);

            var guides = screen.Guides.ToList();
            foreach (var guide in command.Guides)
            {
                var index = guides.FindIndex(g => g.Id == guide.Id);
                if (command.Action == "import")
                {
                    // Legacy browser IDs survive retry. Equivalent guides from another browser
                    // also collapse into the existing guide, without replacing its identity.
                    if (index >= 0 || guides.Any(g => g.Axis == guide.Axis && g.Position == guide.Position)) continue;
                    guides.Add(guide);
                }
                else if (command.Action == "create")
                {
                    if (index >= 0) return new(Result("DUPLICATE_ID"), null);
                    guides.Add(guide);
                }
                else
                {
                    if (index < 0) return new(Result("GUIDE_NOT_FOUND"), null);
                    if (command.Action == "delete") guides.RemoveAt(index);
                    else guides[index] = guides[index] with { Position = guide.Position };
                }
            }
            if (guides.Count > ScreenGuide.MaxCount) return new(Result("INVALID_GUIDE"), null);
            var document = state.Document with
            {
                Screens = state.Document.Screens.Select(s => s.Id == screen.Id ? s with { Guides = guides.ToArray() } : s).ToArray()
            };
            if (DocumentStructureValidator.Validate(document, profile).FirstOrDefault() is { } error)
                return new(Result(error.Code == "duplicate-id" ? "DUPLICATE_ID" : error.Code), null);
            var next = new DocumentState(document, checked(state.Revision + 1));
            // The existing patch event already supports durable replay, reconnect and safe compensation.
            return new(Result("ACCEPTED", next.Revision), next, new BatchApplied(DocumentPatch.Between(state.Document, document)));
        }, cancellationToken, authorize: async () => await authorization.CanEditAsync(actor, command.DocumentId, cancellationToken)
            ? null : Result("FORBIDDEN"));
    }
}
