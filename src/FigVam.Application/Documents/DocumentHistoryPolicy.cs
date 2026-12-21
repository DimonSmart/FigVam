using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

/// <summary>History decisions over authoritative state and candidates supplied by the journal.</summary>
public static class DocumentHistoryPolicy
{
    public static bool DiscardsOwnRedo(DocumentEvent? @event)
        => @event is not (VersionSaved or DocumentDeleted or HistoryCompensated);

    public static bool RevalidatesRedo(DocumentEvent? @event)
        => @event is not (VersionSaved or DocumentDeleted);

    public static string CompensatedStatus(HistoryCompensated compensation)
        => compensation.IsRedo ? "ACTIVE" : "UNDONE";

    public static string InitialStatus(DocumentPatch? patch)
        => patch is null ? "RECORDED" : "ACTIVE";

    public static DocumentPatch? CreatePatch(DocumentChange change, DocumentStructure previous, DocumentStructure next)
        => change.Event switch
        {
            DocumentDeleted or VersionSaved or HistoryCompensated => null,
            BatchApplied batch => batch.Patch,
            GuidesEdited guides => guides.Patch,
            ScreenDuplicated screen => screen.Patch,
            ComponentDefinitionDeleted component => component.Patch,
            ComponentInstanceDetached instance => instance.Patch,
            NodePropertySet property => DocumentPatch.ForNodeEdit(previous, next, property.NodeId),
            NodePropertiesSet properties => DocumentPatch.ForNodeEdit(previous, next, properties.NodeId),
            _ => change.HistoryPatch ?? DocumentPatch.Between(previous, next)
        };

    public static bool CanRedo(DocumentStructure current, IEnumerable<DocumentCommandHistoryEntry> undone, INodeProfile profile)
    {
        foreach (var entry in undone.OrderByDescending(e => e.HistoryOrder))
        {
            var applied = entry.Patch!.Apply(current);
            if (applied is null || DocumentStructureValidator.Validate(applied, profile).Count != 0 ||
                ResourceFolders.IntroducesConflicts(current, applied, ResourceFolders.Tokens) ||
                ResourceFolders.IntroducesConflicts(current, applied, ResourceFolders.Images))
                return false;
            current = applied;
        }
        return true;
    }

    // The journal selects an adjacent same-actor/session/type/subject candidate.
    public static DocumentPatch? TryGroup(DocumentPatch? previousPatch, DocumentStructure previous, DocumentStructure next)
        => previousPatch?.Reverse().Apply(previous) is { } groupStart
            ? DocumentPatch.Between(groupStart, next)
            : null;
}
