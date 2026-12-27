using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

public sealed record OverlaySurfaceLayout(Guid? InstanceId, Guid ScreenId, LayoutRect Bounds, bool Interactive,
    bool Modal, OverlayPlacement? RequestedPlacement = null, OverlayPlacement? ActualPlacement = null,
    string? BackdropColor = null)
{
    public string ContentSource { get; init; } = "Screen";
    public Guid? OwnerNodeId { get; init; }
    public string? PopupRole { get; init; }
    public string? DynamicRole { get; init; }
    public Guid? ContentRootNodeId { get; init; }
    public IReadOnlyList<PreviewDynamicPart> DynamicParts { get; init; } = [];
    public string? SecondaryDynamicRole { get; init; }
    public IReadOnlyList<PreviewDynamicPart> SecondaryDynamicParts { get; init; } = [];
}

internal sealed record OverlayLayoutProjection(IReadOnlyList<OverlaySurfaceLayout> Surfaces,
    IReadOnlyList<Guid> MissingAnchorInstances);

// Authoring, layout queries and Preview geometry use the same reference layout calculation.
internal static class OverlaySurfaceProjection
{
    internal static OverlayLayoutProjection Calculate(DocumentStructure document, INodeProfile profile, PreviewSession session)
    {
        var selection = session.Selection;
        var viewport = new LayoutSize(selection.Viewport.Width, selection.Viewport.Height);
        var viewportBounds = new LayoutRect(0, 0, viewport.Width, viewport.Height);
        var instances = session.OverlayInstances;
        var modalIndex = -1;
        for (var index = 0; index < instances.Count; index++)
            if (instances[index].EffectiveConfiguration.Modal) modalIndex = index;
        var surfaces = new List<OverlaySurfaceLayout>
        {
            new(null, selection.ScreenId, viewportBounds, modalIndex < 0, false)
        };
        var missing = new HashSet<Guid>();
        var layouts = new Dictionary<(Guid Screen, double Width, double Height, Guid Surface), CalculatedScreenLayout?>();

        CalculatedScreenLayout? Layout(Guid screenId, double width, double height, Guid surfaceId)
        {
            var scoped = session.ForSurface(surfaceId);
            var key = (screenId, width, height, surfaceId);
            if (layouts.TryGetValue(key, out var cached)) return cached;
            var variant = surfaceId == Guid.Empty ? selection.VariantId : null;
            var query = new ScreenLayoutQuery(screenId, Viewport: new(width, height),
                VariantId: variant, DatasetId: selection.DatasetId, Theme: selection.Theme)
            {
                SplitRatios = scoped.SplitRatiosFor(screenId, variant),
                TabSelections = scoped.TabSelections(),
                NumericValues = scoped.NumericValues(),
                ToggleValues = scoped.ToggleValues(),
                TextValues = scoped.TextInputValues(),
                PreviewSession = scoped
            };
            var result = DocumentStructureQueries.CalculateScreenLayout(document,
                document.Screens.FirstOrDefault(s => s.Id == screenId), query, profile).Layout;
            layouts.Add(key, result);
            return result;
        }

        for (var index = 0; index < instances.Count; index++)
        {
            var instance = instances[index];
            if (instance.ParentId is Guid parentId && missing.Contains(parentId))
            {
                missing.Add(instance.Id);
                continue;
            }
            var configuration = instance.EffectiveConfiguration;
            var interactive = index >= modalIndex && configuration.Interactive;
            if (instance.Configuration is null)
            {
                surfaces.Add(new(instance.Id, instance.ScreenId, viewportBounds, interactive, configuration.Modal));
                continue;
            }
            var screen = document.Screens.FirstOrDefault(s => s.Id == instance.ScreenId);
            if (screen is null)
            {
                missing.Add(instance.Id);
                continue;
            }
            var parentSurface = surfaces.FirstOrDefault(s => s.InstanceId == instance.ParentId);
            if (parentSurface is null)
            {
                missing.Add(instance.Id);
                continue;
            }
            LayoutRect? anchor = null;
            if (configuration.PlacementMode == OverlayPlacementMode.Anchor)
            {
                if (instance.AnchorNodeId is not Guid anchorId ||
                    Layout(parentSurface.ScreenId, parentSurface.Bounds.Width, parentSurface.Bounds.Height, parentSurface.InstanceId ?? Guid.Empty) is not { } parentLayout ||
                    VisibleAnchor(parentLayout, anchorId) is not { } local)
                {
                    missing.Add(instance.Id);
                    continue;
                }
                anchor = local with { X = local.X + parentSurface.Bounds.X, Y = local.Y + parentSurface.Bounds.Y };
            }
            else if (configuration.PlacementMode == OverlayPlacementMode.Point)
                anchor = new(configuration.PointX!.Value, configuration.PointY!.Value, 0, 0);

            var authoredWidth = configuration.Width ?? screen.Dimensions.Width;
            var authoredHeight = configuration.Height ?? screen.Dimensions.Height;
            // Fill consumes the containing surface's available area. For a
            // top-level Overlay that is the base viewport; nested Overlays fill
            // their parent surface instead of escaping to the full viewport.
            var width = configuration.WidthMode == LayoutSizeMode.Fill ? parentSurface.Bounds.Width : authoredWidth;
            var height = configuration.HeightMode == LayoutSizeMode.Fill ? parentSurface.Bounds.Height : authoredHeight;
            if (configuration.WidthMode == LayoutSizeMode.Content || configuration.HeightMode == LayoutSizeMode.Content)
            {
                var content = Layout(screen.Id, width, height, instance.Id)?.Rows.Where(r => r.Box.ObjectId != screen.Id).ToArray() ?? [];
                if (configuration.WidthMode == LayoutSizeMode.Content)
                    width = content.Select(r => r.Box.Bounds.X + r.Box.Bounds.Width).DefaultIfEmpty(0).Max();
                if (configuration.HeightMode == LayoutSizeMode.Content)
                    height = content.Select(r => r.Box.Bounds.Y + r.Box.Bounds.Height).DefaultIfEmpty(0).Max();
            }
            if (configuration.MatchAnchorWidth && anchor is { } anchorBounds) width = anchorBounds.Width;
            width = Math.Clamp(width, configuration.MinWidth, configuration.MaxWidth ?? double.MaxValue);
            if (instance.ControlPopup is not null)
                height = ControlPopupLayoutCalculator.MeasureHeight(document, profile, session, instance,
                    Math.Min(width, viewport.Width), height, parentSurface.Bounds.Width);
            height = Math.Clamp(height, configuration.MinHeight, configuration.MaxHeight ?? double.MaxValue);
            var position = OverlayPlacementEngine.Calculate(viewport, new(width, height), configuration.PlacementMode,
                configuration.Placement, configuration.OverflowStrategy, anchor, configuration.OffsetX, configuration.OffsetY,
                constrainToAvailable: instance.ControlPopup is not null);
            surfaces.Add(new(instance.Id, instance.ScreenId, position.Bounds, interactive, configuration.Modal,
                position.RequestedPlacement, position.ActualPlacement, ResolveBackdrop(configuration))
            {
                ContentSource = instance.ControlPopup is null ? "Screen" : "ControlTemplatePart",
                OwnerNodeId = instance.ControlPopup?.OwnerNodeId,
                PopupRole = instance.ControlPopup?.PopupRole,
                DynamicRole = instance.ControlPopup?.DynamicRole,
                ContentRootNodeId = instance.ControlPopup?.ContentRootNodeId,
                DynamicParts = instance.ControlPopup?.DynamicParts ?? [],
                SecondaryDynamicRole = instance.ControlPopup?.SecondaryDynamicRole,
                SecondaryDynamicParts = instance.ControlPopup?.SecondaryDynamicParts ?? []
            });
        }
        string? ResolveBackdrop(OverlayConfiguration configuration)
        {
            if (configuration.BackdropTokenId is not Guid token) return configuration.BackdropColor;
            var resolved = DesignTokenValidator.Resolve(document.Tokens, token, selection.Theme);
            return resolved.Value is ColorValue c ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}{c.Alpha:X2}" : null;
        }
        // If a missing modal was removed, recompute the actual interaction boundary.
        var lastModal = surfaces.FindLastIndex(s => s.Modal);
        for (var index = 0; index < surfaces.Count; index++)
        {
            var surface = surfaces[index];
            var accepts = surface.InstanceId is null || instances.Single(o => o.Id == surface.InstanceId).EffectiveConfiguration.Interactive;
            surfaces[index] = surface with { Interactive = index >= lastModal && accepts };
        }
        return new(Array.AsReadOnly(surfaces.ToArray()), Array.AsReadOnly(missing.ToArray()));
    }

    private static LayoutRect? VisibleAnchor(CalculatedScreenLayout layout, Guid id)
    {
        var row = layout.Rows.FirstOrDefault(r => r.Box.ObjectId == id);
        if (row is null) return null;
        var byId = layout.Rows.ToDictionary(r => r.Box.ObjectId);
        for (var node = row.RenderNode; node is not null;)
        {
            if (node.Properties?.GetValueOrDefault("visible") is NodeBooleanValue { Value: false }) return null;
            node = node.ParentId is Guid parent && byId.TryGetValue(parent, out var parentRow) ? parentRow.RenderNode : null;
        }
        var bounds = row.Box.ViewportBounds ?? row.Box.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        if ((row.Box.ViewportClip ?? row.Box.Clip) is { } clip &&
            (bounds.X + bounds.Width <= clip.X || bounds.Y + bounds.Height <= clip.Y ||
             clip.X + clip.Width <= bounds.X || clip.Y + clip.Height <= bounds.Y)) return null;
        return bounds;
    }
}
