using FigVam.Domain.Components;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

// Persisted document equality: order matters for sequences, not for keyed maps.
// Projection-only NodeStructure fields are deliberately excluded, just as in the journal.
public static class DocumentStructuralEquality
{
    public static bool Equal<T>(T? left, T? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        if (left.GetType() != right.GetType() && left is not IReadOnlyList<Guid>) return false;
        return (left, right) switch
        {
            (DocumentStructure a, DocumentStructure b) =>
                a.Id == b.Id && a.Name == b.Name && a.CoverAssetId == b.CoverAssetId && a.Intent == b.Intent && a.Profile == b.Profile &&
                Seq(a.Pages, b.Pages) && Seq(a.Screens, b.Screens) && Seq(a.Nodes, b.Nodes) &&
                Seq(ResourceFolders.Explicit(a, ResourceFolders.Tokens), ResourceFolders.Explicit(b, ResourceFolders.Tokens)) &&
                Seq(ResourceFolders.Explicit(a, ResourceFolders.Images), ResourceFolders.Explicit(b, ResourceFolders.Images)) &&
                Seq(a.Guides, b.Guides) && Seq(a.Assets, b.Assets) && Seq(a.Fonts, b.Fonts) && Seq(a.Scenarios, b.Scenarios) && Seq(a.PrototypeVariables, b.PrototypeVariables) &&
                Seq(a.Datasets, b.Datasets) && Seq(a.Tokens, b.Tokens) && Seq(a.Styles, b.Styles) &&
                Seq(a.ComponentDefinitions, b.ComponentDefinitions) && Seq(a.ComponentInstances, b.ComponentInstances) &&
                Seq(InstalledLibraries.Of(a), InstalledLibraries.Of(b)),
            (InstalledLibrary a, InstalledLibrary b) => a.SourceDocumentId == b.SourceDocumentId && a.Name == b.Name &&
                a.Version == b.Version && a.Sha256 == b.Sha256 && Map(a.IdentityMap, b.IdentityMap),
            (PageStructure a, PageStructure b) => a.Id == b.Id && a.Name == b.Name && Seq(a.ScreenIds, b.ScreenIds),
            (ScreenStructure a, ScreenStructure b) =>
                a.Id == b.Id && a.Name == b.Name && a.Intent == b.Intent && a.Dimensions == b.Dimensions &&
                Seq(a.ChildIds, b.ChildIds) && Seq(a.Variants, b.Variants) && Seq(a.Guides, b.Guides),
            (NodeStructure a, NodeStructure b) =>
                a.Id == b.Id && a.Kind == b.Kind && a.Name == b.Name && a.SemanticKey == b.SemanticKey && a.Intent == b.Intent &&
                Seq(a.ChildIds, b.ChildIds) && Map(a.Properties, b.Properties) && Map(a.DataBindings, b.DataBindings) && Map(a.PrototypeBindings, b.PrototypeBindings) &&
                Equal(a.Repeater, b.Repeater) && Equal(a.TabControl, b.TabControl) && Equal(a.ControlTemplate, b.ControlTemplate),
            (NodePathValue a, NodePathValue b) => a.Closed == b.Closed && Seq(a.Points, b.Points),
            (NodeLinearGradientValue a, NodeLinearGradientValue b) => a.Angle == b.Angle && Seq(a.Stops, b.Stops),
            (NodeFillsValue a, NodeFillsValue b) => Seq(a.Layers, b.Layers),
            (NodeEffectsValue a, NodeEffectsValue b) => Seq(a.Layers, b.Layers),
            (NodeRichTextValue a, NodeRichTextValue b) => Seq(a.Runs, b.Runs),
            (LiteralTokenValue a, LiteralTokenValue b) => Equal(a.Value, b.Value),
            (FillValue a, FillValue b) => Equal(a.Paint, b.Paint),
            (FillLayer a, FillLayer b) => a.Id == b.Id && a.Enabled == b.Enabled && a.TokenId == b.TokenId && Equal(a.Paint, b.Paint),
            (LinearPaint a, LinearPaint b) => a.Angle == b.Angle && Seq(a.Stops, b.Stops),
            (RadialPaint a, RadialPaint b) => a.CenterX == b.CenterX && a.CenterY == b.CenterY && Seq(a.Stops, b.Stops),
            (NodeDataBinding a, NodeDataBinding b) => a.DatasetId == b.DatasetId && Equal(a.Binding, b.Binding) && Equal(a.Match, b.Match),
            (DataBinding a, DataBinding b) =>
                a.Operation == b.Operation && a.ExpectedType == b.ExpectedType && Seq(a.Path, b.Path),
            (RepeaterItemBinding a, RepeaterItemBinding b) =>
                a.NodeId == b.NodeId && a.Property == b.Property && Equal(a.Binding, b.Binding) && Equal(a.Match, b.Match),
            (ComponentParameterBinding a, ComponentParameterBinding b) => a.ParameterId == b.ParameterId && a.NodeId == b.NodeId && a.Property == b.Property && Equal(a.Match, b.Match),
            (BindingMatch a, BindingMatch b) => Seq(a.Cases, b.Cases) && Equal(a.Otherwise, b.Otherwise),
            (NodeRepeater a, NodeRepeater b) =>
                a.DatasetId == b.DatasetId && a.TemplateNodeId == b.TemplateNodeId && a.EmptyViewNodeId == b.EmptyViewNodeId &&
                Equal(a.Items, b.Items) && Seq(a.Bindings, b.Bindings) && a.ItemKey == b.ItemKey && a.UseParentItem == b.UseParentItem && a.GroupHeaderTemplateNodeId == b.GroupHeaderTemplateNodeId && Equal(a.View, b.View),
            (TabControlDefinition a, TabControlDefinition b) =>
                a.DefaultTabId == b.DefaultTabId && a.Placement == b.Placement &&
                Seq(a.Tabs, b.Tabs) && Equal(a.HeaderTemplate, b.HeaderTemplate),
            (TabItem a, TabItem b) =>
                a.ContentNodeId == b.ContentNodeId && a.Title == b.Title && a.Enabled == b.Enabled &&
                Map(a.HeaderParameters, b.HeaderParameters) && Equal(a.HeaderTemplate, b.HeaderTemplate),
            (ControlTemplateConfiguration a, ControlTemplateConfiguration b) => Equal(a.Full, b.Full) && Map(a.PartTemplates, b.PartTemplates),
            (ControlTemplateUse a, ControlTemplateUse b) => Equal(a.Assignment, b.Assignment) && Map(a.ParameterOverrides, b.ParameterOverrides),
            (ControlTemplateAssignment a, ControlTemplateAssignment b) =>
                a.DefinitionId == b.DefinitionId && Map(a.ContextBindings, b.ContextBindings) && Seq(a.StateVariants, b.StateVariants),
            (ControlTemplateMetadata a, ControlTemplateMetadata b) => a.ControlKind == b.ControlKind && Map(a.Roles, b.Roles) && Seq(a.GeometryBindings, b.GeometryBindings) &&
                Seq(a.TextBindings, b.TextBindings) && a.OmitEmptyLabel == b.OmitEmptyLabel,
            (ScreenVariant a, ScreenVariant b) => a.Id == b.Id && a.Name == b.Name && a.WidthRange == b.WidthRange && Seq(a.Overrides, b.Overrides),
            (ScreenPropertyOverride a, ScreenPropertyOverride b) =>
                a.NodeId == b.NodeId && a.Property == b.Property && Equal(a.Value, b.Value),
            (DocumentGuide a, DocumentGuide b) => a.Id == b.Id && System.Text.Json.JsonElement.DeepEquals(a.Definition, b.Definition),
            (DocumentFontFamily a, DocumentFontFamily b) => a.Id == b.Id && a.Name == b.Name && Seq(a.Faces, b.Faces),
            (PreviewScenario a, PreviewScenario b) =>
                a.Id == b.Id && a.ScreenId == b.ScreenId && a.NodeId == b.NodeId && a.Event == b.Event && a.InteractionPointId == b.InteractionPointId && Seq(a.Actions, b.Actions),
            (SetVariable a, SetVariable b) => a.VariableId == b.VariableId && Equal(a.Expression, b.Expression),
            (CollectionAction a, CollectionAction b) => a.RepeaterId == b.RepeaterId && a.Operation == b.Operation && a.Scope == b.Scope && a.Target == b.Target && Equal(a.Expression, b.Expression) && Equal(a.View, b.View) && (a.Sort is null || b.Sort is null ? a.Sort is null && b.Sort is null : Seq(a.Sort, b.Sort)) && (a.Changes is null || b.Changes is null ? a.Changes is null && b.Changes is null : Seq(a.Changes, b.Changes)) && a.DestinationRepeaterId == b.DestinationRepeaterId && Equal(a.DestinationParentKey, b.DestinationParentKey) && Equal(a.BeforeKey, b.BeforeKey),
            (CollectionFieldExpression a, CollectionFieldExpression b) => Seq(a.Path, b.Path) && Equal(a.Expression, b.Expression),
            (CollectionView a, CollectionView b) => Equal(a.Filter, b.Filter) && a.SearchText == b.SearchText && Seq(a.SearchFields, b.SearchFields) && Seq(a.Sort, b.Sort) && Equal(a.GroupBy, b.GroupBy) && a.PageIndex == b.PageIndex && a.PageSize == b.PageSize && a.Selection == b.Selection,
            (CollectionSort a, CollectionSort b) => a.Descending == b.Descending && Equal(a.Binding, b.Binding),
            (ConditionalAction a, ConditionalAction b) => Equal(a.Condition, b.Condition) && Seq(a.ThenActions, b.ThenActions) && Seq(a.ElseActions, b.ElseActions),
            (BehaviorCollectionReference a, BehaviorCollectionReference b) => a.RepeaterId == b.RepeaterId && a.Field == b.Field && a.Scope == b.Scope && Equal(a.SortField, b.SortField) && Equal(a.SelectedItemBinding, b.SelectedItemBinding),
            (BehaviorDatasetReference a, BehaviorDatasetReference b) => a.DatasetId == b.DatasetId && Equal(a.Binding, b.Binding) && Equal(a.Filter, b.Filter),
            (BehaviorItemReference a, BehaviorItemReference b) => a.Parent == b.Parent && a.UseBindingContext == b.UseBindingContext && Equal(a.Binding, b.Binding),
            (BehaviorUnary a, BehaviorUnary b) => a.Operation == b.Operation && Equal(a.Operand, b.Operand),
            (BehaviorBinary a, BehaviorBinary b) => a.Operation == b.Operation && Equal(a.Left, b.Left) && Equal(a.Right, b.Right),
            (BehaviorIf a, BehaviorIf b) => Equal(a.Condition, b.Condition) && Equal(a.Then, b.Then) && Equal(a.Else, b.Else),
            (DesignToken a, DesignToken b) =>
                a.Id == b.Id && a.Name == b.Name && a.Type == b.Type && a.Category == b.Category && Map(a.Values, b.Values),
            (DesignStyle a, DesignStyle b) =>
                a.Id == b.Id && a.Name == b.Name && a.Type == b.Type && a.BasedOnStyleId == b.BasedOnStyleId && Map(a.Fields, b.Fields),
            (ComponentDefinition a, ComponentDefinition b) =>
                a.Id == b.Id && a.Name == b.Name && a.Description == b.Description && a.RootNodeId == b.RootNodeId &&
                Seq(a.Parameters, b.Parameters) && Seq(a.Slots, b.Slots) && Seq(a.Variants, b.Variants) &&
                Seq(a.Bindings, b.Bindings) && Seq(a.InteractionPoints, b.InteractionPoints) && Equal(a.ControlTemplate, b.ControlTemplate),
            (ComponentParameter a, ComponentParameter b) =>
                a.Id == b.Id && a.Name == b.Name && a.Type == b.Type && Equal(a.DefaultValue, b.DefaultValue) &&
                a.TokenType == b.TokenType && a.TokenCategory == b.TokenCategory && a.StyleType == b.StyleType &&
                Seq(a.EnumValues, b.EnumValues),
            (ComponentVariant a, ComponentVariant b) =>
                a.Id == b.Id && a.Name == b.Name && a.Kind == b.Kind && a.BaseVariantId == b.BaseVariantId &&
                Map(a.ParameterChanges, b.ParameterChanges),
            (ComponentInstance a, ComponentInstance b) =>
                a.NodeId == b.NodeId && a.DefinitionId == b.DefinitionId && a.VariantId == b.VariantId &&
                Map(a.ParameterOverrides, b.ParameterOverrides) && Map(a.SlotContent, b.SlotContent),
            (IReadOnlyList<Guid> a, IReadOnlyList<Guid> b) => Seq(a, b),
            // Remaining persisted values are scalar records (including the polymorphic
            // property, token-expression, component-value and preview-action leaves).
            _ => EqualityComparer<T>.Default.Equals(left, right)
        };
    }

    private static bool Seq<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Count != right.Count) return false;
        using var a = left.GetEnumerator();
        using var b = right.GetEnumerator();
        while (a.MoveNext())
            if (!b.MoveNext() || !Equal(a.Current, b.Current)) return false;
        return !b.MoveNext();
    }

    private static bool Map<TKey, TValue>(IReadOnlyDictionary<TKey, TValue>? left, IReadOnlyDictionary<TKey, TValue>? right)
        where TKey : notnull
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Count != right.Count) return false;
        // The serialized key identity is ordinal/default, even when a caller
        // supplies a dictionary with a custom comparer.
        var keys = right.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var (key, value) in left)
            if (!keys.TryGetValue(key, out var other) || !Equal(value, other)) return false;
        return true;
    }
}
