namespace FigVam.Domain.Components;

// Semantic occurrence address. Only transient flags are caller-controlled;
// functional Selected, Disabled and Invalid are resolved by the control.
public sealed record ControlPartStateOverride(Guid NodeId, string? Role = null, string State = "", Guid? TabId = null)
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

    // Address semantics are checked against the effective projected control.
    public bool IsValid() => NodeId != Guid.Empty && Role?.Length is not > 32 &&
        TabId != Guid.Empty && TryFlags(out _);

    public bool MatchesRole(ControlTemplateContract contract, string role) =>
        (Role ?? contract.PrimaryVisualRole) == role;

    // The current contracts have a single possible implicit role. Preserve
    // Default, since it shadows a legacy state for the same surface.
    public static IReadOnlyList<ControlPartStateOverride>? CacheStates(IReadOnlyList<ControlPartStateOverride>? states)
    {
        if (states is not { Count: > 0 }) return null;
        var primaryRoles = ControlTemplateContracts.All.Select(c => c.PrimaryVisualRole)
            .OfType<string>().Distinct().ToArray();
        var primary = primaryRoles.Length == 1 ? primaryRoles[0] : null;
        return states.Select(s => s with { Role = s.Role ?? primary, State = s.Flags.ToString() })
            .Reverse().DistinctBy(s => (s.NodeId, s.Role, s.TabId)).Reverse()
            // Header source and occurrence IDs may alias. Keep their relative order.
            .OrderBy(s => s.NodeId).ThenBy(s => s.Role, StringComparer.Ordinal).ToArray();
    }

    public static bool ValidList(IReadOnlyList<ControlPartStateOverride>? states) =>
        states is null || states.Count <= 128 && states.All(s => s is not null && s.IsValid());
}
