using System.Text.Json;
using System.Globalization;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

public sealed record NodeDataBinding(Guid DatasetId, DataBinding Binding)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BindingMatch? Match { get; init; }
}
public sealed record NodeDataResult(NodePropertyValue? Value, DataDiagnostic? Diagnostic);

public static class NodeDataBindingEvaluator
{
    public const string ValueConventions = "DataBinding.expectedType describes the JSON shape: String for text or declared enum values; Number for numeric values; Boolean for flags; Object for {assetId: UUID}, {tokenId: UUID}, {styleId: UUID} or color channels {red, green, blue, alpha?} (0-255). Color also accepts String #RRGGBB[AA]. Use the target profile to determine compatible types and references. Invalid individual record values retain the template value.";
    public static DataDiagnostic? Validate(DocumentStructure document, NodeStructure node, string property, NodeDataBinding? binding, INodeProfile profile)
    {
        if (binding is null) return new("INVALID_DATA_BINDING", "A dataset and binding are required.");
        if (!document.Datasets.Any(d => d.Id == binding.DatasetId)) return new("DATASET_NOT_FOUND", "The referenced local dataset does not exist.");
        if (DataBindingEvaluator.Validate(binding.Binding) is { } error) return new("INVALID_DATA_BINDING", error.Message);
        if (document.ComponentDefinitions?.Any(d => d?.Bindings?.Any(b => b.NodeId == node.Id && b.Property == property) == true) == true)
            return new("INVALID_DATA_BINDING", "The property is already bound to a component parameter.");
        var definition = profile.GetProperty(node.Kind, property);
        if (definition is null) return new("UNSUPPORTED_PROPERTY", "The current profile does not support this node property.");
        var expected = ExpectedTypes(definition);
        if (expected.Count == 0) return new("INVALID_PROPERTY_TYPE", "This property does not support data bindings.");
        var output = binding.Binding.Operation switch { DataOperation.Count => DataExpectedType.Number,
            DataOperation.IsEmpty or DataOperation.IsPresent or DataOperation.IsNull => DataExpectedType.Boolean, _ => binding.Binding.ExpectedType };
        if (binding.Match is { } match)
        {
            var input = output switch { DataExpectedType.String => NodePropertyType.String,
                DataExpectedType.Number => NodePropertyType.Number, DataExpectedType.Boolean => NodePropertyType.Boolean,
                _ => (NodePropertyType?)null };
            return input is null ? new("INVALID_BINDING_MATCH", "Match requires a typed scalar source.")
                : match.Validate(document, profile, node.Kind, property, input.Value);
        }
        return !expected.Contains(output) ? new("INVALID_PROPERTY_TYPE", "Binding output type must match the target property type.") : null;
    }

    public static NodeDataResult Evaluate(DocumentStructure document, NodeStructure node, string property, NodeDataBinding binding, INodeProfile profile)
    {
        if (Validate(document, node, property, binding, profile) is { } error) return new(null, error);
        var fixture = document.Datasets.Single(d => d.Id == binding.DatasetId).FixtureJson;
        if (!DatasetValidator.IsValidFixture(fixture)) return new(null, new("DATA_INVALID_FIXTURE", "Fixture is invalid or exceeds its limits."));
        using var json = JsonDocument.Parse(fixture);
        return Evaluate(document, node, property, binding, profile, json.RootElement);
    }

    public static NodeDataResult Evaluate(DocumentStructure document, NodeStructure node, string property, NodeDataBinding binding,
        INodeProfile profile, JsonElement data)
    {
        if (Validate(document, node, property, binding, profile) is { } error) return new(null, error);
        return EvaluateValue(document, node.Kind, property, binding.Binding, profile, data, match: binding.Match);
    }

    // DataExpectedType describes JSON shape, not a second property type system.
    // The target profile determines how the JSON value is converted.
    public static IReadOnlyList<DataExpectedType> ExpectedTypes(NodePropertyDefinition definition)
    {
        IReadOnlyList<DataExpectedType> types = definition.Type switch
        {
            NodePropertyType.String or NodePropertyType.Enum => [DataExpectedType.String],
            NodePropertyType.Number => [DataExpectedType.Number],
            NodePropertyType.Boolean => [DataExpectedType.Boolean],
            NodePropertyType.Asset or NodePropertyType.TokenReference or NodePropertyType.StyleReference => [DataExpectedType.Object],
            NodePropertyType.Color => [DataExpectedType.String, DataExpectedType.Object],
            _ => []
        };
        if (definition.NumericFontWeight && !types.Contains(DataExpectedType.Number))
            types = [.. types, DataExpectedType.Number];
        if (definition.TokenType is not null && !types.Contains(DataExpectedType.Object))
            types = [.. types, DataExpectedType.Object];
        return types;
    }

    internal static NodeDataResult EvaluateValue(DocumentStructure document, string kind, string property,
        DataBinding binding, INodeProfile profile, JsonElement data, DesignTokenResolver? tokens = null, BindingMatch? match = null)
    {
        var result = DataBindingEvaluator.Evaluate(data, binding);
        if (result.Diagnostic is { } diagnostic)
            return new(null, new("DATA_" + diagnostic.Code.Replace('-', '_').ToUpperInvariant(), diagnostic.Message));
        var definition = profile.GetProperty(kind, property);
        if (definition is null) return new(null, new("UNSUPPORTED_PROPERTY", "The current profile does not support this node property."));
        NodePropertyValue? value;
        if (match is not null)
        {
            var source = ToPropertyValue(result.Value!.Value);
            if (source is null) return new(null, new("INVALID_BINDING_MATCH", "Match source must be scalar."));
            value = match.Resolve(source);
            if (value is null && !definition.Required) return new(null, null);
        }
        else value = ConvertValue(definition, result.Value!.Value);
        if (NodePropertyValidator.Validate(profile, kind, property, value) is { } invalid)
            return new(null, new(invalid.Code, invalid.Reason));
        if (value is NodeAssetValue or NodeTokenValue or NodeStyleValue &&
            NodePropertyValidator.ValidateReference(document, tokens ?? new DesignTokenResolver(document.Tokens),
                definition, property, value!) is { } referenceError)
            return new(null, new(referenceError.Code, referenceError.Reason));
        return new(value, null);
    }

    internal static NodePropertyValue? ConvertValue(NodePropertyDefinition definition, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (definition.TokenType is not null && ReadId(value, "tokenId") is Guid token)
                return new NodeTokenValue(token);
            return definition.Type switch
            {
                NodePropertyType.Asset when ReadId(value, "assetId") is Guid asset => new NodeAssetValue(asset),
                NodePropertyType.StyleReference when ReadId(value, "styleId") is Guid style => new NodeStyleValue(style),
                NodePropertyType.Color when ReadChannel(value, "red", out var red) &&
                    ReadChannel(value, "green", out var green) && ReadChannel(value, "blue", out var blue) &&
                    (!value.TryGetProperty("alpha", out _) || ReadChannel(value, "alpha", out _))
                    => new NodeColorValue(red, green, blue, value.TryGetProperty("alpha", out var alpha) ? alpha.GetByte() : (byte)255),
                _ => null
            };
        }
        if (definition.Type == NodePropertyType.Enum && value.ValueKind == JsonValueKind.String)
            return new NodeEnumValue(value.GetString()!);
        if (definition.Type == NodePropertyType.Color && value.ValueKind == JsonValueKind.String)
            return ParseColor(value.GetString()!);
        return ToPropertyValue(value);
    }

    private static Guid? ReadId(JsonElement value, string name) =>
        value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String && item.TryGetGuid(out var id) ? id : null;

    private static bool ReadChannel(JsonElement value, string name, out byte channel)
    {
        channel = 0;
        return value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetByte(out channel);
    }

    private static NodeColorValue? ParseColor(string text)
    {
        if (text.Length is not (7 or 9) || text[0] != '#') return null;
        if (!byte.TryParse(text.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var red) ||
            !byte.TryParse(text.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var green) ||
            !byte.TryParse(text.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var blue)) return null;
        byte alpha = 255;
        if (text.Length == 9 && !byte.TryParse(text.AsSpan(7, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out alpha)) return null;
        return new(red, green, blue, alpha);
    }

    public static NodePropertyValue? ToPropertyValue(JsonElement value) => value.ValueKind switch {
            JsonValueKind.String => new NodeStringValue(value.GetString()!),
            JsonValueKind.Number when value.TryGetDouble(out var number) => new NodeNumberValue(number),
            JsonValueKind.True => new NodeBooleanValue(true), JsonValueKind.False => new NodeBooleanValue(false), _ => null };

}
