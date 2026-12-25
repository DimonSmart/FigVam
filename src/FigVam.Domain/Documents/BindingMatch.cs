using System.Collections.Immutable;
using System.Text.Json.Serialization;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

// A binding's source is read first. Match converts its typed scalar into a target value.
// A null result is intentional absence, not failure; failure is reported separately.
public sealed record BindingMatchCase(NodePropertyValue When, NodePropertyValue? Value);
public sealed record BindingMatch(ImmutableArray<BindingMatchCase> Cases, [property: JsonRequired] NodePropertyValue? Otherwise)
{
    public const int MaxCases = 64;

    public NodePropertyValue? Resolve(NodePropertyValue source)
    {
        var key = source is NodeEnumValue e ? new NodeStringValue(e.Value) : source;
        foreach (var item in Cases)
            if (Equals(item.When, key)) return item.Value;
        return Otherwise;
    }

    [JsonIgnore]
    public IEnumerable<NodePropertyValue> Values => Cases.IsDefault ? [] : Cases.Where(c => c is not null).Select(c => c.Value).Append(Otherwise).OfType<NodePropertyValue>();

    internal DataDiagnostic? Validate(DocumentStructure document, INodeProfile profile, string kind, string property,
        NodePropertyType input, IReadOnlyList<string>? enumValues = null)
    {
        var target = profile.GetProperty(kind, property);
        if (target is null) return new("UNSUPPORTED_PROPERTY", "Match target property is unsupported.");
        if (Cases.IsDefault || Cases.Length is < 1 or > MaxCases)
            return new("INVALID_BINDING_MATCH", $"Match requires 1–{MaxCases} cases.");
        var seen = new HashSet<NodePropertyValue>();
        bool IsKey(NodePropertyValue? value) => (input, value) switch
        {
            (NodePropertyType.String or NodePropertyType.Enum, NodeStringValue { Value: not null } s) =>
                s.Value.Length <= 4096 && (enumValues is null || enumValues.Contains(s.Value, StringComparer.Ordinal)),
            (NodePropertyType.Number, NodeNumberValue n) => double.IsFinite(n.Value),
            (NodePropertyType.Boolean, NodeBooleanValue) => true,
            _ => false
        };
        foreach (var item in Cases)
            if (item is null || !IsKey(item.When) || !seen.Add(item.When))
                return new("INVALID_BINDING_MATCH", "Match cases require distinct keys compatible with the source type.");
        var tokens = new DesignTokenResolver(document.Tokens);
        foreach (var value in Cases.Select(c => c.Value).Append(Otherwise))
        {
            if (value is null)
            {
                if (target.Required) return new("INVALID_BINDING_MATCH", "A required property cannot be cleared.");
                continue;
            }
            // Only immutable scalar and reference values are admitted to a match table.
            if (value is not (NodeStringValue or NodeNumberValue or NodeBooleanValue or NodeEnumValue or NodeAssetValue or NodeColorValue or NodeTokenValue or NodeStyleValue))
                return new("INVALID_BINDING_MATCH", "Match results must be scalar values or resource references.");
            if (NodePropertyValidator.Validate(profile, kind, property, value) is { } error)
                return new(error.Code, error.Reason);
            if (NodePropertyValidator.ValidateReference(document, tokens, target, property, value) is { } reference)
                return new(reference.Code, reference.Reason);
        }
        return null;
    }

    public static ImmutableSortedDictionary<string, NodePropertyValue> Apply(
        ImmutableSortedDictionary<string, NodePropertyValue> properties, string property, NodePropertyValue? value)
        => value is null ? properties.Remove(property) : properties.SetItem(property, value);
}
