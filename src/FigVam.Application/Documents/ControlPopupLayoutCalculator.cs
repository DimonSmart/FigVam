using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public static class ControlPopupLayoutCalculator
{
    public static ControlPopupLayoutProjection? Calculate(DocumentStructure document, INodeProfile profile,
        PreviewSession session, Guid surfaceId, IReadOnlyList<ControlPartStateOverride>? partStates = null)
    {
        var surfaces = OverlaySurfaceProjection.Calculate(document, profile, session).Surfaces;
        var surface = surfaces.FirstOrDefault(item =>
            item.InstanceId == surfaceId && item.ContentSource == "ControlTemplatePart" &&
            item.OwnerNodeId is not null && item.ContentRootNodeId is not null);
        if (surface is null || surface.OwnerNodeId is not Guid ownerId || surface.ContentRootNodeId is not Guid rootId)
            return null;

        var parentId = session.OverlayInstances.Single(o => o.Id == surfaceId).ParentId;
        var ownerWidth = surfaces.First(s => s.InstanceId == parentId).Bounds.Width;
        return CalculateCore(document, profile, session, surface, ownerId, rootId, partStates, measure: false, ownerWidth);
    }

    // Measure the actual materialized tree before placement; do not recursively
    // invoke OverlaySurfaceProjection while calculating its desired size.
    internal static double MeasureHeight(DocumentStructure document, INodeProfile profile,
        PreviewSession session, PreviewOverlayInstance instance, double width, double fallbackHeight, double ownerWidth)
    {
        var popup = instance.ControlPopup!;
        var provisional = new OverlaySurfaceLayout(instance.Id, instance.ScreenId,
            new LayoutRect(0, 0, width, fallbackHeight), true, false);
        var measured = CalculateCore(document, profile, session, provisional, popup.OwnerNodeId,
            popup.ContentRootNodeId, null, measure: true, ownerWidth);
        return measured?.Layout.Boxes.FirstOrDefault(b => b.ObjectId == popup.ContentRootNodeId)?.Bounds.Height
            ?? fallbackHeight;
    }

    private static ControlPopupLayoutProjection? CalculateCore(DocumentStructure document, INodeProfile profile,
        PreviewSession session, OverlaySurfaceLayout surface, Guid ownerId, Guid rootId,
        IReadOnlyList<ControlPartStateOverride>? partStates, bool measure, double ownerWidth)
    {
        var surfaceId = surface.InstanceId!.Value;
        var runtime = PreviewRuntimeProjection.Create(document, profile, session.ForSurface(surfaceId), partStates, scopedViewportWidth: ownerWidth);
        var nodes = runtime.Nodes.ToDictionary(node => node.Id);
        if (!nodes.TryGetValue(rootId, out var popupRoot)) return null;
        if (nodes.Values.FirstOrDefault(node => node.ChildIds.Contains(rootId)) is { } parent)
            nodes[parent.Id] = parent with { ChildIds = parent.ChildIds.Where(child => child != rootId).ToArray() };

        var rootProperties = (popupRoot.DisclosurePopupProperties ?? popupRoot.Properties)
            .SetItem("visible", new NodeBooleanValue(true));
        if (profile.GetProperty(popupRoot.Kind, "width") is not null)
            rootProperties = rootProperties.SetItem("width", new NodeNumberValue(surface.Bounds.Width));
        if (!measure && profile.GetProperty(popupRoot.Kind, "height") is not null)
            rootProperties = rootProperties.SetItem("height", new NodeNumberValue(surface.Bounds.Height));
        if (profile.GetProperty(popupRoot.Kind, "widthMode") is not null)
            rootProperties = rootProperties.SetItem("widthMode", new NodeEnumValue("Fixed"));
        if (!measure && profile.GetProperty(popupRoot.Kind, "heightMode") is not null)
            rootProperties = rootProperties.SetItem("heightMode", new NodeEnumValue("Fixed"));
        if (profile.GetProperty(popupRoot.Kind, "x") is not null)
            rootProperties = rootProperties.SetItem("x", new NodeNumberValue(0));
        if (profile.GetProperty(popupRoot.Kind, "y") is not null)
            rootProperties = rootProperties.SetItem("y", new NodeNumberValue(0));
        nodes[rootId] = popupRoot with { Properties = rootProperties };
        // Hidden template parts must not reserve space in a live popup.
        var hidden = nodes.Values.Where(n => n.Properties.GetValueOrDefault("visible") is NodeBooleanValue { Value: false })
            .Select(n => n.Id).ToHashSet();
        foreach (var node in nodes.Values.ToArray())
            if (node.ChildIds.Any(hidden.Contains))
                nodes[node.Id] = node with { ChildIds = node.ChildIds.Where(id => !hidden.Contains(id)).ToArray() };

        var screenId = Guid.NewGuid();
        var dimensions = new ScreenDimensions(surface.Bounds.Width, surface.Bounds.Height);
        var syntheticScreen = new ScreenStructure(screenId, [rootId], dimensions) { Name = "Control Popup" };
        var popupDocument = document with { Screens = [syntheticScreen], Nodes = nodes.Values.ToArray() };
        var layout = DocumentScreenLayout.Calculate(popupDocument, screenId, profile, dimensions,
            session.Selection.Theme, projectControls: false,
            collapseBehaviorHidden: true);

        var descendants = new List<NodeStructure>();
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(rootId);
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id) || !nodes.TryGetValue(id, out var node)) continue;
            descendants.Add(node);
            for (var index = node.ChildIds.Count - 1; index >= 0; index--) pending.Push(node.ChildIds[index]);
        }
        if (!measure)
            layout = layout with { Boxes = PreviewScrollGeometry.Project(layout.Boxes, descendants, screenId,
                profile, session.ScrollOffsetsForSurface(surfaceId)) };
        return new(surfaceId, ownerId, rootId, surface, layout, descendants);
    }
}
