using FigVam.Domain.Preview;
using System.Globalization;
using System.Text;

namespace FigVam.Domain.Documents;

// Collection views never mutate fixtures. All paths are relative to one item.
public enum CollectionSelectionMode { None, Single, Multiple }

public sealed record CollectionSort(DataBinding Binding)
{
    public bool Descending { get; init; }
}

public sealed record CollectionView
{
    public BehaviorExpression? Filter { get; init; }
    public string? SearchText { get; init; }
    public IReadOnlyList<DataBinding> SearchFields { get; init; } = [];
    public IReadOnlyList<CollectionSort> Sort { get; init; } = [];
    public DataBinding? GroupBy { get; init; }
    public int PageIndex { get; init; }
    public int? PageSize { get; init; }
    public CollectionSelectionMode Selection { get; init; }
}

internal sealed record CollectionViewResult(IReadOnlyList<RepeaterItemContext> Items, int FilteredCount, long Work, DataDiagnostic? Diagnostic = null)
{
    public IReadOnlyList<string> FilteredKeys { get; init; } = [];
    public int PageIndex { get; init; }
    public IReadOnlyList<RepeaterGroupInfo> Groups { get; init; } = [];
}

internal static class CollectionViewEvaluator
{
    internal static int ClampPageIndex(int index, int? size, int count) => size is int pageSize && pageSize > 0 && count > 0 ? Math.Clamp(index, 0, (count - 1) / pageSize) : 0;

    private const int MaxFields = 8;
    private const int MaxSearchLength = 256;

    public static DataDiagnostic? Validate(CollectionView? view, IReadOnlyList<PrototypeVariable> variables)
    {
        if (view is null) return null;
        if (view.SearchFields is null || view.Sort is null || view.SearchFields.Count > MaxFields ||
            view.Sort.Count > MaxFields || view.SearchText?.Length > MaxSearchLength ||
            view.PageIndex < 0 || view.PageSize is < 1 or > DataBindingEvaluator.MaxRepeaterItems ||
            view.PageSize is null && view.PageIndex != 0 || !Enum.IsDefined(view.Selection))
            return Invalid("Invalid search, sort, page or selection configuration.");
        try
        {
            foreach (var binding in view.SearchFields)
                if (binding is null || binding.Operation != DataOperation.Value || PrototypeBehavior.DatasetType(binding) != PrototypeValueType.String)
                    return Invalid("Search fields must be typed string paths.");
            foreach (var sort in view.Sort)
                if (sort?.Binding is null || sort.Binding.Operation != DataOperation.Value)
                    return Invalid("Sort requires scalar value paths.");
                else _ = PrototypeBehavior.DatasetType(sort.Binding);
            if (view.GroupBy is { } group)
            {
                if (group.Operation != DataOperation.Value) return Invalid("Group requires a scalar value path.");
                _ = PrototypeBehavior.DatasetType(group);
            }
            if (!string.IsNullOrWhiteSpace(view.SearchText) && view.SearchFields.Count == 0)
                return Invalid("Nonempty search requires at least one field.");
            if (view.Filter is { } filter)
            {
                var types = variables.Where(v => v.Scope == PrototypeVariableScope.Global).ToDictionary(v => v.Id, v => v.Type);
                PrototypeValueType Variable(Guid id) => types.TryGetValue(id, out var type) ? type : throw InvalidSource();
                PrototypeBehavior.RequireType(BehaviorExpressions.Infer(filter, new(Variable, _ => throw InvalidSource(),
                    (_, _) => throw InvalidSource(), HasItemContext: true)), PrototypeValueType.Boolean);
                if (BehaviorExpressions.Descendants(filter).Any(e => e is BehaviorItemReference { Parent: true }))
                    return Invalid("A collection filter cannot depend on an unavailable parent context.");
            }
        }
        catch (BehaviorEvaluationException error) { return Invalid(error.Message); }
        return null;
    }

    public static CollectionViewResult Evaluate(IReadOnlyList<RepeaterItemContext> source, CollectionView? view,
        IReadOnlyList<PrototypeVariable> variables, long budget,
        Func<Guid, PrototypeValue>? variableValue = null)
    {
        if (view is null) return new(source, source.Count, 0) { FilteredKeys = source.Select(item => item.Key).ToArray() };
        if (Validate(view, variables) is { } invalid) return new([], 0, 0, invalid);
        var query = NormalizeSearchText(view.SearchText);
        var defaults = variables.Where(v => v.Scope == PrototypeVariableScope.Global).ToDictionary(v => v.Id, v => v.InitialValue);
        long work = 0;
        var filterWork = view.Filter is null ? 0 : BehaviorExpressions.Descendants(view.Filter)
            .Sum(expression => expression is BehaviorItemReference item ? 1 + item.Binding.Path.Count : 1);
        var fieldWork = view.SearchFields.Sum(b => b.Path.Count + 1) +
            view.Sort.Sum(b => b.Binding.Path.Count + 1) + (view.GroupBy?.Path.Count + 1 ?? 0);
        void Spend(long amount)
        {
            work += amount;
            if (work > budget) throw new BehaviorEvaluationException("DATA_REPEATER_LIMIT", "Collection view exceeds its shared work budget.");
        }
        try
        {
            var rows = new List<(RepeaterItemContext Item, PrototypeValue[] Sort, PrototypeValue? Group)>();
            foreach (var item in source)
            {
                Spend(filterWork + fieldWork + 1);
                if (view.Filter is { } filter && !BehaviorExpressions.Evaluate(filter, new(
                    variableValue ?? (id => defaults.TryGetValue(id, out var value) ? value : throw InvalidSource()),
                    _ => throw InvalidSource(), (_, _) => throw InvalidSource(), Item: item)).RequireBoolean()) continue;
                if (query.Length > 0 && !view.SearchFields.Any(b =>
                    NormalizeSearchText(PrototypeBehavior.ReadItem(item.Item, b).RequireString())
                        .Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                var keys = view.Sort.Select(s => PrototypeBehavior.ReadItem(item.Item, s.Binding)).ToArray();
                var group = view.GroupBy is { } groupBinding ? PrototypeBehavior.ReadItem(item.Item, groupBinding) : null;
                rows.Add((item, keys, group));
            }
            // The final source-index comparison is a deterministic tie breaker.
            // Sorting cost is charged before invoking the sort so a thrown comparer
            // cannot be wrapped by Array.Sort as an unrelated exception.
            if (view.Sort.Count > 0 && rows.Count > 1)
            {
                Spend((long)rows.Count * view.Sort.Count * (int)Math.Ceiling(Math.Log2(rows.Count)));
                rows.Sort((left, right) =>
                {
                    for (var i = 0; i < view.Sort.Count; i++)
                    {
                        var comparison = Compare(left.Sort[i], right.Sort[i]);
                        if (comparison != 0) return view.Sort[i].Descending ? -comparison : comparison;
                    }
                    return left.Item.Index.CompareTo(right.Item.Index);
                });
            }
            if (view.GroupBy is not null)
            {
                Spend(rows.Count);
                // Groups retain their first sorted occurrence order; records within
                // each group retain their stable sort order.
                rows = rows.GroupBy(row => row.Group).SelectMany(group => group).ToList();
            }
            var count = rows.Count;
            var ordered = rows.Select((row, index) => row.Item with
            { Index = index, Count = count, GroupKey = row.Group is null ? null : GroupKey(row.Group) });
            var pageIndex = ClampPageIndex(view.PageIndex, view.PageSize, count);
            if (view.PageSize is int size)
                ordered = ordered.Skip(pageIndex * size).Take(size);
            var page = ordered.ToArray();
            IReadOnlyList<RepeaterGroupInfo> groups = [];
            if (view.GroupBy is not null)
            {
                Spend(count + page.Length);
                var pageGroups = page.ToLookup(item => item.GroupKey);
                var firstPageIndex = page.FirstOrDefault()?.Index ?? 0;
                var grouped = rows.GroupBy(row => row.Group!).ToArray();
                var start = 0;
                var list = new List<RepeaterGroupInfo>(grouped.Length);
                for (var index = 0; index < grouped.Length; index++)
                {
                    var group = grouped[index];
                    var key = GroupKey(group.Key);
                    var keys = group.Select(row => row.Item.Key).ToArray();
                    var visible = pageGroups[key].Select(item => item.Key).ToArray();
                    list.Add(new(key, GroupLabel(group.Key), index, grouped.Length, keys, visible,
                        visible.Length != 0 && start < firstPageIndex));
                    start += keys.Length;
                }
                groups = list;
            }
            return new(page, count, work) { PageIndex = pageIndex, FilteredKeys = rows.Select(row => row.Item.Key).ToArray(), Groups = groups };
        }
        catch (BehaviorEvaluationException error)
        {
            return new([], 0, work, new(error.Code == "DATA_REPEATER_LIMIT" ? error.Code : "DATA_COLLECTION_VIEW", error.Message));
        }
    }

    // Normalize only for matching; preserve authored values and the runtime query.
    private static string NormalizeSearchText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var normalized = new StringBuilder(text.Length);
        Span<char> utf16 = stackalloc char[2];
        var pendingSpace = false;
        foreach (var rune in text.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark) continue;
            if (Rune.IsWhiteSpace(rune))
            {
                pendingSpace = normalized.Length > 0;
                continue;
            }
            if (pendingSpace) normalized.Append(' ');
            pendingSpace = false;
            normalized.Append(utf16[..rune.EncodeToUtf16(utf16)]);
        }
        return normalized.ToString();
    }

    private static int Compare(PrototypeValue left, PrototypeValue right) => left.Type switch
    {
        PrototypeValueType.String => Math.Sign(StringComparer.Ordinal.Compare(left.String, right.String)),
        PrototypeValueType.Boolean => Nullable.Compare(left.Boolean, right.Boolean),
        _ => Nullable.Compare(left.Number, right.Number)
    };

    private static string GroupKey(PrototypeValue value) => value.IsNull ? "null:" + value.Type : value.Type switch
    {
        PrototypeValueType.String => "s:" + value.String,
        PrototypeValueType.Number => "n:" + (value.Number == 0 ? "0" : value.Number?.ToString("R", CultureInfo.InvariantCulture)),
        _ => value.Boolean == true ? "b:true" : "b:false"
    };

    private static string GroupLabel(PrototypeValue value) => value.IsNull ? "(empty)" : value.Type switch
    {
        PrototypeValueType.String => value.String!,
        PrototypeValueType.Number => value.Number!.Value.ToString("R", CultureInfo.InvariantCulture),
        _ => value.Boolean == true ? "true" : "false"
    };

    private static DataDiagnostic Invalid(string message) => new("INVALID_COLLECTION_VIEW", message);
    private static BehaviorEvaluationException InvalidSource() => new("INVALID_COLLECTION_VIEW", "Collection filters may read item fields, metadata and declared prototype variables only.");
}
