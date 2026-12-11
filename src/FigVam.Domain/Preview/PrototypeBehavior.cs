using System.Globalization;
using System.Text.Json.Serialization;

namespace FigVam.Domain.Preview;

public enum PrototypeValueType { Boolean, String, Number }

// Null retains its declared type. No coercion is performed by the evaluator.
public sealed record PrototypeValue(PrototypeValueType Type, bool? Boolean = null, string? String = null, double? Number = null)
{
    public const int MaxStringLength = 4096;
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

public sealed record PrototypeVariable(Guid Id, string Name, PrototypeValueType Type,
    PrototypeValue InitialValue, bool AllowNull = false, string? Description = null)
{
    public const int MaxVariables = 128;
    public const int MaxNameLength = 128;
    public const int MaxDescriptionLength = 1024;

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
                !names.Add(variable.Name) || variable.Description?.Length > MaxDescriptionLength || !Enum.IsDefined(variable.Type))
                throw new BehaviorEvaluationException("INVALID_BEHAVIOR_VARIABLE", "Invalid or duplicate prototype variable definition.");
            variable.ValidateValue(variable.InitialValue);
        }
    }
}

public sealed class BehaviorEvaluationException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public enum BehaviorUnaryOperation { Not, IsEmpty, IsNull, IsPresent, FormatNumber }
public enum BehaviorBinaryOperation { And, Or, Equal, NotEqual, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, Add, Subtract, Multiply, Divide, Concat }

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(BehaviorLiteral), "literal")]
[JsonDerivedType(typeof(BehaviorVariableReference), "variable")]
[JsonDerivedType(typeof(BehaviorControlReference), "controlValue")]
[JsonDerivedType(typeof(BehaviorEventReference), "eventValue")]
[JsonDerivedType(typeof(BehaviorDatasetReference), "datasetValue")]
[JsonDerivedType(typeof(BehaviorUnary), "unary")]
[JsonDerivedType(typeof(BehaviorBinary), "binary")]
[JsonDerivedType(typeof(BehaviorIf), "if")]
public abstract record BehaviorExpression;

public sealed record BehaviorLiteral([property: JsonRequired] PrototypeValue Value) : BehaviorExpression;
public sealed record BehaviorVariableReference([property: JsonRequired] Guid VariableId) : BehaviorExpression;
public sealed record BehaviorControlReference([property: JsonRequired] Guid NodeId) : BehaviorExpression;
public sealed record BehaviorEventReference : BehaviorExpression;
public sealed record BehaviorDatasetReference([property: JsonRequired] Guid DatasetId, [property: JsonRequired] string Path) : BehaviorExpression;
public sealed record BehaviorUnary([property: JsonRequired] BehaviorUnaryOperation Operation,
    [property: JsonRequired] BehaviorExpression Operand) : BehaviorExpression;
public sealed record BehaviorBinary([property: JsonRequired] BehaviorBinaryOperation Operation,
    [property: JsonRequired] BehaviorExpression Left, [property: JsonRequired] BehaviorExpression Right) : BehaviorExpression;
public sealed record BehaviorIf([property: JsonRequired] BehaviorExpression Condition,
    [property: JsonRequired] BehaviorExpression Then, [property: JsonRequired] BehaviorExpression Else) : BehaviorExpression;

public sealed record PrototypePropertyBinding(Guid NodeId, string Property, BehaviorExpression Expression);

// Resolvers belong to the existing Preview engine. The expression model cannot execute
// functions supplied by a document, access external data, or invoke actions.
public sealed record BehaviorTypeContext(
    Func<Guid, PrototypeValueType> Variable,
    Func<Guid, PrototypeValueType> Control,
    Func<Guid, string, PrototypeValueType> Dataset,
    PrototypeValueType? Event = null);

public sealed record BehaviorValueContext(
    Func<Guid, PrototypeValue> Variable,
    Func<Guid, PrototypeValue> Control,
    Func<Guid, string, PrototypeValue> Dataset,
    PrototypeValue? Event = null);

public static class BehaviorExpressions
{
    public const int MaxDepth = 16;
    public const int MaxNodes = 128;
    public const int MaxDatasetPathLength = 1024;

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
                BehaviorDatasetReference data when data.DatasetId != Guid.Empty && !string.IsNullOrWhiteSpace(data.Path) && data.Path.Length <= MaxDatasetPathLength => context.Dataset(data.DatasetId, data.Path),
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
                case BehaviorDatasetReference data when data.DatasetId != Guid.Empty && !string.IsNullOrWhiteSpace(data.Path) && data.Path.Length <= MaxDatasetPathLength:
                    result = context.Dataset(data.DatasetId, data.Path); break;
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

    private static void CheckBudget(BehaviorExpression value, int depth, ref int count)
    {
        if (value is null) throw InvalidExpression();
        if (depth > MaxDepth || ++count > MaxNodes)
            throw new BehaviorEvaluationException("BEHAVIOR_EXPRESSION_LIMIT", "Expression exceeds depth or node count limit.");
    }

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
