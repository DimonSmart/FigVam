namespace FigVam.Domain.Preview;

// Resolve controls against runtime surfaces, including modal and popup ownership.
internal sealed class PreviewSurfaceResolver(PreviewDefinition definition, Guid? runtimeSurfaceId)
{
    private IEnumerable<Guid> SurfacesFor(PreviewSnapshot state, Guid nodeId, bool interactiveOnly)
    {
        foreach (var overlay in state.OverlayInstances.Reverse())
            if (overlay.ControlPopup is null && (!interactiveOnly || PreviewNavigationState.IsInteractiveSurface(state, overlay.Id)) &&
                IsNodeOnSurface(state, overlay.Id, nodeId)) yield return overlay.Id;
        if ((!interactiveOnly || PreviewNavigationState.IsInteractiveSurface(state, Guid.Empty)) && IsNodeOnSurface(state, Guid.Empty, nodeId))
            yield return Guid.Empty;
    }

    internal bool HasUniqueSurface(PreviewSnapshot state, Guid nodeId) =>
        SurfacesFor(state, nodeId, false).Take(2).Count() == 1;

    internal PreviewControlAddress Address(PreviewSnapshot state, Guid nodeId, Guid? explicitSurface = null)
    {
        if (explicitSurface is Guid requested)
        {
            if (!PreviewNavigationState.IsInteractiveSurface(state, requested) || !IsNodeOnSurface(state, requested, nodeId))
                throw new InvalidOperationException("The runtime surface does not contain the interactive control.");
            return new(PreviewNavigationState.StateSurface(state, requested), nodeId);
        }
        if (runtimeSurfaceId is Guid scoped && PreviewNavigationState.IsInteractiveSurface(state, scoped) && IsNodeOnSurface(state, scoped, nodeId))
            return new(scoped, nodeId);
        var candidates = SurfacesFor(state, nodeId, true).Take(2).ToArray();
        if (candidates.Length != 1)
            throw new InvalidOperationException(candidates.Length == 0 ? "Control is not on an interactive surface."
                : "Ambiguous runtime control address; specify the target surface ID.");
        return new(candidates[0], nodeId);
    }

    internal Guid? AvailableScreenFor(PreviewSnapshot state, Guid nodeId)
    {
        foreach (var screenId in PreviewNavigationState.AvailableScreens(state))
            if (definition.Screens.Single(s => s.Id == screenId).NodeIds.Contains(nodeId)) return screenId;
        return null;
    }

    internal bool IsNodeOnSurface(PreviewSnapshot state, Guid surfaceId, Guid nodeId)
    {
        if (surfaceId != Guid.Empty)
        {
            var overlay = state.OverlayInstances.FirstOrDefault(o => o.Id == surfaceId);
            if (overlay?.ControlPopup is { } popup)
                return popup.OwnerNodeId == nodeId || popup.DynamicParts.Any(part => part.Id == nodeId) ||
                    popup.SecondaryDynamicParts.Any(part => part.Id == nodeId);
        }
        var screenId = surfaceId == Guid.Empty
            ? state.Selection.ScreenId
            : state.OverlayInstances.FirstOrDefault(o => o.Id == surfaceId)?.ScreenId;
        if (definition.SurfaceMembers.TryGetValue(surfaceId, out var surfaceMembers)) return surfaceMembers.Contains(nodeId);
        return screenId is Guid id && (definition.DefaultMembers.TryGetValue(id, out var defaultMembers)
            ? defaultMembers.Contains(nodeId) : IsNodeOnScreen(id, nodeId));
    }

    internal Guid? OwnerFor(PreviewSnapshot state, Guid nodeId, Guid? sourceSurfaceId = null)
    {
        if (sourceSurfaceId is Guid surfaceId)
        {
            if (!PreviewNavigationState.IsInteractiveSurface(state, surfaceId) || !IsNodeOnSurface(state, surfaceId, nodeId))
                throw new InvalidOperationException("The event source is not an interactive surface containing the node.");
            return surfaceId == Guid.Empty ? null : surfaceId;
        }
        var owner = Address(state, nodeId).SurfaceId;
        return owner == Guid.Empty ? null : owner;
    }
    internal PreviewControlAddress ActionAddress(PreviewSnapshot state, Guid nodeId, Guid? source)
    {
        var preferred = source ?? Guid.Empty;
        if (PreviewNavigationState.IsInteractiveSurface(state, preferred) && IsNodeOnSurface(state, preferred, nodeId))
            return new(PreviewNavigationState.StateSurface(state, preferred), nodeId);
        return Address(state, nodeId);
    }

    internal bool IsNodeOnScreen(Guid screenId, Guid nodeId) =>
        definition.Screens.FirstOrDefault(s => s.Id == screenId)?.NodeIds.Contains(nodeId) == true;
}
