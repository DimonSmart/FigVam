using FigVam.Domain.Components;

namespace FigVam.Domain.Documents;

// Runtime context is a value derived from the owning control, not a document node.
public static class NumericInputTemplateContext
{
    public static IReadOnlyDictionary<string, ComponentValue> Create(double value, double minimum,
        double maximum, double step, string placeholder, bool enabled, bool invalid) =>
        new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
        {
            ["Value"] = new ComponentNumber(value),
            ["Minimum"] = new ComponentNumber(minimum),
            ["Maximum"] = new ComponentNumber(maximum),
            ["Step"] = new ComponentNumber(step),
            ["Placeholder"] = new ComponentText(placeholder),
            ["Enabled"] = new ComponentBool(enabled),
            ["CanIncrement"] = new ComponentBool(enabled && value < maximum),
            ["CanDecrement"] = new ComponentBool(enabled && value > minimum),
            ["Invalid"] = new ComponentBool(invalid)
        };

    public static ControlVisualState PartState(string role, ControlVisualState state,
        double value, double minimum, double maximum, bool enabled, bool invalid)
    {
        if (!enabled || (role == "Increment" && value >= maximum) ||
            (role == "Decrement" && value <= minimum))
            state |= ControlVisualState.Disabled;
        if (invalid && role == "ValueEditor") state |= ControlVisualState.Invalid;
        return state;
    }
}
