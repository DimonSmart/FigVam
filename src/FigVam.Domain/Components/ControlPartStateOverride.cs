namespace FigVam.Domain.Components;

// Semantic occurrence address. Only transient flags are caller-controlled;
// functional Selected, Disabled and Invalid are resolved by the control.
public sealed record ControlPartStateOverride(Guid NodeId, string Role, string State, Guid? TabId = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ControlVisualState Flags => TryFlags(out var flags) ? flags : throw new InvalidOperationException("Unsupported transient state.");

    public bool TryFlags(out ControlVisualState flags)
    {
        flags = ControlVisualState.Default;
        if (string.IsNullOrEmpty(State)) return false;
        foreach (var name in State.Split(',', StringSplitOptions.TrimEntries))
        {
            switch (name)
            {
                case "Default": break;
                case "Hover": flags |= ControlVisualState.Hover; break;
                case "Pressed": flags |= ControlVisualState.Pressed; break;
                case "Focused": flags |= ControlVisualState.Focused; break;
                default: return false;
            }
        }
        return true;
    }

    public bool IsValid() => NodeId != Guid.Empty &&
        (Role == "Header" ? TabId is Guid tab && tab != Guid.Empty :
            Role is "Increment" or "Decrement" or "ValueEditor" or "ClickSurface" && TabId is null) &&
        TryFlags(out _);

    public static bool ValidList(IReadOnlyList<ControlPartStateOverride>? states) =>
        states is null || states.Count <= 128 && states.All(s => s is not null && s.IsValid());
}
