using System.Collections.Immutable;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

/// <summary>Plans one structural edit across the base screen and every variant.</summary>
public static class DocumentGroupEditing
{
    public sealed record Outcome(string Code, DocumentStructure? Document = null);

    public static Outcome Apply(DocumentStructure document, INodeProfile profile, string action,
        Guid groupId, IReadOnlyList<Guid>? nodeIds = null, string? name = null)
    {
        if (groupId == Guid.Empty) return new("INVALID_ID");
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var parents = document.Screens.Select(s => (s.Id, s.ChildIds))
            .Concat(document.Nodes.Select(n => (n.Id, n.ChildIds)))
            .SelectMany(p => p.ChildIds.Select(id => (Child: id, Parent: p.Id)))
            .ToDictionary(p => p.Child, p => p.Parent);
        if (action is "duplicate-group" or "duplicate-tab" or "duplicate-tab-control") return Duplicate(document, profile, groupId, nodeIds, nodes, parents, action);
        bool grouping = action == "group";
        if (grouping)
        {
            if (name is not null && !NodeMetadataValidator.IsValidName(name)) return new("INVALID_NODE_METADATA");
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
        if (screen.Variants.Any(v => v.WidthRange is not null && v.Overrides.Count > 0))
            return new("INVALID_LAYOUT_CONTEXT"); // Geometry-preserving grouping must not bake one sample width into a responsive range.
        var siblings = parentId == screen.Id ? screen.ChildIds : nodes[parentId].ChildIds;
        var ordered = siblings.Where(selected.Contains).ToArray();
        if (ordered.Length != selected.Count) return new("INVALID_LAYOUT_CONTEXT");
        var group = grouping ? new NodeStructure(groupId, "Group", ordered) { Name = name ?? "Group" } : nodes[groupId];

        if (action == "convert-group")
            return ConvertFrame(document, screen, group, nodes.GetValueOrDefault(parentId), profile);
        if (!grouping && group.Kind != "Group") return new("UNSUPPORTED_NODE_KIND");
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
                Value(nodes[parentId], "layout") is not NodeEnumValue { Value: "Horizontal" or "Vertical" or "Grid" };
            bool Absolute(NodeStructure n) => Value(n, "positionMode") is NodeEnumValue { Value: "Absolute" };
            bool Anchored(NodeStructure n) =>
                Value(n, "horizontalConstraint") is NodeEnumValue { Value: not "Start" } ||
                Value(n, "verticalConstraint") is NodeEnumValue { Value: not "Start" };
            double Padding(string property)
            {
                if (parentId == screenId || nodes[parentId].Kind == "Group") return 0;
                return Value(nodes[parentId], property) switch
                {
                    NodeNumberValue number => number.Value,
                    NodeTokenValue reference => DesignTokenValidator.Resolve(document.Tokens, reference.TokenId, TokenTheme.Light).Value switch
                    {
                        DimensionValue dimension => dimension.Value,
                        SpacingValue spacing => spacing.Value,
                        _ => 0
                    },
                    _ => 0
                };
            }
            Dictionary<Guid, LayoutBox>? CurrentBoxes()
            {
                var projected = variant is null ? document : document with
                {
                    Nodes = document.Nodes.Select(n => n with
                    {
                        Properties = n.Properties.SetItems(variant.Overrides.Where(o => o.NodeId == n.Id)
                            .Select(o => KeyValuePair.Create(o.Property, o.Value)))
                    }).ToArray()
                };
                var layout = DocumentScreenLayout.Calculate(projected, screenId, profile);
                return layout.IsSuccess ? layout.Boxes.ToDictionary(b => b.ObjectId) : null;
            }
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
                if (!free || children.Any(Anchored))
                {
                    var boxes = CurrentBoxes();
                    if (boxes is null) return new("INVALID_LAYOUT_CONTEXT");
                    var parent = boxes[parentId];
                    var originX = parent.Bounds.X + (parent.OriginX ?? 0) + Padding("paddingLeft");
                    var originY = parent.Bounds.Y + (parent.OriginY ?? 0) + Padding("paddingTop");
                    foreach (var child in children)
                    {
                        var box = boxes[child.Id];
                        positions[child.Id] = (box.Bounds.X + (box.OriginX ?? 0) - originX,
                            box.Bounds.Y + (box.OriginY ?? 0) - originY);
                        if (child.Kind != "Group")
                        {
                            // A new Group has no independent fixed extent from which to
                            // resolve stretch/Fill; freeze the current affected dimensions.
                            foreach (var (axis, constraint, size) in new[]
                            {
                                ("width", "horizontalConstraint", box.Bounds.Width),
                                ("height", "verticalConstraint", box.Bounds.Height)
                            })
                            {
                                if (Value(child, constraint) is NodeEnumValue { Value: "Stretch" } ||
                                    Value(child, axis + "Mode") is NodeEnumValue { Value: "Fill" or "Content" })
                                {
                                    Set(child.Id, axis + "Mode", new NodeEnumValue("Fixed"));
                                    N(child.Id, axis, size);
                                }
                            }
                        }
                    }
                }
                Set(groupId, "positionMode", new NodeEnumValue(!free && children.All(Absolute) ? "Absolute" : "Auto"));
                var x = positions.Values.Min(p => p.X); var y = positions.Values.Min(p => p.Y);
                N(groupId, "x", x); N(groupId, "y", y);
                foreach (var child in children)
                {
                    N(child.Id, "x", positions[child.Id].X - x);
                    N(child.Id, "y", positions[child.Id].Y - y);
                    if (Anchored(child))
                    {
                        Set(child.Id, "horizontalConstraint", new NodeEnumValue("Start"));
                        Set(child.Id, "verticalConstraint", new NodeEnumValue("Start"));
                    }
                }
            }
            else
            {
                var x = Number(group, "x"); var y = Number(group, "y");
                if (Anchored(group) && (free || Absolute(group)))
                {
                    var boxes = CurrentBoxes();
                    if (boxes is null) return new("INVALID_LAYOUT_CONTEXT");
                    var parent = boxes[parentId]; var box = boxes[group.Id];
                    x = box.Bounds.X + (box.OriginX ?? 0) - parent.Bounds.X - (parent.OriginX ?? 0) - Padding("paddingLeft");
                    y = box.Bounds.Y + (box.OriginY ?? 0) - parent.Bounds.Y - (parent.OriginY ?? 0) - Padding("paddingTop");
                }
                var rotation = Number(group, "rotation");
                var scale = Number(group, "transformScale", 1);
                var angle = rotation * Math.PI / 180;
                var c = Math.Cos(angle) * scale; var s = Math.Sin(angle) * scale;
                bool Centered(NodeStructure n) => Value(n, "rotationOrigin") is NodeEnumValue { Value: "Center" };
                Dictionary<Guid, LayoutBox>? rotationBoxes = null;
                if (rotation % 360 != 0 && (Centered(group) || children.Any(Centered)))
                {
                    rotationBoxes = CurrentBoxes();
                    if (rotationBoxes is null) return new("INVALID_LAYOUT_CONTEXT");
                    if (Centered(group))
                    {
                        var box = rotationBoxes[group.Id];
                        var px = box.Bounds.Width / 2 - (box.OriginX ?? 0);
                        var py = box.Bounds.Height / 2 - (box.OriginY ?? 0);
                        x += (scale - c) * px + s * py;
                        y += (scale - c) * py - s * px;
                    }
                }
                foreach (var child in children)
                {
                    var cx = Number(child, "x"); var cy = Number(child, "y");
                    var tx = x + c * cx - s * cy; var ty = y + s * cx + c * cy;
                    if (rotationBoxes is not null && Centered(child))
                    {
                        // The child keeps its pivot when the parent's angle is baked into it.
                        var box = rotationBoxes[child.Id];
                        var px = box.Bounds.Width / 2 - (box.OriginX ?? 0);
                        var py = box.Bounds.Height / 2 - (box.OriginY ?? 0);
                        var childScale = Number(child, "transformScale", 1);
                        tx += childScale * ((c - scale) * px - s * py);
                        ty += childScale * ((c - scale) * py + s * px);
                    }
                    N(child.Id, "x", tx);
                    N(child.Id, "y", ty);
                    if (!free)
                        Set(child.Id, "positionMode", new NodeEnumValue(Absolute(group) ? "Absolute" : "Auto"));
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

    private static Outcome Duplicate(DocumentStructure document, INodeProfile profile, Guid newId,
        IReadOnlyList<Guid>? sources, Dictionary<Guid, NodeStructure> nodes, Dictionary<Guid, Guid> parents, string action)
    {
        if (sources is not { Count: 1 } || !nodes.TryGetValue(sources[0], out var source) ||
            !parents.TryGetValue(source.Id, out var parentId) ||
            (action == "duplicate-group" ? source.Kind != "Group" : action == "duplicate-tab-control" ? source.Kind != "TabControl" :
                !nodes.TryGetValue(parentId, out var tabParent) || tabParent.TabControl?.Tabs.Any(t => t.ContentNodeId == source.Id) != true))
            return new("INVALID_REQUEST");
        if (nodes.ContainsKey(newId)) return new("DUPLICATE_ID");
        var screenId = parentId;
        while (parents.TryGetValue(screenId, out var ancestor)) screenId = ancestor;
        var screen = document.Screens.FirstOrDefault(s => s.Id == screenId);
        if (screen is null) return new("INVALID_LAYOUT_CONTEXT");

        var ids = new Dictionary<Guid, Guid> { [source.Id] = newId };
        var pending = new Stack<Guid>(source.ChildIds);
        while (pending.TryPop(out var id))
        {
            if (!ids.TryAdd(id, Guid.NewGuid())) return new("INVALID_LAYOUT_CONTEXT");
            foreach (var child in nodes[id].ChildIds) pending.Push(child);
        }
        Guid Local(Guid id) => ids.GetValueOrDefault(id, id);
        Guid[] Insert(IReadOnlyList<Guid> siblings) => siblings.SelectMany(id =>
            id == source.Id ? new[] { id, newId } : new[] { id }).ToArray();
        var copies = document.Nodes.Where(n => ids.ContainsKey(n.Id)).Select(n => n with
        {
            Id = Local(n.Id),
            SemanticKey = null,
            ChildIds = n.ChildIds.Select(Local).ToArray(),
            TabControl = TabControlDocument.Remap(n.TabControl, Local),
            Repeater = n.Repeater is null ? null : n.Repeater with
            {
                TemplateNodeId = Local(n.Repeater.TemplateNodeId),
                EmptyViewNodeId = Local(n.Repeater.EmptyViewNodeId),
                Bindings = n.Repeater.Bindings.Select(b => b with { NodeId = Local(b.NodeId) }).ToArray()
            }
        }).ToArray();
        var instances = document.ComponentInstances.Where(i => ids.ContainsKey(i.NodeId)).Select(i => i with
        {
            NodeId = Local(i.NodeId),
            SlotContent = i.SlotContent.ToDictionary(p => p.Key, p => (IReadOnlyList<Guid>)p.Value.Select(Local).ToArray())
        }).ToArray();
        var scenarios = document.Scenarios.Where(s => ids.ContainsKey(s.NodeId)).Select(s => s with
        {
            Id = Guid.NewGuid(),
            NodeId = Local(s.NodeId),
            Actions = s.Actions.Select(a => a is SetDemoValue value ? value with
            {
                NodeId = Local(value.NodeId),
                Value = ids.ContainsKey(value.NodeId)
                    ? TabControlSelection.RemapDemoValue(nodes[value.NodeId].TabControl, value.Value, Local)
                    : value.Value
            } : a).ToArray()
        }).ToArray();
        var next = document with
        {
            Nodes = [.. document.Nodes.Select(n => n.Id == parentId ? n with { ChildIds = Insert(n.ChildIds) } : n), .. copies],
            Screens = document.Screens.Select(s => s.Id != screenId ? s : s with
            {
                ChildIds = parentId == s.Id ? Insert(s.ChildIds) : s.ChildIds,
                Variants = s.Variants.Select(v => v with
                {
                    Overrides = [.. v.Overrides, .. v.Overrides.Where(o => ids.ContainsKey(o.NodeId)).Select(o => o with { NodeId = Local(o.NodeId) })]
                }).ToArray()
            }).ToArray(),
            ComponentInstances = [.. document.ComponentInstances, .. instances],
            Scenarios = [.. document.Scenarios, .. scenarios]
        };
        next = TabControlDocument.Reconcile(next);
        if (action == "duplicate-tab" && nodes[parentId].TabControl is { } originalTabs)
        {
            var originalTab = originalTabs.Tabs.Single(t => t.ContentNodeId == source.Id);
            var owner = next.Nodes.Single(n => n.Id == parentId).TabControl!;
            next = TabControlDocument.SetDefinition(next, parentId, owner with
            {
                Tabs = owner.Tabs.Select(t => t.ContentNodeId == newId ? originalTab with { ContentNodeId = newId, Title = originalTab.Title + " (copy)" } : t).ToArray()
            });
        }
        return Validate(next, profile);
    }

    private static Outcome Validate(DocumentStructure document, INodeProfile profile) =>
        DocumentStructureValidator.Validate(document, profile).FirstOrDefault() is { } error
            ? new(error.Code == "duplicate-id" ? "DUPLICATE_ID" : error.Code)
            : new("ACCEPTED", document);

    private static Outcome ConvertFrame(DocumentStructure document, ScreenStructure screen, NodeStructure frame,
        NodeStructure? parent, INodeProfile profile)
    {
        if (frame.Kind != "Frame") return new("UNSUPPORTED_NODE_KIND");

        bool Kept(string property) => profile.GetProperty("Group", property) is not null;
        bool Safe(string property, NodePropertyValue value) =>
            Kept(property) || ((property is "width" or "height") && value is NodeNumberValue) ||
            Equals(profile.GetProperty("Frame", property)?.DefaultValue, value);
        if (frame.ChildIds.Count == 0) return new("FRAME_CONVERSION_EMPTY");
        if (frame.Repeater is not null || frame.DataBindings.Count != 0 ||
            !frame.Properties.All(p => Safe(p.Key, p.Value)) ||
            screen.Variants.SelectMany(v => v.Overrides).Any(o => o.NodeId == frame.Id && !Safe(o.Property, o.Value)))
            return new("FRAME_CONVERSION_INCOMPATIBLE");

        var converted = frame with { Kind = "Group", Properties = frame.Properties
            .Where(p => Kept(p.Key)).ToImmutableSortedDictionary(StringComparer.Ordinal) };
        var replacement = screen with { Variants = screen.Variants.Select(v => v with
        {
            Overrides = v.Overrides.Where(o => o.NodeId != frame.Id || Kept(o.Property)).ToArray()
        }).ToArray() };
        var candidate = document with
        {
            Nodes = document.Nodes.Select(n => n.Id == frame.Id ? converted : n).ToArray(),
            Screens = document.Screens.Select(s => s.Id == screen.Id ? replacement : s).ToArray()
        };
        // Invalid retained references or a dropped context leave the original intact.
        if (Validate(candidate, profile).Document is null) return new("FRAME_CONVERSION_INCOMPATIBLE");

        static NodePropertyValue? Effective(NodeStructure node, ScreenVariant? variant, string property) =>
            variant?.Overrides.FirstOrDefault(o => o.NodeId == node.Id && o.Property == property)?.Value ??
            node.Properties.GetValueOrDefault(property);
        static DocumentStructure Project(DocumentStructure source, ScreenVariant? variant)
        {
            if (variant is null) return source;
            var overrides = variant.Overrides.ToLookup(o => o.NodeId);
            return source with { Nodes = source.Nodes.Select(n => n with
            {
                Properties = n.Properties.SetItems(overrides[n.Id].Select(o => KeyValuePair.Create(o.Property, o.Value)))
            }).ToArray() };
        }
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-7;
        static bool Same(LayoutRect a, LayoutRect b) =>
            Near(a.X, b.X) && Near(a.Y, b.Y) && Near(a.Width, b.Width) && Near(a.Height, b.Height);
        static bool SameClip(LayoutRect? a, LayoutRect? b) =>
            a is { } left ? b is { } right && Same(left, right) : b is null;

        ScreenVariant?[] baselineVariants = [null, .. screen.Variants];
        ScreenVariant?[] candidateVariants = [null, .. replacement.Variants];
        for (var i = 0; i < baselineVariants.Length; i++)
        {
            var variant = baselineVariants[i];
            // A Frame reserves a fixed slot; a Group follows its children. Refuse
            // conversion of in-flow items even if today's siblings happen to fit.
            if (parent is not null && Effective(parent, variant, "layout") is NodeEnumValue { Value: not "Free" } &&
                Effective(frame, variant, "positionMode") is not NodeEnumValue { Value: "Absolute" })
                return new("FRAME_CONVERSION_CHANGES_LAYOUT");
            var before = DocumentScreenLayout.Calculate(Project(document, variant), screen.Id, profile);
            var after = DocumentScreenLayout.Calculate(Project(candidate, candidateVariants[i]), screen.Id, profile);
            if (!before.IsSuccess || !after.IsSuccess || before.Boxes.Count != after.Boxes.Count)
                return new("FRAME_CONVERSION_CHANGES_LAYOUT");
            var boxes = after.Boxes.ToDictionary(b => b.ObjectId);
            foreach (var old in before.Boxes)
            {
                if (!boxes.TryGetValue(old.ObjectId, out var next))
                    return new("FRAME_CONVERSION_CHANGES_LAYOUT");
                if (old.ObjectId != frame.Id && (!Same(old.Bounds, next.Bounds) || !SameClip(old.Clip, next.Clip)))
                    return new("FRAME_CONVERSION_CHANGES_LAYOUT");
                if (old.ObjectId != frame.Id) continue;
                // The selected container's outline may tighten. Its transform
                // origin must not move any rendered children when it does.
                var oldX = old.Bounds.X + (old.OriginX ?? 0);
                var oldY = old.Bounds.Y + (old.OriginY ?? 0);
                var newX = next.Bounds.X + (next.OriginX ?? 0);
                var newY = next.Bounds.Y + (next.OriginY ?? 0);
                if (!Near(oldX, newX) || !Near(oldY, newY)) return new("FRAME_CONVERSION_CHANGES_LAYOUT");
                if (Effective(frame, variant, "rotationOrigin") is NodeEnumValue { Value: "Center" } &&
                    Effective(frame, variant, "rotation") is NodeNumberValue angle && angle.Value % 360 != 0 &&
                    (!Near(old.Bounds.X + old.Bounds.Width / 2, next.Bounds.X + next.Bounds.Width / 2) ||
                     !Near(old.Bounds.Y + old.Bounds.Height / 2, next.Bounds.Y + next.Bounds.Height / 2)))
                    return new("FRAME_CONVERSION_CHANGES_LAYOUT");
            }
        }
        return new("ACCEPTED", candidate);
    }
}
