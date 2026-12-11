namespace FigVam.Domain.Components;

// Semantic occurrence address. Only transient flags are caller-controlled;
// functional Selected, Disabled and Invalid are resolved by the control.
public sealed record ControlPartStateOverride(Guid NodeId, string? Role = null, string State = "", Guid? TabId = null, string? PartKey = null, Guid? SurfaceId = null)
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
        TabId != Guid.Empty && PartKey?.Length is not > 256 && (PartKey is null || TabId is null && PartKey.Length > 0) && TryFlags(out _);

    public static IReadOnlyList<ControlPartStateOverride>? ForSurface(IReadOnlyList<ControlPartStateOverride>? states, Guid surfaceId)
        => states?.Where(s => s.SurfaceId is null || s.SurfaceId == surfaceId).ToArray();

    public bool MatchesRole(ControlTemplateContract contract, string role) =>
        (Role ?? contract.PrimaryVisualRole) == role;

    // Resolve only known authored owners. Derived occurrences may alias another
    // address, so preserve the order of unresolved requests. Default shadows legacy state.
    public static IReadOnlyList<ControlPartStateOverride>? CacheStates(IReadOnlyList<ControlPartStateOverride>? states,
        Func<Guid, string?>? primaryRole = null)
    {
        if (states is not { Count: > 0 }) return null;
        var normalized = states.Select(s => s with { Role = s.Role ?? primaryRole?.Invoke(s.NodeId), State = s.Flags.ToString() }).ToArray();
        // Keep unresolved aliases in order, even when an address occurs twice.
        return normalized.Any(s => s.Role is null || s.TabId is not null || s.Role == "Header")
            ? normalized
            : normalized.Reverse().DistinctBy(s => (s.NodeId, s.Role, s.TabId, s.PartKey, s.SurfaceId)).Reverse()
                .OrderBy(s => s.SurfaceId).ThenBy(s => s.NodeId).ThenBy(s => s.Role, StringComparer.Ordinal).ThenBy(s => s.PartKey, StringComparer.Ordinal).ToArray();
    }

    public static bool ValidList(IReadOnlyList<ControlPartStateOverride>? states) =>
        states is null || states.Count <= 128 && states.All(s => s is not null && s.IsValid());
}
