using System.Text.Json.Serialization;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Preview;

public enum CollectionActionOperation
{
    SetView, ResetView, SetSearch, SetSort, SetPage, NextPage, PreviousPage, SetPageSize,
    SelectItem, ToggleItem, SelectAll, ClearSelection,
    ExpandGroup, CollapseGroup, ToggleGroup, ExpandAllGroups, CollapseAllGroups, SelectGroup, ClearGroupSelection,
    UpdateItem, InsertItem, RemoveItem, MoveItem, ResetDataset
}

public enum CollectionSelectionScope { VisiblePage, Filtered, All }
public enum CollectionItemTarget { CurrentItem, ExplicitKey, SelectedItems, CapturedItem }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CollectionFieldExpression([property: JsonRequired] IReadOnlyList<DataPathSegment> Path,
    [property: JsonRequired] BehaviorExpression Expression);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CollectionAction([property: JsonRequired] Guid RepeaterId,
    [property: JsonRequired] CollectionActionOperation Operation) : PreviewAction
{
    public BehaviorExpression? Expression { get; init; }
    public CollectionView? View { get; init; }
    public IReadOnlyList<CollectionSort>? Sort { get; init; }
    public CollectionSelectionScope? Scope { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CollectionItemTarget? Target { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CollectionFieldExpression>? Changes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? DestinationRepeaterId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BehaviorExpression? DestinationParentKey { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BehaviorExpression? BeforeKey { get; init; }
    [JsonIgnore]
    public bool IsMutation => Operation is CollectionActionOperation.UpdateItem or CollectionActionOperation.InsertItem or
        CollectionActionOperation.RemoveItem or CollectionActionOperation.MoveItem or CollectionActionOperation.ResetDataset;

    public IEnumerable<BehaviorExpression> MutationExpressions()
        => (Changes ?? []).Select(change => change.Expression)
            .Concat(DestinationParentKey is { } parentKey ? new[] { parentKey } : [])
            .Concat(BeforeKey is { } beforeKey ? new[] { beforeKey } : []);

    internal void Validate(BehaviorTypeContext context, IReadOnlyList<PrototypeVariable> variables)
    {
        if (RepeaterId == Guid.Empty || !Enum.IsDefined(Operation) ||
            Scope is { } scope && !Enum.IsDefined(scope) ||
            (Operation == CollectionActionOperation.SetView) != (View is not null) ||
            (Operation == CollectionActionOperation.SetSort) != (Sort is not null) ||
            Scope is not null && Operation is not (CollectionActionOperation.SelectAll or CollectionActionOperation.ClearSelection) ||
            Operation == CollectionActionOperation.SelectAll && Scope is null)
            throw Invalid();
        if (IsMutation)
        {
            ValidateMutation(context);
            return;
        }
        if (Target is not null || Changes is not null || DestinationRepeaterId is not null || DestinationParentKey is not null || BeforeKey is not null)
            throw Invalid();
        var type = Operation switch
        {
            CollectionActionOperation.SetSearch or CollectionActionOperation.SelectItem or CollectionActionOperation.ToggleItem or
                CollectionActionOperation.ExpandGroup or CollectionActionOperation.CollapseGroup or CollectionActionOperation.ToggleGroup or
                CollectionActionOperation.SelectGroup or CollectionActionOperation.ClearGroupSelection => PrototypeValueType.String,
            CollectionActionOperation.SetPage or CollectionActionOperation.SetPageSize => PrototypeValueType.Number,
            _ => (PrototypeValueType?)null
        };
        if (Expression is not null)
        {
            if (type is null) throw Invalid();
            PrototypeBehavior.RequireType(BehaviorExpressions.Infer(Expression, context), type.Value);
        }
        else if (type is not null && !(context.HasItemContext && Operation is (CollectionActionOperation.SelectItem or CollectionActionOperation.ToggleItem)) &&
            !(context.HasGroupContext && Operation is (CollectionActionOperation.ExpandGroup or CollectionActionOperation.CollapseGroup or CollectionActionOperation.ToggleGroup or CollectionActionOperation.SelectGroup or CollectionActionOperation.ClearGroupSelection)))
            throw Invalid();
        if (CollectionViewEvaluator.Validate(View ?? (Sort is null ? null : new CollectionView { Sort = Sort }), variables) is { } error)
            throw new BehaviorEvaluationException(error.Code, error.Message);
    }

    private void ValidateMutation(BehaviorTypeContext context)
    {
        var itemOperation = Operation is CollectionActionOperation.UpdateItem or CollectionActionOperation.RemoveItem or CollectionActionOperation.MoveItem;
        var fieldOperation = Operation is CollectionActionOperation.UpdateItem or CollectionActionOperation.InsertItem;
        if (itemOperation != (Target is not null) ||
            Target is { } target && !Enum.IsDefined(target) ||
            (Target == CollectionItemTarget.ExplicitKey) != (Expression is not null) ||
            Target == CollectionItemTarget.CurrentItem && !context.HasItemContext ||
            Operation == CollectionActionOperation.MoveItem && Target == CollectionItemTarget.SelectedItems ||
            fieldOperation != (Changes is not null) ||
            Changes is { Count: < 1 or > 100 } ||
            (Operation == CollectionActionOperation.MoveItem) != (DestinationRepeaterId is not null) ||
            DestinationRepeaterId == Guid.Empty ||
            DestinationRepeaterId is Guid destination && context.Collection?.Invoke(destination) != true ||
            Operation != CollectionActionOperation.MoveItem && (BeforeKey is not null || DestinationParentKey is not null))
            throw Invalid();
        foreach (var key in new[] { Expression, DestinationParentKey, BeforeKey })
            if (key is not null) PrototypeBehavior.RequireType(BehaviorExpressions.Infer(key, context), PrototypeValueType.String);
        foreach (var change in Changes ?? [])
        {
            if (change is null || DataBindingEvaluator.Validate(new DataBinding(change.Path)) is not null ||
                change.Path.Count == 0 || change.Path.Any(segment => segment is not DataProperty))
                throw new BehaviorEvaluationException("INVALID_ITEM_PATH", "Mutation paths must be nonempty object property paths.");
            _ = BehaviorExpressions.Infer(change.Expression, context with { HasItemContext = context.HasItemContext || Operation == CollectionActionOperation.UpdateItem });
        }
    }

    internal CollectionAction Freeze() => this with
    {
        Expression = Expression is null ? null : PrototypeBehavior.FreezeExpression(Expression),
        View = View is null ? null : FreezeView(View),
        Sort = Sort is null ? null : Array.AsReadOnly(Sort.Select(FreezeSort).ToArray()),
        Changes = Changes is null ? null : Array.AsReadOnly(Changes.Select(change => change with
        {
            Path = Array.AsReadOnly(change.Path.ToArray()), Expression = PrototypeBehavior.FreezeExpression(change.Expression)
        }).ToArray()),
        DestinationParentKey = DestinationParentKey is null ? null : PrototypeBehavior.FreezeExpression(DestinationParentKey),
        BeforeKey = BeforeKey is null ? null : PrototypeBehavior.FreezeExpression(BeforeKey)
    };

    internal static CollectionView FreezeView(CollectionView view) => view with
    {
        Filter = view.Filter is null ? null : PrototypeBehavior.FreezeExpression(view.Filter),
        SearchFields = Array.AsReadOnly(view.SearchFields.Select(FreezeBinding).ToArray()),
        Sort = Array.AsReadOnly(view.Sort.Select(FreezeSort).ToArray()),
        GroupBy = view.GroupBy is null ? null : FreezeBinding(view.GroupBy)
    };
    private static CollectionSort FreezeSort(CollectionSort sort) => sort with { Binding = FreezeBinding(sort.Binding) };
    private static DataBinding FreezeBinding(DataBinding binding) => binding with { Path = Array.AsReadOnly(binding.Path.ToArray()) };
    internal static BehaviorEvaluationException Invalid() => new("INVALID_COLLECTION_ACTION", "Collection action arguments do not match its operation.");
}
