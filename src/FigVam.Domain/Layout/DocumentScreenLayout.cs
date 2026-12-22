using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Layout;

public static class DocumentScreenLayout
{
    public static LayoutResult Calculate(DocumentStructure document, Guid screenId, INodeProfile installedProfile,
        ScreenDimensions? viewport = null, TokenTheme theme = TokenTheme.Light, bool projectControls = true,
        bool collapseBehaviorHidden = false)
    {
        // The runtime projection already contains evaluated properties. Exclude
        // hidden subtrees from layout without changing the saved tree or
        // the legacy design-time visibility contract.
        if (collapseBehaviorHidden)
        {
            var hidden = document.Nodes.Where(n => n.Properties.GetValueOrDefault("visible") is NodeBooleanValue { Value: false })
                .Select(n => n.Id).ToHashSet();
            if (hidden.Count > 0)
            {
                IReadOnlyList<Guid> ChildrenWithoutHidden(IReadOnlyList<Guid> children) =>
                    children.Any(hidden.Contains) ? children.Where(id => !hidden.Contains(id)).ToArray() : children;
                document = document with
                {
                    Screens = document.Screens.Select(s => s with { ChildIds = ChildrenWithoutHidden(s.ChildIds) }).ToArray(),
                    Nodes = document.Nodes.Select(n => n with { ChildIds = ChildrenWithoutHidden(n.ChildIds) }).ToArray()
                };
            }
        }
        return CalculateCore(document, screenId, installedProfile, viewport, theme, projectTabs: projectControls);
    }

    private static LayoutResult CalculateCore(DocumentStructure document, Guid screenId, INodeProfile installedProfile,
        ScreenDimensions? viewport, TokenTheme theme, bool projectTabs)
    {
        if (PortableUiProfileResolver.Resolve(document.Profile, installedProfile, out var profile) is { } profileError)
            return new([], [new(profileError.Code, document.Id, "profile", profileError.Message)]);

        // Direct layout callers (for example grouping) need the same reference geometry
        // of components and controls as the Design canvas.
        if (projectTabs && (document.ComponentInstances.Count > 0 || document.Nodes.Any(n => n.Kind == "TabControl" && n.TabControl is not null || n.Kind == "NumericInput" && !n.TemplateVisual || (n.Kind == "Button" || n.Kind == "TextInput") && !n.TemplateVisual || (ControlTemplateContracts.IsToggle(n.Kind) || ControlTemplateContracts.IsRange(n.Kind) || ControlTemplateContracts.IsDisclosure(n.Kind)) && !n.TemplateVisual)) && document.Screens.Any(s => s.Id == screenId))
        {
            var projectionDiagnostics = new List<LayoutDiagnostic>();
            var projected = PreviewTreeProjection.Expand(document, screenId, profile!, null, theme, projectionDiagnostics, new PreviewProjectionOptions {
            ExpandComponents = false,
            ExpandDesignComponents = true
        });
            if (!ReferenceEquals(projected, document))
            {
                var result = CalculateCore(projected, screenId, installedProfile, viewport, theme, projectTabs: false);
                return result with { Diagnostics = [.. result.Diagnostics, .. projectionDiagnostics] };
            }
        }
        var screens = document.Screens.Where(screen => screen.Id == screenId).Take(2).ToArray();
        if (screens.Length == 0)
            return new([], [new("SCREEN_NOT_FOUND", screenId, "screenId", "The screen does not exist in this document.")]);
        if (screens.Length > 1)
            return new([], [new("duplicate-id", screenId, "id", "The screen ID is not unique.")]);

        try
        {
            var screen = screens[0];
            var dimensions = viewport ?? screen.Dimensions;
            if (!ScreenDimensions.IsValid(dimensions))
                throw Invalid("INVALID_SCREEN_DIMENSIONS", screenId, "dimensions", "Screen dimensions must be finite and nonnegative.");

            var size = new LayoutSize(dimensions.Width, dimensions.Height);
            var root = new LayoutNode(screen.Id, LayoutDimension.Fixed(size.Width), LayoutDimension.Fixed(size.Height),
                Children(screen.Id, screen.ChildIds)) { Overflow = LayoutOverflow.Clip };
            var nodes = document.Nodes.ToLookup(node => node.Id);
            var tokens = new DesignTokenResolver(document.Tokens);
            var styles = new DesignStyleResolver(document, profile!);
            var layoutNodes = new List<LayoutNode> { root };
            var measures = new Dictionary<Guid, PortableContentMeasurement>();
            var assets = document.Assets.GroupBy(asset => asset.Id).ToDictionary(group => group.Key, group => group.First());
            var visited = new HashSet<Guid> { screen.Id };
            var pending = new Stack<(Guid ParentId, Guid ChildId, int Depth)>();
            AddChildren(root, 0);
            while (pending.TryPop(out var entry))
            {
                var (parentId, childId, depth) = entry;
                var matches = nodes[childId].Take(2).ToArray();
                if (matches.Length == 0)
                    throw Invalid("missing-child", parentId, "childIds", $"Child {childId} does not exist.");
                if (matches.Length > 1 || childId == screen.Id)
                    throw Invalid("duplicate-id", childId, "id", "The node ID is not unique.");
                if (depth > DocumentStructureLimits.MaxTreeDepth)
                    throw Invalid("DOCUMENT_DEPTH", childId, "childIds", "The screen exceeds the node tree depth limit.");
                // Keep every edge for the engine to diagnose repeated children or cycles.
                if (!visited.Add(childId)) continue;
                var source = matches[0];
                var effective = styles.EffectiveNode(source, theme);
                var projectedSource = source with { Properties = source.Properties.SetItems(effective) };
                var node = ProjectNode(projectedSource, profile!, tokens, theme, assets, measures);
                if (DocumentStructureValidator.ValidateNodeProperties(document, source, profile!, tokens, theme).FirstOrDefault() is { } error)
                    throw Invalid(error.Code, error.ObjectId, error.Property ?? "properties", error.Message);
                if (node.Flow == LayoutFlow.Split && source.ChildIds.Any(id =>
                    nodes[id].Any(panel => panel.Kind != "Frame")))
                    throw Invalid("INVALID_SPLIT_PANELS", node.Id, "layout", "Split accepts only direct Frame panels.");
                layoutNodes.Add(node);
                AddChildren(node, depth);
            }

            // A node shared with a parent outside the selected screen is still invalid.
            var owned = new HashSet<Guid>();
            var childIds = document.Screens.SelectMany(item => item.ChildIds ?? [])
                .Concat(document.Nodes.SelectMany(item => item.ChildIds ?? []));
            foreach (var childId in childIds)
                if (visited.Contains(childId) && !owned.Add(childId))
                    throw Invalid("multiple-parents", childId, "childIds", "Each child must occur exactly once.");

            var layout = ReferenceLayoutEngine.Calculate(new(screenId, layoutNodes, size),
                (node, width) => measures[node.Id].Measure(width));
            var geometries = document.Nodes.Where(n => n.RangeGeometry is not null).ToDictionary(n => n.Id, n => n.RangeGeometry!);
            if (geometries.Count == 0) return layout;
            var boxes = layout.Boxes.ToDictionary(b => b.ObjectId);
            return layout with { Boxes = layout.Boxes.Select(box =>
            {
                if (!geometries.TryGetValue(box.ObjectId, out var geometry) ||
                    !boxes.TryGetValue(geometry.ReferenceId, out var reference)) return box;
                var thumb = geometry.ThumbId is Guid thumbId ? boxes.GetValueOrDefault(thumbId)?.Bounds : null;
                return box with { Bounds = NormalizedGeometry.Apply(box.Bounds, reference.Bounds, thumb,
                    geometry.NormalizedValue, geometry.Operation, geometry.Vertical) };
            }).ToArray() };

            void AddChildren(LayoutNode parent, int depth)
            {
                for (var index = parent.ChildIds.Count - 1; index >= 0; index--)
                    pending.Push((parent.Id, parent.ChildIds[index], depth + 1));
            }
        }
        catch (InvalidLayout error)
        {
            return new([], [error.Diagnostic]);
        }
        catch (DesignStyleException error)
        {
            return new([], [new(error.Code, error.StyleId, error.Field, error.Message)]);
        }
    }

    private static LayoutNode ProjectNode(NodeStructure node, INodeProfile profile, DesignTokenResolver tokens, TokenTheme theme,
        IReadOnlyDictionary<Guid, DocumentAsset> assets, Dictionary<Guid, PortableContentMeasurement> measures)
    {
        if (!profile.IsKnownKind(node.Kind))
            throw Invalid("unknown-node-kind", node.Id, "kind", $"Node kind '{node.Kind}' is not in the profile.");
        var children = Children(node.Id, node.ChildIds);
        if (children.Count > 0 && !profile.CanContainChildren(node.Kind))
            throw Invalid("children-not-allowed", node.Id, "childIds", $"Node kind '{node.Kind}' cannot contain children.");
        if (node.Properties is null)
            throw Invalid("invalid-properties", node.Id, "properties", "Node properties are required.");

        var group = node.Kind == "Group";
        var projected = new LayoutNode(node.Id, group ? LayoutDimension.Content() : Size("width", "widthMode"),
            group ? LayoutDimension.Content() : Size("height", "heightMode"), children)
        {
            X = Number("x"),
            Y = Number("y"),
            IsGroup = group,
            OutOfFlow = profile.GetProperty(node.Kind, "positionMode") is not null &&
                Option<LayoutPosition>("positionMode") == LayoutPosition.Absolute,
            HorizontalAnchor = profile.GetProperty(node.Kind, "horizontalConstraint") is null
                ? LayoutAnchor.Start : Option<LayoutAnchor>("horizontalConstraint"),
            VerticalAnchor = profile.GetProperty(node.Kind, "verticalConstraint") is null
                ? LayoutAnchor.Start : Option<LayoutAnchor>("verticalConstraint"),
            RightOffset = OptionalNumber("rightOffset", 0),
            BottomOffset = OptionalNumber("bottomOffset", 0),
            GridRow = (int)OptionalNumber("gridRow", 0),
            GridColumn = (int)OptionalNumber("gridColumn", 0),
            GridRowSpan = (int)OptionalNumber("gridRowSpan", 1),
            GridColumnSpan = (int)OptionalNumber("gridColumnSpan", 1),
            Rotation = profile.GetProperty(node.Kind, "rotation") is null ? 0 : Number("rotation"),
            RotateAroundCenter = EffectiveValue("rotationOrigin") is NodeEnumValue { Value: "Center" },
            TransformScale = profile.GetProperty(node.Kind, "transformScale") is null ? 1 : Number("transformScale")
        };
        // Empty buttons retain the legacy intrinsic text measurement. Structural
        // content uses the same layout engine as ordinary containers.
        var hasLayout = profile.GetProperty(node.Kind, "layout") is not null &&
            (node.Kind != "Button" || children.Count != 0);
        if (!group && (projected.Width.Mode == LayoutSizeMode.Content || projected.Height.Mode == LayoutSizeMode.Content) && !hasLayout)
        {
            var intrinsic = PortableContentMeasurement.Create(node.Kind, EffectiveValue,
                new(DefaultNumber("width"), DefaultNumber("height")), assets);
            if (intrinsic.Text is not null)
            {
                measures[node.Id] = intrinsic;
                projected = projected with { Text = intrinsic.Text, Padding = intrinsic.Padding };
            }
            else
                projected = projected with { IntrinsicSize = intrinsic.Measure(null) };
        }
        if (!hasLayout)
            return projected;

        return projected with
        {
            Flow = Option<LayoutFlow>("layout"),
            SplitOrientation = profile.GetProperty(node.Kind, "splitOrientation") is null
                ? SplitOrientation.Horizontal : Option<SplitOrientation>("splitOrientation"),
            SplitRatio = OptionalNumber("splitRatio", 0.5),
            SplitterThickness = OptionalNumber("splitterThickness", 6),
            Padding = new(Number("paddingLeft"), Number("paddingTop"), Number("paddingRight"), Number("paddingBottom")),
            Gap = Number("gap"),
            Wrap = profile.GetProperty(node.Kind, "layoutWrap") is not null && Read<NodeBooleanValue>("layoutWrap").Value,
            LineGap = OptionalNumber("lineGap", 0),
            GridColumns = Tracks("gridColumns", projected.GridColumns),
            GridRows = Tracks("gridRows", projected.GridRows),
            GridColumnGap = OptionalNumber("gridColumnGap", 0),
            GridRowGap = OptionalNumber("gridRowGap", 0),
            GridHorizontalAlignment = profile.GetProperty(node.Kind, "gridHorizontalAlignment") is null
                ? LayoutAlignment.Start : Option<LayoutAlignment>("gridHorizontalAlignment"),
            GridVerticalAlignment = profile.GetProperty(node.Kind, "gridVerticalAlignment") is null
                ? LayoutAlignment.Start : Option<LayoutAlignment>("gridVerticalAlignment"),
            MainAlignment = Option<LayoutAlignment>("mainAlignment"),
            CrossAlignment = Option<LayoutAlignment>("crossAlignment"),
            Overflow = Option<LayoutOverflow>("overflow")
        };

        IReadOnlyList<LayoutDimension> Tracks(string property, IReadOnlyList<LayoutDimension> fallback)
        {
            if (profile.GetProperty(node.Kind, property) is null) return fallback;
            if (!GridTrackDefinitions.TryParse(Read<NodeStringValue>(property).Value, out var tracks))
                throw Invalid("invalid-grid-tracks", node.Id, property, GridTrackDefinitions.FormatError);
            return tracks;
        }

        LayoutDimension Size(string property, string modeProperty)
        {
            var mode = Option<LayoutSizeMode>(modeProperty);
            var suffix = char.ToUpperInvariant(property[0]) + property[1..];
            var min = OptionalNumber("min" + suffix, 0);
            var max = profile.GetProperty(node.Kind, "max" + suffix) is null ? (double?)null : Number("max" + suffix);
            return mode switch
            {
                LayoutSizeMode.Fixed => new(mode, Number(property), min, max),
                LayoutSizeMode.Content => LayoutDimension.Content(min, max),
                LayoutSizeMode.Fill => LayoutDimension.Fill(OptionalNumber(property + "Weight", 1), min, max),
                _ => throw Invalid("unsupported-size-mode", node.Id, modeProperty, "Unknown size mode.")
            };
        }

        double OptionalNumber(string property, double fallback) =>
            profile.GetProperty(node.Kind, property) is null ? fallback : Number(property);

        double DefaultNumber(string property) =>
            profile.GetProperty(node.Kind, property)?.DefaultValue is NodeNumberValue number ? number.Value : 0;

        double Number(string property)
        {
            if (EffectiveValue(property) is not NodeTokenValue reference ||
                profile.GetProperty(node.Kind, property) is not { Type: NodePropertyType.Number, TokenType: not null } definition)
                return Read<NodeNumberValue>(property).Value;
            var (value, error) = NodePropertyValidator.ResolveNumberToken(tokens, definition, property, reference, theme);
            if (error is not null)
                throw Invalid(error.Code, node.Id, property, error.Reason);
            return value!.Value;
        }

        T Option<T>(string property) where T : struct, Enum
        {
            var value = Read<NodeEnumValue>(property).Value;
            if (Enum.TryParse<T>(value, out var option) && Enum.IsDefined(option) && option.ToString() == value)
                return option;
            throw Invalid("unsupported-layout-option", node.Id, property, $"Layout option '{value}' is not supported.");
        }

        NodePropertyValue? EffectiveValue(string property) => node.Properties.TryGetValue(property, out var value)
            ? value : profile.GetProperty(node.Kind, property)?.DefaultValue;

        T Read<T>(string property) where T : NodePropertyValue
        {
            var value = EffectiveValue(property);
            if (NodePropertyValidator.Validate(profile, node.Kind, property, value) is { } error)
                throw Invalid(error.Code, node.Id, property, error.Reason);
            return value as T ?? throw Invalid("unsupported-layout-property", node.Id, property, "The profile does not supply the expected layout property type.");
        }
    }

    private static IReadOnlyList<Guid> Children(Guid id, IReadOnlyList<Guid>? children) =>
        children ?? throw Invalid("invalid-children", id, "childIds", "Child IDs are required.");

    private static InvalidLayout Invalid(string code, Guid id, string property, string message) =>
        new(new(code, id, property, message));

    private sealed class InvalidLayout(LayoutDiagnostic diagnostic) : Exception
    {
        public LayoutDiagnostic Diagnostic { get; } = diagnostic;
    }
}
