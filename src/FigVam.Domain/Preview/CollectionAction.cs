using System.Text.Json.Serialization;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Preview;

public enum CollectionActionOperation
{
    SetView, ResetView, SetSearch, SetSort, SetPage, NextPage, PreviousPage, SetPageSize,
    SelectItem, ToggleItem, SelectAll, ClearSelection,
    ExpandGroup, CollapseGroup, ToggleGroup, ExpandAllGroups, CollapseAllGroups, SelectGroup, ClearGroupSelection
}

public enum CollectionSelectionScope { VisiblePage, Filtered, All }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CollectionAction([property: JsonRequired] Guid RepeaterId,
    [property: JsonRequired] CollectionActionOperation Operation) : PreviewAction
{
    public BehaviorExpression? Expression { get; init; }
    public CollectionView? View { get; init; }
    public IReadOnlyList<CollectionSort>? Sort { get; init; }
    public CollectionSelectionScope? Scope { get; init; }

    internal void Validate(BehaviorTypeContext context, IReadOnlyList<PrototypeVariable> variables)
    {
        if (RepeaterId == Guid.Empty || !Enum.IsDefined(Operation) ||
            Scope is { } scope && !Enum.IsDefined(scope) ||
            (Operation == CollectionActionOperation.SetView) != (View is not null) ||
            (Operation == CollectionActionOperation.SetSort) != (Sort is not null) ||
            Scope is not null && Operation is not (CollectionActionOperation.SelectAll or CollectionActionOperation.ClearSelection) ||
            Operation == CollectionActionOperation.SelectAll && Scope is null)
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

    internal CollectionAction Freeze() => this with
    {
        Expression = Expression is null ? null : PrototypeBehavior.FreezeExpression(Expression),
        View = View is null ? null : FreezeView(View),
        Sort = Sort is null ? null : Array.AsReadOnly(Sort.Select(FreezeSort).ToArray())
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
