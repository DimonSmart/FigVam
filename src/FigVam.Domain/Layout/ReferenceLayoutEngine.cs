namespace FigVam.Domain.Layout;

public static class ReferenceLayoutEngine
{
    public static LayoutResult Calculate(LayoutInput input, MeasureLayoutText? measureText = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new Calculation(input, measureText).Run();
    }

    private sealed class Calculation(LayoutInput input, MeasureLayoutText? measureText)
    {
        private readonly Dictionary<Guid, LayoutNode> nodes = [];
        private readonly Dictionary<Guid, Guid> parents = [];
        private readonly Dictionary<(Guid, bool), double> sizes = [];
        private readonly Dictionary<(Guid, bool), Dictionary<Guid, double>> fillAllocations = [];
        private readonly Dictionary<Guid, List<List<LayoutNode>>> wrappedLines = [];
        private readonly Dictionary<Guid, Dictionary<Guid, double>> wrappedFill = [];
        private readonly Dictionary<Guid, List<LayoutNode>> lineByChild = [];
        private readonly Dictionary<List<LayoutNode>, double> crossSizes = [];
        private readonly Dictionary<(Guid, bool, double), double> constrainedMainSizes = [];
        private readonly HashSet<Guid> formingLines = [];
        private readonly HashSet<(Guid, bool)> active = [];
        private readonly List<LayoutDiagnostic> errors = [];
        private readonly List<LayoutBox> boxes = [];
        private readonly Dictionary<Guid, LayoutRect> groupExtents = [];
        private readonly Dictionary<Guid, GridPlan> grids = [];
        private readonly Dictionary<(Guid, bool), double[]> gridBases = [];
        private readonly Dictionary<(Guid, bool), double[]> gridLengths = [];
        private readonly Dictionary<(Guid, bool), double[]> gridFillResize = [];
        private readonly Dictionary<Guid, (double First, double Second, double Thickness, double MinRatio, double MaxRatio)> splits = [];
        private sealed record GridPlan(IReadOnlyList<LayoutDimension> Columns, IReadOnlyList<LayoutDimension> Rows,
            Dictionary<Guid, (int Row, int Column)> Cells);
        private sealed class InvalidLayout : Exception;

        private void Fail(string code, Guid id, string property, string message)
        {
            errors.Add(new(code, id, property, message));
            throw new InvalidLayout();
        }

        public LayoutResult Run()
        {
            try
            {
                Validate();
                foreach (var node in input.Nodes) { Size(node.Id, true); Size(node.Id, false); }
                Place(input.RootId, 0, 0, null);
            }
            catch (InvalidLayout) { boxes.Clear(); }
            return new(boxes.ToArray(), errors.ToArray());
        }

        private void Number(double value, Guid id, string property, bool nonnegative = true)
        {
            if (!double.IsFinite(value) || (nonnegative && value < 0))
                Fail("invalid-number", id, property, "Expected a finite" + (nonnegative ? " nonnegative" : "") + " number.");
        }

        private void Validate()
        {
            Number(input.AvailableSize.Width, input.RootId, "AvailableSize.Width");
            Number(input.AvailableSize.Height, input.RootId, "AvailableSize.Height");
            foreach (var node in input.Nodes)
            {
                if (node.Id == Guid.Empty || !nodes.TryAdd(node.Id, node))
                    Fail("invalid-id", node.Id, "Id", "Node IDs must be nonempty and unique.");
                foreach (var horizontal in new[] { true, false })
                {
                    var d = Dimension(node, horizontal); var property = Axis(horizontal);
                    if (!Enum.IsDefined(d.Mode)) Fail("invalid-mode", node.Id, property, "Unknown size mode.");
                    Number(d.Value, node.Id, property + ".Value"); Number(d.Min, node.Id, property + ".Min");
                    if (d.Max is double max)
                    {
                        Number(max, node.Id, property + ".Max");
                        if (max < d.Min) Fail("impossible-constraint", node.Id, property, "Maximum is less than minimum.");
                    }
                    if (d.Mode == LayoutSizeMode.Fill && d.Value <= 0)
                        Fail("invalid-weight", node.Id, property + ".Value", "Fill weight must be positive.");
                    // Fixed limits are checked after parent relationships are known.
                }
                Number(node.X, node.Id, "X", false); Number(node.Y, node.Id, "Y", false);
                Number(node.RightOffset, node.Id, "rightOffset", false);
                Number(node.BottomOffset, node.Id, "bottomOffset", false);
                if (!Enum.IsDefined(node.HorizontalAnchor) || !Enum.IsDefined(node.VerticalAnchor))
                    Fail("invalid-enum", node.Id, "constraints", "Unknown parent constraint.");
                Number(node.Rotation, node.Id, "Rotation", false);
                Number(node.TransformScale, node.Id, "TransformScale");
                if (node.TransformScale <= 0) Fail("invalid-number", node.Id, "TransformScale", "Scale must be positive.");
                Number(node.Gap, node.Id, "Gap");
                Number(node.LineGap, node.Id, "LineGap");
                if (node.Flow == LayoutFlow.Split)
                {
                    if (!Enum.IsDefined(node.SplitOrientation) || !double.IsFinite(node.SplitRatio) || node.SplitRatio is < 0 or > 1)
                        Fail("invalid-split", node.Id, "splitRatio", "Split requires a valid orientation and ratio from zero to one.");
                    Number(node.SplitterThickness, node.Id, "splitterThickness");
                    if (node.ChildIds.Count > 2)
                        Fail("invalid-split-panels", node.Id, "childIds", "Split accepts at most two panels.");
                }
                Number(node.GridColumnGap, node.Id, "GridColumnGap");
                Number(node.GridRowGap, node.Id, "GridRowGap");
                if (node.GridRow < 0 || node.GridRow > GridTrackDefinitions.MaxTracks ||
                    node.GridColumn < 0 || node.GridColumn > GridTrackDefinitions.MaxTracks)
                    Fail("invalid-grid-cell", node.Id, "GridCell", "Grid coordinates must be between 0 and 128.");
                if (node.GridRowSpan is < 1 or > GridTrackDefinitions.MaxTracks ||
                    node.GridColumnSpan is < 1 or > GridTrackDefinitions.MaxTracks)
                    Fail("invalid-grid-span", node.Id, "GridSpan", "Grid spans must be between 1 and 128.");
                if (node.Flow == LayoutFlow.Grid && (!GridTrackDefinitions.IsValid(node.GridColumns) ||
                    !GridTrackDefinitions.IsValid(node.GridRows)))
                    Fail("invalid-grid-tracks", node.Id, "Grid", GridTrackDefinitions.FormatError);
                if (node.GridHorizontalAlignment is not (LayoutAlignment.Start or LayoutAlignment.Center or LayoutAlignment.End) ||
                    node.GridVerticalAlignment is not (LayoutAlignment.Start or LayoutAlignment.Center or LayoutAlignment.End))
                    Fail("invalid-grid-alignment", node.Id, "Grid", "Cell alignment supports Start, Center and End.");
                Number(node.IntrinsicSize.Width, node.Id, "IntrinsicSize.Width");
                Number(node.IntrinsicSize.Height, node.Id, "IntrinsicSize.Height");
                Number(node.Padding.Left, node.Id, "Padding.Left"); Number(node.Padding.Top, node.Id, "Padding.Top");
                Number(node.Padding.Right, node.Id, "Padding.Right"); Number(node.Padding.Bottom, node.Id, "Padding.Bottom");
                if (!Enum.IsDefined(node.Flow) || !Enum.IsDefined(node.MainAlignment) || !Enum.IsDefined(node.CrossAlignment) || !Enum.IsDefined(node.Overflow))
                    Fail("invalid-enum", node.Id, "Layout", "Unknown layout option.");
                if (node.CrossAlignment is not (LayoutAlignment.Start or LayoutAlignment.Center or LayoutAlignment.End))
                    Fail("invalid-enum", node.Id, "CrossAlignment", "Cross alignment supports only Start, Center and End.");
                if (node.Text is not null && (node.ChildIds.Count != 0 || measureText is null))
                    Fail("invalid-text", node.Id, "Text", "Text requires a measurer and cannot contain children.");
            }
            if (!nodes.ContainsKey(input.RootId)) Fail("missing-root", input.RootId, "RootId", "Root node does not exist.");
            foreach (var node in input.Nodes)
                foreach (var child in node.ChildIds)
                {
                    if (!nodes.ContainsKey(child)) Fail("missing-child", node.Id, "ChildIds", $"Child {child} does not exist.");
                    if (!parents.TryAdd(child, node.Id)) Fail("multiple-parents", child, "ChildIds", "Each child must occur exactly once.");
                }
            foreach (var node in input.Nodes)
                if (SplitParent(node) is not null && (node.OutOfFlow || node.IsGroup))
                    Fail("invalid-split-panels", node.Id, "positionMode", "Split panels must participate in layout.");
            foreach (var node in input.Nodes)
                foreach (var horizontal in new[] { true, false })
                {
                    var d = Dimension(node, horizontal);
                    var anchor = Anchor(node, horizontal);
                    if (Positioned(node) && anchor != LayoutAnchor.Start)
                    {
                        var parent = nodes[parents[node.Id]];
                        if (parent.IsGroup || parent.Flow == LayoutFlow.Free && EffectiveMode(parent, horizontal) == LayoutSizeMode.Content)
                            Fail("cyclic-constraint", node.Id, Axis(horizontal), "Parent extent depends on its freely positioned child.");
                        if (node.IsGroup && anchor == LayoutAnchor.Stretch)
                            Fail("impossible-constraint", node.Id, Axis(horizontal), "Group has computed bounds and cannot stretch.");
                    }
                    if (SplitParent(node) is null && d.Mode == LayoutSizeMode.Fixed && !(Positioned(node) && anchor == LayoutAnchor.Stretch) &&
                        (d.Value < d.Min || d.Value > (d.Max ?? double.MaxValue)))
                        Fail("impossible-constraint", node.Id, Axis(horizontal), "Fixed size violates its limits.");
                }
            var visited = new HashSet<Guid>(); var visiting = new HashSet<Guid>();
            void Visit(Guid id)
            {
                if (!visiting.Add(id)) Fail("cycle", id, "ChildIds", "Tree contains a cycle.");
                if (visited.Add(id)) foreach (var child in nodes[id].ChildIds) Visit(child);
                visiting.Remove(id);
            }
            foreach (var node in input.Nodes) Visit(node.Id);
            if (parents.ContainsKey(input.RootId)) Fail("invalid-root", input.RootId, "RootId", "Root cannot have a parent.");
            foreach (var node in input.Nodes)
                if (node.Id != input.RootId && !parents.ContainsKey(node.Id)) Fail("disconnected-node", node.Id, "ChildIds", "Node is outside the root tree.");
        }

        private LayoutNode? SplitParent(LayoutNode node) =>
            parents.TryGetValue(node.Id, out var id) && nodes[id].Flow == LayoutFlow.Split ? nodes[id] : null;
        private static bool SplitHorizontal(LayoutNode node) => node.SplitOrientation == SplitOrientation.Horizontal;

        private (double First, double Second, double Thickness, double MinRatio, double MaxRatio) SplitSizes(LayoutNode parent)
        {
            if (splits.TryGetValue(parent.Id, out var cached)) return cached;
            var horizontal = SplitHorizontal(parent);
            var extent = Inner(parent.Id, horizontal);
            var first = Dimension(nodes[parent.ChildIds[0]], horizontal);
            if (parent.ChildIds.Count == 1)
            {
                if (extent < first.Min || extent > (first.Max ?? double.MaxValue))
                    Fail("impossible-constraint", parent.Id, "splitRatio", "Single panel cannot fill the split extent within its limits.");
                return splits[parent.Id] = (extent, 0, 0, 0, 1);
            }
            var second = Dimension(nodes[parent.ChildIds[1]], horizontal);
            var thickness = Math.Min(extent, parent.SplitterThickness);
            var budget = extent - thickness;
            var lower = Math.Max(first.Min, budget - (second.Max ?? double.MaxValue));
            var upper = Math.Min(first.Max ?? double.MaxValue, budget - second.Min);
            if (lower > upper)
                Fail("impossible-constraint", parent.Id, "splitRatio", "Panel size limits cannot fit the available split extent.");
            var share = Math.Clamp(budget * parent.SplitRatio, lower, upper);
            return splits[parent.Id] = (share, budget - share, thickness,
                budget > 0 ? lower / budget : 0, budget > 0 ? upper / budget : 1);
        }

        private double SplitPanelSize(LayoutNode parent, LayoutNode child, bool horizontal)
        {
            if (horizontal == SplitHorizontal(parent))
            {
                var split = SplitSizes(parent);
                return parent.ChildIds[0] == child.Id ? split.First : split.Second;
            }
            var available = Inner(parent.Id, horizontal);
            var d = Dimension(child, horizontal);
            if (available < d.Min || available > (d.Max ?? double.MaxValue))
                Fail("impossible-constraint", child.Id, Axis(horizontal), "Split panel cannot fill the cross axis within its limits.");
            return available;
        }

        private bool Positioned(LayoutNode node) => parents.TryGetValue(node.Id, out var parent) &&
            (node.OutOfFlow || nodes[parent].Flow == LayoutFlow.Free);
        private LayoutSizeMode EffectiveMode(LayoutNode node, bool horizontal) =>
            SplitParent(node) is not null || Positioned(node) && Anchor(node, horizontal) == LayoutAnchor.Stretch
                ? LayoutSizeMode.Fixed : Dimension(node, horizontal).Mode;
        private static LayoutAnchor Anchor(LayoutNode node, bool horizontal) => horizontal ? node.HorizontalAnchor : node.VerticalAnchor;
        private static double StartOffset(LayoutNode node, bool horizontal) => horizontal ? node.X : node.Y;
        private static double EndOffset(LayoutNode node, bool horizontal) => horizontal ? node.RightOffset : node.BottomOffset;

        private double Position(LayoutNode child, bool horizontal)
        {
            var start = StartOffset(child, horizontal);
            var anchor = Anchor(child, horizontal);
            if (anchor is LayoutAnchor.Start or LayoutAnchor.Stretch) return start;
            var size = Size(child.Id, horizontal);
            var available = Available(child.Id, horizontal);
            var origin = child.IsGroup ? horizontal ? GroupExtent(child).X : GroupExtent(child).Y : 0;
            return (anchor == LayoutAnchor.End ? available - size - start : (available - size) / 2 + start) - origin;
        }

        private static string Axis(bool horizontal) => horizontal ? "Width" : "Height";
        private static LayoutDimension Dimension(LayoutNode n, bool horizontal) => horizontal ? n.Width : n.Height;
        private static double Padding(LayoutNode n, bool horizontal) => horizontal ? n.Padding.Left + n.Padding.Right : n.Padding.Top + n.Padding.Bottom;
        private static bool Main(LayoutNode n, bool horizontal) => horizontal ? n.Flow == LayoutFlow.Horizontal : n.Flow == LayoutFlow.Vertical;
        private static bool Wraps(LayoutNode n) => n.Wrap && (n.Flow is LayoutFlow.Horizontal or LayoutFlow.Vertical);
        private static double Clamp(double value, LayoutDimension d) => Math.Clamp(value, d.Min, d.Max ?? double.MaxValue);
        private double Inner(Guid id, bool horizontal) => Math.Max(0, Size(id, horizontal) - Padding(nodes[id], horizontal));
        private double Available(Guid id, bool horizontal) => parents.TryGetValue(id, out var parent)
            ? Inner(parent, horizontal) : horizontal ? input.AvailableSize.Width : input.AvailableSize.Height;

        private LayoutSize Measure(LayoutNode node, double? width)
        {
            LayoutSize result;
            try { result = measureText!(node, width); }
            catch (Exception exception) { Fail("text-measurement", node.Id, "Text", exception.Message); throw; }
            Number(result.Width, node.Id, "Text.Width"); Number(result.Height, node.Id, "Text.Height");
            return result;
        }

        private double Size(Guid id, bool horizontal)
        {
            var key = (id, horizontal);
            if (sizes.TryGetValue(key, out var cached)) return cached;
            if (!active.Add(key)) Fail("cyclic-constraint", id, Axis(horizontal), "Size depends on itself through Content/Fill constraints.");
            var node = nodes[id]; var d = Dimension(node, horizontal); double value;
            if (SplitParent(node) is { } splitParent)
                value = SplitPanelSize(splitParent, node, horizontal);
            else if (node.IsGroup)
            {
                var extent = GroupExtent(node);
                value = horizontal ? extent.Width : extent.Height;
            }
            else if (Positioned(node) && Anchor(node, horizontal) == LayoutAnchor.Stretch)
            {
                value = Available(id, horizontal) - StartOffset(node, horizontal) - EndOffset(node, horizontal);
                if (!double.IsFinite(value) || value < d.Min || value > (d.Max ?? double.MaxValue))
                    Fail("impossible-constraint", id, Axis(horizontal), "Parent offsets cannot satisfy size limits.");
            }
            else if (d.Mode == LayoutSizeMode.Fixed) value = d.Value;
            else if (d.Mode == LayoutSizeMode.Fill)
            {
                if (parents.TryGetValue(id, out var parent) && !node.OutOfFlow && nodes[parent].Flow == LayoutFlow.Grid)
                {
                    var container = nodes[parent];
                    var cell = PlanGrid(container).Cells[id];
                    value = Clamp(GridArea(container, node, horizontal, cell), d);
                }
                else if (parents.TryGetValue(id, out parent) && !node.OutOfFlow && Wraps(nodes[parent]))
                {
                    var container = nodes[parent];
                    value = Main(container, horizontal)
                        ? AllocateWrappedFill(container, horizontal)[id]
                        : Clamp(ResolvedLineCrossSize(WrappedLineFor(container, id), horizontal), d);
                }
                else if (parents.TryGetValue(id, out parent) && Main(nodes[parent], horizontal) && !node.OutOfFlow)
                    value = AllocateFill(nodes[parent], horizontal)[id];
                else value = Clamp(Available(id, horizontal), d);
            }
            else
            {
                if (node.Text is not null)
                {
                    double? width = horizontal
                        ? parents.TryGetValue(id, out var parent) &&
                            (EffectiveMode(nodes[parent], true) == LayoutSizeMode.Content || nodes[parent].Flow == LayoutFlow.Grid && !node.OutOfFlow)
                            ? null : Math.Max(0, Available(id, true) - Padding(node, true))
                        : Math.Max(0, Size(id, true) - Padding(node, true));
                    var measured = Measure(node, width);
                    value = (horizontal ? measured.Width : measured.Height) + Padding(node, horizontal);
                }
                else if (node.Flow == LayoutFlow.Split)
                {
                    var minimums = node.ChildIds.Select(child => Dimension(nodes[child], horizontal).Min).ToArray();
                    value = horizontal == SplitHorizontal(node)
                        ? minimums.Sum() + (minimums.Length == 2 ? node.SplitterThickness : 0)
                        : minimums.DefaultIfEmpty(0).Max();
                    value += Padding(node, horizontal);
                }
                else if (node.Flow == LayoutFlow.Grid)
                {
                    var plan = PlanGrid(node);
                    var tracks = horizontal ? plan.Columns : plan.Rows;
                    value = GridBases(node, horizontal).Sum() + Math.Max(0, tracks.Count - 1) * GridGap(node, horizontal);
                    value = Math.Max(0, value) + Padding(node, horizontal);
                }
                else if (node.ChildIds.Count == 0)
                {
                    value = (horizontal ? node.IntrinsicSize.Width : node.IntrinsicSize.Height) + Padding(node, horizontal);
                }
                else
                {
                    var children = node.ChildIds.Select(child => nodes[child]).ToArray();
                    var flow = children.Where(child => !child.OutOfFlow).ToArray();
                    if (Wraps(node))
                        value = Main(node, horizontal)
                            ? LineMainSize(flow, horizontal, node.Gap)
                            : WrapLines(node).Sum(line => ResolvedLineCrossSize(line, horizontal))
                                + Math.Max(0, WrapLines(node).Count - 1) * node.LineGap;
                    else
                        value = Main(node, horizontal)
                            ? flow.Sum(child => OccupiedSize(child, horizontal)) + Math.Max(0, flow.Length - 1) * node.Gap
                            : flow.Select(child => OccupiedSize(child, horizontal) + (node.Flow == LayoutFlow.Free ? horizontal ? child.X : child.Y : 0)).DefaultIfEmpty(0).Max();
                    if (node.Flow == LayoutFlow.Free)
                        foreach (var child in children.Where(child => child.OutOfFlow))
                            value = Math.Max(value, OccupiedSize(child, horizontal) + StartOffset(child, horizontal));
                    value = Math.Max(0, value) + Padding(node, horizontal);
                }
                value = Clamp(value, d);
            }
            Number(value, id, Axis(horizontal));
            active.Remove(key); sizes[key] = value; return value;
        }

        // A group's intrinsic rectangle is the union of its children's transformed
        // rectangles in its own coordinate system. Its logical origin never drifts.
        private LayoutRect GroupExtent(LayoutNode node)
        {
            if (groupExtents.TryGetValue(node.Id, out var cached)) return cached;
            LayoutRect? extent = null;
            foreach (var childId in node.ChildIds)
            {
                var child = nodes[childId];
                var r = TransformedExtent(child);
                r = r with { X = r.X + child.X, Y = r.Y + child.Y };
                if (extent is not { } old) extent = r;
                else
                {
                    var x = Math.Min(old.X, r.X); var y = Math.Min(old.Y, r.Y);
                    extent = new(x, y, Math.Max(old.X + old.Width, r.X + r.Width) - x,
                        Math.Max(old.Y + old.Height, r.Y + r.Height) - y);
                }
            }
            return groupExtents[node.Id] = extent ?? new(0, 0, 0, 0);
        }

        private LayoutRect TransformedExtent(LayoutNode node)
        {
            var r = node.IsGroup ? GroupExtent(node) : new LayoutRect(0, 0, Size(node.Id, true), Size(node.Id, false));
            var angle = node.Rotation * Math.PI / 180;
            var c = Math.Cos(angle) * node.TransformScale;
            var s = Math.Sin(angle) * node.TransformScale;
            // Rotate around the chosen pivot, then scale about the structural origin.
            // A group's structural origin is independent of its measured bounds.
            var pivotX = node.RotateAroundCenter ? r.X + r.Width / 2 : 0;
            var pivotY = node.RotateAroundCenter ? r.Y + r.Height / 2 : 0;
            var points = new[] { (r.X, r.Y), (r.X + r.Width, r.Y), (r.X, r.Y + r.Height), (r.X + r.Width, r.Y + r.Height) }
                .Select(p => (X: (p.Item1 - pivotX) * c - (p.Item2 - pivotY) * s + pivotX * node.TransformScale,
                    Y: (p.Item1 - pivotX) * s + (p.Item2 - pivotY) * c + pivotY * node.TransformScale)).ToArray();
            var x = points.Min(p => p.X); var y = points.Min(p => p.Y);
            return new(x, y, points.Max(p => p.X) - x, points.Max(p => p.Y) - y);
        }

        private double OccupiedSize(LayoutNode node, bool horizontal)
        {
            if (!node.IsGroup && node.TransformScale == 1) return Size(node.Id, horizontal);
            var r = TransformedExtent(node);
            return horizontal ? r.Width : r.Height;
        }

        private double WrapBasis(LayoutNode node, bool horizontal) =>
            !node.IsGroup && Dimension(node, horizontal).Mode == LayoutSizeMode.Fill
                ? Dimension(node, horizontal).Min : OccupiedSize(node, horizontal);

        // A vertical row's text height (and a nested container's Content main size)
        // may depend on its eventual cross-axis Fill size. Measure these children
        // against the candidate line, not against the parent's full viewport.
        private static bool DependsOnLineCross(LayoutNode child, bool horizontal) =>
            !child.IsGroup && child.TransformScale == 1
            && Dimension(child, horizontal).Mode == LayoutSizeMode.Content
            && Dimension(child, !horizontal).Mode == LayoutSizeMode.Fill
            && (child.ChildIds.Count > 0 || !horizontal && child.Text is not null);

        private double ConstrainedMainSize(LayoutNode child, bool horizontal, double cross)
        {
            var crossDimension = Dimension(child, !horizontal);
            var fixedCross = Clamp(cross, crossDimension);
            var key = (child.Id, horizontal, fixedCross);
            if (constrainedMainSizes.TryGetValue(key, out var cached)) return cached;
            double size;
            if (child.Text is not null)
            {
                var measured = Measure(child, Math.Max(0, fixedCross - Padding(child, true)));
                size = Clamp(measured.Height + Padding(child, false), child.Height);
            }
            else
            {
                // Use the same engine for a nested subtree with its candidate cross
                // size fixed. Its temporary measurements must not pollute final sizes.
                var fixedDimension = LayoutDimension.Fixed(fixedCross);
                var root = horizontal ? child with { Height = fixedDimension } : child with { Width = fixedDimension };
                var subtree = new List<LayoutNode> { root };
                for (var index = 0; index < subtree.Count; index++)
                    foreach (var id in subtree[index].ChildIds)
                        subtree.Add(nodes[id]);
                var calculation = new Calculation(new(child.Id, subtree, input.AvailableSize), measureText);
                try
                {
                    calculation.Validate();
                    size = calculation.Size(child.Id, horizontal);
                }
                catch (InvalidLayout)
                {
                    errors.AddRange(calculation.errors);
                    throw;
                }
            }
            return constrainedMainSizes[key] = size;
        }

        private double LineMainSize(IReadOnlyList<LayoutNode> line, bool horizontal, double gap)
        {
            var cross = line.Any(child => DependsOnLineCross(child, horizontal))
                ? LineCrossSize(line, !horizontal) : 0;
            return line.Sum(child => DependsOnLineCross(child, horizontal)
                ? ConstrainedMainSize(child, horizontal, cross)
                : WrapBasis(child, horizontal)) + Math.Max(0, line.Count - 1) * gap;
        }

        private List<List<LayoutNode>> WrapLines(LayoutNode parent)
        {
            if (wrappedLines.TryGetValue(parent.Id, out var cached)) return cached;
            var horizontal = parent.Flow == LayoutFlow.Horizontal;
            if (!formingLines.Add(parent.Id))
                Fail("cyclic-constraint", parent.Id, Axis(horizontal), "Wrap line membership depends on itself.");
            var available = Inner(parent.Id, horizontal);
            var lines = new List<List<LayoutNode>>();
            var used = 0d;
            var hasCrossDependency = false;
            const double tolerance = 1e-9;
            foreach (var child in parent.ChildIds.Select(id => nodes[id]).Where(n => !n.OutOfFlow))
            {
                var dependent = DependsOnLineCross(child, horizontal);
                if (lines.Count == 0 || used - available > tolerance)
                {
                    lines.Add([child]);
                    used = LineMainSize(lines[^1], horizontal, parent.Gap);
                    hasCrossDependency = dependent;
                    continue;
                }
                var line = lines[^1];
                line.Add(child);
                var candidate = hasCrossDependency || dependent
                    ? LineMainSize(line, horizontal, parent.Gap)
                    : used + parent.Gap + WrapBasis(child, horizontal);
                if (candidate - available > tolerance)
                {
                    line.RemoveAt(line.Count - 1);
                    lines.Add([child]);
                    used = LineMainSize(lines[^1], horizontal, parent.Gap);
                    hasCrossDependency = dependent;
                }
                else
                {
                    used = candidate;
                    hasCrossDependency |= dependent;
                }
            }
            foreach (var line in lines)
                foreach (var child in line)
                    lineByChild.Add(child.Id, line);
            formingLines.Remove(parent.Id);
            return wrappedLines[parent.Id] = lines;
        }

        private List<LayoutNode> WrappedLineFor(LayoutNode parent, Guid id)
        {
            WrapLines(parent);
            return lineByChild[id];
        }

        private double LineCrossSize(IReadOnlyList<LayoutNode> line, bool horizontal) =>
            line.Select(child => WrapBasis(child, horizontal)).DefaultIfEmpty(0).Max();

        private double ResolvedLineCrossSize(List<LayoutNode> line, bool horizontal)
        {
            if (crossSizes.TryGetValue(line, out var cached)) return cached;
            return crossSizes[line] = LineCrossSize(line, horizontal);
        }

        private Dictionary<Guid, double> AllocateWrappedFill(LayoutNode parent, bool horizontal)
        {
            if (wrappedFill.TryGetValue(parent.Id, out var cached)) return cached;
            var result = new Dictionary<Guid, double>();
            foreach (var line in WrapLines(parent))
                foreach (var pair in DistributeFill(parent, horizontal, line))
                    result.Add(pair.Key, pair.Value);
            return wrappedFill[parent.Id] = result;
        }

        private Dictionary<Guid, double> AllocateFill(LayoutNode parent, bool horizontal)
        {
            var key = (parent.Id, horizontal);
            if (fillAllocations.TryGetValue(key, out var cached)) return cached;
            // Inner uses the viewport's resolved size even when the parent scrolls.
            var children = parent.ChildIds.Select(id => nodes[id]).Where(n => !n.OutOfFlow).ToArray();
            return fillAllocations[key] = DistributeFill(parent, horizontal, children);
        }

        private Dictionary<Guid, double> DistributeFill(LayoutNode parent, bool horizontal, IReadOnlyList<LayoutNode> children)
        {
            var fill = children.Where(n => Dimension(n, horizontal).Mode == LayoutSizeMode.Fill).ToList();
            if (fill.Count == 0) return [];
            var budget = Math.Max(0, Inner(parent.Id, horizontal) - Math.Max(0, children.Count - 1) * parent.Gap
                - children.Where(n => Dimension(n, horizontal).Mode != LayoutSizeMode.Fill).Sum(n => OccupiedSize(n, horizontal)));
            var result = new Dictionary<Guid, double>();
            if (fill.Sum(n => Dimension(n, horizontal).Min) >= budget)
                return fill.ToDictionary(n => n.Id, n => Dimension(n, horizontal).Min);
            while (fill.Count > 0)
            {
                // Scale weights first to avoid overflow when several finite weights are very large.
                var scale = fill.Max(n => Dimension(n, horizontal).Value);
                var weight = fill.Sum(n => Dimension(n, horizontal).Value / scale);
                var shares = fill.ToDictionary(n => n.Id, n => budget * (Dimension(n, horizontal).Value / scale) / weight);
                var below = fill.Where(n => shares[n.Id] < Dimension(n, horizontal).Min).ToArray();
                var above = fill.Where(n => shares[n.Id] > (Dimension(n, horizontal).Max ?? double.MaxValue)).ToArray();
                if (below.Length == 0 && above.Length == 0)
                {
                    foreach (var n in fill) result[n.Id] = shares[n.Id];
                    break;
                }
                var clampMinimum = fill.Sum(n => Clamp(shares[n.Id], Dimension(n, horizontal))) > budget;
                var capped = clampMinimum ? below : above;
                foreach (var n in capped)
                {
                    var d = Dimension(n, horizontal);
                    var value = clampMinimum ? d.Min : d.Max!.Value;
                    budget -= value; result[n.Id] = value; fill.Remove(n);
                }
            }
            return result;
        }

        private static double GridGap(LayoutNode node, bool horizontal) => horizontal ? node.GridColumnGap : node.GridRowGap;

        private static int Span(LayoutNode node, bool horizontal) => horizontal ? node.GridColumnSpan : node.GridRowSpan;

        private double GridArea(LayoutNode parent, LayoutNode child, bool horizontal, (int Row, int Column) cell)
        {
            var count = Span(child, horizontal);
            var index = horizontal ? cell.Column : cell.Row;
            return GridLengths(parent, horizontal).Skip(index).Take(count).Sum() + (count - 1) * GridGap(parent, horizontal);
        }

        private GridPlan PlanGrid(LayoutNode parent)
        {
            if (grids.TryGetValue(parent.Id, out var cached)) return cached;
            var columns = parent.GridColumns;
            var rows = parent.GridRows.ToList();
            var children = parent.ChildIds.Select(id => nodes[id]).Where(node => !node.OutOfFlow).ToArray();
            var cells = new Dictionary<Guid, (int Row, int Column)>();
            var occupied = new HashSet<(int Row, int Column)>();
            foreach (var child in children)
                if (child.GridColumn > columns.Count || child.GridRow > parent.GridRows.Count ||
                    child.GridColumnSpan > columns.Count ||
                    (child.GridColumn > 0 && child.GridColumn - 1 + child.GridColumnSpan > columns.Count))
                    Fail("invalid-grid-cell", child.Id, "GridCell", "Explicit coordinates must identify declared tracks and spans must fit the columns.");

            bool Free(LayoutNode child, int row, int column)
            {
                if (column + child.GridColumnSpan > columns.Count) return false;
                for (var r = row; r < row + child.GridRowSpan; r++)
                    for (var c = column; c < column + child.GridColumnSpan; c++)
                        if (occupied.Contains((r, c))) return false;
                return true;
            }

            void Reserve(LayoutNode child, int row, int column)
            {
                if (!Free(child, row, column))
                    Fail("occupied-grid-cell", child.Id, "GridCell", "The grid area is already occupied.");
                for (var r = row; r < row + child.GridRowSpan; r++)
                    for (var c = column; c < column + child.GridColumnSpan; c++)
                        occupied.Add((r, c));
                while (rows.Count < row + child.GridRowSpan) rows.Add(LayoutDimension.Content());
                cells.Add(child.Id, (row, column));
            }

            foreach (var child in children.Where(n => n.GridRow > 0 && n.GridColumn > 0))
                Reserve(child, child.GridRow - 1, child.GridColumn - 1);
            foreach (var child in children.Where(n => n.GridRow > 0 && n.GridColumn == 0))
            {
                var row = child.GridRow - 1;
                var column = 0;
                while (column + child.GridColumnSpan <= columns.Count && !Free(child, row, column)) column++;
                if (column + child.GridColumnSpan > columns.Count)
                    Fail("occupied-grid-cell", child.Id, "GridRow", "No free area in the selected row.");
                Reserve(child, row, column);
            }
            var nextRows = new Dictionary<(int Column, int RowSpan, int ColumnSpan), int>();
            foreach (var child in children.Where(n => n.GridColumn > 0 && n.GridRow == 0))
            {
                var column = child.GridColumn - 1;
                var key = (column, child.GridRowSpan, child.GridColumnSpan);
                var row = nextRows.GetValueOrDefault(key);
                while (!Free(child, row, column)) row++;
                Reserve(child, row, column);
                nextRows[key] = row + 1;
            }
            var cursors = new Dictionary<(int RowSpan, int ColumnSpan), int>();
            foreach (var child in children.Where(n => n.GridColumn == 0 && n.GridRow == 0))
            {
                var key = (child.GridRowSpan, child.GridColumnSpan);
                var cursor = cursors.GetValueOrDefault(key);
                while (!Free(child, cursor / columns.Count, cursor % columns.Count)) cursor++;
                Reserve(child, cursor / columns.Count, cursor % columns.Count);
                cursors[key] = cursor + 1;
            }
            return grids[parent.Id] = new(columns, rows, cells);
        }

        private double[] GridBases(LayoutNode parent, bool horizontal)
        {
            var key = (parent.Id, horizontal);
            if (gridBases.TryGetValue(key, out var cached)) return cached;
            var plan = PlanGrid(parent);
            var tracks = horizontal ? plan.Columns : plan.Rows;
            var result = tracks.Select(track => track.Mode == LayoutSizeMode.Fixed ? track.Value : 0d).ToArray();
            var intrinsicFill = EffectiveMode(parent, horizontal) == LayoutSizeMode.Content;
            var resize = new double[tracks.Count];
            foreach (var id in parent.ChildIds.Where(plan.Cells.ContainsKey).OrderBy(id => Span(nodes[id], horizontal)))
            {
                var child = nodes[id];
                var cell = plan.Cells[id];
                var index = horizontal ? cell.Column : cell.Row;
                var count = Span(child, horizontal);
                var indices = Enumerable.Range(index, count).ToArray();
                var flexible = indices.Where(i => tracks[i].Mode == LayoutSizeMode.Content).ToArray();
                var weighted = flexible.Length == 0 && intrinsicFill;
                if (weighted) flexible = indices.Where(i => tracks[i].Mode == LayoutSizeMode.Fill).ToArray();
                if (flexible.Length == 0) continue;
                var dimension = Dimension(child, horizontal);
                var basis = !child.IsGroup && dimension.Mode == LayoutSizeMode.Fill
                    ? dimension.Min : OccupiedSize(child, horizontal);
                var deficit = basis - indices.Sum(i => result[i]) - (count - 1) * GridGap(parent, horizontal);
                if (deficit <= 0) continue;
                var weight = flexible.Sum(i => weighted ? tracks[i].Value : 1);
                foreach (var i in flexible)
                {
                    result[i] += deficit * (weighted ? tracks[i].Value : 1) / weight;
                    if (weighted && i + 1 < index + count && tracks[i + 1].Mode == LayoutSizeMode.Fill)
                        resize[i] += deficit * (tracks[i].Value + tracks[i + 1].Value) / weight;
                }
            }
            gridFillResize[key] = resize;
            return gridBases[key] = result;
        }

        private double[] GridLengths(LayoutNode parent, bool horizontal)
        {
            var key = (parent.Id, horizontal);
            if (gridLengths.TryGetValue(key, out var cached)) return cached;
            var plan = PlanGrid(parent);
            var tracks = horizontal ? plan.Columns : plan.Rows;
            var result = (double[])GridBases(parent, horizontal).Clone();
            var fill = Enumerable.Range(0, tracks.Count).Where(i => tracks[i].Mode == LayoutSizeMode.Fill).ToArray();
            if (fill.Length != 0)
            {
                var budget = Math.Max(0, Inner(parent.Id, horizontal) - result.Sum()
                    - Math.Max(0, tracks.Count - 1) * GridGap(parent, horizontal));
                var scale = fill.Max(i => tracks[i].Value);
                var weight = fill.Sum(i => tracks[i].Value / scale);
                foreach (var i in fill)
                {
                    result[i] += budget * (tracks[i].Value / scale) / weight;
                    if (i + 1 < tracks.Count && tracks[i + 1].Mode == LayoutSizeMode.Fill)
                        gridFillResize[key][i] += budget * ((tracks[i].Value + tracks[i + 1].Value) / scale) / weight;
                }
            }
            foreach (var length in result) Number(length, parent.Id, "GridTrackSize");
            return gridLengths[key] = result;
        }

        private Dictionary<Guid, (double X, double Y)> GridPositions(LayoutNode parent)
        {
            var columns = GridLengths(parent, true);
            var rows = GridLengths(parent, false);
            static double[] Starts(double[] lengths, double gap)
            {
                var starts = new double[lengths.Length];
                for (var i = 1; i < starts.Length; i++)
                    starts[i] = starts[i - 1] + lengths[i - 1] + gap;
                return starts;
            }
            var xs = Starts(columns, parent.GridColumnGap);
            var ys = Starts(rows, parent.GridRowGap);
            return PlanGrid(parent).Cells.ToDictionary(pair => pair.Key, pair =>
            {
                var child = nodes[pair.Key];
                var (row, column) = pair.Value;
                return (xs[column] + Offset(parent.GridHorizontalAlignment, GridArea(parent, child, true, pair.Value) - OccupiedSize(child, true)),
                    ys[row] + Offset(parent.GridVerticalAlignment, GridArea(parent, child, false, pair.Value) - OccupiedSize(child, false)));
            });
        }

        private static double Offset(LayoutAlignment alignment, double remaining) => alignment switch
        {
            LayoutAlignment.Center => remaining / 2,
            LayoutAlignment.End => remaining,
            _ => 0
        };

        private static (double Offset, double ExtraGap) MainDistribution(LayoutAlignment alignment, double remaining, int count)
        {
            if (count == 0) return (0, 0);
            return alignment switch
            {
                LayoutAlignment.SpaceBetween => (0, remaining > 0 && count > 1 ? remaining / (count - 1) : 0),
                LayoutAlignment.SpaceAround => remaining > 0 ? (remaining / count / 2, remaining / count) : (0, 0),
                LayoutAlignment.SpaceEvenly => remaining > 0 ? (remaining / (count + 1d), remaining / (count + 1d)) : (0, 0),
                _ => (Offset(alignment, remaining), 0)
            };
        }

        private static LayoutRect Intersect(LayoutRect a, LayoutRect b)
        {
            var x = Math.Max(a.X, b.X); var y = Math.Max(a.Y, b.Y);
            return new(x, y, Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - x), Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - y));
        }

        private Dictionary<Guid, (double X, double Y)> WrappedPositions(LayoutNode parent, bool horizontal)
        {
            var result = new Dictionary<Guid, (double, double)>();
            var crossCursor = 0d;
            foreach (var line in WrapLines(parent))
            {
                var crossSize = ResolvedLineCrossSize(line, !horizontal);
                var used = line.Sum(child => OccupiedSize(child, horizontal)) + Math.Max(0, line.Count - 1) * parent.Gap;
                var (cursor, extraGap) = MainDistribution(parent.MainAlignment, Inner(parent.Id, horizontal) - used, line.Count);
                foreach (var child in line)
                {
                    var cross = crossCursor + Offset(parent.CrossAlignment, crossSize - OccupiedSize(child, !horizontal));
                    result.Add(child.Id, horizontal ? (cursor, cross) : (cross, cursor));
                    cursor += OccupiedSize(child, horizontal) + parent.Gap + extraGap;
                }
                crossCursor += crossSize + parent.LineGap;
            }
            return result;
        }

        private void Place(Guid id, double x, double y, LayoutRect? inheritedClip)
        {
            var n = nodes[id];
            var extent = n.IsGroup ? GroupExtent(n) : new LayoutRect(0, 0, Size(id, true), Size(id, false));
            var bounds = extent with { X = x + extent.X, Y = y + extent.Y };
            Number(bounds.X, id, "Bounds.X", false); Number(bounds.Y, id, "Bounds.Y", false);
            Number(bounds.X + bounds.Width, id, "Bounds.Right", false); Number(bounds.Y + bounds.Height, id, "Bounds.Bottom", false);
            var clip = n.Overflow != LayoutOverflow.Visible ? inheritedClip is { } ancestor ? Intersect(ancestor, bounds) : bounds : inheritedClip;
            var box = new LayoutBox(id, bounds, clip) { OriginX = n.IsGroup ? -extent.X : null, OriginY = n.IsGroup ? -extent.Y : null };
            if (parents.TryGetValue(id, out var parentId) && nodes[parentId].Flow == LayoutFlow.Grid &&
                PlanGrid(nodes[parentId]).Cells.TryGetValue(id, out var cell))
                box = box with { GridColumn = cell.Column + 1, GridRow = cell.Row + 1 };
            if (n.Flow == LayoutFlow.Grid)
            {
                var columns = GridLengths(n, true);
                var rows = GridLengths(n, false);
                var totalWidth = columns.Sum() + Math.Max(0, columns.Length - 1) * n.GridColumnGap;
                var totalHeight = rows.Sum() + Math.Max(0, rows.Length - 1) * n.GridRowGap;
                var columnBounds = new List<LayoutRect>();
                var rowBounds = new List<LayoutRect>();
                var cursorX = n.Padding.Left;
                foreach (var length in columns)
                {
                    columnBounds.Add(new(cursorX, n.Padding.Top, length, totalHeight));
                    cursorX += length + n.GridColumnGap;
                }
                var cursorY = n.Padding.Top;
                foreach (var length in rows)
                {
                    rowBounds.Add(new(n.Padding.Left, cursorY, totalWidth, length));
                    cursorY += length + n.GridRowGap;
                }
                box = box with { GridColumnBounds = columnBounds, GridRowBounds = rowBounds,
                    GridColumnFillResize = gridFillResize[(id, true)], GridRowFillResize = gridFillResize[(id, false)] };
            }
            if (n.Flow == LayoutFlow.Split && n.ChildIds.Count == 2)
            {
                var split = SplitSizes(n);
                var isHorizontal = SplitHorizontal(n);
                box = box with
                {
                    SplitterBounds = isHorizontal
                        ? new(n.Padding.Left + split.First, n.Padding.Top, split.Thickness, Inner(id, false))
                        : new(n.Padding.Left, n.Padding.Top + split.First, Inner(id, true), split.Thickness),
                    SplitAvailableLength = split.First + split.Second,
                    SplitActualRatio = split.First + split.Second > 0 ? split.First / (split.First + split.Second) : n.SplitRatio,
                    SplitMinimumRatio = split.MinRatio,
                    SplitMaximumRatio = split.MaxRatio
                };
            }
            boxes.Add(box);
            if (n.Flow == LayoutFlow.Split)
            {
                for (var index = 0; index < n.ChildIds.Count; index++)
                {
                    var offset = index == 0 ? 0 : SplitSizes(n).First + SplitSizes(n).Thickness;
                    Place(n.ChildIds[index], x + n.Padding.Left + (SplitHorizontal(n) ? offset : 0),
                        y + n.Padding.Top + (SplitHorizontal(n) ? 0 : offset), clip);
                }
                return;
            }
            var horizontal = n.Flow == LayoutFlow.Horizontal;
            var flow = n.ChildIds.Select(child => nodes[child]).Where(child => !child.OutOfFlow).ToArray();
            var wrappedPositions = Wraps(n) ? WrappedPositions(n, horizontal) : null;
            var gridPositions = n.Flow == LayoutFlow.Grid ? GridPositions(n) : null;
            var used = wrappedPositions is not null || gridPositions is not null ? 0 : flow.Sum(child => OccupiedSize(child, horizontal)) + Math.Max(0, flow.Length - 1) * n.Gap;
            var (cursor, extraGap) = MainDistribution(n.MainAlignment, Inner(id, horizontal) - used, flow.Length);
            foreach (var childId in n.ChildIds)
            {
                var child = nodes[childId]; double cx = child.X; double cy = child.Y;
                if (n.Flow != LayoutFlow.Free && !child.OutOfFlow)
                {
                    if (gridPositions is not null)
                        (cx, cy) = gridPositions[child.Id];
                    else if (wrappedPositions is not null)
                        (cx, cy) = wrappedPositions[child.Id];
                    else
                    {
                        var cross = Offset(n.CrossAlignment, Inner(id, !horizontal) - OccupiedSize(child, !horizontal));
                        cx = horizontal ? cursor : cross; cy = horizontal ? cross : cursor;
                        cursor += OccupiedSize(child, horizontal) + n.Gap + extraGap;
                    }
                    if (child.IsGroup || child.TransformScale != 1)
                    {
                        var paint = TransformedExtent(child);
                        cx -= paint.X; cy -= paint.Y;
                    }
                }
                else
                {
                    cx = Position(child, true);
                    cy = Position(child, false);
                }
                Place(childId, x + n.Padding.Left + cx, y + n.Padding.Top + cy, clip);
            }
        }
    }
}
