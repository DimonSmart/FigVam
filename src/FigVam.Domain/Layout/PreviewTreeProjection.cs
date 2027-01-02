using System.Collections.Immutable;
using System.Security.Cryptography;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Domain.Preview;

namespace FigVam.Domain.Layout;

public sealed record PreviewPropertyOrigin(string Kind, Guid? SourceId = null, string? Name = null,
    Guid? ParameterId = null, Guid? VariantId = null, string? Detail = null,
    IReadOnlyList<Guid>? RelatedIds = null);

public sealed record PreviewPropertyOriginEntry(Guid InstanceId, Guid NodeId, string Property,
    PreviewPropertyOrigin Origin);

public sealed record PreviewInteractionOccurrence(Guid InstanceSourceId, Guid ConsumerId, Guid PointId, Guid TriggerId, Guid ConsumerScope);

/// <summary>Revision-pinned control state, design options and projection observers.</summary>
public sealed record PreviewProjectionOptions
{
    public IReadOnlyDictionary<Guid, Guid?>? TabSelections { get; init; }
    public IReadOnlyDictionary<Guid, ControlVisualState>? TabHeaderStates { get; init; }
    public bool ExpandComponents { get; init; } = true;
    public Action<Guid, Guid, Guid>? RuntimeOccurrence { get; init; }
    public IReadOnlyDictionary<Guid, double>? NumericValues { get; init; }
    public IReadOnlyDictionary<Guid, ControlVisualState>? ControlPartStates { get; init; }
    public IReadOnlyList<ControlPartStateOverride>? SemanticPartStates { get; init; }
    public IDictionary<(Guid ControlId, Guid SourceTabId), Guid>? TabAliases { get; init; }
    public IReadOnlyDictionary<Guid, string?>? ToggleValues { get; init; }
    public IReadOnlyDictionary<Guid, string?>? TextValues { get; init; }
    public IReadOnlyDictionary<Guid, PreviewDisclosureState>? DisclosureStates { get; init; }
    public IReadOnlyDictionary<Guid, string?>? DisclosureValues { get; init; }
    public IReadOnlyDictionary<Guid, PreviewControlPopupContent>? DisclosurePopups { get; init; }
    public DateOnly? PreviewToday { get; init; }
    public Func<NodeStructure, Guid, Action<string, PreviewPropertyOrigin>?, NodeStructure>? ApplyBehavior { get; init; }
    public Action<Guid, RepeaterItemContext>? RuntimeItem { get; init; }
    public Func<Guid, CollectionView?, CollectionView?>? CollectionView { get; init; }
    public Func<Guid, PrototypeValue>? CollectionVariable { get; init; }
    public Action<Guid, RepeaterCollectionInfo>? RuntimeCollection { get; init; }
    public Func<Guid, string, bool>? GroupExpanded { get; init; }
    public Action<Guid, RepeaterGroupContext>? RuntimeGroup { get; init; }
    public Action<Guid, Guid>? VisualOccurrence { get; init; }
    public Action<Guid, string, PreviewPropertyOrigin>? PropertyOrigin { get; init; }
    public IReadOnlyDictionary<(Guid NodeId, string Property), IReadOnlyList<PreviewPropertyOrigin>>? SourcePropertyOrigins { get; init; }
    public IReadOnlyDictionary<Guid, IReadOnlySet<Guid>>? TemporaryParameterOverrides { get; init; }
    public Action<Guid, Guid, Guid, Guid?, string?, Guid?, Guid?>? RuntimeAddress { get; init; }
    public Func<BehaviorExpression, Guid, RepeaterItemContext?, PrototypeValue>? EvaluateParameter { get; init; }
    public Action<PreviewInteractionOccurrence>? RuntimeInteraction { get; init; }
    public int? DesignCollectionLimit { get; init; }
    public Guid? DesignSampleTemplate { get; init; }
    public int DesignSampleIndex { get; init; }
    public bool ExpandDesignComponents { get; init; }
}

// A transient, screen-local tree. Occurrences have deterministic IDs so
// paginated layout, headless capture and live Preview see the same tree.
public static class PreviewTreeProjection
{
    public static DocumentStructure Expand(DocumentStructure document, Guid screenId, INodeProfile profile, Guid? datasetId, TokenTheme theme, List<LayoutDiagnostic> diagnostics, PreviewProjectionOptions? options = null)
    {
        options ??= new();
        document = BindingContexts.Compile(document, profile);
        var expandInstances = options.ExpandComponents || options.ExpandDesignComponents;
        var expandCollections = options.ExpandComponents || options.DesignCollectionLimit is not null || options.DesignSampleTemplate is not null;
        if (options.ApplyBehavior is null && !document.Nodes.Any(n => n.TabControl is not null || n.Kind == "NumericInput" || n.Kind == "Button" || n.Kind == "TextInput" || ControlTemplateContracts.IsToggle(n.Kind) || ControlTemplateContracts.IsRange(n.Kind) || ControlTemplateContracts.IsDisclosure(n.Kind)) &&
            options.SemanticPartStates?.Count is not > 0 && options.ControlPartStates?.Count is not > 0 &&
            (!expandInstances || document.ComponentInstances.Count == 0) &&
            (!expandCollections || !document.Nodes.Any(n => n.Repeater is not null)))
            return document;
        return new Projection(document, screenId, profile, datasetId, theme, diagnostics, options, expandInstances).Run();
    }

    private sealed class Projection(DocumentStructure document, Guid screenId, INodeProfile profile, Guid? datasetId, TokenTheme theme, List<LayoutDiagnostic> diagnostics, PreviewProjectionOptions options, bool expandInstances)
    {
        private readonly ScreenStructure screen = document.Screens.Single(s => s.Id == screenId);
        private readonly ComponentNodeIndex sourceNodes = new ComponentNodeIndex(document.Nodes);
        private IReadOnlyDictionary<Guid, NodeStructure> original => sourceNodes.ById;
        private readonly ImmutableDictionary<Guid, NodeStructure> noReplacements = ImmutableDictionary<Guid, NodeStructure>.Empty;
        private readonly Dictionary<Guid, ComponentInstance> instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        private readonly Dictionary<Guid, ComponentDefinition> definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        private readonly ComponentModel model = ComponentModel.FromDocument(document);
        private readonly Dictionary<Guid, ResolvedComponent> resolved = new Dictionary<Guid, ResolvedComponent>();
        private readonly Dictionary<Guid, HashSet<Guid>> definitionMembers = new Dictionary<Guid, HashSet<Guid>>();
        private readonly Dictionary<Guid, NodeRepeaterResult> evaluated = new Dictionary<Guid, NodeRepeaterResult>();
        private readonly Dictionary<Guid, NodeStructure> result = new Dictionary<Guid, NodeStructure>();
        private readonly Dictionary<(Guid InstanceId, Guid NodeId, string Property), PreviewPropertyOrigin> componentPropertyOrigins = new Dictionary<(Guid InstanceId, Guid NodeId, string Property), PreviewPropertyOrigin>();
        private readonly Dictionary<Guid, Dictionary<string, List<PreviewPropertyOrigin>>> occurrencePropertyOrigins = new Dictionary<Guid, Dictionary<string, List<PreviewPropertyOrigin>>>();
        private readonly Dictionary<(Guid Scope, Guid Parameter), NodePropertyValue?> dynamicParameters = new Dictionary<(Guid Scope, Guid Parameter), NodePropertyValue?>();
        private readonly Dictionary<Guid, (Guid Source, Guid Occurrence)> componentAddresses = new Dictionary<Guid, (Guid Source, Guid Occurrence)>();
        private readonly HashSet<Guid> designOccurrences = new HashSet<Guid>();
        private readonly Dictionary<Guid, RepeaterItemContext> designItems = new Dictionary<Guid, RepeaterItemContext>();
        private readonly Dictionary<Guid, RepeaterGroupContext> designGroups = new Dictionary<Guid, RepeaterGroupContext>();
        private readonly Dictionary<Guid, RepeaterCollectionInfo> designInfos = new Dictionary<Guid, RepeaterCollectionInfo>();
        private readonly List<Guid> addedIds = new List<Guid>();
        private readonly HashSet<Guid> alreadyProjectedContent = new HashSet<Guid>();
        private readonly DesignStyleResolver styles = new DesignStyleResolver(document, profile);
        private readonly HashSet<(Guid ItemScope, string Group)> selectedRadioGroups = new HashSet<(Guid ItemScope, string Group)>();
        private bool changed = false;
        private int work = 0;
        private long collectionWork = 0;

        public DocumentStructure Run()
        {
            try
            {
                var roots = screen.ChildIds.Select(id => Visit(id, noReplacements, static id => id, 1)).ToArray();
                return changed ? document with
                {
                    Screens = [screen with { ChildIds = roots }],
                    Nodes = result.Values.Select(ApplyFocusedBorderStyle).ToArray()
                } : document;
            }
            catch (ProjectionLimit)
            {
                diagnostics.Add(new("PREVIEW_EXPANSION_LIMIT", screenId, "childIds", "The expanded preview exceeds the supported tree limits."));
                return document;
            }
        }

        // A state border is an ordinary reusable BorderStyle, not another
        // border schema. Resolve after choosing functional parts and variants,
        // so layout and browser/headless painting consume the same fields.
        private NodeStructure ApplyFocusedBorderStyle(NodeStructure node)
        {
            if (node.Properties.GetValueOrDefault("focusBorderStyle") is not NodeStyleValue reference ||
                node.ButtonUsesNativeState == false || node.DisclosurePart is { Native: false } ||
                node.Properties.GetValueOrDefault("enabled") is NodeBooleanValue { Value: false })
                return node;

            var state = node.ButtonState ?? ControlVisualState.Default;
            if (node.DisclosurePart is { } part)
            {
                if (!part.Enabled) return node;
                if (Enum.TryParse<ControlVisualState>(part.State, out var partState)) state |= partState;
            }
            if (!options.ExpandComponents && node.Properties.GetValueOrDefault("designState") is NodeEnumValue authored &&
                Enum.TryParse<ControlVisualState>(authored.Value, out var designState))
                state |= designState;
            if (!state.HasFlag(ControlVisualState.Focused) || state.HasFlag(ControlVisualState.Disabled))
                return node;

            try
            {
                var fields = styles.Resolve(reference.StyleId, theme)
                    .Where(field => profile.GetProperty(node.Kind, field.Key) is not null).ToArray();
                foreach (var field in fields)
                    options.PropertyOrigin?.Invoke(node.Id, field.Key,
                        new("designStyle", reference.StyleId, "focusBorderStyle", Detail: $"state=Focused; theme={theme}"));
                return node with { Properties = node.Properties.SetItems(fields) };
            }
            catch (DesignStyleException error)
            {
                diagnostics.Add(new(error.Code, node.Id, "focusBorderStyle", error.Message));
                return node;
            }
        }

        private bool IsDesign() => options.ExpandDesignComponents || options.DesignCollectionLimit is not null || options.DesignSampleTemplate is not null;

        private NodePropertyValue? BoundParameter(Guid anchor, Guid scope, Guid occurrence, Guid parameterId, RepeaterItemContext? item)
        {
            if (!original[anchor].PrototypeBindings.TryGetValue(ComponentParameterDataBindings.Key(parameterId), out var expression))
                return null;
            if (dynamicParameters.TryGetValue((scope, parameterId), out var cached)) return cached;
            var definition = definitions[instances[anchor].DefinitionId];
            var parameter = definition.Parameters.Single(p => p.Id == parameterId);
            try
            {
                var value = ComponentParameterDataBindings.Evaluate(document, parameter, expression, item, e =>
                    options.EvaluateParameter is not null ? options.EvaluateParameter(e, occurrence, item) : IsDesign() ? InitialExpression(e, item, designGroups.GetValueOrDefault(occurrence)) :
                    BehaviorExpressions.Evaluate(e, new BehaviorValueContext(
                        id => options.CollectionVariable?.Invoke(id) ?? document.PrototypeVariables.Single(v => v.Id == id).InitialValue,
                        _ => throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "Control source requires a preview session."),
                        (id, binding) => PrototypeBehavior.ReadDataset(document.Datasets.Single(d => d.Id == id).FixtureJson, binding),
                        Item: item, DatasetFixture: id => document.Datasets.FirstOrDefault(d => d.Id == id)?.FixtureJson)));
                if (value is null) return dynamicParameters[(scope, parameterId)] = null;
                foreach (var binding in definition.Bindings.Where(b => b.ParameterId == parameterId))
                    if (ComponentPropertyBindings.ResolveValue(binding, value) is { } targetValue && NodePropertyValidator.Validate(profile, original[binding.NodeId].Kind, binding.Property, targetValue) is { } error)
                        throw new BehaviorEvaluationException(error.Code, error.Reason);
                return dynamicParameters[(scope, parameterId)] = value;
            }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException)
            {
                if (diagnostics.Count < 100)
                    diagnostics.Add(new("COMPONENT_PARAMETER_BINDING", occurrence, ComponentParameterDataBindings.Key(parameterId),
                        $"Parameter {parameter.Name}: {error.Message}"));
                return dynamicParameters[(scope, parameterId)] = null;
            }
        }

        private void ChargeCollection(NodeRepeaterResult evaluation)
        {
            collectionWork += evaluation.Work;
            if (collectionWork > DataBindingEvaluator.MaxRepeaterWork) throw new ProjectionLimit();
        }

        // Design uses saved fixtures and initial variables, never a live PreviewSession.
        private PrototypeValue InitialExpression(BehaviorExpression expression, RepeaterItemContext? item, RepeaterGroupContext? group,
            HashSet<Guid>? controls = null)
        {
            return BehaviorExpressions.Evaluate(expression, new BehaviorValueContext(
                id =>
                {
                    var variable = document.PrototypeVariables.FirstOrDefault(v => v.Id == id)
                        ?? throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_NOT_FOUND", "Initial variable is unavailable.");
                    _ = variable.TypeForContext(item is not null);
                    return variable.InitialValue;
                },
                id =>
                {
                    if (!original.TryGetValue(id, out var control))
                        throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "Initial control value is unavailable.");
                    if (control.Kind == "TextInput" && control.Properties.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" })
                        throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_PROTECTED", "Protected control values cannot be read by expressions.");
                    var property = ControlTemplateContracts.IsToggle(control.Kind) ? "checked" : "value";
                    controls ??= [];
                    if (controls.Count >= BehaviorExpressions.MaxDepth || !controls.Add(id))
                        throw new BehaviorEvaluationException("BEHAVIOR_BINDING_CYCLE", "Cyclic or excessively deep initial value dependency.");
                    try
                    {
                        if (control.PrototypeBindings.TryGetValue(property, out var binding))
                            return InitialExpression(binding, item, group, controls);
                        var value = control.Properties.GetValueOrDefault(property) ?? profile.GetProperty(control.Kind, property)?.DefaultValue;
                        return value switch
                        {
                            NodeBooleanValue b => PrototypeValue.From(b.Value),
                            NodeNumberValue n => PrototypeValue.From(n.Value),
                            NodeStringValue t => PrototypeValue.From(t.Value),
                            NodeEnumValue e => PrototypeValue.From(e.Value),
                            _ => throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "Initial control value is unavailable.")
                        };
                    }
                    finally { controls.Remove(id); }
                },
                (id, binding) => PrototypeBehavior.ReadDataset(document.Datasets.FirstOrDefault(d => d.Id == id)?.FixtureJson
                    ?? throw new BehaviorEvaluationException("BEHAVIOR_DATASET_NOT_FOUND", "Dataset fixture is unavailable."), binding),
                Item: item,
                Collection: reference => InitialCollection(reference, item),
                Group: reference => InitialGroup(reference, group),
                DatasetFixture: id => document.Datasets.FirstOrDefault(d => d.Id == id)?.FixtureJson));
        }

        private PrototypeValue InitialCollection(BehaviorCollectionReference reference, RepeaterItemContext? item)
        {
            RepeaterCollectionInfo? info = null;
            for (var context = item; context is not null; context = context.Parent)
                if (designInfos.TryGetValue(context.RepeaterId, out var occurrence) && occurrence.SourceNodeId == reference.RepeaterId)
                { info = occurrence; break; }
            info ??= designInfos.GetValueOrDefault(reference.RepeaterId);
            if (info is null && original.TryGetValue(reference.RepeaterId, out var source) && source.Repeater is { UseParentItem: false } config)
            {
                if (!evaluated.TryGetValue(source.Id, out var evaluation))
                {
                    evaluated[source.Id] = evaluation = NodeRepeaterEvaluator.Evaluate(document, source, config, profile,
                        budget: DataBindingEvaluator.MaxRepeaterWork - collectionWork, displayLimit: options.DesignCollectionLimit ?? 20,
                        sampleIndex: config.TemplateNodeId == options.DesignSampleTemplate ? options.DesignSampleIndex : null);
                    ChargeCollection(evaluation);
                }
                info = RepeaterCollectionInfo.From(source.Id, config, evaluation);
                designInfos[source.Id] = info;
            }
            if (info is null || info.Diagnostic is not null)
                throw new BehaviorEvaluationException("INVALID_COLLECTION_STATE", "Initial collection is unavailable.");
            var view = original[info.SourceNodeId].Repeater?.View ?? new CollectionView();
            var size = view.PageSize ?? info.FilteredCount;
            var pageCount = info.FilteredCount == 0 ? 0 : view.PageSize is int pageSize ? (info.FilteredCount - 1) / pageSize + 1 : 1;
            var page = CollectionViewEvaluator.ClampPageIndex(view.PageIndex, view.PageSize, info.FilteredCount);
            var sort = reference.SortField is null ? view.Sort.FirstOrDefault() :
                view.Sort.FirstOrDefault(x => DocumentStructuralEquality.Equal(x.Binding, reference.SortField));
            return reference.Field switch
            {
                CollectionStateField.SourceCount => PrototypeValue.From((double)info.SourceCount),
                CollectionStateField.FilteredCount => PrototypeValue.From((double)info.FilteredCount),
                CollectionStateField.VisibleCount => PrototypeValue.From((double)info.VisibleCount),
                CollectionStateField.SelectedCount => PrototypeValue.From(0d),
                CollectionStateField.PageIndex => PrototypeValue.From((double)page),
                CollectionStateField.PageCount => PrototypeValue.From((double)pageCount),
                CollectionStateField.PageSize => PrototypeValue.From((double)size),
                CollectionStateField.HasNextPage => PrototypeValue.From(page + 1 < pageCount),
                CollectionStateField.HasPreviousPage => PrototypeValue.From(page > 0),
                CollectionStateField.IsEmpty => PrototypeValue.From(info.FilteredCount == 0),
                CollectionStateField.IsItemSelected or CollectionStateField.IsAllSelected or CollectionStateField.IsPartiallySelected => PrototypeValue.From(false),
                CollectionStateField.SearchText => PrototypeValue.From(view.SearchText ?? ""),
                CollectionStateField.SortDirection => PrototypeValue.From(sort is null ? "None" : sort.Descending ? "Descending" : "Ascending"),
                CollectionStateField.SelectedItem when reference.SelectedItemBinding is { } binding => PrototypeBehavior.ReadOptionalItem(null, binding),
                _ => throw new BehaviorEvaluationException("INVALID_COLLECTION_STATE", "Initial collection field is unavailable.")
            };
        }

        private static PrototypeValue InitialGroup(BehaviorGroupReference reference, RepeaterGroupContext? context)
        {
            var group = context?.Group ?? throw new BehaviorEvaluationException("INVALID_GROUP_STATE", "Initial group context is unavailable.");
            return reference.Field switch
            {
                GroupStateField.GroupKey => PrototypeValue.From(group.Key),
                GroupStateField.GroupLabel => PrototypeValue.From(group.Label),
                GroupStateField.GroupIndex => PrototypeValue.From((double)group.Index),
                GroupStateField.GroupItemCount => PrototypeValue.From((double)group.ItemCount),
                GroupStateField.GroupVisibleItemCount => PrototypeValue.From((double)group.PageKeys.Count),
                GroupStateField.GroupSelectedCount => PrototypeValue.From(0d),
                GroupStateField.IsExpanded => PrototypeValue.From(true),
                GroupStateField.IsContinuation => PrototypeValue.From(group.IsContinuation),
                GroupStateField.IsFirstGroup => PrototypeValue.From(group.Index == 0),
                GroupStateField.IsLastGroup => PrototypeValue.From(group.Index == group.GroupCount - 1),
                _ => throw new BehaviorEvaluationException("INVALID_GROUP_STATE", "Initial group field is unavailable.")
            };
        }

        private void Check(int depth)
        {
            if (++work > DataBindingEvaluator.MaxRepeaterWork || depth > DocumentStructureLimits.MaxTreeDepth)
                throw new ProjectionLimit();
        }

        private string DescribeBinding(DataBinding binding) =>
            $"operation={binding.Operation}; path={string.Join('.', binding.Path.Select(segment => segment switch
            {
                DataProperty property => property.Name,
                DataIndex index => $"[{index.Index}]",
                _ => "?"
            }))}";

        private void RecordComponentParameterOrigins(Guid instanceId, Guid occurrenceScope, ComponentModel componentModel, ResolvedComponent component)
        {
            var definition = componentModel.Definitions.Single(item => item.Id == component.DefinitionId);
            var temporary = options.TemporaryParameterOverrides?.GetValueOrDefault(instanceId);
            foreach (var binding in definition.Bindings)
            {
                var parameter = definition.Parameters.Single(item => item.Id == binding.ParameterId);
                var source = component.ParameterSources[binding.ParameterId];
                var variantChain = new List<Guid>();
                var variantId = componentModel.Instances.Single(item => item.NodeId == instanceId).VariantId;
                while (variantId is Guid currentVariant)
                {
                    variantChain.Add(currentVariant);
                    variantId = definition.Variants.Single(item => item.Id == currentVariant).BaseVariantId;
                }
                var overrideKind = source.Source == "override"
                    ? temporary?.Contains(binding.ParameterId) == true ? "temporary" : "saved"
                    : null;
                var detail = $"resolution={source.Source}" +
                    (overrideKind is null ? "" : $"; override={overrideKind}") +
                    (variantChain.Count == 0 ? "" : $"; variantChain={string.Join(',', variantChain)}");
                componentPropertyOrigins[(occurrenceScope, binding.NodeId, binding.Property)] = new(
                    "componentParameter", definition.Id, parameter.Name, binding.ParameterId, source.VariantId, detail,
                    variantChain.Count == 0 ? null : variantChain);
            }
        }

        private Guid Derived(Guid scope, Guid source, int index)
        {
            Span<byte> bytes = stackalloc byte[36];
            scope.TryWriteBytes(bytes);
            source.TryWriteBytes(bytes[16..]);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes[32..], index);
            var id = new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
            if (id == Guid.Empty || id == screenId || original.ContainsKey(id)) throw new ProjectionLimit();
            return id;
        }

        private Guid KeyedScope(Guid owner, string key)
        {
            // Domain separation from the legacy 36-byte occurrence hash.
            var encoded = System.Text.Encoding.UTF8.GetBytes("repeater-item:" + key);
            var bytes = new byte[16 + encoded.Length];
            owner.TryWriteBytes(bytes);
            encoded.CopyTo(bytes, 16);
            var id = new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
            if (id == Guid.Empty || id == screenId || original.ContainsKey(id)) throw new ProjectionLimit();
            return id;
        }

        private void Add(NodeStructure node)
        {
            if (!result.TryAdd(node.Id, node)) throw new ProjectionLimit();
            addedIds.Add(node.Id);
        }

        private NodeStructure Source(Guid id, ImmutableDictionary<Guid, NodeStructure> replacements) =>
            replacements.TryGetValue(id, out var node) ? node : original[id];

        private NodeStructure Effective(NodeStructure node, Guid? runtimeId = null, Guid? sourceId = null)
        {
            if (options.RuntimeOccurrence is not null) return node;
            var occurrenceId = runtimeId ?? node.Id;
            var sourceNodeId = sourceId ?? node.Id;
            foreach (var property in node.Properties.Keys)
            {
                var origins = options.SourcePropertyOrigins?.GetValueOrDefault((sourceNodeId, property));
                var componentOrigins = occurrencePropertyOrigins.GetValueOrDefault(occurrenceId)?.GetValueOrDefault(property);
                if (origins is { Count: > 0 })
                    foreach (var origin in origins) options.PropertyOrigin?.Invoke(occurrenceId, property, origin);
                if (componentOrigins is { Count: > 0 })
                    foreach (var origin in componentOrigins) options.PropertyOrigin?.Invoke(occurrenceId, property, origin);
                if (origins is not { Count: > 0 } && componentOrigins is not { Count: > 0 })
                    options.PropertyOrigin?.Invoke(occurrenceId, property, new("authored", sourceNodeId, property));
            }
            foreach (var (property, origins) in occurrencePropertyOrigins.GetValueOrDefault(occurrenceId) ?? [])
                if (!node.Properties.ContainsKey(property))
                    foreach (var origin in origins) options.PropertyOrigin?.Invoke(occurrenceId, property, origin);
            foreach (var (property, binding) in node.DataBindings)
            {
                var value = NodeDataBindingEvaluator.Evaluate(document, node, property,
                    datasetId is { } selected ? binding with { DatasetId = selected } : binding, profile);
                if (value.Diagnostic is null)
                {
                    node = node with { Properties = BindingMatch.Apply(node.Properties, property, value.Value) };
                    options.PropertyOrigin?.Invoke(occurrenceId, property, new("dataBinding", datasetId ?? binding.DatasetId,
                        property, Detail: DescribeBinding(binding.Binding)));
                }
                if (value.Diagnostic is { } error) diagnostics.Add(new(error.Code, node.Id, property, error.Message));
            }
            if (node.Properties.ContainsKey("textStyle") || node.Properties.ContainsKey("borderStyle") ||
                node.Properties.ContainsKey("typography"))
            {
                try
                {
                    node = node with
                    {
                        Properties = node.Properties.SetItems(styles.EffectiveNode(node, theme, origin: (property, origin) =>
                        {
                            var hasSpecificOrigin = options.SourcePropertyOrigins?.GetValueOrDefault((sourceNodeId, property))?
                                .Any(item => item.Kind is not ("authored" or "nodeProperty")) == true ||
                            occurrencePropertyOrigins.GetValueOrDefault(occurrenceId)?.GetValueOrDefault(property)?.Count > 0 ||
                                node.DataBindings.ContainsKey(property);
                            if (origin.Kind == "nodeProperty" && hasSpecificOrigin) return;
                            options.PropertyOrigin?.Invoke(occurrenceId, property, origin);
                        }))
                    };
                }
                catch (DesignStyleException error)
                { diagnostics.Add(new(error.Code, node.Id, error.Field, error.Message)); }
            }
            if (IsDesign() && node.PrototypeBindings.Count > 0)
            {
                var properties = node.Properties;
                foreach (var (property, expression) in node.PrototypeBindings)
                {
                    if (ComponentParameterDataBindings.IsParameter(property)) continue;
                    if (!designOccurrences.Contains(occurrenceId) && !BehaviorExpressions.Descendants(expression).Any(reference => reference is BehaviorCollectionReference)) continue;
                    try
                    {
                        var evaluated = InitialExpression(expression, designItems.GetValueOrDefault(occurrenceId), designGroups.GetValueOrDefault(occurrenceId));
                        if (evaluated.IsNull && BehaviorExpressions.Descendants(expression).Any(reference => reference.BindingContextOwnerId is not null || reference is BehaviorCollectionReference { Field: CollectionStateField.SelectedItem })) continue;
                        var value = PrototypeBehavior.ToPropertyValue(evaluated);
                        if (NodePropertyValidator.Validate(profile, node.Kind, property, value) is { } invalid)
                            throw new BehaviorEvaluationException(invalid.Code, invalid.Reason);
                        properties = properties.SetItem(property, value);
                    }
                    catch (BehaviorEvaluationException error)
                    {
                        if (diagnostics.Count < 100) diagnostics.Add(new(error.Code, occurrenceId, property, error.Message));
                    }
                }
                if (!ReferenceEquals(node.Properties, properties)) { changed = true; node = node with { Properties = properties }; }
            }
            if (options.ApplyBehavior is not null)
            {
                    var projected = options.ApplyBehavior(node, occurrenceId,
                    (property, origin) => options.PropertyOrigin?.Invoke(occurrenceId, property, origin));
                changed |= !ReferenceEquals(node, projected);
                node = projected;
            }
            return node;
        }

        private void RecordControlTemplateParameterOrigins(ComponentModel templateModel, ResolvedControlTemplate resolved,
            ControlTemplateAssignment assignment, IReadOnlySet<Guid> savedOverrideIds, Guid ownerId,
            string role, Guid? tabId, ControlVisualState state, Func<Guid, Guid> map)
        {
            var definition = templateModel.Definitions.Single(item => item.Id == resolved.DefinitionId);
            var chainById = definition.Variants.ToDictionary(item => item.Id);
            foreach (var binding in definition.Bindings)
            {
                if (!resolved.ParameterSources.TryGetValue(binding.ParameterId, out var parameterSource)) continue;
                var parameter = definition.Parameters.Single(item => item.Id == binding.ParameterId);
                var contextField = assignment.ContextBindings.GetValueOrDefault(binding.ParameterId);
                var variantChain = new List<Guid>();
                var variantId = resolved.VariantId;
                while (variantId is Guid currentVariant && chainById.TryGetValue(currentVariant, out var variant))
                {
                    variantChain.Add(currentVariant);
                    variantId = variant.BaseVariantId;
                }
                var kind = contextField is not null ? "controlContext" : "controlTemplateParameter";
                var detail = $"role={role}; state={state}" + (tabId is Guid tab ? $"; tabId={tab}" : "") +
                    (contextField is null ? $"; resolution={parameterSource.Source}" : $"; field={contextField}") +
                    (savedOverrideIds.Contains(binding.ParameterId) && contextField is null ? "; override=saved" : "") +
                    (variantChain.Count == 0 ? "" : $"; variantChain={string.Join(',', variantChain)}");
                var id = map(binding.NodeId);
                if (!occurrencePropertyOrigins.TryGetValue(id, out var fields)) occurrencePropertyOrigins[id] = fields = new(StringComparer.Ordinal);
                if (!fields.TryGetValue(binding.Property, out var origins)) fields[binding.Property] = origins = [];
                origins.Add(new(kind, contextField is null ? definition.Id : ownerId, contextField ?? parameter.Name, binding.ParameterId,
                    parameterSource.VariantId, detail, [parameter.Id, .. variantChain]));
            }
        }

        private Guid Visit(Guid sourceId, ImmutableDictionary<Guid, NodeStructure> context, Func<Guid, Guid> map, int depth, bool forceExpand = false, Guid scope = default)
        {
            Check(depth);
            if (alreadyProjectedContent.Contains(sourceId) && map(sourceId) == sourceId && result.ContainsKey(sourceId))
                return sourceId;
            var source = Source(sourceId, context);
            var id = map(sourceId);
            var componentAddress = componentAddresses.GetValueOrDefault(scope);
            if (options.RuntimeAddress is not null && componentAddress.Source != Guid.Empty) componentAddresses[id] = componentAddress;
            options.RuntimeAddress?.Invoke(id, sourceId, scope, null, null,
                componentAddress.Source == Guid.Empty ? null : componentAddress.Source,
                componentAddress.Occurrence == Guid.Empty ? null : componentAddress.Occurrence);
            if (scope != Guid.Empty)
                foreach (var ((instanceId, nodeId, property), origin) in componentPropertyOrigins)
                    if (instanceId == scope && nodeId == sourceId)
                    {
                        if (!occurrencePropertyOrigins.TryGetValue(id, out var fields)) occurrencePropertyOrigins[id] = fields = new(StringComparer.Ordinal);
                        if (!fields.TryGetValue(property, out var origins)) fields[property] = origins = [];
                        origins.Add(origin);
                    }
            options.RuntimeOccurrence?.Invoke(scope, sourceId, id);
            options.VisualOccurrence?.Invoke(sourceId, id);
            if ((expandInstances || forceExpand) && instances.TryGetValue(sourceId, out var instance))
            {
                changed = true;
                var definition = definitions[instance.DefinitionId];
                if (!resolved.TryGetValue(sourceId, out var component))
                {
                    resolved[sourceId] = component = ComponentOperations.ResolveValidated(model, sourceId);
                }
                RecordComponentParameterOrigins(sourceId, id, model, component);
                if (!definitionMembers.TryGetValue(definition.Id, out var members))
                    definitionMembers[definition.Id] = members = ComponentValidator.Descendants(original, definition.RootNodeId);
                foreach (var member in component.Nodes)
                    if (members.Contains(member.Id))
                    {
                        var boundMember = member;
                        foreach (var binding in definition.Bindings.Where(b => b.NodeId == member.Id))
                        {
                            var occurrence = member.Id == definition.RootNodeId ? id : Derived(id, member.Id, 0);
                            if (BoundParameter(sourceId, id, occurrence, binding.ParameterId, null) is not { } bound) continue;
                            boundMember = boundMember with { Properties = BindingMatch.Apply(boundMember.Properties, binding.Property, ComponentPropertyBindings.ResolveValue(binding, bound)) };
                            var key = (id, binding.NodeId, binding.Property);
                            componentPropertyOrigins[key] = componentPropertyOrigins[key] with { Detail = "resolution=binding; instance=" + sourceId.ToString("D") + "; target=" + ComponentParameterDataBindings.Key(binding.ParameterId) + "; expression=" + System.Text.Json.JsonSerializer.Serialize<BehaviorExpression>(source.PrototypeBindings[ComponentParameterDataBindings.Key(binding.ParameterId)]) };
                        }
                        context = context.SetItem(member.Id, boundMember);
                    }
                var supplied = instance.SlotContent.Values.SelectMany(ids => ids).ToHashSet();
                var root = Source(definition.RootNodeId, context);
                context = context.SetItem(root.Id, root with
                {
                    ChildIds = [.. root.ChildIds, .. source.ChildIds.Where(child => !supplied.Contains(child))],
                    PrototypeBindings = root.PrototypeBindings.SetItems(source.PrototypeBindings.Where(p => !ComponentParameterDataBindings.IsParameter(p.Key))),
                    Properties = root.Properties.SetItems(source.Properties.Where(property =>
                        !definition.Bindings.Any(binding => binding.NodeId == root.Id && binding.Property == property.Key)))
                });
                Guid InstanceMap(Guid child) => child == root.Id ? id : members.Contains(child) ? Derived(id, child, 0) : map(child);
                if (options.RuntimeAddress is not null) componentAddresses[id] = (sourceId, id);
                var projectedRoot = Visit(root.Id, context, InstanceMap, depth + 1, forceExpand, id);
                if (options.RuntimeInteraction is not null)
                    foreach (var point in definition.InteractionPoints ?? [])
                        if (result.ContainsKey(InstanceMap(point.NodeId)))
                            options.RuntimeInteraction(new(sourceId, id, point.Id, InstanceMap(point.NodeId), scope));
                return projectedRoot;
            }

            if (source.TabControl is { } tabs)
                return ProjectTabs(source, tabs, id, context, map, depth, forceExpand, scope);

            if (source.Kind == "NumericInput" && options.RuntimeOccurrence is null)
                return ProjectNumeric(source, source.ControlTemplate, id, context, depth);
            if (source.Kind == "Button" && options.RuntimeOccurrence is null && !source.TemplateVisual)
                return ProjectButton(source, id, context, map, depth, forceExpand, scope);
            if (ControlTemplateContracts.IsToggle(source.Kind) && options.RuntimeOccurrence is null && !source.TemplateVisual)
                return ProjectToggle(source, id, context, depth);
            if (source.Kind == "TextInput" && options.RuntimeOccurrence is null && !source.TemplateVisual)
                return ProjectTextInput(source, id, context, map, depth);
            if (ControlTemplateContracts.IsRange(source.Kind) && options.RuntimeOccurrence is null && !source.TemplateVisual)
                return ProjectRange(source, id, context, depth);
            if (ControlTemplateContracts.IsDisclosure(source.Kind) && options.RuntimeOccurrence is null && !source.TemplateVisual)
                return ProjectDisclosure(source, id, context, depth);

            IReadOnlyList<Guid> children;
            if (source.Repeater is { } config && (options.ExpandComponents || forceExpand || options.DesignCollectionLimit is not null || config.TemplateNodeId == options.DesignSampleTemplate))
            {
                changed = true;
                if (datasetId is { } selected) config = config with { DatasetId = selected };
                if (options.CollectionView is not null) config = config with { View = options.CollectionView(id, config.View) };
                if (!evaluated.TryGetValue(id, out var evaluation))
                    evaluated[id] = evaluation = NodeRepeaterEvaluator.Evaluate(document, original[sourceId], config, profile,
                        options.CollectionVariable, DataBindingEvaluator.MaxRepeaterWork - collectionWork, displayLimit: options.DesignCollectionLimit,
                         sampleIndex: config.TemplateNodeId == options.DesignSampleTemplate ? options.DesignSampleIndex : null);
                ChargeCollection(evaluation);
                var collection = RepeaterCollectionInfo.From(sourceId, config, evaluation, key => options.GroupExpanded?.Invoke(id, key) != false);
                if (IsDesign()) designInfos[id] = collection;
                options.RuntimeCollection?.Invoke(id, collection);
                if (config.TemplateNodeId == options.DesignSampleTemplate && evaluation.Diagnostic is null && evaluation.ItemContexts.Count > 0)
                {
                    var item = evaluation.ItemContexts[0];
                    children = [CopyOccurrence(id, sourceId, 0, evaluation.TemplateNodes, evaluation.Items![0], depth + 1,
                        evaluation.ItemKeys.Count == 0 ? null : evaluation.ItemKeys[0], item, authoringSampleRoot: config.TemplateNodeId)];
                }
                else if (config.TemplateNodeId == options.DesignSampleTemplate)
                {
                    if (evaluation.Diagnostic is { } sampleError) diagnostics.Add(new(sampleError.Code, id, "repeater", sampleError.Message));
                    children = source.ChildIds.Select(child => Visit(child, context, map, depth + 1, forceExpand, scope)).ToArray();
                }
                else if (evaluation.Diagnostic is { } diagnostic)
                {
                    diagnostics.Add(new(diagnostic.Code, id, "repeater", diagnostic.Message));
                    children = options.DesignCollectionLimit is not null
                        ? source.ChildIds.Where(original.ContainsKey).Select(child => Visit(child, context, map, depth + 1, forceExpand, scope)).ToArray()
                        : [];
                }
                else if (evaluation.EmptyViewNodeId is not null)
                    children = [CopyOccurrence(id, sourceId, 0, evaluation.EmptyViewNodes, [], depth + 1)];
                else
                    children = ProjectCollectionItems(id, sourceId, evaluation, collection, depth + 1);
            }
            else children = source.ChildIds.Select(child => Visit(child, context, map, depth + 1, forceExpand, scope)).ToArray();

            var projected = Effective(source with { Id = id, ChildIds = children, Repeater = null }, id, sourceId);
            Add(projected);
            return id;
        }

        private ImmutableSortedDictionary<string, NodePropertyValue> NativePlacement(NodeStructure root, NodeStructure source, NodeStructure effective, bool includeDefaults = true)
        {
            var properties = root.Properties.RemoveRange(PlacementProperties);
            if (includeDefaults)
                properties = properties.SetItems(profile.Kinds.Single(k => k.Kind == source.Kind).Properties
                    .Where(p => PlacementProperties.Contains(p.Key) && p.Value.DefaultValue is not null)
                    .Select(p => KeyValuePair.Create(p.Key, p.Value.DefaultValue!)));
            return properties.SetItems(effective.Properties.Where(p => PlacementProperties.Contains(p.Key)));
        }

        private void RollbackAddedNodes(int previousCount)
        {
            for (var index = previousCount; index < addedIds.Count; index++) result.Remove(addedIds[index]);
            addedIds.RemoveRange(previousCount, addedIds.Count - previousCount);
        }
        private Guid ProjectButton(NodeStructure source, Guid id, ImmutableDictionary<Guid, NodeStructure> context,
            Func<Guid, Guid> map, int depth, bool forceExpand, Guid scope)
        {
            changed = true;
            var effective = Effective(source, id, source.Id);
            var values = ControlTemplateDocument.Context(effective, profile);
            var requestedState = options.SemanticPartStates?.LastOrDefault(s => s.NodeId == id && s.MatchesRole(ControlTemplateContracts.Button, "ClickSurface") && s.TabId is null)?.Flags
                ?? (options.ControlPartStates?.TryGetValue(id, out var flags) == true ? flags : (ControlVisualState?)null);
            var state = requestedState ?? ControlVisualState.Default;
            // Native CSS handles ordinary implicit button states. A reusable
            // focus style needs the same projection as an authored template.
            var publishState = source.ControlTemplate is not null || requestedState.HasValue ||
                effective.Properties.GetValueOrDefault("focusBorderStyle") is NodeStyleValue;
            if (!options.ExpandComponents && (options.DesignCollectionLimit is null || original.ContainsKey(id)) && effective.Properties.GetValueOrDefault("designState") is NodeEnumValue design &&
                Enum.TryParse<ControlVisualState>(design.Value, out var designState))
                state |= designState & ControlTemplateContracts.Button.States;
            if (!((ComponentBool)values["Enabled"]).Value) state = ControlVisualState.Disabled;
            var previousCount = addedIds.Count;
            try
            {
                var contract = ControlTemplateContracts.Button;
                var config = effective.ControlTemplate;
                var templateModel = model;
                var templateNodes = sourceNodes;
                if (config is null)
                {
                    var seed = DefaultNumericTemplate.StableId(id, "implicit-button");
                    while (definitions.ContainsKey(seed)) seed = DefaultNumericTemplate.StableId(seed, "implicit-button");
                    var standard = DefaultButtonTemplate.Create(seed, effective, profile);
                    config = standard.Configuration;
                    templateModel = model with { Definitions = [standard.Definition],
                        Structure = document with { Nodes = standard.Nodes } };
                    templateNodes = new ComponentNodeIndex(standard.Nodes);
                }
                var composition = ControlTemplateDocument.Composition(templateModel, config, "Button");
                var definition = templateModel.Definitions.Single(d => d.Id == composition.Full.Assignment.DefinitionId);
                var content = ControlTemplateDocument.ResolveContent(contract, definition, source, child => alreadyProjectedContent.Contains(child) ? result[child] : Source(child, context));
                if (composition.PartTemplates.Count != 0)
                    throw new InvalidOperationException("Button does not support a separate ClickSurface replacement.");
                var template = ControlTemplateCompositionResolver.Resolve(templateModel, contract, composition, values,
                    state, new Dictionary<string, ControlVisualState>(), profile, templateNodes);
                var templateContext = context.SetItems(template.Full.Nodes.Select(n => KeyValuePair.Create(n.Id, n)));
                var members = template.Full.Nodes.Select(n => n.Id).ToHashSet();
                foreach (var (containerId, children) in content)
                {
                    var container = templateContext[containerId];
                    templateContext = templateContext.SetItem(container.Id, container with { ChildIds = children });
                }

                Guid Map(Guid sourceId) => members.Contains(sourceId) ? Derived(id, sourceId, 41) : map(sourceId);
                var visualRoot = templateContext[definition.RootNodeId];
                if (visualRoot.Kind == "Button" && visualRoot.ControlTemplate is null && !instances.ContainsKey(visualRoot.Id))
                {
                    RecordControlTemplateParameterOrigins(templateModel, template.Full, composition.Full.Assignment,
                        composition.Full.ParameterOverrides?.Keys.ToHashSet() ?? [], id, "Full", null, state,
                        sourceId => sourceId == visualRoot.Id ? id : Map(sourceId));
                    options.VisualOccurrence?.Invoke(visualRoot.Id, id);
                    // A native root needs no wrapper or temporary visual identity.
                    // Both implicit and authored native roots follow this path.
                    var nativeChildren = visualRoot.ChildIds.Select(child => Visit(child, templateContext, Map, depth + 1,
                        true, id)).ToArray();
                    var nativeProperties = NativePlacement(visualRoot, source, effective, includeDefaults: false)
                        .SetItem("enabled", new NodeBooleanValue(((ComponentBool)values["Enabled"]).Value));
                    // Implicit native style remains on the original node; an
                    // authored root contributes all non-placement appearance.
                    if (source.ControlTemplate is not null && visualRoot.Properties.TryGetValue("opacity", out var opacity))
                        nativeProperties = nativeProperties.SetItem("opacity", opacity);
                    if (source.ControlTemplate is null && !options.ExpandComponents &&
                        effective.Properties.GetValueOrDefault("designState") is NodeEnumValue { Value: "Selected" or "Invalid" } legacy)
                        nativeProperties = nativeProperties.SetItem("designState", legacy);
                    var contentRootsNative = source.ChildIds.Select(map).ToHashSet();
                    MarkTemplateVisuals(nativeChildren, contentRootsNative);
                    Add(effective with { Id = id, ChildIds = nativeChildren, Properties = nativeProperties,
                        ControlTemplate = null, ButtonState = publishState ? state : null,
                        // The standard template (including its editable copy) binds the
                        // native design state. An arbitrary native-root template can
                        // instead paint its resolved variant directly.
                        ButtonUsesNativeState = (source.ControlTemplate is null ||
                            definition.Bindings.Any(b => b.NodeId == visualRoot.Id && b.Property == "designState")) &&
                            !ControlTemplateResolver.HasAuthoredStateAppearance(definition, composition.Full.Assignment,
                                template.Full, visualRoot.Id, state) ? null : false });
                    return id;
                }
                RecordControlTemplateParameterOrigins(templateModel, template.Full, composition.Full.Assignment,
                    composition.Full.ParameterOverrides?.Keys.ToHashSet() ?? [], id, "Full", null, state, Map);
                var templateRoot = Visit(definition.RootNodeId, templateContext, Map, depth + 1, true, id);
                // Only definition-owned visuals are transient template visuals.
                // Content roots retain their own editable structural identity.
                var contentRoots = source.ChildIds.Select(map).ToHashSet();
                MarkTemplateVisuals([templateRoot], contentRoots);
                var root = result[templateRoot];
                var rootProperties = root.Properties.SetItem("x", new NodeNumberValue(0)).SetItem("y", new NodeNumberValue(0))
                    .SetItem("positionMode", new NodeEnumValue("Auto"));
                foreach (var axis in new[] { "width", "height" })
                    if (profile.GetProperty(root.Kind, axis + "Mode") is not null &&
                        effective.Properties.GetValueOrDefault(axis + "Mode") is not NodeEnumValue { Value: "Content" })
                        rootProperties = rootProperties.SetItem(axis + "Mode", new NodeEnumValue("Fill"));
                result[templateRoot] = root with { Properties = rootProperties };

                // Keep the native functional Button as the owner of the click
                // and focus area. The projected template paints its appearance.
                var properties = effective.Properties.Where(p => PlacementProperties.Contains(p.Key) ||
                    p.Key is "text" or "enabled").ToImmutableSortedDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                var transparent = new NodeColorValue(0, 0, 0, 0);
                properties = properties.SetItem("backgroundColor", transparent).SetItem("borderWidth", new NodeNumberValue(0))
                    .SetItem("hoverBackgroundColor", transparent).SetItem("pressedBackgroundColor", transparent)
                    .SetItem("focusBorderWidth", new NodeNumberValue(0))
                    .SetItem("layout", new NodeEnumValue("Horizontal"))
                    .SetItem("mainAlignment", new NodeEnumValue("Start")).SetItem("crossAlignment", new NodeEnumValue("Start"))
                    .SetItem("overflow", new NodeEnumValue("Visible"));
                Add(effective with { Id = id, ChildIds = [templateRoot], Properties = properties,
                    ControlTemplate = null, ButtonState = state, ButtonUsesNativeState = false });
                return id;
            }
            catch (InvalidOperationException error)
            {
                diagnostics.Add(new("INVALID_CONTROL_TEMPLATE", id, "controlTemplate", error.Message));
                RollbackAddedNodes(previousCount);
                return Standard();
            }

            void MarkTemplateVisuals(IEnumerable<Guid> roots, HashSet<Guid> supplied)
            {
                var pending = new Stack<Guid>(roots);
                while (pending.TryPop(out var child))
                {
                    if (supplied.Contains(child)) continue;
                    var visual = result[child];
                    foreach (var descendant in visual.ChildIds) pending.Push(descendant);
                    result[child] = visual with { TemplateVisual = true, NumericPart = null, NumericTemplateOwner = false,
                        TabHeader = null, TabHeaderPanel = false, ButtonState = null, ButtonUsesNativeState = null,
                        TogglePart = null, ToggleOwner = null, TextInputPart = null, TextInputOwner = null, RangePart = null, RangeOwner = null, RangeGeometry = null };
                }
            }

            // Only invalid configurations reach this defensive fallback.
            Guid Standard()
            {
                var children = source.ChildIds.Select(child => Visit(child, context, map, depth + 1, forceExpand, scope)).ToArray();
                Add(effective with { Id = id, ChildIds = children, ControlTemplate = null, ButtonState = publishState ? state : null });
                return id;
            }
        }

        private Guid ProjectToggle(NodeStructure source, Guid id, ImmutableDictionary<Guid, NodeStructure> context, int depth, Guid itemScope = default)
        {
            changed = true;
            var effective = Effective(source, id, source.Id) with { Id = id };
            var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == source.Kind);
            var bound = source.Kind == "Checkbox" && (source.PrototypeBindings.ContainsKey("checked") || source.PrototypeBindings.ContainsKey("indeterminate"));
            var occurrence = TogglePartOccurrence.Create(effective, profile, bound ? null : options.ToggleValues?.GetValueOrDefault(id));
            if (source.Kind == "RadioButton" && occurrence.Checked && !selectedRadioGroups.Add((itemScope, occurrence.Group)) && options.ToggleValues?.GetValueOrDefault(id) != "true")
                occurrence = occurrence with { Checked = false };
            var stateKey = DefaultNumericTemplate.StableId(id, "toggle:surface");
            var requested = options.SemanticPartStates?.LastOrDefault(s => s.NodeId == id &&
                s.MatchesRole(contract, "ClickSurface") && s.TabId is null)?.Flags
                ?? (options.ControlPartStates?.TryGetValue(id, out var nativeFlags) == true ? nativeFlags : (ControlVisualState?)null)
                ?? options.ControlPartStates?.GetValueOrDefault(stateKey) ?? ControlVisualState.Default;
            if (!options.ExpandComponents && (options.DesignCollectionLimit is null || original.ContainsKey(id)) && effective.Properties.GetValueOrDefault("designState") is NodeEnumValue design &&
                Enum.TryParse<ControlVisualState>(design.Value, out var authored))
                requested |= authored;
            var state = occurrence.ResolveState(requested);
            occurrence = occurrence with { State = state };
            var previousCount = addedIds.Count;
            try
            {
                var configuration = effective.ControlTemplate;
                var templateModel = model;
                var templateNodes = sourceNodes;
                if (configuration is null)
                {
                    var seed = DefaultNumericTemplate.StableId(id, "implicit-toggle");
                    while (definitions.ContainsKey(seed)) seed = DefaultNumericTemplate.StableId(seed, "implicit-toggle");
                    var standard = DefaultToggleTemplate.Create(seed, effective, profile);
                    configuration = standard.Configuration;
                    templateModel = model with { Definitions = [standard.Definition], Structure = document with { Nodes = standard.Nodes } };
                    templateNodes = new ComponentNodeIndex(standard.Nodes);
                }
                var composition = ControlTemplateDocument.Composition(templateModel, configuration, source.Kind);
                var template = ControlTemplateCompositionResolver.Resolve(templateModel, contract, composition, occurrence.Context(),
                    state, new Dictionary<string, ControlVisualState>(), profile, templateNodes);
                var definition = templateModel.Definitions.Single(d => d.Id == template.Full.DefinitionId);
                var root = template.Full.Nodes.Single(n => n.Id == definition.RootNodeId);
                var click = template.Parts.Single(p => p.Role == "ClickSurface");
                if (root.Kind == source.Kind && click.PlacementNodeId == root.Id && click.Replacement is null &&
                    root.ChildIds.Count == 0 && !instances.ContainsKey(root.Id) && template.Parts.Count == 1)
                {
                    RecordControlTemplateParameterOrigins(templateModel, template.Full, composition.Full.Assignment,
                        composition.Full.ParameterOverrides?.Keys.ToHashSet() ?? [], id, "Full", null, state,
                        sourceId => sourceId == root.Id ? id : sourceId);
                    var props = NativePlacement(root, source, effective);
                    foreach (var (key, value) in occurrence.Context().Where(p => p.Key != "Text"))
                        props = props.SetItem(char.ToLowerInvariant(key[0]) + key[1..], ComponentPropertyBindings.Convert(value)!);
                    if (source.ControlTemplate is null && !options.ExpandComponents &&
                        effective.Properties.GetValueOrDefault("designState") is NodeEnumValue legacy)
                        props = props.SetItem("designState", legacy);
                    var transient = state & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused | ControlVisualState.Disabled);
                    Add(effective with { Properties = props, ControlTemplate = null,
                        TogglePart = occurrence with { Native = true, StateKey = id },
                        ButtonState = transient != ControlVisualState.Default ? transient : null,
                        ButtonUsesNativeState = click.UsesNativeState ? null : false });
                    return id;
                }

                if (stateKey == Guid.Empty || original.ContainsKey(stateKey)) throw new ProjectionLimit();
                var roleNodes = template.Parts.ToDictionary(p => p.PlacementNodeId);
                bool RoleAtRoot(ResolvedControlPart part) => part.Replacement is null ||
                    templateModel.Definitions.Single(d => d.Id == part.Replacement.DefinitionId).RootNodeId == part.RoleNodeId;
                Guid Map(Guid sourceId) => roleNodes.TryGetValue(sourceId, out var part) &&
                    part.Role == "ClickSurface" && RoleAtRoot(part) ? stateKey : Derived(id, sourceId, 44);
                RecordControlTemplateParameterOrigins(templateModel, template.Full, composition.Full.Assignment,
                    composition.Full.ParameterOverrides?.Keys.ToHashSet() ?? [], id, "Full", null, state, Map);
                var templateContext = context.SetItems(template.Full.Nodes.Select(n =>
                    KeyValuePair.Create(n.Id, n with { TemplateVisual = true })));
                var visualRootId = Visit(root.Id, templateContext, Map, depth + 1, true, id);
                foreach (var part in template.Parts)
                {
                    if (part.Replacement is not { } replacement) continue;
                    var placement = Map(part.PlacementNodeId);
                    var old = result[placement];
                    var pending = new Stack<Guid>();
                    pending.Push(placement);
                    while (pending.TryPop(out var previous))
                    {
                        foreach (var child in result[previous].ChildIds) pending.Push(child);
                        result.Remove(previous);
                    }
                    var replacementRoot = templateModel.Definitions.Single(d => d.Id == replacement.DefinitionId).RootNodeId;
                    Guid ReplacementMap(Guid sourceId) => sourceId == replacementRoot ? placement :
                        part.Role == "ClickSurface" && sourceId == part.RoleNodeId ? stateKey : Derived(placement, sourceId, 45);
                    var replacementSource = composition.PartTemplates[part.Role];
                    RecordControlTemplateParameterOrigins(templateModel, replacement, replacementSource.Assignment,
                        replacementSource.ParameterOverrides?.Keys.ToHashSet() ?? [], id, part.Role, null, part.State, ReplacementMap);
                    var replacementContext = context.SetItems(replacement.Nodes.Select(n =>
                        KeyValuePair.Create(n.Id, n with { TemplateVisual = true })));
                    var replacementId = Visit(replacementRoot, replacementContext, ReplacementMap, depth + 1, true, id);
                    var visual = result[replacementId];
                    var geometry = old.Properties.Where(p => PlacementProperties.Contains(p.Key) && p.Key is not ("opacity" or "visible" or "editorLocked") &&
                        profile.GetProperty(visual.Kind, p.Key) is not null);
                    result[replacementId] = visual with { Properties = visual.Properties.SetItems(geometry) };
                }
                var pendingVisual = new Stack<Guid>();
                pendingVisual.Push(visualRootId);
                while (pendingVisual.TryPop(out var child))
                {
                    var visual = result[child];
                    foreach (var nested in visual.ChildIds) pendingVisual.Push(nested);
                    result[child] = visual with { TemplateVisual = true, NumericPart = null, NumericTemplateOwner = false,
                        TogglePart = null, ToggleOwner = null, TextInputPart = null, TextInputOwner = null, RangePart = null, RangeOwner = null, RangeGeometry = null, TabHeader = null, TabHeaderPanel = false, ButtonState = null, ButtonUsesNativeState = null };
                }
                occurrence = occurrence with { StateKey = stateKey };
                result[stateKey] = result[stateKey] with { TogglePart = occurrence };
                var visualRoot = result[visualRootId];
                var rootProps = visualRoot.Properties.SetItem("x", new NodeNumberValue(0)).SetItem("y", new NodeNumberValue(0))
                    .SetItem("positionMode", new NodeEnumValue("Auto"));
                foreach (var axis in new[] { "width", "height" })
                    if (profile.GetProperty(visualRoot.Kind, axis + "Mode") is not null &&
                        effective.Properties.GetValueOrDefault(axis + "Mode") is not NodeEnumValue { Value: "Content" })
                        rootProps = rootProps.SetItem(axis + "Mode", new NodeEnumValue("Fill"));
                result[visualRootId] = visualRoot with { Properties = rootProps };
                var properties = profile.Kinds.Single(k => k.Kind == source.Kind).Properties
                    .Where(p => PlacementProperties.Contains(p.Key) && p.Value.DefaultValue is not null && profile.GetProperty("Frame", p.Key) is not null)
                    .ToImmutableSortedDictionary(p => p.Key, p => p.Value.DefaultValue!, StringComparer.Ordinal)
                    .SetItems(effective.Properties.Where(p => PlacementProperties.Contains(p.Key) && profile.GetProperty("Frame", p.Key) is not null))
                    .SetItem("layout", new NodeEnumValue("Horizontal"))
                    .SetItem("backgroundColor", new NodeColorValue(0, 0, 0, 0))
                    .SetItem("borderWidth", new NodeNumberValue(0));
                Add(effective with { Kind = "Frame", ChildIds = [visualRootId], Properties = properties,
                    ToggleOwner = occurrence, ControlTemplate = null });
                return id;
            }
            catch (InvalidOperationException error)
            {
                diagnostics.Add(new("INVALID_CONTROL_TEMPLATE", id, "controlTemplate", error.Message));
                RollbackAddedNodes(previousCount);
                Add(effective with { ControlTemplate = null, TogglePart = occurrence with { Native = true } });
                return id;
            }
        }

        private (Guid Root, IReadOnlyDictionary<string, Guid> Roles, Func<Guid, Guid> Map) ProjectVisualTree(ResolvedControlComposition template,
            ComponentModel templateModel, ControlTemplateComposition composition, Guid id, ImmutableDictionary<Guid, NodeStructure> context, int depth,
            ControlVisualState fullState,
            Func<string, Guid> partId, Func<Guid, Guid> mapContent, IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> content, int salt,
            Guid? subtreeRoot = null)
        {
            Guid RootOf(Guid definition) => templateModel.Definitions.Single(d => d.Id == definition).RootNodeId;
            var root = subtreeRoot ?? RootOf(template.Full.DefinitionId);
            var members = template.Full.Nodes.Select(n => n.Id).ToHashSet();
            var projectedParts = template.Parts;
            if (subtreeRoot is not null)
            {
                var subtreeMembers = ComponentValidator.Descendants(template.Full.Nodes.ToDictionary(n => n.Id), root);
                projectedParts = template.Parts.Where(p => subtreeMembers.Contains(p.PlacementNodeId)).ToArray();
            }
            var parts = projectedParts.ToDictionary(p => p.PlacementNodeId);
            bool RoleAtRoot(ResolvedControlPart p) => p.Replacement is null || RootOf(p.Replacement.DefinitionId) == p.RoleNodeId;
            Guid Map(Guid sourceId) => !members.Contains(sourceId) ? mapContent(sourceId) :
                parts.TryGetValue(sourceId, out var p) && RoleAtRoot(p) ? partId(p.Role) : Derived(id, sourceId, salt);
            RecordControlTemplateParameterOrigins(templateModel, template.Full, composition.Full.Assignment,
                composition.Full.ParameterOverrides?.Keys.ToHashSet() ?? [], id, "Full", null, fullState, Map);
            var replacements = context.SetItems(template.Full.Nodes.Select(n => KeyValuePair.Create(n.Id, n with { TemplateVisual = true })));
            foreach (var (container, children) in content)
                replacements = replacements.SetItem(container, replacements[container] with { ChildIds = children });
            var visualRoot = Visit(root, replacements, Map, depth + 1, true, id);
            foreach (var part in projectedParts)
            {
                if (part.Replacement is not { } replacement) continue;
                var placement = Map(part.PlacementNodeId);
                var before = result[placement];
                var pending = new Stack<Guid>();
                pending.Push(placement);
                while (pending.TryPop(out var previous))
                {
                    foreach (var child in result[previous].ChildIds) pending.Push(child);
                    result.Remove(previous);
                }
                var replacementRoot = RootOf(replacement.DefinitionId);
                Guid ReplacementMap(Guid sourceId) => sourceId == replacementRoot ? placement :
                    sourceId == part.RoleNodeId ? partId(part.Role) : Derived(placement, sourceId, salt + 1);
                var replacementSource = composition.PartTemplates[part.Role];
                RecordControlTemplateParameterOrigins(templateModel, replacement, replacementSource.Assignment,
                    replacementSource.ParameterOverrides?.Keys.ToHashSet() ?? [], id, part.Role, null, part.State, ReplacementMap);
                var replacementContext = context.SetItems(replacement.Nodes.Select(n => KeyValuePair.Create(n.Id, n with { TemplateVisual = true })));
                var replacementId = Visit(replacementRoot, replacementContext, ReplacementMap, depth + 1, true, id);
                var visual = result[replacementId];
                result[replacementId] = visual with { Properties = visual.Properties.SetItems(before.Properties.Where(p =>
                    PlacementProperties.Contains(p.Key) && p.Key is not ("opacity" or "visible" or "editorLocked") &&
                    profile.GetProperty(visual.Kind, p.Key) is not null)) };
            }
            var supplied = content.Values.SelectMany(c => c).Select(mapContent).ToHashSet();
            var visuals = new Stack<Guid>();
            visuals.Push(visualRoot);
            while (visuals.TryPop(out var child))
            {
                if (supplied.Contains(child)) continue;
                var visual = result[child];
                foreach (var nested in visual.ChildIds) visuals.Push(nested);
                result[child] = visual with { TemplateVisual = true, NumericPart = null, NumericTemplateOwner = false,
                    TogglePart = null, ToggleOwner = null, TextInputPart = null, TextInputOwner = null, RangePart = null, RangeOwner = null, RangeGeometry = null,
                    DisclosurePart = null, DisclosureVisualPart = null, DisclosureOwner = null,
                    TabHeader = null, TabHeaderPanel = false, ButtonState = null, ButtonUsesNativeState = null };
            }
            return (visualRoot, projectedParts.ToDictionary(p => p.Role, p => partId(p.Role)), Map);
        }

        private void FitVisualRoot(Guid rootId, NodeStructure owner)
        {
            var root = result[rootId];
            var props = root.Properties.SetItem("x", new NodeNumberValue(0)).SetItem("y", new NodeNumberValue(0))
                .SetItem("positionMode", new NodeEnumValue("Auto"));
            foreach (var axis in new[] { "width", "height" })
                if (profile.GetProperty(root.Kind, axis + "Mode") is not null &&
                    owner.Properties.GetValueOrDefault(axis + "Mode") is not NodeEnumValue { Value: "Content" })
                    props = props.SetItem(axis + "Mode", new NodeEnumValue("Fill"));
            result[rootId] = root with { Properties = props };
        }

        private ImmutableSortedDictionary<string, NodePropertyValue> OwnerFrameProperties(NodeStructure owner) =>
            profile.Kinds.Single(k => k.Kind == owner.Kind).Properties
                .Where(p => PlacementProperties.Contains(p.Key) && p.Value.DefaultValue is not null && profile.GetProperty("Frame", p.Key) is not null)
                .ToImmutableSortedDictionary(p => p.Key, p => p.Value.DefaultValue!, StringComparer.Ordinal)
                .SetItems(owner.Properties.Where(p => PlacementProperties.Contains(p.Key) && profile.GetProperty("Frame", p.Key) is not null))
                .SetItem("layout", new NodeEnumValue("Horizontal"))
                .SetItem("backgroundColor", new NodeColorValue(0, 0, 0, 0))
                .SetItem("borderWidth", new NodeNumberValue(0));

        private Guid ProjectTextInput(NodeStructure source, Guid id, ImmutableDictionary<Guid, NodeStructure> context, Func<Guid, Guid> map, int depth)
        {
            changed = true;
            var effective = Effective(source, id, source.Id) with { Id = id };
            var contract = ControlTemplateContracts.TextInput;
            var occurrence = TextInputPartOccurrence.Create(effective, profile,
                options.TextValues?.TryGetValue(id, out var suppliedValue) == true ? suppliedValue ?? "" : null);
            Guid PartId(string role) => DefaultNumericTemplate.StableId(id, "text-input:" + role);
            ControlVisualState Flags(string role) => options.SemanticPartStates?.LastOrDefault(s => s.NodeId == id &&
                s.MatchesRole(contract, role) && s.TabId is null)?.Flags
                ?? (role == "InputEditor" && options.ControlPartStates?.TryGetValue(id, out var f) == true ? f : (ControlVisualState?)null)
                ?? options.ControlPartStates?.GetValueOrDefault(PartId(role)) ?? ControlVisualState.Default;
            var requested = Flags("InputEditor");
            if (!options.ExpandComponents && (options.DesignCollectionLimit is null || original.ContainsKey(id)) && effective.Properties.GetValueOrDefault("designState") is NodeEnumValue design &&
                Enum.TryParse<ControlVisualState>(design.Value, out var authored))
                requested |= authored;
            var state = occurrence.ResolveState(requested);
            occurrence = occurrence with { State = state };
            var partStates = contract.Parts.Where(p => p.IsFunctional).ToDictionary(p => p.Name,
                p => p.Name == "InputEditor" ? state : occurrence.ResolveState(Flags(p.Name)));
            var fullState = partStates.Values.Aggregate(state, (a, b) => a | b);
            var previousCount = addedIds.Count;
            ImmutableSortedDictionary<string, NodePropertyValue> EditorProperties(ImmutableSortedDictionary<string, NodePropertyValue> props) =>
                props.SetItem("value", new NodeStringValue(occurrence.Value))
                    .SetItem("placeholder", new NodeStringValue(occurrence.Placeholder))
                    .SetItem("enabled", new NodeBooleanValue(occurrence.Enabled))
                    .SetItem("invalid", new NodeBooleanValue(occurrence.Invalid))
                    .SetItem("multiline", new NodeBooleanValue(occurrence.Multiline))
                    .SetItem("inputType", new NodeEnumValue(occurrence.IsPassword ? "Password" : "Text"));
            Guid Native(ImmutableSortedDictionary<string, NodePropertyValue> props, bool usesNativeState = true)
            {
                var transient = state & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused | ControlVisualState.Disabled);
                Add(effective with { ChildIds = [], Properties = EditorProperties(props), ControlTemplate = null,
                    TextInputPart = occurrence with { Native = true, StateKey = id },
                    ButtonState = transient != ControlVisualState.Default ? transient : null,
                    ButtonUsesNativeState = usesNativeState ? null : false });
                return id;
            }
            try
            {
                var configuration = effective.ControlTemplate;
                var templateModel = model;
                var templateNodes = sourceNodes;
                if (configuration is null)
                {
                    var seed = DefaultNumericTemplate.StableId(id, "implicit-text-input");
                    while (definitions.ContainsKey(seed)) seed = DefaultNumericTemplate.StableId(seed, "implicit-text-input");
                    var standard = DefaultTextInputTemplate.Create(seed, effective, profile);
                    configuration = standard.Configuration;
                    templateModel = model with { Definitions = [standard.Definition], Structure = document with { Nodes = standard.Nodes } };
                    templateNodes = new ComponentNodeIndex(standard.Nodes);
                }
                var composition = ControlTemplateDocument.Composition(templateModel, configuration, source.Kind);
                var template = ControlTemplateCompositionResolver.Resolve(templateModel, contract, composition, occurrence.Context(),
                    fullState, partStates, profile, templateNodes);
                var definition = templateModel.Definitions.Single(d => d.Id == template.Full.DefinitionId);
                var root = template.Full.Nodes.Single(n => n.Id == definition.RootNodeId);
                var content = ControlTemplateDocument.ResolveContent(contract, definition, source,
                    child => alreadyProjectedContent.Contains(child) ? result[child] : Source(child, context),
                    slot => diagnostics.Add(new("MISSING_CONTROL_SLOT", id, "controlSlot", $"TextInput template does not declare '{slot}'.")));
                var editor = template.Parts.Single(p => p.Role == "InputEditor");
                if (root.Kind == "TextInput" && editor.PlacementNodeId == root.Id && editor.Replacement is null &&
                    root.ChildIds.Count == 0 && !instances.ContainsKey(root.Id) && template.Parts.Count == 1)
                {
                    var props = NativePlacement(root, source, effective);
                    if (source.ControlTemplate is null && !options.ExpandComponents &&
                        effective.Properties.GetValueOrDefault("designState") is NodeEnumValue legacy)
                        props = props.SetItem("designState", legacy);
                    return Native(props, editor.UsesNativeState);
                }
                var projected = ProjectVisualTree(template, templateModel, composition, id, context, depth, fullState,
                    PartId, map, content, 47);
                foreach (var part in template.Parts.Where(p => contract.Parts.Any(c => c.Name == p.Role && c.IsFunctional)))
                {
                    var roleId = projected.Roles[part.Role];
                    var node = result[roleId];
                    var info = occurrence with { Role = part.Role, StateKey = roleId, State = part.State };
                    result[roleId] = node with { TextInputPart = info,
                        Properties = part.Role == "InputEditor" ? EditorProperties(node.Properties) : node.Properties };
                }
                FitVisualRoot(projected.Root, effective);
                Add(effective with { Kind = "Frame", ChildIds = [projected.Root], Properties = OwnerFrameProperties(effective),
                    TextInputOwner = occurrence, ControlTemplate = null });
                return id;
            }
            catch (InvalidOperationException error)
            {
                diagnostics.Add(new("INVALID_CONTROL_TEMPLATE", id, "controlTemplate", error.Message));
                RollbackAddedNodes(previousCount);
                return Native(effective.Properties);
            }
        }

        private Guid ProjectRange(NodeStructure source, Guid id, ImmutableDictionary<Guid, NodeStructure> context, int depth)
        {
            changed = true;
            var effective = Effective(source, id, source.Id) with { Id = id };
            var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == source.Kind);
            var slider = source.Kind == "Slider";
            var role = slider ? "SliderSurface" : "Indicator";
            var occurrence = RangePartOccurrence.Create(effective, profile,
                !effective.PrototypeBindings.ContainsKey("value") && options.NumericValues?.TryGetValue(id, out var suppliedValue) == true ? suppliedValue : null);
            Guid PartId(string name) => DefaultNumericTemplate.StableId(id, "range:" + name);
            var requested = slider ? options.SemanticPartStates?.LastOrDefault(s => s.NodeId == id &&
                s.MatchesRole(contract, role) && s.TabId is null)?.Flags
                ?? (options.ControlPartStates?.TryGetValue(id, out var flags) == true ? flags : (ControlVisualState?)null)
                ?? options.ControlPartStates?.GetValueOrDefault(PartId(role)) ?? ControlVisualState.Default : ControlVisualState.Default;
            if (!options.ExpandComponents && (options.DesignCollectionLimit is null || original.ContainsKey(id)) && effective.Properties.GetValueOrDefault("designState") is NodeEnumValue design &&
                Enum.TryParse<ControlVisualState>(design.Value, out var authored))
                requested |= authored;
            var state = occurrence.ResolveState(requested);
            occurrence = occurrence with { State = state };
            var previousCount = addedIds.Count;
            Guid Native(ImmutableSortedDictionary<string, NodePropertyValue> props)
            {
                foreach (var (key, value) in occurrence.Context().Where(p => p.Key is not ("Orientation" or "NormalizedValue")))
                    props = props.SetItem(char.ToLowerInvariant(key[0]) + key[1..], ComponentPropertyBindings.Convert(value)!);
                if (slider) props = props.SetItem("orientation", new NodeEnumValue(occurrence.Orientation));
                var transient = state & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused | ControlVisualState.Disabled);
                Add(effective with { Properties = props, ControlTemplate = null,
                    RangePart = slider ? occurrence with { Native = true, StateKey = id } : null,
                    ButtonState = transient != ControlVisualState.Default ? transient : null });
                return id;
            }
            try
            {
                var configuration = effective.ControlTemplate;
                var templateModel = model;
                var templateNodes = sourceNodes;
                if (configuration is null)
                {
                    var seed = DefaultNumericTemplate.StableId(id, "implicit-range");
                    while (definitions.ContainsKey(seed)) seed = DefaultNumericTemplate.StableId(seed, "implicit-range");
                    var standard = DefaultRangeTemplate.Create(seed, effective, profile);
                    configuration = standard.Configuration;
                    templateModel = model with { Definitions = [standard.Definition], Structure = document with { Nodes = standard.Nodes } };
                    templateNodes = new ComponentNodeIndex(standard.Nodes);
                }
                var composition = ControlTemplateDocument.Composition(templateModel, configuration, source.Kind);
                var template = ControlTemplateCompositionResolver.Resolve(templateModel, contract, composition, occurrence.Context(),
                    state, new Dictionary<string, ControlVisualState>(), profile, templateNodes);
                var definition = templateModel.Definitions.Single(d => d.Id == template.Full.DefinitionId);
                var metadata = definition.ControlTemplate!;
                var root = template.Full.Nodes.Single(n => n.Id == definition.RootNodeId);
                var primary = template.Parts.Single(p => p.Role == role);
                if (root.Kind == source.Kind && primary.PlacementNodeId == root.Id && primary.Replacement is null &&
                    root.ChildIds.Count == 0 && !instances.ContainsKey(root.Id) && template.Parts.Count == 1 &&
                    metadata.GeometryBindings.Count == 0 && metadata.TextBindings.Count == 0)
                {
                    var props = NativePlacement(root, source, effective);
                    if (source.ControlTemplate is null && !options.ExpandComponents &&
                        effective.Properties.GetValueOrDefault("designState") is NodeEnumValue legacy)
                        props = props.SetItem("designState", legacy);
                    return Native(props);
                }
                var projected = ProjectVisualTree(template, templateModel, composition, id, context, depth, state,
                    PartId, static x => x, new Dictionary<Guid, IReadOnlyList<Guid>>(), 51);
                var thumbSource = template.Parts.FirstOrDefault(p => p.Role == "Thumb")?.PlacementNodeId;
                Guid? thumb = slider && thumbSource is Guid t ? projected.Map(t) : null;
                var reference = metadata.GeometryBindings.FirstOrDefault()?.ReferenceNodeId ??
                    template.Parts.FirstOrDefault(p => p.Role == "Track")?.PlacementNodeId ?? primary.PlacementNodeId;
                var refId = projected.Map(reference);
                var vertical = metadata.GeometryBindings.FirstOrDefault()?.Axis switch
                {
                    NormalizedGeometryAxis.Vertical => true,
                    NormalizedGeometryAxis.Horizontal => false,
                    _ => occurrence.Orientation == "Vertical"
                };
                if (slider && vertical != (occurrence.Orientation == "Vertical"))
                    throw new InvalidOperationException("The geometry axis does not match Slider orientation.");
                foreach (var binding in metadata.GeometryBindings)
                {
                    var target = projected.Map(binding.TargetNodeId);
                    result[target] = result[target] with { RangeGeometry = new(projected.Map(binding.ReferenceNodeId), thumb,
                        occurrence.NormalizedValue, binding.Operation, vertical) };
                }
                foreach (var binding in metadata.TextBindings)
                {
                    var target = projected.Map(binding.TargetNodeId);
                    result[target] = result[target] with { Properties = result[target].Properties.SetItem("text",
                        new NodeStringValue(NormalizedGeometry.Format(binding.ContextField == "Value" ? occurrence.Value : occurrence.NormalizedValue, binding.Format))) };
                }
                if (slider)
                {
                    var part = projected.Roles[role];
                    result[part] = result[part] with { RangePart = occurrence with { StateKey = part, ReferenceId = refId, ThumbId = thumb } };
                }
                FitVisualRoot(projected.Root, effective);
                Add(effective with { Kind = "Frame", ChildIds = [projected.Root], Properties = OwnerFrameProperties(effective),
                    RangeOwner = occurrence, ControlTemplate = null });
                return id;
            }
            catch (InvalidOperationException error)
            {
                diagnostics.Add(new("INVALID_CONTROL_TEMPLATE", id, "controlTemplate", error.Message));
                RollbackAddedNodes(previousCount);
                return Native(effective.Properties);
            }
        }

        private Guid ProjectNumeric(NodeStructure source, ControlTemplateConfiguration? configuration, Guid id,
            ImmutableDictionary<Guid, NodeStructure> context, int depth)
        {
            changed = true;
            var effective = Effective(source, id, source.Id);
            configuration = effective.ControlTemplate ?? configuration;
            var values = ControlTemplateDocument.NumericContext(effective, profile);
            double Number(string key) => ((ComponentNumber)values[key]).Value;
            var initial = Number("Value");
            var minimum = Number("Minimum");
            var maximum = Number("Maximum");
            var step = Number("Step");
            var value = options.NumericValues?.GetValueOrDefault(id, initial) ?? initial;
            if (options.NumericValues?.ContainsKey(id) == true)
            {
                try
                {
                    FigVam.Domain.Preview.PreviewDemoValues.Parse(FigVam.Domain.Preview.PreviewValueKind.Number,
                        FigVam.Domain.Preview.PreviewDemoValues.Serialize(new FigVam.Domain.Preview.PreviewNumberValue(value)),
                        new(false, Minimum: minimum, Maximum: maximum, Step: step));
                }
                catch (InvalidOperationException)
                {
                    diagnostics.Add(new("INVALID_NUMERIC_VALUE", id, "value", "Runtime numeric value violates the control constraints."));
                    value = initial;
                }
            }
            var enabled = ((ComponentBool)values["Enabled"]).Value;
            var invalid = ((ComponentBool)values["Invalid"]).Value;
            var placeholder = ((ComponentText)values["Placeholder"]).Value;
            var ownerState = enabled ? ControlVisualState.Default : ControlVisualState.Disabled;
            if (!options.ExpandComponents && (options.DesignCollectionLimit is null || original.ContainsKey(id)) && effective.Properties.GetValueOrDefault("designState") is NodeEnumValue design &&
                Enum.TryParse<ControlVisualState>(design.Value, out var designState))
                ownerState |= designState & ControlTemplateContracts.NumericInput.States;
            Guid PartId(string role) => Derived(id, id, role switch
            {
                "ValueEditor" => -31, "Increment" => -32, "Decrement" => -33,
                _ => throw new InvalidOperationException("Unknown NumericInput role.")
            });
            ControlVisualState Flags(string role) => options.SemanticPartStates?.LastOrDefault(s => s.NodeId == id && s.Role == role && s.TabId is null && s.PartKey is null)?.Flags
                ?? options.ControlPartStates?.GetValueOrDefault(PartId(role)) ?? ControlVisualState.Default;
            var editorFlags = Flags("ValueEditor");
            invalid |= editorFlags.HasFlag(ControlVisualState.Invalid);
            values = NumericInputTemplateContext.Create(value, minimum, maximum, step, placeholder, enabled, invalid);
            var partStates = ControlTemplateContracts.NumericInput.Parts.ToDictionary(p => p.Name,
                p => NumericInputTemplateContext.PartState(p.Name,
                    ownerState | Flags(p.Name),
                    value, minimum, maximum, enabled, invalid, step));
            var occurrence = new NumericPartOccurrence(id, "", value, minimum, maximum, step, placeholder, enabled, invalid,
                ((ComponentBool)values["CanIncrement"]).Value, ((ComponentBool)values["CanDecrement"]).Value) { ControlEnabled = enabled };
            var previousCount = addedIds.Count;
            var fullState = ownerState | (invalid ? ControlVisualState.Invalid : ControlVisualState.Default);
            foreach (var partState in partStates.Values)
                fullState |= partState & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused);
            try
            {
                var templateModel = model;
                ComponentNodeIndex templateNodes;
                if (configuration is null)
                {
                    var seed = DefaultNumericTemplate.StableId(source.Id, "implicit");
                    while (model.Definitions.Any(d => d.Id == seed)) seed = DefaultNumericTemplate.StableId(seed, "implicit");
                    var standard = DefaultNumericTemplate.Create(seed, effective, profile);
                    configuration = standard.Configuration;
                    definitions[standard.Definition.Id] = standard.Definition;
                    templateModel = model with
                    {
                        Definitions = [standard.Definition],
                        Structure = document with { Nodes = standard.Nodes }
                    };
                    templateNodes = new(standard.Nodes);
                }
                else templateNodes = sourceNodes;
                var composition = ControlTemplateDocument.Composition(templateModel, configuration, source.Kind);
                var template = ControlTemplateCompositionResolver.Resolve(templateModel, ControlTemplateContracts.NumericInput,
                    composition, values, fullState, partStates, profile, templateNodes);
                var root = definitions[template.Full.DefinitionId].RootNodeId;
                Guid templateRootId;
                var roleNodes = template.Parts.ToDictionary(p => p.PlacementNodeId);
                Guid Map(Guid sourceId) => roleNodes.TryGetValue(sourceId, out var part) && (part.Replacement is null || definitions[part.Replacement.DefinitionId].RootNodeId == part.RoleNodeId)
                    ? PartId(part.Role) : Derived(id, sourceId, 31);
                RecordControlTemplateParameterOrigins(templateModel, template.Full, composition.Full.Assignment,
                    composition.Full.ParameterOverrides?.Keys.ToHashSet() ?? [], id, "Full", null, fullState, Map);
                var templateContext = context.SetItems(template.Full.Nodes.Select(n => KeyValuePair.Create(n.Id, n)));
                templateRootId = Visit(root, templateContext, Map, depth + 1, true, id);
                foreach (var part in template.Parts)
                {
                    if (part.Replacement is not { } replacement) continue;
                    var placement = Map(part.PlacementNodeId);
                    var before = result[placement];
                    var pending = new Stack<Guid>();
                    pending.Push(placement);
                    while (pending.TryPop(out var previous))
                    {
                        foreach (var child in result[previous].ChildIds) pending.Push(child);
                        result.Remove(previous);
                    }
                    var replacementRoot = definitions[replacement.DefinitionId].RootNodeId;
                    Guid ReplacementMap(Guid sourceId) => sourceId == replacementRoot ? placement :
                        sourceId == part.RoleNodeId ? PartId(part.Role) : Derived(placement, sourceId, 32);
                    var replacementSource = composition.PartTemplates[part.Role];
                    RecordControlTemplateParameterOrigins(templateModel, replacement, replacementSource.Assignment,
                        replacementSource.ParameterOverrides?.Keys.ToHashSet() ?? [], id, part.Role, null, part.State, ReplacementMap);
                    // A role at the replacement root must retain its stable interaction ID;
                    // retain the layout placement ID as the structural wrapper.
                    var replacementContext = context.SetItems(replacement.Nodes.Select(n => KeyValuePair.Create(n.Id, n)));
                    var replacementId = Visit(replacementRoot, replacementContext, ReplacementMap, depth + 1, true, id);
                    var replacementNode = result[replacementId];
                    var geometry = before.Properties.Where(p => PlacementProperties.Contains(p.Key) && p.Key is not ("opacity" or "visible" or "editorLocked") &&
                        profile.GetProperty(replacementNode.Kind, p.Key) is not null);
                    result[replacementId] = replacementNode with { Properties = replacementNode.Properties.SetItems(geometry) };
                }

                var pendingVisual = new Stack<Guid>();
                pendingVisual.Push(templateRootId);
                while (pendingVisual.TryPop(out var child))
                {
                    var visual = result[child];
                    foreach (var descendant in visual.ChildIds) pendingVisual.Push(descendant);
                    result[child] = visual with { TemplateVisual = true, TabHeader = null, TabHeaderPanel = false, NumericPart = null, NumericTemplateOwner = false,
                        TogglePart = null, ToggleOwner = null, TextInputPart = null, TextInputOwner = null, RangePart = null, RangeOwner = null, RangeGeometry = null };
                }
                foreach (var part in template.Parts)
                {
                    var roleId = part.Replacement is { } replacement && definitions[replacement.DefinitionId].RootNodeId == part.RoleNodeId
                        ? Map(part.PlacementNodeId) : PartId(part.Role);
                    var roleNode = result[roleId];
                    result[roleId] = roleNode with { NumericPart = occurrence with { Role = part.Role, StateKey = PartId(part.Role),
                        Enabled = !part.State.HasFlag(ControlVisualState.Disabled) } };
                }
                var visualRoot = result[templateRootId];
                var rootProperties = visualRoot.Properties
                    .SetItem("x", new NodeNumberValue(0)).SetItem("y", new NodeNumberValue(0))
                    .SetItem("positionMode", new NodeEnumValue("Auto"));
                foreach (var axis in new[] { "width", "height" })
                    if (profile.GetProperty(visualRoot.Kind, axis + "Mode") is not null &&
                        effective.Properties.GetValueOrDefault(axis + "Mode") is not NodeEnumValue { Value: "Content" })
                        rootProperties = rootProperties.SetItem(axis + "Mode", new NodeEnumValue("Fill"));
                result[templateRootId] = visualRoot with { Properties = rootProperties };
                var geometryProperties = profile.Kinds.Single(k => k.Kind == "NumericInput").Properties
                    .Where(p => PlacementProperties.Contains(p.Key) && p.Value.DefaultValue is not null && profile.GetProperty("Frame", p.Key) is not null)
                    .ToImmutableSortedDictionary(p => p.Key, p => p.Value.DefaultValue!, StringComparer.Ordinal)
                    .SetItems(effective.Properties.Where(p => PlacementProperties.Contains(p.Key) && profile.GetProperty("Frame", p.Key) is not null))
                    .SetItem("layout", new NodeEnumValue("Horizontal"));
                Add(effective with { Id = id, Kind = "Frame", ChildIds = [templateRootId], Properties = geometryProperties,
                    NumericTemplateOwner = true, ControlTemplate = null });
                return id;
            }
            catch (InvalidOperationException error)
            {
                diagnostics.Add(new("INVALID_CONTROL_TEMPLATE", id, "controlTemplate", error.Message));
                // Remove unreachable partial expansion before returning the original leaf.
                RollbackAddedNodes(previousCount);
                Add(effective with { Id = id, ControlTemplate = null });
                return id;
            }
        }

        private Guid ProjectDisclosure(NodeStructure source, Guid id, ImmutableDictionary<Guid, NodeStructure> context, int depth)
        {
            changed = true;
            var effective = Effective(source, id, source.Id) with { Id = id };
            var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == source.Kind);
            var runtime = options.DisclosureStates?.GetValueOrDefault(id) ?? new PreviewDisclosureState();
            var value = options.DisclosureValues is not null && options.DisclosureValues.TryGetValue(id, out var storedValue)
                ? storedValue ?? "" : null;
            var today = options.PreviewToday ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var occurrence = DisclosureControlPartOccurrence.Create(effective, profile, value,
                runtime.Query, runtime.ActiveKey, runtime.Expanded, runtime.DraftValue, today,
                runtime.Month == 0 ? null : runtime.Month, runtime.Year == 0 ? null : runtime.Year);
            Guid PartId(string role) => DisclosureControlPartOccurrence.StablePartId(id, role);
            ControlVisualState Flags(string role) => options.SemanticPartStates?.LastOrDefault(s =>
                s.NodeId == id && s.Role == role && s.TabId is null && s.PartKey is null)?.Flags
                ?? options.ControlPartStates?.GetValueOrDefault(PartId(role)) ?? ControlVisualState.Default;

            var ownerState = occurrence.Enabled ? ControlVisualState.Default : ControlVisualState.Disabled;
            if (occurrence.Invalid) ownerState |= ControlVisualState.Invalid;
            if (occurrence.HasValue) ownerState |= ControlVisualState.HasValue;
            if (occurrence.Expanded) ownerState |= ControlVisualState.Expanded;
            var partStates = contract.Parts.Where(p => p.IsFunctional).ToDictionary(p => p.Name,
                p => occurrence.Enabled ? ownerState | Flags(p.Name) : ControlVisualState.Disabled |
                    (occurrence.Invalid ? ControlVisualState.Invalid : ControlVisualState.Default));
            if (source.Kind == "DatePicker" && !occurrence.AllowsDate(today))
                partStates["TodayAction"] |= ControlVisualState.Disabled;
            var canClear = (occurrence.HasValue || source.Kind == "ComboBox" && !string.IsNullOrEmpty(occurrence.Query)) &&
                (source.Kind != "Select" || occurrence.AllowEmpty);
            if (source.Kind == "ComboBox" && !canClear && partStates.ContainsKey("ClearButton"))
                partStates["ClearButton"] = ControlVisualState.Disabled |
                    (occurrence.Invalid ? ControlVisualState.Invalid : ControlVisualState.Default);
            var fullState = ownerState;
            foreach (var state in partStates.Values)
                fullState |= state & (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused);
            var previousCount = addedIds.Count;
            try
            {
                var configuration = effective.ControlTemplate;
                var templateModel = model;
                ComponentNodeIndex templateNodes;
                if (configuration is null)
                {
                    var seed = DefaultNumericTemplate.StableId(source.Id, "implicit-disclosure");
                    while (model.Definitions.Any(d => d.Id == seed))
                        seed = DefaultNumericTemplate.StableId(seed, "implicit-disclosure");
                    var standard = DefaultDisclosureTemplate.Create(seed, effective, profile, theme);
                    configuration = standard.Configuration;
                    definitions[standard.Definition.Id] = standard.Definition;
                    templateModel = model with
                    {
                        Definitions = [standard.Definition],
                        Structure = document with { Nodes = standard.Nodes }
                    };
                    templateNodes = new(standard.Nodes);
                }
                else templateNodes = sourceNodes;

                var composition = ControlTemplateDocument.Composition(templateModel, configuration, source.Kind);
                var template = ControlTemplateCompositionResolver.Resolve(templateModel, contract, composition,
                    occurrence.Context(), fullState, partStates, profile, templateNodes);
                var definition = templateModel.Definitions.Single(d => d.Id == template.Full.DefinitionId);
                var content = ControlTemplateDocument.ResolveContent(contract, definition, effective,
                    child => alreadyProjectedContent.Contains(child) ? result[child] : Source(child, context));
                var projected = ProjectVisualTree(template, templateModel, composition, id, context, depth, fullState,
                    PartId, static child => child, content, 57);

                foreach (var part in template.Parts.Where(p => contract.Parts.Single(role => role.Name == p.Role).IsFunctional))
                {
                    if (!projected.Roles.TryGetValue(part.Role, out var roleId) || !result.TryGetValue(roleId, out var roleNode))
                        throw new InvalidOperationException($"Functional role '{part.Role}' was not projected.");
                    var state = partStates[part.Role];
                    var partValue = part.Role switch
                    {
                        "InputEditor" when source.Kind == "ComboBox" => occurrence.Query ?? "",
                        "HexEditor" => runtime.ColorHexText ?? occurrence.DraftColor,
                        "Trigger" => occurrence.Value,
                        _ => occurrence.Value
                    };
                    var label = part.Role switch
                    {
                        "Trigger" when source.Kind == "DatePicker" => "Open calendar",
                        "Trigger" => occurrence.DisplayValue,
                        "InputEditor" => occurrence.DisplayValue,
                        "OptionItem" => "Option",
                        "CalendarDay" => "1",
                        "TimeOption" => "00:00",
                        "PresetSwatch" => "#2F57BFFF",
                        _ => part.Role
                    };
                    var usesTimeColumns = source.Kind == "TimePicker" && projected.Roles.ContainsKey("HourOption") && projected.Roles.ContainsKey("MinuteOption");
                    var partEnabled = occurrence.Enabled && !state.HasFlag(ControlVisualState.Disabled) &&
                        !(part.Role == "TimeOption" && usesTimeColumns);
                    if (part.Role == "ClearButton" && !canClear) partEnabled = false;
                    if (part.Role == "AlphaSlider" && !occurrence.ShowAlpha) partEnabled = false;
                    var properties = roleNode.Properties;
                    // A required Select has no clear affordance. Keep the authored
                    // template role, but hide its occurrence and exclude it from the
                    // Design flow as well as Preview's hidden-node collapse.
                    if (source.Kind == "Select" && part.Role == "ClearButton" && !occurrence.AllowEmpty)
                        properties = properties.SetItem("visible", new NodeBooleanValue(false))
                            .SetItem("positionMode", new NodeEnumValue("Absolute"));
                    result[roleId] = roleNode with
                    {
                        DisclosurePart = new(id, source.Kind, part.Role, null, partValue, label,
                            partEnabled, false, false, occurrence.Invalid, state.ToString(), PartId(part.Role), part.UsesNativeState),
                        DisclosureOwner = part.Role is "Trigger" or "InputEditor" ||
                            source.Kind == "ColorPicker" && part.Role == "ColorField" ? occurrence : roleNode.DisclosureOwner,
                        Properties = part.Role == "AlphaSlider" && !occurrence.ShowAlpha
                            ? properties.SetItem("visible", new NodeBooleanValue(false))
                            : part.Role == "TimeOption" && usesTimeColumns
                                ? properties.SetItem("visible", new NodeBooleanValue(false))
                                    .SetItem("width", new NodeNumberValue(0)).SetItem("height", new NodeNumberValue(0))
                                : properties
                    };
                }

                foreach (var part in template.Parts.Where(p => !contract.Parts.Single(role => role.Name == p.Role).IsFunctional))
                {
                    if (projected.Roles.TryGetValue(part.Role, out var visualId) && result.TryGetValue(visualId, out var visualNode))
                    {
                        var visualProperties = visualNode.Properties;
                        if (part.Role == "Value" && !occurrence.HasValue)
                            visualProperties = visualProperties.SetItem("visible", new NodeBooleanValue(false));
                        if (part.Role == "Placeholder" && occurrence.HasValue)
                            visualProperties = visualProperties.SetItem("visible", new NodeBooleanValue(false));
                        if (part.Role == "EmptyState" && occurrence.Options.Count > 0)
                            visualProperties = visualProperties.SetItem("visible", new NodeBooleanValue(false));
                        if (part.Role == "NoResults" && occurrence.FilteredOptions().Count > 0)
                            visualProperties = visualProperties.SetItem("visible", new NodeBooleanValue(false));
                        if (part.Role == "MonthLabel")
                            visualProperties = visualProperties.SetItem("text", new NodeStringValue(
                                new DateOnly(occurrence.Year, occurrence.Month, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)));
                        result[visualId] = visualNode with
                        {
                            Properties = visualProperties,
                            DisclosureVisualPart = new(id, source.Kind, part.Role, PartId(part.Role)),
                            DisclosureOwner = part.Role == (source.Kind == "DatePicker" ? "CalendarPopup" : "Popup") || part.Role == "PreviewSwatch"
                                ? occurrence : visualNode.DisclosureOwner
                        };
                    }
                }

                if (options.DisclosurePopups?.GetValueOrDefault(id) is { } openPopup)
                {
                    ExpandDynamicRole(openPopup.DynamicRole, openPopup.DynamicParts);
                    if (openPopup.SecondaryDynamicRole is { } secondaryRole)
                        ExpandDynamicRole(secondaryRole, openPopup.SecondaryDynamicParts);
                }

                // Repeated disclosure parts are ordinary transient template
                // occurrences. Resolve each distinct runtime state once, then
                // project just that role's subtree with its stable item ID.
                // This uses the same component/part resolver as other controls,
                // rather than cloning an already-resolved default appearance.
                void ExpandDynamicRole(string roleName, IReadOnlyList<PreviewDynamicPart> items)
                {
                    if (!projected.Roles.TryGetValue(roleName, out var prototypeId) ||
                        !result.TryGetValue(prototypeId, out var prototype)) return;
                    var functionalRole = prototype.DisclosurePart;
                    var visualRole = prototype.DisclosureVisualPart;
                    var parent = result.Values.FirstOrDefault(node => node.ChildIds.Contains(prototypeId));
                    if (parent is null) return;
                    var prototypeMembers = ComponentValidator.Descendants(result, prototypeId);
                    var byState = new Dictionary<ControlVisualState, ResolvedControlComposition>();
                    var dynamicIds = new List<Guid>(items.Count);
                    var placement = template.Parts.Single(p => p.Role == roleName).PlacementNodeId;
                    for (var index = 0; index < items.Count; index++)
                    {
                        var item = items[index];
                        var state = item.State is not null && Enum.TryParse<ControlVisualState>(item.State, out var parsed)
                            ? parsed : ControlVisualState.Default;
                        if (item.Enabled)
                            state |= options.SemanticPartStates?.LastOrDefault(s => s.NodeId == id && s.Role == roleName &&
                                s.PartKey == item.Key)?.Flags ?? ControlVisualState.Default;
                        if (functionalRole?.Invalid == true) state |= ControlVisualState.Invalid;
                        if (item.Selected) state |= ControlVisualState.Selected;
                        if (item.Active) state |= ControlVisualState.Active;
                        if (!item.Enabled) state |= ControlVisualState.Disabled;
                        if (!byState.TryGetValue(state, out var itemTemplate))
                        {
                            var itemStates = new Dictionary<string, ControlVisualState>(partStates);
                            if (functionalRole is not null) itemStates[roleName] = state;
                            itemTemplate = ControlTemplateCompositionResolver.Resolve(templateModel, contract,
                                composition, occurrence.Context(), state, itemStates, profile, templateNodes);
                            byState.Add(state, itemTemplate);
                        }
                        var start = addedIds.Count;
                        var itemProjection = ProjectVisualTree(itemTemplate, templateModel, composition, item.Id, context, depth,
                            state, role => role == roleName ? item.Id : DisclosureControlPartOccurrence.StablePartId(item.Id, role),
                            static child => child, new Dictionary<Guid, IReadOnlyList<Guid>>(), 57, placement);
                        var dynamicNode = result[item.Id];
                        var properties = dynamicNode.Properties;
                        if (profile.GetProperty(dynamicNode.Kind, "text") is not null)
                            properties = properties.SetItem("text", new NodeStringValue(item.Label));
                        if (profile.GetProperty(dynamicNode.Kind, "value") is not null)
                            properties = properties.SetItem("value", new NodeStringValue(item.Value));
                        if (roleName == "CalendarDay")
                            properties = properties.SetItem("gridRow", new NodeNumberValue(index / 7 + 1))
                                .SetItem("gridColumn", new NodeNumberValue(index % 7 + 1));
                        // Keep the functional role address separate from the
                        // authored visual state. The browser only provides
                        // native chrome when the variant did not own appearance.
                        var resolvedPart = itemTemplate.Parts.Single(p => p.Role == roleName);
                        result[item.Id] = dynamicNode with
                        {
                            Name = item.Label, Properties = properties,
                            DisclosurePart = functionalRole is null ? null : functionalRole with
                            {
                                Key = item.Key, Value = item.Value, Label = item.Label, Enabled = item.Enabled,
                                Selected = item.Selected, Active = item.Active, State = state.ToString(),
                                StateKey = DisclosureControlPartOccurrence.StablePartId(id, roleName, item.Key),
                                Native = resolvedPart.UsesNativeState
                            },
                            DisclosureVisualPart = visualRole is null ? null : visualRole with
                            {
                                StateKey = DisclosureControlPartOccurrence.StablePartId(id, roleName, item.Key)
                            }
                        };
                        // A replacement may use a wrapper outside its functional
                        // role. Preserve the existing dynamic role placement
                        // contract; only the role subtree is repeated.
                        if (itemProjection.Root != item.Id)
                        {
                            var members = ComponentValidator.Descendants(result, item.Id);
                            foreach (var extra in addedIds.Skip(start).Where(nodeId => !members.Contains(nodeId)))
                                result.Remove(extra);
                        }
                        dynamicIds.Add(item.Id);
                    }
                    result[parent.Id] = parent with
                    {
                        ChildIds = parent.ChildIds.SelectMany(child => child == prototypeId ?
                            (IEnumerable<Guid>)dynamicIds : new[] { child }).ToArray()
                    };
                    foreach (var member in prototypeMembers) result.Remove(member);
                }

                var popupRole = source.Kind == "DatePicker" ? "CalendarPopup" : "Popup";
                if (projected.Roles.TryGetValue(popupRole, out var popupId) && result.TryGetValue(popupId, out var popup))
                    result[popupId] = popup with
                    {
                        DisclosurePopupProperties = popup.Properties,
                        Properties = popup.Properties.SetItem("visible", new NodeBooleanValue(false))
                            .SetItem("positionMode", new NodeEnumValue("Absolute"))
                            .SetItem("width", new NodeNumberValue(0)).SetItem("height", new NodeNumberValue(0))
                            .SetItem("widthMode", new NodeEnumValue("Fixed")).SetItem("heightMode", new NodeEnumValue("Fixed"))
                    };

                FitVisualRoot(projected.Root, effective);
                Add(effective with
                {
                    Id = id, Kind = "Frame", ChildIds = [projected.Root],
                    // The owner bounds are the closed control hit area. Its popup is laid out separately.
                    Properties = OwnerFrameProperties(effective).SetItem("overflow", new NodeEnumValue("Clip")), ControlTemplate = null,
                    DisclosureOwner = occurrence
                });
                return id;
            }
            catch (InvalidOperationException error)
            {
                diagnostics.Add(new("INVALID_CONTROL_TEMPLATE", id, "controlTemplate", error.Message));
                RollbackAddedNodes(previousCount);
                Add(effective with { ControlTemplate = null });
                return id;
            }
        }

        private Guid ProjectTabs(NodeStructure source, TabControlDefinition tabs, Guid id,
            ImmutableDictionary<Guid, NodeStructure> context, Func<Guid, Guid> map, int depth, bool forceExpand, Guid scope,
            Func<Guid, Guid>? projectContent = null)
        {
            changed = true;
            if (options.RuntimeOccurrence is not null)
            {
                // Session indexing retains inactive content without expanding visual headers.
                var allChildren = source.ChildIds.Select(child => Visit(child, context, map, depth + 1, forceExpand, scope)).ToArray();
                Add(source with { Id = id, ChildIds = allChildren, TabControl = TabControlDocument.Remap(tabs, map) });
                return id;
            }
            var effective = Effective(source, id, source.Id);
            tabs = effective.TabControl ?? tabs;
            var active = TabControlSelection.Initial(tabs);
            if (options.TabSelections?.TryGetValue(id, out var proposed) == true)
            {
                var originalTab = tabs.Tabs.FirstOrDefault(t => map(t.ContentNodeId) == proposed);
                if (originalTab is not null && (originalTab.Enabled || !options.ExpandComponents)) active = originalTab.ContentNodeId;
                else if (proposed is null && TabControlSelection.CanSelect(tabs.Tabs, null)) active = null;
                else diagnostics.Add(new("INVALID_TAB_SELECTION", id, "tabControl", "The requested tab is unavailable."));
            }
            var horizontal = tabs.Placement is TabHeaderPlacement.Top or TabHeaderPlacement.Bottom;
            var panelId = Derived(id, id, -1);
            var headerIds = new List<Guid>();
            for (var index = 0; index < tabs.Tabs.Count; index++)
            {
                var tab = tabs.Tabs[index];
                var headerId = Derived(id, tab.ContentNodeId, 17);
                if (options.TabAliases is not null) options.TabAliases[(id, tab.ContentNodeId)] = map(tab.ContentNodeId);
                var semanticState = options.SemanticPartStates?.LastOrDefault(s => s.NodeId == id && s.Role == "Header" &&
                    (s.TabId == tab.ContentNodeId || s.TabId == map(tab.ContentNodeId)));
                var state = (semanticState?.Flags ?? options.TabHeaderStates?.GetValueOrDefault(headerId) ?? ControlVisualState.Default) &
                    (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused);
                if (tab.ContentNodeId == active) state |= ControlVisualState.Selected;
                if (!tab.Enabled) state = (state & ControlVisualState.Selected) | ControlVisualState.Disabled;
                var assignment = tab.HeaderTemplate ?? tabs.HeaderTemplate;
                try
                {
                    var template = ControlTemplateResolver.Resolve(model, assignment,
                        TabControlSelection.HeaderContext(tab, index, active),
                        tab.HeaderParameters ?? ImmutableDictionary<Guid, ComponentValue>.Empty, state, profile, sourceNodes);
                    var templateRoot = definitions[template.DefinitionId].RootNodeId;
                    var templateContext = context.SetItems(template.Nodes.Select(n => KeyValuePair.Create(n.Id, n)));
                    Guid HeaderMap(Guid child) => child == templateRoot ? headerId : Derived(headerId, child, 0);
                    RecordControlTemplateParameterOrigins(model, template, assignment,
                        (tab.HeaderParameters ?? ImmutableDictionary<Guid, ComponentValue>.Empty).Keys.ToHashSet(),
                        id, "Header", map(tab.ContentNodeId), state, HeaderMap);
                    Visit(templateRoot, templateContext, HeaderMap, depth + 1, true);
                    var pending = new Stack<Guid>();
                    pending.Push(headerId);
                    while (pending.TryPop(out var child))
                    {
                        var visual = result[child];
                        foreach (var descendant in visual.ChildIds) pending.Push(descendant);
                        result[child] = visual with { TemplateVisual = true, TabHeader = null, NumericPart = null, NumericTemplateOwner = false,
                            TogglePart = null, ToggleOwner = null, TextInputPart = null, TextInputOwner = null, RangePart = null, RangeOwner = null, RangeGeometry = null };
                    }
                    var header = result[headerId];
                    result[headerId] = header with
                    {
                        TabHeader = new(id, map(tab.ContentNodeId), tab.Title, tab.Enabled, tab.ContentNodeId == active, tabs.Placement),
                        Properties = header.Properties.SetItem("positionMode", new NodeEnumValue("Auto"))
                    };
                    headerIds.Add(headerId);
                }
                catch (InvalidOperationException error)
                {
                    diagnostics.Add(new("INVALID_TAB_TEMPLATE", id, "tabControl", error.Message));
                }
            }

            var panelProperties = ImmutableSortedDictionary.CreateBuilder<string, NodePropertyValue>(StringComparer.Ordinal);
            panelProperties["layout"] = new NodeEnumValue(horizontal ? "Horizontal" : "Vertical");
            panelProperties["widthMode"] = new NodeEnumValue(horizontal ? "Fill" : "Fixed");
            panelProperties["heightMode"] = new NodeEnumValue(horizontal ? "Fixed" : "Fill");
            panelProperties["overflow"] = new NodeEnumValue(horizontal ? "ScrollHorizontal" : "ScrollVertical");
            panelProperties["crossAlignment"] = new NodeEnumValue("Center");
            void HeaderProperty(string from, string to)
            {
                var value = effective.Properties.GetValueOrDefault(from) ?? profile.GetProperty("TabControl", from)?.DefaultValue;
                if (value is not null) panelProperties[to] = value;
            }
            HeaderProperty("headerSize", horizontal ? "height" : "width");
            HeaderProperty("headerSizeMode", horizontal ? "heightMode" : "widthMode");
            HeaderProperty("headerCrossAlignment", "crossAlignment");
            if (effective.Properties.GetValueOrDefault("headerOverflow") is NodeEnumValue { Value: "Clip" })
                panelProperties["overflow"] = new NodeEnumValue("Clip");
            HeaderProperty("headerGap", "gap");
            foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
                HeaderProperty("headerPadding" + side, "padding" + side);
            HeaderProperty("headerAlignment", "mainAlignment");
            HeaderProperty("headerBackgroundColor", "backgroundColor");
            HeaderProperty("headerBorderColor", "borderColor");
            HeaderProperty("headerBorderWidth", "borderWidth");
            HeaderProperty("headerScrollbarVisibility", "scrollbarVisibility");
            Add(new(panelId, "Frame", headerIds) { Name = "Tab headers", Properties = panelProperties.ToImmutable(), TemplateVisual = true, TabHeaderPanel = true });
            var children = new List<Guid> { panelId };
            if (active is Guid content)
            {
                var contentId = projectContent?.Invoke(content) ?? Visit(content, context, map, depth + 1, forceExpand, scope);
                var node = result[contentId];
                result[contentId] = node with { Properties = node.Properties
                    .SetItem("widthMode", new NodeEnumValue("Fill")).SetItem("heightMode", new NodeEnumValue("Fill"))
                    .SetItem("positionMode", new NodeEnumValue("Auto")) };
                if (tabs.Placement is TabHeaderPlacement.Bottom or TabHeaderPlacement.Right) children.Insert(0, contentId);
                else children.Add(contentId);
            }
            var defaults = profile.Kinds.Single(k => k.Kind == "TabControl").Properties
                .Where(p => profile.GetProperty("Frame", p.Key) is not null && p.Value.DefaultValue is not null)
                .ToImmutableSortedDictionary(p => p.Key, p => p.Value.DefaultValue!, StringComparer.Ordinal);
            var properties = defaults.SetItems(effective.Properties.Where(p => profile.GetProperty("Frame", p.Key) is not null))
                .SetItem("layout", new NodeEnumValue(horizontal ? "Vertical" : "Horizontal"))
                .SetItem("overflow", new NodeEnumValue("Clip"));
            Add(effective with { Id = id, Kind = "Frame", ChildIds = children, Properties = properties,
                TabControl = tabs with { Tabs = tabs.Tabs.Select(t => t with { ContentNodeId = map(t.ContentNodeId) }).ToArray(),
                    DefaultTabId = tabs.DefaultTabId is Guid defaultId ? map(defaultId) : null } });
            return id;
        }

        private IReadOnlyList<Guid> ProjectCollectionItems(Guid owner, Guid sourceOwner, NodeRepeaterResult evaluation,
            RepeaterCollectionInfo collection, int depth)
        {
            // Item errors are nonfatal; keep the rest of the collection and the
            // original template property for each failed override.
            foreach (var error in evaluation.ItemDiagnostics.Take(100))
                diagnostics.Add(new(error.Code, owner, error.Property,
                    $"Record {error.ItemKey}, node {error.NodeId}: {error.Message}"));
            if (evaluation.ItemDiagnostics.Count > 100)
                diagnostics.Add(new("DATA_ITEM_DIAGNOSTICS_TRUNCATED", owner, "repeater",
                    $"{evaluation.ItemDiagnostics.Count - 100} further item binding diagnostics; inspect evaluate_repeater by page."));
            var resultIds = new List<Guid>();
            var groups = collection.Groups.ToDictionary(group => group.Key, StringComparer.Ordinal);
            var headers = new HashSet<string>(StringComparer.Ordinal);
            var count = evaluation.ItemContexts.Count;
            if (evaluation.FullPageItemCount is int fullCount && count < fullCount)
                diagnostics.Add(new("DESIGN_COLLECTION_TRUNCATED", owner, "repeater",
                    $"Showing first {count} of {fullCount} page items; content-sized layout represents only the displayed records."));
            for (var index = 0; index < count; index++)
            {
                var item = evaluation.ItemContexts[index];
                var group = item.GroupKey is { } key ? groups.GetValueOrDefault(key) : null;
                var context = group is null ? null : new RepeaterGroupContext(owner, group);
                if (group is not null && evaluation.GroupHeaderNodes.Count > 0)
                {
                    if (headers.Add(group.Key))
                        resultIds.Add(CopyOccurrence(owner, sourceOwner, index, evaluation.GroupHeaderNodes, [], depth,
                            group.Key, groupContext: context, groupHeader: true));
                    if (!group.IsExpanded) continue;
                }
                resultIds.Add(CopyOccurrence(owner, sourceOwner, index, evaluation.TemplateNodes, evaluation.Items![index], depth,
                    evaluation.ItemKeys.Count == 0 ? null : evaluation.ItemKeys[index], item, context));
            }
            return resultIds;
        }

        private Guid CopyOccurrence(Guid owner, Guid sourceOwner, int index, IReadOnlyList<ExpandedRepeaterNode> nodes,
            IReadOnlyList<RepeaterPropertyValue> bindings, int depth, string? itemKey = null, RepeaterItemContext? itemContext = null,
            RepeaterGroupContext? groupContext = null, bool groupHeader = false, Guid? authoringSampleRoot = null)
        {
            if (itemContext is not null) itemContext = itemContext with { RepeaterId = owner };
            var byId = nodes.ToDictionary(n => n.Id);
            var scope = itemKey is null ? Derived(owner, owner, index + 1) : KeyedScope(groupHeader ? Derived(owner, owner, 83) : owner, itemKey);
            Guid ComponentScope(IEnumerable<Guid> path)
            {
                var current = scope;
                foreach (var instance in path) current = Derived(current, instance, 81);
                return current;
            }
            // Keyed occurrences also survive insertion or reordering of sibling template nodes.
            var ids = nodes.ToDictionary(n => n.Id, n => authoringSampleRoot is Guid root && n.Id == nodes[0].Id ? root
                : authoringSampleRoot is not null && n.InstancePath.Count == 0 ? n.SourceNodeId
                : authoringSampleRoot is not null && n.InstancePath.Count == 1 && n.BindingNodeId is Guid anchor ? anchor
                : itemKey is null ? Derived(scope, n.SourceNodeId, n.Id)
                : Derived(ComponentScope(n.InstancePath), n.SourceNodeId, 82));
            if (options.RuntimeAddress is not null || options.RuntimeInteraction is not null)
                foreach (var expanded in nodes)
                {
                    var anchor = expanded.InstancePath.LastOrDefault();
                    if (anchor == Guid.Empty ||
                        !instances.TryGetValue(anchor, out var instance)) continue;
                    var definition = definitions[instance.DefinitionId];
                    if (definition.RootNodeId != expanded.SourceNodeId) continue;
                    if (options.RuntimeAddress is not null)
                        componentAddresses[ComponentScope(expanded.InstancePath)] = (anchor, ids[expanded.Id]);
                    if (options.RuntimeInteraction is null) continue;
                    foreach (var point in definition.InteractionPoints ?? [])
                    {
                        var trigger = nodes.FirstOrDefault(n => n.SourceNodeId == point.NodeId && n.InstancePath.SequenceEqual(expanded.InstancePath));
                        if (trigger is not null)
                            options.RuntimeInteraction(new(anchor, ids[expanded.Id], point.Id, ids[trigger.Id],
                                ComponentScope(expanded.InstancePath.Take(expanded.InstancePath.Count - 1))));
                    }
                }
            var overrides = new Dictionary<int, List<RepeaterPropertyValue>>();
            foreach (var binding in bindings)
            {
                var target = nodes.FirstOrDefault(n => n.BindingNodeId == binding.NodeId ||
                    n.InstancePath.Count == 0 && n.SourceNodeId == binding.NodeId)
                    ?? nodes.First(n => n.SourceNodeId == binding.NodeId);
                if (!overrides.TryGetValue(target.Id, out var values)) overrides[target.Id] = values = [];
                values.Add(binding);
            }
            Guid Copy(int occurrence, int level)
            {
                Check(level);
                var expanded = byId[occurrence];
                var source = original[expanded.SourceNodeId];
                var id = ids[occurrence];
                if (IsDesign()) designOccurrences.Add(id);
                var childIds = expanded.ChildIds.Select(child => ids[child]).ToArray();
                var occurrenceScope = ComponentScope(expanded.InstancePath);
                var node = source with
                {
                    Id = id, Kind = expanded.Kind, ChildIds = childIds, Repeater = null,
                    Properties = expanded.Properties.ToImmutableSortedDictionary(StringComparer.Ordinal)
                };
                if (overrides.TryGetValue(occurrence, out var values))
                {
                    node = node with { Properties = values.Aggregate(node.Properties, (properties, v) => BindingMatch.Apply(properties, v.Property, v.Value)) };
                    foreach (var bindingValue in values)
                    {
                        var binding = original[sourceOwner].Repeater?.Bindings.FirstOrDefault(item =>
                            item.NodeId == bindingValue.NodeId && item.Property == bindingValue.Property);
                        if (binding is null) continue;
                        if (!occurrencePropertyOrigins.TryGetValue(id, out var fields)) occurrencePropertyOrigins[id] = fields = new(StringComparer.Ordinal);
                        if (!fields.TryGetValue(bindingValue.Property, out var origins)) fields[bindingValue.Property] = origins = [];
                        origins.Add(new("collectionItemBinding", sourceOwner, bindingValue.Property,
                            Detail: DescribeBinding(binding.Binding) + (itemKey is null ? "" : $"; itemKey={itemKey}")));
                    }
                }
                foreach (var instancePathId in expanded.InstancePath)
                    foreach (var entry in expanded.PropertyOrigins)
                        if (entry.InstanceId == instancePathId && entry.NodeId == expanded.SourceNodeId)
                        {
                            if (!occurrencePropertyOrigins.TryGetValue(id, out var fields)) occurrencePropertyOrigins[id] = fields = new(StringComparer.Ordinal);
                            if (!fields.TryGetValue(entry.Property, out var origins)) fields[entry.Property] = origins = [];
                            var temporary = options.TemporaryParameterOverrides?.GetValueOrDefault(entry.InstanceId);
                            if (entry.Origin.ParameterId is Guid parameterId &&
                                BoundParameter(entry.InstanceId, ComponentScope(expanded.InstancePath.TakeWhile(p => p != entry.InstanceId).Append(entry.InstanceId)),
                                    id, parameterId, itemContext) is { } bound)
                            {
                                var binding = definitions[instances[entry.InstanceId].DefinitionId].Bindings.Single(b => b.NodeId == entry.NodeId && b.Property == entry.Property);
                                node = node with { Properties = BindingMatch.Apply(node.Properties, entry.Property, ComponentPropertyBindings.ResolveValue(binding, bound)) };
                                origins.Add(entry.Origin with { Detail = "resolution=binding; instance=" + entry.InstanceId.ToString("D") + "; target=" + ComponentParameterDataBindings.Key(parameterId) + "; expression=" + System.Text.Json.JsonSerializer.Serialize<BehaviorExpression>(original[entry.InstanceId].PrototypeBindings[ComponentParameterDataBindings.Key(parameterId)]) + (itemContext is null ? "" : "; itemKey=" + itemContext.Key) });
                            }
                            else origins.Add(temporary?.Contains(entry.Origin.ParameterId.GetValueOrDefault()) == true
                                ? entry.Origin with { Detail = (entry.Origin.Detail ?? "").Replace("override=saved", "override=temporary", StringComparison.Ordinal) }
                                : entry.Origin);
                        }
                var componentAddress = componentAddresses.GetValueOrDefault(occurrenceScope, componentAddresses.GetValueOrDefault(owner));
                if (options.RuntimeAddress is not null && componentAddress.Source != Guid.Empty) componentAddresses[id] = componentAddress;
                options.RuntimeAddress?.Invoke(id, expanded.SourceNodeId, occurrenceScope,
                    itemContext?.RepeaterId, options.DesignCollectionLimit is not null || authoringSampleRoot is not null ? itemContext?.Key ?? itemKey : itemKey,
                    componentAddress.Source == Guid.Empty ? null : componentAddress.Source,
                    componentAddress.Occurrence == Guid.Empty ? null : componentAddress.Occurrence);
                options.VisualOccurrence?.Invoke(expanded.SourceNodeId, id);
                if (itemContext is not null) { if (IsDesign()) designItems[id] = itemContext; options.RuntimeItem?.Invoke(id, itemContext); }
                if (groupContext is not null) { if (IsDesign()) designGroups[id] = groupContext; options.RuntimeGroup?.Invoke(id, groupContext); }
                if (options.RuntimeOccurrence is not null)
                {
                    if (expanded.BindingNodeId is Guid alias)
                    {
                        var aliasPath = expanded.InstancePath.TakeWhile(instance => instance != alias);
                        options.RuntimeOccurrence(ComponentScope(aliasPath), alias, id);
                    }
                    options.RuntimeOccurrence(occurrenceScope, expanded.SourceNodeId, id);
                }
                if (source.Repeater is { } nested)
                {
                    var config = datasetId is { } selected ? nested with { DatasetId = selected } : nested;
                    if (options.CollectionView is not null) config = config with { View = options.CollectionView(id, config.View) };
                    NodeRepeaterResult evaluation;
                    if (config.UseParentItem)
                        evaluation = itemContext is null ? new(null, null, new("PARENT_ITEM_REQUIRED", "A parent record occurrence is required.")) :
                            NodeRepeaterEvaluator.Evaluate(document, source, config, profile, itemContext.Item, itemContext,
                                DataBindingEvaluator.MaxRepeaterWork - collectionWork, options.CollectionVariable, displayLimit: options.DesignCollectionLimit);
                    else
                    {
                        if (!evaluated.TryGetValue(id, out var cached))
                            evaluated[id] = cached = NodeRepeaterEvaluator.Evaluate(document, source, config, profile,
                                options.CollectionVariable, DataBindingEvaluator.MaxRepeaterWork - collectionWork, itemContext, displayLimit: options.DesignCollectionLimit);
                        evaluation = cached;
                    }
                    ChargeCollection(evaluation);
                    var collection = RepeaterCollectionInfo.From(source.Id, config, evaluation, key => options.GroupExpanded?.Invoke(id, key) != false);
                    if (IsDesign()) designInfos[id] = collection;
                options.RuntimeCollection?.Invoke(id, collection);
                    IReadOnlyList<Guid> nestedChildren;
                    if (evaluation.Diagnostic is { } error)
                    {
                        diagnostics.Add(new(error.Code, id, "repeater", error.Message));
                        nestedChildren = [];
                    }
                    else if (evaluation.EmptyViewNodeId is not null)
                        nestedChildren = [CopyOccurrence(id, expanded.SourceNodeId, 0, evaluation.EmptyViewNodes, [], level + 1)];
                    else nestedChildren = ProjectCollectionItems(id, expanded.SourceNodeId, evaluation, collection, level + 1);
                    Add(Effective(node with { ChildIds = nestedChildren }, id, expanded.SourceNodeId));
                    return id;
                }
                int FindChild(Guid sourceId) => expanded.ChildIds.First(child =>
                    byId[child].SourceNodeId == sourceId || byId[child].BindingNodeId == sourceId);
                Guid TabMap(Guid sourceId) => ids[FindChild(sourceId)];
                if (node.TabControl is { } tabs)
                {
                    if (options.RuntimeOccurrence is not null)
                    {
                        var allChildren = expanded.ChildIds.Select(child => Copy(child, level + 1)).ToArray();
                        Add(node with { ChildIds = allChildren, TabControl = TabControlDocument.Remap(tabs, TabMap) });
                        return id;
                    }
                    return ProjectTabs(node, tabs, id, noReplacements, TabMap, level, true, occurrenceScope,
                        content => Copy(FindChild(content), level + 1));
                }
                var children = expanded.ChildIds.Select(child => Copy(child, level + 1)).ToArray();
                node = node with { ChildIds = children };
                if (options.RuntimeOccurrence is not null)
                {
                    Add(node);
                    return id;
                }
                node = Effective(node, id, expanded.SourceNodeId);
                if (ControlTemplateContracts.IsDisclosure(node.Kind) && !node.TemplateVisual)
                    return ProjectDisclosure(node with { DataBindings = node.DataBindings.Clear() }, id, noReplacements, level);
                if (ControlTemplateContracts.IsToggle(node.Kind))
                    return ProjectToggle(node with { DataBindings = node.DataBindings.Clear() }, node.Id, noReplacements, level, scope);
                if (ControlTemplateContracts.IsRange(node.Kind))
                    return ProjectRange(node with { DataBindings = node.DataBindings.Clear() }, node.Id, noReplacements, level);
                if (node.Kind == "NumericInput")
                    return ProjectNumeric(node with { DataBindings = node.DataBindings.Clear() }, node.ControlTemplate, node.Id, noReplacements, level);
                if (node.Kind is "Button" or "TextInput")
                {
                    foreach (var child in children) alreadyProjectedContent.Add(child);
                    try
                    {
                        return node.Kind == "TextInput" ? ProjectTextInput(node with { DataBindings = node.DataBindings.Clear() }, node.Id, noReplacements, static child => child, level) :
                            ProjectButton(node with { DataBindings = node.DataBindings.Clear() }, node.Id, noReplacements,
                            static child => child, level, true, scope);
                    }
                    finally
                    {
                        foreach (var child in children) alreadyProjectedContent.Remove(child);
                    }
                }
                Add(node);
                return node.Id;
            }
            return Copy(nodes[0].Id, depth);
        }

    }


    private static readonly HashSet<string> PlacementProperties = new(StringComparer.Ordinal)
    {
        "x", "y", "width", "height", "widthMode", "heightMode", "minWidth", "maxWidth", "minHeight", "maxHeight",
        "widthWeight", "heightWeight", "positionMode", "horizontalConstraint", "verticalConstraint", "rightOffset", "bottomOffset",
        "gridRow", "gridColumn", "gridRowSpan", "gridColumnSpan", "rotation", "rotationOrigin", "transformScale", "visible", "opacity", "editorLocked"
    };

    private sealed class ProjectionLimit : Exception { }
}
