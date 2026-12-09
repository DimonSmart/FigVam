using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Domain.Components;

public sealed record RangePartOccurrence(Guid ControlId, string Kind, double Value, double Minimum, double Maximum,
    double Step, double NormalizedValue, string Orientation, bool Enabled, bool Invalid, bool Indeterminate,
    Guid StateKey, ControlVisualState State, bool Native)
{
    public Guid? ReferenceId { get; init; }
    public Guid? ThumbId { get; init; }

    public static double Normalize(double value, double minimum, double maximum) =>
        !double.IsFinite(value) || !double.IsFinite(minimum) || !double.IsFinite(maximum) || maximum <= minimum
            ? 0 : Math.Clamp((value - minimum) / (maximum - minimum), 0, 1);

    public static RangePartOccurrence Create(NodeStructure owner, INodeProfile profile, double? value)
    {
        NodePropertyValue? Property(string name) => owner.Properties.GetValueOrDefault(name) ?? profile.GetProperty(owner.Kind, name)?.DefaultValue;
        double Number(string name) => (Property(name) as NodeNumberValue)?.Value ?? 0;
        bool Flag(string name) => Property(name) is NodeBooleanValue { Value: true };
        var current = value ?? Number("value");
        var minimum = Number("minimum");
        var maximum = Number("maximum");
        var slider = owner.Kind == "Slider";
        return new(owner.Id, owner.Kind, current, minimum, maximum, Number("step"), Normalize(current, minimum, maximum),
            Property("orientation") is NodeEnumValue { Value: "Vertical" } ? "Vertical" : "Horizontal",
            slider && Property("enabled") is not NodeBooleanValue { Value: false }, Flag("invalid"),
            !slider && Flag("indeterminate"), owner.Id, ControlVisualState.Default, false);
    }

    public ControlVisualState ResolveState(ControlVisualState transient)
    {
        var state = Kind == "Slider"
            ? Enabled ? transient & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused) : ControlVisualState.Disabled
            : Indeterminate ? ControlVisualState.Indeterminate : ControlVisualState.Default;
        return Invalid ? state | ControlVisualState.Invalid : state;
    }

    public IReadOnlyDictionary<string, ComponentValue> Context()
    {
        var values = new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
        {
            ["Value"] = new ComponentNumber(Value), ["Minimum"] = new ComponentNumber(Minimum),
            ["Maximum"] = new ComponentNumber(Maximum), ["NormalizedValue"] = new ComponentNumber(NormalizedValue),
            ["Invalid"] = new ComponentBool(Invalid)
        };
        if (Kind == "Slider")
        {
            values["Step"] = new ComponentNumber(Step);
            values["Orientation"] = new ComponentText(Orientation);
            values["Enabled"] = new ComponentBool(Enabled);
        }
        else values["Indeterminate"] = new ComponentBool(Indeterminate);
        return values;
    }
}
