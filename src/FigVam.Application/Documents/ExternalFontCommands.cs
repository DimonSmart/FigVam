using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record SetExternalFontFaceCommand(Guid DocumentId, Guid CommandId, long ExpectedRevision,
    FontUploadMetadata Font, string? ExternalUrl) : IDocumentCommand;

internal sealed partial class DocumentCommandOperations
{
    // Null removes an existing external face; uploaded faces are never touched here.
    public Task<CommandResult> HandleAsync(SetExternalFontFaceCommand command, DocumentActor actor, CancellationToken ct = default)
        => EditResources(command.DocumentId, command.CommandId, command.ExpectedRevision, actor, ct, document =>
        {
            var font = command.Font;
            if (font is null || font.FamilyId == Guid.Empty || font.FaceId == Guid.Empty)
                return ("INVALID_FONT_MANIFEST", null, [], null);
            var family = document.Fonts.FirstOrDefault(f => f.Id == font.FamilyId);
            var existing = family?.Faces.FirstOrDefault(f => f.Id == font.FaceId);
            if (family is not null && family.Name != font.FamilyName || existing is { AssetId: not null })
                return ("INVALID_FONT_MANIFEST", null, [], null);
            if (command.ExternalUrl is null && existing is null)
                return ("FONT_FACE_NOT_FOUND", null, [], null);
            if (command.ExternalUrl is not null && !ExternalFontSource.IsAllowed(command.ExternalUrl))
                return ("INVALID_EXTERNAL_FONT_URL", null, [], null);

            var faces = (family?.Faces ?? []).ToList();
            var index = existing is null ? faces.Count : faces.FindIndex(f => f.Id == font.FaceId);
            if (existing is not null) faces.RemoveAt(index);
            if (command.ExternalUrl is not null)
                faces.Insert(index, new(font.FaceId, null, font.FaceName, font.WeightFrom, font.WeightTo, font.Style, command.ExternalUrl));
            var changed = new DocumentFontFamily(font.FamilyId, font.FamilyName, faces);
            var families = document.Fonts.ToList();
            var familyIndex = family is null ? families.Count : families.FindIndex(f => f.Id == font.FamilyId);
            if (family is not null) families.RemoveAt(familyIndex);
            if (faces.Count != 0) families.Insert(familyIndex, changed);
            var next = document with { Fonts = families };
            if (!DocumentFontValidator.IsValid(next.Fonts, next.Assets)) return ("INVALID_FONT_MANIFEST", null, [], null);
            return ("OK", next, [font.FamilyId, font.FaceId], null);
        });
}
