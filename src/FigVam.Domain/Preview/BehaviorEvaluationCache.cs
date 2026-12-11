namespace FigVam.Domain.Preview;

// One revision-pinned cache per immutable definition. Record only the sources
// actually read, in evaluation order: inactive If/And/Or branches stay lazy.
// Dataset fixtures are immutable within the definition. Never cache event values.
public sealed class BehaviorEvaluationCache
{
    private sealed record Dependency(bool IsVariable, Guid Id, PrototypeValue Value);
    private sealed record Entry(BehaviorExpression Expression, PrototypeValue Value, Dependency[] Dependencies, int Bytes);
    private readonly Dictionary<(Guid Surface, Guid Node, string Property), Entry> entries = [];
    private readonly object gate = new();
    private int bytes;
    public const int MaxEntries = 512;
    public const int MaxBytes = 256 * 1024;

    public PrototypeValue Evaluate((Guid Surface, Guid Node, string Property) key,
        BehaviorExpression expression, BehaviorValueContext context)
    {
        Entry? cached;
        lock (gate) entries.TryGetValue(key, out cached);
        if (cached is not null && cached.Expression == expression)
        {
            // Stop at the first changed dependency. Later reads may no longer be valid
            // after the condition selecting a branch changes.
            bool valid = true;
            foreach (var dependency in cached.Dependencies)
            {
                var value = dependency.IsVariable ? context.Variable(dependency.Id) : context.Control(dependency.Id);
                if (value != dependency.Value) { valid = false; break; }
            }
            if (valid) return cached.Value;
        }

        var dependencies = new List<Dependency>();
        PrototypeValue Read(bool variable, Guid id)
        {
            var value = variable ? context.Variable(id) : context.Control(id);
            if (!dependencies.Any(d => d.IsVariable == variable && d.Id == id))
                dependencies.Add(new(variable, id, value));
            return value;
        }
        var result = BehaviorExpressions.Evaluate(expression, context with
        {
            Variable = id => Read(true, id), Control = id => Read(false, id)
        });
        var size = 128 + (result.String?.Length ?? 0) * 2 + dependencies.Sum(d => 96 + (d.Value.String?.Length ?? 0) * 2);
        if (size > MaxBytes / 4) return result;
        lock (gate)
        {
            if (entries.Remove(key, out var old)) bytes -= old.Bytes;
            while (entries.Count >= MaxEntries || bytes + size > MaxBytes)
            {
                var victim = entries.First();
                entries.Remove(victim.Key);
                bytes -= victim.Value.Bytes;
            }
            entries.Add(key, new(expression, result, dependencies.ToArray(), size));
            bytes += size;
        }
        return result;
    }
}
