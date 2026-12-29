using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Preview;

internal readonly record struct PreviewItemVariableAddress(Guid SurfaceId, Guid RepeaterId, string ItemKey, Guid VariableId);
internal sealed record PreviewItemPathPart(Guid RepeaterId, string Key, RuntimeItemAddress? Address);
internal sealed record PreviewItemVariableEntry(PrototypeValue Value, IReadOnlyList<PreviewItemPathPart> Path);
internal sealed record PreviewInspectionVariant(Guid AnchorId, Guid DefinitionId, string? Role, Guid? TabId, Guid? VariantId);
internal sealed record PreviewSnapshot(PreviewSelection Selection, IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> Values, IReadOnlyList<PreviewOverlayInstance> OverlayInstances)
{
    public IReadOnlyList<PreviewBehaviorActionTrace> ActionTrace { get; init; } = [];
    public RuntimeDatasetState Datasets { get; init; } = new(new Dictionary<Guid, string>());
    public IReadOnlyDictionary<Guid, RepeaterItemContext> CapturedItems { get; init; } = new Dictionary<Guid, RepeaterItemContext>();
    public ControlPartStateOverride? InspectionControl { get; init; }
    public PreviewInspectionVariant? ManualVariant { get; init; }
    public IReadOnlyDictionary<Guid, PrototypeValue> Variables { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PrototypeValue>(new Dictionary<Guid, PrototypeValue>());
    public IReadOnlyDictionary<PreviewControlAddress, IReadOnlyList<PreviewItemPathPart>> ItemStatePaths { get; init; } = new Dictionary<PreviewControlAddress, IReadOnlyList<PreviewItemPathPart>>();
    public IReadOnlyDictionary<PreviewItemVariableAddress, PreviewItemVariableEntry> ItemVariables { get; init; } = new Dictionary<PreviewItemVariableAddress, PreviewItemVariableEntry>();
    public IReadOnlyDictionary<PreviewControlAddress, CollectionView> CollectionViews { get; init; } = new Dictionary<PreviewControlAddress, CollectionView>();
    public IReadOnlyDictionary<PreviewControlAddress, IReadOnlySet<string>> CollectionSelections { get; init; } = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>();
    public IReadOnlyDictionary<PreviewControlAddress, IReadOnlySet<string>> CollapsedGroups { get; init; } = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>();
    public IReadOnlyDictionary<PreviewControlAddress, FigVam.Domain.Layout.PreviewScrollOffset> ScrollOffsets { get; init; } =
        new Dictionary<PreviewControlAddress, FigVam.Domain.Layout.PreviewScrollOffset>();
    public IReadOnlyDictionary<string, double> SplitRatios { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(new Dictionary<string, double>());
    public IReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState> DisclosureStates { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(new Dictionary<PreviewControlAddress, PreviewDisclosureState>());
}
