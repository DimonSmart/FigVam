using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

public sealed record ScreenPropertyOverride(Guid NodeId, string Property, NodePropertyValue Value);
// An absent range is an ordinary (explicitly selected) variant. A range is a
// separate responsive override layer, stored with the same typed differences.
public sealed record ViewportWidthRange(double? MinWidth = null, double? MaxWidth = null)
{
    public bool Contains(double width) => width >= (MinWidth ?? 0) && width < (MaxWidth ?? double.PositiveInfinity);
    public bool IsValid() => (MinWidth is null || double.IsFinite(MinWidth.Value) && MinWidth >= 0)
        && (MaxWidth is null || double.IsFinite(MaxWidth.Value) && MaxWidth > (MinWidth ?? 0));
}

public sealed record ScreenVariant(Guid Id, string Name, IReadOnlyList<ScreenPropertyOverride> Overrides)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ViewportWidthRange? WidthRange { get; init; }
}

public static class ResponsiveScreen
{
    public static ScreenVariant? Select(ScreenStructure screen, double width) =>
        screen.Variants.FirstOrDefault(v => v.WidthRange?.Contains(width) == true);

    public static IReadOnlyList<ScreenPropertyOverride> Merge(ScreenVariant? variant, ScreenVariant? breakpoint)
    {
        if (breakpoint is null) return variant?.Overrides ?? [];
        if (variant is null) return breakpoint.Overrides;
        // Last layer wins, retaining one canonical override per node/property.
        return variant.Overrides.Concat(breakpoint.Overrides).GroupBy(o => (o.NodeId, o.Property))
            .Select(g => g.Last()).ToArray();
    }
}

public static class ScreenVariantEditor
{
    public static DocumentStructure Remove(DocumentStructure document, Guid screenId, Guid variantId) =>
        document with { Screens = document.Screens.Select(s => s.Id != screenId ? s : s with
            { Variants = s.Variants.Where(v => v.Id != variantId).ToArray() }).ToArray() };
    public static NodePropertyValue? ResolveProperty(ScreenVariant variant, NodeStructure node, string property)
        => variant.Overrides.FirstOrDefault(o => o.NodeId == node.Id && o.Property == property)?.Value
            ?? node.Properties.GetValueOrDefault(property);

    public static DocumentStructure Set(DocumentStructure document, Guid screenId, ScreenVariant variant)
        => document with { Screens = document.Screens.Select(s => s.Id != screenId ? s : s with {
            Variants = s.Variants.Any(v => v.Id == variant.Id)
                ? s.Variants.Select(v => v.Id == variant.Id ? variant : v).ToArray() : [.. s.Variants, variant] }).ToArray() };
}

public static class ScreenVariantValidator
{
    public static IReadOnlyList<StructureError> Validate(DocumentStructure document, ScreenStructure screen, INodeProfile profile) =>
        Validate(document, screen, profile, new DesignTokenResolver(document.Tokens),
            document.Nodes.DistinctBy(node => node.Id).ToDictionary(node => node.Id));

    internal static IReadOnlyList<StructureError> Validate(DocumentStructure document, ScreenStructure screen, INodeProfile profile,
        DesignTokenResolver tokens, IReadOnlyDictionary<Guid, NodeStructure> nodes)
    {
        var errors = new List<StructureError>();
        var reachable = new HashSet<Guid>();
        var pending = new Stack<Guid>(screen.ChildIds);
        while (pending.TryPop(out var id))
            if (reachable.Add(id) && nodes.TryGetValue(id, out var node)) foreach (var child in node.ChildIds) pending.Push(child);
        if (screen.Variants.Count > 1000) errors.Add(new("INVALID_SCREEN_VARIANT", screen.Id, null, "At most 1000 variants per screen are allowed."));
        var ranges = screen.Variants.Where(v => v?.WidthRange is not null).OrderBy(v => v.WidthRange!.MinWidth ?? 0).ToArray();
        if (ranges.Length > 32) errors.Add(new("INVALID_BREAKPOINT", screen.Id, null, "At most 32 breakpoints per screen."));
        for (var i = 0; i < ranges.Length; i++)
        {
            var range = ranges[i].WidthRange!;
            if (!range.IsValid())
                errors.Add(new("INVALID_BREAKPOINT", ranges[i].Id, null, "Width range must be finite, nonnegative and increasing."));
            else if (i > 0 && (ranges[i - 1].WidthRange!.MaxWidth ?? double.PositiveInfinity) > (range.MinWidth ?? 0))
                errors.Add(new("OVERLAPPING_BREAKPOINTS", ranges[i].Id, ranges[i - 1].Id, "Width ranges must not overlap."));
        }
        foreach (var variant in screen.Variants)
        {
            if (variant is null || string.IsNullOrWhiteSpace(variant.Name) || !NodeMetadataValidator.IsValidName(variant.Name) || variant.Overrides is null || variant.Overrides.Count > 10000)
            { errors.Add(new("INVALID_SCREEN_VARIANT", screen.Id, null, "A bounded variant with a nonblank name and overrides is required.")); continue; }
            var targets = new HashSet<(Guid, string)>();
            foreach (var item in variant.Overrides)
            {
                if (item is null) { errors.Add(new("INVALID_SCREEN_VARIANT", variant.Id, null, "An override is required.")); continue; }
                if (!targets.Add((item.NodeId, item.Property))) errors.Add(new("INVALID_SCREEN_VARIANT", variant.Id, item.NodeId, "Duplicate property override.", item.Property));
                if (!reachable.Contains(item.NodeId) || !nodes.TryGetValue(item.NodeId, out var node))
                { errors.Add(new("INVALID_VARIANT_NODE", variant.Id, item.NodeId, "Override node must belong to the variant screen.", item.Property)); continue; }
                if (variant.WidthRange is not null && profile.SupportsDemoValue(node.Kind) &&
                    item.Property is "value" or "checked" or "indeterminate" or "allowIndeterminate" or "group" or
                    "minimum" or "maximum" or "step" or "minimumDate" or "maximumDate" or "minimumTime" or "maximumTime" or
                    "options" or "allowEmpty" or "allowCustom" or "inputType" or "validationPattern")
                {
                    errors.Add(new("INVALID_BREAKPOINT_PROPERTY", variant.Id, node.Id,
                        "Responsive overrides change presentation, not shared control values or their validation contract.", item.Property));
                    continue;
                }
                if (NodePropertyValidator.Validate(profile, node.Kind, item.Property, item.Value) is { } invalid)
                    errors.Add(new(invalid.Code, variant.Id, item.NodeId, invalid.Reason, item.Property));
                else if (NodePropertyValidator.ValidateReference(document, tokens, profile.GetProperty(node.Kind, item.Property), item.Property, item.Value) is { } reference)
                    errors.Add(new(reference.Code, variant.Id, reference.Id, reference.Reason, item.Property));
            }
            foreach (var id in reachable)
                if (nodes.TryGetValue(id, out var node) &&
                    VisualNodeProfile.ValidateControlCombination(profile, node, variant.Overrides) is { } invalid)
                    errors.Add(new(invalid.Code, variant.Id, id, invalid.Reason, invalid.Property));
        }
        if (errors.Count == 0)
        {
            foreach (var range in ranges)
            {
                var affected = range.Overrides.GroupBy(o => o.NodeId).ToDictionary(g => g.Key, g => g.ToArray());
                foreach (var ordinary in screen.Variants.Where(v => v.WidthRange is null))
                foreach (var group in ordinary.Overrides.GroupBy(o => o.NodeId))
                    if (affected.TryGetValue(group.Key, out var fields) && nodes.TryGetValue(group.Key, out var node) &&
                        VisualNodeProfile.ValidateControlCombination(profile, node, group.Concat(fields).ToArray()) is { } invalid)
                        errors.Add(new(invalid.Code, range.Id, node.Id, invalid.Reason, invalid.Property));
            }
        }
        return errors;
    }
}
