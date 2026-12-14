using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record ControlInteraction(Guid NodeId, string Event, string? Value = null, string? Role = null, Guid? TabId = null, bool HasValue = false, double? PointX = null, double? PointY = null, Guid? TargetSurfaceId = null, string? PartKey = null)
{
    public PreviewCollectionAddress? CollectionAddress { get; init; }
}

public sealed record ControlInteractionResult(PreviewSession Session, IReadOnlyList<ControlPartStateOverride> PartStates,
    string? Role, Guid? TabId, IReadOnlyList<PreviewScenario> Scenarios);

// Transport-neutral execution over an immutable, revision-pinned PreviewSession.
// Transient overrides are copied before execution so rejected actions cannot publish partial state.
public static class ControlInteractionEngine
{
    public static IReadOnlyList<string> SupportedEvents { get; } = Array.AsReadOnly(new[] { "Click", "Change", "Submit", "Hover", "Pressed", "Focused", "Default", "SetState", "ScenarioHover", "Leave", "Focus", "ContextMenu", "Split", "Escape", "OutsideClick", "BackdropClick", "CloseOverlay", "KeyDown", "ScrollBy", "ScrollTo", "ScrollIntoView", "SetCollectionView", "SelectCollectionItem", "SelectAllCollectionItems" });
    public static ControlInteractionResult Execute(DocumentPreview preview, ControlInteraction interaction,
        IReadOnlyList<ControlPartStateOverride>? states = null)
        => ExecuteCore(preview, interaction, states, null);

    // The historical Replay wire contract distinguishes scenario Hover from visual Hover.
    public static ControlInteractionResult ExecuteReplay(DocumentPreview preview, PreviewTrigger trigger,
        IReadOnlyList<ControlPartStateOverride>? states = null)
        => ExecuteCore(preview, new(trigger.NodeId, trigger.Event.ToString(), TabId: trigger.TabId, PointX: trigger.PointX, PointY: trigger.PointY, TargetSurfaceId: trigger.TargetSurfaceId), states, trigger);

    private static ControlInteractionResult ExecuteCore(DocumentPreview preview, ControlInteraction interaction,
        IReadOnlyList<ControlPartStateOverride>? states, PreviewTrigger? legacy, bool routeOutsideClick = true)
    {
        if (preview.PlaygroundDiagnostics is { Count: > 0 })
            throw new PreviewInteractionException("PLAYGROUND_VISUAL_ONLY", "Incomplete template: only its authored design is available.");
        if (interaction.CollectionAddress is { } collectionAddress)
        {
            if (interaction.NodeId != Guid.Empty)
                throw new PreviewInteractionException("INVALID_PREVIEW_TARGET", "Use either nodeId or collectionAddress.");
            Guid resolved;
            try { resolved = preview.Session.ResolveCollectionNode(collectionAddress, interaction.TargetSurfaceId ?? Guid.Empty); }
            catch (InvalidOperationException error) { throw new PreviewInteractionException("INVALID_PREVIEW_TARGET", error.Message); }
            interaction = interaction with { NodeId = resolved, CollectionAddress = null };
        }
        if (legacy is null && !SupportedEvents.Contains(interaction.Event))
            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "The requested event is not supported.");
        if ((interaction.PointX is not null || interaction.PointY is not null) &&
            (interaction.Event is not ("ContextMenu" or "ScrollBy" or "ScrollTo") || interaction.PointX is not double x || !double.IsFinite(x) || interaction.PointY is not double y || !double.IsFinite(y)))
            throw new PreviewInteractionException("INVALID_PREVIEW_POINT", "ContextMenu and coordinate scroll events require a finite coordinate pair.");
        var session = preview.Session;
        if (legacy is null && interaction.Event is ("ScrollTo" or "ScrollBy" or "ScrollIntoView"))
        {
            if (interaction.Role is not null || interaction.TabId is not null || interaction.PartKey is not null ||
                interaction.HasValue || interaction.Value is not null)
                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Scroll events do not accept role, tab or value.");
            if (interaction.TargetSurfaceId is Guid surfaceId)
            {
                if (!session.IsKnownSurface(surfaceId))
                    throw new PreviewInteractionException("INVALID_OVERLAY_INSTANCE", "The target surface is not part of this Preview session.");
                if (!session.IsInteractiveSurface(surfaceId))
                    throw new PreviewInteractionException("INACTIVE_PREVIEW_SURFACE", "The target surface is not interactive.");
            }
            var scrolled = preview.Data.NormalizeSurfaces(preview.Data.Scroll(session, interaction)).WithoutSurfaceScope();
            return new(scrolled, RetainPartStates(scrolled, states ?? []), null, null, []);
        }
        if (interaction.TargetSurfaceId is not null &&
            interaction.Event is ("Escape" or "BackdropClick" or "CloseOverlay"))
            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "TargetSurfaceId is not valid for global overlay events.");
        if (interaction.TargetSurfaceId is Guid targetSurfaceId)
        {
            if (!session.IsKnownSurface(targetSurfaceId))
                throw new PreviewInteractionException("INVALID_OVERLAY_INSTANCE", "The target surface is not part of this Preview session.");
            if (interaction.NodeId != Guid.Empty && !session.IsNodeOnSurface(targetSurfaceId, interaction.NodeId))
                throw new PreviewInteractionException("INVALID_PREVIEW_TARGET", "The target node does not belong to the supplied surface.");
            if (interaction.Event is not ("OutsideClick" or "Leave") && !session.IsInteractiveSurface(targetSurfaceId))
                throw new PreviewInteractionException("INACTIVE_PREVIEW_SURFACE", "The target surface is not interactive.");
        }
        var before = session.Selection;
        var hasValue = interaction.HasValue || interaction.Value is not null;
        var partStates = (states ?? []).ToDictionary(s => (s.NodeId, s.Role, s.TabId, s.PartKey, s.SurfaceId));
        if (legacy is null && interaction.Event is "Escape" or "OutsideClick" or "BackdropClick" or "CloseOverlay")
        {
            if (interaction.Role is not null || interaction.TabId is not null || hasValue)
                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Overlay events do not accept a role, tab or value.");
            if (interaction.Event is "Escape" or "BackdropClick" && interaction.NodeId != Guid.Empty)
                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Escape and BackdropClick require an empty node ID.");
            PreviewSession updated;
            if (interaction.Event == "Escape")
                updated = session.DismissOverlayOnEscape();
            else if (interaction.Event == "CloseOverlay")
                updated = interaction.NodeId == Guid.Empty
                    ? session.OverlayInstances.LastOrDefault() is { } top ? session.CloseOverlayInstance(top.Id) : session
                    : session.CloseOverlayInstance(interaction.NodeId);
            else
            {
                var target = interaction.NodeId == Guid.Empty ? (Guid?)null : interaction.NodeId;
                var result = session.DismissOverlayOnOutsideClick(target, interaction.TargetSurfaceId);
                updated = result.Session;
                if (result.PassThrough && target is Guid nodeId)
                    return ExecuteCore(preview with { Session = updated }, new(nodeId, "Click", TargetSurfaceId: interaction.TargetSurfaceId), RetainPartStates(updated, partStates.Values), null, false);
            }
            return new(updated, RetainPartStates(updated, partStates.Values), null, null, []);
        }
        if (legacy is null && routeOutsideClick && interaction.Event == "Click" &&
            session.IsInteractiveNode(interaction.NodeId))
        {
            var dismissed = session.DismissOverlayOnOutsideClick(interaction.NodeId, interaction.TargetSurfaceId);
            if (!ReferenceEquals(dismissed.Session, session))
                return dismissed.PassThrough
                    ? ExecuteCore(preview with { Session = dismissed.Session }, interaction, RetainPartStates(dismissed.Session, partStates.Values), null, false)
                    : new(dismissed.Session, RetainPartStates(dismissed.Session, partStates.Values), null, null, []);
        }
        var unscopedSession = session;
        try
        {
            session = session.ForSurface(interaction.TargetSurfaceId ?? session.ResolveControlSurface(interaction.NodeId));
        }
        catch (InvalidOperationException error)
        {
            throw new PreviewInteractionException(
                interaction.TargetSurfaceId is null && !session.IsInteractiveNode(interaction.NodeId)
                    ? "PREVIEW_NODE_UNAVAILABLE" : "INVALID_PREVIEW_TARGET", error.Message);
        }
        var projection = preview.Data.ProjectRuntime(session, partStates.Values.ToArray());
        var next = session;
        IReadOnlyList<PreviewScenario> scenarios = [];
        string? resolvedRole = interaction.Role;
        Guid? resolvedTabId = interaction.TabId;
        if (legacy is { } trigger)
        {
            projection.RequireLegacyAction(trigger.NodeId, trigger.Event, trigger.TabId);
            if (trigger.NumericValue is { } number)
                next = next.WithNumericInput(trigger.NodeId, number);
            scenarios = next.MatchingScenarios(trigger.NodeId, trigger.Event);
            next = trigger.TabId is Guid tabId ? next.SelectTab(trigger.NodeId, tabId, trigger.TargetSurfaceId) : next.Trigger(trigger.NodeId, trigger.Event, trigger.PointX, trigger.PointY, trigger.TargetSurfaceId);
            if (trigger.TabId is not null && ReferenceEquals(next, session)) scenarios = [];
        }
        else if (interaction.Event is "SetCollectionView" or "SelectCollectionItem" or "SelectAllCollectionItems")
        {
            if (interaction.Role is not null || interaction.TabId is not null || interaction.PartKey is not null ||
                interaction.Event == "SelectAllCollectionItems" && hasValue)
                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Collection events require only the repeater and optional value.");
            projection.RequireControl(interaction.NodeId, requireEnabled: false);
            next = preview.Data.ChangeCollection(session, interaction);
        }
        else if (interaction.Event == "Split")
        {
            if (interaction.Role is not null || interaction.TabId is not null ||
                !double.TryParse(interaction.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ratio))
                throw new PreviewInteractionException("INVALID_SPLIT_RATIO", "Split accepts a numeric ratio without a role or tab ID.");
            next = session.WithSplitRatio(interaction.NodeId, projection.ResolveSplitRatio(interaction.NodeId, ratio, preview.Data.Profile));
        }
        else if (interaction.Event is "Hover" or "Pressed" or "Focused" or "Default" or "SetState")
        {
            var requested = interaction.Event == "SetState" ? interaction.Value ?? "" : interaction.Event;
            var address = new ControlPartStateOverride(interaction.NodeId, interaction.Role, requested, interaction.TabId, interaction.PartKey,
                session.RuntimeSurfaceId == Guid.Empty ? null : session.RuntimeSurfaceId);
            if (!address.TryFlags(out var flags) || interaction.Event != "SetState" && hasValue)
                throw new PreviewInteractionException("INVALID_PART_STATE", "Only Default, Hover, Pressed and Focused are supported.");
            address = projection.ResolveState(address);
            resolvedRole = address.Role;
            resolvedTabId = address.TabId;
            address = address with { SurfaceId = session.RuntimeSurfaceId == Guid.Empty ? null : session.RuntimeSurfaceId };
            var key = (address.NodeId, address.Role, address.TabId, address.PartKey, address.SurfaceId);
            if (address.Flags == ControlVisualState.Default) partStates.Remove(key);
            else partStates[key] = address;
        }
        else
        {
            var owner = projection.RequireControl(interaction.NodeId);
            var kind = owner.DisclosureOwner?.Kind ?? owner.RangeOwner?.Kind ??
                (owner.TextInputOwner is not null ? "TextInput" : owner.ToggleOwner?.Kind ??
                    (owner.NumericTemplateOwner ? "NumericInput" : owner.TabControl is not null ? "TabControl" : owner.Kind));
            if (kind == "ProgressBar")
                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ProgressBar has no user interaction.");
            if (ControlTemplateContracts.IsDisclosure(kind))
            {
                var disclosure = ExecuteDisclosure(preview, projection, session, owner, interaction, hasValue);
                next = disclosure.Session;
                scenarios = disclosure.Scenarios;
                resolvedRole = disclosure.Role;
            }
            else
            {
                if (interaction.Event is not ("Click" or "Change" or "Submit" or "ScenarioHover" or "Leave" or "Focus" or "ContextMenu"))
                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "The requested event is not supported.");
                var @event = interaction.Event == "ScenarioHover" ? PreviewEvent.Hover : Enum.Parse<PreviewEvent>(interaction.Event);
                if (@event is PreviewEvent.Hover or PreviewEvent.Leave or PreviewEvent.Focus or PreviewEvent.ContextMenu)
            {
                if (interaction.Role is not null || interaction.TabId is not null || hasValue || !preview.Data.Profile.SupportsPreviewEvent(kind, @event))
                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Scenario event requires an available node and no role or value.");
                scenarios = session.MatchingScenarios(interaction.NodeId, @event);
                next = session.Trigger(interaction.NodeId, @event, interaction.PointX, interaction.PointY, interaction.TargetSurfaceId);
            }
            else if (kind == "Slider" && (interaction.Role is not null || @event == PreviewEvent.Change && hasValue))
            {
                if (interaction.Role is not (null or "SliderSurface") || @event != PreviewEvent.Change || !hasValue || interaction.Value is null)
                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "SliderSurface accepts Change with a value.");
                var part = projection.RequirePart(interaction.NodeId, "SliderSurface", interaction.TabId);
                var range = part.RangePart!;
                resolvedRole = "SliderSurface";
                var proposed = PreviewDemoValues.Parse(PreviewValueKind.Number, interaction.Value,
                    new PreviewValueConstraint(false, Minimum: range.Minimum, Maximum: range.Maximum, Step: range.Step)) as PreviewNumberValue;
                if (proposed is not null && proposed.Value != range.Value)
                {
                    next = session.WithNumericInput(interaction.NodeId, proposed.Value);
                    scenarios = next.MatchingScenarios(interaction.NodeId, PreviewEvent.Change);
                    next = next.Trigger(interaction.NodeId, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
                }
            }
            else if (kind == "TextInput" && (interaction.Role is not null || @event is PreviewEvent.Change or PreviewEvent.Submit))
            {
                var inputRole = interaction.Role ?? "InputEditor";
                var part = projection.RequirePart(interaction.NodeId, inputRole, interaction.TabId);
                var input = part.TextInputPart ?? throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "Text editor part is missing.");
                resolvedRole = inputRole;
                if (inputRole == "ClearButton")
                {
                    if (@event != PreviewEvent.Click || hasValue)
                        throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ClearButton accepts Click without a value.");
                    @event = PreviewEvent.Change;
                    hasValue = true;
                }
                else if (inputRole != "InputEditor" || @event is not (PreviewEvent.Change or PreviewEvent.Submit))
                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "InputEditor accepts Change or Submit.");
                var current = session.TypedValues.TryGetValue(interaction.NodeId, out var stored)
                    ? PreviewDemoValues.Serialize(stored) ?? "" : input.AuthorValue;
                var value = inputRole == "ClearButton" ? "" : interaction.Value ?? "";
                if (hasValue && value != current)
                    next = session.WithInput(interaction.NodeId, value);
                if (@event == PreviewEvent.Submit || !hasValue || value != current)
                {
                    scenarios = next.MatchingScenarios(interaction.NodeId, @event);
                    next = next.Trigger(interaction.NodeId, @event, sourceSurfaceId: interaction.TargetSurfaceId);
                }
            }
            else if (kind is "Checkbox" or "RadioButton" or "Switch" &&
                (interaction.Role is null or "ClickSurface") &&
                (@event == PreviewEvent.Click || @event == PreviewEvent.Change && (hasValue || interaction.Role is not null)))
            {
                if (interaction.TabId is not null || @event == PreviewEvent.Click && hasValue ||
                    @event == PreviewEvent.Change && !hasValue)
                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ClickSurface accepts Click without a value or Change with a value.");
                resolvedRole = "ClickSurface";
                var part = projection.RequirePart(interaction.NodeId, "ClickSurface");
                var toggle = part.TogglePart ?? throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "Toggle surface is missing.");
                var current = toggle.CurrentValue();
                var boundCheckbox = kind == "Checkbox" && session.IsBoundCheckbox(interaction.NodeId);
                var value = @event == PreviewEvent.Click ? boundCheckbox ? current is PreviewCheckboxValue { Value: true } ? "false" : "true" : ToggleValue(toggle, current) : interaction.Value;
                var proposed = PreviewDemoValues.Parse(PreviewDemoValues.KindForNode(kind)!.Value, value,
                    new PreviewValueConstraint(false, toggle.AllowIndeterminate
                        ? new HashSet<string>(["true", "false", "indeterminate"], StringComparer.Ordinal)
                        : new HashSet<string>(["true", "false"], StringComparer.Ordinal)));
                if (!Equals(current, proposed))
                {
                    next = boundCheckbox ? session : session.WithInput(interaction.NodeId, value);
                    scenarios = next.MatchingScenarios(interaction.NodeId, PreviewEvent.Change);
                    next = next.Trigger(interaction.NodeId, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId,
                        inputEventValue: boundCheckbox ? PrototypeBehavior.FromControl(PreviewValueKind.Checkbox, proposed) : null);
                }
            }
            else if (interaction.Role is { } role)
            {
                var part = projection.RequirePart(interaction.NodeId, role, interaction.TabId);
                if (role == "ClickSurface" && part.Kind == "Button")
                {
                    if (@event != PreviewEvent.Click || hasValue)
                        throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ClickSurface accepts Click without a value.");
                    scenarios = next.MatchingScenarios(interaction.NodeId, @event);
                    next = next.Trigger(interaction.NodeId, @event, sourceSurfaceId: interaction.TargetSurfaceId);
                }
                else if (part.NumericPart is { } numeric)
                {
                    if (role is "Increment" or "Decrement")
                    {
                        if (@event != PreviewEvent.Click || hasValue)
                            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Increment and Decrement accept Click without a value.");
                        var stepped = NumericInputTemplateContext.TryStep(numeric.Value, numeric.Minimum, numeric.Maximum, numeric.Step, role == "Increment" ? 1 : -1);
                        if (stepped is not double value)
                            throw new PreviewInteractionException("NUMERIC_RANGE_LIMIT", "No further valid step is available in this direction.");
                        next = next.WithNumericInput(interaction.NodeId, value);
                        @event = PreviewEvent.Change;
                    }
                    else
                    {
                        if (@event is not (PreviewEvent.Change or PreviewEvent.Submit) || @event == PreviewEvent.Change && interaction.Value is null)
                            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ValueEditor accepts Change with a value, or Submit.");
                        if (interaction.Value is { } value)
                            next = SetNumericInput(next, interaction.NodeId, value);
                    }
                    scenarios = next.MatchingScenarios(interaction.NodeId, @event);
                    next = next.Trigger(interaction.NodeId, @event, sourceSurfaceId: interaction.TargetSurfaceId);
                }
                else if (part.TabHeader is { } header)
                {
                    if (@event != PreviewEvent.Click || hasValue)
                        throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Header accepts Click without a value.");
                    scenarios = session.MatchingScenarios(interaction.NodeId, PreviewEvent.Change);
                    next = session.SelectTab(interaction.NodeId, header.TabId, interaction.TargetSurfaceId);
                    if (ReferenceEquals(next, session)) scenarios = [];
                }
            }
            else
            {
                if (interaction.TabId is not null || !preview.Data.Profile.SupportsPreviewEvent(kind, @event))
                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "The event is not supported by this node kind.");
                if (session.IsTabControl(interaction.NodeId) && @event == PreviewEvent.Change)
                {
                    if (!Guid.TryParse(interaction.Value, out var tabId))
                        throw new PreviewInteractionException("TAB_ID_REQUIRED", "Tab Change requires a tab ID.");
                    projection.RequireLegacyAction(interaction.NodeId, @event, tabId);
                    scenarios = session.MatchingScenarios(interaction.NodeId, @event);
                    next = session.SelectTab(interaction.NodeId, tabId, interaction.TargetSurfaceId);
                    if (ReferenceEquals(next, session)) scenarios = [];
                }
                else
                {
                    projection.RequireLegacyAction(interaction.NodeId, @event);
                    if (hasValue)
                    {
                        if (@event is not (PreviewEvent.Change or PreviewEvent.Submit) || !preview.Data.Profile.SupportsDemoValue(kind))
                            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "A value can only be supplied for Change or Submit on a demo input.");
                        next = kind == "NumericInput" ? SetNumericInput(next, interaction.NodeId, interaction.Value ?? "")
                            : next.WithInput(interaction.NodeId, interaction.Value);
                    }
                    scenarios = next.MatchingScenarios(interaction.NodeId, @event);
                    next = next.Trigger(interaction.NodeId, @event, sourceSurfaceId: interaction.TargetSurfaceId);
                }
            }
            }
        }
        next = preview.Data.NormalizeSurfaces(next);
        if (next.Overlays.Count > 32) throw new PreviewInteractionException("PREVIEW_OVERLAY_LIMIT", "Preview overlay limit exceeded.");
        if (next.Selection != before || scenarios.SelectMany(s => s.Actions).Any(a => a is ResetPreview) ||
            scenarios.Count > 0 && next.ActionTrace.Any(a => a.Type == "resetPreview"))
            partStates.Clear();
        if (!ReferenceEquals(next, session) && partStates.Count > 0)
        {
            foreach (var (key, address) in partStates.ToArray())
            {
                var surface = address.SurfaceId ?? Guid.Empty;
                if (!next.IsKnownSurface(surface) || !next.IsInteractiveSurface(surface))
                {
                    partStates.Remove(key);
                    continue;
                }
                try { preview.Data.ProjectRuntime(next.ForSurface(surface), partStates.Values.ToArray()).ResolveState(address); }
                catch (PreviewInteractionException) { partStates.Remove(key); }
            }
        }

        return new(ReferenceEquals(next, session) ? unscopedSession : next.WithoutSurfaceScope(),
            partStates.Values.ToArray(), resolvedRole, resolvedTabId, scenarios);
    }


    internal static PreviewSession InspectControl(DocumentPreview preview, ControlPartStateOverride address)
    {
        var session = preview.Session.ForSurface(address.SurfaceId ?? Guid.Empty);
        var projection = preview.Data.ProjectRuntime(session);
        var owner = projection.RequireControl(address.NodeId, false);
        var kind = owner.DisclosureOwner?.Kind ?? owner.RangeOwner?.Kind ??
            (owner.TextInputOwner is not null ? "TextInput" : owner.ToggleOwner?.Kind ??
                (owner.NumericTemplateOwner ? "NumericInput" : owner.TabControl is not null ? "TabControl" : owner.Kind));
        var contract = ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == kind);
        if (contract is null) throw new PreviewInteractionException("INVALID_PART_STATE", "No control state contract.");
        var resolved = projection.ResolveState(address with { State = "Default" }, requireAvailability: false);
        address = address with { TabId = resolved.TabId, Role = resolved.Role };
        PreviewSession next;
        switch (address.State)
        {
            case "Disabled" when contract.States.HasFlag(ControlVisualState.Disabled) && address.PartKey is null:
                if (kind != "TabControl" && preview.Data.Profile.GetProperty(kind, "enabled") is null)
                    throw new PreviewInteractionException("INVALID_PART_STATE", "This control has no enabled property.");
                next = session.WithInspectionControl(address);
                break;
            case "Checked" or "Unchecked" when ControlTemplateContracts.IsToggle(kind):
                next = session.IsBoundCheckbox(address.NodeId) ? session.WithInspectionControl(address)
                    : session.WithInput(address.NodeId, address.State == "Checked" ? "true" : "false");
                break;
            case "Indeterminate" when kind == "Checkbox":
                next = session.IsBoundCheckbox(address.NodeId) ? session.WithInspectionControl(address)
                    : session.WithInput(address.NodeId, null);
                break;
            case "Selected" when kind == "RadioButton":
                next = session.WithInput(address.NodeId, "true");
                break;
            case "Selected" or "Unselected" when kind == "TabControl" && address.TabId is Guid tab:
                var tabs = owner.TabControl!.Tabs;
                var selected = tabs.FirstOrDefault(t => t.Enabled && (address.State == "Selected" ? t.ContentNodeId == tab : t.ContentNodeId != tab));
                if (selected is null) throw new PreviewInteractionException("INVALID_PART_STATE", "No enabled tab matches this inspection state.");
                next = session.WithInput(address.NodeId, selected.ContentNodeId.ToString("D"));
                break;
            case "Closed" when ControlTemplateContracts.IsDisclosure(kind) && address.PartKey is null:
                next = session.CloseControlPopup(address.NodeId);
                break;
            case "Open" when ControlTemplateContracts.IsDisclosure(kind) && address.PartKey is null:
                next = session.DisclosureState(address.NodeId).Expanded ? session :
                    ExecuteDisclosure(preview, projection, session, owner, new(address.NodeId, "Click",
                        Role: kind is "DatePicker" or "TimePicker" ? "InputEditor" : "Trigger",
                        TargetSurfaceId: address.SurfaceId), false, inspectOpening: true).Session;
                break;
            default: throw new PreviewInteractionException("INVALID_PART_STATE", "This derived state is not supported by the control.");
        }
        return preview.Data.NormalizeSurfaces(next.WithoutSurfaceScope());
    }

    private sealed record DisclosureExecutionResult(PreviewSession Session,
        IReadOnlyList<PreviewScenario> Scenarios, string? Role);

    private static IReadOnlyList<ControlPartStateOverride> RetainPartStates(PreviewSession session, IEnumerable<ControlPartStateOverride> states)
        => states.Where(s => session.IsKnownSurface(s.SurfaceId ?? Guid.Empty) &&
            session.IsInteractiveSurface(s.SurfaceId ?? Guid.Empty)).ToArray();

    private static DisclosureExecutionResult ExecuteDisclosure(DocumentPreview preview,
        PreviewRuntimeProjection projection, PreviewSession session, NodeStructure owner,
        ControlInteraction interaction, bool hasValue, bool inspectOpening = false)
    {
        var occurrence = owner.DisclosureOwner
            ?? throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "Disclosure control runtime metadata is missing.");
        var kind = occurrence.Kind;
        var id = interaction.NodeId;
        var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == kind);
        var role = interaction.Role ?? contract.PrimaryVisualRole ?? throw new PreviewInteractionException(
            "CONTROL_ROLE_REQUIRED", "Specify a functional role.");
        if (role == "Trigger" && kind is ("DatePicker" or "TimePicker")) role = "InputEditor";
        if (interaction.TabId is not null)
            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Disclosure controls do not accept tabId.");
        var roleDefinition = contract.Parts.FirstOrDefault(part => part.IsFunctional && part.Name == role)
            ?? throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", $"The control does not support role '{role}'.");

        var state = session.DisclosureState(id);
        var current = session.Values.GetValueOrDefault(id) ?? occurrence.Value;
        IReadOnlyList<PreviewScenario> scenarios = [];
        var next = session;

        PreviewSession Close(PreviewSession value) => value.CloseControlPopup(id);
        PreviewSession Open(PreviewSession value, PreviewDisclosureState proposed)
        {
            var today = value.PreviewToday;
            if (proposed.Month is < 1 or > 12 || proposed.Year is < 1 or > 9999)
            {
                var initial = DateOnly.TryParseExact(current, "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var selected)
                    ? selected : today;
                proposed = proposed with { Month = initial.Month, Year = initial.Year };
            }
            proposed = proposed with { Expanded = true };
            var effective = occurrence with
            {
                Expanded = true, Query = proposed.Query, ActiveKey = proposed.ActiveKey,
                DraftColor = proposed.DraftValue ?? occurrence.Value,
                DraftTime = proposed.DraftValue ?? occurrence.Value,
                Month = proposed.Month, Year = proposed.Year
            };
            var useTimeColumns = kind == "TimePicker" && projection.HasDisclosurePart(id, "HourOption") &&
                projection.HasDisclosurePart(id, "MinuteOption");
            var dynamicRole = kind switch
            {
                "Select" or "ComboBox" => "OptionItem",
                "DatePicker" => "CalendarDay",
                "TimePicker" => useTimeColumns ? "HourOption" : "TimeOption",
                "ColorPicker" => "PresetSwatch",
                _ => throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Unknown disclosure control.")
            };
            var parts = kind == "TimePicker"
                ? useTimeColumns ? BuildHourParts(effective, proposed) : BuildDynamicParts(effective, proposed, today)
                : BuildDynamicParts(effective, proposed, today);
            if (proposed.ActiveKey is null && parts.FirstOrDefault(part => part.Enabled) is { } first)
            {
                var activeKey = kind == "DatePicker"
                    ? (DateOnly.TryParseExact(effective.Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var selectedDate) && DateAllowed(effective, selectedDate)
                        ? selectedDate : DateAllowed(effective, today) ? today :
                            DateOnly.ParseExact(first.Key, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                        .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                    : useTimeColumns ? "hour:" + (parts.FirstOrDefault(p => p.Enabled && p.Selected) ?? first).Key
                        : (parts.FirstOrDefault(p => p.Enabled && p.Selected) ?? first).Key;
                proposed = proposed with { ActiveKey = activeKey };
                effective = effective with { ActiveKey = activeKey };
                parts = kind == "TimePicker"
                    ? useTimeColumns ? BuildHourParts(effective, proposed) : BuildDynamicParts(effective, proposed, today)
                    : BuildDynamicParts(effective, proposed, today);
            }
            if (parts.Length > 512)
                throw new PreviewInteractionException("PREVIEW_EXPANSION_LIMIT", "The popup contains more than 512 dynamic elements.");
            value = value.WithDisclosureState(id, proposed);
            var popupRole = kind == "DatePicker" ? "CalendarPopup" : "Popup";
            var contentRoot = projection.RequireVisualPart(id, popupRole).Id;
            var secondaryRole = kind switch
            {
                "DatePicker" => "WeekdayHeader",
                "TimePicker" when useTimeColumns => "MinuteOption",
                _ => null
            };
            var secondaryParts = kind switch
            {
                "DatePicker" => BuildWeekdayParts(occurrence),
                "TimePicker" when useTimeColumns => BuildMinuteParts(effective, proposed),
                _ => []
            };
            var wasOpen = value.OverlayInstances.Any(o => o.ControlPopup?.OwnerNodeId == id &&
                (o.ParentId ?? Guid.Empty) == value.RuntimeSurfaceId.GetValueOrDefault());
            var opened = value.OpenControlPopup(id, kind, popupRole, dynamicRole, contentRoot, parts,
                PopupConfiguration(kind), interaction.TargetSurfaceId, secondaryRole, secondaryParts);
            if (!wasOpen && useTimeColumns)
            {
                var popup = opened.OverlayInstances.Last(o => o.ControlPopup?.OwnerNodeId == id &&
                    (o.ParentId ?? Guid.Empty) == value.RuntimeSurfaceId.GetValueOrDefault());
                foreach (var selected in parts.Concat(secondaryParts).Where(p => p.Selected))
                    opened = preview.Data.Scroll(opened, new(selected.Id, "ScrollIntoView", TargetSurfaceId: popup.Id));
            }
            return opened;
        }

        if (inspectOpening)
            return new(Open(session, state with { DraftValue = kind == "ColorPicker" ? current : state.DraftValue }), [], role);

        (PreviewSession Session, IReadOnlyList<PreviewScenario> Scenarios) Commit(string value)
        {
            if (value.Length > 4096)
                throw new PreviewInteractionException("INVALID_DISCLOSURE_VALUE", "Control value exceeds the Preview limit.");
            if (string.Equals(current, value, StringComparison.Ordinal))
                return (Close(session), []);
            var changed = session.WithInput(id, value);
            var matched = changed.MatchingScenarios(id, PreviewEvent.Change);
            changed = changed.Trigger(id, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
            return (Close(changed), matched);
        }

        string Key() => interaction.PartKey ?? interaction.Value ?? "";
        NodeStructure Part(string partRole, string? key = null)
        {
            var part = projection.RequirePart(id, partRole, requireAvailable: true, partKey: key);
            return part;
        }

        string PreserveHiddenAlpha(string color) => !occurrence.ShowAlpha &&
            System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9A-Fa-f]{8}$") &&
            System.Text.RegularExpressions.Regex.IsMatch(current, "^#[0-9A-Fa-f]{8}$")
                ? color[..7] + current[7..] : color;

        if (interaction.Event == "Change" && interaction.Role is null)
        {
            if (!hasValue) throw new PreviewInteractionException("PREVIEW_VALUE_REQUIRED", "Change requires a value.");
            var value = interaction.Value ?? "";
            if (kind == "DatePicker" && value.Length != 0 &&
                (!DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var date) || !DateAllowed(occurrence, date)))
                throw new PreviewInteractionException("INVALID_DATE", "Date is outside the configured range or is malformed.");
            if (kind == "TimePicker" && value.Length != 0 &&
                (!TimeOnly.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var time) || !TimeAllowed(occurrence, time, false)))
                throw new PreviewInteractionException("INVALID_TIME", "Time is outside the configured range or is malformed.");
            var result = Commit(value);
            return new(result.Session, result.Scenarios, role);
        }

        if (interaction.Event is "ScenarioHover" or "Leave" or "Focus" or "ContextMenu")
        {
            if (interaction.Role is not null && interaction.Event != "Focus" || hasValue)
                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Scenario events do not accept a value or functional role.");
            var @event = interaction.Event == "ScenarioHover" ? PreviewEvent.Hover : Enum.Parse<PreviewEvent>(interaction.Event);
            var matched = preview.Data.Profile.SupportsPreviewEvent(kind, @event)
                ? session.MatchingScenarios(id, @event) : [];
            var changed = matched.Count > 0
                ? session.Trigger(id, @event, interaction.PointX, interaction.PointY, interaction.TargetSurfaceId) : session;
            if (kind == "ComboBox" && interaction.Event == "Focus" && !state.Expanded &&
                changed.Selection == session.Selection)
                changed = Open(changed, state);
            return new(changed, matched, role);
        }

        if (interaction.Event == "KeyDown")
        {
            if (!hasValue || string.IsNullOrEmpty(interaction.Value) || interaction.Value.Length > 32)
                throw new PreviewInteractionException("INVALID_KEY", "KeyDown requires a supported key in value.");
            if (!roleDefinition.IsDynamic) Part(role);
            else if (interaction.PartKey is not null) Part(role, interaction.PartKey);
            if (kind == "ComboBox" && state.Expanded &&
                (interaction.Value == "Tab" || interaction.Value == "Enter" && occurrence.FilteredOptions().Count == 0))
            {
                var query = state.Query ?? "";
                var exact = occurrence.Options.FirstOrDefault(option =>
                    string.Equals(option.Id, query, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(option.Label, query, StringComparison.OrdinalIgnoreCase));
                if (exact is not null || occurrence.AllowCustom && query.Length > 0)
                {
                    var result = Commit(exact?.Id ?? query);
                    return new(result.Session, result.Scenarios, role);
                }
                return new(Close(session), [], role);
            }
            if (kind == "ColorPicker" && state.Expanded && interaction.Value == "Enter")
            {
                var draft = state.DraftValue ?? current;
                if (!System.Text.RegularExpressions.Regex.IsMatch(draft, "^#[0-9A-Fa-f]{8}$"))
                    throw new PreviewInteractionException("INVALID_COLOR", "Apply requires a valid #RRGGBBAA color.");
                var result = Commit(PreserveHiddenAlpha(draft).ToUpperInvariant());
                return new(result.Session, result.Scenarios, role);
            }
            return HandleDisclosureKey(preview, projection, session, occurrence, interaction, interaction.Value, state, current, role, Open);
        }

        if (!roleDefinition.IsDynamic) Part(role);

        if (interaction.Event == "Click")
        {
            if (role is "Trigger" or "InputEditor")
            {
                if (hasValue)
                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Disclosure trigger accepts Click without a value.");
                if (state.Expanded) return new(kind == "ComboBox" ? session : Close(session), [], role);
                next = Open(session, state with { DraftValue = kind == "ColorPicker" ? current : state.DraftValue });
                return new(next, [], role);
            }

            if (role is "OptionItem" or "CalendarDay" or "TimeOption" or "HourOption" or "MinuteOption" or "PresetSwatch")
            {
                var key = Key();
                if (string.IsNullOrWhiteSpace(key))
                    throw new PreviewInteractionException("DYNAMIC_PART_KEY_REQUIRED", $"Role '{role}' requires partKey or value.");
                if (kind == "TimePicker" && role == "TimeOption" && state.Expanded &&
                    session.OverlayInstances.Any(overlay => overlay.ControlPopup is { DynamicRole: "HourOption" } popup && popup.OwnerNodeId == id))
                {
                    if (!TimeOnly.TryParse(key, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var time) || !TimeAllowed(occurrence, time))
                        throw new PreviewInteractionException("INVALID_TIME", "Time option is not in the configured range and step.");
                    var result = Commit(time.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
                    return new(result.Session, result.Scenarios, role);
                }
                var part = Part(role, key);
                var item = part.DisclosurePart!;
                if (!item.Enabled)
                    throw new PreviewInteractionException("PREVIEW_PART_DISABLED", "The selected dynamic item is disabled.");
                if (kind is "Select" or "ComboBox" && role == "OptionItem" ||
                    kind == "DatePicker" && role == "CalendarDay" ||
                    kind == "TimePicker" && role == "TimeOption")
                {
                    if (hasValue && interaction.Value is not null && interaction.PartKey is not null &&
                        interaction.Value != item.Value)
                        throw new PreviewInteractionException("INVALID_DYNAMIC_PART_VALUE", "The supplied value does not match the addressed dynamic item.");
                    var result = Commit(item.Value);
                    return new(result.Session, result.Scenarios, role);
                }
                if (kind == "TimePicker" && role == "HourOption")
                {
                    if (!int.TryParse(item.Key, out var hour) || hour is < 0 or > 23)
                        throw new PreviewInteractionException("INVALID_TIME", "Hour option must be between 00 and 23.");
                    var draftTime = TimeOnly.TryParse(state.DraftValue, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var draft) ? draft :
                        TimeOnly.TryParse(current, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var existing) ? existing : new TimeOnly(12, 0);
                    var candidate = new TimeOnly(hour, ClampMinute(occurrence, hour, draftTime.Minute));
                    if (!TimeAllowed(occurrence, candidate))
                        throw new PreviewInteractionException("INVALID_TIME", "The selected hour is outside the allowed time range.");
                    next = Open(session, state with
                    {
                        DraftValue = candidate.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                        IsDirty = true, ActiveKey = "hour:" + item.Key
                    });
                    return new(next, [], role);
                }
                if (kind == "TimePicker" && role == "MinuteOption")
                {
                    if (!int.TryParse(item.Key, out var minute) || minute is < 0 or > 59)
                        throw new PreviewInteractionException("INVALID_TIME", "Minute option must be between 00 and 59.");
                    var draftTime = TimeOnly.TryParse(state.DraftValue, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var draft) ? draft :
                        TimeOnly.TryParse(current, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var existing) ? existing : new TimeOnly(12, 0);
                    var candidate = new TimeOnly(draftTime.Hour, minute);
                    if (!TimeAllowed(occurrence, candidate))
                        throw new PreviewInteractionException("INVALID_TIME", "The selected time is outside the allowed range.");
                    var result = Commit(candidate.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
                    return new(result.Session, result.Scenarios, role);
                }
                if (kind == "ColorPicker" && role == "PresetSwatch")
                {
                    var color = DisclosureControlPartOccurrence.NormalizeColor(item.Value, "");
                    if (color.Length == 0)
                        throw new PreviewInteractionException("INVALID_COLOR", "Preset swatch must use #RRGGBBAA.");
                    next = Open(session, state with { DraftValue = PreserveHiddenAlpha(color), IsDirty = true, ActiveKey = item.Key });
                    return new(next, [], role);
                }
            }

            if (role == "ClearButton")
            {
                if (hasValue) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ClearButton accepts Click without a value.");
                if (kind == "Select" && !occurrence.AllowEmpty)
                    throw new PreviewInteractionException("PREVIEW_PART_DISABLED", "Select does not allow an empty value.");
                var result = Commit("");
                return new(result.Session, result.Scenarios, role);
            }
            if (role is "PreviousMonth" or "NextMonth" && kind == "DatePicker")
            {
                if (hasValue) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Month navigation accepts Click without a value.");
                var visible = SafeMonth(state, current, session.PreviewToday);
                if (role == "PreviousMonth" && visible.Year == 1 && visible.Month == 1 ||
                    role == "NextMonth" && visible.Year == 9999 && visible.Month == 12)
                    return new(session, [], role);
                var moved = visible.AddMonths(role == "PreviousMonth" ? -1 : 1);
                next = Open(session, state with { Month = moved.Month, Year = moved.Year, ActiveKey = moved.ToString("yyyy-MM-01", System.Globalization.CultureInfo.InvariantCulture) });
                return new(next, [], role);
            }
            if (role == "TodayAction" && kind == "DatePicker")
            {
                if (hasValue) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "TodayAction accepts Click without a value.");
                var today = session.PreviewToday;
                next = Open(session, state with { Month = today.Month, Year = today.Year, ActiveKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
                return new(next, [], role);
            }
            if (role == "Apply" && kind == "ColorPicker")
            {
                if (hasValue) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Apply accepts Click without a value.");
                var draft = state.DraftValue ?? current;
                if (!System.Text.RegularExpressions.Regex.IsMatch(draft, "^#[0-9A-Fa-f]{8}$"))
                    throw new PreviewInteractionException("INVALID_COLOR", "Apply requires a valid #RRGGBBAA color.");
                var result = Commit(PreserveHiddenAlpha(draft).ToUpperInvariant());
                return new(result.Session, result.Scenarios, role);
            }
            if (role == "Cancel" && kind == "ColorPicker")
            {
                if (hasValue) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Cancel accepts Click without a value.");
                return new(Close(session), [], role);
            }
            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", $"Role '{role}' does not accept Click.");
        }

        if (interaction.Event == "Change")
        {
            if (!hasValue || interaction.Value is null)
                throw new PreviewInteractionException("PREVIEW_VALUE_REQUIRED", "Change requires a value.");
            if (role == "InputEditor" && kind == "ComboBox")
            {
                if (interaction.Value.Length > 4096) throw new PreviewInteractionException("INVALID_QUERY", "Search query is too long.");
                var proposed = state with { Query = interaction.Value, Expanded = true, ActiveKey = null };
                var matches = occurrence with { Query = interaction.Value };
                proposed = proposed with { ActiveKey = matches.FilteredOptions().FirstOrDefault()?.Id };
                next = Open(session, proposed);
                return new(next, [], role);
            }
            if (role == "InputEditor" && kind is "DatePicker" or "TimePicker")
            {
                next = session.WithDisclosureState(id, state with { DraftValue = interaction.Value, IsDirty = true });
                return new(next, [], role);
            }
            if (kind == "ColorPicker" && role == "HexEditor")
            {
                if (interaction.Value.Length > 9)
                    throw new PreviewInteractionException("INVALID_COLOR", "HEX input is limited to #RRGGBBAA.");
                next = Open(session, state with { DraftValue = interaction.Value, IsDirty = true });
                return new(next, [], role);
            }
            if (kind == "ColorPicker" && role == "ColorField")
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(interaction.Value, "^#[0-9A-Fa-f]{8}$"))
                    throw new PreviewInteractionException("INVALID_COLOR", "ColorField requires #RRGGBBAA.");
                next = Open(session, state with { DraftValue = PreserveHiddenAlpha(interaction.Value).ToUpperInvariant(), IsDirty = true });
                return new(next, [], role);
            }
            if (kind == "ColorPicker" && role is "HueSlider" or "AlphaSlider")
            {
                if (!double.TryParse(interaction.Value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    throw new PreviewInteractionException("INVALID_COLOR", "Color slider requires a finite numeric value.");
                var color = DisclosureControlPartOccurrence.NormalizeColor(state.DraftValue ?? current, "#2F57BFFF");
                var draft = role == "HueSlider" ? WithHue(color, Math.Clamp(number, 0, 360)) : WithAlpha(color, Math.Clamp(number, 0, 1));
                next = Open(session, state with { DraftValue = draft, IsDirty = true });
                return new(next, [], role);
            }
            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", $"Role '{role}' does not accept Change.");
        }

        if (interaction.Event == "Submit")
        {
            if (role == "InputEditor" && kind == "ComboBox")
            {
                var query = interaction.Value ?? state.Query ?? "";
                var exact = occurrence.Options.FirstOrDefault(option =>
                    string.Equals(option.Id, query, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(option.Label, query, StringComparison.OrdinalIgnoreCase));
                if (exact is null && !occurrence.AllowCustom)
                    return new(Close(session), [], role);
                var result = Commit(exact?.Id ?? query);
                return new(result.Session, result.Scenarios, role);
            }
            if (role == "InputEditor" && kind == "DatePicker")
            {
                var proposed = interaction.Value ?? state.DraftValue ?? current;
                if (proposed.Length == 0)
                {
                    var cleared = Commit("");
                    return new(cleared.Session, cleared.Scenarios, role);
                }
                if (!DateOnly.TryParseExact(proposed, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var date) || !DateAllowed(occurrence, date))
                    throw new PreviewInteractionException("INVALID_DATE", "Date must be yyyy-MM-dd and within the configured range.");
                var result = Commit(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                return new(result.Session, result.Scenarios, role);
            }
            if (role == "InputEditor" && kind == "TimePicker")
            {
                var proposed = interaction.Value ?? state.DraftValue ?? current;
                if (proposed.Length == 0)
                {
                    var cleared = Commit("");
                    return new(cleared.Session, cleared.Scenarios, role);
                }
                if (!TimeOnly.TryParse(proposed, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var time) || !TimeAllowed(occurrence, time, false))
                    throw new PreviewInteractionException("INVALID_TIME", "Time must be HH:mm and within the configured range.");
                var result = Commit(time.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
                return new(result.Session, result.Scenarios, role);
            }
            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", $"Role '{role}' does not accept Submit.");
        }

        throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Unsupported disclosure interaction.");
    }

    private static DisclosureExecutionResult HandleDisclosureKey(DocumentPreview preview, PreviewRuntimeProjection projection,
        PreviewSession session, DisclosureControlPartOccurrence occurrence, ControlInteraction interaction,
        string key, PreviewDisclosureState state, string current, string role,
        Func<PreviewSession, PreviewDisclosureState, PreviewSession> open)
    {
        var id = interaction.NodeId;
        var kind = occurrence.Kind;
        if (key == "Escape" || key == "Tab")
            return new(session.CloseControlPopup(id), [], role);
        if (kind == "ColorPicker")
        {
            if (!state.Expanded && key is ("Enter" or "Space" or "ArrowDown"))
                return new(open(session, state with { DraftValue = current }), [], role);
            if (key == "Enter" && state.Expanded)
            {
                var draft = state.DraftValue ?? current;
                if (!System.Text.RegularExpressions.Regex.IsMatch(draft, "^#[0-9A-Fa-f]{8}$"))
                    throw new PreviewInteractionException("INVALID_COLOR", "Apply requires a valid #RRGGBBAA color.");
                var next = session.WithInput(id, draft.ToUpperInvariant());
                var scenarios = next.MatchingScenarios(id, PreviewEvent.Change);
                if (!string.Equals(current, draft, StringComparison.OrdinalIgnoreCase))
                    next = next.Trigger(id, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
                return new(next.CloseControlPopup(id), scenarios, role);
            }
            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ColorPicker supports Enter, Escape and Tab.");
        }

        if (!state.Expanded)
        {
            if (key is "ArrowDown" or "ArrowUp" or "Enter" or "Space")
            {
                var next = open(session, state);
                return new(next, [], role);
            }
            if (kind == "ComboBox" && key.Length == 1 && !char.IsControl(key[0]))
            {
                var proposed = state with { Query = key, Expanded = true, ActiveKey = null };
                return new(open(session, proposed), [], role);
            }
            if (kind == "Select" && key.Length == 1 && !char.IsControl(key[0]))
            {
                var query = key;
                var match = occurrence.Options.FirstOrDefault(option =>
                    option.Label.StartsWith(query, StringComparison.OrdinalIgnoreCase));
                return new(open(session, state with { Query = query, ActiveKey = match?.Id }), [], role);
            }
            return new(session, [], role);
        }

        var popup = session.OverlayInstances.LastOrDefault(o => o.ControlPopup?.OwnerNodeId == id)?.ControlPopup;
        var items = kind == "TimePicker" && role == "MinuteOption"
            ? popup?.SecondaryDynamicParts ?? []
            : popup?.DynamicParts ?? BuildDynamicParts(occurrence with
        {
            Query = state.Query, ActiveKey = state.ActiveKey, Expanded = true,
            DraftColor = state.DraftValue ?? current, Month = state.Month == 0 ? session.PreviewToday.Month : state.Month,
            Year = state.Year == 0 ? session.PreviewToday.Year : state.Year
        }, state, session.PreviewToday);
        var enabled = items.Where(item => item.Enabled).ToArray();
        if (kind is "Select" or "ComboBox")
        {
            if (key.Length == 1 && !char.IsControl(key[0]) && kind == "ComboBox")
            {
                var proposed = state with { Query = (state.Query ?? "") + key, ActiveKey = null };
                var match = (occurrence with { Query = proposed.Query }).FilteredOptions().FirstOrDefault();
                proposed = proposed with { ActiveKey = match?.Id };
                return new(open(session, proposed), [], role);
            }
            if (key.Length == 1 && !char.IsControl(key[0]) && kind == "Select")
            {
                var query = (state.Query ?? "") + key;
                var match = occurrence.Options.FirstOrDefault(option =>
                    option.Label.StartsWith(query, StringComparison.OrdinalIgnoreCase));
                if (match is null && query.Length > 1)
                {
                    query = key;
                    match = occurrence.Options.FirstOrDefault(option =>
                        option.Label.StartsWith(query, StringComparison.OrdinalIgnoreCase));
                }
                return new(open(session, state with { Query = query, ActiveKey = match?.Id }), [], role);
            }
            if (enabled.Length == 0) return new(session, [], role);
            var index = Array.FindIndex(enabled, item => item.Key == state.ActiveKey);
            var target = key switch
            {
                "ArrowDown" => enabled[Math.Clamp(index < 0 ? 0 : index + 1, 0, enabled.Length - 1)],
                "ArrowUp" => enabled[Math.Clamp(index < 0 ? enabled.Length - 1 : index - 1, 0, enabled.Length - 1)],
                "Home" => enabled[0],
                "End" => enabled[^1],
                _ => null
            };
            if (target is not null)
                return new(open(session, state with { ActiveKey = target.Key }), [], role);
            if (key is "Enter" or "Space" && state.ActiveKey is { } active)
            {
                var item = enabled.FirstOrDefault(part => part.Key == active);
                if (item is null) return new(session, [], role);
                if (kind == "Select" || kind == "ComboBox")
                {
                    var value = item.Value;
                    var changed = !string.Equals(current, value, StringComparison.Ordinal);
                    var next = changed ? session.WithInput(id, value) : session;
                    var scenarios = changed ? next.MatchingScenarios(id, PreviewEvent.Change) : [];
                    if (changed) next = next.Trigger(id, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
                    return new(next.CloseControlPopup(id), scenarios, role);
                }
            }
            return new(session, [], role);
        }

        if (kind == "DatePicker")
        {
            var active = DateOnly.TryParseExact(state.ActiveKey ?? current, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
                ? date : session.PreviewToday;
            static DateOnly ShiftDays(DateOnly date, int days) =>
                DateOnly.FromDayNumber((int)Math.Clamp((long)date.DayNumber + days,
                    DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber));
            static DateOnly ShiftMonths(DateOnly date, int months)
            {
                try { return date.AddMonths(months); }
                catch (ArgumentOutOfRangeException) { return months < 0 ? DateOnly.MinValue : DateOnly.MaxValue; }
            }
            var weekOffset = occurrence.WeekStartsOn == "Sunday" ? (int)active.DayOfWeek : ((int)active.DayOfWeek + 6) % 7;
            DateOnly moved = key switch
            {
                "ArrowLeft" => ShiftDays(active, -1), "ArrowRight" => ShiftDays(active, 1),
                "ArrowUp" => ShiftDays(active, -7), "ArrowDown" => ShiftDays(active, 7),
                "PageUp" => ShiftMonths(active, -1), "PageDown" => ShiftMonths(active, 1),
                "Home" => ShiftDays(active, -weekOffset),
                "End" => ShiftDays(active, 6 - weekOffset),
                _ => active
            };
            if (key is "Enter" or "Space")
            {
                if (!DateAllowed(occurrence, active))
                    throw new PreviewInteractionException("INVALID_DATE", "The active date is outside the configured range.");
                var value = active.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var changed = !string.Equals(current, value, StringComparison.Ordinal);
                var next = changed ? session.WithInput(id, value) : session;
                var scenarios = changed ? next.MatchingScenarios(id, PreviewEvent.Change) : [];
                if (changed) next = next.Trigger(id, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
                return new(next.CloseControlPopup(id), scenarios, role);
            }
            if (moved != active)
                return new(open(session, state with { ActiveKey = moved.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Month = moved.Month, Year = moved.Year }), [], role);
            return new(session, [], role);
        }

        if (kind == "TimePicker")
        {
            if (enabled.Length == 0) return new(session, [], role);
            if (role == "TimeOption")
            {
                var optionIndex = Array.FindIndex(enabled, item => item.Key == state.ActiveKey);
                if (key is "ArrowDown" or "ArrowUp")
                {
                    var targetIndex = Math.Clamp(optionIndex + (key == "ArrowDown" ? 1 : -1), 0, enabled.Length - 1);
                    return new(open(session, state with { ActiveKey = enabled[targetIndex].Key }), [], role);
                }
                if (key == "Enter" && state.ActiveKey is { } active)
                {
                    var item = enabled.FirstOrDefault(part => part.Key == active);
                    if (item is null) return new(session, [], role);
                    var changed = !string.Equals(current, item.Value, StringComparison.Ordinal);
                    var next = changed ? session.WithInput(id, item.Value) : session;
                    var scenarios = changed ? next.MatchingScenarios(id, PreviewEvent.Change) : [];
                    if (changed) next = next.Trigger(id, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
                    return new(next.CloseControlPopup(id), scenarios, role);
                }
                return new(session, [], role);
            }
            if (role == "InputEditor" && key == "Enter")
            {
                var draftText = state.DraftValue ?? current;
                if (!TimeOnly.TryParse(draftText, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var draft) || !TimeAllowed(occurrence, draft))
                    throw new PreviewInteractionException("INVALID_TIME", "Enter requires a valid time within the configured range.");
                var changed = !string.Equals(current, draft.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
                var next = changed ? session.WithInput(id, draft.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)) : session;
                var scenarios = changed ? next.MatchingScenarios(id, PreviewEvent.Change) : [];
                if (changed) next = next.Trigger(id, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
                return new(next.CloseControlPopup(id), scenarios, role);
            }

            var prefix = role == "MinuteOption" ? "minute:" : "hour:";
            var activeKey = state.ActiveKey?.StartsWith(prefix, StringComparison.Ordinal) == true
                ? state.ActiveKey[prefix.Length..] : enabled.FirstOrDefault(item => item.Selected)?.Key ?? enabled[0].Key;
            var index = Array.FindIndex(enabled, item => item.Key == activeKey);
            if (key is "ArrowDown" or "ArrowUp" or "Home" or "End")
            {
                var targetIndex = key switch
                {
                    "Home" => 0, "End" => enabled.Length - 1,
                    "ArrowDown" => Math.Clamp(index + 1, 0, enabled.Length - 1),
                    _ => Math.Clamp(index - 1, 0, enabled.Length - 1)
                };
                var item = enabled[targetIndex];
                if (role == "InputEditor")
                {
                    var existingTime = TimeOnly.TryParse(state.DraftValue ?? current, out var time) ? time : new TimeOnly(12, 0);
                    var hour = int.Parse(item.Key, System.Globalization.CultureInfo.InvariantCulture);
                    var candidate = new TimeOnly(hour, ClampMinute(occurrence, hour, existingTime.Minute));
                    return new(open(session, state with { ActiveKey = prefix + item.Key, DraftValue = candidate.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), IsDirty = true }), [], role);
                }
                return new(open(session, state with { ActiveKey = prefix + item.Key }), [], role);
            }
            if (key == "Enter")
            {
                var item = enabled.FirstOrDefault(part => part.Key == activeKey);
                if (item is null) return new(session, [], role);
                var draftTime = TimeOnly.TryParse(state.DraftValue, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var draft) ? draft :
                    TimeOnly.TryParse(current, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var existing) ? existing : new TimeOnly(12, 0);
                if (role == "HourOption")
                {
                    var selectedHour = int.Parse(item.Key, System.Globalization.CultureInfo.InvariantCulture);
                    var candidate = new TimeOnly(selectedHour, ClampMinute(occurrence, selectedHour, draftTime.Minute));
                    if (!TimeAllowed(occurrence, candidate))
                        throw new PreviewInteractionException("INVALID_TIME", "The selected hour is outside the allowed time range.");
                    return new(open(session, state with
                    {
                        DraftValue = candidate.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                        IsDirty = true, ActiveKey = "minute:" + candidate.Minute.ToString("00", System.Globalization.CultureInfo.InvariantCulture)
                    }), [], role);
                }
                if (role == "MinuteOption")
                {
                    var candidate = new TimeOnly(draftTime.Hour, int.Parse(item.Key, System.Globalization.CultureInfo.InvariantCulture));
                    if (!TimeAllowed(occurrence, candidate))
                        throw new PreviewInteractionException("INVALID_TIME", "The selected time is outside the allowed range.");
                    var value = candidate.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                    var changed = !string.Equals(current, value, StringComparison.Ordinal);
                    var next = changed ? session.WithInput(id, value) : session;
                    var scenarios = changed ? next.MatchingScenarios(id, PreviewEvent.Change) : [];
                    if (changed) next = next.Trigger(id, PreviewEvent.Change, sourceSurfaceId: interaction.TargetSurfaceId);
                    return new(next.CloseControlPopup(id), scenarios, role);
                }
            }
        }
        return new(session, [], role);
    }

    private static PreviewDynamicPart[] BuildWeekdayParts(DisclosureControlPartOccurrence occurrence)
    {
        var labels = occurrence.WeekStartsOn == "Sunday"
            ? new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" }
            : new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        return labels.Select(label => new PreviewDynamicPart(
            DisclosureControlPartOccurrence.StablePartId(occurrence.ControlId, "WeekdayHeader", label),
            label, label, label, true, false, false)).ToArray();
    }

    private static PreviewDynamicPart[] BuildHourParts(DisclosureControlPartOccurrence occurrence, PreviewDisclosureState state)
    {
        var time = TimeOnly.TryParse(occurrence.DraftTime, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var draft) ? draft :
            TimeOnly.TryParse(occurrence.Value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var current) ? current : new TimeOnly(12, 0);
        var activeHour = state.ActiveKey?.StartsWith("hour:", StringComparison.Ordinal) == true
            ? state.ActiveKey[5..] : time.Hour.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        return Enumerable.Range(0, 24).Select(hour =>
        {
            var key = hour.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            var label = occurrence.HourCycle == "12"
                ? $"{(hour % 12 == 0 ? 12 : hour % 12):00} {(hour < 12 ? "AM" : "PM")}" : key;
            var allowed = HourAllowed(occurrence, hour);
            return new PreviewDynamicPart(DisclosureControlPartOccurrence.StablePartId(occurrence.ControlId, "HourOption", key),
                key, key, label, allowed && occurrence.Enabled, hour == time.Hour, key == activeHour);
        }).ToArray();
    }

    private static PreviewDynamicPart[] BuildMinuteParts(DisclosureControlPartOccurrence occurrence, PreviewDisclosureState state)
    {
        var time = TimeOnly.TryParse(occurrence.DraftTime, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var draft) ? draft :
            TimeOnly.TryParse(occurrence.Value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var current) ? current : new TimeOnly(12, 0);
        var activeMinute = state.ActiveKey?.StartsWith("minute:", StringComparison.Ordinal) == true
            ? state.ActiveKey[7..] : time.Minute.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        var step = Math.Clamp(occurrence.MinuteStep, 1, 60);
        return Enumerable.Range(0, (60 + step - 1) / step).Select(index => index * step).Where(minute => minute < 60)
            .Select(minute =>
            {
                var key = minute.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                var candidate = new TimeOnly(time.Hour, minute);
                return new PreviewDynamicPart(DisclosureControlPartOccurrence.StablePartId(occurrence.ControlId, "MinuteOption", key),
                    key, key, key, TimeAllowed(occurrence, candidate) && occurrence.Enabled,
                    minute == time.Minute, key == activeMinute);
            }).ToArray();
    }

    private static bool HourAllowed(DisclosureControlPartOccurrence occurrence, int hour)
    {
        var step = Math.Clamp(occurrence.MinuteStep, 1, 60);
        return Enumerable.Range(0, (60 + step - 1) / step)
            .Select(index => index * step).Where(minute => minute < 60)
            .Any(minute => TimeAllowed(occurrence, new TimeOnly(hour, minute)));
    }

    private static int ClampMinute(DisclosureControlPartOccurrence occurrence, int hour, int minute)
    {
        var step = Math.Clamp(occurrence.MinuteStep, 1, 60);
        var candidates = Enumerable.Range(0, (60 + step - 1) / step).Select(index => index * step).Where(value => value < 60);
        var allowed = candidates.Where(value => TimeAllowed(occurrence, new TimeOnly(hour, value))).ToArray();
        return allowed.Length == 0 ? minute : allowed.OrderBy(value => Math.Abs(value - minute)).First();
    }

    private static bool TimeAllowed(DisclosureControlPartOccurrence occurrence, TimeOnly time, bool enforceStep = true)
    {
        var minimum = TimeOnly.TryParse(occurrence.MinimumTime, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var min) ? min : (TimeOnly?)null;
        var maximum = TimeOnly.TryParse(occurrence.MaximumTime, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var max) ? max : (TimeOnly?)null;
        var step = Math.Clamp(occurrence.MinuteStep, 1, 60);
        return (!enforceStep || time.Minute % step == 0 && time.Second == 0) &&
            (minimum is null || time >= minimum.Value) && (maximum is null || time <= maximum.Value);
    }

    private static PreviewDynamicPart[] BuildDynamicParts(DisclosureControlPartOccurrence occurrence,
        PreviewDisclosureState state, DateOnly today)
    {
        var ownerId = occurrence.ControlId;
        PreviewDynamicPart Item(string role, string key, string value, string label,
            bool enabled = true, bool selected = false, bool active = false, string? itemState = null) =>
            new(DisclosureControlPartOccurrence.StablePartId(ownerId, role, key), key, value, label,
                enabled && occurrence.Enabled, selected, active, itemState);

        if (occurrence.Kind is "Select" or "ComboBox")
        {
            var options = occurrence.Kind == "ComboBox" ? occurrence.FilteredOptions() : occurrence.Options;
            return options.Select(option => Item("OptionItem", option.Id, option.Id, option.Label,
                selected: option.Id == occurrence.Value, active: option.Id == state.ActiveKey)).ToArray();
        }
        if (occurrence.Kind == "DatePicker")
        {
            var month = state.Month is >= 1 and <= 12 && state.Year is >= 1 and <= 9999
                ? new DateOnly(state.Year, state.Month, 1) : new DateOnly(today.Year, today.Month, 1);
            var offset = occurrence.WeekStartsOn == "Sunday"
                ? (int)month.DayOfWeek : ((int)month.DayOfWeek + 6) % 7;
            var firstDayNumber = Math.Max(DateOnly.MinValue.DayNumber, month.DayNumber - offset);
            return Enumerable.Range(0, 42).Select(index => firstDayNumber + index)
                .Where(dayNumber => dayNumber <= DateOnly.MaxValue.DayNumber)
                .Select(dayNumber =>
            {
                var date = DateOnly.FromDayNumber(dayNumber);
                var key = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var stateName = date == today ? "Today" : date.Month != month.Month ? "AdjacentMonth" : null;
                return Item("CalendarDay", key, key, date.Day.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    DateAllowed(occurrence, date), key == occurrence.Value, key == state.ActiveKey, stateName);
            }).ToArray();
        }
        if (occurrence.Kind == "TimePicker")
        {
            var step = Math.Clamp(occurrence.MinuteStep, 1, 60);
            var times = Enumerable.Range(0, 24)
                .SelectMany(hour => Enumerable.Range(0, (60 + step - 1) / step)
                    .Select(index => index * step).Where(minute => minute < 60)
                    .Select(minute => hour * 60 + minute)).ToArray();
            return times.Select(minute =>
            {
                var time = TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minute));
                var key = time.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                var label = occurrence.HourCycle == "12"
                    ? $"{(time.Hour % 12 == 0 ? 12 : time.Hour % 12):00}:{time.Minute:00} {(time.Hour < 12 ? "AM" : "PM")}"
                    : key;
                var allowed = TimeAllowed(occurrence, time);
                return Item("TimeOption", key, key, label, allowed, key == occurrence.Value, key == state.ActiveKey);
            }).ToArray();
        }
        if (occurrence.Kind == "ColorPicker")
        {
            var colors = occurrence.Swatches.Count > 0 ? occurrence.Swatches :
                ["#000000FF", "#FFFFFFFF", "#FF0000FF", "#00FF00FF", "#0000FFFF", "#FFFF00FF", "#FF00FFFF", "#00FFFFFF"];
            return colors.Select(color => Item("PresetSwatch", color, color, color,
                selected: string.Equals(color, occurrence.Value, StringComparison.OrdinalIgnoreCase),
                active: color == state.ActiveKey)).ToArray();
        }
        return [];
    }

    private static OverlayConfiguration PopupConfiguration(string kind)
    {
        var width = kind switch { "DatePicker" => 280d, "TimePicker" => 200d, "ColorPicker" => 320d, _ => 240d };
        var height = kind switch { "DatePicker" => 320d, "TimePicker" => 320d, "ColorPicker" => 360d, _ => 240d };
        return new OverlayConfiguration
        {
            PlacementMode = OverlayPlacementMode.Anchor, Placement = OverlayPlacement.BottomStart,
            OverflowStrategy = OverlayOverflowStrategy.FlipAndShift,
            WidthMode = FigVam.Domain.Layout.LayoutSizeMode.Fixed,
            HeightMode = FigVam.Domain.Layout.LayoutSizeMode.Fixed,
            Width = width, Height = height, MaxHeight = 420, MaxWidth = 480,
            MatchAnchorWidth = kind is "Select" or "ComboBox",
            Modal = false, Interactive = true, DismissOnEscape = true,
            OutsideClickPolicy = OverlayOutsideClickPolicy.DismissAndPassThrough
        };
    }

    private static DateOnly SafeMonth(PreviewDisclosureState state, string current, DateOnly today)
    {
        if (state.Month is >= 1 and <= 12 && state.Year is >= 1 and <= 9999)
            return new DateOnly(state.Year, state.Month, 1);
        return DateOnly.TryParseExact(current, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date) ? new DateOnly(date.Year, date.Month, 1) :
            new DateOnly(today.Year, today.Month, 1);
    }

    private static bool DateAllowed(DisclosureControlPartOccurrence occurrence, DateOnly date)
    {
        var min = DateOnly.TryParseExact(occurrence.MinimumDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var minimum) ? minimum : (DateOnly?)null;
        var max = DateOnly.TryParseExact(occurrence.MaximumDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var maximum) ? maximum : (DateOnly?)null;
        return (min is null || date >= min.Value) && (max is null || date <= max.Value);
    }

    private static string WithAlpha(string color, double alpha)
    {
        var value = (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        return color[..7] + value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string WithHue(string color, double hue)
    {
        var r = byte.Parse(color.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) / 255d;
        var g = byte.Parse(color.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) / 255d;
        var b = byte.Parse(color.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var lightness = (max + min) / 2;
        var saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * lightness - 1));
        var h = (Math.Clamp(hue, 0, 360) % 360) / 60;
        var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var x = chroma * (1 - Math.Abs(h % 2 - 1));
        var (rr, gg, bb) = h switch
        {
            < 1 => (chroma, x, 0d), < 2 => (x, chroma, 0d), < 3 => (0d, chroma, x),
            < 4 => (0d, x, chroma), < 5 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        var m = lightness - chroma / 2;
        string Hex(double component) => ((byte)Math.Round((component + m) * 255)).ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
        return "#" + Hex(rr) + Hex(gg) + Hex(bb) + color[7..9];
    }

    private static string ToggleValue(TogglePartOccurrence toggle, PreviewDemoValue current) =>
        toggle.Kind switch
        {
            "RadioButton" => "true",
            "Switch" => current is PreviewBooleanValue { Value: true } ? "false" : "true",
            "Checkbox" => current switch
            {
                PreviewCheckboxValue { Value: false } => "true",
                PreviewCheckboxValue { Value: true } when toggle.AllowIndeterminate => "indeterminate",
                _ => "false"
            },
            _ => throw new InvalidOperationException("Unsupported toggle kind.")
        };

    private static PreviewSession SetNumericInput(PreviewSession session, Guid nodeId, string value)
    {
        try { return session.WithInput(nodeId, value); }
        catch (InvalidOperationException)
        { throw new PreviewInteractionException("INVALID_NUMERIC_VALUE", "Value must be finite and satisfy the control's range and step."); }
    }

}
