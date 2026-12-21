using FigVam.Domain.Tokens;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;

namespace FigVam.Domain.Preview;

public enum PreviewEvent { Click, Change, Hover, Leave, Submit, Focus, ContextMenu }
public sealed record PreviewVariant(Guid Id, Guid ScreenId);
public sealed record PreviewScreen(Guid Id, IReadOnlyList<Guid> NodeIds);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record PreviewScenario(
    [property: System.Text.Json.Serialization.JsonRequired] Guid Id,
    [property: System.Text.Json.Serialization.JsonRequired] Guid ScreenId,
    [property: System.Text.Json.Serialization.JsonRequired] Guid NodeId,
    [property: System.Text.Json.Serialization.JsonRequired] PreviewEvent Event,
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<PreviewAction> Actions)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? InteractionPointId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? RuntimeConsumerNodeId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? AuthoredScenarioId { get; init; }
}
[System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(Navigate), "navigate")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ShowVariant), "showVariant")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(SetDemoValue), "setDemoValue")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ResetControlValue), "resetControlValue")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(SelectDataset), "selectDataset")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(OpenOverlay), "openOverlay")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(CloseOverlay), "closeOverlay")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ResetPreview), "resetPreview")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(SetVariable), "setVariable")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ResetVariable), "resetVariable")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ConditionalAction), "if")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(CollectionAction), "collectionAction")]
public abstract record PreviewAction;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record Navigate([property: System.Text.Json.Serialization.JsonRequired] Guid ScreenId) : PreviewAction;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ShowVariant([property: System.Text.Json.Serialization.JsonRequired] Guid? VariantId) : PreviewAction;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record SetDemoValue([property: System.Text.Json.Serialization.JsonRequired] Guid NodeId, [property: System.Text.Json.Serialization.JsonRequired] string? Value) : PreviewAction
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BehaviorExpression? Expression { get; init; }
}
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record SelectDataset([property: System.Text.Json.Serialization.JsonRequired] Guid? DatasetId) : PreviewAction;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record OpenOverlay([property: System.Text.Json.Serialization.JsonRequired] Guid ScreenId) : PreviewAction
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public OverlayConfiguration? Configuration { get; init; }
}
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record CloseOverlay : PreviewAction;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ResetPreview : PreviewAction;
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ResetControlValue([property: System.Text.Json.Serialization.JsonRequired] Guid NodeId) : PreviewAction;
public sealed record PreviewViewport(double Width, double Height);
public sealed record PreviewSelection(Guid ScreenId, Guid? VariantId, Guid? DatasetId, TokenTheme Theme, PreviewViewport Viewport);
public enum PreviewValueKind { String, Number, Boolean, Checkbox, OptionId, Date, Time, Color }
public abstract record PreviewDemoValue;
public sealed record PreviewStringValue(string Value) : PreviewDemoValue;
public sealed record PreviewNumberValue(double Value) : PreviewDemoValue;
public sealed record PreviewBooleanValue(bool Value) : PreviewDemoValue;
public sealed record PreviewCheckboxValue(bool? Value) : PreviewDemoValue;
public sealed record PreviewOptionValue(string Id) : PreviewDemoValue;
public sealed record PreviewDateValue(string Value) : PreviewDemoValue;
public sealed record PreviewTimeValue(string Value) : PreviewDemoValue;
public sealed record PreviewColorValue(string Value) : PreviewDemoValue;

public sealed record PreviewValueConstraint(
    bool AllowNull = true,
    IReadOnlySet<string>? AllowedValues = null,
    double? Minimum = null,
    double? Maximum = null,
    double? Step = null);

public static class PreviewDemoValues
{
    public static bool SupportsReset(string kind) => kind is "TextInput" or "NumericInput" or "Checkbox" or "Switch" or
        "Slider" or "Select" or "ComboBox" or "DatePicker" or "TimePicker" or "ColorPicker";

    public static PreviewValueKind? KindForNode(string kind) => kind switch
    {
        "TextInput" or "ComboBox" => PreviewValueKind.String,
        "Checkbox" => PreviewValueKind.Checkbox,
        "RadioButton" or "Switch" => PreviewValueKind.Boolean,
        "Select" or "TabControl" => PreviewValueKind.OptionId,
        "Slider" or "NumericInput" or "ProgressBar" => PreviewValueKind.Number,
        "DatePicker" => PreviewValueKind.Date,
        "TimePicker" => PreviewValueKind.Time,
        "ColorPicker" => PreviewValueKind.Color,
        _ => null
    };

    public static PreviewDemoValue? Parse(PreviewValueKind kind, string? value, PreviewValueConstraint? constraint = null)
    {
        if (value is null)
        {
            if (constraint?.AllowNull == false) throw new InvalidOperationException("This control requires a demonstration value.");
            return null;
        }
        if (value.Length == 0 && constraint?.AllowNull == true)
        {
            if (kind == PreviewValueKind.OptionId) return new PreviewOptionValue("");
            if (kind == PreviewValueKind.Date) return new PreviewDateValue("");
            if (kind == PreviewValueKind.Time) return new PreviewTimeValue("");
        }
        PreviewDemoValue parsed = kind switch
        {
            PreviewValueKind.String => new PreviewStringValue(value),
            PreviewValueKind.OptionId => value.Length is > 0 and <= 256 ? new PreviewOptionValue(value) :
                throw new InvalidOperationException("Option IDs must contain 1-256 characters."),
            PreviewValueKind.Number => double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
                ? new PreviewNumberValue(number) : throw new InvalidOperationException("Demo value must be a finite number."),
            PreviewValueKind.Boolean => bool.TryParse(value, out var flag)
                ? new PreviewBooleanValue(flag) : throw new InvalidOperationException("Demo value must be true or false."),
            PreviewValueKind.Checkbox => value.Equals("indeterminate", StringComparison.OrdinalIgnoreCase)
                ? new PreviewCheckboxValue(null)
                : bool.TryParse(value, out var checkbox) ? new PreviewCheckboxValue(checkbox)
                : throw new InvalidOperationException("Checkbox demo value must be true, false or indeterminate."),
            PreviewValueKind.Date => DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _) ? new PreviewDateValue(value) :
                throw new InvalidOperationException("Demo value must be a calendar date in yyyy-MM-dd format."),
            PreviewValueKind.Time => TimeOnly.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _) ? new PreviewTimeValue(value) :
                throw new InvalidOperationException("Demo value must be a local time value."),
            PreviewValueKind.Color => System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9a-fA-F]{8}$")
                ? new PreviewColorValue(value.ToUpperInvariant()) :
                throw new InvalidOperationException("Demo color must use #RRGGBBAA."),
            _ => throw new InvalidOperationException("Unsupported demo value kind.")
        };
        var serialized = Serialize(parsed)!;
        if (constraint?.AllowedValues is { } allowed && !allowed.Contains(serialized))
            throw new InvalidOperationException("Demo value is not allowed by this control.");
        if (parsed is PreviewNumberValue numeric)
        {
            if (constraint?.Minimum is double minimum && numeric.Value < minimum ||
                constraint?.Maximum is double maximum && numeric.Value > maximum)
                throw new InvalidOperationException("Demo value is outside the configured range.");
            if (constraint?.Step is double step && step > 0)
            {
                var origin = constraint.Minimum ?? 0;
                var q = (numeric.Value - origin) / step;
                if (Math.Abs(q - Math.Round(q)) > 1e-9 * Math.Max(1, Math.Abs(q)))
                    throw new InvalidOperationException("Demo value does not align with the configured step.");
            }
        }
        return parsed;
    }

    public static string? Serialize(PreviewDemoValue? value) => value switch
    {
        null => null,
        PreviewStringValue item => item.Value,
        PreviewNumberValue item => item.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        PreviewBooleanValue item => item.Value ? "true" : "false",
        PreviewCheckboxValue { Value: null } => "indeterminate",
        PreviewCheckboxValue item => item.Value == true ? "true" : "false",
        PreviewOptionValue item => item.Id,
        PreviewDateValue item => item.Value,
        PreviewTimeValue item => item.Value,
        PreviewColorValue item => item.Value,
        _ => throw new InvalidOperationException("Unsupported demo value.")
    };
}

public sealed record TabContentAncestor(Guid ControlId, Guid TabId);
public sealed record PreviewScenarioEvent(Guid NodeId, PreviewEvent Event, string? Diagnostic);

public sealed record PreviewDefinition(IReadOnlyList<PreviewScreen> Screens, IReadOnlyList<PreviewVariant> Variants,
    IReadOnlyList<Guid> DatasetIds, IReadOnlyList<PreviewScenario> Scenarios, PreviewSelection InitialSelection)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<(Guid NodeId, PreviewEvent Event)> BlockedScenarioEvents { get; init; } = new HashSet<(Guid, PreviewEvent)>();
    public DateOnly PreviewToday { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow);
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PrototypeVariable> Variables { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, string> DatasetFixtures { get; init; } = new Dictionary<Guid, string>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, RepeaterItemContext> ItemContexts { get; init; } = new Dictionary<Guid, RepeaterItemContext>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<PreviewControlAddress, RepeaterCollectionInfo> CollectionContexts { get; init; } = new Dictionary<PreviewControlAddress, RepeaterCollectionInfo>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, CollectionView?> AuthoredCollectionViews { get; init; } = new Dictionary<Guid, CollectionView?>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, NodeRepeater> RepeaterDefinitions { get; init; } = new Dictionary<Guid, NodeRepeater>();
    // Re-evaluate only a changed collection within an atomic scenario. The regular
    // projection is rebuilt once the complete interaction has been accepted.
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<PreviewControlAddress, Guid, Guid?, CollectionView?, IReadOnlyDictionary<Guid, PrototypeValue>, Func<string, bool>, RuntimeDatasetState, RepeaterCollectionInfo>? CollectionResolver { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<PreviewControlAddress, RepeaterGroupContext> GroupContexts { get; init; } = new Dictionary<PreviewControlAddress, RepeaterGroupContext>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<Guid> GroupSourceNodeIds { get; init; } = new HashSet<Guid>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<Guid> GroupHeaderRepeaters { get; init; } = new HashSet<Guid>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, RepeaterItemContext>> SurfaceItemContexts { get; init; } = new Dictionary<Guid, IReadOnlyDictionary<Guid, RepeaterItemContext>>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> SurfaceMembers { get; init; } = new Dictionary<Guid, IReadOnlySet<Guid>>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> DefaultMembers { get; init; } = new Dictionary<Guid, IReadOnlySet<Guid>>();
    [System.Text.Json.Serialization.JsonIgnore]
    public CollectionProjectionStamp? CollectionStamp { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<Guid> ItemSourceNodeIds { get; init; } = new HashSet<Guid>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, PreviewDemoValue?> ControlDefaults { get; init; } = new Dictionary<Guid, PreviewDemoValue?>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, PreviewDemoValue?>> VariantControlDefaults { get; init; } =
        new Dictionary<Guid, IReadOnlyDictionary<Guid, PreviewDemoValue?>>();
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<Guid, Guid?, Guid?, PreviewDemoValue?>? ControlDefaultResolver { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, BehaviorExpression> BoundValues { get; init; } = new Dictionary<Guid, BehaviorExpression>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<Guid> EditableBoundValueIds { get; init; } = new HashSet<Guid>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, BehaviorExpression> DefaultCheckedBindings { get; init; } = new Dictionary<Guid, BehaviorExpression>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, BehaviorExpression> CheckedBindings { get; init; } = new Dictionary<Guid, BehaviorExpression>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, BehaviorExpression> IndeterminateBindings { get; init; } = new Dictionary<Guid, BehaviorExpression>();
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasBehaviorBindings { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, Guid>> ControlReferenceScopes { get; init; } =
        new Dictionary<Guid, IReadOnlyDictionary<Guid, Guid>>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlyList<TabContentAncestor>> TabAncestors { get; init; } = new Dictionary<Guid, IReadOnlyList<TabContentAncestor>>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, Guid>> TabAliases { get; init; } = new Dictionary<Guid, IReadOnlyDictionary<Guid, Guid>>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, Guid> SourceNodeIds { get; init; } = new Dictionary<Guid, Guid>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<Guid> SensitiveTextInputs { get; init; } = new HashSet<Guid>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<Guid> TextInputIds { get; init; } = new HashSet<Guid>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, Guid?> TabDefaults { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, Guid?>(new Dictionary<Guid, Guid?>());
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, PreviewValueKind> ValueKinds { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueKind>(new Dictionary<Guid, PreviewValueKind>());
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, PreviewValueConstraint> ValueConstraints { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueConstraint>(new Dictionary<Guid, PreviewValueConstraint>());
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>> VariantValueConstraints { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>>(
            new Dictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>>());
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, string> RadioGroups { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>());
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, string>> VariantRadioGroups { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, string>>(
            new Dictionary<Guid, IReadOnlyDictionary<Guid, string>>());
}
public sealed record PreviewDiagnostic(string Code, Guid ObjectId, Guid? ReferenceId, string Message);

public static class PreviewValidator
{
    public static IReadOnlyList<PreviewDiagnostic> Validate(PreviewDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var errors = new List<PreviewDiagnostic>();
        var kinds = new Dictionary<Guid, string>();
        void Register(Guid id, string kind)
        {
            if (id == Guid.Empty) errors.Add(new("empty-id", id, null, $"{kind} ID must be nonempty."));
            if (!kinds.TryAdd(id, kind)) errors.Add(new("duplicate-id", id, null, "ID must identify one object."));
        }
        foreach (var screen in definition.Screens) { Register(screen.Id, "screen"); foreach (var node in screen.NodeIds) Register(node, "node"); }
        foreach (var variant in definition.Variants) Register(variant.Id, "variant");
        foreach (var id in definition.DatasetIds) Register(id, "dataset");
        foreach (var scenario in definition.Scenarios) Register(scenario.Id, "scenario");
        try { PrototypeVariable.ValidateDefinitions(definition.Variables); }
        catch (BehaviorEvaluationException error) { errors.Add(new(error.Code, Guid.Empty, null, error.Message)); return errors; }
        foreach (var variable in definition.Variables) Register(variable.Id, "variable");
        var variables = definition.Variables.ToDictionary(v => v.Id);
        void Reference(Guid owner, Guid id, string expected)
        {
            if (!kinds.TryGetValue(id, out var actual)) errors.Add(new("missing-reference", owner, id, $"Referenced {expected} does not exist."));
            else if (actual != expected) errors.Add(new("wrong-reference-type", owner, id, $"Expected {expected}, found {actual}."));
        }
        var selection = definition.InitialSelection;
        Reference(Guid.Empty, selection.ScreenId, "screen");
        if (selection.VariantId is Guid v) Reference(Guid.Empty, v, "variant");
        if (selection.DatasetId is Guid d) Reference(Guid.Empty, d, "dataset");
        if (!Enum.IsDefined(selection.Theme)) errors.Add(new("invalid-theme", Guid.Empty, null, "Theme is not supported."));
        foreach (var variant in definition.Variants) Reference(variant.Id, variant.ScreenId, "screen");
        if (selection.VariantId is Guid variantId && definition.Variants.FirstOrDefault(v => v.Id == variantId) is { } selectedVariant && selectedVariant.ScreenId != selection.ScreenId)
            errors.Add(new("variant-screen-mismatch", selection.ScreenId, variantId, "Variant must belong to the selected screen."));
        if (selection.Viewport is null || !double.IsFinite(selection.Viewport.Width) || !double.IsFinite(selection.Viewport.Height) || selection.Viewport.Width <= 0 || selection.Viewport.Height <= 0)
            errors.Add(new("invalid-viewport", Guid.Empty, null, "Viewport dimensions must be finite and positive."));
        foreach (var scenario in definition.Scenarios)
        {
            Reference(scenario.Id, scenario.ScreenId, "screen"); Reference(scenario.Id, scenario.NodeId, "node");
            if (definition.Screens.FirstOrDefault(s => s.Id == scenario.ScreenId) is { } screen && !screen.NodeIds.Contains(scenario.NodeId))
                errors.Add(new("node-screen-mismatch", scenario.Id, scenario.NodeId, "Event node must belong to its screen."));
            if (!Enum.IsDefined(scenario.Event)) errors.Add(new("invalid-event", scenario.Id, null, "Event is not supported."));
            if (scenario.Actions is null || scenario.Actions.Count is < 1 or > 32)
            {
                errors.Add(new("invalid-actions", scenario.Id, null, "Scenario requires 1-32 actions."));
                continue;
            }
            IEnumerable<PreviewAction> actions;
            try { actions = PrototypeBehavior.AllActions(scenario.Actions); }
            catch (BehaviorEvaluationException error) { errors.Add(new(error.Code, scenario.Id, null, error.Message)); continue; }
            var hasItem = definition.ItemContexts.ContainsKey(scenario.NodeId) || definition.ItemSourceNodeIds.Contains(scenario.NodeId);
            PrototypeValueType VariableType(Guid id) => variables.TryGetValue(id, out var variable) ? variable.TypeForContext(hasItem)
                : throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_NOT_FOUND", "Variable does not exist.");
            PrototypeValueType ControlType(Guid id) => !definition.SensitiveTextInputs.Contains(id) && definition.ValueKinds.TryGetValue(id, out var kind)
                ? PrototypeBehavior.ControlType(kind) : throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "Control value is unavailable or protected.");
            PrototypeValueType DatasetType(Guid id, FigVam.Domain.Documents.DataBinding binding) => definition.DatasetIds.Contains(id)
                ? PrototypeBehavior.DatasetType(binding) : throw new BehaviorEvaluationException("BEHAVIOR_DATASET_NOT_FOUND", "Dataset does not exist.");
            PrototypeValueType? eventType = PrototypeBehavior.EventHasValue(scenario.Event) && !definition.SensitiveTextInputs.Contains(scenario.NodeId) &&
                definition.ValueKinds.TryGetValue(scenario.NodeId, out var eventKind) ? PrototypeBehavior.ControlType(eventKind) : null;
            bool KnownCollection(Guid id) => definition.AuthoredCollectionViews.ContainsKey(id) ||
                definition.CollectionContexts.Any(p => p.Key.NodeId == id && p.Value.Keyed);
            var context = new BehaviorTypeContext(VariableType, ControlType, DatasetType, eventType,
                hasItem, KnownCollection, definition.GroupSourceNodeIds.Contains(scenario.NodeId) || definition.GroupContexts.Keys.Any(a => a.NodeId == scenario.NodeId),
                id => definition.AuthoredCollectionViews.GetValueOrDefault(id)?.Selection == CollectionSelectionMode.Single ||
                    definition.CollectionContexts.Any(p => p.Key.NodeId == id && p.Value.SelectionMode == CollectionSelectionMode.Single));
            void CheckExpression(BehaviorExpression expression, PrototypeValueType type)
            {
                try { PrototypeBehavior.RequireType(BehaviorExpressions.Infer(expression, context), type); }
                catch (BehaviorEvaluationException error) { errors.Add(new(error.Code, scenario.Id, null, error.Message)); }
            }
            foreach (var action in actions)
                switch (action)
                {
                    case Navigate a: Reference(scenario.Id, a.ScreenId, "screen"); break;
                    case ShowVariant { VariantId: Guid id }: Reference(scenario.Id, id, "variant"); break;
                    case ResetControlValue resetControl:
                        Reference(scenario.Id, resetControl.NodeId, "node");
                        break;
                    case SetDemoValue a:
                        Reference(scenario.Id, a.NodeId, "node");
                        if (a.Expression is { } expression)
                        {
                            try
                            {
                                if (a.Value is not null) throw new BehaviorEvaluationException("INVALID_BEHAVIOR_ACTION", "A computed demo value cannot also specify a literal.");
                                CheckExpression(expression, ControlType(a.NodeId));
                            }
                            catch (BehaviorEvaluationException error) { errors.Add(new(error.Code, scenario.Id, null, error.Message)); }
                        }
                        break;
                    case SelectDataset { DatasetId: Guid id }: Reference(scenario.Id, id, "dataset"); break;
                    case OpenOverlay a:
                        Reference(scenario.Id, a.ScreenId, "screen");
                        if (a.Configuration is { } config)
                        {
                            if (config.ValidationError() is { } error)
                                errors.Add(new("invalid-overlay", scenario.Id, null, error));
                            if (config.UseEventPoint && scenario.Event != PreviewEvent.ContextMenu)
                                errors.Add(new("invalid-overlay-event-point", scenario.Id, null, "Event point requires ContextMenu."));
                            if (config.AnchorNodeId is Guid anchor &&
                                definition.Screens.FirstOrDefault(s => s.Id == scenario.ScreenId)?.NodeIds.Contains(anchor) != true)
                                errors.Add(new("invalid-overlay-anchor", scenario.Id, anchor, "Overlay anchor must belong to the scenario screen."));
                        }
                        break;
                    case SetVariable set:
                        Reference(scenario.Id, set.VariableId, "variable");
                        if (variables.TryGetValue(set.VariableId, out var variable))
                        {
                            try { CheckExpression(set.Expression, variable.TypeForContext(hasItem)); }
                            catch (BehaviorEvaluationException error) { errors.Add(new(error.Code, scenario.Id, null, error.Message)); }
                        }
                        break;
                    case ResetVariable reset:
                        Reference(scenario.Id, reset.VariableId, "variable");
                        if (variables.TryGetValue(reset.VariableId, out var resetVariable))
                            try { _ = resetVariable.TypeForContext(hasItem); }
                            catch (BehaviorEvaluationException error) { errors.Add(new(error.Code, scenario.Id, null, error.Message)); }
                        break;
                    case CollectionAction collection:
                        if (!KnownCollection(collection.RepeaterId))
                            errors.Add(new("INVALID_COLLECTION_ACTION", scenario.Id, null, "Collection target does not exist or is not keyed."));
                        try { collection.Validate(context, definition.Variables); }
                        catch (BehaviorEvaluationException error) { errors.Add(new(error.Code, scenario.Id, null, error.Message)); }
                        break;
                    case ConditionalAction conditional: CheckExpression(conditional.Condition, PrototypeValueType.Boolean); break;
                    case ShowVariant or SelectDataset or CloseOverlay or ResetPreview: break;
                    default: errors.Add(new("invalid-action", scenario.Id, null, "Action is not supported.")); break;
                }
        }
        return errors;
    }
}

public sealed record PreviewDisclosureState(bool Expanded = false, string? Query = null, string? ActiveKey = null,
    string? DraftValue = null, int Month = 0, int Year = 0, bool IsDirty = false, string? ColorHexText = null);

public sealed record PreviewDynamicPart(Guid Id, string Key, string Value, string Label,
    bool Enabled = true, bool Selected = false, bool Active = false, string? State = null);

public sealed record PreviewControlPopupContent(Guid OwnerNodeId, string Kind, string PopupRole, string DynamicRole,
    Guid ContentRootNodeId, IReadOnlyList<PreviewDynamicPart> DynamicParts)
{
    public string? SecondaryDynamicRole { get; init; }
    public IReadOnlyList<PreviewDynamicPart> SecondaryDynamicParts { get; init; } = [];
}

// The empty surface ID denotes the base screen; each Overlay instance owns its own state.
public readonly record struct PreviewControlAddress(Guid SurfaceId, Guid NodeId);

public sealed record PreviewBehaviorActionTrace(string Type, Guid? VariableId = null, string? Branch = null)
{
    public Guid? InteractionPointId { get; init; }
    public Guid? RepeaterId { get; init; }
    public Guid? SurfaceId { get; init; }
    public string? Operation { get; init; }
    public string? Target { get; init; }
    public IReadOnlyList<string>? ItemKeys { get; init; }
    public IReadOnlyList<string>? ChangedPaths { get; init; }
    public Guid? SourceNodeId { get; init; }
    public Guid? ConsumerNodeId { get; init; }
    public Guid? ScenarioId { get; init; }
    public string? ItemKey { get; init; }
    public int? AffectedCount { get; init; }
    public int? SourceCountBefore { get; init; }
    public int? SourceCountAfter { get; init; }
}

public sealed record CollectionProjectionStamp(Guid? DatasetId, TokenTheme Theme,
    IReadOnlyDictionary<PreviewControlAddress, CollectionView> Views, IReadOnlyDictionary<Guid, PrototypeValue> Variables, IReadOnlyList<Guid> Surfaces)
{
    public IReadOnlyDictionary<PreviewControlAddress, IReadOnlySet<string>> CollapsedGroups { get; init; } = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>();
    public RuntimeDatasetState? Datasets { get; init; }
}

public sealed record PreviewCollectionAddress(Guid RepeaterId, string ItemKey, Guid NodeId);
public sealed record PreviewCollectionOccurrence(Guid RepeaterId, string ItemKey, Guid NodeId, Guid OccurrenceId, int Index, int Count, string? GroupKey);

public sealed record PreviewRuntimeChange(string Kind, Guid? SurfaceId = null, Guid? OccurrenceId = null,
    Guid? VariableId = null, string? ItemKey = null, object? Value = null);

public sealed class PreviewSession
{
    private readonly record struct ItemVariableAddress(Guid SurfaceId, Guid RepeaterId, string ItemKey, Guid VariableId);
    private sealed record ItemPathPart(Guid RepeaterId, string Key, RuntimeItemAddress? Address);
    private sealed record ItemVariableEntry(PrototypeValue Value, IReadOnlyList<ItemPathPart> Path);
    private sealed record InspectionVariant(Guid AnchorId, Guid DefinitionId, string? Role, Guid? TabId, Guid? VariantId);
    private sealed record Snapshot(PreviewSelection Selection, IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> Values, IReadOnlyList<PreviewOverlayInstance> OverlayInstances)
    {
        public IReadOnlyList<PreviewBehaviorActionTrace> ActionTrace { get; init; } = [];
        public RuntimeDatasetState Datasets { get; init; } = new(new Dictionary<Guid, string>());
        public IReadOnlyDictionary<Guid, RepeaterItemContext> CapturedItems { get; init; } = new Dictionary<Guid, RepeaterItemContext>();
        public ControlPartStateOverride? InspectionControl { get; init; }
        public InspectionVariant? ManualVariant { get; init; }
        public IReadOnlyDictionary<Guid, PrototypeValue> Variables { get; init; } =
            new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PrototypeValue>(new Dictionary<Guid, PrototypeValue>());
        public IReadOnlyDictionary<PreviewControlAddress, IReadOnlyList<ItemPathPart>> ItemStatePaths { get; init; } = new Dictionary<PreviewControlAddress, IReadOnlyList<ItemPathPart>>();
        public IReadOnlyDictionary<ItemVariableAddress, ItemVariableEntry> ItemVariables { get; init; } = new Dictionary<ItemVariableAddress, ItemVariableEntry>();
        public IReadOnlyDictionary<PreviewControlAddress, CollectionView> CollectionViews { get; init; } = new Dictionary<PreviewControlAddress, CollectionView>();
        public IReadOnlyDictionary<PreviewControlAddress, IReadOnlySet<string>> CollectionSelections { get; init; } = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>();
        public IReadOnlyDictionary<PreviewControlAddress, IReadOnlySet<string>> CollapsedGroups { get; init; } = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>();
        public IReadOnlyDictionary<PreviewControlAddress, FigVam.Domain.Layout.PreviewScrollOffset> ScrollOffsets { get; init; } =
            new Dictionary<PreviewControlAddress, FigVam.Domain.Layout.PreviewScrollOffset>();
        public IReadOnlyDictionary<string, double> SplitRatios { get; init; } =
            new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(new Dictionary<string, double>());
        public IReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState> DisclosureStates { get; init; } =
            new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(new Dictionary<PreviewControlAddress, PreviewDisclosureState>());
    }
    private readonly PreviewDefinition definition;
    private readonly Snapshot initial;
    private readonly Snapshot current;
    private readonly IReadOnlyList<Snapshot> history;
    private readonly Guid? runtimeSurfaceId;
    private PreviewSession(PreviewDefinition definition, Snapshot initial, Snapshot current, IReadOnlyList<Snapshot> history, Guid? runtimeSurfaceId = null)
        => (this.definition, this.initial, this.current, this.history, this.runtimeSurfaceId) = (definition, initial, current, history, runtimeSurfaceId);

    // A scoped view shares immutable snapshots. It is an execution/projection context,
    // not a different session and not a persisted selection.
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? RuntimeSurfaceId => runtimeSurfaceId;

    public PreviewSession ForSurface(Guid surfaceId)
    {
        if (!IsKnownSurface(surfaceId)) throw new InvalidOperationException("Unknown runtime surface.");
        var owner = StateSurface(current, surfaceId);
        return runtimeSurfaceId == owner ? this : new(definition, initial, current, history, owner);
    }

    public PreviewSession WithoutSurfaceScope() => runtimeSurfaceId is null
        ? this : new(definition, initial, current, history);

    private static Guid StateSurface(Snapshot state, Guid surfaceId) =>
        state.OverlayInstances.FirstOrDefault(o => o.Id == surfaceId) is { ControlPopup: not null } popup
            ? popup.ParentId ?? Guid.Empty : surfaceId;

    private IEnumerable<Guid> SurfacesFor(Snapshot state, Guid nodeId, bool interactiveOnly)
    {
        foreach (var overlay in state.OverlayInstances.Reverse())
            if (overlay.ControlPopup is null && (!interactiveOnly || IsInteractiveSurface(state, overlay.Id)) &&
                IsNodeOnSurface(state, overlay.Id, nodeId)) yield return overlay.Id;
        if ((!interactiveOnly || IsInteractiveSurface(state, Guid.Empty)) && IsNodeOnSurface(state, Guid.Empty, nodeId))
            yield return Guid.Empty;
    }

    private PreviewControlAddress Address(Snapshot state, Guid nodeId, Guid? explicitSurface = null)
    {
        if (explicitSurface is Guid requested)
        {
            if (!IsInteractiveSurface(state, requested) || !IsNodeOnSurface(state, requested, nodeId))
                throw new InvalidOperationException("The runtime surface does not contain the interactive control.");
            return new(StateSurface(state, requested), nodeId);
        }
        if (runtimeSurfaceId is Guid scoped && IsInteractiveSurface(state, scoped) && IsNodeOnSurface(state, scoped, nodeId))
            return new(scoped, nodeId);
        var candidates = SurfacesFor(state, nodeId, true).Take(2).ToArray();
        if (candidates.Length != 1)
            throw new InvalidOperationException(candidates.Length == 0 ? "Control is not on an interactive surface."
                : "Ambiguous runtime control address; specify the target surface ID.");
        return new(candidates[0], nodeId);
    }

    public Guid ResolveControlSurface(Guid nodeId) => Address(current, nodeId).SurfaceId;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCollectionViewOverrides => current.CollectionViews.Count > 0 || current.CollapsedGroups.Count > 0;
    [System.Text.Json.Serialization.JsonIgnore]
    public RuntimeDatasetState RuntimeDatasets => current.Datasets;
    public DocumentStructure EffectiveDocument(DocumentStructure document) => current.Datasets.Project(document);
    private CollectionProjectionStamp ProjectionStamp() => new(current.Selection.DatasetId, current.Selection.Theme,
        current.CollectionViews, current.Variables, current.OverlayInstances.Where(o => o.ControlPopup is null).Select(o => o.Id).ToArray()) { CollapsedGroups = current.CollapsedGroups, Datasets = current.Datasets };
    public bool NeedsCollectionProjection(bool liveFilters)
    {
        var stamp = definition.CollectionStamp;
        return stamp is null || !ReferenceEquals(stamp.Datasets, current.Datasets) || stamp.DatasetId != current.Selection.DatasetId || stamp.Theme != current.Selection.Theme ||
            !ReferenceEquals(stamp.Views, current.CollectionViews) || !ReferenceEquals(stamp.CollapsedGroups, current.CollapsedGroups) || liveFilters && !ReferenceEquals(stamp.Variables, current.Variables) ||
            (HasCollectionViewOverrides || current.Datasets.HasChanges) && !stamp.Surfaces.SequenceEqual(ProjectionStamp().Surfaces);
    }
    private static IReadOnlyList<ItemPathPart> ItemPath(RepeaterItemContext item)
    {
        var path = new Stack<ItemPathPart>();
        for (var context = item; context is not null; context = context.Parent)
            path.Push(new(context.RepeaterId, context.Key, context.RuntimeAddress));
        return path.ToArray();
    }
    private static bool RetainsRecord(PreviewDefinition replacement, Guid surfaceId, IReadOnlyList<ItemPathPart> path,
        Func<RuntimeCollectionAddress, IReadOnlySet<string>>? runtimeKeys = null, bool runtimeOnly = false)
    {
        var first = true;
        foreach (var (repeater, key, address) in path)
        {
            if (runtimeKeys is not null && address is not null)
            {
                if (!runtimeKeys(address.Collection).Contains(address.Key)) return false;
                if (runtimeOnly) { first = false; continue; }
            }
            if (runtimeOnly) { first = false; continue; }
            var info = replacement.CollectionContexts.GetValueOrDefault(new(surfaceId, repeater)) ??
                (!replacement.SurfaceMembers.ContainsKey(surfaceId) ? replacement.CollectionContexts.GetValueOrDefault(new(Guid.Empty, repeater)) : null);
            // A missing root means the authored collection is gone. A filtered or paged
            // parent can hide a nested collection without deleting any of its records.
            if (first && info is null) return false;
            first = false;
            if (info is not null && info.Diagnostic is null && !info.SourceKeys.Contains(key, StringComparer.Ordinal)) return false;
        }
        return true;
    }
    private static PreviewControlAddress? SplitAddress(string key)
    {
        var parts = key.Split(':');
        if (parts.Length is not (4 or 5) || !Guid.TryParse(parts[^1], out var node)) return null;
        return new(parts.Length == 5 && Guid.TryParse(parts[3], out var surface) ? surface : Guid.Empty, node);
    }

    private Snapshot TrackItemPaths(Snapshot snapshot)
    {
        var addresses = snapshot.Values.Keys.Concat(snapshot.DisclosureStates.Keys).Concat(snapshot.ScrollOffsets.Keys)
            .Concat(snapshot.CollectionViews.Keys).Concat(snapshot.CollectionSelections.Keys).Concat(snapshot.CollapsedGroups.Keys)
            .Concat(snapshot.SplitRatios.Keys.Select(SplitAddress).OfType<PreviewControlAddress>()).Distinct();
        var paths = new Dictionary<PreviewControlAddress, IReadOnlyList<ItemPathPart>>();
        foreach (var address in addresses)
            if (SurfaceItems(address.SurfaceId).TryGetValue(address.NodeId, out var item))
                paths[address] = ItemPath(item);
            else if (snapshot.ItemStatePaths.TryGetValue(address, out var retained))
                paths[address] = retained;
        return snapshot with { ItemStatePaths = paths };
    }

    private Snapshot PruneRecords(Snapshot snapshot, PreviewDefinition replacement, bool runtimeOnly = false)
    {
        snapshot = TrackItemPaths(snapshot);
        var keyCache = new Dictionary<RuntimeCollectionAddress, IReadOnlySet<string>>();
        IReadOnlySet<string> RuntimeKeys(RuntimeCollectionAddress address)
        {
            if (!keyCache.TryGetValue(address, out var keys)) keyCache[address] = keys = snapshot.Datasets.Keys(address);
            return keys;
        }
        Func<RuntimeCollectionAddress, IReadOnlySet<string>>? lookup = runtimeOnly || snapshot.Datasets.HasChanges ? RuntimeKeys : null;
        var removed = snapshot.ItemStatePaths.Where(p => !RetainsRecord(replacement, p.Key.SurfaceId, p.Value, lookup, runtimeOnly))
            .Select(p => p.Key).ToHashSet();
        IReadOnlyDictionary<PreviewControlAddress, T> Keep<T>(IReadOnlyDictionary<PreviewControlAddress, T> source) =>
            removed.Count == 0 ? source : source.Where(p => !removed.Contains(p.Key)).ToDictionary();
        var selections = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>();
        foreach (var (address, keys) in Keep(snapshot.CollectionSelections))
        {
            var info = replacement.CollectionContexts.GetValueOrDefault(address) ??
                (!replacement.SurfaceMembers.ContainsKey(address.SurfaceId) ? replacement.CollectionContexts.GetValueOrDefault(new(Guid.Empty, address.NodeId)) : null);
            if (info is null || info.Diagnostic is not null)
            {
                selections[address] = keys;
                continue;
            }
            if (info.SelectionMode == CollectionSelectionMode.None) continue;
            var retained = runtimeOnly && info.RuntimeAddress is { } collection
                ? RuntimeKeys(collection).Where(keys.Contains) : info.SourceKeys.Where(keys.Contains);
            if (info.SelectionMode == CollectionSelectionMode.Single) retained = retained.Take(1);
            var set = retained.ToHashSet(StringComparer.Ordinal);
            if (set.Count > 0) selections[address] = set;
        }
        var variableIds = replacement.Variables.Where(v => v.Scope == PrototypeVariableScope.Item).Select(v => v.Id).ToHashSet();
        return snapshot with
        {
            ItemStatePaths = Keep(snapshot.ItemStatePaths),
            Values = Keep(snapshot.Values),
            DisclosureStates = Keep(snapshot.DisclosureStates),
            ScrollOffsets = Keep(snapshot.ScrollOffsets),
            CollectionViews = Keep(snapshot.CollectionViews),
            CollapsedGroups = Keep(snapshot.CollapsedGroups),
            CollectionSelections = selections,
            SplitRatios = removed.Count == 0 ? snapshot.SplitRatios : snapshot.SplitRatios.Where(p =>
                SplitAddress(p.Key) is not { } address || !removed.Contains(address)).ToDictionary(),
            ItemVariables = snapshot.ItemVariables.Where(p => variableIds.Contains(p.Key.VariableId) &&
                RetainsRecord(replacement, p.Key.SurfaceId, p.Value.Path, lookup, runtimeOnly)).ToDictionary()
        };
    }

    public PreviewSession WithCollectionProjection(PreviewDefinition replacement)
    {
        var next = ClearSelectedItemDrafts(current, PruneRecords(current, replacement));
        return new(replacement with { CollectionStamp = ProjectionStamp() with { Views = next.CollectionViews, CollapsedGroups = next.CollapsedGroups },
            PreviewToday = definition.PreviewToday,
            SensitiveTextInputs = definition.SensitiveTextInputs.Concat(replacement.SensitiveTextInputs).ToHashSet() },
            initial, next, history, runtimeSurfaceId);
    }
    public bool HasCollectionViewOverride(Guid surfaceId, Guid repeaterId) => current.CollectionViews.ContainsKey(new(surfaceId, repeaterId));
    public CollectionView? ResolveCollectionView(Guid surfaceId, Guid repeaterId, CollectionView? authored) =>
        current.CollectionViews.GetValueOrDefault(new(surfaceId, repeaterId)) ?? authored;
    public PreviewSession WithCollectionView(Guid repeaterId, CollectionView? view)
        => Commit(SetCollectionView(current, Address(current, repeaterId), view));

    private Snapshot SetCollectionView(Snapshot state, PreviewControlAddress address, CollectionView? view)
    {
        if (CollectionViewEvaluator.Validate(view, definition.Variables) is { } error)
            throw new BehaviorEvaluationException(error.Code, error.Message);
        var views = new Dictionary<PreviewControlAddress, CollectionView>(state.CollectionViews);
        if (view is null) views.Remove(address);
        else views[address] = CollectionAction.FreezeView(view);
        if (views.Count > 64) throw new InvalidOperationException("Collection view state limit exceeded.");
        return ClearSelectedItemDrafts(state, state with { CollectionViews = views });
    }
    private IReadOnlyDictionary<Guid, RepeaterItemContext> SurfaceItems(Guid surfaceId) =>
        definition.SurfaceItemContexts.GetValueOrDefault(surfaceId) ?? definition.ItemContexts;
    public RepeaterCollectionInfo? CollectionInfo(Guid surfaceId, Guid repeaterId)
    {
        if (!IsKnownSurface(surfaceId) || !IsNodeOnSurface(current, surfaceId, repeaterId)) return null;
        return definition.CollectionContexts.GetValueOrDefault(new(surfaceId, repeaterId)) ??
            (!definition.SurfaceMembers.ContainsKey(surfaceId) ? definition.CollectionContexts.GetValueOrDefault(new(Guid.Empty, repeaterId)) : null);
    }

    public IReadOnlyList<Guid> CollectionIds(Guid surfaceId)
    {
        if (!IsKnownSurface(surfaceId)) throw new InvalidOperationException("Unknown runtime surface.");
        return definition.CollectionContexts.Keys.Where(a => a.SurfaceId == surfaceId ||
                a.SurfaceId == Guid.Empty && !definition.SurfaceMembers.ContainsKey(surfaceId))
            .Select(a => a.NodeId).Distinct().Where(id => IsNodeOnSurface(current, surfaceId, id)).Order().ToArray();
    }

    public IReadOnlySet<string> SelectedCollectionKeys(Guid surfaceId, Guid repeaterId) =>
        current.CollectionSelections.GetValueOrDefault(new(surfaceId, repeaterId)) ?? new HashSet<string>();
    public PreviewSession WithCollectionSelection(Guid repeaterId, CollectionSelectionMode mode, string? key, bool all = false)
    {
        var address = Address(current, repeaterId);
        var info = CollectionInfo(address.SurfaceId, repeaterId)
            ?? throw new InvalidOperationException("Collection is not available.");
        return Commit(ChangeCollectionSelection(current, address, info, mode,
            all ? CollectionActionOperation.SelectAll : key is null ? CollectionActionOperation.ClearSelection : CollectionActionOperation.ToggleItem,
            key, all ? CollectionSelectionScope.Filtered : CollectionSelectionScope.All));
    }

    private static IReadOnlyList<string> ScopeKeys(RepeaterCollectionInfo info, CollectionSelectionScope scope) => scope switch
    {
        CollectionSelectionScope.VisiblePage => info.PageKeys,
        CollectionSelectionScope.Filtered => info.FilteredKeys,
        CollectionSelectionScope.All => info.SourceKeys,
        _ => throw CollectionAction.Invalid()
    };

    private Snapshot ChangeCollectionSelection(Snapshot state, PreviewControlAddress address, RepeaterCollectionInfo info,
        CollectionSelectionMode mode, CollectionActionOperation operation, string? key, CollectionSelectionScope scope, IReadOnlyList<string>? groupKeys = null)
    {
        if (mode == CollectionSelectionMode.None || operation == CollectionActionOperation.SelectAll && mode != CollectionSelectionMode.Multiple)
            throw new BehaviorEvaluationException("INVALID_COLLECTION_SELECTION", "The collection selection mode does not support this operation.");
        if (key is not null && !info.VisibleKeys.Contains(key, StringComparer.Ordinal))
            throw new BehaviorEvaluationException("INVALID_COLLECTION_SELECTION", "Record key is not visible in the current collection page.");
        var selected = new HashSet<string>(state.CollectionSelections.GetValueOrDefault(address) ?? new HashSet<string>(), StringComparer.Ordinal);
        switch (operation)
        {
            case CollectionActionOperation.SelectAll: selected.UnionWith(groupKeys ?? ScopeKeys(info, scope)); break;
            case CollectionActionOperation.ClearSelection: selected.ExceptWith(groupKeys ?? ScopeKeys(info, scope)); break;
            case CollectionActionOperation.ToggleItem when key is not null && selected.Remove(key): break;
            case CollectionActionOperation.SelectItem or CollectionActionOperation.ToggleItem when key is not null:
                if (mode == CollectionSelectionMode.Single) selected.Clear();
                selected.Add(key);
                break;
            default: throw CollectionAction.Invalid();
        }
        var selections = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>(state.CollectionSelections);
        if (selected.Count == 0) selections.Remove(address); else selections[address] = selected;
        if (selections.Count > 64 || selections.Sum(p => p.Value.Count) > DataBindingEvaluator.MaxRepeaterItems)
            throw new InvalidOperationException("Collection selection state limit exceeded.");
        return ClearSelectedItemDrafts(state, state with { CollectionSelections = selections });
    }

    private (PreviewControlAddress Address, RepeaterCollectionInfo Info) CollectionTarget(Snapshot state, Guid repeaterId, Guid? owner, Guid? origin, bool requireInteractive = true)
    {
        var surface = owner ?? runtimeSurfaceId ?? Guid.Empty;
        var id = repeaterId;
        if (origin is Guid node)
        {
            for (var item = SurfaceItems(surface).GetValueOrDefault(node); item is not null; item = item.Parent)
                if (item.RepeaterId == repeaterId || SourceNodeId(item.RepeaterId) == repeaterId)
                { id = item.RepeaterId; break; }
            if (id == repeaterId && GroupContext(surface, node) is { } group && (group.RepeaterId == repeaterId || SourceNodeId(group.RepeaterId) == repeaterId))
                id = group.RepeaterId;
            if (id == repeaterId && definition.ControlReferenceScopes.TryGetValue(node, out var references))
                id = references.GetValueOrDefault(repeaterId, repeaterId);
        }
        if (!IsNodeOnSurface(state, surface, id))
            throw new BehaviorEvaluationException("INVALID_COLLECTION_ACTION", "Collection occurrence is not on this surface.");
        var address = requireInteractive ? Address(state, id, surface) : new PreviewControlAddress(StateSurface(state, surface), id);
        var info = definition.CollectionContexts.GetValueOrDefault(address) ??
            (!definition.SurfaceMembers.ContainsKey(surface) ? definition.CollectionContexts.GetValueOrDefault(new(Guid.Empty, id)) : null);
        if (info is null || !info.Keyed || info.Diagnostic is not null)
            throw new BehaviorEvaluationException("INVALID_COLLECTION_ACTION", "Target must be a live keyed collection occurrence.");
        return (address, ResolveCollectionInfo(state, address, info));
    }

    private RepeaterCollectionInfo ResolveCollectionInfo(Snapshot state, PreviewControlAddress address, RepeaterCollectionInfo projected)
    {
        var before = current.CollectionViews.GetValueOrDefault(address) ?? definition.AuthoredCollectionViews.GetValueOrDefault(projected.SourceNodeId);
        var view = state.CollectionViews.GetValueOrDefault(address) ?? definition.AuthoredCollectionViews.GetValueOrDefault(projected.SourceNodeId);
        var sameView = ReferenceEquals(before, view);
        var sameFilter = view?.Filter is null || ReferenceEquals(current.Variables, state.Variables);
        var sameGroups = ReferenceEquals(current.CollapsedGroups.GetValueOrDefault(address), state.CollapsedGroups.GetValueOrDefault(address));
        if (sameView && sameFilter && sameGroups && current.Selection.DatasetId == state.Selection.DatasetId &&
            ReferenceEquals(definition.CollectionStamp?.Datasets, state.Datasets)) return projected;
        if (definition.CollectionResolver is not { } resolve)
            throw new BehaviorEvaluationException("INVALID_COLLECTION_STATE", "The changed collection cannot be evaluated in this context.");
        var info = resolve(address, projected.SourceNodeId, state.Selection.DatasetId, view, state.Variables,
            key => IsGroupExpanded(state, address, key), state.Datasets);
        if (info.Diagnostic is { } diagnostic) throw new BehaviorEvaluationException(diagnostic.Code, diagnostic.Message);
        return info;
    }

    private RepeaterGroupContext? GroupContext(Guid surface, Guid node) =>
        definition.GroupContexts.GetValueOrDefault(new(surface, node)) ??
        (!definition.SurfaceMembers.ContainsKey(surface) ? definition.GroupContexts.GetValueOrDefault(new(Guid.Empty, node)) : null);

    public bool IsGroupExpanded(Guid surface, Guid repeater, string key) =>
        IsGroupExpanded(current, new(surface, repeater), key);
    private static bool IsGroupExpanded(Snapshot state, PreviewControlAddress address, string key) =>
        state.CollapsedGroups.GetValueOrDefault(address)?.Contains(key) != true;

    public IReadOnlyList<Guid> GroupOccurrences(Guid surface, Guid repeater, string key) =>
        definition.GroupContexts.Where(p => (p.Key.SurfaceId == surface || p.Key.SurfaceId == Guid.Empty && !definition.SurfaceMembers.ContainsKey(surface)) &&
            p.Value.RepeaterId == repeater && p.Value.Group.Key == key &&
            !SurfaceItems(surface).ContainsKey(p.Key.NodeId) && IsNodeOnSurface(current, surface, p.Key.NodeId))
            .Select(p => p.Key.NodeId).Distinct().Order().ToArray();

    private PrototypeValue ReadGroupState(Snapshot state, BehaviorGroupReference reference, Guid? owner, Guid? origin)
    {
        var surface = owner ?? runtimeSurfaceId ?? Guid.Empty;
        var context = origin is Guid node ? GroupContext(surface, node) : null;
        if (context is null) throw new BehaviorEvaluationException("INVALID_GROUP_STATE", "Group context is unavailable.");
        var address = new PreviewControlAddress(StateSurface(state, surface), context.RepeaterId);
        var info = definition.CollectionContexts.GetValueOrDefault(address) ??
            definition.CollectionContexts.GetValueOrDefault(new(Guid.Empty, context.RepeaterId));
        var group = info is null ? context.Group : ResolveCollectionInfo(state, address, info).Groups.FirstOrDefault(g => g.Key == context.Group.Key)
            ?? throw new BehaviorEvaluationException("INVALID_GROUP_STATE", "The group is no longer in the collection view.");
        var selected = state.CollectionSelections.GetValueOrDefault(address) ?? new HashSet<string>();
        var expanded = IsGroupExpanded(state, address, group.Key);
        return reference.Field switch
        {
            GroupStateField.GroupKey => PrototypeValue.From(group.Key),
            GroupStateField.GroupLabel => PrototypeValue.From(group.Label),
            GroupStateField.GroupIndex => PrototypeValue.From((double)group.Index),
            GroupStateField.GroupItemCount => PrototypeValue.From((double)group.ItemCount),
            GroupStateField.GroupVisibleItemCount => PrototypeValue.From(expanded ? (double)group.PageKeys.Count : 0d),
            GroupStateField.GroupSelectedCount => PrototypeValue.From((double)group.FilteredKeys.Count(selected.Contains)),
            GroupStateField.IsExpanded => PrototypeValue.From(expanded),
            GroupStateField.IsContinuation => PrototypeValue.From(group.IsContinuation),
            GroupStateField.IsFirstGroup => PrototypeValue.From(group.Index == 0),
            GroupStateField.IsLastGroup => PrototypeValue.From(group.Index == group.GroupCount - 1),
            _ => throw new BehaviorEvaluationException("INVALID_GROUP_STATE", "Unknown group state field.")
        };
    }

    private static Snapshot ChangeGroupExpansion(Snapshot state, PreviewControlAddress address, RepeaterCollectionInfo info,
        CollectionActionOperation operation, string? groupKey)
    {
        var groups = new Dictionary<PreviewControlAddress, IReadOnlySet<string>>(state.CollapsedGroups);
        var collapsed = new HashSet<string>(groups.GetValueOrDefault(address) ?? new HashSet<string>(), StringComparer.Ordinal);
        switch (operation)
        {
            case CollectionActionOperation.ExpandAllGroups: collapsed.Clear(); break;
            case CollectionActionOperation.CollapseAllGroups: collapsed.UnionWith(info.Groups.Select(g => g.Key)); break;
            case CollectionActionOperation.ExpandGroup when groupKey is not null: collapsed.Remove(groupKey); break;
            case CollectionActionOperation.CollapseGroup when groupKey is not null: collapsed.Add(groupKey); break;
            case CollectionActionOperation.ToggleGroup when groupKey is not null:
                if (!collapsed.Remove(groupKey)) collapsed.Add(groupKey);
                break;
            default: throw CollectionAction.Invalid();
        }
        if (collapsed.Count == 0) groups.Remove(address); else groups[address] = collapsed;
        if (groups.Count > 64 || groups.Sum(p => p.Value.Count) > DataBindingEvaluator.MaxRepeaterItems)
            throw new BehaviorEvaluationException("INVALID_COLLECTION_ACTION", "Group expansion state exceeds its resource budget.");
        return state with { CollapsedGroups = groups };
    }

    private Snapshot ClearSelectedItemDrafts(Snapshot before, Snapshot after)
    {
        if (ReferenceEquals(before.CollectionSelections, after.CollectionSelections) &&
            ReferenceEquals(before.CollectionViews, after.CollectionViews) &&
            before.Selection.DatasetId == after.Selection.DatasetId) return after;
        foreach (var address in after.Values.Keys.ToArray())
        {
            if (!definition.EditableBoundValueIds.Contains(address.NodeId) && !definition.DefaultCheckedBindings.ContainsKey(address.NodeId)) continue;
            if (!definition.BoundValues.TryGetValue(address.NodeId, out var expression) &&
                !definition.DefaultCheckedBindings.TryGetValue(address.NodeId, out expression)) continue;
            foreach (var selected in BehaviorExpressions.Descendants(expression).OfType<BehaviorCollectionReference>()
                .Where(reference => reference.Field == CollectionStateField.SelectedItem))
            {
                if (before.Selection.DatasetId != after.Selection.DatasetId)
                {
                    after = RemoveControlValue(after, address);
                    break;
                }
                try
                {
                    var (target, info) = CollectionTarget(before, selected.RepeaterId, address.SurfaceId, address.NodeId, requireInteractive: false);
                    var oldKeys = before.CollectionSelections.GetValueOrDefault(target) ?? new HashSet<string>();
                    var newKeys = after.CollectionSelections.GetValueOrDefault(target) ?? new HashSet<string>();
                    var authored = definition.AuthoredCollectionViews.GetValueOrDefault(info.SourceNodeId);
                    var oldMode = (before.CollectionViews.GetValueOrDefault(target) ?? authored)?.Selection ?? info.SelectionMode;
                    var newMode = (after.CollectionViews.GetValueOrDefault(target) ?? authored)?.Selection ?? info.SelectionMode;
                    if (oldMode != newMode || !oldKeys.SetEquals(newKeys))
                    {
                        after = RemoveControlValue(after, address);
                        break;
                    }
                }
                catch (BehaviorEvaluationException)
                {
                    // A disappeared source cannot retain its previous record draft.
                    after = RemoveControlValue(after, address);
                    break;
                }
            }
        }
        return after;
    }

    private PrototypeValue ReadSelectedItem(Snapshot state, BehaviorCollectionReference reference,
        PreviewControlAddress address, RepeaterCollectionInfo info, CollectionView view)
    {
        var type = reference.ValueType(false);
        var binding = reference.SelectedItemBinding!;
        if (view.Selection != CollectionSelectionMode.Single || info.RuntimeAddress is not { } collection)
            throw new BehaviorEvaluationException("INVALID_COLLECTION_SELECTION", "SelectedItem requires a live keyed Single selection collection.");
        var keys = state.CollectionSelections.GetValueOrDefault(address);
        if (keys is { Count: > 1 })
            throw new BehaviorEvaluationException("INVALID_COLLECTION_SELECTION", "SelectedItem requires an unambiguous selection.");
        var key = keys?.SingleOrDefault();
        if (key is null || !info.SourceKeys.Contains(key, StringComparer.Ordinal))
            return binding.Operation switch
            {
                DataOperation.IsPresent => PrototypeValue.From(false),
                DataOperation.IsNull => PrototypeValue.From(true),
                _ => PrototypeValue.Null(type)
            };
        return PrototypeBehavior.ReadOptionalItem(state.Datasets.Read(new(collection, key)), binding);
    }

    private PrototypeValue ReadCollectionState(Snapshot state, BehaviorCollectionReference reference, Guid? owner, Guid? origin)
    {
        var (address, info) = CollectionTarget(state, reference.RepeaterId, owner, origin, requireInteractive: false);
        var view = state.CollectionViews.GetValueOrDefault(address) ?? definition.AuthoredCollectionViews.GetValueOrDefault(info.SourceNodeId) ?? new CollectionView();
        var selected = state.CollectionSelections.GetValueOrDefault(address) ?? new HashSet<string>();
        if (reference.Field == CollectionStateField.SelectedItem) return ReadSelectedItem(state, reference, address, info, view);
        var size = view.PageSize ?? info.FilteredCount;
        var pageCount = info.FilteredCount == 0 ? 0 : view.PageSize is int pageSize ? (info.FilteredCount - 1) / pageSize + 1 : 1;
        var pageIndex = CollectionViewEvaluator.ClampPageIndex(view.PageIndex, view.PageSize, info.FilteredCount);
        var keys = reference.Scope is { } scope ? ScopeKeys(info, scope) : [];
        var selectedCount = keys.Count(selected.Contains);
        bool ItemSelected()
        {
            if (origin is Guid node)
                for (var item = SurfaceItems(address.SurfaceId).GetValueOrDefault(node); item is not null; item = item.Parent)
                    if (item.RepeaterId == address.NodeId) return selected.Contains(item.Key);
            throw new BehaviorEvaluationException("INVALID_COLLECTION_STATE", "Item selection requires a record in the target collection.");
        }
        string Direction()
        {
            var sort = reference.SortField is null ? view.Sort.FirstOrDefault() :
                view.Sort.FirstOrDefault(s => DocumentStructuralEquality.Equal(s.Binding, reference.SortField));
            return sort is null ? "None" : sort.Descending ? "Descending" : "Ascending";
        }
        return reference.Field switch
        {
            CollectionStateField.SourceCount => PrototypeValue.From((double)info.SourceCount),
            CollectionStateField.FilteredCount => PrototypeValue.From((double)info.FilteredCount),
            CollectionStateField.VisibleCount => PrototypeValue.From((double)info.VisibleCount),
            CollectionStateField.SelectedCount => PrototypeValue.From((double)selectedCount),
            CollectionStateField.PageIndex => PrototypeValue.From((double)pageIndex),
            CollectionStateField.PageCount => PrototypeValue.From((double)pageCount),
            CollectionStateField.PageSize => PrototypeValue.From((double)size),
            CollectionStateField.HasNextPage => PrototypeValue.From(pageIndex + 1 < pageCount),
            CollectionStateField.HasPreviousPage => PrototypeValue.From(pageIndex > 0),
            CollectionStateField.IsEmpty => PrototypeValue.From(info.FilteredCount == 0),
            CollectionStateField.IsItemSelected => PrototypeValue.From(ItemSelected()),
            CollectionStateField.IsAllSelected => PrototypeValue.From(keys.Count > 0 && selectedCount == keys.Count),
            CollectionStateField.IsPartiallySelected => PrototypeValue.From(selectedCount > 0 && selectedCount < keys.Count),
            CollectionStateField.SearchText => PrototypeValue.From(view.SearchText ?? ""),
            CollectionStateField.SortDirection => PrototypeValue.From(Direction()),
            _ => throw new BehaviorEvaluationException("INVALID_COLLECTION_STATE", "Unknown collection state field.")
        };
    }

    private RepeaterItemContext? ContextFor(Snapshot state, Guid surface, Guid node)
        => SurfaceItems(surface).GetValueOrDefault(node) ?? state.CapturedItems.GetValueOrDefault(surface);

    private RepeaterItemContext? LiveContext(Snapshot state, Guid surface, Guid node)
    {
        var context = ContextFor(state, surface, node);
        if (context?.RuntimeAddress is not { } address) return context;
        if (state.CapturedItems.ContainsKey(surface) || !ReferenceEquals(definition.CollectionStamp?.Datasets, state.Datasets))
        {
            try
            {
                var live = state.Datasets.ReadContext(address);
                return live with { RepeaterId = context.RepeaterId, GroupKey = context.GroupKey };
            }
            catch (BehaviorEvaluationException error) when (error.Code is "ITEM_NOT_FOUND" or "INVALID_COLLECTION_TARGET" or "INVALID_ITEM_PATH")
            {
                // A later action that does not read the deleted item can still execute.
                return null;
            }
        }
        return context;
    }

    public System.Text.Json.JsonElement ReadCollectionRecord(Guid surfaceId, Guid repeaterId, string itemKey)
    {
        var collection = CollectionInfo(surfaceId, repeaterId)?.RuntimeAddress ??
            throw new BehaviorEvaluationException("INVALID_COLLECTION_TARGET", "A stable collection address is unavailable.");
        return current.Datasets.Read(new(collection, itemKey));
    }

    private Snapshot ApplyDatasetAction(Snapshot state, CollectionAction action, Guid origin, Guid? owner,
        PrototypeValue? eventValue, List<PreviewBehaviorActionTrace> trace)
    {
        var surface = owner ?? runtimeSurfaceId ?? Guid.Empty;
        var context = ContextFor(state, surface, origin);
        RuntimeItemAddress? currentItem = null;
        if (action.Target is CollectionItemTarget.CurrentItem or CollectionItemTarget.CapturedItem)
        {
            var candidate = action.Target == CollectionItemTarget.CapturedItem ? state.CapturedItems.GetValueOrDefault(surface) : context;
            for (; candidate is not null; candidate = candidate.Parent)
                if (candidate.RepeaterId == action.RepeaterId || SourceNodeId(candidate.RepeaterId) == action.RepeaterId)
                { currentItem = candidate.RuntimeAddress; break; }
            if (currentItem is null) throw new BehaviorEvaluationException("ITEM_CONTEXT_UNAVAILABLE", "The requested record context is unavailable.");
        }
        (PreviewControlAddress Address, RepeaterCollectionInfo Info)? resolved = currentItem is null
            ? CollectionTarget(state, action.RepeaterId, owner, origin) : null;
        var collection = currentItem?.Collection ?? resolved?.Info.RuntimeAddress ??
            throw new BehaviorEvaluationException("INVALID_COLLECTION_TARGET", "The collection requires a stable keyed address.");
        var datasets = state.Datasets;
        var before = datasets.Count(collection);
        string? EvaluateKey(BehaviorExpression? expression) => expression is null ? null :
            Evaluate(state, expression, owner, eventValue, origin).RequireString();
        RuntimeItemAddress[] Targets() => currentItem is not null ? [currentItem] :
            action.Target == CollectionItemTarget.SelectedItems
            ? (state.CollectionSelections.GetValueOrDefault(resolved!.Value.Address) ?? new HashSet<string>())
                .Order(StringComparer.Ordinal).Select(key => new RuntimeItemAddress(collection, key)).ToArray()
            : [new(collection, EvaluateKey(action.Expression) ?? throw CollectionAction.Invalid())];
        RuntimeFieldChange[] Fields(RepeaterItemContext? target = null)
        {
            var evaluation = EvaluationContext(state, owner, eventValue, origin);
            if (target is not null)
                evaluation = evaluation with { Item = target };
            return (action.Changes ?? []).Select(field => new RuntimeFieldChange(field.Path,
                BehaviorExpressions.Evaluate(field.Expression, evaluation))).ToArray();
        }
        string? itemKey = null;
        IReadOnlyList<string>? itemKeys = null;
        int? affected = null;
        switch (action.Operation)
        {
            case CollectionActionOperation.UpdateItem:
                var updates = Targets();
                var protectedKeys = definition.RepeaterDefinitions.Values
                    .Where(config => config.ItemKey is not null && config.UseParentItem == (collection.Parents.Count > 0) &&
                        config.Items.Path.SequenceEqual(collection.Path) &&
                        (config.UseParentItem || (state.Selection.DatasetId ?? config.DatasetId) == collection.DatasetId))
                    .Select(config => config.ItemKey!).Append(collection.KeyField).ToHashSet(StringComparer.Ordinal);
                if ((action.Changes ?? []).Any(change => change.Path.FirstOrDefault() is DataProperty property && protectedKeys.Contains(property.Name)))
                    throw new BehaviorEvaluationException("ITEM_KEY_IMMUTABLE", "Stable identity fields cannot be edited.");
                var contexts = datasets.ReadContexts(collection, updates.Select(target => target.Key).ToHashSet(StringComparer.Ordinal));
                datasets = datasets.Update(updates.Select(target => new RuntimeItemUpdate(target, Fields(contexts[target.Key]))).ToArray());
                affected = updates.Length; itemKey = updates.Length == 1 ? updates[0].Key : null;
                itemKeys = updates.Take(128).Select(target => target.Key).ToArray();
                break;
            case CollectionActionOperation.InsertItem:
                var inserted = datasets.Insert(collection, Fields());
                datasets = inserted.State; itemKey = inserted.Key; affected = 1;
                break;
            case CollectionActionOperation.RemoveItem:
                var removed = Targets();
                datasets = datasets.Remove(removed);
                affected = removed.Length; itemKey = removed.Length == 1 ? removed[0].Key : null;
                itemKeys = removed.Take(128).Select(target => target.Key).ToArray();
                break;
            case CollectionActionOperation.MoveItem:
                var source = Targets().Single();
                RuntimeCollectionAddress destination;
                if (action.DestinationParentKey is { } parentKey)
                {
                    if (source.Collection.Parents.Count == 0 || !definition.RepeaterDefinitions.TryGetValue(action.DestinationRepeaterId!.Value, out var config) ||
                        !config.UseParentItem || config.ItemKey is not { } field)
                        throw new BehaviorEvaluationException("INVALID_ITEM_MOVE", "The target requires a compatible nested collection.");
                    var parents = source.Collection.Parents.ToArray();
                    parents[^1] = parents[^1] with { Key = EvaluateKey(parentKey)! };
                    destination = new(source.Collection.DatasetId, parents, config.Items.Path, field);
                }
                else if (action.DestinationRepeaterId == action.RepeaterId) destination = collection;
                else destination = CollectionTarget(state, action.DestinationRepeaterId!.Value, owner, origin).Info.RuntimeAddress ??
                    throw new BehaviorEvaluationException("INVALID_COLLECTION_TARGET", "The destination has no stable address.");
                datasets = datasets.Move(source, destination, EvaluateKey(action.BeforeKey));
                itemKey = source.Key; affected = 1;
                break;
            case CollectionActionOperation.ResetDataset:
                datasets = datasets.Reset(collection.DatasetId);
                break;
            default: throw CollectionAction.Invalid();
        }
        var next = state with { Datasets = datasets };
        // Captured edit surfaces must never silently retarget to another record.
        if (action.Operation is CollectionActionOperation.RemoveItem or CollectionActionOperation.MoveItem or CollectionActionOperation.ResetDataset)
            foreach (var captured in state.CapturedItems)
                if (captured.Value.RuntimeAddress is { } address && !datasets.Exists(address))
                    next = RemoveSurface(next, captured.Key);
        if (action.Operation is CollectionActionOperation.RemoveItem or CollectionActionOperation.MoveItem or CollectionActionOperation.ResetDataset)
            next = PruneRecords(next, definition, runtimeOnly: true);
        int after;
        try { after = datasets.Count(collection); }
        catch (BehaviorEvaluationException error) when (action.Operation == CollectionActionOperation.ResetDataset &&
            error.Code is "ITEM_NOT_FOUND" or "INVALID_COLLECTION_TARGET" or "INVALID_ITEM_PATH") { after = 0; }
        trace.Add(new(char.ToLowerInvariant(action.Operation.ToString()[0]) + action.Operation.ToString()[1..])
        { ItemKey = itemKey, AffectedCount = affected, SourceCountBefore = before, SourceCountAfter = after,
            RepeaterId = resolved?.Address.NodeId ?? action.RepeaterId, SurfaceId = surface,
            Operation = action.Operation.ToString(), Target = action.Target.ToString(),
            ItemKeys = itemKeys ?? (itemKey is null ? null : [itemKey]),
            ChangedPaths = action.Changes?.Select(change => string.Join('.', change.Path.OfType<DataProperty>().Select(p => p.Name))).ToArray() });
        return ClearSelectedItemDrafts(state, next);
    }

    private Snapshot ApplyCollectionAction(Snapshot state, CollectionAction action, Guid origin, Guid? owner, PrototypeValue? eventValue, List<PreviewBehaviorActionTrace> trace)
    {
        var (address, info) = CollectionTarget(state, action.RepeaterId, owner, origin);
        var view = state.CollectionViews.GetValueOrDefault(address) ?? definition.AuthoredCollectionViews.GetValueOrDefault(info.SourceNodeId) ?? new CollectionView();
        var value = action.Expression is null ? null : Evaluate(state, action.Expression, owner, eventValue, origin);
        int Integer(int min, int max)
        {
            var number = value?.RequireNumber() ?? throw CollectionAction.Invalid();
            if (number < min || number > max || number != Math.Truncate(number)) throw CollectionAction.Invalid();
            return (int)number;
        }
        int Clamp(int page) => CollectionViewEvaluator.ClampPageIndex(page, view.PageSize, info.FilteredCount);
        string ItemKey()
        {
            if (value is not null) return value.RequireString();
            for (var item = SurfaceItems(address.SurfaceId).GetValueOrDefault(origin); item is not null; item = item.Parent)
                if (item.RepeaterId == address.NodeId) return item.Key;
            throw CollectionAction.Invalid();
        }
        RepeaterGroupInfo Group()
        {
            var key = value?.RequireString() ?? (GroupContext(address.SurfaceId, origin) is { } group && group.RepeaterId == address.NodeId ? group.Group.Key : null);
            return info.Groups.FirstOrDefault(g => g.Key == key) ??
                throw new BehaviorEvaluationException("INVALID_GROUP_TARGET", "Group is unavailable in this collection.");
        }
        if ((int)action.Operation >= (int)CollectionActionOperation.ExpandGroup && !definition.GroupHeaderRepeaters.Contains(info.SourceNodeId))
            throw new BehaviorEvaluationException("INVALID_GROUP_TARGET", "Group actions require an authored group header template.");
        var key = action.Operation is CollectionActionOperation.SelectItem or CollectionActionOperation.ToggleItem ? ItemKey() : null;
        var next = action.Operation switch
        {
            CollectionActionOperation.ExpandAllGroups or CollectionActionOperation.CollapseAllGroups =>
                ChangeGroupExpansion(state, address, info, action.Operation, null),
            CollectionActionOperation.ExpandGroup or CollectionActionOperation.CollapseGroup or CollectionActionOperation.ToggleGroup =>
                ChangeGroupExpansion(state, address, info, action.Operation, Group().Key),
            CollectionActionOperation.SelectGroup or CollectionActionOperation.ClearGroupSelection =>
                ChangeCollectionSelection(state, address, info, view.Selection,
                    action.Operation == CollectionActionOperation.SelectGroup ? CollectionActionOperation.SelectAll : CollectionActionOperation.ClearSelection,
                    null, CollectionSelectionScope.All, Group().FilteredKeys),
            CollectionActionOperation.SetView => SetCollectionView(state, address, action.View ?? throw CollectionAction.Invalid()),
            CollectionActionOperation.ResetView => SetCollectionView(state, address, null),
            CollectionActionOperation.SetSearch => SetCollectionView(state, address, view with { SearchText = value?.RequireString() ?? throw CollectionAction.Invalid(), PageIndex = 0 }),
            CollectionActionOperation.SetSort => SetCollectionView(state, address, view with { Sort = action.Sort ?? throw CollectionAction.Invalid(), PageIndex = 0 }),
            CollectionActionOperation.SetPage => SetCollectionView(state, address, view with { PageIndex = Clamp(Integer(0, int.MaxValue)) }),
            CollectionActionOperation.NextPage => SetCollectionView(state, address, view with { PageIndex = Clamp(Clamp(view.PageIndex) + 1) }),
            CollectionActionOperation.PreviousPage => SetCollectionView(state, address, view with { PageIndex = Clamp(Math.Max(0, Clamp(view.PageIndex) - 1)) }),
            CollectionActionOperation.SetPageSize => SetCollectionView(state, address, view with { PageSize = Integer(1, DataBindingEvaluator.MaxRepeaterItems), PageIndex = 0 }),
            CollectionActionOperation.SelectItem or CollectionActionOperation.ToggleItem =>
                ChangeCollectionSelection(state, address, info, view.Selection, action.Operation, key, CollectionSelectionScope.VisiblePage),
            CollectionActionOperation.SelectAll or CollectionActionOperation.ClearSelection =>
                ChangeCollectionSelection(state, address, info, view.Selection, action.Operation, null, action.Scope ?? CollectionSelectionScope.All),
            _ => throw CollectionAction.Invalid()
        };
        trace.Add(new("collectionAction") { Operation = action.Operation.ToString(), RepeaterId = address.NodeId,
            SurfaceId = address.SurfaceId, Target = action.Target.ToString(), ItemKey = key });
        return next;
    }

    public IReadOnlyList<PreviewCollectionOccurrence> CollectionOccurrences(Guid surfaceId, Guid repeaterId, string? itemKey = null)
    {
        if (!IsKnownSurface(surfaceId)) throw new InvalidOperationException("Unknown runtime surface.");
        return SurfaceItems(surfaceId).Where(p => p.Value.RepeaterId == repeaterId &&
                (itemKey is null || p.Value.Key == itemKey) && IsNodeOnSurface(current, surfaceId, p.Key))
            .OrderBy(p => p.Value.Index).ThenBy(p => p.Key)
            .Select(p => new PreviewCollectionOccurrence(repeaterId, p.Value.Key, SourceNodeId(p.Key), p.Key,
                p.Value.Index, p.Value.Count, p.Value.GroupKey)).ToArray();
    }

    public Guid ResolveCollectionNode(PreviewCollectionAddress address, Guid surfaceId)
    {
        if (address.RepeaterId == Guid.Empty || address.NodeId == Guid.Empty ||
            string.IsNullOrEmpty(address.ItemKey) || address.ItemKey.Length > DataBindingEvaluator.MaxPropertyLength + 2)
            throw new InvalidOperationException("Invalid collection occurrence address.");
        var matches = CollectionOccurrences(surfaceId, address.RepeaterId, address.ItemKey)
            .Where(item => item.NodeId == address.NodeId || item.OccurrenceId == address.NodeId).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException(matches.Length == 0
            ? "Collection occurrence is not available." : "Ambiguous component occurrence; use its discovered occurrenceId.");
        return matches[0].OccurrenceId;
    }

    public long RuntimeControlStateBytes() =>
        current.ItemStatePaths.Sum(p => 64L + p.Value.Sum(part => 32L + 2L * part.Key.Length)) +
        current.ItemVariables.Sum(p => 112L + 2L * p.Key.ItemKey.Length + 2L * (p.Value.Value.String?.Length ?? 0) + p.Value.Path.Sum(part => 32L + 2L * part.Key.Length)) +
        current.CollectionViews.Sum(p => 64L + System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(p.Value).Length) +
        current.CollectionSelections.Sum(p => 64L + p.Value.Sum(k => 32L + 2L * k.Length)) +
        current.CollapsedGroups.Sum(p => 64L + p.Value.Sum(k => 32L + 2L * k.Length)) +
        current.ScrollOffsets.Count * 64L + current.Variables.Sum(p => 64L + 2L * (p.Value.String?.Length ?? 0)) +
        current.Values.Sum(p => 80L + 2L * (PreviewDemoValues.Serialize(p.Value)?.Length ?? 0)) +
        current.DisclosureStates.Sum(p => 120L + 2L * ((p.Value.Query?.Length ?? 0) +
            (p.Value.ActiveKey?.Length ?? 0) + (p.Value.DraftValue?.Length ?? 0) + (p.Value.ColorHexText?.Length ?? 0)));

    public IReadOnlyDictionary<Guid, string?> PublicValuesForSurface(Guid surfaceId) => ForSurface(surfaceId).PublicValues;
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, string?>> SurfaceValues => current.OverlayInstances
        .Where(o => o.ControlPopup is null).Select(o => o.Id).Prepend(Guid.Empty)
        .ToDictionary(id => id, PublicValuesForSurface);

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PreviewBehaviorActionTrace> ActionTrace => current.ActionTrace;
    public IReadOnlyDictionary<Guid, PrototypeValue> VariableValues => current.Variables;
    public IReadOnlyDictionary<Guid, PrototypeValue> InitialVariables => initial.Variables;
    public IReadOnlyList<PrototypeVariable> VariableDefinitions => definition.Variables;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasBehaviorBindings => definition.BoundValues.Count > 0 || definition.HasBehaviorBindings || current.InspectionControl is not null || current.ManualVariant is not null;
    public IReadOnlyDictionary<Guid, PrototypeValue> InitialVariableValues() => initial.Variables;

    public IReadOnlyDictionary<Guid, PrototypeValue> CollectionVariableValues(Guid surfaceId, Guid repeaterId, string itemKey)
    {
        if (CollectionInfo(surfaceId, repeaterId)?.SourceKeys.Contains(itemKey, StringComparer.Ordinal) != true)
            return new Dictionary<Guid, PrototypeValue>();
        return definition.Variables.Where(v => v.Scope == PrototypeVariableScope.Item).ToDictionary(v => v.Id,
            v => current.ItemVariables.GetValueOrDefault(new(surfaceId, repeaterId, itemKey, v.Id))?.Value ?? v.InitialValue);
    }
    // Compare committed snapshots, not the execution trace. Never include protected values or fixtures.
    public IReadOnlyList<PreviewRuntimeChange> ChangesFrom(PreviewSession before)
    {
        var result = new List<PreviewRuntimeChange>();
        if (ReferenceEquals(current, before.current)) return result;
        static IEnumerable<TKey> Keys<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> a, IReadOnlyDictionary<TKey, TValue> b)
            where TKey : notnull => a.Keys.Concat(b.Keys).Distinct();
        static bool Changed<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> a, IReadOnlyDictionary<TKey, TValue> b, TKey key)
            where TKey : notnull => a.ContainsKey(key) != b.ContainsKey(key) ||
                !EqualityComparer<TValue>.Default.Equals(a.GetValueOrDefault(key)!, b.GetValueOrDefault(key)!);
        static bool SetChanged(IReadOnlySet<string>? a, IReadOnlySet<string>? b) =>
            a is null ? b is { Count: > 0 } : b is null ? a.Count > 0 : !a.SetEquals(b);

        if (Selection != before.Selection)
            result.Add(new("SelectionChanged", Value: Selection));
        foreach (var address in Keys(current.Values, before.current.Values))
        {
            if (!Changed(current.Values, before.current.Values, address)) continue;
            var protectedValue = IsSensitiveTextInput(address.NodeId) || before.IsSensitiveTextInput(address.NodeId);
            if (!protectedValue && !IsTabControl(address.NodeId) && !before.IsTabControl(address.NodeId))
            {
                try
                {
                    if (ControlValue(current, address.NodeId, address.SurfaceId) ==
                        before.ControlValue(before.current, address.NodeId, address.SurfaceId)) continue;
                }
                catch (BehaviorEvaluationException) { }
            }
            result.Add(new(IsTabControl(address.NodeId) ? "ActiveTabChanged" : "ControlValueChanged",
                address.SurfaceId, address.NodeId, Value: protectedValue ? null : PreviewDemoValues.Serialize(current.Values.GetValueOrDefault(address))));
        }
        foreach (var address in Keys(current.DisclosureStates, before.current.DisclosureStates))
            if ((current.DisclosureStates.GetValueOrDefault(address) ?? new()) !=
                (before.current.DisclosureStates.GetValueOrDefault(address) ?? new()))
                result.Add(new("DisclosureChanged", address.SurfaceId, address.NodeId,
                    Value: (current.DisclosureStates.GetValueOrDefault(address) ?? new()).Expanded));
        foreach (var address in Keys(current.ScrollOffsets, before.current.ScrollOffsets))
            if (Changed(current.ScrollOffsets, before.current.ScrollOffsets, address))
                result.Add(new("ScrollChanged", address.SurfaceId, address.NodeId, Value: current.ScrollOffsets.GetValueOrDefault(address)));
        foreach (var id in Keys(current.Variables, before.current.Variables))
            if (Changed(current.Variables, before.current.Variables, id))
                result.Add(new("VariableChanged", VariableId: id, Value: current.Variables.GetValueOrDefault(id)));
        foreach (var address in Keys(current.ItemVariables, before.current.ItemVariables))
            if (current.ItemVariables.GetValueOrDefault(address)?.Value != before.current.ItemVariables.GetValueOrDefault(address)?.Value)
                result.Add(new("ItemVariableChanged", address.SurfaceId, address.RepeaterId, address.VariableId, address.ItemKey,
                    current.ItemVariables.GetValueOrDefault(address)?.Value));
        foreach (var overlay in before.OverlayInstances.Where(o => !OverlayInstances.Any(n => n.Id == o.Id)))
            result.Add(new("OverlayClosed", overlay.Id));
        foreach (var overlay in OverlayInstances.Where(o => !before.OverlayInstances.Any(n => n.Id == o.Id)))
            result.Add(new("OverlayOpened", overlay.Id, Value: overlay.ScreenId));
        foreach (var address in Keys(current.CollectionViews, before.current.CollectionViews))
            if (Changed(current.CollectionViews, before.current.CollectionViews, address) &&
                System.Text.Json.JsonSerializer.Serialize(current.CollectionViews.GetValueOrDefault(address)) !=
                System.Text.Json.JsonSerializer.Serialize(before.current.CollectionViews.GetValueOrDefault(address)))
                result.Add(new("CollectionViewChanged", address.SurfaceId, address.NodeId));
        foreach (var address in Keys(current.CollectionSelections, before.current.CollectionSelections))
            if (SetChanged(current.CollectionSelections.GetValueOrDefault(address), before.current.CollectionSelections.GetValueOrDefault(address)))
                result.Add(new("CollectionSelectionChanged", address.SurfaceId, address.NodeId));
        foreach (var address in Keys(current.CollapsedGroups, before.current.CollapsedGroups))
            if (SetChanged(current.CollapsedGroups.GetValueOrDefault(address), before.current.CollapsedGroups.GetValueOrDefault(address)))
                result.Add(new("CollectionGroupsChanged", address.SurfaceId, address.NodeId));
        var changedDatasets = Keys(current.Datasets.ChangedFixtures, before.current.Datasets.ChangedFixtures)
            .Where(id => current.Datasets.Fixture(id) != before.current.Datasets.Fixture(id)).ToHashSet();
        foreach (var id in changedDatasets)
            result.Add(new("RuntimeDatasetChanged", Value: id));
        foreach (var address in Keys(definition.CollectionContexts, before.definition.CollectionContexts))
        {
            var a = definition.CollectionContexts.GetValueOrDefault(address);
            var b = before.definition.CollectionContexts.GetValueOrDefault(address);
            if (a is null || b is null || !a.SourceKeys.SequenceEqual(b.SourceKeys) ||
                !a.FilteredKeys.SequenceEqual(b.FilteredKeys) || !a.VisibleKeys.SequenceEqual(b.VisibleKeys) ||
                a.RuntimeAddress is { } runtime && changedDatasets.Contains(runtime.DatasetId))
                result.Add(new("CollectionContentChanged", address.SurfaceId, address.NodeId));
        }
        foreach (var key in Keys(current.SplitRatios, before.current.SplitRatios))
            if (Changed(current.SplitRatios, before.current.SplitRatios, key))
                result.Add(new("SplitRatioChanged", Value: key));
        if (result.Count > 0 && (HasBehaviorBindings || before.HasBehaviorBindings))
            result.Add(new("EffectivePropertiesInvalidated"));
        return result;
    }

    public IReadOnlyList<Guid> ChangedVariableIdsFrom(PreviewSession before)
    {
        var globals = current.Variables.Keys.Concat(before.current.Variables.Keys).Distinct().Where(id =>
            current.Variables.GetValueOrDefault(id) != before.current.Variables.GetValueOrDefault(id));
        var locals = current.ItemVariables.Keys.Concat(before.current.ItemVariables.Keys).Distinct().Where(key =>
            current.ItemVariables.GetValueOrDefault(key)?.Value != before.current.ItemVariables.GetValueOrDefault(key)?.Value).Select(key => key.VariableId);
        return globals.Concat(locals).Distinct().ToArray();
    }
    private PrototypeVariable Variable(Guid id) => definition.Variables.FirstOrDefault(v => v.Id == id)
        ?? throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_NOT_FOUND", "Variable does not exist.");

    private PrototypeValue ControlValue(Snapshot state, Guid nodeId, Guid? owner, HashSet<PreviewControlAddress>? evaluating = null)
    {
        if (definition.SensitiveTextInputs.Contains(nodeId))
            throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_PROTECTED", "Protected control values cannot be read by expressions.");
        if (!definition.ValueKinds.TryGetValue(nodeId, out var kind))
            throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "Control does not expose a functional value.");
        PreviewControlAddress address;
        try
        {
            // Read a projected surface even while a modal blocks interaction.
            var surface = owner ?? Guid.Empty;
            address = IsNodeOnSurface(state, surface, nodeId)
                ? new(StateSurface(state, surface), nodeId) : ActionAddress(state, nodeId, owner);
        }
        catch (InvalidOperationException) { throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "Control value is unavailable on the active surface."); }
        if ((definition.EditableBoundValueIds.Contains(nodeId) || definition.DefaultCheckedBindings.ContainsKey(nodeId)) &&
            state.Values.TryGetValue(address, out var draft))
            return PrototypeBehavior.FromControl(kind, draft);
        if (definition.BoundValues.TryGetValue(nodeId, out var binding) || definition.DefaultCheckedBindings.TryGetValue(nodeId, out binding))
        {
            evaluating ??= [];
            if (evaluating.Count >= BehaviorExpressions.MaxDepth || !evaluating.Add(address))
                throw new BehaviorEvaluationException("BEHAVIOR_BINDING_CYCLE", "Cyclic or excessively deep functional value dependency.");
            try { return EvaluateBinding(state, binding, address.SurfaceId, nodeId,
                definition.DefaultCheckedBindings.ContainsKey(nodeId) ? "checked" : "value", evaluating); }
            finally { evaluating.Remove(address); }
        }
        if (kind == PreviewValueKind.Checkbox && IsBoundCheckbox(nodeId))
        {
            evaluating ??= [];
            if (evaluating.Count >= BehaviorExpressions.MaxDepth || !evaluating.Add(address))
                throw new BehaviorEvaluationException("BEHAVIOR_BINDING_CYCLE", "Cyclic or excessively deep functional value dependency.");
            try
            {
                var mixed = definition.IndeterminateBindings.TryGetValue(nodeId, out var mixedBinding) && EvaluateBinding(state, mixedBinding, address.SurfaceId, nodeId, "indeterminate", evaluating).RequireBoolean();
                if (mixed) return PrototypeValue.Null(PrototypeValueType.Boolean);
                if (definition.CheckedBindings.TryGetValue(nodeId, out var checkedBinding))
                    return EvaluateBinding(state, checkedBinding, address.SurfaceId, nodeId, "checked", evaluating);
            }
            finally { evaluating.Remove(address); }
        }
        if (!state.Values.TryGetValue(address, out var value))
        {
            if (definition.ControlDefaultResolver is { } resolver)
                value = resolver(nodeId, address.SurfaceId == Guid.Empty ? state.Selection.VariantId : null, state.Selection.DatasetId);
            else if (address.SurfaceId != Guid.Empty || state.Selection.VariantId is not Guid variantId ||
                !definition.VariantControlDefaults.TryGetValue(variantId, out var defaults) || !defaults.TryGetValue(nodeId, out value))
                value = definition.ControlDefaults.GetValueOrDefault(nodeId);
        }
        return PrototypeBehavior.FromControl(kind, value);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PreviewDefinition, BehaviorEvaluationCache> bindingCaches = new();

    private PrototypeValue ReadVariable(Snapshot state, Guid id, Guid? owner, Guid? origin)
    {
        var variable = Variable(id);
        if (variable.Scope == PrototypeVariableScope.Global) return state.Variables.GetValueOrDefault(id) ?? variable.InitialValue;
        var surface = owner ?? runtimeSurfaceId ?? Guid.Empty;
        var item = origin is Guid node ? ContextFor(state, surface, node) : null;
        _ = variable.TypeForContext(item is not null);
        return state.ItemVariables.GetValueOrDefault(new(surface, item!.RepeaterId, item.Key, id))?.Value ?? variable.InitialValue;
    }

    private BehaviorValueContext EvaluationContext(Snapshot state, Guid? owner, PrototypeValue? eventValue,
        Guid? originNodeId = null, HashSet<PreviewControlAddress>? evaluating = null)
        => new(
            id => ReadVariable(state, id, owner, originNodeId),
            id => ControlValue(state, originNodeId is Guid origin &&
                definition.ControlReferenceScopes.TryGetValue(origin, out var scope) ? scope.GetValueOrDefault(id, id) : id,
                owner, evaluating),
            (id, binding) => state.Datasets.Fixture(id) is { } fixture
                ? PrototypeBehavior.ReadDataset(fixture, binding)
                : throw new BehaviorEvaluationException("BEHAVIOR_DATASET_NOT_FOUND", "Dataset does not exist."),
            eventValue, originNodeId is Guid itemNode ? LiveContext(state, owner ?? runtimeSurfaceId ?? Guid.Empty, itemNode) : null,
            reference => ReadCollectionState(state, reference, owner, originNodeId),
            reference => ReadGroupState(state, reference, owner, originNodeId),
            id => state.Datasets.Fixture(id));

    private PrototypeValue Evaluate(Snapshot state, BehaviorExpression expression, Guid? owner, PrototypeValue? eventValue,
        Guid? originNodeId = null, HashSet<PreviewControlAddress>? evaluating = null)
        => BehaviorExpressions.Evaluate(expression, EvaluationContext(state, owner, eventValue, originNodeId, evaluating));

    private PrototypeValue EvaluateBinding(Snapshot state, BehaviorExpression expression, Guid? owner,
        Guid nodeId, string property, HashSet<PreviewControlAddress>? evaluating = null)
        => state.CapturedItems.ContainsKey(owner ?? Guid.Empty) || !ReferenceEquals(definition.CollectionStamp?.Datasets, state.Datasets)
            ? BehaviorExpressions.Evaluate(expression, EvaluationContext(state, owner, null, nodeId, evaluating))
            : bindingCaches.GetValue(definition, _ => new()).Evaluate(
                (owner ?? Guid.Empty, nodeId, property), expression, EvaluationContext(state, owner, null, nodeId, evaluating));

    public PrototypeValue EvaluateComponentParameter(BehaviorExpression expression, Guid runtimeNodeId, RepeaterItemContext? item)
    {
        var context = EvaluationContext(current, runtimeSurfaceId, null, runtimeNodeId);
        return BehaviorExpressions.Evaluate(expression, item is null ? context : context with { Item = item });
    }

    public NodeStructure ApplyBehaviorProperties(NodeStructure node, Guid runtimeNodeId, INodeProfile profile,
        Action<string, PreviewPropertyOrigin>? origin = null)
    {
        var inspection = current.InspectionControl;
        if (inspection?.NodeId != runtimeNodeId || inspection.SurfaceId.GetValueOrDefault() != runtimeSurfaceId.GetValueOrDefault()) inspection = null;
        var manual = runtimeSurfaceId.GetValueOrDefault() == Guid.Empty && current.ManualVariant?.AnchorId == runtimeNodeId
            ? current.ManualVariant : null;
        if (node.PrototypeBindings.Count == 0 && inspection is null && manual is null) return node;
        var properties = node.Properties;
        foreach (var (property, expression) in node.PrototypeBindings)
        {
            if (FigVam.Domain.Components.ComponentParameterDataBindings.IsParameter(property)) continue;
            if ((property == "value" && definition.EditableBoundValueIds.Contains(runtimeNodeId) ||
                 property == "checked" && definition.DefaultCheckedBindings.ContainsKey(runtimeNodeId)) &&
                current.Values.ContainsKey(new(runtimeSurfaceId ?? Guid.Empty, runtimeNodeId)))
            {
                origin?.Invoke(property, new("runtimeInteraction", runtimeNodeId, property));
                continue;
            }
            try
            {
                var evaluated = EvaluateBinding(current, expression, runtimeSurfaceId, runtimeNodeId, property);
                if (evaluated.IsNull && BehaviorExpressions.Descendants(expression).Any(reference =>
                    reference.BindingContextOwnerId is not null || reference is BehaviorCollectionReference { Field: CollectionStateField.SelectedItem }))
                {
                    origin?.Invoke(property, new("prototypeBinding", node.Id, property, Detail: "Binding source is absent; authored fallback" + BindingSourceDetails(expression, runtimeNodeId)));
                    continue;
                }
                var value = PrototypeBehavior.ToPropertyValue(evaluated);
                if (NodePropertyValidator.Validate(profile, node.Kind, property, value) is { } invalid)
                    throw new BehaviorEvaluationException(invalid.Code, invalid.Reason);
                properties = properties.SetItem(property, value);
                var (variables, references) = ExpressionSources(expression);
                var runtimeVariables = variables.Where(current.Variables.ContainsKey).ToArray();
                origin?.Invoke(property, new("prototypeBinding", node.Id, property,
                    Detail: $"expression={expression.GetType().Name}" +
                        BindingSourceDetails(expression, runtimeNodeId) +
                        (variables.Length == 0 ? "" : $"; variableIds={string.Join(',', variables)}") +
                        (references.Length == 0 ? "" : $"; sourceIds={string.Join(',', references)}") +
                        (runtimeVariables.Length == 0 ? "" : $"; runtimeVariableIds={string.Join(',', runtimeVariables)}"),
                    RelatedIds: [.. variables, .. references]));
            }
            catch (BehaviorEvaluationException error)
            {
                throw new BehaviorEvaluationException(error.Code, error.Message, runtimeNodeId, property);
            }
        }
        var result = node with { Properties = properties };
        // Inspection is a separate, disposable snapshot. Apply a derived
        // context override after normal bindings, only to the addressed occurrence.
        if (inspection is { State: "Disabled", TabId: Guid tab } && node.TabControl is { } tabs)
        {
            var items = tabs.Tabs.Select(t => ResolveTabId(runtimeNodeId, t.ContentNodeId) == tab ? t with { Enabled = false } : t).ToArray();
            result = result with { TabControl = tabs with { Tabs = items, DefaultTabId = TabControlSelection.Normalize(items, tabs.DefaultTabId) } };
            origin?.Invoke("tabSelection", new("inspectState", tab, inspection.State));
        }
        else if (inspection is { State: "Disabled" })
        {
            result = result with { Properties = properties.SetItem("enabled", new NodeBooleanValue(false)) };
            origin?.Invoke("enabled", new("inspectState", inspection.NodeId, inspection.Role, Detail: inspection.State));
        }
        else if (inspection is { State: "Checked" or "Unchecked" or "Indeterminate" } && node.Kind == "Checkbox")
        {
            result = result with { Properties = properties.SetItem("checked", new NodeBooleanValue(inspection.State == "Checked"))
                .SetItem("indeterminate", new NodeBooleanValue(inspection.State == "Indeterminate")) };
            origin?.Invoke("checked", new("inspectState", inspection.NodeId, inspection.Role, Detail: inspection.State));
            origin?.Invoke("indeterminate", new("inspectState", inspection.NodeId, inspection.Role, Detail: inspection.State));
        }
        if (manual is not null)
        {
            ControlTemplateAssignment Force(ControlTemplateAssignment assignment) => assignment.DefinitionId != manual.DefinitionId
                ? assignment : assignment with
                {
                    StateVariants = manual.VariantId is Guid variant ? [new(ControlVisualState.Default, variant)] : []
                };
            ControlTemplateUse ForceUse(ControlTemplateUse use) => use with { Assignment = Force(use.Assignment) };
            if (result.ControlTemplate is { } template)
                result = result with { ControlTemplate = template with
                {
                    Full = manual.Role is null or "Full" ? ForceUse(template.Full) : template.Full,
                    PartTemplates = template.PartTemplates.ToDictionary(p => p.Key,
                        p => manual.Role is null || manual.Role == p.Key ? ForceUse(p.Value) : p.Value, StringComparer.Ordinal)
                } };
            if (result.TabControl is { } header)
                result = result with { TabControl = header with
                {
                    HeaderTemplate = manual.Role is null or "Header" ? Force(header.HeaderTemplate) : header.HeaderTemplate,
                    Tabs = header.Tabs.Select((item,index) => item.HeaderTemplate is { } assignment &&
                        (manual.Role == "IndividualHeader" && (manual.TabId is Guid id ? ResolveTabId(runtimeNodeId,item.ContentNodeId) == id : index == 1) ||
                         manual.Role is null)
                        ? item with { HeaderTemplate = Force(assignment) } : item).ToArray()
                } };
            origin?.Invoke("controlTemplate", new("controlTemplateVariant", manual.DefinitionId, manual.Role,
                VariantId: manual.VariantId, Detail: manual.TabId?.ToString("D")));
        }
        return result;

        string BindingSourceDetails(BehaviorExpression expression, Guid occurrence)
        {
            var surface = runtimeSurfaceId ?? Guid.Empty;
            var details = new List<string>();
            foreach (var reference in BehaviorExpressions.Descendants(expression))
            {
                if (reference.BindingContextOwnerId is Guid contextOwner) details.Add($"bindingContext={contextOwner}");
                DataBinding? binding = reference switch
                {
                    BehaviorDatasetReference d => d.Binding,
                    BehaviorItemReference i => i.Binding,
                    BehaviorCollectionReference { Field: CollectionStateField.SelectedItem } s => s.SelectedItemBinding,
                    _ => null
                };
                if (binding is null) continue;
                details.Add("path=" + string.Join(".", binding.Path.Select(segment => segment switch
                {
                    DataProperty p => p.Name,
                    DataIndex i => $"[{i.Index}]",
                    _ => "?"
                })));
                if (reference is BehaviorCollectionReference selected)
                {
                    try
                    {
                        var (address, _) = CollectionTarget(current, selected.RepeaterId, surface, occurrence, false);
                        details.Add($"collection={address.NodeId}");
                        details.Add("itemKey=" + (current.CollectionSelections.GetValueOrDefault(address)?.SingleOrDefault() ?? "(none)"));
                    }
                    catch (BehaviorEvaluationException) { details.Add("collection=unavailable"); }
                }
                else if (reference is BehaviorItemReference item)
                    details.Add("itemKey=" + (item.ResolveItem(SurfaceItems(surface).GetValueOrDefault(occurrence))?.Key ?? "(none)"));
            }
            return details.Count == 0 ? "" : "; " + string.Join("; ", details);
        }

        static (Guid[] Variables, Guid[] References) ExpressionSources(BehaviorExpression expression)
        {
            var variables = new HashSet<Guid>();
            var references = new HashSet<Guid>();
            void Visit(BehaviorExpression current)
            {
                switch (current)
                {
                    case BehaviorVariableReference variable: variables.Add(variable.VariableId); break;
                    case BehaviorControlReference control: references.Add(control.NodeId); break;
                    case BehaviorDatasetReference dataset: references.Add(dataset.DatasetId); break;
                    case BehaviorCollectionReference collection: references.Add(collection.RepeaterId); break;
                    case BehaviorUnary unary: Visit(unary.Operand); break;
                    case BehaviorBinary binary: Visit(binary.Left); Visit(binary.Right); break;
                    case BehaviorIf conditional: Visit(conditional.Condition); Visit(conditional.Then); Visit(conditional.Else); break;
                }
            }
            Visit(expression);
            return (variables.Order().ToArray(), references.Order().ToArray());
        }
    }

    private PrototypeValue? EventValue(Snapshot state, Guid nodeId, PreviewEvent @event, Guid? owner) =>
        PrototypeBehavior.EventHasValue(@event) && definition.ValueKinds.ContainsKey(nodeId) && !definition.SensitiveTextInputs.Contains(nodeId)
            ? ControlValue(state, nodeId, owner) : null;

    private Snapshot AssignVariable(Snapshot state, Guid id, PrototypeValue value, Guid? owner, Guid origin)
    {
        var variable = Variable(id);
        var validated = variable.ValidateValue(value);
        if (variable.Scope == PrototypeVariableScope.Item)
        {
            var surface = owner ?? runtimeSurfaceId ?? Guid.Empty;
            var item = ContextFor(state, surface, origin);
            _ = variable.TypeForContext(item is not null);
            var key = new ItemVariableAddress(surface, item!.RepeaterId, item.Key, id);
            var locals = new Dictionary<ItemVariableAddress, ItemVariableEntry>(state.ItemVariables);
            if (validated == variable.InitialValue) locals.Remove(key);
            else locals[key] = new(validated, ItemPath(item));
            return state with { ItemVariables = locals };
        }
        var values = new Dictionary<Guid, PrototypeValue>(state.Variables) { [id] = validated };
        return state with { Variables = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PrototypeValue>(values) };
    }

    private IReadOnlyDictionary<Guid, T> StateView<T>(IReadOnlyDictionary<PreviewControlAddress, T> source)
    {
        if (runtimeSurfaceId is Guid scoped)
            return source.Where(p => p.Key.SurfaceId == scoped).ToDictionary(p => p.Key.NodeId, p => p.Value);
        // Preserve the legacy node-keyed view for base values and unambiguous overlays.
        // Never silently select one of several instances of an overlay.
        var result = source.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(p => p.Key.NodeId, p => p.Value);
        foreach (var pair in source.Where(p => p.Key.SurfaceId != Guid.Empty))
            if (SurfacesFor(current, pair.Key.NodeId, false).Take(2).Count() == 1)
                result.TryAdd(pair.Key.NodeId, pair.Value);
        return result;
    }
    public PreviewSelection Selection => current.Selection;
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, PreviewDemoValue?> TypedValues => StateView(current.Values);
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, string?> Values => new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string?>(
        TypedValues.ToDictionary(pair => pair.Key, pair => PreviewDemoValues.Serialize(pair.Value)));
    // A revision-pinned prototype session is not an authoring API. Never serialize
    // raw values of controls that can display as passwords in any effective variant.
    [System.Text.Json.Serialization.JsonPropertyName("values")]
    public IReadOnlyDictionary<Guid, string?> PublicValues => Values.ToDictionary(p => p.Key,
        p => IsSensitiveTextInput(p.Key) && p.Value is not null ? new string('•', p.Value.Length) : p.Value);
    public IReadOnlyList<Guid> RedactedValueIds => current.Values.Keys.Select(k => k.NodeId).Distinct().Where(IsSensitiveTextInput).ToArray();
    public bool IsSensitiveTextInput(Guid id) => definition.SensitiveTextInputs.Contains(id);
    // Keep the historical screen-ID stack on the wire until all clients migrate.
    public IReadOnlyList<Guid> Overlays => Array.AsReadOnly(current.OverlayInstances.Select(o => o.ScreenId).ToArray());
    public IReadOnlyList<PreviewOverlayInstance> OverlayInstances => current.OverlayInstances;
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, PreviewDisclosureState> DisclosureStates => StateView(current.DisclosureStates);
    public DateOnly PreviewToday => definition.PreviewToday;
    public PreviewDisclosureState DisclosureState(Guid nodeId) => DisclosureStates.GetValueOrDefault(nodeId) ?? new();
    public IReadOnlyList<Guid> InteractiveScreenIds => AvailableScreens(current).Distinct().ToArray();

    private static IEnumerable<Guid> AvailableScreens(Snapshot state)
    {
        foreach (var overlay in state.OverlayInstances.Reverse())
        {
            if (overlay.EffectiveConfiguration.Interactive) yield return overlay.ScreenId;
            if (overlay.EffectiveConfiguration.Modal) yield break;
        }
        yield return state.Selection.ScreenId;
    }

    private Guid? AvailableScreenFor(Snapshot state, Guid nodeId)
    {
        foreach (var screenId in AvailableScreens(state))
            if (definition.Screens.Single(s => s.Id == screenId).NodeIds.Contains(nodeId)) return screenId;
        return null;
    }

    public bool IsInteractiveNode(Guid nodeId) => AvailableScreenFor(current, nodeId) is not null;
    public bool IsNodeOnScreen(Guid screenId, Guid nodeId) =>
        definition.Screens.FirstOrDefault(s => s.Id == screenId)?.NodeIds.Contains(nodeId) == true;

    public bool IsKnownSurface(Guid surfaceId) => surfaceId == Guid.Empty || current.OverlayInstances.Any(o => o.Id == surfaceId);
    public bool IsNodeOnSurface(Guid surfaceId, Guid nodeId) => IsNodeOnSurface(current, surfaceId, nodeId);
    public bool IsInteractiveSurface(Guid surfaceId) => IsInteractiveSurface(current, surfaceId);

    private bool IsNodeOnSurface(Snapshot state, Guid surfaceId, Guid nodeId)
    {
        if (surfaceId != Guid.Empty)
        {
            var overlay = state.OverlayInstances.FirstOrDefault(o => o.Id == surfaceId);
            if (overlay?.ControlPopup is { } popup)
                return popup.OwnerNodeId == nodeId || popup.DynamicParts.Any(part => part.Id == nodeId) ||
                    popup.SecondaryDynamicParts.Any(part => part.Id == nodeId);
        }
        var screenId = surfaceId == Guid.Empty
            ? state.Selection.ScreenId
            : state.OverlayInstances.FirstOrDefault(o => o.Id == surfaceId)?.ScreenId;
        if (definition.SurfaceMembers.TryGetValue(surfaceId, out var surfaceMembers)) return surfaceMembers.Contains(nodeId);
        return screenId is Guid id && (definition.DefaultMembers.TryGetValue(id, out var defaultMembers)
            ? defaultMembers.Contains(nodeId) : IsNodeOnScreen(id, nodeId));
    }

    private static bool IsInteractiveSurface(Snapshot state, Guid surfaceId)
    {
        if (surfaceId == Guid.Empty) return !state.OverlayInstances.Any(o => o.EffectiveConfiguration.Modal);
        var stack = state.OverlayInstances.ToArray();
        var index = Array.FindIndex(stack, o => o.Id == surfaceId);
        if (index < 0 || !stack[index].EffectiveConfiguration.Interactive) return false;
        var modalIndex = Array.FindLastIndex(stack, o => o.EffectiveConfiguration.Modal);
        return index >= modalIndex;
    }

    private Guid? OwnerFor(Snapshot state, Guid nodeId, Guid? sourceSurfaceId = null)
    {
        if (sourceSurfaceId is Guid surfaceId)
        {
            if (!IsInteractiveSurface(state, surfaceId) || !IsNodeOnSurface(state, surfaceId, nodeId))
                throw new InvalidOperationException("The event source is not an interactive surface containing the node.");
            return surfaceId == Guid.Empty ? null : surfaceId;
        }
        var owner = Address(state, nodeId).SurfaceId;
        return owner == Guid.Empty ? null : owner;
    }
    public bool CanGoBack => history.Count > 0;
    public int HistoryDepth() => history.Count;
    public IReadOnlyDictionary<Guid, FigVam.Domain.Layout.PreviewScrollOffset> ScrollOffsetsForSurface(Guid? surfaceId = null) =>
        current.ScrollOffsets.Where(p => p.Key.SurfaceId == (surfaceId ?? runtimeSurfaceId ?? Guid.Empty)).ToDictionary(p => p.Key.NodeId, p => p.Value);
    public PreviewSession WithScrollOffset(Guid id, double x, double y, Guid? layoutSurfaceId = null)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new InvalidOperationException("Scroll offsets must be finite.");
        // The application validates materialized membership against the actual
        // layout; unlike disclosure values, scroll offsets belong to the popup itself.
        if (layoutSurfaceId is Guid surface && !IsInteractiveSurface(surface))
            throw new InvalidOperationException("The scroll surface is not interactive.");
        var address = layoutSurfaceId is Guid resolved ? new PreviewControlAddress(resolved, id) : Address(current, id);
        var offsets = new Dictionary<PreviewControlAddress, FigVam.Domain.Layout.PreviewScrollOffset>(current.ScrollOffsets);
        if (x == 0 && y == 0) offsets.Remove(address);
        else offsets[address] = new(x, y);
        if (offsets.Count > 128) throw new InvalidOperationException("Preview scroll state limit exceeded.");
        return new(definition, initial, current with { ScrollOffsets = offsets }, history, runtimeSurfaceId);
    }
    public IReadOnlyDictionary<string, double> SplitRatios => current.SplitRatios;
    public PreviewSelection InitialSelection() => initial.Selection;

    public IReadOnlySet<Guid> DependentScreenIds()
    {
        var screens = new HashSet<Guid>();
        var nodes = new HashSet<Guid>();
        foreach (var snapshot in history.Append(initial).Append(current))
        {
            screens.Add(snapshot.Selection.ScreenId);
            screens.UnionWith(snapshot.OverlayInstances.Select(o => o.ScreenId));
            nodes.UnionWith(snapshot.Values.Keys.Select(a => a.NodeId));
            nodes.UnionWith(snapshot.DisclosureStates.Keys.Select(a => a.NodeId));
            foreach (var key in snapshot.SplitRatios.Keys)
                screens.Add(Guid.Parse(key.Split(':', 3)[1]));
        }
        foreach (var screen in definition.Screens)
            if (screen.NodeIds.Any(nodes.Contains)) screens.Add(screen.Id);

        var scenarios = definition.Scenarios.ToLookup(scenario => scenario.ScreenId);
        var pending = new Queue<Guid>(screens);
        while (pending.TryDequeue(out var screen))
            foreach (var action in scenarios[screen].SelectMany(scenario => PrototypeBehavior.AllActions(scenario.Actions)))
            {
                var target = action switch
                {
                    Navigate navigation => navigation.ScreenId,
                    OpenOverlay overlay => overlay.ScreenId,
                    _ => Guid.Empty
                };
                if (target != Guid.Empty && screens.Add(target)) pending.Enqueue(target);
            }
        return screens;
    }

    public PreviewSession WithRevisionDefinition(PreviewSession replacement)
    {
        Snapshot Rebase(Snapshot snapshot) => snapshot with { Datasets = snapshot.Datasets.Rebase(replacement.definition.DatasetFixtures) };
        return new(replacement.definition with
        {
            SensitiveTextInputs = definition.SensitiveTextInputs.Concat(replacement.definition.SensitiveTextInputs).ToHashSet()
        }, Rebase(PruneRecords(initial, replacement.definition)), Rebase(PruneRecords(current, replacement.definition)),
            history.Select(snapshot => Rebase(snapshot.Selection.DatasetId == current.Selection.DatasetId
                ? PruneRecords(snapshot, replacement.definition) : TrackItemPaths(snapshot))).ToArray(), runtimeSurfaceId);
    }

    private static string SplitPrefix(Guid screen, Guid? variant, Guid surfaceId) =>
        $"split:{screen:D}:{(variant?.ToString("D") ?? "base")}:" + (surfaceId == Guid.Empty ? "" : $"{surfaceId:D}:");
    public IReadOnlyDictionary<Guid, double> SplitRatiosFor(Guid screen, Guid? variant)
    {
        var prefix = SplitPrefix(screen, variant, runtimeSurfaceId ?? Guid.Empty);
        return current.SplitRatios.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.TryParse(p.Key[prefix.Length..], out _))
            .ToDictionary(p => Guid.Parse(p.Key[prefix.Length..]), p => p.Value);
    }
    public PreviewSession WithSplitRatio(Guid id, double ratio)
    {
        if (id == Guid.Empty || !double.IsFinite(ratio) || ratio is < 0 or > 1)
            throw new InvalidOperationException("Split ratio must be finite and between zero and one.");
        var address = Address(current, id);
        var screen = address.SurfaceId == Guid.Empty ? current.Selection.ScreenId
            : current.OverlayInstances.Single(o => o.Id == address.SurfaceId).ScreenId;
        var variant = address.SurfaceId == Guid.Empty ? current.Selection.VariantId : null;
        var ratios = new Dictionary<string, double>(current.SplitRatios)
        {
            [SplitPrefix(screen, variant, address.SurfaceId) + id.ToString("D")] = ratio
        };
        if (ratios.Count > 64) throw new InvalidOperationException("Preview split state limit exceeded.");
        return new(definition, initial, current with
        {
            SplitRatios = new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(ratios)
        }, history, runtimeSurfaceId);
    }

    public static PreviewSession Start(PreviewDefinition definition)
    {
        var errors = PreviewValidator.Validate(definition);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message} ({e.ReferenceId})")));
        var copy = definition with
        {
            Screens = Array.AsReadOnly(definition.Screens.Select(s => s with { NodeIds = Array.AsReadOnly(s.NodeIds.ToArray()) }).ToArray()),
            Variants = Array.AsReadOnly(definition.Variants.ToArray()), DatasetIds = Array.AsReadOnly(definition.DatasetIds.ToArray()),
            Scenarios = Array.AsReadOnly(definition.Scenarios.Select(s => s with { Actions = PrototypeBehavior.FreezeActions(s.Actions) }).ToArray()),
            Variables = Array.AsReadOnly(definition.Variables.ToArray()),
            BlockedScenarioEvents = definition.BlockedScenarioEvents.ToHashSet(),
            DatasetFixtures = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(definition.DatasetFixtures)),
            ItemContexts = new Dictionary<Guid, RepeaterItemContext>(definition.ItemContexts),
            CollectionContexts = new Dictionary<PreviewControlAddress, RepeaterCollectionInfo>(definition.CollectionContexts),
            AuthoredCollectionViews = new Dictionary<Guid, CollectionView?>(definition.AuthoredCollectionViews),
            GroupContexts = new Dictionary<PreviewControlAddress, RepeaterGroupContext>(definition.GroupContexts),
            GroupSourceNodeIds = definition.GroupSourceNodeIds.ToHashSet(),
            GroupHeaderRepeaters = definition.GroupHeaderRepeaters.ToHashSet(),
            ItemSourceNodeIds = definition.ItemSourceNodeIds.ToHashSet(),
            BoundValues = definition.BoundValues.ToDictionary(p => p.Key, p => PrototypeBehavior.FreezeExpression(p.Value)),
            EditableBoundValueIds = definition.EditableBoundValueIds.ToHashSet(),
            DefaultCheckedBindings = definition.DefaultCheckedBindings.ToDictionary(p => p.Key, p => PrototypeBehavior.FreezeExpression(p.Value)),
            CheckedBindings = definition.CheckedBindings.ToDictionary(p => p.Key, p => PrototypeBehavior.FreezeExpression(p.Value)),
            IndeterminateBindings = definition.IndeterminateBindings.ToDictionary(p => p.Key, p => PrototypeBehavior.FreezeExpression(p.Value)),
            ControlReferenceScopes = definition.ControlReferenceScopes.ToDictionary(p => p.Key, p => (IReadOnlyDictionary<Guid, Guid>)new Dictionary<Guid, Guid>(p.Value)),
            ControlDefaults = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewDemoValue?>(new Dictionary<Guid, PreviewDemoValue?>(definition.ControlDefaults)),
            VariantControlDefaults = definition.VariantControlDefaults.ToDictionary(p => p.Key,
                p => (IReadOnlyDictionary<Guid, PreviewDemoValue?>)new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewDemoValue?>(new Dictionary<Guid, PreviewDemoValue?>(p.Value))),
            TabDefaults = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, Guid?>(new Dictionary<Guid, Guid?>(definition.TabDefaults)),
            TabAncestors = definition.TabAncestors.ToDictionary(p => p.Key, p => (IReadOnlyList<TabContentAncestor>)p.Value.ToArray()),
            TabAliases = definition.TabAliases.ToDictionary(p => p.Key, p => (IReadOnlyDictionary<Guid, Guid>)new Dictionary<Guid, Guid>(p.Value)),
            SourceNodeIds = new Dictionary<Guid, Guid>(definition.SourceNodeIds),
            SensitiveTextInputs = definition.SensitiveTextInputs.ToHashSet(),
            TextInputIds = definition.TextInputIds.ToHashSet(),
            ValueKinds = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueKind>(
                new Dictionary<Guid, PreviewValueKind>(definition.ValueKinds)),
            ValueConstraints = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueConstraint>(
                new Dictionary<Guid, PreviewValueConstraint>(definition.ValueConstraints)),
            VariantValueConstraints = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>>(
                definition.VariantValueConstraints.ToDictionary(pair => pair.Key,
                    pair => (IReadOnlyDictionary<Guid, PreviewValueConstraint>)
                        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueConstraint>(
                            new Dictionary<Guid, PreviewValueConstraint>(pair.Value)))),
            RadioGroups = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(
                new Dictionary<Guid, string>(definition.RadioGroups)),
            VariantRadioGroups = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, string>>(
                definition.VariantRadioGroups.ToDictionary(pair => pair.Key,
                    pair => (IReadOnlyDictionary<Guid, string>)
                        new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(
                            new Dictionary<Guid, string>(pair.Value))))
        };
        var start = new Snapshot(copy.InitialSelection, EmptyValues(), Array.AsReadOnly(Array.Empty<PreviewOverlayInstance>()))
        {
            Datasets = new(copy.DatasetFixtures),
            Variables = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PrototypeValue>(
                copy.Variables.Where(v => v.Scope == PrototypeVariableScope.Global).ToDictionary(v => v.Id, v => v.InitialValue))
        };
        copy = copy with { CollectionStamp = new(start.Selection.DatasetId, start.Selection.Theme, start.CollectionViews, start.Variables, []) { Datasets = start.Datasets } };
        return new(copy, start, start, []);
    }
    // Presentation axes are not navigation events. Apply them to all retained
    // snapshots so Back and Reset do not undo a viewport resize or theme switch.
    public PreviewSession WithPresentation(TokenTheme theme, PreviewViewport viewport)
    {
        if (!Enum.IsDefined(theme) || viewport is null || !double.IsFinite(viewport.Width) ||
            !double.IsFinite(viewport.Height) || viewport.Width <= 0 || viewport.Height <= 0)
            throw new InvalidOperationException("Invalid preview presentation.");
        Snapshot Update(Snapshot snapshot) => snapshot with
        { Selection = snapshot.Selection with { Theme = theme, Viewport = viewport } };
        return new(definition, Update(initial), Update(current), history.Select(Update).ToArray(), runtimeSurfaceId);
    }
    public PreviewSession Select(PreviewSelection selection)
    {
        var errors = PreviewValidator.Validate(definition with { InitialSelection = selection });
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}")));
        var changedScreen = selection.ScreenId != current.Selection.ScreenId;
        return Commit(ClearSelectedItemDrafts(current, current with
        {
            Selection = selection,
            OverlayInstances = changedScreen ? Array.AsReadOnly(Array.Empty<PreviewOverlayInstance>()) : current.OverlayInstances,
            CapturedItems = changedScreen ? new Dictionary<Guid, RepeaterItemContext>() : current.CapturedItems,
            Values = changedScreen ? BaseValues(current.Values) : current.Values,
            ItemStatePaths = changedScreen ? current.ItemStatePaths.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.ItemStatePaths,
            ItemVariables = changedScreen ? current.ItemVariables.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.ItemVariables,
            CollectionViews = changedScreen ? current.CollectionViews.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.CollectionViews,
            CollectionSelections = changedScreen ? current.CollectionSelections.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.CollectionSelections,
            ScrollOffsets = changedScreen ? current.ScrollOffsets.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary() : current.ScrollOffsets,
            SplitRatios = changedScreen ? BaseSplitRatios(current.SplitRatios) : current.SplitRatios,
            DisclosureStates = changedScreen ? EmptyDisclosureStates() : current.DisclosureStates
        }));
    }
    public bool IsTabControl(Guid nodeId) => definition.TabDefaults.ContainsKey(nodeId);
    public Guid ResolveTabId(Guid nodeId, Guid tabId) => definition.TabAliases.GetValueOrDefault(nodeId)?.GetValueOrDefault(tabId, tabId) ?? tabId;
    public Guid SourceNodeId(Guid nodeId) => definition.SourceNodeIds.GetValueOrDefault(nodeId, nodeId);
    public IReadOnlyDictionary<Guid, Guid?> TabSelections() => TypedValues.Where(p => IsTabControl(p.Key))
        .ToDictionary(p => p.Key, p => p.Value is PreviewOptionValue option && Guid.TryParse(option.Id, out var id) ? (Guid?)id : null);

    public IReadOnlyDictionary<Guid, string?> TextInputValues() => PublicValues
        .Where(p => definition.TextInputIds.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);

    public bool IsBoundCheckbox(Guid nodeId) => definition.CheckedBindings.ContainsKey(nodeId) || definition.IndeterminateBindings.ContainsKey(nodeId);

    public IReadOnlyDictionary<Guid, string?> ToggleValues() => TypedValues
        .Where(p => !IsBoundCheckbox(p.Key) && p.Value is (PreviewBooleanValue or PreviewCheckboxValue))
        .ToDictionary(p => p.Key, p => PreviewDemoValues.Serialize(p.Value));

    public IReadOnlyDictionary<Guid, double> NumericValues() => TypedValues
        .Where(p => p.Value is PreviewNumberValue)
        .ToDictionary(p => p.Key, p => ((PreviewNumberValue)p.Value!).Value);

    private bool VisibleInTabs(Guid nodeId, Guid surfaceId) => !definition.TabAncestors.TryGetValue(nodeId, out var ancestors) || ancestors.All(a =>
        (current.Values.TryGetValue(new(surfaceId, a.ControlId), out var selected) ? PreviewDemoValues.Serialize(selected) : definition.TabDefaults.GetValueOrDefault(a.ControlId)?.ToString("D")) == a.TabId.ToString("D"));

    public IReadOnlyList<PreviewScenarioEvent> ScenarioEvents() =>
        definition.Scenarios.Select(s => (s.NodeId, s.Event)).Concat(definition.BlockedScenarioEvents)
            .Distinct().Select(e => new PreviewScenarioEvent(e.NodeId, e.Event,
                definition.BlockedScenarioEvents.Contains(e) ? "PLAYGROUND_EXTERNAL_ACTION" : null)).ToArray();

    public IReadOnlyList<PreviewScenario> MatchingScenarios(Guid nodeId, PreviewEvent @event, Guid? sourceSurfaceId = null)
    {
        if (!Enum.IsDefined(@event)) throw new ArgumentOutOfRangeException(nameof(@event));
        var address = Address(current, nodeId, sourceSurfaceId);
        var screenId = address.SurfaceId == Guid.Empty ? current.Selection.ScreenId
            : current.OverlayInstances.Single(o => o.Id == address.SurfaceId).ScreenId;
        if (!VisibleInTabs(nodeId, address.SurfaceId)) throw new InvalidOperationException("Event node is not in active tab content on an interactive surface.");
        var screen = definition.Screens.Single(s => s.Id == screenId);
        if (definition.BlockedScenarioEvents.Contains((nodeId, @event)))
            throw new BehaviorEvaluationException("PLAYGROUND_EXTERNAL_ACTION",
                "The event contains an action or reference outside the supported Playground scope.", nodeId);
        return definition.Scenarios.Where(s => s.ScreenId == screen.Id && s.NodeId == nodeId && s.Event == @event).ToArray();
    }

    // Demonstration input is ephemeral and does not add a navigation-history entry.
    public PreviewSession WithInput(Guid nodeId, string? value, Guid? sourceSurfaceId = null)
    {
        var address = Address(current, nodeId, sourceSurfaceId);
        if (!VisibleInTabs(nodeId, address.SurfaceId))
            throw new InvalidOperationException("Input node is not on the active screen.");
        if (IsBoundCheckbox(nodeId)) throw new InvalidOperationException("A bound checkbox is controlled by its prototype binding.");
        if (value?.Length > 4096) throw new InvalidOperationException("Demo values are limited to 4096 characters.");
        var next = SetDemoValue(current, address, ParseDemoValue(current, nodeId, value, address.SurfaceId));
        return new(definition, initial, next, history, runtimeSurfaceId);
    }

    // A Playground runtime override is not an authored interaction or a new history entry.
    public PreviewSession WithGlobalVariable(Guid id, PrototypeValue value)
    {
        if (Variable(id).Scope == PrototypeVariableScope.Item)
            throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_SCOPE", "Item variables require a collection occurrence.");
        return new(definition, initial, AssignVariable(current, id, value, null, Guid.Empty), history, runtimeSurfaceId);
    }

    public PreviewSession WithItemVariable(Guid id, PrototypeValue value, PreviewCollectionAddress target, Guid surfaceId)
    {
        if (Variable(id).Scope != PrototypeVariableScope.Item)
            throw new BehaviorEvaluationException("BEHAVIOR_VARIABLE_SCOPE", "A collection address requires an item-scoped variable.");
        var node = ResolveCollectionNode(target, surfaceId);
        _ = Address(current, node, surfaceId);
        if (!VisibleInTabs(node, surfaceId) ||
            ContextFor(current, surfaceId, node) is not { } item ||
            item.RepeaterId != target.RepeaterId || item.Key != target.ItemKey)
            throw new BehaviorEvaluationException("BEHAVIOR_ITEM_CONTEXT", "The target record occurrence is unavailable.");
        return new(definition, initial, AssignVariable(current, id, value, surfaceId, node), history, runtimeSurfaceId);
    }

    public PreviewSession WithInspectionControl(ControlPartStateOverride inspection)
    {
        var address = Address(current, inspection.NodeId, inspection.SurfaceId);
        return new(definition, initial, current with { InspectionControl = inspection with { SurfaceId = address.SurfaceId } }, history, runtimeSurfaceId);
    }

    public PreviewSession WithInspectionVariant(Guid anchorId, Guid definitionId, string? role, Guid? tabId, Guid? variantId)
        => new(definition, initial, current with { ManualVariant = new(anchorId, definitionId, role, tabId, variantId) }, history, runtimeSurfaceId);

    public PreviewSession WithNumericInput(Guid nodeId, double value)
    {
        if (definition.ValueKinds.GetValueOrDefault(nodeId) != PreviewValueKind.Number || !double.IsFinite(value))
            throw new InvalidOperationException("The input target must accept a finite number.");
        return WithInput(nodeId, PreviewDemoValues.Serialize(new PreviewNumberValue(value)));
    }

    public PreviewSession WithDisclosureState(Guid nodeId, PreviewDisclosureState state)
    {
        var address = Address(current, nodeId);
        if (nodeId == Guid.Empty || state is null ||
            current.DisclosureStates.Count >= 128 && !current.DisclosureStates.ContainsKey(address))
            throw new InvalidOperationException("Disclosure state requires an available control within the Preview state budget.");
        var states = new Dictionary<PreviewControlAddress, PreviewDisclosureState>(current.DisclosureStates) { [address] = state };
        return new(definition, initial, current with
        {
            DisclosureStates = new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(states)
        }, history, runtimeSurfaceId);
    }

    public PreviewSession OpenControlPopup(Guid nodeId, string kind, string popupRole, string dynamicRole,
        Guid contentRootNodeId, IReadOnlyList<PreviewDynamicPart> dynamicParts, OverlayConfiguration configuration, Guid? sourceSurfaceId = null,
        string? secondaryDynamicRole = null, IReadOnlyList<PreviewDynamicPart>? secondaryDynamicParts = null)
    {
        if (nodeId == Guid.Empty || string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(popupRole) ||
            string.IsNullOrWhiteSpace(dynamicRole) || contentRootNodeId == Guid.Empty || dynamicParts is null ||
            dynamicParts.Count > 512 || dynamicParts.Any(part => part is null || part.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(part.Key) || part.Key.Length > 256 || part.Value is null || part.Value.Length > 1024 ||
                part.Label is null || part.Label.Length > 1024) ||
            dynamicParts.Select(part => part.Id).Distinct().Count() != dynamicParts.Count ||
            dynamicParts.Select(part => part.Key).Distinct(StringComparer.Ordinal).Count() != dynamicParts.Count ||
            secondaryDynamicRole is not null && string.IsNullOrWhiteSpace(secondaryDynamicRole) ||
            (secondaryDynamicRole is null) != (secondaryDynamicParts is null || secondaryDynamicParts.Count == 0) ||
            secondaryDynamicParts is not null && secondaryDynamicParts.Count > 128 ||
            secondaryDynamicParts?.Any(part => part is null || part.Id == Guid.Empty || string.IsNullOrWhiteSpace(part.Key) ||
                part.Key.Length > 256 || part.Value is null || part.Value.Length > 1024 || part.Label is null || part.Label.Length > 1024) == true ||
            secondaryDynamicParts is not null && secondaryDynamicParts.Select(part => part.Id).Distinct().Count() != secondaryDynamicParts.Count)
            throw new InvalidOperationException("Invalid control popup content.");
        if (configuration.ValidationError() is { } error) throw new InvalidOperationException(error);
        var screenId = AvailableScreenFor(current, nodeId)
            ?? throw new InvalidOperationException("Popup owner is not on an interactive surface.");
        var address = Address(current, nodeId, sourceSurfaceId);
        var requestedState = current.DisclosureStates.GetValueOrDefault(address) ?? new PreviewDisclosureState();
        Guid? parent = address.SurfaceId == Guid.Empty ? null : address.SurfaceId;
        var existing = current.OverlayInstances.LastOrDefault(o => o.ParentId == parent && o.ControlPopup?.OwnerNodeId == nodeId);
        var next = current;
        var siblings = next.OverlayInstances.Where(o => o.ControlPopup is not null &&
            o.ParentId == parent && o.ControlPopup.OwnerNodeId != nodeId).Select(o => o.Id).ToArray();
        foreach (var sibling in siblings) next = RemoveSurface(next, sibling);
        existing = next.OverlayInstances.LastOrDefault(o => o.ParentId == parent && o.ControlPopup?.OwnerNodeId == nodeId);
        if (existing is null && next.OverlayInstances.Count >= MaxOpenOverlays)
            throw new InvalidOperationException("Preview overlay limit exceeded.");
        var content = new PreviewControlPopupContent(nodeId, kind, popupRole, dynamicRole, contentRootNodeId, Array.AsReadOnly(dynamicParts.ToArray()))
        {
            SecondaryDynamicRole = secondaryDynamicRole,
            SecondaryDynamicParts = Array.AsReadOnly((secondaryDynamicParts ?? []).ToArray())
        };
        var instance = new PreviewOverlayInstance(existing?.Id ?? Guid.NewGuid(), screenId, parent, nodeId, nodeId, configuration)
        {
            ControlPopup = content
        };
        var overlays = Array.AsReadOnly(existing is null
            ? next.OverlayInstances.Append(instance).ToArray()
            : next.OverlayInstances.Select(overlay => overlay.Id == existing.Id ? instance : overlay).ToArray());
        var states = new Dictionary<PreviewControlAddress, PreviewDisclosureState>(next.DisclosureStates)
        {
            [address] = requestedState with { Expanded = true }
        };
        return new(definition, initial, next with
        {
            OverlayInstances = overlays,
            DisclosureStates = new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(states)
        }, history, runtimeSurfaceId);
    }

    public PreviewSession CloseControlPopup(Guid nodeId)
    {
        // A selection action may have navigated away or closed the owner before
        // the disclosure interaction performs its final cleanup.
        var address = runtimeSurfaceId is Guid scoped
            ? new PreviewControlAddress(scoped, nodeId) : Address(current, nodeId);
        Guid? parent = address.SurfaceId == Guid.Empty ? null : address.SurfaceId;
        var matching = current.OverlayInstances.Where(o => o.ParentId == parent && o.ControlPopup?.OwnerNodeId == nodeId).Select(o => o.Id).ToArray();
        if (matching.Length == 0 && !current.DisclosureStates.ContainsKey(address)) return this;
        var next = current;
        foreach (var id in matching) next = RemoveSurface(next, id);
        var states = new Dictionary<PreviewControlAddress, PreviewDisclosureState>(next.DisclosureStates);
        states.Remove(address);
        next = next with { DisclosureStates = new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(states) };
        return new(definition, initial, next, history, runtimeSurfaceId);
    }

    // A real tab selection is one typed session event. Re-selecting the active tab
    // must not run Change again. Programmatic SetDemoValue does not recursively dispatch events.
    public PreviewSession SelectTab(Guid nodeId, Guid tabId, Guid? sourceSurfaceId = null)
    {
        if (!definition.TabDefaults.TryGetValue(nodeId, out var initialTab))
            throw new InvalidOperationException("The selection target is not a TabControl.");
        var value = (definition.TabAliases.GetValueOrDefault(nodeId)?.GetValueOrDefault(tabId, tabId) ?? tabId).ToString("D");
        var address = Address(current, nodeId, sourceSurfaceId);
        var next = WithInput(nodeId, value, sourceSurfaceId).current;
        var previous = current.Values.TryGetValue(address, out var stored)
            ? PreviewDemoValues.Serialize(stored) : initialTab?.ToString("D");
        if (previous == value) return this;
        var owner = OwnerFor(current, nodeId, sourceSurfaceId);
        var eventValue = EventValue(next, nodeId, PreviewEvent.Change, owner);
        var trace = new List<PreviewBehaviorActionTrace>();
        foreach (var scenario in MatchingScenarios(nodeId, PreviewEvent.Change, sourceSurfaceId))
        {
            TraceInteractionPoint(scenario, nodeId, trace);
            next = ApplyActions(next, scenario.Actions, nodeId, owner, eventValue, null, null, trace);
        }
        return Commit(next with { ActionTrace = trace.AsReadOnly() });
    }

    public PreviewSession Trigger(Guid nodeId, PreviewEvent @event, double? pointX = null, double? pointY = null, Guid? sourceSurfaceId = null, PrototypeValue? inputEventValue = null)
    {
        if ((pointX is not null || pointY is not null) &&
            (@event != PreviewEvent.ContextMenu || pointX is not double x || !double.IsFinite(x) || pointY is not double y || !double.IsFinite(y)))
            throw new InvalidOperationException("ContextMenu requires a finite coordinate pair.");
        if (@event == PreviewEvent.Change && IsTabControl(nodeId))
            throw new InvalidOperationException("Tab Change requires an enabled tab ID.");
        var scenarios = MatchingScenarios(nodeId, @event, sourceSurfaceId);
        var dismiss = @event == PreviewEvent.Leave ? current.OverlayInstances
            .Where(o => o.AnchorNodeId == nodeId && o.EffectiveConfiguration.DismissOnAnchorLeave &&
                (sourceSurfaceId is null || o.ParentId == (sourceSurfaceId == Guid.Empty ? null : sourceSurfaceId)))
            .Select(o => o.Id).ToArray() : [];
        if (scenarios.Count == 0 && dismiss.Length == 0) return this;
        var next = current;
        var owner = OwnerFor(current, nodeId, sourceSurfaceId);
        var eventValue = inputEventValue ?? EventValue(current, nodeId, @event, owner);
        var trace = new List<PreviewBehaviorActionTrace>();
        foreach (var scenario in scenarios)
        {
            TraceInteractionPoint(scenario, nodeId, trace);
            next = ApplyActions(next, scenario.Actions, nodeId, owner, eventValue, pointX, pointY, trace);
        }
        foreach (var id in dismiss)
            if (next.OverlayInstances.Any(o => o.Id == id)) next = RemoveSurface(next, id);
        return Commit(next with { ActionTrace = trace.AsReadOnly() });
    }
    private static void TraceInteractionPoint(PreviewScenario scenario, Guid nodeId, List<PreviewBehaviorActionTrace> trace)
    {
        if (scenario.InteractionPointId is Guid point)
            trace.Add(new("interactionPoint") { InteractionPointId = point, SourceNodeId = nodeId,
                ConsumerNodeId = scenario.RuntimeConsumerNodeId, ScenarioId = scenario.AuthoredScenarioId ?? scenario.Id });
    }

    public PreviewSession Back() => history.Count == 0 ? this : new(definition, initial, history[^1], history.Take(history.Count - 1).ToArray(), runtimeSurfaceId);
    public PreviewSession Reset() => new(definition, initial, initial, [], runtimeSurfaceId);
    public PreviewSession RestartFlow() => Reset();
    // Bound the retained demonstration Back history independently of interaction count.
    private const int MaxBackEntries = 256;
    public const int MaxOpenOverlays = 32;
    private PreviewSession Commit(Snapshot next)
    {
        // Bound retained changed fixture strings, including snapshots used by Back.
        const long maxHistoryBytes = 32L * 1024 * 1024;
        var retained = new HashSet<string>(ReferenceEqualityComparer.Instance);
        long bytes = 0;
        void Charge(Snapshot snapshot)
        {
            foreach (var fixture in snapshot.Datasets.ChangedFixtures.Values)
                if (retained.Add(fixture)) bytes += 2L * fixture.Length;
        }
        Charge(next);
        var entries = new List<Snapshot>();
        foreach (var snapshot in history.Append(current).Reverse().Take(MaxBackEntries))
        {
            Charge(snapshot);
            if (bytes > maxHistoryBytes) break;
            entries.Add(snapshot);
        }
        entries.Reverse();
        return new(definition, initial, next, entries, runtimeSurfaceId);
    }
    private Snapshot ApplyActions(Snapshot state, IReadOnlyList<PreviewAction> actions, Guid triggerNodeId,
        Guid? ownerId, PrototypeValue? eventValue, double? pointX, double? pointY, List<PreviewBehaviorActionTrace> trace)
    {
        foreach (var original in actions)
        {
            // Nested actions and actions after a conditional navigation must
            // resolve a component-local target at the actual runtime occurrence.
            var action = original;
            var surface = ownerId ?? Guid.Empty;
            if (original is SetDemoValue value &&
                definition.ControlReferenceScopes.TryGetValue(triggerNodeId, out var scope) &&
                scope.TryGetValue(value.NodeId, out var occurrence) &&
                IsInteractiveSurface(state, surface) && IsNodeOnSurface(state, surface, occurrence))
                action = value with { NodeId = occurrence };
            if (original is ResetControlValue resetControl &&
                definition.ControlReferenceScopes.TryGetValue(triggerNodeId, out var resetScope) &&
                resetScope.TryGetValue(resetControl.NodeId, out var resetOccurrence) &&
                IsInteractiveSurface(state, surface) && IsNodeOnSurface(state, surface, resetOccurrence))
                action = resetControl with { NodeId = resetOccurrence };
            if (trace.Count >= 128)
                throw new BehaviorEvaluationException("BEHAVIOR_ACTION_LIMIT", "Interaction exceeds its action budget.");
            ValidateAction(state, action, ownerId);
            if (action is CollectionAction { IsMutation: true } mutation)
            {
                state = ApplyDatasetAction(state, mutation, triggerNodeId, ownerId, eventValue, trace);
                continue;
            }
            if (action is ConditionalAction conditional)
            {
                var condition = Evaluate(state, conditional.Condition, ownerId, eventValue, triggerNodeId).RequireBoolean();
                trace.Add(new("if", Branch: condition ? "Then" : "Else"));
                state = ApplyActions(state, condition ? conditional.ThenActions : conditional.ElseActions,
                    triggerNodeId, ownerId, eventValue, pointX, pointY, trace);
            }
            else
            {
                if (action is not CollectionAction) trace.Add(action switch
                {
                    SetVariable set => new("setVariable", set.VariableId),
                    ResetVariable reset => new("resetVariable", reset.VariableId),
                    SetDemoValue set => new("setDemoValue") { SourceNodeId = set.NodeId, SurfaceId = ActionAddress(state, set.NodeId, ownerId).SurfaceId },
                    ResetControlValue reset => new("resetControlValue") { SourceNodeId = reset.NodeId, SurfaceId = ActionAddress(state, reset.NodeId, ownerId).SurfaceId },
                    _ => new(char.ToLowerInvariant(action.GetType().Name[0]) + action.GetType().Name[1..])
                });
                state = action switch
                {
                    SetVariable set => AssignVariable(state, set.VariableId, Evaluate(state, set.Expression, ownerId, eventValue, triggerNodeId), ownerId, triggerNodeId),
                    ResetVariable reset => AssignVariable(state, reset.VariableId, Variable(reset.VariableId).InitialValue, ownerId, triggerNodeId),
                    CollectionAction collection => ApplyCollectionAction(state, collection, triggerNodeId, ownerId, eventValue, trace),
                    SetDemoValue { Expression: { } expression } set => ApplyComputedControlValue(state, set, expression, triggerNodeId, ownerId, eventValue),
                    _ => Apply(state, action, triggerNodeId, ownerId, pointX, pointY)
                };
            }
        }
        return state;
    }

    private Snapshot ApplyComputedControlValue(Snapshot state, SetDemoValue action, BehaviorExpression expression,
        Guid origin, Guid? owner, PrototypeValue? eventValue)
    {
        var value = Evaluate(state, expression, owner, eventValue, origin);
        if (!definition.ValueKinds.TryGetValue(action.NodeId, out var kind) || definition.SensitiveTextInputs.Contains(action.NodeId))
            throw new BehaviorEvaluationException("BEHAVIOR_CONTROL_UNAVAILABLE", "The target control does not expose a writable value.");
        PrototypeBehavior.RequireType(value.Type, PrototypeBehavior.ControlType(kind));
        var serialized = value.IsNull ? null : value.Type switch
        {
            PrototypeValueType.String => value.String,
            PrototypeValueType.Boolean => value.Boolean == true ? "true" : "false",
            PrototypeValueType.Number => value.Number!.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new BehaviorEvaluationException("BEHAVIOR_TYPE_MISMATCH", "Unsupported control value.")
        };
        var address = ActionAddress(state, action.NodeId, owner);
        return SetDemoValue(state, address, ParseDemoValue(state, action.NodeId, serialized, address.SurfaceId));
    }

    private Snapshot Apply(Snapshot state, PreviewAction action, Guid triggerNodeId, Guid? ownerId, double? pointX = null, double? pointY = null) => action switch
    {
        Navigate a => state with
        {
            Selection = state.Selection with { ScreenId = a.ScreenId, VariantId = a.ScreenId == state.Selection.ScreenId ? state.Selection.VariantId : null },
            OverlayInstances = Array.AsReadOnly(Array.Empty<PreviewOverlayInstance>()),
            CapturedItems = new Dictionary<Guid, RepeaterItemContext>(),
            Values = BaseValues(state.Values),
            ItemStatePaths = state.ItemStatePaths.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
            ItemVariables = state.ItemVariables.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
            CollectionViews = state.CollectionViews.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
            CollectionSelections = state.CollectionSelections.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
            CollapsedGroups = state.CollapsedGroups.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
            ScrollOffsets = state.ScrollOffsets.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(),
            SplitRatios = BaseSplitRatios(state.SplitRatios),
            DisclosureStates = EmptyDisclosureStates()
        },
        ShowVariant a => state with { Selection = state.Selection with { VariantId = a.VariantId } },
        SetDemoValue a => SetDemoValue(state, ActionAddress(state, a.NodeId, ownerId), ParseDemoValue(state, a.NodeId, a.Value, ActionAddress(state, a.NodeId, ownerId).SurfaceId)),
        ResetControlValue a => RemoveControlValue(state, ActionAddress(state, a.NodeId, ownerId)),
        SelectDataset a => ClearSelectedItemDrafts(state, state with { Selection = state.Selection with { DatasetId = a.DatasetId } }),
        OpenOverlay a => OpenSurface(state, a, triggerNodeId, ownerId, pointX, pointY),
        CloseOverlay => state.OverlayInstances.Count == 0 || ownerId is Guid closedOwner && !state.OverlayInstances.Any(o => o.Id == closedOwner) ? state : RemoveSurface(state,
            ownerId is Guid owner && state.OverlayInstances.Any(o => o.Id == owner && o.Configuration is not null)
                ? owner : state.OverlayInstances[^1].Id),
        ResetPreview => initial,
        _ => throw new InvalidOperationException("Unsupported action.")
    };
    private Snapshot OpenSurface(Snapshot state, OpenOverlay action, Guid triggerNodeId, Guid? ownerId, double? pointX, double? pointY)
    {
        if (state.OverlayInstances.Count >= MaxOpenOverlays)
            throw new InvalidOperationException("Preview overlay limit exceeded.");
        if (action.Configuration?.ValidationError() is { } error)
            throw new InvalidOperationException(error);
        var parent = action.Configuration is null ? state.OverlayInstances.LastOrDefault()?.Id : ownerId;
        if (parent is Guid id && !state.OverlayInstances.Any(o => o.Id == id)) parent = null;
        var anchor = action.Configuration?.PlacementMode == OverlayPlacementMode.Anchor
            ? action.Configuration.AnchorNodeId ?? triggerNodeId : (Guid?)null;
        if (anchor is Guid anchorId && AvailableScreenFor(state, anchorId) is null)
            throw new InvalidOperationException("Overlay anchor is not on an interactive surface.");
        var configuration = action.Configuration;
        if (configuration is { UseEventPoint: true })
        {
            if (pointX is not double x || !double.IsFinite(x) || pointY is not double y || !double.IsFinite(y))
                throw new InvalidOperationException("ContextMenu opening requires viewport coordinates.");
            configuration = configuration with { UseEventPoint = false, PointX = x, PointY = y };
        }
        var instance = new PreviewOverlayInstance(Guid.NewGuid(), action.ScreenId, parent, triggerNodeId, anchor, configuration);
        var captured = new Dictionary<Guid, RepeaterItemContext>(state.CapturedItems);
        if (ContextFor(state, ownerId ?? Guid.Empty, triggerNodeId) is { RuntimeAddress: not null } item)
            captured[instance.Id] = item;
        return state with { OverlayInstances = Array.AsReadOnly(state.OverlayInstances.Append(instance).ToArray()), CapturedItems = captured };
    }

    private static Snapshot RemoveSurface(Snapshot state, Guid id)
    {
        var removed = new HashSet<Guid> { id };
        foreach (var overlay in state.OverlayInstances)
            if (overlay.ParentId is Guid parent && removed.Contains(parent)) removed.Add(overlay.Id);
        var states = state.DisclosureStates.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(p => p.Key, p => p.Value);
        foreach (var overlay in state.OverlayInstances.Where(o => removed.Contains(o.Id) && o.ControlPopup is not null))
            if (overlay.ControlPopup is { } popup)
                states.Remove(new(overlay.ParentId ?? Guid.Empty, popup.OwnerNodeId));
        return state with
        {
            OverlayInstances = Array.AsReadOnly(state.OverlayInstances.Where(o => !removed.Contains(o.Id)).ToArray()),
            CapturedItems = state.CapturedItems.Where(p => !removed.Contains(p.Key)).ToDictionary(),
            Values = state.Values.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(p => p.Key, p => p.Value),
            ItemStatePaths = state.ItemStatePaths.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            ItemVariables = state.ItemVariables.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            CollectionViews = state.CollectionViews.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            CollectionSelections = state.CollectionSelections.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            CollapsedGroups = state.CollapsedGroups.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            ScrollOffsets = state.ScrollOffsets.Where(p => !removed.Contains(p.Key.SurfaceId)).ToDictionary(),
            SplitRatios = state.SplitRatios.Where(p => p.Key.Split(':') is not { Length: 5 } parts ||
                !Guid.TryParse(parts[3], out var surfaceId) || !removed.Contains(surfaceId)).ToDictionary(p => p.Key, p => p.Value),
            DisclosureStates = new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(states)
        };
    }

    public PreviewSession CloseOverlayInstance(Guid id) =>
        current.OverlayInstances.Any(o => o.Id == id) ? Commit(RemoveSurface(current, id)) : this;

    public (PreviewSession Session, bool PassThrough) DismissOverlayOnOutsideClick(Guid? targetNodeId, Guid? targetSurfaceId = null)
    {
        foreach (var overlay in current.OverlayInstances.Reverse())
        {
            var configuration = overlay.EffectiveConfiguration;
            if (!configuration.Interactive) continue;
            if (targetNodeId is Guid target &&
                (targetSurfaceId is Guid insideSurfaceId
                    ? insideSurfaceId == overlay.Id && IsNodeOnSurface(current, insideSurfaceId, target) ||
                        overlay.ControlPopup?.OwnerNodeId == target &&
                        StateSurface(current, insideSurfaceId) == (overlay.ParentId ?? Guid.Empty)
                    : overlay.ControlPopup is { } popup
                        ? popup.OwnerNodeId == target || popup.DynamicParts.Any(part => part.Id == target) ||
                            popup.SecondaryDynamicParts.Any(part => part.Id == target)
                        : definition.Screens.Single(s => s.Id == overlay.ScreenId).NodeIds.Contains(target)))
                return (this, false);
            var canPassThrough = targetNodeId is Guid passThroughNode &&
                (targetSurfaceId is Guid passThroughSurfaceId ? IsInteractiveSurface(current, passThroughSurfaceId) : IsInteractiveNode(passThroughNode));
            return configuration.OutsideClickPolicy switch
            {
                OverlayOutsideClickPolicy.DismissAndConsume => (CloseOverlayInstance(overlay.Id), false),
                OverlayOutsideClickPolicy.DismissAndPassThrough => (CloseOverlayInstance(overlay.Id), canPassThrough),
                _ => (this, false)
            };
        }
        return (this, false);
    }

    public PreviewSession WithoutOverlayInstances(IEnumerable<Guid> ids)
    {
        var next = current;
        foreach (var id in ids)
            if (next.OverlayInstances.Any(o => o.Id == id)) next = RemoveSurface(next, id);
        return ReferenceEquals(next, current) ? this : new(definition, initial, next, history, runtimeSurfaceId);
    }

    public PreviewSession DismissOverlayOnEscape()
    {
        foreach (var overlay in current.OverlayInstances.Reverse())
        {
            var configuration = overlay.EffectiveConfiguration;
            if (!configuration.Interactive) continue;
            // Escape belongs to the top interactive surface. An opt-out must not
            // accidentally dismiss a modal parent underneath it.
            return configuration.DismissOnEscape ? CloseOverlayInstance(overlay.Id) : this;
        }
        return this;
    }

    private void ValidateAction(Snapshot state, PreviewAction action, Guid? ownerId)
    {
        if (action is ShowVariant { VariantId: Guid id } && !definition.Variants.Any(v => v.Id == id && v.ScreenId == state.Selection.ScreenId))
            throw new InvalidOperationException("Variant must belong to the navigation screen at this action.");
        if (action is ResetControlValue reset)
        {
            if (!definition.ValueKinds.ContainsKey(reset.NodeId) || IsTabControl(reset.NodeId) ||
                definition.RadioGroups.ContainsKey(reset.NodeId) || definition.VariantRadioGroups.Values.Any(groups => groups.ContainsKey(reset.NodeId)))
                throw new InvalidOperationException("Reset target must expose an independent runtime control value.");
            _ = ActionAddress(state, reset.NodeId, ownerId);
        }
        if (action is SetDemoValue value)
        {
            if (IsBoundCheckbox(value.NodeId)) throw new InvalidOperationException("A bound checkbox is controlled by its prototype binding.");
            if (AvailableScreenFor(state, value.NodeId) is null)
                throw new InvalidOperationException("Demo value target must belong to the active screen at this action.");
            if (value.Value?.Length > 4096) throw new InvalidOperationException("Demo values are limited to 4096 characters.");
            if (value.Expression is null)
                _ = ParseDemoValue(state, value.NodeId, value.Value, ActionAddress(state, value.NodeId, ownerId).SurfaceId);
        }
    }
    private PreviewControlAddress ActionAddress(Snapshot state, Guid nodeId, Guid? source)
    {
        var preferred = source ?? Guid.Empty;
        if (IsInteractiveSurface(state, preferred) && IsNodeOnSurface(state, preferred, nodeId))
            return new(StateSurface(state, preferred), nodeId);
        return Address(state, nodeId);
    }

    private static Snapshot RemoveControlValue(Snapshot state, PreviewControlAddress address)
    {
        if (!state.Values.ContainsKey(address)) return state;
        var values = new Dictionary<PreviewControlAddress, PreviewDemoValue?>(state.Values);
        values.Remove(address);
        return state with { Values = new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?>(values) };
    }

    private Snapshot SetDemoValue(Snapshot state, PreviewControlAddress address, PreviewDemoValue? value)
    {
        var nodeId = address.NodeId;
        var values = SetValue(state.Values, address, value);
        if (value is not PreviewBooleanValue { Value: true }) return state with { Values = values };
        IReadOnlyDictionary<Guid, string>? variantGroups = null;
        if (address.SurfaceId == Guid.Empty && state.Selection.VariantId is Guid variantId)
            definition.VariantRadioGroups.TryGetValue(variantId, out variantGroups);
        string? Group(Guid id) => variantGroups?.GetValueOrDefault(id) ?? definition.RadioGroups.GetValueOrDefault(id);
        if (Group(nodeId) is not { } group) return state with { Values = values };
        var contexts = SurfaceItems(address.SurfaceId);
        var item = contexts.GetValueOrDefault(nodeId);
        bool SameRecord(Guid other)
        {
            var candidate = contexts.GetValueOrDefault(other);
            return item is null ? candidate is null : candidate is not null &&
                item.RepeaterId == candidate.RepeaterId && string.Equals(item.Key, candidate.Key, StringComparison.Ordinal);
        }
        var active = address.SurfaceId == Guid.Empty ? state.Selection.ScreenId
            : state.OverlayInstances.Single(o => o.Id == address.SurfaceId).ScreenId;
        var members = definition.Screens.Single(screen => screen.Id == active).NodeIds;
        foreach (var other in members)
            if (other != nodeId && IsNodeOnSurface(state, address.SurfaceId, other) && SameRecord(other) && Group(other) is { } otherGroup &&
                string.Equals(group, otherGroup, StringComparison.Ordinal))
                values = SetValue(values, new(address.SurfaceId, other), new PreviewBooleanValue(false));
        return state with { Values = values };
    }

    private PreviewDemoValue? ParseDemoValue(Snapshot state, Guid nodeId, string? value, Guid? surfaceId = null)
    {
        PreviewValueConstraint? constraint = null;
        if ((surfaceId ?? runtimeSurfaceId ?? Guid.Empty) == Guid.Empty && state.Selection.VariantId is Guid variantId &&
            definition.VariantValueConstraints.TryGetValue(variantId, out var variant))
            variant.TryGetValue(nodeId, out constraint);
        constraint ??= definition.ValueConstraints.GetValueOrDefault(nodeId);
        if (IsTabControl(nodeId) && Guid.TryParse(value, out var tabId))
            value = (definition.TabAliases.GetValueOrDefault(nodeId)?.GetValueOrDefault(tabId, tabId) ?? tabId).ToString("D");
        return PreviewDemoValues.Parse(definition.ValueKinds.GetValueOrDefault(nodeId, PreviewValueKind.String), value, constraint);
    }
    private static IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> EmptyValues() =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?>(new Dictionary<PreviewControlAddress, PreviewDemoValue?>());
    private static IReadOnlyDictionary<string, double> BaseSplitRatios(IReadOnlyDictionary<string, double> source) =>
        source.Where(p => p.Key.Split(':').Length == 4).ToDictionary(p => p.Key, p => p.Value);
    private static IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> BaseValues(IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> source) =>
        source.Where(p => p.Key.SurfaceId == Guid.Empty).ToDictionary(p => p.Key, p => p.Value);
    private static IReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState> EmptyDisclosureStates() =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDisclosureState>(new Dictionary<PreviewControlAddress, PreviewDisclosureState>());
    private static IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> SetValue(IReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?> source, PreviewControlAddress id, PreviewDemoValue? value)
    {
        var values = new Dictionary<PreviewControlAddress, PreviewDemoValue?>(source) { [id] = value };
        return new System.Collections.ObjectModel.ReadOnlyDictionary<PreviewControlAddress, PreviewDemoValue?>(values);
    }
}
