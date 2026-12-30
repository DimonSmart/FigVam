using System.Text.Json.Serialization;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

public sealed record DesignInspectionRequest(Guid ScreenId, long? Revision = null, string Theme = "Light",
    double? ViewportWidth = null, Guid? VariantId = null, Guid? NodeId = null, string Mode = "layout",
    string? Severity = null, string? Category = null, int Offset = 0, int Limit = 20,
    double? DesignWidth = null, Guid? BreakpointId = null);

public sealed record DesignInspectionCoverage(string Rule, string Status, string Reason);
public sealed record DesignIssueEvidence([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? OutsideLeft = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? OutsideTop = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? OutsideRight = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? OutsideBottom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Guid>? CandidateTokenIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AffectedCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Guid>? ExampleNodeIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FontFamily = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ExtraWidth = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ExtraHeight = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ContentWidth = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ContentHeight = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ContrastRatio = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ContrastThreshold = null);
public sealed record DesignIssue(string Code, string Severity, string Category, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? NodeId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NodeName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Property = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LayoutRect? Bounds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DesignIssueEvidence? Evidence = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DatasetId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DataPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ItemKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? OccurrenceId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ReferenceId = null);
public sealed record DesignInspectionSummary(int Errors, int Warnings, int Suggestions, int MatchedTotal);
public sealed record DesignInspectionReport(Guid DocumentId, long Revision, Guid ScreenId, string Theme,
    double ViewportWidth, double ViewportHeight,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ActiveBreakpointId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? VariantId, string Mode,
    string Status, DesignInspectionSummary Summary, IReadOnlyList<DesignInspectionCoverage> Coverage,
    IReadOnlyList<DesignIssue> Items, int Offset, int Limit, bool HasMore,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DesignTextMeasurement? TextMeasurement = null);
public sealed record DesignInspectionResult(string Code, DesignInspectionReport? Report = null);

// Optional browser measurements, using the existing capture pipeline, not a second renderer.
public interface IDesignInspectionRender
{
    Task<DesignInspectionRenderResult> InspectAsync(Guid documentId, Guid screenId, long revision, DocumentActor actor,
        string theme, int width, int height, CancellationToken cancellationToken);
}
public sealed record DesignTextMeasurement(Guid NodeId, string Status, double ExtraWidth, double ExtraHeight, bool Intentional, double? ContentWidth = null, double? ContentHeight = null);
public sealed record DesignInspectionRenderResult(string Code, IReadOnlyList<string> FontFamilies, IReadOnlyList<DesignTextMeasurement>? TextMeasurements = null);

public sealed class DesignInspectionService(IDocumentAuthorization authorization, IDocumentStateReader reader,
    INodeProfile profile, DocumentStructureQueries queries, DocumentDiagnostics structure,
    IDesignInspectionRender render)
{
    private static readonly string[] Severities = ["Error", "Warning", "Suggestion"];
    private static readonly string[] Categories = ["Structure", "Layout", "Typography", "DesignSystem", "Accessibility"];
    private const double Epsilon = 0.5;
    private static readonly HashSet<string> Significant = ["Text", "Button", "TextInput", "Checkbox", "RadioButton",
        "Switch", "Select", "ComboBox", "Slider", "NumericInput", "ProgressBar", "DatePicker", "TimePicker",
        "ColorPicker", "TabControl"];

    public async Task<DesignInspectionResult> InspectAsync(Guid documentId, DesignInspectionRequest request,
        DocumentActor actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, ct))
            return new("FORBIDDEN");
        if (documentId == Guid.Empty || request.ScreenId == Guid.Empty || request.NodeId == Guid.Empty ||
            request.VariantId == Guid.Empty || request.BreakpointId == Guid.Empty || request.Revision < 0 ||
            request.Offset < 0 || request.Limit is < 1 or > 100 ||
            !WidthValid(request.ViewportWidth) || !WidthValid(request.DesignWidth) ||
            request.ViewportWidth is not null && (request.DesignWidth is not null || request.BreakpointId is not null) ||
            request.Mode is not ("layout" or "rendered") ||
            request.Severity is not null && !Severities.Contains(request.Severity) ||
            request.Category is not null && !Categories.Contains(request.Category))
            return new("INVALID_QUERY");
        if (request.Theme is not ("Light" or "Dark")) return new("INVALID_THEME");
        var theme = Enum.Parse<TokenTheme>(request.Theme);
        var read = await reader.ReadAsync(documentId, request.Revision, ct);
        if (read.State is not { } state) return new(read.Code);
        if (!read.Model!.ScreensById.TryGetValue(request.ScreenId, out var screen)) return new("SCREEN_NOT_FOUND");
        var model = read.Model;
        var document = state.Document;
        var authored = model.NodesByScreenId[screen.Id].Select(item => item.Node).ToDictionary(n => n.Id);
        if (request.NodeId is Guid subtree && !authored.ContainsKey(subtree)) return new("NODE_NOT_FOUND");
        HashSet<Guid>? scope = null;
        if (request.NodeId is Guid root)
        {
            scope = [];
            var pending = new Stack<Guid>();
            pending.Push(root);
            while (pending.TryPop(out var id))
                if (scope.Add(id)) foreach (var child in authored[id].ChildIds) pending.Push(child);
        }
        bool Included(Guid? id) => scope is null || id is Guid target && scope.Contains(target);

        var query = new ScreenLayoutQuery(screen.Id, state.Revision,
            Viewport: request.ViewportWidth is double viewport ? new(viewport, screen.Dimensions.Height) : null,
            VariantId: request.VariantId, Theme: theme)
        { DesignWidth = request.DesignWidth, BreakpointId = request.BreakpointId };
        var layout = await queries.ReadCalculatedLayoutAsync(documentId, read, query, ct);
        if (layout.Layout is not { } calculated) return new(layout.Code);
        var width = request.ViewportWidth ?? request.DesignWidth ?? screen.Dimensions.Width;
        var height = screen.Dimensions.Height;

        var issues = new List<DesignIssue>();
        var diagnostics = await structure.ReadSnapshotAsync(read, screen.Id, ct);
        if (diagnostics.Items is not { } structural) return new(diagnostics.Code);
        foreach (var issue in structural.Where(d => Included(d.NodeId)))
            issues.Add(new(issue.Code, "Error", "Structure", issue.Message, issue.NodeId, issue.NodeName,
                issue.BindingProperty ?? issue.Property, DatasetId: issue.DatasetId, DataPath: issue.DataPath,
                ItemKey: issue.ItemKey, Path: issue.Path, ReferenceId: issue.ReferenceId));

        var rows = calculated.Rows.ToDictionary(r => r.Box.ObjectId);
        // Generated visual internals are not authored editing targets. Do not count
        // repeated or component-expanded occurrences as independent authored colors.
        var generated = calculated.Rows.Count(r => r.Box.ObjectId != screen.Id && !authored.ContainsKey(r.Box.ObjectId));
        var existingDiagnostics = issues.Select(i => (i.Code, i.NodeId, i.Property)).ToHashSet();
        foreach (var diagnostic in calculated.Diagnostics)
        {
            ct.ThrowIfCancellationRequested();
            var id = diagnostic.ObjectId;
            var target = authored.GetValueOrDefault(id);
            if (target is null && id != screen.Id) continue;
            if (!Included(target?.Id)) continue;
            if (!existingDiagnostics.Add((diagnostic.Code, target?.Id, diagnostic.Property)))
                continue;
            issues.Add(new(diagnostic.Code, "Error", "Structure", diagnostic.Message, target?.Id, target?.Name,
                diagnostic.Property, rows.GetValueOrDefault(id)?.Box.Bounds));
        }

        var coverage = new List<DesignInspectionCoverage>();
        if (generated > 0 || authored.Values.Any(n => n.Repeater is not null))
            coverage.Add(new("RUNTIME_OCCURRENCES", "Partial", "Only authored nodes with available layout are checked; generated internals and unrendered records are not treated as authored nodes."));
        if (calculated.Diagnostics.Count > 0)
            coverage.Add(new("LAYOUT", "Partial", "Projection returned diagnostics; some visual checks may be unavailable."));
        var variant = screen.Variants.FirstOrDefault(v => v.Id == request.VariantId);
        var breakpoint = screen.Variants.FirstOrDefault(v => v.Id == calculated.ActiveBreakpointId);
        var changes = ResponsiveScreen.Merge(variant, breakpoint).GroupBy(o => o.NodeId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(o => o.Property, o => o.Value, StringComparer.Ordinal));
        var literalColors = new List<(NodeStructure Node, string Property, NodeColorValue Color)>();
        var resolvedTokens = DesignTokenValidator.ResolveValues(document.Tokens, theme, TokenType.Color, TokenType.Number);
        var resolvedColors = resolvedTokens.Where(p => p.Value is ColorValue).ToDictionary(p => p.Key, p => (ColorValue)p.Value);
        var colors = resolvedColors
            .GroupBy(pair => new NodeColorValue(pair.Value.Red, pair.Value.Green, pair.Value.Blue, pair.Value.Alpha))
            .ToDictionary(g => g.Key, g => g.Select(x => x.Key).Order().Take(3).ToArray());
        var visibility = new Dictionary<Guid, bool>();
        var transform = new Dictionary<Guid, bool>();
        var scroll = new Dictionary<Guid, (bool X, bool Y)>();
        var simplePaint = new Dictionary<Guid, bool>();
        var contrastChecked = 0;
        var contrastSkipped = 0;
        var paintSuggestionsSkipped = 0;
        var transformedSkipped = 0;
        var visibilitySkipped = 0;
        NodeColorValue? ResolvedColor(NodePropertyValue? value) => value switch
        {
            NodeColorValue color => color,
            NodeTokenValue token when resolvedColors.TryGetValue(token.TokenId, out var c) => new(c.Red, c.Green, c.Blue, c.Alpha),
            _ => null
        };
        // Existing screen index is in tree order, including parents before children.
        foreach (var entry in model.NodesByScreenId[screen.Id])
        {
            ct.ThrowIfCancellationRequested();
            var node = entry.Node;
            var parentId = model.ParentByNodeId.GetValueOrDefault(node.Id);
            var row = rows.GetValueOrDefault(node.Id);
            NodePropertyValue? Effective(NodeStructure target, string name)
            {
                var layoutRow = rows.GetValueOrDefault(target.Id);
                return layoutRow?.RenderNode?.Properties?.GetValueOrDefault(name)
                    ?? layoutRow?.Override?.Properties.GetValueOrDefault(name)
                    ?? changes.GetValueOrDefault(target.Id)?.GetValueOrDefault(name)
                    ?? target.Properties.GetValueOrDefault(name) ?? profile.GetProperty(target.Kind, name)?.DefaultValue;
            }
            var parentVisible = visibility.GetValueOrDefault(parentId, true);
            var opacity = Effective(node, "opacity") switch
            {
                NodeNumberValue number => number.Value,
                NodeTokenValue token when resolvedTokens.GetValueOrDefault(token.TokenId) is NumberValue number => number.Value,
                null => 1d,
                _ => (double?)null
            };
            if (opacity is null) visibilitySkipped++;
            var visible = visibility[node.Id] = parentVisible && opacity is > 0 &&
                Effective(node, "visible") is not NodeBooleanValue { Value: false };
            var transformed = transform[node.Id] = transform.GetValueOrDefault(parentId) ||
                Effective(node, "rotation") is NodeNumberValue { Value: not 0 } ||
                Effective(node, "transformScale") is NodeNumberValue { Value: not 1 };
            var inheritedScroll = scroll.GetValueOrDefault(parentId);
            var overflow = Effective(node, "overflow") as NodeEnumValue;
            scroll[node.Id] = (inheritedScroll.X || overflow?.Value is "ScrollHorizontal" or "ScrollBoth",
                inheritedScroll.Y || overflow?.Value is "ScrollVertical" or "ScrollBoth");
            // Only a single, opaque, non-overlapping paint branch is proven in V1.
            // A layered or transformed scene is explicitly outside this contrast rule.
            var parentSole = parentId == screen.Id ? screen.ChildIds.Count == 1
                : authored.GetValueOrDefault(parentId)?.ChildIds.Count == 1;
            var cleanPaint = simplePaint[node.Id] = simplePaint.GetValueOrDefault(parentId, parentId == screen.Id) &&
                parentSole && !transformed && opacity == 1 &&
                // The new explicit stack overrides legacy scalar values, even if empty.
                Effective(node, "fills") is not NodeFillsValue &&
                Effective(node, "effects") is not NodeEffectsValue &&
                Effective(node, "blendMode") is null or NodeEnumValue { Value: "Normal" } &&
                Effective(node, "layerBlur") is null or NodeNumberValue { Value: 0 } &&
                Effective(node, "backgroundBlur") is null or NodeNumberValue { Value: 0 } &&
                Effective(node, "shadow") is null && Effective(node, "innerShadow") is null;
            if (!visible || row is null || !Included(node.Id) || row.RenderNode?.TemplateVisual == true ||
                row.RenderNode?.DesignComponentOwnerId is Guid componentOwner && componentOwner != node.Id)
                continue;
            if (Effective(node, "fills") is NodeFillsValue) paintSuggestionsSkipped++;
            // Color suggestions operate on explicit authored values or explicit
            // variant overrides only, never on a resolved token/style/binding.
            foreach (var (property, value) in node.Properties.SetItems(changes.GetValueOrDefault(node.Id) ?? []))
            {
                if (AppearancePrecedence.MaskingCollection(property, name => Effective(node, name)) is not null ||
                    value is not NodeColorValue color || color.Alpha == 0 || node.DataBindings.ContainsKey(property) ||
                    profile.GetProperty(node.Kind, property) is not { Type: NodePropertyType.Color, TokenType: TokenType.Color } ||
                    Effective(node, property) is not NodeColorValue actual || actual != color)
                    continue;
                literalColors.Add((node, property, color));
            }
            if (node.Kind == "Text")
            {
                if (Effective(node, "text") is not NodeRichTextValue && cleanPaint && authored.TryGetValue(parentId, out var background) && background.Kind == "Frame" &&
                    Effective(background, "linearGradient") is null &&
                    ResolvedColor(Effective(background, "backgroundColor")) is { Alpha: 255 } bg &&
                    ResolvedColor(Effective(node, "textColor")) is { Alpha: 255 } fg &&
                    rows.TryGetValue(parentId, out var bgRow) &&
                    Outside(row.Box.Bounds, bgRow.Box.Bounds, (false, false)) is null)
                {
                    contrastChecked++;
                    // Conservative ordinary-text threshold. Large-text threshold is
                    // used only for a resolved numeric size and weight.
                    var threshold = Effective(node, "fontSize") is NodeNumberValue { Value: >= 24 } ||
                        Effective(node, "fontSize") is NodeNumberValue { Value: >= 18.67 } &&
                        Effective(node, "fontWeight") is NodeNumberValue { Value: >= 700 } ? 3d : 4.5;
                    var ratio = Contrast(fg, bg);
                    if (ratio < threshold)
                        issues.Add(new("LOW_TEXT_CONTRAST", "Warning", "Accessibility",
                            FormattableString.Invariant($"Text contrast {ratio:F2}:1 is below {threshold:F1}:1 for this solid background."),
                            node.Id, node.Name, "textColor", row.Box.Bounds, new(ContrastRatio: ratio, ContrastThreshold: threshold)));
                }
                else contrastSkipped++;
            }
            if (!Significant.Contains(node.Kind)) continue;
            if (transformed) { transformedSkipped++; continue; }
            if (node.Kind == "Text" && Effective(node, "text") is NodeStringValue text && string.IsNullOrEmpty(text.Value))
                continue;
            var bounds = row.Box.ViewportBounds ?? row.Box.Bounds;
            if (!Finite(bounds)) continue;
            if (bounds.Width <= Epsilon || bounds.Height <= Epsilon)
            {
                issues.Add(new("VISIBLE_NODE_ZERO_SIZE", "Warning", "Layout", "Visible control or text has zero effective size.",
                    node.Id, node.Name, Bounds: bounds));
                continue;
            }
            var screenEvidence = Outside(bounds, new(0, 0, width, height), inheritedScroll);
            if (screenEvidence is not null)
            {
                issues.Add(new("NODE_OUTSIDE_SCREEN", "Warning", "Layout", "Visible content extends beyond the screen.",
                    node.Id, node.Name, Bounds: bounds, Evidence: screenEvidence));
                continue;
            }
            if (authored.TryGetValue(parentId, out var parent) && parent.Kind == "Frame" &&
                Effective(parent, "layout") is NodeEnumValue { Value: "Horizontal" or "Vertical" or "Grid" or "Split" } &&
                Effective(node, "positionMode") is not NodeEnumValue { Value: "Absolute" } &&
                rows.TryGetValue(parentId, out var parentRow) &&
                Outside(bounds, parentRow.Box.ViewportBounds ?? parentRow.Box.Bounds, inheritedScroll) is { } outside)
            {
                issues.Add(new("NODE_OUTSIDE_CONTAINER", "Warning", "Layout", "Flow content extends beyond its container.",
                    node.Id, node.Name, Bounds: bounds, Evidence: outside));
                continue;
            }
            // Clipping an explicitly scrollable axis is normal. Decorative nodes,
            // rotations and author's own textOverflow are deliberately excluded.
            if (node.Kind != "Text" && (row.Box.ViewportClip ?? row.Box.Clip) is { } clip &&
                Outside(bounds, clip, inheritedScroll) is { } clipped)
                issues.Add(new("CONTENT_CLIPPED", "Warning", "Layout", "Part of a visible control is clipped by an ancestor.",
                    node.Id, node.Name, Bounds: bounds, Evidence: clipped));
        }
        foreach (var group in literalColors.GroupBy(c => c.Color))
        {
            var targets = group.OrderBy(x => x.Node.Id).ThenBy(x => x.Property, StringComparer.Ordinal).ToArray();
            var ids = targets.Select(x => x.Node.Id).Distinct().ToArray();
            if (colors.TryGetValue(group.Key, out var candidates))
            {
                if (targets.Length > 10)
                {
                    var first = targets[0];
                    issues.Add(new("LITERAL_COLOR_HAS_TOKEN", "Suggestion", "DesignSystem",
                        "Multiple explicit colors match compatible tokens in this theme.", first.Node.Id, first.Node.Name,
                        first.Property, Evidence: new(Color: Hex(group.Key), CandidateTokenIds: candidates,
                            AffectedCount: ids.Length, ExampleNodeIds: ids.Take(5).ToArray())));
                }
                else foreach (var target in targets)
                    issues.Add(new("LITERAL_COLOR_HAS_TOKEN", "Suggestion", "DesignSystem",
                        "Explicit color matches a compatible token in this theme.", target.Node.Id, target.Node.Name,
                        target.Property, rows[target.Node.Id].Box.Bounds, new(Color: Hex(group.Key), CandidateTokenIds: candidates)));
            }
            if (ids.Length >= 3)
                issues.Add(new("REPEATED_LITERAL_COLOR", "Suggestion", "DesignSystem",
                    "The same explicit color occurs in multiple authored nodes.", ids[0],
                    authored[ids[0]].Name, Evidence: new(Color: Hex(group.Key), AffectedCount: ids.Length, ExampleNodeIds: ids.Take(5).ToArray())));

        }

        if (paintSuggestionsSkipped > 0)
        {
            coverage.Add(new("LITERAL_COLOR_HAS_TOKEN", "Partial", "Appearance fill collections are excluded from scalar color suggestions."));
            coverage.Add(new("REPEATED_LITERAL_COLOR", "Partial", "Appearance fill collections are excluded from scalar color suggestions."));
        }
        if (transformedSkipped > 0) coverage.Add(new("TRANSFORMED_GEOMETRY", "Partial", "Axis-aligned bounds do not prove clipping of transformed content."));
        if (visibilitySkipped > 0) coverage.Add(new("VISIBILITY", "Partial", "Some visibility values could not be resolved."));
        var textChecked = false;
        DesignTextMeasurement? measurement = null;
        if (request.Mode == "rendered" && request.VariantId is null &&
            ResponsiveScreen.Select(screen, width)?.Id == calculated.ActiveBreakpointId && width == Math.Truncate(width) && height == Math.Truncate(height) && width >= 1 && height >= 1 && width <= 4096 && height <= 4096 && Math.Ceiling(width) * Math.Ceiling(height) <= 4 * 1024 * 1024)
        {
            var result = await render.InspectAsync(documentId, screen.Id, state.Revision, actor, request.Theme,
                (int)Math.Ceiling(width), (int)Math.Ceiling(height), ct);
            if (result.Code == "OK")
            {
                foreach (var family in (scope is null ? result.FontFamilies : []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                    issues.Add(new("EXTERNAL_FONT_UNAVAILABLE", "Warning", "Typography",
                        "External document font could not load; text using it falls back.", Evidence: new(FontFamily: family)));
                if (scope is not null) coverage.Add(new("EXTERNAL_FONT_UNAVAILABLE", "Partial", "Font diagnostics are document-wide; subtree attribution is unavailable."));
                var textMeasurements = result.TextMeasurements ?? [];
                textChecked = result.TextMeasurements is not null;
                if (request.NodeId is { } requestedNode) measurement = textMeasurements.FirstOrDefault(m => m.NodeId == requestedNode);
                if (textMeasurements.Any(m => m.Status != "Measured"))
                {
                    coverage.Add(new("TEXT_OVERFLOW", "Partial", "Clamp or transformed text is not measured."));
                    coverage.Add(new("TEXT_TRUNCATED", "Partial", "Clamp or transformed text is not measured."));
                }
                foreach (var m in textMeasurements.Where(m => m.Status == "Measured" &&
                    (m.ExtraWidth > 1 || m.ExtraHeight > 1) && Included(m.NodeId)))
                {
                    if (!authored.TryGetValue(m.NodeId, out var textNode) || textNode.Kind != "Text") continue;
                    issues.Add(new(m.Intentional ? "TEXT_TRUNCATED" : "TEXT_OVERFLOW",
                        m.Intentional ? "Suggestion" : "Warning", "Typography",
                        "Native browser scroll metrics exceed the text surface.", m.NodeId, textNode.Name,
                        Bounds: rows.GetValueOrDefault(m.NodeId)?.Box.Bounds,
                        Evidence: new(ExtraWidth: m.ExtraWidth, ExtraHeight: m.ExtraHeight, ContentWidth: m.ContentWidth, ContentHeight: m.ContentHeight)));
                }
            }
            else coverage.Add(new("EXTERNAL_FONT_UNAVAILABLE", "NotEvaluated", result.Code));
        }
        else coverage.Add(new("EXTERNAL_FONT_UNAVAILABLE", "NotEvaluated",
            request.Mode == "layout" ? "RenderedModeRequired" : "RenderContextOrPageUnsupported"));
        if (!textChecked)
        {
            coverage.Add(new("TEXT_OVERFLOW", "NotEvaluated", "Rendered plain text measurement required."));
            coverage.Add(new("TEXT_TRUNCATED", "NotEvaluated", "Native line clamp cannot be inferred from logical bounds."));
        }
        if (contrastSkipped > 0 || contrastChecked == 0)
            coverage.Add(new("LOW_TEXT_CONTRAST", contrastChecked == 0 ? "NotEvaluated" : "Partial",
                "Only plain text with a proven single paint branch and opaque solid background is evaluated; rich runs and complex compositing are excluded."));
        if (!await authorization.CanReadAsync(actor, documentId, ct)) return new("FORBIDDEN");

        var ordered = issues.OrderBy(i => Array.IndexOf(Severities, i.Severity))
            .ThenBy(i => i.Code, StringComparer.Ordinal).ThenBy(i => i.NodeId).ThenBy(i => i.Property, StringComparer.Ordinal)
            .ThenBy(i => i.ItemKey, StringComparer.Ordinal).ThenBy(i => i.Message, StringComparer.Ordinal).ToArray();
        var matches = ordered.Where(i => (request.Severity is null || request.Severity == i.Severity) &&
            (request.Category is null || request.Category == i.Category)).ToArray();
        var page = matches.Skip(request.Offset).Take(request.Limit).ToArray();
        return new("OK", new(documentId, state.Revision, screen.Id, request.Theme, width, height,
            calculated.ActiveBreakpointId, request.VariantId, request.Mode, coverage.Count == 0 ? "Complete" : "Partial",
            new(ordered.Count(i => i.Severity == "Error"), ordered.Count(i => i.Severity == "Warning"),
                ordered.Count(i => i.Severity == "Suggestion"), matches.Length), coverage, page,
            request.Offset, request.Limit, (long)request.Offset + page.Length < matches.Length, measurement));
    }

    private static double Contrast(NodeColorValue a, NodeColorValue b)
    {
        static double Linear(byte c)
        {
            var v = c / 255d;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        static double Luminance(NodeColorValue c) => 0.2126 * Linear(c.Red) + 0.7152 * Linear(c.Green) + 0.0722 * Linear(c.Blue);
        var x = Luminance(a); var y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
    private static bool WidthValid(double? value) => value is null || double.IsFinite(value.Value) && value is > 0 and <= 10000;
    private static string Hex(NodeColorValue color) => $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}{color.Alpha:X2}";
    private static bool Finite(LayoutRect r) => double.IsFinite(r.X) && double.IsFinite(r.Y) &&
        double.IsFinite(r.Width) && double.IsFinite(r.Height);
    private static DesignIssueEvidence? Outside(LayoutRect node, LayoutRect boundary, (bool X, bool Y) scroll)
    {
        if (!Finite(boundary)) return null;
        double? SignificantDistance(double value, bool skip) => !skip && value > Epsilon ? value : null;
        var l = SignificantDistance(boundary.X - node.X, scroll.X);
        var t = SignificantDistance(boundary.Y - node.Y, scroll.Y);
        var r = SignificantDistance(node.X + node.Width - boundary.X - boundary.Width, scroll.X);
        var b = SignificantDistance(node.Y + node.Height - boundary.Y - boundary.Height, scroll.Y);
        return l is null && t is null && r is null && b is null ? null : new(l, t, r, b);
    }
}
