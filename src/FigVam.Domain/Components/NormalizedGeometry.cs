using FigVam.Domain.Documents;
using FigVam.Domain.Layout;

namespace FigVam.Domain.Components;

public enum NormalizedGeometryOperation { Position, Fill }
public enum NormalizedGeometryAxis { Horizontal, Vertical, Orientation }
public enum RangeTextFormat { Number, Percent }

public sealed record NormalizedGeometryBinding(string ContextField, Guid TargetNodeId, Guid ReferenceNodeId,
    NormalizedGeometryOperation Operation, NormalizedGeometryAxis Axis);
public sealed record RangeTextBinding(string ContextField, Guid TargetNodeId, RangeTextFormat Format);
public sealed record NormalizedGeometryOccurrence(Guid ReferenceId, Guid? ThumbId, double NormalizedValue,
    NormalizedGeometryOperation Operation, bool Vertical);

public static class NormalizedGeometry
{
    internal static IReadOnlyList<ComponentDiagnostic> Validate(ControlTemplateContract contract, ComponentDefinition definition,
        IReadOnlyDictionary<Guid, NodeStructure> nodes)
    {
        if (definition.ControlTemplate is not { } metadata) return [];
        var errors = new List<ComponentDiagnostic>();
        void Error(string code, Guid? target, string message) => errors.Add(new(code, definition.Id, target, message,
            code switch
            {
                "INVALID_EMPTY_LABEL" => "omitEmptyLabel",
                "INVALID_RANGE_TEXT_BINDING" => "textBindings",
                _ => "geometryBindings"
            }));
        var members = ComponentValidator.Descendants(nodes, definition.RootNodeId);
        if (metadata.OmitEmptyLabel)
        {
            var label = metadata.Roles.FirstOrDefault(p => p.Value == "Label").Key;
            if (!contract.SupportsOmitEmptyLabel || label == Guid.Empty || label == definition.RootNodeId)
                Error("INVALID_EMPTY_LABEL", label, "OmitEmptyLabel requires a decorative Label with a Text context.");
            else
            {
                var subtree = ComponentValidator.Descendants(nodes, label);
                if (metadata.Roles.Keys.Any(id => id != label && subtree.Contains(id)) ||
                    definition.Slots.Any(s => subtree.Contains(s.ContainerNodeId)))
                    Error("INVALID_EMPTY_LABEL", label, "Omitting Label must not remove another role or content slot.");
            }
        }
        if (metadata.GeometryBindings is null || metadata.TextBindings is null)
        {
            Error("INVALID_NORMALIZED_GEOMETRY", null, "Geometry and text bindings must be arrays.");
            return errors;
        }
        if (contract.NormalizedGeometry is not { } capability)
        {
            if (metadata.GeometryBindings.Count != 0 || metadata.TextBindings.Count != 0)
                Error("INVALID_NORMALIZED_GEOMETRY", null, "Only range templates support normalized bindings.");
            return errors;
        }
        var slider = contract.ControlKind == "Slider";
        var surface = metadata.Roles.FirstOrDefault(p => p.Value == "SliderSurface").Key;
        var thumb = metadata.Roles.FirstOrDefault(p => p.Value == "Thumb").Key;
        var targets = new HashSet<Guid>();
        var references = metadata.GeometryBindings.Select(b => b.ReferenceNodeId).ToHashSet();
        var parents = nodes.Values.SelectMany(n => n.ChildIds.Select(c => (Child: c, Parent: n)))
            .GroupBy(p => p.Child).ToDictionary(g => g.Key, g => g.First().Parent);
        foreach (var binding in metadata.GeometryBindings)
        {
            if (binding.ContextField != capability.ContextField || !capability.Axes.Contains(binding.Axis) || !capability.Targets.Values.Contains(binding.Operation) ||
                !members.Contains(binding.TargetNodeId) || !members.Contains(binding.ReferenceNodeId) ||
                binding.TargetNodeId == binding.ReferenceNodeId || !targets.Add(binding.TargetNodeId) ||
                references.Contains(binding.TargetNodeId) || !nodes.TryGetValue(binding.TargetNodeId, out var target) ||
                !nodes.TryGetValue(binding.ReferenceNodeId, out var reference))
            {
                Error("INVALID_NORMALIZED_GEOMETRY", binding.TargetNodeId, "A unique decorative target and a distinct stable reference in the component are required.");
                continue;
            }
            var role = metadata.Roles.GetValueOrDefault(target.Id);
            var referenceRole = metadata.Roles.GetValueOrDefault(reference.Id);
            var axes = binding.Axis == NormalizedGeometryAxis.Orientation && slider ? new[] { "width", "height" } :
                new[] { binding.Axis == NormalizedGeometryAxis.Vertical ? "height" : "width" };
            if (role is null || !capability.Targets.TryGetValue(role, out var operation) || operation != binding.Operation ||
                !(referenceRole is not null && capability.ReferenceRoles.Contains(referenceRole) ||
                    capability.AllowRootReference && reference.Id == definition.RootNodeId) ||
                slider && (surface == Guid.Empty || !ComponentValidator.Descendants(nodes, surface).Contains(reference.Id)) ||
                ComponentValidator.Descendants(nodes, target.Id).Contains(reference.Id) ||
                target.ChildIds.Count != 0 ||
                parents.TryGetValue(target.Id, out var parent) &&
                    parent.Properties.GetValueOrDefault("layout") is NodeEnumValue flow && flow.Value != "Free" &&
                    target.Properties.GetValueOrDefault("positionMode") is not NodeEnumValue { Value: "Absolute" })
                Error("INVALID_NORMALIZED_GEOMETRY", target.Id, "Geometry must target the matching decorative leaf in a free or absolute layout and use a valid range reference.");
            foreach (var axis in axes)
            {
                // A reference or its ancestors cannot derive the length of the range from a moving/filling target.
                for (NodeStructure? n = reference; n is not null;)
                {
                    if (n.Properties.GetValueOrDefault(axis + "Mode") is NodeEnumValue { Value: "Content" })
                        Error("NORMALIZED_GEOMETRY_CYCLE", target.Id, "The reference may not depend on content sizing on the range axis.");
                    if (n.Id == definition.RootNodeId || !parents.TryGetValue(n.Id, out var next)) break;
                    n = next;
                }
                if (definition.Bindings.Any(b => b.NodeId == target.Id && (b.Property == axis || b.Property == (axis == "width" ? "x" : "y"))))
                    Error("NORMALIZED_GEOMETRY_CONFLICT", target.Id, "The bound geometry conflicts with an ordinary component property binding.");
            }
        }
        if (slider && metadata.GeometryBindings.Select(b => (b.ReferenceNodeId, b.Axis)).Distinct().Count() > 1)
            Error("NORMALIZED_GEOMETRY_CONFLICT", thumb, "Thumb and FilledTrack must use the same reference and axis.");
        var textTargets = new HashSet<Guid>();
        foreach (var binding in metadata.TextBindings)
            if (!textTargets.Add(binding.TargetNodeId) || !members.Contains(binding.TargetNodeId) ||
                metadata.Roles.GetValueOrDefault(binding.TargetNodeId) != "ValueLabel" ||
                !nodes.TryGetValue(binding.TargetNodeId, out var label) || label.Kind != "Text" ||
                !capability.TextFormats.Contains(binding.Format) || binding.ContextField is not ("Value" or "NormalizedValue") ||
                binding.Format == RangeTextFormat.Percent && binding.ContextField != "NormalizedValue" ||
                definition.Bindings.Any(b => b.NodeId == binding.TargetNodeId && b.Property == "text"))
                Error("INVALID_RANGE_TEXT_BINDING", binding.TargetNodeId, "A unique Text ValueLabel requires a numeric field and compatible formatting without conflicting text bindings.");
        return errors;
    }

    public static string Format(double value, RangeTextFormat format) => format == RangeTextFormat.Percent
        ? Math.Round(value * 100, MidpointRounding.AwayFromZero).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%"
        : value.ToString("G", System.Globalization.CultureInfo.InvariantCulture);

    public static (double Start, double Length) Interval(LayoutRect reference, LayoutRect? thumb, bool vertical)
    {
        var length = Math.Max(0, vertical ? reference.Height : reference.Width);
        var inset = Math.Min(length / 2, Math.Max(0, thumb is LayoutRect t ? (vertical ? t.Height : t.Width) / 2 : 0));
        return ((vertical ? reference.Y : reference.X) + inset, Math.Max(0, length - 2 * inset));
    }

    public static LayoutRect Apply(LayoutRect target, LayoutRect reference, LayoutRect? thumb,
        double normalizedValue, NormalizedGeometryOperation operation, bool vertical)
    {
        var (start, length) = Interval(reference, thumb, vertical);
        var fraction = double.IsFinite(normalizedValue) ? Math.Clamp(normalizedValue, 0, 1) : 0;
        var coordinate = start + length * (vertical ? 1 - fraction : fraction);
        if (operation == NormalizedGeometryOperation.Position)
            return vertical ? target with { Y = coordinate - target.Height / 2 } : target with { X = coordinate - target.Width / 2 };
        return vertical ? target with { Y = coordinate, Height = length * fraction } : target with { X = start, Width = length * fraction };
    }
}
