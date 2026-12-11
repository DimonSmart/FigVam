using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

// Bounds are the immutable layout coordinates. ViewportBounds and ViewportClip are
// the runtime projection of those coordinates; native rendering uses Bounds and
// the same clamped scroll state so scrolling is not applied twice.
internal static class PreviewScrollGeometry
{
    internal static IReadOnlyList<LayoutBox> Project(IReadOnlyList<LayoutBox> boxes, IReadOnlyList<NodeStructure> nodes,
        Guid root, INodeProfile profile, IReadOnlyDictionary<Guid, PreviewScrollOffset> offsets)
    {
        if (boxes.Count == 0) return boxes;
        var byId = boxes.ToDictionary(b => b.ObjectId);
        var source = nodes.ToDictionary(n => n.Id);
        var parents = nodes.SelectMany(n => n.ChildIds.Select(c => (Child: c, Parent: n.Id)))
            .Where(p => byId.ContainsKey(p.Child) && byId.ContainsKey(p.Parent)).ToDictionary(p => p.Child, p => p.Parent);
        var extents = new Dictionary<Guid, LayoutRect>();
        var states = new Dictionary<Guid, PreviewScrollState>();
        string? EnumValue(Guid id, string name) => source.TryGetValue(id, out var node)
            ? (node.Properties.GetValueOrDefault(name) as NodeEnumValue)?.Value ??
              (profile.GetProperty(node.Kind, name)?.DefaultValue as NodeEnumValue)?.Value : null;
        double Number(Guid id, string name) => source.TryGetValue(id, out var node)
            ? (node.Properties.GetValueOrDefault(name) as NodeNumberValue)?.Value ??
              (profile.GetProperty(node.Kind, name)?.DefaultValue as NodeNumberValue)?.Value ?? 0 : 0;
        bool Hidden(Guid id) => source.TryGetValue(id, out var node) &&
            node.Properties.GetValueOrDefault("visible") is NodeBooleanValue { Value: false };
        bool Horizontal(string? value) => value is "ScrollBoth" or "ScrollHorizontal";
        bool Vertical(string? value) => value is "ScrollBoth" or "ScrollVertical";
        bool Clips(string? value) => value is "Clip" or "ScrollBoth" or "ScrollHorizontal" or "ScrollVertical";
        static LayoutRect Union(LayoutRect a, LayoutRect b)
        {
            var x = Math.Min(a.X, b.X); var y = Math.Min(a.Y, b.Y);
            return new(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
        }
        static LayoutRect Intersect(LayoutRect a, LayoutRect b)
        {
            var x = Math.Max(a.X, b.X); var y = Math.Max(a.Y, b.Y);
            return new(x, y, Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - x),
                Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - y));
        }
        foreach (var box in boxes.Reverse())
        {
            var id = box.ObjectId; var bounds = box.Bounds;
            var overflow = EnumValue(id, "overflow");
            var content = extents.TryGetValue(id, out var extent)
                ? Union(bounds, extent with
                {
                    Width = extent.Width + (Horizontal(overflow) ? Number(id, "paddingRight") : 0),
                    Height = extent.Height + (Vertical(overflow) ? Number(id, "paddingBottom") : 0)
                }) : bounds;
            if (Horizontal(overflow) || Vertical(overflow))
            {
                var minX = Horizontal(overflow) ? Math.Min(0, content.X - bounds.X) : 0;
                var maxX = Horizontal(overflow) ? Math.Max(0, content.X + content.Width - bounds.X - bounds.Width) : 0;
                var minY = Vertical(overflow) ? Math.Min(0, content.Y - bounds.Y) : 0;
                var maxY = Vertical(overflow) ? Math.Max(0, content.Y + content.Height - bounds.Y - bounds.Height) : 0;
                var desired = offsets.GetValueOrDefault(id);
                states[id] = new(Math.Clamp(desired.X, minX, maxX), Math.Clamp(desired.Y, minY, maxY), minX, maxX, minY, maxY);
            }
            if (!Hidden(id) && parents.TryGetValue(id, out var parent))
            {
                var occupied = Clips(overflow) ? bounds : content;
                extents[parent] = extents.TryGetValue(parent, out var existing) ? Union(existing, occupied) : occupied;
            }
        }
        var result = new List<LayoutBox>(boxes.Count);
        var projected = new Dictionary<Guid, LayoutBox>();
        var ancestors = new Dictionary<Guid, (Guid? Horizontal, Guid? Vertical)>();
        foreach (var box in boxes)
        {
            var id = box.ObjectId; var bounds = box.Bounds;
            var parentId = parents.GetValueOrDefault(id, root);
            var parent = projected.GetValueOrDefault(parentId);
            var parentScroll = parent?.ScrollState;
            var parentBounds = parent?.ViewportBounds ?? parent?.Bounds ?? default;
            var inherited = ancestors.GetValueOrDefault(parentId);
            var horizontal = Horizontal(EnumValue(parentId, "overflow")) ? parentId : inherited.Horizontal;
            var vertical = Vertical(EnumValue(parentId, "overflow")) ? parentId : inherited.Vertical;
            ancestors[id] = (horizontal, vertical);
            var dx = parent is null ? 0 : parentBounds.X - parent.Bounds.X - (parentScroll?.X ?? 0);
            var dy = parent is null ? 0 : parentBounds.Y - parent.Bounds.Y - (parentScroll?.Y ?? 0);
            var visual = bounds with { X = bounds.X + dx, Y = bounds.Y + dy };
            var stickyX = 0d; var stickyY = 0d;
            if (parent is not null && EnumValue(id, "positionMode") != "Absolute")
            {
                var contentLeft = parentBounds.X + (parentScroll?.MinimumX ?? 0) - (parentScroll?.X ?? 0);
                var contentTop = parentBounds.Y + (parentScroll?.MinimumY ?? 0) - (parentScroll?.Y ?? 0);
                var contentRight = parentBounds.X + parentBounds.Width + (parentScroll?.MaximumX ?? 0) - (parentScroll?.X ?? 0);
                var contentBottom = parentBounds.Y + parentBounds.Height + (parentScroll?.MaximumY ?? 0) - (parentScroll?.Y ?? 0);
                if (horizontal is Guid hx && projected.GetValueOrDefault(hx)?.ViewportBounds is { } h)
                {
                    var offset = Number(id, "stickyOffsetX");
                    var desired = EnumValue(id, "stickyHorizontal") switch {
                        "Left" => Math.Max(0, h.X + offset - visual.X),
                        "Right" => Math.Min(0, h.X + h.Width - offset - visual.X - visual.Width), _ => 0 };
                    stickyX = desired > 0 ? Math.Min(desired, Math.Max(0, contentRight - visual.X - visual.Width)) :
                        Math.Max(desired, Math.Min(0, contentLeft - visual.X));
                }
                if (vertical is Guid vy && projected.GetValueOrDefault(vy)?.ViewportBounds is { } v)
                {
                    var offset = Number(id, "stickyOffsetY");
                    var desired = EnumValue(id, "stickyVertical") switch {
                        "Top" => Math.Max(0, v.Y + offset - visual.Y),
                        "Bottom" => Math.Min(0, v.Y + v.Height - offset - visual.Y - visual.Height), _ => 0 };
                    stickyY = desired > 0 ? Math.Min(desired, Math.Max(0, contentBottom - visual.Y - visual.Height)) :
                        Math.Max(desired, Math.Min(0, contentTop - visual.Y));
                }
            }
            visual = visual with { X = visual.X + stickyX, Y = visual.Y + stickyY };
            var clip = parent?.ViewportClip;
            if (Clips(EnumValue(id, "overflow"))) clip = clip is { } inheritedClip ? Intersect(inheritedClip, visual) : visual;
            var next = box with { ViewportBounds = visual, ViewportClip = clip, ScrollState = states.GetValueOrDefault(id),
                StickyOffsetX = stickyX == 0 ? null : stickyX, StickyOffsetY = stickyY == 0 ? null : stickyY };
            projected[id] = next; result.Add(next);
        }
        return result;
    }
}
