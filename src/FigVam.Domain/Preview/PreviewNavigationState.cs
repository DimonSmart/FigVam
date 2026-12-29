using FigVam.Domain.Documents;

namespace FigVam.Domain.Preview;

// Surface membership and snapshot transitions; no session history or effect execution.
internal static class PreviewNavigationState
{
    internal static Guid StateSurface(PreviewSnapshot state, Guid surfaceId) =>
        state.OverlayInstances.FirstOrDefault(o => o.Id == surfaceId) is { ControlPopup: not null } popup
            ? popup.ParentId ?? Guid.Empty : surfaceId;

    internal static IEnumerable<Guid> AvailableScreens(PreviewSnapshot state)
    {
        foreach (var overlay in state.OverlayInstances.Reverse())
        {
            if (overlay.EffectiveConfiguration.Interactive) yield return overlay.ScreenId;
            if (overlay.EffectiveConfiguration.Modal) yield break;
        }
        yield return state.Selection.ScreenId;
    }

    internal static bool IsInteractiveSurface(PreviewSnapshot state, Guid surfaceId)
    {
        if (surfaceId == Guid.Empty) return !state.OverlayInstances.Any(o => o.EffectiveConfiguration.Modal);
        var stack = state.OverlayInstances.ToArray();
        var index = Array.FindIndex(stack, o => o.Id == surfaceId);
        if (index < 0 || !stack[index].EffectiveConfiguration.Interactive) return false;
        var modalIndex = Array.FindLastIndex(stack, o => o.EffectiveConfiguration.Modal);
        return index >= modalIndex;
    }

    internal static PreviewSnapshot Navigate(PreviewSnapshot state, Guid screenId) => state with
    {
        Selection = state.Selection with { ScreenId = screenId, VariantId = screenId == state.Selection.ScreenId ? state.Selection.VariantId : null },
        OverlayInstances = Array.AsReadOnly(Array.Empty<PreviewOverlayInstance>()),
        CapturedItems = new Dictionary<Guid, RepeaterItemContext>(),
        Values = BaseValues(state.Values),
        ItemStatePaths = state.ItemStatePaths.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
        ItemVariables = state.ItemVariables.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
        CollectionViews = state.CollectionViews.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
        CollectionSelections = state.CollectionSelections.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
        CollapsedGroups = state.CollapsedGroups.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
        ScrollOffsets = state.ScrollOffsets.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
        SplitRatios = BaseSplitRatios(state.SplitRatios),
        DisclosureStates = EmptyDisclosureStates()
    };

    internal static PreviewSnapshot Select(PreviewSnapshot current, PreviewSelection selection)
    {
        var changedScreen = selection.ScreenId != current.Selection.ScreenId;
        return current with
        {
            Selection = selection,
            OverlayInstances = changedScreen ? Array.AsReadOnly(Array.Empty<PreviewOverlayInstance>()) : current.OverlayInstances,
            CapturedItems = changedScreen ? new Dictionary<Guid, RepeaterItemContext>() : current.CapturedItems,
            Values = changedScreen ? BaseValues(current.Values) : current.Values,
            ItemStatePaths = changedScreen ? current.ItemStatePaths.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.ItemStatePaths,
            ItemVariables = changedScreen ? current.ItemVariables.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.ItemVariables,
            CollectionViews = changedScreen ? current.CollectionViews.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.CollectionViews,
            CollectionSelections = changedScreen ? current.CollectionSelections.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.CollectionSelections,
            ScrollOffsets = changedScreen ? current.ScrollOffsets.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.ScrollOffsets,
            SplitRatios = changedScreen ? BaseSplitRatios(current.SplitRatios) : current.SplitRatios,
            DisclosureStates = changedScreen ? EmptyDisclosureStates() : current.DisclosureStates
        };
    }
    internal static PreviewSnapshot RemoveSurface(PreviewSnapshot state, Guid id)
    {
        var removed = new HashSet<Guid> { id };
        foreach (var overlay in state.OverlayInstances)
            if (overlay.ParentId is Guid parent && removed.Contains(parent)) removed.Add(overlay.Id);
        var states = state.DisclosureStates.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(p => p.Key, p => p.Value);
        foreach (var overlay in state.OverlayInstances.Where(o => removed.Contains(o.Id) && o.ControlPopup is not null))
            if (overlay.ControlPopup is { } popup)
                states.Remove(new(overlay.ParentId ?? Guid.Empty, popup.OwnerNodeId));
        return state with
        {
            OverlayInstances = Array.AsReadOnly(state.OverlayInstances.Where(o => !removed.Contains(o.Id)).ToArray()),
            CapturedItems = state.CapturedItems.Where(p => !removed.Contains(p.Key)).ToDictionary(),
            Values = state.Values.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(p => p.Key, p => p.Value),
            ItemStatePaths = state.ItemStatePaths.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            ItemVariables = state.ItemVariables.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            CollectionViews = state.CollectionViews.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            CollectionSelections = state.CollectionSelections.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            CollapsedGroups = state.CollapsedGroups.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            ScrollOffsets = state.ScrollOffsets.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            SplitRatios = state.SplitRatios.Where(p => p.Key.Split(':') is not { Length: 5 } parts ||
                !Guid.TryParse(parts[3], out var surfaceId) || !removed.Contains(surfaceId)).ToDictionary(p => p.Key, p => p.Value),
            DisclosureStates = new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(states)
        };
    }

    private static IReadOnlyDictionary<string, double> BaseSplitRatios(IReadOnlyDictionary<string, double> source) =>
        source.Where(p => p.Key.Split(':').Length == 4).ToDictionary(p => p.Key, p => p.Value);
    private static IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> BaseValues(IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> source) =>
        source.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(p => p.Key, p => p.Value);
    private static IReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState> EmptyDisclosureStates() =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(new Dictionary<PreviewControlAddress, PreviewDisclosureState>());
}
