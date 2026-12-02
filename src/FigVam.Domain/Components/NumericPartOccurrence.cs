namespace FigVam.Domain.Components;

// Transient projection metadata, never serialized into the document.
public sealed record NumericPartOccurrence(Guid ControlId, string Role, double Value, double Minimum,
    double Maximum, double Step, string Placeholder, bool Enabled, bool Invalid, bool CanIncrement, bool CanDecrement)
{
    public Guid StateKey { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ControlEnabled { get; init; } = true;
}
