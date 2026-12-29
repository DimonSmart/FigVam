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
                var disclosure = DisclosureInteractionEngine.Execute(preview, projection, session, owner, interaction, hasValue);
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
                    DisclosureInteractionEngine.Execute(preview, projection, session, owner, new(address.NodeId, "Click",
                        Role: kind is "DatePicker" or "TimePicker" ? "InputEditor" : "Trigger",
                        TargetSurfaceId: address.SurfaceId), false, inspectOpening: true).Session;
                break;
            default: throw new PreviewInteractionException("INVALID_PART_STATE", "This derived state is not supported by the control.");
        }
        return preview.Data.NormalizeSurfaces(next.WithoutSurfaceScope());
    }

    private static IReadOnlyList<ControlPartStateOverride> RetainPartStates(PreviewSession session, IEnumerable<ControlPartStateOverride> states)
        => states.Where(s => session.IsKnownSurface(s.SurfaceId ?? Guid.Empty) &&
            session.IsInteractiveSurface(s.SurfaceId ?? Guid.Empty)).ToArray();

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
