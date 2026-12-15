using System.Globalization;
using FigVam.Domain.Documents;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FigVam.Domain.Preview;

public enum PrototypeValueType { Boolean, String, Number }

// Null retains its declared type. No coercion is performed by the evaluator.
public sealed record PrototypeValue(PrototypeValueType Type, bool? Boolean = null, string? String = null, double? Number = null)
{
    public const int MaxStringLength = 4096;
    [JsonIgnore]
    public bool IsNull => Boolean is null && String is null && Number is null;

    public static PrototypeValue From(bool value) => new(PrototypeValueType.Boolean, Boolean: value);
    public static PrototypeValue From(string value) => new(PrototypeValueType.String, String: value);
    public static PrototypeValue From(double value) => new(PrototypeValueType.Number, Number: value);
    public static PrototypeValue Null(PrototypeValueType type) => new(type);

    public PrototypeValue Validate()
    {
        if (!Enum.IsDefined(Type) ||
            Boolean is not null && Type != PrototypeValueType.Boolean ||
            String is not null && (Type != PrototypeValueType.String || String.Length > MaxStringLength) ||
            Number is double number && (Type != PrototypeValueType.Number || !double.IsFinite(number)))
            throw new BehaviorEvaluationException("INVALID_BEHAVIOR_VALUE", "Value does not match its declared type or exceeds its resource budget.");
        return this;
    }

    internal bool RequireBoolean() => Type == PrototypeValueType.Boolean && Boolean is bool flag
        ? flag : throw new BehaviorEvaluationException("BEHAVIOR_TYPE_MISMATCH", "Expected a non-null Boolean.");
    internal string RequireString() => Type == PrototypeValueType.String && String is string value
        ? value : throw new BehaviorEvaluationException("BEHAVIOR_TYPE_MISMATCH", "Expected a non-null String.");
    internal double RequireNumber() => Type == PrototypeValueType.Number && Number is double value
        ? value : throw new BehaviorEvaluationException("BEHAVIOR_TYPE_MISMATCH", "Expected a non-null Number.");
}

public enum PrototypeVariableScope { Global, Item }

public sealed record PrototypeVariable(Guid Id, string Name, PrototypeValueType Type,
    PrototypeValue InitialValue, bool AllowNull = false, string? Description = null)
{
    public PrototypeVariableScope Scope { get; init; }
    public const int MaxVariables = 128;
    public const int MaxNameLength = 128;
    public const int MaxDescriptionLength = 1024;

    public PrototypeValueType TypeForContext(bool hasItem) => Scope == PrototypeVariableScope.Item && !hasItem
        ? throw new BehaviorEvaluationException("BEHAVIOR_ITEM_CONTEXT", "Item-scoped variables require a collection record.") : Type;

    public PrototypeValue ValidateValue(PrototypeValue value)
    {
        if (value is null || value.Type != Type || !AllowNull && value.IsNull)
            throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_TYPE", "Variable assignment does not match its type or nullability.");
        return value.Validate();
    }

    public static void ValidateDefinitions(IReadOnlyList<PrototypeVariable> variables)
    {
        if (variables is null || variables.Count > MaxVariables)
            throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_LIMIT", "Too many prototype variables.");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in variables)
        {
            if (variable is null || variable.Id == Guid.Empty || !ids.Add(variable.Id) ||
                string.IsNullOrWhiteSpace(variable.Name) || variable.Name.Length > MaxNameLength ||
                !names.Add(variable.Name) || variable.Description?.Length > MaxDescriptionLength || !Enum.IsDefined(variable.Type) || !Enum.IsDefined(variable.Scope))
                throw new BehaviorEvaluationException("INVALID_BEHAVIOR_VARIABLE", "Invalid or duplicate prototype variable definition.");
            variable.ValidateValue(variable.InitialValue);
        }
    }
}

public sealed class BehaviorEvaluationException(string code, string message, Guid? nodeId = null, string? property = null) : InvalidOperationException(message)
{
    public string Code { get; } = code;
    public Guid? NodeId { get; } = nodeId;
    public string? Property { get; } = property;
}

public enum BehaviorUnaryOperation { Not, IsEmpty, IsNull, IsPresent, FormatNumber }
public enum BehaviorBinaryOperation { And, Or, Equal, NotEqual, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, Add, Subtract, Multiply, Divide, Concat }

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(BehaviorLiteral), "literal")]
[JsonDerivedType(typeof(BehaviorVariableReference), "variable")]
[JsonDerivedType(typeof(BehaviorControlReference), "controlValue")]
[JsonDerivedType(typeof(BehaviorEventReference), "eventValue")]
[JsonDerivedType(typeof(BehaviorDatasetReference), "datasetValue")]
[JsonDerivedType(typeof(BehaviorItemReference), "itemValue")]
[JsonDerivedType(typeof(BehaviorItemMetadataReference), "itemMetadata")]
[JsonDerivedType(typeof(BehaviorUnary), "unary")]
[JsonDerivedType(typeof(BehaviorBinary), "binary")]
[JsonDerivedType(typeof(BehaviorIf), "if")]
[JsonDerivedType(typeof(BehaviorCollectionReference), "collectionState")]
[JsonDerivedType(typeof(BehaviorGroupReference), "groupState")]
public abstract record BehaviorExpression
{
    [JsonIgnore]
    public Guid? BindingContextOwnerId { get; init; }
}

public sealed record BehaviorLiteral([property: JsonRequired] PrototypeValue Value) : BehaviorExpression;
public sealed record BehaviorVariableReference([property: JsonRequired] Guid VariableId) : BehaviorExpression;
public sealed record BehaviorControlReference([property: JsonRequired] Guid NodeId) : BehaviorExpression;
public sealed record BehaviorEventReference : BehaviorExpression;
public sealed record BehaviorDatasetReference([property: JsonRequired] Guid DatasetId, [property: JsonRequired] DataBinding Binding) : BehaviorExpression
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BehaviorExpression? Filter { get; init; }
}
public sealed record BehaviorItemReference([property: JsonRequired] DataBinding Binding, bool Parent = false) : BehaviorExpression
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseBindingContext { get; init; }
    [JsonIgnore]
    public int ContextAncestorDepth { get; init; }

    internal RepeaterItemContext? ResolveItem(RepeaterItemContext? item)
    {
        for (var i = 0; i < (Parent ? 1 : 0) + ContextAncestorDepth; i++) item = item?.Parent;
        return item;
    }
}
public enum BehaviorItemField { Key, Index, Count, IsFirst, IsLast }
public sealed record BehaviorItemMetadataReference([property: JsonRequired] BehaviorItemField Field) : BehaviorExpression;
public enum CollectionStateField
{
    SourceCount, FilteredCount, VisibleCount, SelectedCount, PageIndex, PageCount, PageSize,
    HasNextPage, HasPreviousPage, IsEmpty, IsItemSelected, IsAllSelected, IsPartiallySelected, SearchText, SortDirection, SelectedItem
}
public sealed record BehaviorCollectionReference([property: JsonRequired] Guid RepeaterId,
    [property: JsonRequired] CollectionStateField Field) : BehaviorExpression
{
    public CollectionSelectionScope? Scope { get; init; }
    public DataBinding? SortField { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DataBinding? SelectedItemBinding { get; init; }

    internal PrototypeValueType ValueType(bool hasItem)
    {
        if (RepeaterId == Guid.Empty || !Enum.IsDefined(Field) || Scope is { } scope && !Enum.IsDefined(scope) ||
            Scope is not null && Field is not (CollectionStateField.SelectedCount or CollectionStateField.IsAllSelected or CollectionStateField.IsPartiallySelected) ||
            Field is (CollectionStateField.SelectedCount or CollectionStateField.IsAllSelected or CollectionStateField.IsPartiallySelected) && Scope is null ||
            Field == CollectionStateField.IsItemSelected && !hasItem ||
            SortField is not null && (Field != CollectionStateField.SortDirection || SortField.Operation != DataOperation.Value) ||
            (Field == CollectionStateField.SelectedItem) != (SelectedItemBinding is not null))
            throw new BehaviorEvaluationException("INVALID_COLLECTION_STATE", "Collection state arguments do not match the field.");
        if (SortField is not null) _ = PrototypeBehavior.DatasetType(SortField);
        if (SelectedItemBinding is { } selected) return PrototypeBehavior.DatasetType(selected);
        return Field switch
        {
            CollectionStateField.SearchText or CollectionStateField.SortDirection => PrototypeValueType.String,
            CollectionStateField.HasNextPage or CollectionStateField.HasPreviousPage or CollectionStateField.IsEmpty or
                CollectionStateField.IsItemSelected or CollectionStateField.IsAllSelected or CollectionStateField.IsPartiallySelected => PrototypeValueType.Boolean,
            _ => PrototypeValueType.Number
        };
    }
}
public sealed record BehaviorUnary([property: JsonRequired] BehaviorUnaryOperation Operation,
    [property: JsonRequired] BehaviorExpression Operand) : BehaviorExpression;
public sealed record BehaviorBinary([property: JsonRequired] BehaviorBinaryOperation Operation,
    [property: JsonRequired] BehaviorExpression Left, [property: JsonRequired] BehaviorExpression Right) : BehaviorExpression;
public sealed record BehaviorIf([property: JsonRequired] BehaviorExpression Condition,
    [property: JsonRequired] BehaviorExpression Then, [property: JsonRequired] BehaviorExpression Else) : BehaviorExpression;

public enum GroupStateField
{
    GroupKey, GroupLabel, GroupIndex, GroupItemCount, GroupVisibleItemCount, GroupSelectedCount,
    IsExpanded, IsContinuation, IsFirstGroup, IsLastGroup
}
public sealed record BehaviorGroupReference([property: JsonRequired] GroupStateField Field) : BehaviorExpression
{
    internal PrototypeValueType ValueType() => Field switch
    {
        GroupStateField.GroupKey or GroupStateField.GroupLabel => PrototypeValueType.String,
        GroupStateField.GroupIndex or GroupStateField.GroupItemCount or GroupStateField.GroupVisibleItemCount or GroupStateField.GroupSelectedCount => PrototypeValueType.Number,
        GroupStateField.IsExpanded or GroupStateField.IsContinuation or GroupStateField.IsFirstGroup or GroupStateField.IsLastGroup => PrototypeValueType.Boolean,
        _ => throw new BehaviorEvaluationException("INVALID_GROUP_STATE", "Unknown group state field.")
    };
}

public sealed record PrototypePropertyBinding(Guid NodeId, string Property, BehaviorExpression Expression);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetVariable([property: JsonRequired] Guid VariableId, [property: JsonRequired] BehaviorExpression Expression) : PreviewAction;
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResetVariable([property: JsonRequired] Guid VariableId) : PreviewAction;
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConditionalAction([property: JsonRequired] BehaviorExpression Condition,
    [property: JsonRequired] IReadOnlyList<PreviewAction> ThenActions,
    [property: JsonRequired] IReadOnlyList<PreviewAction> ElseActions) : PreviewAction;

public static class PrototypeBehavior
{
    public const int MaxActionDepth = 8;
    public const int MaxActions = 32;

    public static IEnumerable<PreviewAction> AllActions(IReadOnlyList<PreviewAction> actions)
    {
        var count = 0;
        return Visit(actions, 1).ToArray();
        IEnumerable<PreviewAction> Visit(IReadOnlyList<PreviewAction> list, int depth)
        {
            if (list is null || depth > MaxActionDepth || list.Count > MaxActions)
                throw new BehaviorEvaluationException("BEHAVIOR_ACTION_LIMIT", "Invalid or excessively nested action list.");
            foreach (var action in list)
            {
                if (action is null || ++count > MaxActions)
                    throw new BehaviorEvaluationException("BEHAVIOR_ACTION_LIMIT", "Scenario exceeds its action budget.");
                yield return action;
                if (action is ConditionalAction conditional)
                {
                    if (conditional.ThenActions is not { Count: > 0 })
                        throw new BehaviorEvaluationException("INVALID_BEHAVIOR_ACTION", "Conditional action requires a nonempty Then branch.");
                    foreach (var child in Visit(conditional.ThenActions, depth + 1)) yield return child;
                    foreach (var child in Visit(conditional.ElseActions, depth + 1)) yield return child;
                }
            }
        }
    }

    public static IReadOnlyList<PreviewAction> FreezeActions(IReadOnlyList<PreviewAction> actions) =>
        Array.AsReadOnly(actions.Select(action => action switch
        {
            ConditionalAction conditional => conditional with
            {
                Condition = FreezeExpression(conditional.Condition),
                ThenActions = FreezeActions(conditional.ThenActions), ElseActions = FreezeActions(conditional.ElseActions)
            },
            SetVariable set => set with { Expression = FreezeExpression(set.Expression) },
            SetDemoValue { Expression: { } expression } set => set with { Expression = FreezeExpression(expression) },
            CollectionAction collection => collection.Freeze(),
            _ => action
        }).ToArray());

    public static BehaviorExpression RemapControlReferences(BehaviorExpression expression, Func<Guid, Guid> map,
        Func<Guid, Guid>? collectionMap = null) => expression switch
    {
        BehaviorControlReference reference => reference with { NodeId = map(reference.NodeId) },
        BehaviorCollectionReference reference => reference with { RepeaterId = (collectionMap ?? map)(reference.RepeaterId) },
        BehaviorUnary unary => unary with { Operand = RemapControlReferences(unary.Operand, map, collectionMap) },
        BehaviorBinary binary => binary with { Left = RemapControlReferences(binary.Left, map, collectionMap), Right = RemapControlReferences(binary.Right, map, collectionMap) },
        BehaviorIf conditional => conditional with { Condition = RemapControlReferences(conditional.Condition, map, collectionMap),
            Then = RemapControlReferences(conditional.Then, map, collectionMap), Else = RemapControlReferences(conditional.Else, map, collectionMap) },
        _ => expression
    };

    public static BehaviorExpression FreezeExpression(BehaviorExpression expression) => expression switch
    {
        BehaviorUnary unary => unary with { Operand = FreezeExpression(unary.Operand) },
        BehaviorBinary binary => binary with { Left = FreezeExpression(binary.Left), Right = FreezeExpression(binary.Right) },
        BehaviorIf conditional => conditional with { Condition = FreezeExpression(conditional.Condition),
            Then = FreezeExpression(conditional.Then), Else = FreezeExpression(conditional.Else) },
        BehaviorDatasetReference data => data with { Binding = data.Binding with { Path = Array.AsReadOnly(data.Binding.Path.ToArray()) }, Filter = data.Filter is null ? null : FreezeExpression(data.Filter) },
        BehaviorItemReference item => item with { Binding = item.Binding with { Path = Array.AsReadOnly(item.Binding.Path.ToArray()) } },
        BehaviorCollectionReference { SelectedItemBinding: { } selected } collection => collection with { SelectedItemBinding = selected with { Path = Array.AsReadOnly(selected.Path.ToArray()) } },
        BehaviorCollectionReference { SortField: { } sort } collection => collection with { SortField = sort with { Path = Array.AsReadOnly(sort.Path.ToArray()) } },
        _ => expression
    };

    public static NodePropertyValue ToPropertyValue(PrototypeValue value) => value switch
    {
        { Type: PrototypeValueType.Boolean, Boolean: bool flag } => new NodeBooleanValue(flag),
        { Type: PrototypeValueType.Number, Number: double number } => new NodeNumberValue(number),
        { Type: PrototypeValueType.String, String: string text } => new NodeStringValue(text),
        _ => throw new BehaviorEvaluationException("BEHAVIOR_NULL_PROPERTY", "A bound property requires a non-null value.")
    };

    public static PrototypeValueType ControlType(PreviewValueKind kind) => kind switch
    {
        PreviewValueKind.Number => PrototypeValueType.Number,
        PreviewValueKind.Boolean or PreviewValueKind.Checkbox => PrototypeValueType.Boolean,
        _ => PrototypeValueType.String
    };

    public static PrototypeValue FromControl(PreviewValueKind kind, PreviewDemoValue? value) => value switch
    {
        PreviewNumberValue number => PrototypeValue.From(number.Value),
        PreviewBooleanValue boolean => PrototypeValue.From(boolean.Value),
        PreviewCheckboxValue { Value: bool flag } => PrototypeValue.From(flag),
        PreviewCheckboxValue or null => PrototypeValue.Null(ControlType(kind)),
        _ => PrototypeValue.From(PreviewDemoValues.Serialize(value)!)
    };

    public static PrototypeValueType DatasetType(DataBinding binding)
    {
        if (DataBindingEvaluator.Validate(binding) is { } error)
            throw new BehaviorEvaluationException("INVALID_BEHAVIOR_DATASET_PATH", error.Message);
        return binding.Operation switch
        {
            DataOperation.Count => PrototypeValueType.Number,
            DataOperation.IsEmpty or DataOperation.IsNull or DataOperation.IsPresent => PrototypeValueType.Boolean,
            _ => binding.ExpectedType switch
            {
                DataExpectedType.Boolean => PrototypeValueType.Boolean,
                DataExpectedType.Number => PrototypeValueType.Number,
                DataExpectedType.String => PrototypeValueType.String,
                _ => throw new BehaviorEvaluationException("BEHAVIOR_DATASET_TYPE", "Dataset values require an explicit scalar type.")
            }
        };
    }

    public static PrototypeValue ReadDataset(string fixture, DataBinding binding)
    {
        return ReadDataResult(DataBindingEvaluator.EvaluateFixture(fixture, binding), DatasetType(binding));
    }

    public static PrototypeValue ReadItem(JsonElement item, DataBinding binding) =>
        ReadDataResult(DataBindingEvaluator.Evaluate(item, binding), DatasetType(binding));

    public static PrototypeValue ReadOptionalDataset(string fixture, DataBinding binding)
    {
        if (!DatasetValidator.IsValidFixture(fixture))
            throw new BehaviorEvaluationException("BEHAVIOR_DATASET_VALUE", "Dataset fixture is invalid.");
        using var document = JsonDocument.Parse(fixture);
        return ReadOptionalItem(document.RootElement, binding);
    }

    public static PrototypeValue ReadOptionalItem(JsonElement? item, DataBinding binding)
    {
        var type = DatasetType(binding);
        PrototypeValue Absent(bool exists) => binding.Operation switch
        {
            DataOperation.IsPresent => PrototypeValue.From(exists),
            DataOperation.IsNull => PrototypeValue.From(true),
            _ => PrototypeValue.Null(type)
        };
        if (item is not { } value) return Absent(false);
        foreach (var segment in binding.Path)
        {
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return Absent(false);
            if (segment is DataProperty property && value.ValueKind == JsonValueKind.Object)
            {
                if (!value.TryGetProperty(property.Name, out value)) return Absent(false);
            }
            else if (segment is DataIndex index && value.ValueKind == JsonValueKind.Array)
            {
                if (index.Index >= value.GetArrayLength()) return Absent(false);
                value = value[index.Index];
            }
            else throw new BehaviorEvaluationException("BEHAVIOR_DATASET_VALUE", "Context path has an incompatible type.");
        }
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return Absent(true);
        return ReadItem(value, binding with { Path = [] });
    }

    private static PrototypeValue ReadDataResult(DataResult result, PrototypeValueType type)
    {
        if (!result.Success || result.Value is not JsonElement value)
            throw new BehaviorEvaluationException("BEHAVIOR_DATASET_VALUE", result.Diagnostic?.Message ?? "Dataset value is unavailable.");
        return value.ValueKind switch
        {
            JsonValueKind.True => PrototypeValue.From(true),
            JsonValueKind.False => PrototypeValue.From(false),
            JsonValueKind.Number when value.TryGetDouble(out var number) => PrototypeValue.From(number).Validate(),
            JsonValueKind.String => PrototypeValue.From(value.GetString()!).Validate(),
            JsonValueKind.Null => PrototypeValue.Null(type),
            _ => throw new BehaviorEvaluationException("BEHAVIOR_DATASET_TYPE", "Dataset value is not a scalar.")
        };
    }

    public static PrototypeValueType RequireType(PrototypeValueType actual, PrototypeValueType expected)
        => actual == expected ? actual : throw new BehaviorEvaluationException("BEHAVIOR_TYPE_MISMATCH", "Expression result does not match the required type.");

    public static bool EventHasValue(PreviewEvent @event) => @event is PreviewEvent.Change or PreviewEvent.Submit;
}


// Resolvers belong to the existing Preview engine. The expression model cannot execute
// functions supplied by a document, access external data, or invoke actions.
public sealed record BehaviorTypeContext(
    Func<Guid, PrototypeValueType> Variable,
    Func<Guid, PrototypeValueType> Control,
    Func<Guid, DataBinding, PrototypeValueType> Dataset,
    PrototypeValueType? Event = null, bool HasItemContext = false, Func<Guid, bool>? Collection = null, bool HasGroupContext = false, Func<Guid, bool>? SingleSelection = null);

public sealed record BehaviorValueContext(
    Func<Guid, PrototypeValue> Variable,
    Func<Guid, PrototypeValue> Control,
    Func<Guid, DataBinding, PrototypeValue> Dataset,
    PrototypeValue? Event = null, RepeaterItemContext? Item = null, Func<BehaviorCollectionReference, PrototypeValue>? Collection = null,
    Func<BehaviorGroupReference, PrototypeValue>? Group = null, Func<Guid, string?>? DatasetFixture = null);

public static class BehaviorExpressions
{
    public const int MaxDepth = 16;
    public const int MaxNodes = 128;

    public static PrototypeValueType Infer(BehaviorExpression expression, BehaviorTypeContext context)
    {
        var count = 0;
        PrototypeValueType Visit(BehaviorExpression value, int depth)
        {
            CheckBudget(value, depth, ref count);
            return value switch
            {
                BehaviorLiteral literal => literal.Value?.Validate().Type ?? throw InvalidExpression(),
                BehaviorVariableReference variable when variable.VariableId != Guid.Empty => context.Variable(variable.VariableId),
                BehaviorControlReference control when control.NodeId != Guid.Empty => context.Control(control.NodeId),
                BehaviorEventReference => context.Event ?? throw new BehaviorEvaluationException("BEHAVIOR_EVENT_CONTEXT", "Event value is not available in this context."),
                BehaviorDatasetReference data when data.DatasetId != Guid.Empty && DataBindingEvaluator.Validate(data.Binding) is null => InferDataset(data, context),
                BehaviorItemReference { UseBindingContext: true } => throw new BehaviorEvaluationException("BINDING_CONTEXT_UNAVAILABLE", "No explicit Binding Context is available."),
                BehaviorItemReference item => context.HasItemContext ? PrototypeBehavior.DatasetType(item.Binding) : throw MissingItem(),
                BehaviorItemMetadataReference metadata => context.HasItemContext ? MetadataType(metadata.Field) : throw MissingItem(),
                BehaviorCollectionReference collection when context.Collection?.Invoke(collection.RepeaterId) == true =>
                    collection.Field == CollectionStateField.SelectedItem && context.SingleSelection?.Invoke(collection.RepeaterId) == false
                        ? throw new BehaviorEvaluationException("INVALID_COLLECTION_SELECTION", "SelectedItem requires Single selection.")
                        : collection.ValueType(context.HasItemContext),
                BehaviorGroupReference group when context.HasGroupContext => group.ValueType(),
                BehaviorUnary unary => UnaryType(unary.Operation, Visit(unary.Operand, depth + 1)),
                BehaviorBinary binary => BinaryType(binary.Operation, Visit(binary.Left, depth + 1), Visit(binary.Right, depth + 1)),
                BehaviorIf conditional => ConditionalType(Visit(conditional.Condition, depth + 1),
                    Visit(conditional.Then, depth + 1), Visit(conditional.Else, depth + 1)),
                _ => throw InvalidExpression()
            };
        }
        return Visit(expression, 1);
    }

    public static PrototypeValue Evaluate(BehaviorExpression expression, BehaviorValueContext context)
    {
        var count = 0;
        PrototypeValue Visit(BehaviorExpression value, int depth)
        {
            CheckBudget(value, depth, ref count);
            PrototypeValue result;
            switch (value)
            {
                case BehaviorLiteral literal: result = literal.Value; break;
                case BehaviorVariableReference variable when variable.VariableId != Guid.Empty:
                    result = context.Variable(variable.VariableId); break;
                case BehaviorControlReference control when control.NodeId != Guid.Empty:
                    result = context.Control(control.NodeId); break;
                case BehaviorDatasetReference data when data.DatasetId != Guid.Empty && DataBindingEvaluator.Validate(data.Binding) is null:
                    result = data.Filter is not null ? FilteredCount(data, context) : data.BindingContextOwnerId is not null && context.DatasetFixture?.Invoke(data.DatasetId) is { } fixture ? PrototypeBehavior.ReadOptionalDataset(fixture, data.Binding) : context.Dataset(data.DatasetId, data.Binding); break;
                case BehaviorItemReference item:
                    if (item.UseBindingContext == true) throw new BehaviorEvaluationException("BINDING_CONTEXT_UNAVAILABLE", "No explicit Binding Context is available.");
                    var itemContext = item.ResolveItem(context.Item);
                    result = item.BindingContextOwnerId is not null
                        ? PrototypeBehavior.ReadOptionalItem(itemContext?.Item, item.Binding)
                        : PrototypeBehavior.ReadItem((itemContext ?? throw MissingItem()).Item, item.Binding); break;
                case BehaviorItemMetadataReference metadata:
                    var current = context.Item ?? throw MissingItem();
                    result = metadata.Field switch
                    {
                        BehaviorItemField.Key => PrototypeValue.From(current.Key),
                        BehaviorItemField.Index => PrototypeValue.From((double)current.Index),
                        BehaviorItemField.Count => PrototypeValue.From((double)current.Count),
                        BehaviorItemField.IsFirst => PrototypeValue.From(current.Index == 0),
                        BehaviorItemField.IsLast => PrototypeValue.From(current.Index == current.Count - 1),
                        _ => throw InvalidExpression()
                    }; break;
                case BehaviorCollectionReference collection:
                    result = context.Collection?.Invoke(collection) ?? throw new BehaviorEvaluationException("INVALID_COLLECTION_STATE", "Collection state is unavailable in this context."); break;
                case BehaviorGroupReference group:
                    result = context.Group?.Invoke(group) ?? throw new BehaviorEvaluationException("INVALID_GROUP_STATE", "Group state is unavailable in this context."); break;
                case BehaviorEventReference:
                    result = context.Event ?? throw new BehaviorEvaluationException("BEHAVIOR_EVENT_CONTEXT", "Event value is not available in this context."); break;
                case BehaviorUnary unary: result = EvaluateUnary(unary.Operation, Visit(unary.Operand, depth + 1)); break;
                case BehaviorBinary binary:
                    var left = Visit(binary.Left, depth + 1);
                    if (binary.Operation == BehaviorBinaryOperation.And && !left.RequireBoolean()) return PrototypeValue.From(false);
                    if (binary.Operation == BehaviorBinaryOperation.Or && left.RequireBoolean()) return PrototypeValue.From(true);
                    result = EvaluateBinary(binary.Operation, left, Visit(binary.Right, depth + 1)); break;
                case BehaviorIf conditional:
                    result = Visit(Visit(conditional.Condition, depth + 1).RequireBoolean() ? conditional.Then : conditional.Else, depth + 1); break;
                default: throw InvalidExpression();
            }
            return result?.Validate() ?? throw InvalidExpression();
        }
        return Visit(expression, 1);
    }

    // Enumerate the complete expression, including lazy branches, for validation and dependency indexing.
    public static IReadOnlyList<BehaviorExpression> Descendants(BehaviorExpression root)
    {
        var nodes = new List<BehaviorExpression>();
        var pending = new Stack<(BehaviorExpression Expression, int Depth)>();
        pending.Push((root, 1));
        var count = 0;
        while (pending.TryPop(out var entry))
        {
            CheckBudget(entry.Expression, entry.Depth, ref count);
            nodes.Add(entry.Expression);
            switch (entry.Expression)
            {
                case BehaviorDatasetReference { Filter: { } filter }: pending.Push((filter, entry.Depth + 1)); break;
                case BehaviorUnary unary: pending.Push((unary.Operand, entry.Depth + 1)); break;
                case BehaviorBinary binary:
                    pending.Push((binary.Right, entry.Depth + 1)); pending.Push((binary.Left, entry.Depth + 1)); break;
                case BehaviorIf conditional:
                    pending.Push((conditional.Else, entry.Depth + 1)); pending.Push((conditional.Then, entry.Depth + 1));
                    pending.Push((conditional.Condition, entry.Depth + 1)); break;
            }
        }
        return nodes.AsReadOnly();
    }

    private static PrototypeValueType InferDataset(BehaviorDatasetReference data, BehaviorTypeContext context)
    {
        var type = context.Dataset(data.DatasetId, data.Binding);
        if (data.Filter is not null) ValidateCountFilter(data);
        return type;
    }

    private static void ValidateCountFilter(BehaviorDatasetReference data)
    {
        if (data.Binding.Operation != DataOperation.Count || DataBindingEvaluator.Validate(data.Binding) is not null)
            throw new BehaviorEvaluationException("INVALID_COUNT_FILTER", "A dataset filter requires a Count binding.");
        // A derived count is independent of the visible repeater and of mutable UI state.
        // Reuse the item-expression vocabulary without permitting recursive aggregates.
        if (Descendants(data).Skip(1).Any(e => e is not (BehaviorLiteral or BehaviorItemReference { Parent: false } or BehaviorUnary or BehaviorBinary or BehaviorIf)))
            throw new BehaviorEvaluationException("INVALID_COUNT_FILTER", "Count filters may read only fields of each record and literals.");
        if (CollectionViewEvaluator.Validate(new CollectionView { Filter = data.Filter }, []) is { } error)
            throw new BehaviorEvaluationException(error.Code, error.Message);
    }

    private static PrototypeValue FilteredCount(BehaviorDatasetReference data, BehaviorValueContext context)
    {
        ValidateCountFilter(data);
        var fixture = context.DatasetFixture?.Invoke(data.DatasetId)
            ?? throw new BehaviorEvaluationException("BEHAVIOR_DATASET_NOT_FOUND", "Dataset fixture is unavailable.");
        var array = DataBindingEvaluator.EvaluateFixture(fixture, data.Binding with { Operation = DataOperation.Value, ExpectedType = DataExpectedType.Array });
        if (array.Value is not JsonElement { ValueKind: JsonValueKind.Array } records)
            throw new BehaviorEvaluationException("BEHAVIOR_DATASET_VALUE", array.Diagnostic?.Message ?? "Count requires an array.");
        if (records.GetArrayLength() > DataBindingEvaluator.MaxRepeaterItems)
            throw new BehaviorEvaluationException("DATA_REPEATER_LIMIT", "Count exceeds the collection item limit.");
        var items = records.EnumerateArray().Select((item, index) => new RepeaterItemContext(item, index.ToString(CultureInfo.InvariantCulture), index, records.GetArrayLength())).ToArray();
        var result = CollectionViewEvaluator.Evaluate(items, new CollectionView { Filter = data.Filter }, [], DataBindingEvaluator.MaxRepeaterWork);
        if (result.Diagnostic is { } diagnostic) throw new BehaviorEvaluationException(diagnostic.Code, diagnostic.Message);
        return PrototypeValue.From((double)result.FilteredCount);
    }

    private static void CheckBudget(BehaviorExpression value, int depth, ref int count)
    {
        if (value is null) throw InvalidExpression();
        if (depth > MaxDepth || ++count > MaxNodes)
            throw new BehaviorEvaluationException("BEHAVIOR_EXPRESSION_LIMIT", "Expression exceeds depth or node count limit.");
    }

    private static BehaviorEvaluationException MissingItem() => new("BEHAVIOR_ITEM_CONTEXT", "The expression requires a collection item context.");
    private static PrototypeValueType MetadataType(BehaviorItemField field) => field switch
    {
        BehaviorItemField.Key => PrototypeValueType.String,
        BehaviorItemField.Index or BehaviorItemField.Count => PrototypeValueType.Number,
        BehaviorItemField.IsFirst or BehaviorItemField.IsLast => PrototypeValueType.Boolean,
        _ => throw InvalidExpression()
    };

    private static BehaviorEvaluationException InvalidExpression() => new("INVALID_BEHAVIOR_EXPRESSION", "Invalid behavior expression.");
    private static BehaviorEvaluationException TypeError() => new("BEHAVIOR_TYPE_MISMATCH", "Expression operands have incompatible types.");

    private static PrototypeValueType UnaryType(BehaviorUnaryOperation operation, PrototypeValueType operand) => operation switch
    {
        BehaviorUnaryOperation.Not when operand == PrototypeValueType.Boolean => PrototypeValueType.Boolean,
        BehaviorUnaryOperation.IsEmpty when operand == PrototypeValueType.String => PrototypeValueType.Boolean,
        BehaviorUnaryOperation.IsNull or BehaviorUnaryOperation.IsPresent => PrototypeValueType.Boolean,
        BehaviorUnaryOperation.FormatNumber when operand == PrototypeValueType.Number => PrototypeValueType.String,
        _ => throw TypeError()
    };

    private static PrototypeValueType BinaryType(BehaviorBinaryOperation operation, PrototypeValueType left, PrototypeValueType right)
    {
        if (left != right) throw TypeError();
        return operation switch
        {
            BehaviorBinaryOperation.Equal or BehaviorBinaryOperation.NotEqual => PrototypeValueType.Boolean,
            BehaviorBinaryOperation.And or BehaviorBinaryOperation.Or when left == PrototypeValueType.Boolean => PrototypeValueType.Boolean,
            BehaviorBinaryOperation.GreaterThan or BehaviorBinaryOperation.GreaterThanOrEqual or BehaviorBinaryOperation.LessThan or BehaviorBinaryOperation.LessThanOrEqual
                when left == PrototypeValueType.Number => PrototypeValueType.Boolean,
            BehaviorBinaryOperation.Add or BehaviorBinaryOperation.Subtract or BehaviorBinaryOperation.Multiply or BehaviorBinaryOperation.Divide
                when left == PrototypeValueType.Number => PrototypeValueType.Number,
            BehaviorBinaryOperation.Concat when left == PrototypeValueType.String => PrototypeValueType.String,
            _ => throw TypeError()
        };
    }

    private static PrototypeValueType ConditionalType(PrototypeValueType condition, PrototypeValueType then, PrototypeValueType otherwise)
        => condition == PrototypeValueType.Boolean && then == otherwise ? then : throw TypeError();

    private static PrototypeValue EvaluateUnary(BehaviorUnaryOperation operation, PrototypeValue value)
    {
        _ = UnaryType(operation, value.Type);
        return operation switch
        {
            BehaviorUnaryOperation.Not => PrototypeValue.From(!value.RequireBoolean()),
            BehaviorUnaryOperation.IsEmpty => PrototypeValue.From(value.String == ""),
            BehaviorUnaryOperation.IsNull => PrototypeValue.From(value.IsNull),
            BehaviorUnaryOperation.IsPresent => PrototypeValue.From(!value.IsNull),
            BehaviorUnaryOperation.FormatNumber => PrototypeValue.From(value.RequireNumber().ToString("R", CultureInfo.InvariantCulture)),
            _ => throw InvalidExpression()
        };
    }

    private static PrototypeValue EvaluateBinary(BehaviorBinaryOperation operation, PrototypeValue left, PrototypeValue right)
    {
        _ = BinaryType(operation, left.Type, right.Type);
        return operation switch
        {
            BehaviorBinaryOperation.And => PrototypeValue.From(left.RequireBoolean() && right.RequireBoolean()),
            BehaviorBinaryOperation.Or => PrototypeValue.From(left.RequireBoolean() || right.RequireBoolean()),
            BehaviorBinaryOperation.Equal => PrototypeValue.From(left == right),
            BehaviorBinaryOperation.NotEqual => PrototypeValue.From(left != right),
            BehaviorBinaryOperation.GreaterThan => PrototypeValue.From(left.RequireNumber() > right.RequireNumber()),
            BehaviorBinaryOperation.GreaterThanOrEqual => PrototypeValue.From(left.RequireNumber() >= right.RequireNumber()),
            BehaviorBinaryOperation.LessThan => PrototypeValue.From(left.RequireNumber() < right.RequireNumber()),
            BehaviorBinaryOperation.LessThanOrEqual => PrototypeValue.From(left.RequireNumber() <= right.RequireNumber()),
            BehaviorBinaryOperation.Add => PrototypeValue.From(left.RequireNumber() + right.RequireNumber()),
            BehaviorBinaryOperation.Subtract => PrototypeValue.From(left.RequireNumber() - right.RequireNumber()),
            BehaviorBinaryOperation.Multiply => PrototypeValue.From(left.RequireNumber() * right.RequireNumber()),
            BehaviorBinaryOperation.Divide => right.RequireNumber() == 0
                ? throw new BehaviorEvaluationException("BEHAVIOR_DIVISION_BY_ZERO", "Division by zero.")
                : PrototypeValue.From(left.RequireNumber() / right.RequireNumber()),
            BehaviorBinaryOperation.Concat => PrototypeValue.From(left.RequireString() + right.RequireString()),
            _ => throw InvalidExpression()
        };
    }
}
