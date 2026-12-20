using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

// Value is a display value; the functional author default never enters render DTOs.
public sealed record TextInputPartOccurrence(Guid ControlId, string Role, string Value, string Placeholder,
    bool HasValue, bool Enabled, bool Invalid, bool Multiline, bool IsPassword,
    Guid StateKey, ControlVisualState State, bool Native)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string AuthorValue { get; init; } = "";

    public static TextInputPartOccurrence Create(NodeStructure owner, INodeProfile profile, string? value)
    {
        NodePropertyValue? Property(string name) => owner.Properties.GetValueOrDefault(name) ?? profile.GetProperty(owner.Kind, name)?.DefaultValue;
        bool Flag(string name) => Property(name) is NodeBooleanValue { Value: true };
        string Str(string name) => (Property(name) as NodeStringValue)?.Value ?? "";
        var initial = Str("value");
        var current = value ?? initial;
        var password = Property("inputType") is NodeEnumValue { Value: "Password" };
        // An untouched empty field starts neutral. Clearing a field is an explicit value.
        var pattern = Str("validationPattern");
        var invalid = Flag("invalid") || (!password && pattern.Length != 0 &&
            (value is not null || initial.Length != 0) && !TextInputValidation.Matches(pattern, current));
        return new(owner.Id, "InputEditor", password ? new string('•', current.Length) : current, Str("placeholder"),
            current.Length != 0, Property("enabled") is not NodeBooleanValue { Value: false }, invalid,
            !password && Flag("multiline"), password, owner.Id, ControlVisualState.Default, false) { AuthorValue = initial };
    }

    public ControlVisualState ResolveState(ControlVisualState transient)
    {
        var state = Enabled ? transient & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused) : ControlVisualState.Disabled;
        if (HasValue) state |= ControlVisualState.HasValue;
        if (Invalid) state |= ControlVisualState.Invalid;
        return state;
    }

    public IReadOnlyDictionary<string, ComponentValue> Context() => new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
    {
        ["Value"] = new ComponentText(IsPassword ? "" : Value), ["Placeholder"] = new ComponentText(Placeholder),
        ["HasValue"] = new ComponentBool(HasValue), ["Enabled"] = new ComponentBool(Enabled), ["Invalid"] = new ComponentBool(Invalid),
        ["Multiline"] = new ComponentBool(Multiline), ["IsPassword"] = new ComponentBool(IsPassword)
    };
}
