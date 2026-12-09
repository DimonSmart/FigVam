using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Domain.Components;

public sealed record TogglePartOccurrence(Guid ControlId, string Kind, string Text, string Group,
    bool Checked, bool Indeterminate, bool AllowIndeterminate, bool Enabled, bool Invalid,
    Guid StateKey, ControlVisualState State, bool Native)
{
    public static TogglePartOccurrence Create(NodeStructure owner, INodeProfile profile, string? value)
    {
        NodePropertyValue? Property(string name) => owner.Properties.GetValueOrDefault(name) ?? profile.GetProperty(owner.Kind, name)?.DefaultValue;
        bool Flag(string name) => Property(name) is NodeBooleanValue { Value: true };
        string Str(string name) => (Property(name) as NodeStringValue)?.Value ?? "";
        var tri = owner.Kind == "Checkbox" && Flag("allowIndeterminate");
        var mixed = tri && (value == "indeterminate" || value is null && Flag("indeterminate"));
        var selected = !mixed && (bool.TryParse(value, out var flag) ? flag : Flag("checked"));
        var enabled = Property("enabled") is not NodeBooleanValue { Value: false };
        return new(owner.Id, owner.Kind, Str("text"), Str("group"), selected, mixed, tri, enabled, Flag("invalid"),
            owner.Id, ControlVisualState.Default, false);
    }

    public ControlVisualState ResolveState(ControlVisualState transient)
    {
        var flags = Enabled ? transient & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused) : ControlVisualState.Disabled;
        if (Indeterminate) flags |= ControlVisualState.Indeterminate;
        else if (Checked) flags |= ControlVisualState.Selected;
        if (Invalid) flags |= ControlVisualState.Invalid;
        return flags;
    }

    public PreviewDemoValue CurrentValue() => Kind == "Checkbox"
        ? new PreviewCheckboxValue(Indeterminate ? null : Checked)
        : new PreviewBooleanValue(Checked);

    public IReadOnlyDictionary<string, ComponentValue> Context()
    {
        var values = new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
        {
            ["Text"] = new ComponentText(Text), ["Checked"] = new ComponentBool(Checked),
            ["Enabled"] = new ComponentBool(Enabled), ["Invalid"] = new ComponentBool(Invalid)
        };
        if (Kind == "Checkbox")
        {
            values["Indeterminate"] = new ComponentBool(Indeterminate);
            values["AllowIndeterminate"] = new ComponentBool(AllowIndeterminate);
        }
        if (Kind == "RadioButton") values["Group"] = new ComponentText(Group);
        return values;
    }
}
