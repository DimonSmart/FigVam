using System.Collections.Immutable;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;

namespace FigVam.Application.Documents;

/// <summary>Plans one structural edit across the base screen and every variant.</summary>
public static class DocumentGroupEditing
{
    public sealed record Outcome(string Code, DocumentStructure? Document = null);

    public static Outcome Apply(DocumentStructure document, INodeProfile profile, string action,
        Guid groupId, IReadOnlyList<Guid>? nodeIds = null)
    {
        if (groupId == Guid.Empty) return new("INVALID_ID");
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var parents = document.Screens.Select(s => (s.Id, s.ChildIds))
            .Concat(document.Nodes.Select(n => (n.Id, n.ChildIds)))
            .SelectMany(p => p.ChildIds.Select(id => (Child: id, Parent: p.Id)))
            .ToDictionary(p => p.Child, p => p.Parent);
        bool grouping = action == "group";
        if (grouping)
        {
            if (nodeIds is null || nodeIds.Count < 2 || nodeIds.Distinct().Count() != nodeIds.Count)
                return new("INVALID_REQUEST");
            if (nodes.ContainsKey(groupId) || parents.ContainsKey(groupId)) return new("DUPLICATE_ID");
            if (nodeIds.Any(id => !nodes.ContainsKey(id) || !parents.ContainsKey(id))) return new("NODE_NOT_FOUND");
        }
        else if (action is not ("ungroup" or "convert-group") || !nodes.ContainsKey(groupId))
            return new("NODE_NOT_FOUND");

        var selected = grouping ? nodeIds!.ToHashSet() : new HashSet<Guid> { groupId };
        if (!parents.TryGetValue(selected.First(), out var parentId) ||
            selected.Any(id => parents.GetValueOrDefault(id) != parentId))
            return new("INVALID_LAYOUT_CONTEXT");
        var screenId = parentId;
        while (parents.TryGetValue(screenId, out var ancestor)) screenId = ancestor;
        var screen = document.Screens.FirstOrDefault(s => s.Id == screenId);
        if (screen is null) return new("INVALID_LAYOUT_CONTEXT");
        var siblings = parentId == screen.Id ? screen.ChildIds : nodes[parentId].ChildIds;
        var ordered = siblings.Where(selected.Contains).ToArray();
        if (ordered.Length != selected.Count) return new("INVALID_LAYOUT_CONTEXT");
        var group = grouping ? new NodeStructure(groupId, "Group", ordered) { Name = "Group" } : nodes[groupId];

        if (!grouping && group.Kind != "Group")
        {
            if (!CanConvert(group, screen, profile)) return new("UNSUPPORTED_NODE_KIND");
            var converted = group with { Kind = "Group", Properties = group.Properties
                .Where(p => profile.GetProperty("Group", p.Key) is not null)
                .ToImmutableSortedDictionary(StringComparer.Ordinal) };
            document = document with
            {
                Nodes = document.Nodes.Select(n => n.Id == groupId ? converted : n).ToArray(),
                Screens = document.Screens.Select(s => s.Id != screenId ? s : s with
                {
                    Variants = s.Variants.Select(v => v with
                    {
                        Overrides = v.Overrides.Where(o => o.NodeId != groupId || profile.GetProperty("Group", o.Property) is not null).ToArray()
                    }).ToArray()
                }).ToArray()
            };
            group = converted;
            nodes[groupId] = group;
            screen = document.Screens.Single(s => s.Id == screenId);
        }
        if (action == "convert-group") return Validate(document, profile);
        if (!grouping && (group.Repeater is not null || group.DataBindings.Count != 0))
            return new("INVALID_LAYOUT_CONTEXT");

        var children = group.ChildIds.Select(id => nodes[id]).ToArray();
        var variants = new ScreenVariant?[] { null }.Concat(screen.Variants).ToArray();
        var geometry = new List<Dictionary<Guid, Dictionary<string, NodePropertyValue>>>();
        foreach (var variant in variants)
        {
            NodePropertyValue? Value(NodeStructure n, string property) =>
                variant?.Overrides.FirstOrDefault(o => o.NodeId == n.Id && o.Property == property)?.Value
                ?? n.Properties.GetValueOrDefault(property) ?? profile.GetProperty(n.Kind, property)?.DefaultValue;
            double Number(NodeStructure n, string property, double fallback = 0) =>
                Value(n, property) is NodeNumberValue number ? number.Value : fallback;
            bool free = parentId == screenId || nodes[parentId].Kind == "Group" ||
                Value(nodes[parentId], "layout") is not NodeEnumValue { Value: "Horizontal" or "Vertical" };
            var values = new Dictionary<Guid, Dictionary<string, NodePropertyValue>>();
            void Set(Guid id, string property, NodePropertyValue value)
            {
                if (!values.TryGetValue(id, out var fields)) values.Add(id, fields = new(StringComparer.Ordinal));
                fields[property] = value;
            }
            void N(Guid id, string property, double value) =>
                Set(id, property, new NodeNumberValue(Math.Abs(value) < 1e-10 ? 0 : value));

            if (grouping)
            {
                var positions = children.ToDictionary(n => n.Id, n => (X: Number(n, "x"), Y: Number(n, "y")));
                if (!free)
                {
                    // Preserve the existing stack arrangement inside the new free group.
                    var projected = variant is null ? document : document with
                    {
                        Nodes = document.Nodes.Select(n => n with
                        {
                            Properties = n.Properties.SetItems(variant.Overrides.Where(o => o.NodeId == n.Id)
                                .Select(o => KeyValuePair.Create(o.Property, o.Value)))
                        }).ToArray()
                    };
                    var layout = DocumentScreenLayout.Calculate(projected, screenId, profile);
                    if (layout.Diagnostics.Count != 0) return new("INVALID_LAYOUT_CONTEXT");
                    var boxes = layout.Boxes.ToDictionary(b => b.ObjectId);
                    var parent = boxes[parentId].Bounds;
                    foreach (var child in children)
                    {
                        var box = boxes[child.Id];
                        positions[child.Id] = (box.Bounds.X + (box.OriginX ?? 0) - parent.X,
                            box.Bounds.Y + (box.OriginY ?? 0) - parent.Y);
                    }
                }
                var x = positions.Values.Min(p => p.X); var y = positions.Values.Min(p => p.Y);
                N(groupId, "x", x); N(groupId, "y", y);
                foreach (var child in children)
                {
                    N(child.Id, "x", positions[child.Id].X - x);
                    N(child.Id, "y", positions[child.Id].Y - y);
                }
            }
            else
            {
                var x = Number(group, "x"); var y = Number(group, "y");
                var rotation = Number(group, "rotation");
                var scale = Number(group, "transformScale", 1);
                var angle = rotation * Math.PI / 180;
                var c = Math.Cos(angle) * scale; var s = Math.Sin(angle) * scale;
                foreach (var child in children)
                {
                    var cx = Number(child, "x"); var cy = Number(child, "y");
                    N(child.Id, "x", x + c * cx - s * cy);
                    N(child.Id, "y", y + s * cx + c * cy);
                    if (rotation != 0) N(child.Id, "rotation", rotation + Number(child, "rotation"));
                    if (scale != 1) N(child.Id, "transformScale", scale * Number(child, "transformScale", 1));
                    if (Value(group, "visible") is NodeBooleanValue { Value: false })
                        Set(child.Id, "visible", new NodeBooleanValue(false));
                    if (Value(group, "editorLocked") is NodeBooleanValue { Value: true })
                        Set(child.Id, "editorLocked", new NodeBooleanValue(true));
                }
            }
            geometry.Add(values);
        }

        // Later siblings paint on top. Replace the uppermost selected sibling,
        // dropping the remaining selected entries, without any intersection test.
        var top = ordered[^1];
        var newSiblings = siblings.SelectMany<Guid, Guid>(id => id == top
            ? grouping ? new[] { groupId } : group.ChildIds
            : selected.Contains(id) ? Array.Empty<Guid>() : new[] { id }).ToArray();
        var baseValues = geometry[0];
        NodeStructure Update(NodeStructure n) => baseValues.TryGetValue(n.Id, out var properties)
            ? n with { Properties = n.Properties.SetItems(properties) } : n;
        var newNodes = document.Nodes.Where(n => grouping || n.Id != groupId)
            .Select(n => Update(n.Id == parentId ? n with { ChildIds = newSiblings } : n));
        if (grouping) newNodes = newNodes.Append(Update(group));
        var finalNodes = newNodes.ToArray();
        var finalById = finalNodes.ToDictionary(n => n.Id);
        var newVariants = screen.Variants.Select((v, index) =>
        {
            var original = v.Overrides.Where(o => grouping || o.NodeId != groupId)
                .ToDictionary(o => (o.NodeId, o.Property), o => o.Value);
            var overrides = new Dictionary<(Guid NodeId, string Property), NodePropertyValue>(original);
            // Include transform keys written by the base operation even when a
            // variant inherits an identity transform: otherwise it inherits the
            // newly baked base rotation/scale/visibility instead.
            var variantValues = geometry[index + 1];
            foreach (var id in baseValues.Keys.Union(variantValues.Keys))
            {
                var before = nodes.GetValueOrDefault(id);
                var keys = (baseValues.GetValueOrDefault(id)?.Keys.AsEnumerable() ?? [])
                    .Union(variantValues.GetValueOrDefault(id)?.Keys.AsEnumerable() ?? []);
                foreach (var property in keys)
                {
                    var key = (id, property);
                    var value = variantValues.GetValueOrDefault(id)?.GetValueOrDefault(property)
                        ?? original.GetValueOrDefault(key)
                        ?? before?.Properties.GetValueOrDefault(property)
                        ?? profile.GetProperty(finalById[id].Kind, property)?.DefaultValue;
                    var inherited = finalById[id].Properties.GetValueOrDefault(property)
                        ?? profile.GetProperty(finalById[id].Kind, property)?.DefaultValue;
                    if (value is not null && (original.ContainsKey(key) || !Equals(value, inherited))) overrides[key] = value;
                }
            }
            return v with { Overrides = overrides.OrderBy(o => o.Key.NodeId).ThenBy(o => o.Key.Property, StringComparer.Ordinal)
                .Select(o => new ScreenPropertyOverride(o.Key.NodeId, o.Key.Property, o.Value)).ToArray() };
        }).ToArray();
        var changed = document with
        {
            Nodes = finalNodes,
            Screens = document.Screens.Select(s => s.Id != screenId ? s : s with
            {
                ChildIds = parentId == screenId ? newSiblings : s.ChildIds,
                Variants = newVariants
            }).ToArray()
        };
        return Validate(changed, profile);
    }

    private static Outcome Validate(DocumentStructure document, INodeProfile profile) =>
        DocumentStructureValidator.Validate(document, profile).FirstOrDefault() is { } error
            ? new(error.Code == "duplicate-id" ? "DUPLICATE_ID" : error.Code)
            : new("ACCEPTED", document);

    private static bool CanConvert(NodeStructure node, ScreenStructure screen, INodeProfile profile)
    {
        if (node.Kind != "Frame" || node.Properties.GetValueOrDefault("editorGroup") is not NodeBooleanValue { Value: true } ||
            node.Repeater is not null || node.DataBindings.Count != 0) return false;
        bool Safe(string property, NodePropertyValue value) =>
            profile.GetProperty("Group", property) is not null || ((property is "width" or "height") && value is NodeNumberValue) || property == "editorGroup" ||
            Equals(profile.GetProperty("Frame", property)?.DefaultValue, value);
        return node.Properties.All(p => Safe(p.Key, p.Value)) &&
            screen.Variants.SelectMany(v => v.Overrides).Where(o => o.NodeId == node.Id).All(o => Safe(o.Property, o.Value));
    }
}
