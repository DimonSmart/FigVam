using FigVam.Domain.Components;
using FigVam.Domain.Preview;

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
            ["CanIncrement"] = new ComponentBool(enabled && TryStep(value, minimum, maximum, step, 1) is not null),
            ["CanDecrement"] = new ComponentBool(enabled && TryStep(value, minimum, maximum, step, -1) is not null),
            ["Invalid"] = new ComponentBool(invalid)
        };

    public static ControlVisualState PartState(string role, ControlVisualState state,
        double value, double minimum, double maximum, bool enabled, bool invalid, double step = 1)
    {
        if (!enabled || (role == "Increment" && TryStep(value, minimum, maximum, step, 1) is null) ||
            (role == "Decrement" && TryStep(value, minimum, maximum, step, -1) is null))
            state |= ControlVisualState.Disabled;
        if (invalid && role == "ValueEditor") state |= ControlVisualState.Invalid;
        return state;
    }

    public static double? TryStep(double value, double minimum, double maximum, double step, int direction)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!double.IsFinite(value) || !double.IsFinite(minimum) || !double.IsFinite(maximum) ||
            !double.IsFinite(step) || minimum >= maximum || step <= 0) return null;
        var quotient = (value - minimum) / step;
        var nearest = Math.Round(quotient);
        if (Math.Abs(quotient - nearest) <= 1e-9 * Math.Max(1, Math.Abs(quotient))) quotient = nearest;
        var next = minimum + (direction > 0 ? Math.Floor(quotient) + 1 : Math.Ceiling(quotient) - 1) * step;
        // Correct only floating-point roundoff at a bound, not a genuine off-step endpoint.
        if (next > maximum && next - maximum <= 1e-12 * step) next = maximum;
        if (next < minimum && minimum - next <= 1e-12 * step) next = minimum;
        if (direction > 0 ? next <= value : next >= value) return null;
        try
        {
            return (PreviewDemoValues.Parse(PreviewValueKind.Number,
                PreviewDemoValues.Serialize(new PreviewNumberValue(next)),
                new PreviewValueConstraint(false, Minimum: minimum, Maximum: maximum, Step: step)) as PreviewNumberValue)?.Value;
        }
        catch (InvalidOperationException) { return null; }
    }
}
