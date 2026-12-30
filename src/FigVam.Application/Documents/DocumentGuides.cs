using System.Text.Json;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record GuideMutation(Guid Id, JsonElement? Definition, bool AddOnly = false);
public sealed record EditGuidesCommand(Guid DocumentId, Guid CommandId, long ExpectedRevision, IReadOnlyList<GuideMutation> Changes) : IDocumentCommand;
public sealed record GuidesEdited(DocumentPatch Patch) : DocumentEvent;

internal sealed partial class DocumentCommandOperations
{
    public Task<CommandResult> HandleAsync(EditGuidesCommand c, DocumentActor actor, CancellationToken ct = default)
    {
        CommandResult Result(string status, long? revision = null, string? explanation = null) =>
            new(c.DocumentId, c.CommandId, status, revision, actor.Id, null, DateTimeOffset.UtcNow, Explanation: explanation,
                AffectedIds: status == "ACCEPTED" ? c.Changes.Select(x => x.Id).ToArray() : null)
                { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Task.FromResult(Result("FORBIDDEN"));
        if (c.DocumentId == Guid.Empty || c.CommandId == Guid.Empty) return Task.FromResult(Result("INVALID_ID"));
        return execution.ExecuteAsync(c.DocumentId, c.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (c.ExpectedRevision != state.Revision) return new(Result("REVISION_CONFLICT"), null);
            if (c.Changes is not { Count: >= 1 and <= DocumentGuide.Limit } || c.Changes.Any(x => x is null) ||
                c.Changes.Select(x => x.Id).Distinct().Count() != c.Changes.Count)
                return new(Result("INVALID_GUIDE"), null);
            var guides = state.Document.Guides.ToDictionary(g => g.Id);
            foreach (var change in c.Changes)
            {
                if (change.Id == Guid.Empty) return new(Result("INVALID_ID"), null);
                if (change.AddOnly && guides.ContainsKey(change.Id)) continue;
                if (change.Definition is not { } definition)
                {
                    if (change.AddOnly || !guides.Remove(change.Id)) return new(Result("GUIDE_NOT_FOUND"), null);
                    continue;
                }
                if (!guides.ContainsKey(change.Id) && DocumentIds.Contains(state.Document, change.Id))
                    return new(Result("DUPLICATE_ID"), null);
                var guide = new DocumentGuide(change.Id, definition.Clone());
                if (!guide.IsValid()) return new(Result("INVALID_GUIDE", explanation: "Invalid guided scenario definition."), null);
                guides[guide.Id] = guide;
            }
            if (guides.Count > DocumentGuide.Limit) return new(Result("INVALID_GUIDE", explanation: "A document can hold at most 50 guided scenarios."), null);
            var doc = state.Document with { Guides = guides.Values.ToArray() };
            var next = new DocumentState(doc, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision), next, new GuidesEdited(DocumentPatch.Between(state.Document, doc)));
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, c.DocumentId, ct) ? null : Result("FORBIDDEN"));
    }
}
