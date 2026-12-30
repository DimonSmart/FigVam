using System.Collections.Immutable;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

internal static class DocumentPathConversion
{
    private const double Kappa = 0.5522847498307936;
    private static readonly string[] RadiusFields = ["cornerRadius", "radiusTopLeft", "radiusTopRight", "radiusBottomRight", "radiusBottomLeft"];

    internal static StructuralEditResult Apply(DocumentStructure document, INodeProfile profile, Guid id)
    {
        var node = document.Nodes.FirstOrDefault(n => n.Id == id);
        if (node is null) return new("NODE_NOT_FOUND");
        StructuralEditResult Incompatible(string reason) => new("PATH_CONVERSION_INCOMPATIBLE", Diagnostic:
            new("PATH_CONVERSION_INCOMPATIBLE", id, null, reason));
        if (node.Kind is not ("Frame" or "Ellipse" or "Line")) return new("UNSUPPORTED_NODE_KIND");
        if (node.ChildIds.Count != 0 || node.Repeater is not null || node.TabControl is not null || node.ControlTemplate is not null ||
            node.DataBindings.Count != 0 || node.PrototypeBindings.Count != 0 ||
            document.ComponentDefinitions.Any(d => d.RootNodeId == id || d.Bindings.Any(b => b.NodeId == id)) ||
            document.ComponentInstances.Any(i => i.NodeId == id))
            return Incompatible("Only a standalone decorative shape without children, template roles or dynamic bindings can be converted.");
        var overrides = document.Screens.SelectMany(s => s.Variants).SelectMany(v => v.Overrides).Where(o => o.NodeId == id).ToArray();
        NodePropertyValue? Value(string key) => node.Properties.GetValueOrDefault(key) ?? profile.GetProperty(node.Kind, key)?.DefaultValue;
        if (Value("widthMode") is NodeEnumValue { Value: "Content" } || Value("heightMode") is NodeEnumValue { Value: "Content" } ||
            overrides.Any(o => o.Property is "widthMode" or "heightMode" && o.Value is NodeEnumValue { Value: "Content" }))
            return Incompatible("Content-sized shapes cannot be converted without changing layout.");
        if (Value("shadow") is not null || overrides.Any(o => o.Property == "shadow"))
            return Incompatible("Remove the box shadow first; a Path uses a contour, not a rectangular shadow.");
        if (node.Kind == "Line" && (Value("startArrow") is NodeEnumValue { Value: not "None" } ||
            Value("endArrow") is NodeEnumValue { Value: not "None" } || overrides.Any(o => o.Property is "startArrow" or "endArrow" && o.Value is NodeEnumValue { Value: not "None" })))
            return Incompatible("Remove arrowheads before converting a line.");
        if (node.Kind == "Frame" && Value("layout") is NodeEnumValue { Value: not "Free" })
            return Incompatible("Only an empty free-layout Frame represents a rectangle.");
        if (overrides.Any(o => o.Property == "lineDirection" || RadiusFields.Contains(o.Property)))
            return Incompatible("Geometry-specific overrides must be removed before conversion.");

        // The destination has no corner-radius field, so do not silently sever a
        // rectangle's style-owned geometry or a token-controlled corner radius.
        if (node.Kind == "Frame")
        {
            var styles = new[] { Value("borderStyle") }.Concat(overrides.Where(o => o.Property == "borderStyle").Select(o => o.Value)).OfType<NodeStyleValue>();
            var resolver = new DesignStyleResolver(document, profile);
            if (styles.Any(s => Enum.GetValues<TokenTheme>().Any(t => resolver.Resolve(s.StyleId, t).Keys.Any(name => RadiusFields.Contains(name) || VisualNodeProfile.BorderSidePropertyNames.Contains(name)))))
                return Incompatible("The rectangle's style defines its radius or individual borders; detach it before conversion.");
        }
        bool IsGeometryProperty(string name) => RadiusFields.Contains(name) || name is "lineDirection" or "startArrow" or "endArrow";
        bool IsCommon(string name) => profile.GetProperty("Path", name) is not null;
        string? Map(string name) => IsCommon(name) ? name : node.Kind == "Line" ? name switch
        {
            "strokeColor" => "borderColor", "strokeWidth" => "borderWidth", _ => null
        } : null;
        bool Safe(string name, NodePropertyValue value) => Map(name) is not null || IsGeometryProperty(name) ||
            DocumentStructuralEquality.Equal(profile.GetProperty(node.Kind, name)?.DefaultValue, value);
        if (!node.Properties.All(p => Safe(p.Key, p.Value)) || overrides.Any(o => !Safe(o.Property, o.Value)))
            return Incompatible("Conversion would remove a non-default property.");

        NodePathValue geometry;
        if (node.Kind == "Ellipse") geometry = Ellipse();
        else if (node.Kind == "Line") geometry = Line((Value("lineDirection") as NodeEnumValue)?.Value);
        else
        {
            if (RadiusFields.Any(field => Value(field) is NodeTokenValue))
                return Incompatible("A token-driven corner radius cannot be flattened without losing its binding.");
            double Radius(string name) => (Value(name) as NodeNumberValue)?.Value ?? (Value("cornerRadius") as NodeNumberValue)?.Value ?? 0;
            var radii = RadiusFields.Skip(1).Select(Radius).ToArray();
            if (radii.All(r => r == 0)) geometry = Rectangle();
            else
            {
                if (Value("width") is not NodeNumberValue { Value: > 0 } width || Value("height") is not NodeNumberValue { Value: > 0 } height ||
                    Value("widthMode") is not NodeEnumValue { Value: "Fixed" } || Value("heightMode") is not NodeEnumValue { Value: "Fixed" } ||
                    Value("horizontalConstraint") is NodeEnumValue { Value: "Stretch" } || Value("verticalConstraint") is NodeEnumValue { Value: "Stretch" } ||
                    overrides.Any(o => o.Property is "width" or "height" or "widthMode" or "heightMode" or "horizontalConstraint" or "verticalConstraint"))
                    return Incompatible("Rounded rectangles require a fixed authored size; responsive radii cannot be flattened.");
                geometry = RoundedRectangle(width.Value, height.Value, radii);
            }
        }
        var properties = node.Properties.Where(p => Map(p.Key) is not null)
            .ToImmutableSortedDictionary(p => Map(p.Key)!, p => p.Value, StringComparer.Ordinal);
        // Persist source defaults that differ from Path's defaults; preserve
        // compatible explicit token/style references instead of baking colors.
        foreach (var name in new[] { "width", "height", "backgroundColor", "borderColor", "borderWidth", "borderPattern" })
        {
            var sourceName = node.Kind == "Line" ? name switch { "borderColor" => "strokeColor", "borderWidth" => "strokeWidth", _ => name } : name;
            if (properties.ContainsKey(name) || Value(sourceName) is not { } value ||
                (name is "borderWidth" or "borderColor" or "borderPattern") && Value("borderStyle") is NodeStyleValue style &&
                    Enum.GetValues<TokenTheme>().Any(theme => new DesignStyleResolver(document, profile).Resolve(style.StyleId, theme).ContainsKey(name))) continue;
            properties = properties.SetItem(name, value);
        }
        if (node.Kind == "Line") properties = properties.SetItem("backgroundColor", new NodeColorValue(0, 0, 0, 0));
        properties = properties.SetItem("pathData", geometry).SetItem("pathStrokeAlignment", new NodeEnumValue(node.Kind == "Line" ? "Center" : "Inside"));
        var converted = node with { Kind = "Path", Properties = properties };
        var candidate = document with
        {
            Nodes = document.Nodes.Select(n => n.Id == id ? converted : n).ToArray(),
            Screens = document.Screens.Select(screen => screen with
            {
                Variants = screen.Variants.Select(variant => variant with
                {
                    Overrides = variant.Overrides.Where(o => o.NodeId != id || Map(o.Property) is not null).Select(o =>
                        o.NodeId == id ? o with { Property = Map(o.Property)! } : o).ToArray()
                }).ToArray()
            }).ToArray()
        };
        var error = DocumentStructureValidator.Validate(candidate, profile).FirstOrDefault();
        return error is null ? new("ACCEPTED", candidate) : Incompatible("Conversion cannot preserve the document's dependencies: " + error.Message);
    }

    internal static NodePathValue Ellipse() => new(true,
    [
        new(0.5, 0, new(0.5 - Kappa / 2, 0), new(0.5 + Kappa / 2, 0), true),
        new(1, 0.5, new(1, 0.5 - Kappa / 2), new(1, 0.5 + Kappa / 2), true),
        new(0.5, 1, new(0.5 + Kappa / 2, 1), new(0.5 - Kappa / 2, 1), true),
        new(0, 0.5, new(0, 0.5 + Kappa / 2), new(0, 0.5 - Kappa / 2), true)
    ]);
    private static NodePathValue Rectangle() => new(true, [new(0, 0), new(1, 0), new(1, 1), new(0, 1)]);
    private static NodePathValue Line(string? direction) => new(false, direction switch
    {
        "Vertical" => [new(0.5, 0), new(0.5, 1)],
        "Descending" => [new(0, 0), new(1, 1)],
        "Ascending" => [new(0, 1), new(1, 0)],
        _ => [new(0, 0.5), new(1, 0.5)]
    });
    internal static NodePathValue RoundedRectangle(double width, double height, double[] radii)
    {
        var factor = Math.Min(1, Math.Min(Math.Min(width / (radii[0] + radii[1]), width / (radii[2] + radii[3])),
            Math.Min(height / (radii[0] + radii[3]), height / (radii[1] + radii[2]))));
        var x = radii.Select(r => r * factor / width).ToArray();
        var y = radii.Select(r => r * factor / height).ToArray();
        var points = new List<PathAnchor>();
        void Corner(int i, PathAnchor before, PathAnchor after)
        {
            if (radii[i] == 0) points.Add(before with { Outgoing = null });
            else { points.Add(before); points.Add(after); }
        }
        Corner(0, new(0, y[0], Outgoing: new(0, y[0] * (1 - Kappa))), new(x[0], 0, Incoming: new(x[0] * (1 - Kappa), 0)));
        Corner(1, new(1 - x[1], 0, Outgoing: new(1 - x[1] * (1 - Kappa), 0)), new(1, y[1], Incoming: new(1, y[1] * (1 - Kappa))));
        Corner(2, new(1, 1 - y[2], Outgoing: new(1, 1 - y[2] * (1 - Kappa))), new(1 - x[2], 1, Incoming: new(1 - x[2] * (1 - Kappa), 1)));
        Corner(3, new(x[3], 1, Outgoing: new(x[3] * (1 - Kappa), 1)), new(0, 1 - y[3], Incoming: new(0, 1 - y[3] * (1 - Kappa))));
        return new(true, points);
    }
}
