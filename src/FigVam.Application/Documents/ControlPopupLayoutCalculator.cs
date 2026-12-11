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
        var surface = OverlaySurfaceProjection.Calculate(document, profile, session).Surfaces.FirstOrDefault(item =>
            item.InstanceId == surfaceId && item.ContentSource == "ControlTemplatePart" &&
            item.OwnerNodeId is not null && item.ContentRootNodeId is not null);
        if (surface is null || surface.OwnerNodeId is not Guid ownerId || surface.ContentRootNodeId is not Guid rootId)
            return null;

        var runtime = PreviewRuntimeProjection.Create(document, profile, session.ForSurface(surfaceId), partStates);
        var nodes = runtime.Nodes.ToDictionary(node => node.Id);
        if (!nodes.TryGetValue(rootId, out var popupRoot)) return null;
        if (nodes.Values.FirstOrDefault(node => node.ChildIds.Contains(rootId)) is { } parent)
            nodes[parent.Id] = parent with { ChildIds = parent.ChildIds.Where(child => child != rootId).ToArray() };

        var rootProperties = popupRoot.Properties.SetItem("visible", new NodeBooleanValue(true));
        if (profile.GetProperty(popupRoot.Kind, "width") is not null)
            rootProperties = rootProperties.SetItem("width", new NodeNumberValue(surface.Bounds.Width));
        if (profile.GetProperty(popupRoot.Kind, "height") is not null)
            rootProperties = rootProperties.SetItem("height", new NodeNumberValue(surface.Bounds.Height));
        if (profile.GetProperty(popupRoot.Kind, "widthMode") is not null)
            rootProperties = rootProperties.SetItem("widthMode", new NodeEnumValue("Fixed"));
        if (profile.GetProperty(popupRoot.Kind, "heightMode") is not null)
            rootProperties = rootProperties.SetItem("heightMode", new NodeEnumValue("Fixed"));
        if (profile.GetProperty(popupRoot.Kind, "x") is not null)
            rootProperties = rootProperties.SetItem("x", new NodeNumberValue(0));
        if (profile.GetProperty(popupRoot.Kind, "y") is not null)
            rootProperties = rootProperties.SetItem("y", new NodeNumberValue(0));
        nodes[rootId] = popupRoot with { Properties = rootProperties };

        var screenId = Guid.NewGuid();
        var dimensions = new ScreenDimensions(surface.Bounds.Width, surface.Bounds.Height);
        var syntheticScreen = new ScreenStructure(screenId, [rootId], dimensions) { Name = "Control Popup" };
        var popupDocument = document with { Screens = [syntheticScreen], Nodes = nodes.Values.ToArray() };
        var layout = DocumentScreenLayout.Calculate(popupDocument, screenId, profile, dimensions,
            session.Selection.Theme, projectControls: false,
            collapseBehaviorHidden: session.HasBehaviorBindings);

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
        return new(surfaceId, ownerId, rootId, surface, layout, descendants);
    }
}
