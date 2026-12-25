using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using System.Text.Json;

namespace FigVam.Domain.Components;

// Public parameter addresses use the stable definition parameter ID, never its display name.
public static class ComponentParameterDataBindings
{
    public const string Prefix = "parameter:";
    public static string Key(Guid id) => Prefix + id.ToString("D");
    public static bool IsParameter(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);
    public static bool TryParse(string key, out Guid id)
    {
        id = Guid.Empty;
        return IsParameter(key) && Guid.TryParseExact(key[Prefix.Length..], "D", out id) && id != Guid.Empty && key == Key(id);
    }

    public static PrototypeValueType? ScalarType(ComponentParameterType type) => type switch
    {
        ComponentParameterType.Text or ComponentParameterType.Enum => PrototypeValueType.String,
        ComponentParameterType.Number => PrototypeValueType.Number,
        ComponentParameterType.Bool => PrototypeValueType.Boolean,
        _ => null
    };

    public static void Validate(ComponentParameter parameter, BehaviorExpression expression, BehaviorTypeContext context,
        IReadOnlySet<Guid> datasets)
    {
        if (parameter.Type == ComponentParameterType.Asset)
        {
            var binding = expression switch
            {
                BehaviorDatasetReference { Filter: null } dataset when datasets.Contains(dataset.DatasetId) => dataset.Binding,
                BehaviorItemReference item when context.HasItemContext => item.Binding,
                _ => throw new BehaviorEvaluationException("BEHAVIOR_PARAMETER_SOURCE", "Asset parameters require an object-valued dataset or item reference.")
            };
            if (binding.Operation != DataOperation.Value || binding.ExpectedType != DataExpectedType.Object ||
                DataBindingEvaluator.Validate(binding) is not null)
                throw new BehaviorEvaluationException("BEHAVIOR_PARAMETER_TYPE", "Asset parameters require a typed object reference.");
            return;
        }
        var expected = ScalarType(parameter.Type) ??
            throw new BehaviorEvaluationException("BEHAVIOR_PARAMETER_TYPE", "This parameter type does not support dynamic bindings.");
        PrototypeBehavior.RequireType(BehaviorExpressions.Infer(expression, context), expected);
    }

    internal static NodePropertyValue? Evaluate(DocumentStructure document, ComponentParameter parameter,
        BehaviorExpression expression, RepeaterItemContext? item, Func<BehaviorExpression, PrototypeValue> scalar)
    {
        if (parameter.Type == ComponentParameterType.Asset)
        {
            var data = expression switch
            {
                BehaviorDatasetReference reference => DataBindingEvaluator.EvaluateFixture(
                    document.Datasets.FirstOrDefault(d => d.Id == reference.DatasetId)?.FixtureJson, reference.Binding),
                BehaviorItemReference reference when reference.ResolveItem(item) is { } source =>
                    DataBindingEvaluator.Evaluate(source.Item, reference.Binding),
                _ => throw new BehaviorEvaluationException("BEHAVIOR_PARAMETER_SOURCE", "Asset binding source is unavailable.")
            };
            if (data.Value is JsonElement { ValueKind: JsonValueKind.Object } obj &&
                obj.TryGetProperty("assetId", out var asset) && asset.ValueKind == JsonValueKind.String &&
                asset.TryGetGuid(out var id) && document.Assets.Any(a => a.Id == id))
                return new NodeAssetValue(id);
            throw new BehaviorEvaluationException("BEHAVIOR_PARAMETER_VALUE", "Asset binding must identify an existing asset.");
        }
        var value = scalar(expression);
        if (value.IsNull && BehaviorExpressions.Descendants(expression).Any(e =>
            e.BindingContextOwnerId is not null || e is BehaviorCollectionReference { Field: CollectionStateField.SelectedItem }))
            return null;
        return (parameter.Type, value) switch
        {
            (ComponentParameterType.Text, { String: not null } v) => new NodeStringValue(v.String),
            (ComponentParameterType.Number, { Number: double n }) when double.IsFinite(n) => new NodeNumberValue(n),
            (ComponentParameterType.Bool, { Boolean: bool b }) => new NodeBooleanValue(b),
            (ComponentParameterType.Enum, { String: not null } v) when parameter.EnumValues?.Contains(v.String) == true => new NodeEnumValue(v.String),
            _ => throw new BehaviorEvaluationException("BEHAVIOR_PARAMETER_VALUE", "Binding value does not satisfy the component parameter contract.")
        };
    }
}
