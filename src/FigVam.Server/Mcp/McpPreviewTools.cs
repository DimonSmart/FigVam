using System.ComponentModel;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

public sealed record McpPreviewEvent(Guid NodeId, string Event, string? Value = null, string? Role = null, Guid? TabId = null);

[McpServerToolType]
public sealed class McpPreviewTools(IHttpContextAccessor accessor, IDocumentStructureQueries queries,
    IDocumentPreviewFactory previews, IDocumentStateReader reader, INodeProfile profile, HeadlessPreviewCapture capture)
{
    [McpServerTool(Name = "simulate_preview", ReadOnly = true),
     Description("Replay up to 128 events on an isolated Preview. Click, Change and Submit target controls; optional role ClickSurface, Increment, Decrement, ValueEditor or Header addresses functional parts (Header requires tabId). Hover, Pressed, Focused, Default or SetState set transient part states without actions. Omit role for Button (equivalent to ClickSurface). SetState takes a comma-separated flag list in value. Empty events discovers functional parts. Returns trace, values, availability and diagnostics. includeImage renders the final state. Does not modify the document; password values are not returned.")]
    public async Task<CallToolResult> SimulatePreview(Guid screenId, IReadOnlyList<McpPreviewEvent> events,
        string theme = "Light", bool includeImage = false, long? revision = null, CancellationToken ct = default)
    {
        if (theme is not ("Light" or "Dark")) return McpReadTools.Result("INVALID_THEME", null);
        if (events is null || events.Count > 128 ||
            events.Any(e => e is null || e.NodeId == Guid.Empty || string.IsNullOrEmpty(e.Event) || e.Event.Length > 32 || e.Role?.Length > 32 || e.TabId == Guid.Empty || e.Value?.Length > 4096))
            return McpReadTools.Result("INVALID_PREVIEW_REQUEST", null);

        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var actor = new DocumentActor(grant.UserId);
        var screen = await queries.QueryAsync(grant.DocumentId, new("screen", screenId, Fields: "dimensions", Revision: revision), actor, ct);
        if (screen.Response is null) return McpReadTools.Result(screen.Code, null);
        var dimensions = screen.Response.Items.Single().Dimensions!;
        var pinned = screen.Response.Revision;
        var created = await previews.CreateAsync(grant.DocumentId, pinned,
            new(screenId, null, null, Enum.Parse<TokenTheme>(theme), new(dimensions.Width, dimensions.Height)), actor, ct);
        if (created.Preview is not { } preview)
            return McpReadTools.Result(created.Code, null);
        var read = await reader.ReadAsync(grant.DocumentId, pinned, ct);
        if (read.State is not { } state) return McpReadTools.Result(read.Code, null);
        var selected = PortableUiProfileResolver.Require(state.Document.Profile, profile);
        var resolver = new DesignStyleResolver(state.Document, selected);
        var nodes = state.Document.Nodes.ToDictionary(n => n.Id);
        var session = preview.Session;
        var steps = new List<object>();
        var diagnostics = new List<object>();
        bool failed = false;
        var partStates = new Dictionary<(Guid NodeId, string? Role, Guid? TabId), ControlPartStateOverride>();

        foreach (var interaction in events)
        {
            ct.ThrowIfCancellationRequested();
            var before = session.Selection.ScreenId;
            try
            {
                var projection = PreviewRuntimeProjection.Create(state.Document, selected, session, partStates.Values.ToArray());
                var next = session;
                IReadOnlyList<PreviewScenario> scenarios = [];
                string? resolvedRole = interaction.Role;
                Guid? resolvedTabId = interaction.TabId;
                if (interaction.Event is "Hover" or "Pressed" or "Focused" or "Default" or "SetState")
                {
                    var requested = interaction.Event == "SetState" ? interaction.Value ?? "" : interaction.Event;
                    var address = new ControlPartStateOverride(interaction.NodeId, interaction.Role, requested, interaction.TabId);
                    if (!address.TryFlags(out var flags) || interaction.Event != "SetState" && interaction.Value is not null)
                        throw new PreviewInteractionException("INVALID_PART_STATE", "Only Default, Hover, Pressed and Focused are supported.");
                    address = projection.ResolveState(address);
                    resolvedRole = address.Role;
                    resolvedTabId = address.TabId;
                    var key = (address.NodeId, address.Role, address.TabId);
                    if (address.Flags == ControlVisualState.Default) partStates.Remove(key);
                    else partStates[key] = address;
                }
                else
                {
                    var owner = projection.RequireControl(interaction.NodeId);
                    var kind = owner.NumericTemplateOwner ? "NumericInput" : owner.TabControl is not null ? "TabControl" : owner.Kind;
                    if (interaction.Event is not ("Click" or "Change" or "Submit"))
                        throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "The requested event is not supported.");
                    var @event = Enum.Parse<PreviewEvent>(interaction.Event);
                    if (interaction.Role is { } role)
                    {
                        var part = projection.RequirePart(interaction.NodeId, role, interaction.TabId);
                        if (role == "ClickSurface" && part.Kind == "Button")
                        {
                            if (@event != PreviewEvent.Click || interaction.Value is not null)
                                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "ClickSurface accepts Click without a value.");
                            scenarios = next.MatchingScenarios(interaction.NodeId, @event);
                            next = next.Trigger(interaction.NodeId, @event);
                        }
                        else if (part.NumericPart is { } numeric)
                        {
                            if (role is "Increment" or "Decrement")
                            {
                                if (@event != PreviewEvent.Click || interaction.Value is not null)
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
                            next = next.Trigger(interaction.NodeId, @event);
                        }
                        else if (part.TabHeader is { } header)
                        {
                            if (@event != PreviewEvent.Click || interaction.Value is not null)
                                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Header accepts Click without a value.");
                            scenarios = session.MatchingScenarios(interaction.NodeId, PreviewEvent.Change);
                            next = session.SelectTab(interaction.NodeId, header.TabId);
                            if (ReferenceEquals(next, session)) scenarios = [];
                        }
                    }
                    else
                    {
                        if (interaction.TabId is not null || !selected.SupportsPreviewEvent(kind, @event))
                            throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "The event is not supported by this node kind.");
                        if (session.IsTabControl(interaction.NodeId) && @event == PreviewEvent.Change)
                        {
                            if (!Guid.TryParse(interaction.Value, out var tabId))
                                throw new PreviewInteractionException("TAB_ID_REQUIRED", "Tab Change requires a tab ID.");
                            projection.RequireLegacyAction(interaction.NodeId, @event, tabId);
                            scenarios = session.MatchingScenarios(interaction.NodeId, @event);
                            next = session.SelectTab(interaction.NodeId, tabId);
                            if (ReferenceEquals(next, session)) scenarios = [];
                        }
                        else
                        {
                            projection.RequireLegacyAction(interaction.NodeId, @event);
                            if (interaction.Value is not null)
                            {
                                if (@event != PreviewEvent.Change || !selected.SupportsDemoValue(kind))
                                    throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "A value can only be supplied for Change on a demo input.");
                                next = kind == "NumericInput" ? SetNumericInput(next, interaction.NodeId, interaction.Value)
                                    : next.WithInput(interaction.NodeId, interaction.Value);
                            }
                            scenarios = next.MatchingScenarios(interaction.NodeId, @event);
                            next = next.Trigger(interaction.NodeId, @event);
                        }
                    }
                }
                if (next.Overlays.Count > 32) throw new PreviewInteractionException("PREVIEW_OVERLAY_LIMIT", "Preview overlay limit exceeded.");
                if (next.Selection.ScreenId != before || !next.Overlays.SequenceEqual(session.Overlays) ||
                    scenarios.SelectMany(s => s.Actions).Any(a => a is ResetPreview))
                    partStates.Clear();
                if (!ReferenceEquals(next, session) && partStates.Count > 0)
                {
                    var updated = PreviewRuntimeProjection.Create(state.Document, selected, next, partStates.Values.ToArray());
                    foreach (var (key, address) in partStates.ToArray())
                    {
                        try { updated.ResolveState(address); }
                        catch (PreviewInteractionException) { partStates.Remove(key); }
                    }
                }
                session = next;
                steps.Add(new { interaction.NodeId, interaction.Event, role = resolvedRole, tabId = resolvedTabId, status = "Completed", screenIdBefore = before,
                    screenIdAfter = session.Selection.ScreenId, scenarioIds = scenarios.Select(s => s.Id).ToArray(),
                    executedActions = scenarios.SelectMany(s => s.Actions).Select(ActionSummary).ToArray() });
            }
            catch (InvalidOperationException error)
            {
                failed = true;
                var specific = error as PreviewInteractionException;
                var code = specific?.Code ?? "INVALID_PREVIEW_EVENT";
                steps.Add(new { interaction.NodeId, interaction.Event, interaction.Role, interaction.TabId, status = "Rejected", code });
                diagnostics.Add(new { code, interaction.NodeId, interaction.Event, interaction.Role, interaction.TabId,
                    message = specific?.Message ?? "Event is outside the active screen or its scenario cannot execute." });
                break;
            }
        }

        bool Password(Guid id)
        {
            if (session.IsTabControl(id) || session.TypedValues.GetValueOrDefault(id) is PreviewNumberValue) return false;
            // Derived input types may be overridden by component parameters.
            if (session.SourceNodeId(id) != id || !nodes.TryGetValue(id, out var node)) return true;
            if (node.Kind != "TextInput") return false;
            // Do not expose a value entered while a variant displayed this node as a password.
            if (state.Document.Screens.SelectMany(s => s.Variants).SelectMany(v => v.Overrides)
                .Any(o => o.NodeId == id && o.Property == "inputType" && o.Value is NodeEnumValue { Value: "Password" })) return true;
            try
            {
                return resolver.EffectiveNode(node, session.Selection.Theme).GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" };
            }
            catch (DesignStyleException) { return true; }
        }

        var functionalParts = Array.Empty<object>();
        var functionalPartsTotal = 0;
        try
        {
            var projection = PreviewRuntimeProjection.Create(state.Document, selected, session, partStates.Values.ToArray());
            var parts = projection.Nodes.Where(n => n.NumericPart is not null || n.TabHeader is not null || n.Kind == "Button" && !n.TemplateVisual).ToArray();
            functionalPartsTotal = parts.Length;
            functionalParts = parts.Take(128).Select(n => DescribePart(n, partStates.Values)).ToArray();
        }
        catch (PreviewInteractionException error)
        {
            failed = true;
            diagnostics.Add(new { code = error.Code, message = error.Message });
        }
        var simulationStatus = failed ? "Rejected" : "Completed";
        ScreenCaptureResult? image = null;
        if (includeImage && !failed)
        {
            var values = session.Values.ToDictionary(pair => pair.Key, pair => Password(pair.Key) && pair.Value is not null
                ? new string('•', pair.Value.Length) : pair.Value);
            image = await capture.CaptureAsync(grant, pinned, session, values, ct, new(PartStates: partStates.Values.ToArray()));
            if (image.Png is null)
            {
                failed = true;
                diagnostics.Add(new { code = image.Code, message = RenderMessage(image.Code) });
            }
        }
        if (grant.CaptureRevoked.IsCancellationRequested ||
            !await McpServiceRegistration.CanEditAsync(accessor.HttpContext!.RequestServices, grant.DocumentId, grant.UserId, ct) ||
            grant.CaptureRevoked.IsCancellationRequested)
            return McpReadTools.Result("ACCESS_DENIED", null);
        var render = new { status = !includeImage ? "NotRequested" : image is null ? "Skipped" : image.Png is null ? "Failed" : "Completed",
            code = image?.Code };
        var response = new { status = failed ? "Rejected" : "Completed", simulationStatus, render, revision = pinned,
            initialScreenId = screenId, activeScreenId = session.Selection.ScreenId, theme = session.Selection.Theme,
            session.Selection.VariantId, session.Selection.DatasetId, session.Overlays, steps, diagnostics,
            partStates = partStates.Values.ToArray(), functionalParts, functionalPartsTotal,
            demoValues = session.Values.Where(pair => !Password(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value) };
        var result = McpReadTools.Result("OK", response);
        if (image?.Png is { } png && !failed && result.IsError != true)
            return new CallToolResult { StructuredContent = result.StructuredContent,
                Content = [ImageContentBlock.FromBytes(png, "image/png"), .. result.Content] };
        return new CallToolResult { StructuredContent = result.StructuredContent, Content = result.Content,
            IsError = failed || result.IsError == true };
    }

    private static PreviewSession SetNumericInput(PreviewSession session, Guid nodeId, string value)
    {
        try { return session.WithInput(nodeId, value); }
        catch (InvalidOperationException)
        { throw new PreviewInteractionException("INVALID_NUMERIC_VALUE", "Value must be finite and satisfy the control's range and step."); }
    }

    private static object DescribePart(NodeStructure node, IEnumerable<ControlPartStateOverride> states)
    {
        if (node.NumericPart is { } numeric)
        {
            var state = states.LastOrDefault(s => s.NodeId == numeric.ControlId && s.Role == numeric.Role)?.Flags ?? ControlVisualState.Default;
            state = NumericInputTemplateContext.PartState(numeric.Role, state, numeric.Value, numeric.Minimum, numeric.Maximum,
                numeric.ControlEnabled, numeric.Invalid, numeric.Step);
            if (state.HasFlag(ControlVisualState.Disabled)) state &= ControlVisualState.Disabled | ControlVisualState.Invalid;
            return new { nodeId = numeric.ControlId, numeric.Role, numeric.Enabled, numeric.ControlEnabled, numeric.Value,
                numeric.Minimum, numeric.Maximum, numeric.Step, numeric.Invalid, numeric.CanIncrement, numeric.CanDecrement,
                state = state.ToString(), actions = ActionsForRole(numeric.Role), availableActions = AvailableActions(numeric.Role, numeric.Enabled) };
        }
        if (node.Kind == "Button" && !node.TemplateVisual)
        {
            var enabled = node.Properties.GetValueOrDefault("enabled") is not NodeBooleanValue { Value: false };
            var state = enabled ? states.LastOrDefault(s => s.NodeId == node.Id && s.Role == "ClickSurface")?.Flags ?? ControlVisualState.Default : ControlVisualState.Disabled;
            return new { nodeId = node.Id, role = "ClickSurface", roleOptional = true, enabled, state = state.ToString(), actions = ActionsForRole("ClickSurface"), availableActions = AvailableActions("ClickSurface", enabled) };
        }
        var header = node.TabHeader!;
        var headerState = states.LastOrDefault(s => s.NodeId == header.ControlId && s.Role == "Header" && s.TabId == header.TabId)?.Flags ?? ControlVisualState.Default;
        if (header.Selected) headerState |= ControlVisualState.Selected;
        if (!header.Enabled) headerState = (headerState & ControlVisualState.Selected) | ControlVisualState.Disabled;
        return new { nodeId = header.ControlId, role = "Header", header.TabId, header.Title, header.Enabled, header.Selected,
            state = headerState.ToString(), actions = ActionsForRole("Header"), availableActions = AvailableActions("Header", header.Enabled) };
    }

    private static string[] AvailableActions(string role, bool enabled) => enabled ? ActionsForRole(role) : ["Default"];

    internal static string[] ActionsForRole(string role) => role == "ValueEditor"
        ? ["Change", "Submit", "Hover", "Pressed", "Focused", "Default", "SetState"]
        : ["Click", "Hover", "Pressed", "Focused", "Default", "SetState"];

    private static string RenderMessage(string code) => code switch
    {
        "RENDER_UNAVAILABLE" => "Install the matching Playwright Chromium and system dependencies on the server.",
        "CAPTURE_TIMEOUT" => "The independent renderer exceeded its time limit.",
        "IMAGE_TOO_LARGE" => "The final screen exceeds the independent renderer's image limits.",
        _ => "The independent Preview renderer could not render the final state."
    };

    // Do not echo action values (which may contain passwords) in a trace.
    private static object ActionSummary(PreviewAction action) => action switch
    {
        Navigate a => new { type = "navigate", a.ScreenId },
        ShowVariant a => new { type = "showVariant", a.VariantId },
        SetDemoValue a => new { type = "setDemoValue", a.NodeId },
        SelectDataset a => new { type = "selectDataset", a.DatasetId },
        OpenOverlay a => new { type = "openOverlay", a.ScreenId },
        CloseOverlay => new { type = "closeOverlay" },
        ResetPreview => new { type = "resetPreview" },
        _ => new { type = "unknown" }
    };
}
