using System.ComponentModel;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

public sealed record McpPreviewEvent(Guid NodeId, string Event, string? Value = null, string? Role = null, Guid? TabId = null, bool HasValue = false, double? PointX = null, double? PointY = null, Guid? TargetSurfaceId = null, string? PartKey = null)
{
    public PreviewCollectionAddress? CollectionAddress { get; init; }
}

public sealed record McpPreviewInspectionTarget(Guid OccurrenceId, string? Role = null, Guid? TabId = null, string? PartKey = null);

[McpServerToolType]
public sealed class McpPreviewTools(IHttpContextAccessor accessor, IDocumentStructureQueries queries,
    PreviewSessionStore sessions, IDocumentStateReader reader, INodeProfile profile, HeadlessPreviewCapture capture)
{
    [McpServerTool(Name = "start_component_playground", ReadOnly = true),
     Description("Start a revision-pinned ephemeral Playground for a component definition or saved instance. Pass sourceInstanceId for the saved instance, whose slots, local properties and overrides are copied into an isolated context. Without variantId the source variant is used unless useSourceVariant=false; ignoreSourceOverrides excludes saved overrides while retaining the source content. Supply slots keyed by declared slot ID, containing ordered items of kind Source (itemId is an originally assigned child), Text, Frame, Image or Component (itemId is a unique client key). Omit a slot to inherit its source content, send [] to empty it. Image uses an existing assetId; Component uses definitionId and optional variantId. Discover component parameters and variants with the existing component tools. Pass typed parameterOverrides keyed by parameter ID, optional variantId and datasetId, theme, and logical container dimensions. Returns a compact session summary with temporary screenId and anchorId. Continue with simulate_preview using sessionId and sessionVersion (omit screenId); use manage_preview_session to inspect, restart, change theme or close. To use an authored control, supply sourceControlId and its exact templateRole (and sourceTabId for IndividualHeader). The actual control properties, assigned templates and tab content are copied. For specialized templates specify templateRole Full, a functional/visual part name, Header or IndividualHeader if the assignment is ambiguous. Incomplete full templates return a visual-only session with role diagnostics when their authored design can be projected; incompatible assignments return an explicit error. Component-local scenarios use the shared runtime; external actions are rejected. Optional datasetFixtureJson replaces the selected dataset only in this experiment without a remote connector; initialVariables maps declared variable IDs to typed values. Optional rootSize sets unbound instance layout properties (width, height, widthMode, heightMode and min/max dimensions); viewport remains the available container. No document changes.")]
    public async Task<CallToolResult> StartComponentPlayground(Guid componentId, long? revision = null,
        Guid? variantId = null, string theme = "Light", double width = 640, double height = 480,
        IReadOnlyDictionary<Guid, ComponentValue>? parameterOverrides = null, Guid? datasetId = null,
        string? templateRole = null, CancellationToken ct = default, Guid? sourceInstanceId = null,
        bool ignoreSourceOverrides = false, bool? useSourceVariant = null,
        IReadOnlyDictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>>? slots = null,
        Guid? sourceControlId = null, Guid? sourceTabId = null,
        IReadOnlyDictionary<string, NodePropertyValue>? controlContext = null, PlaygroundTabSettings? tabs = null,
        string? datasetFixtureJson = null, IReadOnlyDictionary<Guid, PrototypeValue>? initialVariables = null,
        IReadOnlyDictionary<string, NodePropertyValue>? rootSize = null)
    {
        if (theme is not ("Light" or "Dark")) return McpReadTools.Result("INVALID_THEME", null);
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var owner = new PreviewSessionOwner(new DocumentActor(grant.UserId), grant.PreviewScope);
        if (grant.CaptureRevoked.IsCancellationRequested)
            return McpReadTools.Result("ACCESS_DENIED", null);
        var opened = await sessions.StartComponentAsync(grant.DocumentId, revision,
            new(componentId, variantId, Enum.Parse<TokenTheme>(theme), new(width, height), parameterOverrides, datasetId, templateRole,
                sourceInstanceId, ignoreSourceOverrides, useSourceVariant, slots, sourceControlId, sourceTabId, controlContext, tabs, datasetFixtureJson, initialVariables, rootSize),
            owner, linked.Token);
        if (opened.State is not { } snapshot) return McpReadTools.Result(opened.Code, null);
        if (grant.CaptureRevoked.IsCancellationRequested ||
            !await McpServiceRegistration.CanEditAsync(accessor.HttpContext!.RequestServices, grant.DocumentId, grant.UserId, linked.Token))
        {
            await sessions.CloseAsync(grant.DocumentId, snapshot.SessionId, owner, ct);
            return McpReadTools.Result("ACCESS_DENIED", null);
        }
        return McpReadTools.Result("OK", new
        {
            componentId, revision = snapshot.Preview.Revision, sessionId = snapshot.SessionId,
            sessionVersion = snapshot.Version, screenId = snapshot.Preview.Session.Selection.ScreenId,
            anchorId = snapshot.Preview.PlaygroundAnchorId, theme, width, height,
            controlContext = snapshot.Preview.PlaygroundContext, contextBindings = snapshot.Preview.PlaygroundContextBindings,
            templateContract = snapshot.Preview.PlaygroundTemplateContract, templateRole = snapshot.Preview.PlaygroundTemplateRole, sizeFields = snapshot.Preview.PlaygroundSizeFields, datasets = snapshot.Preview.PlaygroundDatasets,
            interactionPoints = snapshot.Preview.Data.InspectPlaygroundInteractionPoints(snapshot.Preview.Session, snapshot.PartStates),
            diagnostics = snapshot.Preview.PlaygroundDiagnostics, visualOnly = snapshot.Preview.PlaygroundDiagnostics is { Count: > 0 }
        });
    }

    [McpServerTool(Name = "simulate_preview", ReadOnly = true),
     Description("Apply up to 128 events per request on an isolated Preview session. The response includes sessionId and sessionVersion. Start with screenId and optionally variantId and datasetId. To continue, omit screenId, revision, variantId and datasetId; pass sessionId, sessionVersion and a fresh operationId for events. The session tracks the active screen itself. If supplied, screenId must be the INITIAL screen, not activeScreenId. Reuse the same operationId and version for retries. ScrollTo and ScrollBy target a scroll container with pointX and pointY in logical units. ScrollIntoView targets a descendant. scrollStates lists the visible ranges and offsets with nodeId and surfaceId, including materialized popup scroll containers. Use targetSurfaceId to disambiguate ScrollTo, ScrollBy and ScrollIntoView; omit it only for a unique visible occurrence. Split sets the temporary ratio of a split Frame (value from 0 to 1). Click, Change and Submit target controls; role addresses a functional part (including Trigger, InputEditor, OptionItem, CalendarDay, HourOption, MinuteOption, TimeOption, ColorField, HexEditor, HueSlider, AlphaSlider, PresetSwatch, Apply and Cancel). Dynamic roles accept partKey (or the value as an alias) to identify an item. KeyDown accepts a key name in value and performs keyboard navigation for disclosure controls. Hover, Pressed, Focused, Default or SetState set transient part states without actions. Hover on a NumericInput arrow disabled by its value limit completes without changing the value or the Disabled state. ScenarioHover, Leave, Focus and ContextMenu execute authored scenarios. ContextMenu accepts pointX and pointY in viewport logical units for event-point placement. Omit role for Button (equivalent to ClickSurface). SetState takes a comma-separated flag list in value. Escape and BackdropClick use the empty UUID as nodeId; targetSurfaceId identifies the surface containing the event target for control and scenario events (empty UUID identifies the base screen); OutsideClick uses it to route dismissal and pass-through. CloseOverlay accepts a runtime overlay ID (empty UUID for the top overlay). Returns overlayInstances and interactiveScreenIds. SetCollectionView targets a keyed repeater; value is a JSON string containing the complete CollectionView configuration (null restores authored view; omitted members use defaults, not a patch). Read collectionViewSchema from get_behavior_schema and the current view from discover_preview_collections. SelectCollectionItem toggles a visible canonical item key (null clears); SelectAllCollectionItems selects all filtered records, including other pages, in Multiple mode. The collections overview and individual collection expose source, filtered and visible counts. Use collectionRepeaterId, collectionItemKey, collectionOffset and collectionLimit to discover record occurrences and their stable keys. Events may specify collectionAddress (repeaterId, itemKey, nodeId) instead of a nonempty nodeId. Use the discovered occurrenceId to disambiguate reused component parts. Nested collections are addressed by their discovered runtime repeater ID. Empty events discovers functional parts; functionalPartOffset and functionalPartLimit page the result (maximum 128). Returns execution status, completedEventCount, trace and separate inspectionDiagnostics. After events execute, unavailable inspection targets, renderer failures or oversized projections do not reject the executed events; a compact response may omit details. Recover session metadata with manage_preview_session Inspect and request details without events. includeBehaviorTrace includes the actual selected branches and changed variable IDs. effectiveNodeIds requests computed properties, up to 32 nodes per surface. previewSurfaceId selects the surface for effective properties (base by default) and functional parts (all interactive surfaces by default). surfaceValues contains per-surface values without password entries. includeImage renders the final state. Does not modify the document; password values are not returned. Summary is the default response mode. Changes reports the net state difference; Inspection returns requested discovery details; Full is diagnostic. Inspection defaults to a compact screen overview when no selectors are supplied. includeFunctionalParts, includeCollections, includeSurfaces and includeScrollStates select sections; effectiveNodeIds targets specific controls.")]
    public async Task<CallToolResult> SimulatePreview(IReadOnlyList<McpPreviewEvent> events,
        [Description("Initial screen ID; required only when starting a session. Omit for continuation.")] Guid? screenId = null,
        string theme = "Light", bool includeImage = false, long? revision = null, CancellationToken ct = default,
        Guid? sessionId = null, long? sessionVersion = null, Guid? operationId = null,
        Guid? variantId = null, Guid? datasetId = null, int functionalPartOffset = 0, int functionalPartLimit = 128,
        bool includeBehaviorTrace = false, IReadOnlyList<Guid>? effectiveNodeIds = null,
        [Description("Inspect exact runtime control roles without dispatching events. Each address has occurrenceId and optional role, tabId and partKey.")]
        IReadOnlyList<McpPreviewInspectionTarget>? effectiveTargets = null, Guid? previewSurfaceId = null,
        Guid? collectionRepeaterId = null, string? collectionItemKey = null, int collectionOffset = 0, int collectionLimit = 64, string responseMode = "Summary", bool? includeFunctionalParts = null,
        bool? includeCollections = null, bool? includeSurfaces = null, bool? includeScrollStates = null)
    {
        if (responseMode is not ("Summary" or "Full" or "Inspection" or "Changes"))
            return McpReadTools.Result("INVALID_QUERY", null, "Expected responseMode Summary, Changes, Inspection or Full.");
        var mode = responseMode;
        if (mode is ("Summary" or "Changes") && (effectiveNodeIds is { Count: > 0 } || effectiveTargets is { Count: > 0 } || collectionRepeaterId is not null || previewSurfaceId is not null || includeBehaviorTrace ||
            includeFunctionalParts == true || includeCollections == true || includeSurfaces == true || includeScrollStates == true))
            return McpReadTools.Result("INVALID_QUERY", null, "Use Inspection or Full for detailed inspection arguments.");
        if (theme is not ("Light" or "Dark")) return McpReadTools.Result("INVALID_THEME", null);
        if (McpReadTools.ValidatePage(collectionOffset, collectionLimit, 128, "collectionOffset", "collectionLimit") is { } invalidCollectionPage) return invalidCollectionPage;
        if (McpReadTools.ValidatePage(functionalPartOffset, functionalPartLimit, 128, "functionalPartOffset", "functionalPartLimit") is { } invalidPartPage) return invalidPartPage;
        if (collectionRepeaterId == Guid.Empty || collectionItemKey?.Length > 258 ||
            collectionItemKey is not null && collectionRepeaterId is null) return McpReadTools.Result("INVALID_PREVIEW_REQUEST", null);
        if (effectiveNodeIds is { Count: > 32 } || effectiveNodeIds?.Any(id => id == Guid.Empty) == true ||
            effectiveTargets is { Count: > 32 } || effectiveTargets?.Any(target => target is null || target.OccurrenceId == Guid.Empty || target.Role?.Length > 32 || target.PartKey?.Length > 256 || target.TabId == Guid.Empty || target.Role is null && (target.TabId is not null || target.PartKey is not null)) == true ||
            effectiveTargets?.Select(target => target.OccurrenceId).Distinct().Count() != effectiveTargets?.Count || events is null || events.Count > 128 ||
            events.Any(e => e is null || e.NodeId == Guid.Empty && e.CollectionAddress is null && e.Event is not ("Escape" or "OutsideClick" or "BackdropClick" or "CloseOverlay") || string.IsNullOrEmpty(e.Event) || e.Event.Length > 32 || e.Role?.Length > 32 || e.PartKey?.Length > 256 || e.TabId == Guid.Empty || e.Value?.Length > 4096))
            return McpReadTools.Result("INVALID_PREVIEW_REQUEST", null);

        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var actor = new DocumentActor(grant.UserId);
        var owner = new PreviewSessionOwner(actor, grant.PreviewScope);
        if (grant.CaptureRevoked.IsCancellationRequested)
            return McpReadTools.Result("ACCESS_DENIED", null);
        PreviewSessionStoreResult opened;
        if (sessionId is Guid existing)
        {
            if (variantId is not null || datasetId is not null)
                return McpReadTools.Result("PREVIEW_SESSION_CONTEXT_CONFLICT", null, "Omit variantId and datasetId when continuing an existing session; its initial selection is pinned.");
            if (events.Count > 0 && (sessionVersion is null || operationId is null))
                return McpReadTools.Result("PREVIEW_VERSION_AND_OPERATION_REQUIRED", null);
            opened = await sessions.GetAsync(grant.DocumentId, existing, owner, ct);
        }
        else
        {
            if (screenId is not Guid startScreen || startScreen == Guid.Empty)
                return McpReadTools.Result("INVALID_PREVIEW_REQUEST", null, "Provide screenId to start a new Preview session, or sessionId to continue.");
            var screen = await queries.QueryAsync(grant.DocumentId, new("screen", startScreen, Fields: "dimensions", Revision: revision), actor, ct);
            if (screen.Response is null) return McpReadTools.Result(screen.Code, null);
            var dimensions = screen.Response.Items.Single().Dimensions!;
            opened = await sessions.StartAsync(grant.DocumentId, screen.Response.Revision,
                new(startScreen, variantId, datasetId, Enum.Parse<TokenTheme>(theme), new(dimensions.Width, dimensions.Height)), owner, ct);
        }
        if (opened.State is not { } snapshot)
            return McpReadTools.Result(opened.Code, null);
        if (events.Count == 0 && sessionVersion is long requestedVersion && requestedVersion != snapshot.Version)
            return McpReadTools.Result("PREVIEW_VERSION_CONFLICT", null);
        var pinned = snapshot.Preview.Revision;
        var initialScreenId = snapshot.Preview.Session.InitialSelection().ScreenId;
        if (screenId is Guid requestedScreen && requestedScreen != initialScreenId)
            return McpReadTools.Result("PREVIEW_SESSION_CONTEXT_CONFLICT", null,
                $"Omit screenId to continue. Initial screen: {initialScreenId}; active screen: {snapshot.Preview.Session.Selection.ScreenId}.");
        if (revision is long requestedRevision && requestedRevision != pinned)
            return McpReadTools.Result("PREVIEW_SESSION_CONTEXT_CONFLICT", null, $"Omit revision to continue; the session is pinned to revision {pinned}.");
        DocumentStructure runtimeDocument;
        if (snapshot.Preview.PlaygroundAnchorId is not null)
            runtimeDocument = snapshot.Preview.Data.RuntimeDocument;
        else
        {
            var read = await reader.ReadAsync(grant.DocumentId, pinned, ct);
            if (read.State is not { } state) return McpReadTools.Result(read.Code, null);
            runtimeDocument = state.Document;
        }
        var selected = PortableUiProfileResolver.Require(runtimeDocument.Profile, profile);
        IReadOnlyList<PreviewInteractionStep> operationSteps = [];
        PreviewSessionSnapshot? previousSnapshot = null;

        if (events.Count > 0)
        {
            var executed = await sessions.ExecuteAsync(grant.DocumentId, snapshot.SessionId, owner,
                new(operationId ?? Guid.NewGuid(), sessionVersion ?? snapshot.Version, PreviewSessionOperation.Interact,
                    events.Select(e => new ControlInteraction(e.NodeId, e.Event, e.Value, e.Role, e.TabId, e.HasValue, e.PointX, e.PointY, e.TargetSurfaceId, e.PartKey) { CollectionAddress = e.CollectionAddress }).ToArray()), ct);
            if (executed.State is not { } next || executed.Steps is null)
                return McpReadTools.Result(executed.Code, null);
            previousSnapshot = executed.PreviousState;
            snapshot = next;
            operationSteps = executed.Steps;
        }

        // The store has already committed (and cached) the interaction result.
        // Everything below is an optional representation of that immutable snapshot.
        var session = snapshot.Preview.Session;
        var receipt = PreviewSimulationReceipt.From(operationSteps, events.Count);
        var simulationStatus = receipt.SimulationStatus;
        var failed = simulationStatus == "Rejected";
        var completedEventCount = receipt.CompletedEventCount;
        var executionDiagnostics = receipt.Diagnostics;
        var inspectionDiagnostics = new List<object>();
        ScreenCaptureResult? image = null;
        var compactSteps = receipt.Steps;
        var suggestedArguments = new { sessionId = snapshot.SessionId, sessionVersion = snapshot.Version, responseMode = "Inspection",
            events = Array.Empty<object>(), functionalPartLimit = Math.Max(1, functionalPartLimit / 2),
            collectionLimit = Math.Max(1, collectionLimit / 2), includeBehaviorTrace = false, includeImage = false };

        CallToolResult CompactResult(string code, string message)
        {
            inspectionDiagnostics.Add(new { code, message });
            // Bounded by the interaction request limit, independent of projection size.
            return McpReadTools.Result("OK", new
            {
                simulationStatus, completedEventCount, requestedEventCount = events.Count,
                revision = pinned, sessionId = snapshot.SessionId, sessionVersion = snapshot.Version,
                initialScreenId, activeScreenId = session.Selection.ScreenId,
                historyDepth = session.HistoryDepth(), canGoBack = session.CanGoBack, overlayCount = session.OverlayInstances.Count,
                steps = compactSteps, diagnostics = executionDiagnostics,
                inspectionStatus = "Unavailable", inspectionDiagnostics,
                previousSessionVersion = mode == "Changes" ? previousSnapshot?.Version ?? snapshot.Version : (long?)null,
                render = new { status = !includeImage ? "NotRequested" : image is { Png: null } ? "Failed" : "Skipped",
                    code = image is { Png: null } ? image.Code : null },
                requestedLimit = functionalPartLimit, suggestedLimit = Math.Max(1, functionalPartLimit / 2),
                availableFilters = new[] { "functionalPartOffset", "functionalPartLimit", "collectionOffset", "collectionLimit", "effectiveNodeIds", "effectiveTargets", "previewSurfaceId", "includeBehaviorTrace" },
                suggestedArguments
            });
        }

        CallToolResult MissingSurface() => events.Count == 0
            ? McpReadTools.Result("INVALID_OVERLAY_INSTANCE", null)
            : CompactResult("INVALID_OVERLAY_INSTANCE", "The requested inspection surface is not present after the events.");

        async Task<CallToolResult> ProjectAsync()
        {
            var resolver = new Lazy<DesignStyleResolver>(() => new(runtimeDocument, selected));
            var authoredNodes = new Lazy<Dictionary<Guid, NodeStructure>>(() => runtimeDocument.Nodes.ToDictionary(n => n.Id));
            var steps = new List<object>();
            foreach (var step in mode == "Full" || includeBehaviorTrace ? operationSteps : Array.Empty<PreviewInteractionStep>())
            {
                if (step.Code is { } code)
                {
                    steps.Add(new { step.NodeId, step.Event, step.Role, step.TabId, status = "Rejected", code });
                    break;
                }
                steps.Add(new { step.NodeId, step.Event, role = step.Role, tabId = step.TabId, status = "Completed",
                    screenIdBefore = step.ScreenIdBefore, screenIdAfter = step.ScreenIdAfter,
                    scenarioIds = step.Scenarios.Select(s => s.Id).ToArray(),
                    executedActions = step.Scenarios.SelectMany(s => s.Actions).Select(ActionSummary).ToArray(),
                    behaviorTrace = includeBehaviorTrace ? step.BehaviorTrace : null,
                    changedVariableIds = includeBehaviorTrace ? step.ChangedVariableIds : null });
            }
            var partStates = snapshot.PartStates.ToDictionary(s => (s.NodeId, s.Role, s.TabId, s.PartKey, s.SurfaceId));

            bool Password(Guid id)
            {
                if (session.IsSensitiveTextInput(id)) return true;
                if (session.IsTabControl(id) || session.TypedValues.GetValueOrDefault(id) is PreviewNumberValue or PreviewBooleanValue or PreviewCheckboxValue) return false;
                // Derived input types may be overridden by component parameters.
                if (session.SourceNodeId(id) != id || !authoredNodes.Value.TryGetValue(id, out var node)) return true;
                if (node.Kind != "TextInput") return false;
                // Do not expose a value entered while a variant displayed this node as a password.
                if (runtimeDocument.Screens.SelectMany(s => s.Variants).SelectMany(v => v.Overrides)
                    .Any(o => o.NodeId == id && o.Property == "inputType" && o.Value is NodeEnumValue { Value: "Password" })) return true;
                try
                {
                    return resolver.Value.EffectiveNode(node, session.Selection.Theme).GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" };
                }
                catch (DesignStyleException) { return true; }
            }

            async Task RenderAsync()
            {
                if (includeImage && !failed)
                {
                    var values = session.Values.ToDictionary(pair => pair.Key, pair => Password(pair.Key) && pair.Value is not null
                        ? new string('•', pair.Value.Length) : pair.Value);
                    try
                    {
                        image = await capture.CaptureAsync(grant, pinned, session, values, ct, new(PartStates: partStates.Values.ToArray()), snapshot.Preview.OverlaySurfaces,
                            snapshot.Preview.PlaygroundAnchorId is not null ? snapshot.Preview.Data : null);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && !grant.CaptureRevoked.IsCancellationRequested)
                    {
                        image = new("CAPTURE_TIMEOUT");
                    }
                    catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                    {
                        LogProjectionFailure(error);
                        image = new("CAPTURE_FAILED");
                    }
                    if (image is { Png: null })
                        inspectionDiagnostics.Add(new { code = image.Code, message = RenderMessage(image.Code) });
                    else if (image is not null)
                    {
                        foreach (var family in image.FontDiagnostics)
                            inspectionDiagnostics.Add(new { code = "EXTERNAL_FONT_UNAVAILABLE", message = "External font unavailable; fallback used.", family });
                        foreach (var diagnostic in image.RenderDiagnostics)
                            inspectionDiagnostics.Add(new { code = diagnostic.Code, message = diagnostic.Message, nodeId = diagnostic.ObjectId, property = diagnostic.Property });
                    }
                }
            }

            if (mode is "Summary" or "Changes")
            {
                await RenderAsync();
                var changes = mode == "Changes" ? session.ChangesFrom(previousSnapshot?.Preview.Session ?? session).ToList() : null;
                if (changes is not null && previousSnapshot is not null &&
                    !snapshot.PartStates.SequenceEqual(previousSnapshot.PartStates))
                    changes.Add(new("FunctionalPartStateChanged"));
                var previousVersion = mode == "Changes" ? previousSnapshot?.Version ?? snapshot.Version : (long?)null;
                var result = McpReadTools.Result("OK", new
                {
                    simulationStatus,
                    sessionId = snapshot.SessionId, sessionVersion = snapshot.Version, revision = pinned,
                    completedEventCount, requestedEventCount = events.Count,
                    activeScreenId = session.Selection.ScreenId, overlayCount = session.OverlayInstances.Count,
                    historyDepth = session.HistoryDepth(), canGoBack = session.CanGoBack,
                    previousSessionVersion = previousVersion, changes,
                    diagnostics = executionDiagnostics, inspectionStatus = "NotRequested", inspectionDiagnostics,
                    render = new { status = !includeImage ? "NotRequested" : image is null ? "Skipped" : image.Png is null ? "Failed" : "Completed", code = image?.Code }
                });
                if (image?.Png is { } compactPng && result.IsError != true)
                    return new CallToolResult { StructuredContent = result.StructuredContent,
                        Content = [ImageContentBlock.FromBytes(compactPng, "image/png"), .. result.Content] };
                if (result.IsError == true && changes is not null)
                    return CompactResult("RESULT_TOO_LARGE", "The change list exceeds the response limit; inspect the committed session.");
                return result;
            }

            if (previewSurfaceId is Guid requestedSurface && !session.IsKnownSurface(requestedSurface))
                return MissingSurface();
            var nodes = authoredNodes.Value;
            var full = mode == "Full";
            var targeted = effectiveNodeIds is { Count: > 0 } || effectiveTargets is { Count: > 0 } || collectionRepeaterId is not null;
            var wantParts = full || (includeFunctionalParts ?? (!targeted || effectiveNodeIds is { Count: > 0 }));
            var wantCollections = full || (includeCollections ?? (!targeted || collectionRepeaterId is not null));
            var wantSurfaces = full || (includeSurfaces ?? !targeted);
            var wantScroll = full || includeScrollStates == true;
            var functionalParts = Array.Empty<object>();
            var functionalPartsTotal = 0;
            var disclosureValues = new Dictionary<Guid, string?>();
            try
            {
                if (wantParts)
                {
                var surfaces = previewSurfaceId is Guid explicitSurface ? new[] { explicitSurface } :
                    session.OverlayInstances.Reverse().Where(o => o.ControlPopup is null && session.IsInteractiveSurface(o.Id))
                        .Select(o => o.Id).Concat(session.IsInteractiveSurface(Guid.Empty) ? new[] { Guid.Empty } : Array.Empty<Guid>()).ToArray();
                var parts = new List<(NodeStructure Node, PreviewRuntimeProjection Projection, Guid Surface)>();
                foreach (var surface in surfaces)
                {
                    var scoped = session.ForSurface(surface);
                    var projection = PreviewRuntimeProjection.Create(runtimeDocument, selected, scoped, partStates.Values.ToArray(), captureAddresses: true);
                    foreach (var control in projection.Nodes.Where(node => !node.TemplateVisual && node.DisclosureOwner is not null))
                        if (control.DisclosureOwner is { } disclosure && !session.IsSensitiveTextInput(control.Id))
                            disclosureValues.TryAdd(control.Id, disclosure.Value);
                    var available = projection.Nodes.Where(n => FunctionalOwner(n) is not null);
                    if (!full && effectiveNodeIds is { Count: > 0 })
                        available = available.Where(n => FunctionalOwner(n) is Guid id && effectiveNodeIds.Contains(id));
                    if (!full && !targeted && includeFunctionalParts != true)
                    {
                        var repeated = session.CollectionIds(surface).SelectMany(id => session.CollectionOccurrences(surface, id))
                            .Select(item => item.OccurrenceId).ToHashSet();
                        available = available.Where(n => FunctionalOwner(n) is not Guid id || !repeated.Contains(id));
                    }
                    parts.AddRange(available.Select(node => (node, projection, surface)));
                }
                functionalPartsTotal = parts.Count;
                functionalParts = parts.Skip(functionalPartOffset).Take(functionalPartLimit)
                    .Select(part => DescribeAddressedPart(part.Node, ControlPartStateOverride.ForSurface(partStates.Values.ToArray(), part.Surface) ?? [],
                        part.Projection, part.Surface, compact: !full)).ToArray();
                }
            }
            catch (PreviewInteractionException error)
            {
                inspectionDiagnostics.Add(new { code = error.Code, message = error.Message });
            }
            object? effectiveProperties = null;
            if (effectiveNodeIds is { Count: > 0 } || effectiveTargets is { Count: > 0 })
            {
                var surfaceId = previewSurfaceId ?? Guid.Empty;
                if (!session.IsKnownSurface(surfaceId)) return MissingSurface();
                try
                {
                    var requested = (effectiveNodeIds ?? []).Concat(effectiveTargets?.Select(target => target.OccurrenceId) ?? [])
                        .ToHashSet();
                    if (requested.Count > 32)
                        return McpReadTools.Result("INVALID_PREVIEW_REQUEST", null, "At most 32 effective inspection targets are allowed.");
                    var available = snapshot.Preview.Data.InspectEffectiveNodes(session, surfaceId, requested,
                        partStates.Values.ToArray(), selectedTargets: effectiveTargets?.Select(target =>
                            new PreviewInspectorAddress(target.OccurrenceId, target.Role, target.TabId, target.PartKey)).ToArray());
                    var missing = requested.Except(available.Select(n => (Guid)n["occurrenceId"]!)).Order().ToArray();
                    if (missing.Length > 0)
                        inspectionDiagnostics.Add(new { code = "PREVIEW_NODE_UNAVAILABLE", nodeIds = missing,
                            message = "Requested effective properties are not present on the selected surface." });
                    effectiveProperties = available;
                }
                catch (InvalidOperationException)
                {
                    inspectionDiagnostics.Add(new { code = "BEHAVIOR_PROJECTION_FAILED", message = "Effective properties are unavailable on the selected surface." });
                }
            }
            var collectionSurface = previewSurfaceId ?? Guid.Empty;
            object CollectionSummary(Guid id)
            {
                var info = session.CollectionInfo(collectionSurface, id)!;
                return new { repeaterId = id, info.SourceNodeId, name = nodes.GetValueOrDefault(info.SourceNodeId)?.Name, info.Keyed, info.SelectionMode, info.SourceCount,
                    info.FilteredCount, info.VisibleCount, info.PageIndex, info.PageSize, info.Diagnostic,
                    groupCount = info.Groups.Count, pageCount = info.PageSize is int size ? (info.FilteredCount + size - 1) / size : info.FilteredCount == 0 ? 0 : 1,
                    selectedCount = session.SelectedCollectionKeys(collectionSurface, id).Count };
            }
            var collectionIds = wantCollections ? session.CollectionIds(collectionSurface) : Array.Empty<Guid>();
            var collections = collectionRepeaterId is null ? collectionIds.Skip(collectionOffset).Take(collectionLimit).Select(CollectionSummary).ToArray() : [];
            object? collection = null;
            if (wantCollections && collectionRepeaterId is Guid repeater)
            {
                var surface = previewSurfaceId ?? Guid.Empty;
                var info = session.CollectionInfo(surface, repeater);
                if (info is null)
                {
                    if (events.Count == 0) return McpReadTools.Result("PREVIEW_COLLECTION_NOT_FOUND", null);
                    inspectionDiagnostics.Add(new { code = "PREVIEW_COLLECTION_NOT_FOUND", repeaterId = repeater,
                        message = "The requested collection is not present on the selected surface after the events." });
                }
                else
                {
                    var occurrences = session.CollectionOccurrences(surface, repeater, collectionItemKey);
                    bool? recordExists = collectionItemKey is null ? null : info.SourceKeys.Contains(collectionItemKey, StringComparer.Ordinal);
                    System.Text.Json.JsonElement? recordFields = recordExists == true && info.RuntimeAddress is not null
                        ? session.ReadCollectionRecord(surface, repeater, collectionItemKey!) : null;
                    if (collectionItemKey is not null && occurrences.Count == 0)
                        inspectionDiagnostics.Add(new { code = "PREVIEW_COLLECTION_ITEM_NOT_FOUND", repeaterId = repeater,
                            message = recordExists == true ? "The requested collection item exists but is not materialized on the selected surface." : "The requested collection item does not exist in the source dataset." });
                    var selectedKeys = session.SelectedCollectionKeys(surface, repeater);
                    var scoped = session.ForSurface(surface);
                    var view = session.ResolveCollectionView(surface, repeater, nodes.GetValueOrDefault(info.SourceNodeId)?.Repeater?.View);
                    var values = scoped.PublicValues;
                    var relevantVariables = collectionItemKey is null ? null :
                        snapshot.Preview.Data.RelevantCollectionVariables(session, surface, repeater, collectionItemKey);
                    collection = new { repeaterId = repeater, info.SourceNodeId, name = nodes.GetValueOrDefault(info.SourceNodeId)?.Name, view, info.Keyed, info.SelectionMode, info.SourceCount, info.FilteredCount,
                        info.VisibleCount, info.PageIndex, info.PageSize, info.Diagnostic, selectedCount = selectedKeys.Count,
                        groupCount = info.Groups.Count, pageCount = info.PageSize is int size ? (info.FilteredCount + size - 1) / size : info.FilteredCount == 0 ? 0 : 1,
                        recordExists, recordFields,
                        recordGroupKey = collectionItemKey is null ? null : info.Groups.FirstOrDefault(group => group.FilteredKeys.Contains(collectionItemKey, StringComparer.Ordinal))?.Key,
                        itemVariables = collectionItemKey is null ? null : session.CollectionVariableValues(surface, repeater, collectionItemKey)
                            .Where(pair => relevantVariables!.Contains(pair.Key)).ToDictionary(),
                        total = occurrences.Count, offset = collectionOffset, limit = collectionLimit, hasMore = (long)collectionOffset + collectionLimit < occurrences.Count,
                        items = occurrences.Skip(collectionOffset).Take(collectionLimit).Select(item => new
                        {
                            item.RepeaterId, item.ItemKey, item.NodeId, item.OccurrenceId, item.Index, item.Count, item.GroupKey, selected = selectedKeys.Contains(item.ItemKey),
                            name = nodes.GetValueOrDefault(item.NodeId)?.Name,
                            expanded = scoped.DisclosureState(item.OccurrenceId).Expanded,
                            value = session.IsSensitiveTextInput(item.OccurrenceId) ? null : values.GetValueOrDefault(item.OccurrenceId)
                        }).ToArray() };
                }
            }
            var scrollStates = new List<object>();
            try
            {
                var surfaces = previewSurfaceId is Guid requested
                    ? new[] { requested }
                    : session.OverlayInstances.Where(o => session.IsInteractiveSurface(o.Id)).Select(o => o.Id)
                        .Concat(session.IsInteractiveSurface(Guid.Empty) ? new[] { Guid.Empty } : Array.Empty<Guid>()).ToArray();
                if (wantScroll)
                    foreach (var surfaceId in surfaces)
                    scrollStates.AddRange(snapshot.Preview.Data.GetScrollStates(session, surfaceId)
                        .Select(row => (object)new { row.NodeId, row.State, surfaceId }));
            }
            catch (InvalidOperationException)
            {
                inspectionDiagnostics.Add(new { code = "PREVIEW_SCROLL_PROJECTION_FAILED", message = "Scroll state is unavailable." });
            }
            await RenderAsync();
            var render = new { status = !includeImage ? "NotRequested" : image is null ? "Skipped" : image.Png is null ? "Failed" : "Completed",
                code = image?.Code };
            object payload = mode == "Full" ? new { simulationStatus, completedEventCount, requestedEventCount = events.Count,
                inspectionStatus = inspectionDiagnostics.Count == 0 ? "Completed" : "Partial", inspectionDiagnostics,
                render, revision = pinned,
                sessionId = snapshot.SessionId, sessionVersion = snapshot.Version, splitRatios = session.SplitRatios,
                initialScreenId, activeScreenId = session.Selection.ScreenId, theme = session.Selection.Theme,
                historyDepth = session.HistoryDepth(), canGoBack = session.CanGoBack, overlayCount = session.OverlayInstances.Count,
                session.Selection.VariantId, session.Selection.DatasetId, session.Overlays,
                overlayInstances = McpReadTools.OverlayInstanceSummaries(session),
                session.InteractiveScreenIds, snapshot.Preview.OverlaySurfaces, steps, diagnostics = executionDiagnostics,
                collections, collectionsTotal = collectionIds.Count, collection, scrollStates, variables = session.VariableValues, surfaceValues = session.SurfaceValues.ToDictionary(p => p.Key, p => p.Value.Where(v => !Password(v.Key)).ToDictionary()), effectiveProperties, partStates = partStates.Values.ToArray(), functionalParts, functionalPartsTotal, functionalPartOffset, functionalPartLimit,
                demoValues = session.Values.Where(pair => !Password(pair.Key)).Concat(disclosureValues)
                    .GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value) } : new
            {
                simulationStatus, completedEventCount, requestedEventCount = events.Count,
                inspectionStatus = inspectionDiagnostics.Count == 0 ? "Completed" : "Partial", inspectionDiagnostics, render,
                revision = pinned, sessionId = snapshot.SessionId, sessionVersion = snapshot.Version, activeScreenId = session.Selection.ScreenId,
                overlayCount = session.OverlayInstances.Count, diagnostics = executionDiagnostics,
                steps = includeBehaviorTrace ? steps : null,
                collections = wantCollections ? collections : null, collectionsTotal = wantCollections ? collectionIds.Count : (int?)null,
                collection, effectiveProperties, functionalParts = wantParts ? functionalParts : null,
                functionalPartsTotal = wantParts ? functionalPartsTotal : (int?)null,
                functionalPartOffset = wantParts ? functionalPartOffset : (int?)null,
                functionalPartLimit = wantParts ? functionalPartLimit : (int?)null,
                functionalPartsHasMore = wantParts ? (long)functionalPartOffset + functionalPartLimit < functionalPartsTotal : (bool?)null,
                scrollStates = wantScroll ? scrollStates : null,
                overlaySurfaces = wantSurfaces ? snapshot.Preview.OverlaySurfaces : null
            };
            var projectionResult = McpReadTools.Result("OK", payload, requestedLimit: functionalPartLimit,
                availableFilters: ["functionalPartOffset", "functionalPartLimit", "collectionOffset", "collectionLimit", "effectiveNodeIds", "effectiveTargets", "previewSurfaceId", "includeBehaviorTrace"],
                suggestedArguments: suggestedArguments);
            if (projectionResult.IsError == true && events.Count > 0)
                return CompactResult("RESULT_TOO_LARGE", "The detailed projection exceeds the 256 KiB response limit; events were not repeated or rolled back.");
            if (image?.Png is { } png && !failed && projectionResult.IsError != true)
                return new CallToolResult { StructuredContent = projectionResult.StructuredContent,
                    Content = [ImageContentBlock.FromBytes(png, "image/png"), .. projectionResult.Content] };
            return new CallToolResult { StructuredContent = projectionResult.StructuredContent, Content = projectionResult.Content,
                IsError = (events.Count == 0 && image is { Png: null }) || projectionResult.IsError == true };
        }

        void LogProjectionFailure(Exception error)
        {
            // Do not log projection values or exception text, which may contain user data.
            var logger = accessor.HttpContext!.RequestServices.GetService<ILogger<McpPreviewTools>>();
            logger?.LogWarning("Preview projection failed: {ExceptionType}", error.GetType().Name);
        }

        CallToolResult finalResult;
        try
        {
            finalResult = await ProjectAsync();
        }
        catch (Exception error) when (events.Count > 0 && error is not (OperationCanceledException or OutOfMemoryException))
        {
            LogProjectionFailure(error);
            finalResult = CompactResult("PREVIEW_PROJECTION_FAILED", "The detailed inspection could not be produced. The execution result is preserved.");
        }
        ct.ThrowIfCancellationRequested();
        // Recheck the grant on every response path, including compact fallbacks.
        if (grant.CaptureRevoked.IsCancellationRequested ||
            !await McpServiceRegistration.CanEditAsync(accessor.HttpContext!.RequestServices, grant.DocumentId, grant.UserId, ct) ||
            grant.CaptureRevoked.IsCancellationRequested)
            return McpReadTools.Result("ACCESS_DENIED", null);
        return finalResult;
    }

    [McpServerTool(Name = "manage_preview_session", ReadOnly = true),
     Description("Inspect or manage an existing isolated Preview session. Inspect reads compact session metadata. Back restores the preceding engine history snapshot (not necessarily a different screen); empty history leaves the domain snapshot unchanged; Back still clears transient part states and advances the version. Restart restores the initial flow and clears history and transient states; The existing ResetPreview scenario has the same reset semantics; no second lifecycle command is needed. SetTheme changes presentation only, retaining the viewport, values and history. SetPresentation changes theme and dimensions without resetting runtime. ConfigureComponent replaces the Playground test configuration and reinitializes runtime; RestoreComponent restores the opening configuration. InspectJournal reads the bounded redacted Playground journal; ClearJournal clears only its entries. InspectState with inspectStates [] enters inspection; pass a list of supported transient state addresses (Default, Hover, Pressed, Focused and combinations) to force appearance without running any interaction. Optionally pass inspectControl with a functional occurrence address and derived state Disabled, Checked, Unchecked, Indeterminate, Selected, Unselected, Open or Closed when supported by that control. Use inspectVariant Base or a variant UUID to inspect the selected specialized template without replacing Interactive state mappings. Pass null inspectStates to return to Interactive and restore its unchanged values. Functional interactions are blocked while inspecting. SetPlaygroundVariable changes a runtime variable using variableId and typed variableValue without altering its initial value. For item-scoped variables supply variableItem with repeaterId, itemKey and a discovered live occurrence nodeId, and optional variableSurfaceId (base by default). Close releases a session and is idempotent. Other mutations require sessionVersion and a fresh operationId; retry the last operation with the original arguments. Use simulate_preview for authored navigation and detailed interaction state. No document changes.")]
    public async Task<CallToolResult> ManagePreviewSession(Guid sessionId, string operation = "Inspect",
        long? sessionVersion = null, Guid? operationId = null, string? theme = null, CancellationToken ct = default,
        ComponentPlaygroundStart? component = null, double? width = null, double? height = null,
        IReadOnlyList<ControlPartStateOverride>? inspectStates = null, Guid? variableId = null, PrototypeValue? variableValue = null,
        ControlPartStateOverride? inspectControl = null, string? inspectVariant = null,
        PreviewCollectionAddress? variableItem = null, Guid? variableSurfaceId = null)
    {
        if (sessionId == Guid.Empty || operation is not ("Inspect" or "Back" or "Restart" or "SetTheme" or "SetPresentation" or "ConfigureComponent" or "RestoreComponent" or "InspectJournal" or "ClearJournal" or "InspectState" or "SetPlaygroundVariable" or "Close") ||
            (operation is "SetTheme" or "SetPresentation" ? theme is not ("Light" or "Dark") : theme is not null) ||
            (operation == "ConfigureComponent") != (component is not null) ||
            operation != "InspectState" && (inspectStates is not null || inspectControl is not null || inspectVariant is not null) ||
            (operation == "SetPlaygroundVariable" ? variableId is null || variableId == Guid.Empty || variableValue is null : variableId is not null || variableValue is not null || variableItem is not null || variableSurfaceId is not null) ||
            (operation == "SetPresentation" ? width is null || height is null : width is not null || height is not null) ||
            sessionVersion is < 0 || operationId == Guid.Empty ||
            (operation is "Inspect" or "InspectJournal" or "Close" ? operationId is not null : sessionVersion is null || operationId is null))
            return McpReadTools.Result("INVALID_PREVIEW_REQUEST", null,
                "Use operation (not action): Inspect, Back, Restart, SetTheme, SetPresentation, ConfigureComponent, RestoreComponent, InspectJournal, ClearJournal, InspectState, SetPlaygroundVariable or Close. Mutations except Close require sessionVersion and operationId; operation-specific arguments are described in the tool schema.");

        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var owner = new PreviewSessionOwner(new DocumentActor(grant.UserId), grant.PreviewScope);
        if (grant.CaptureRevoked.IsCancellationRequested)
            return McpReadTools.Result("ACCESS_DENIED", null);
        if (operation == "Close")
        {
            var closed = await sessions.CloseAsync(grant.DocumentId, sessionId, owner, linked.Token);
            if (closed.Code is not ("OK" or "PREVIEW_SESSION_NOT_FOUND")) return McpReadTools.Result(closed.Code, null);
            return McpReadTools.Result("OK", new { status = "Closed", sessionId });
        }
        var opened = await sessions.GetAsync(grant.DocumentId, sessionId, owner, linked.Token);
        if (opened.State is not { } snapshot)
            return McpReadTools.Result(opened.Code, null);

        if (operation is "Inspect" or "InspectJournal")
        {
            if (operation == "InspectJournal" && snapshot.PlaygroundEvents is null)
                return McpReadTools.Result("INVALID_PLAYGROUND_CONFIGURATION", null);
            if (sessionVersion is long expected && expected != snapshot.Version)
                return McpReadTools.Result("PREVIEW_VERSION_CONFLICT", null, $"The current Preview session version is {snapshot.Version}.");
        }
        else
        {
            var command = operation switch
            {
                "Back" => PreviewSessionOperation.Back,
                "Restart" => PreviewSessionOperation.Restart,
                "ConfigureComponent" => PreviewSessionOperation.ConfigureComponent,
                "RestoreComponent" => PreviewSessionOperation.RestoreComponent,
                "ClearJournal" => PreviewSessionOperation.ClearJournal,
                "InspectState" => PreviewSessionOperation.InspectState,
                "SetPlaygroundVariable" => PreviewSessionOperation.SetPlaygroundVariable,
                _ => PreviewSessionOperation.Presentation
            };
            var presentation = command == PreviewSessionOperation.Presentation
                ? new PreviewPresentation(Enum.Parse<TokenTheme>(theme!), width is double w && height is double h
                    ? new PreviewViewport(w, h) : snapshot.Preview.Session.Selection.Viewport) : null;
            var executed = await sessions.ExecuteAsync(grant.DocumentId, sessionId, owner,
                new(operationId!.Value, sessionVersion!.Value, command, Presentation: presentation, Component: component, InspectStates: inspectStates, VariableId: variableId, VariableValue: variableValue, InspectControl: inspectControl, InspectVariant: inspectVariant, VariableItem: variableItem, VariableSurfaceId: variableSurfaceId), linked.Token);
            if (executed.Code != "OK" || executed.State is not { } next)
                return McpReadTools.Result(executed.Code, null, executed.State is { } current
                    ? $"The current Preview session version is {current.Version}." : null);
            snapshot = next;
        }
        if (grant.CaptureRevoked.IsCancellationRequested ||
            !await McpServiceRegistration.CanEditAsync(accessor.HttpContext!.RequestServices, grant.DocumentId, grant.UserId, linked.Token))
            return McpReadTools.Result("ACCESS_DENIED", null);
        var session = snapshot.Preview.Session;
        if (operation == "InspectJournal")
            return McpReadTools.Result("OK", new { sessionId, sessionVersion = snapshot.Version, events = snapshot.PlaygroundEvents });
        return McpReadTools.Result("OK", new
        {
            status = "Completed", sessionId, sessionVersion = snapshot.Version, revision = snapshot.Preview.Revision,
            initialScreenId = session.InitialSelection().ScreenId, activeScreenId = session.Selection.ScreenId,
            theme = session.Selection.Theme, historyDepth = session.HistoryDepth(), canGoBack = session.CanGoBack,
            overlayCount = session.OverlayInstances.Count,
            inspecting = snapshot.PlaygroundInspecting,
            inspectControl = snapshot.PlaygroundInspectControl, inspectVariant = snapshot.PlaygroundInspectVariant,
            controlContext = snapshot.Preview.PlaygroundContext, contextBindings = snapshot.Preview.PlaygroundContextBindings,
            templateContract = snapshot.Preview.PlaygroundTemplateContract, templateRole = snapshot.Preview.PlaygroundTemplateRole, sizeFields = snapshot.Preview.PlaygroundSizeFields,
            interactionPoints = snapshot.Preview.Data.InspectPlaygroundInteractionPoints(session, snapshot.PartStates),
            diagnostics = snapshot.Preview.PlaygroundDiagnostics,
            availableOperations = snapshot.Preview.PlaygroundAnchorId is not null
                ? new[] { "Inspect", "Back", "Restart", "SetTheme", "SetPresentation", "ConfigureComponent", "RestoreComponent", "InspectJournal", "ClearJournal", "InspectState", "SetPlaygroundVariable", "Close" }
                : new[] { "Inspect", "Back", "Restart", "SetTheme", "SetPresentation", "Close" }
        });
    }

    [McpServerTool(Name = "discover_preview_collections", ReadOnly = true),
     Description("Inspect an existing revision-pinned Preview session without executing events. Use sessionId and sessionVersion returned by simulate_preview. First omit repeaterId for a paginated collection overview. Then supply repeaterId for configuration, counts and a page of unique record keys. Supply groupsOnly=true with repeaterId for a paginated group overview, then groupKey for the group's current-page item keys, header occurrences and functional parts. Supply itemKey for the current record fields (including filtered or off-page records), group key, occurrence state, local variables and functional parts. Unknown stable keys return ITEM_NOT_FOUND. Nested collection IDs are discoverable from record controls. offset/limit page the current discovery level; functionalPartOffset/functionalPartLimit independently page the selected record's interactive parts. No whole raw fixtures or password control values are returned. Record variables are filtered by declared dependencies; includeAllVariables=true enables diagnostic variable discovery.")]
    public async Task<CallToolResult> DiscoverPreviewCollections(Guid sessionId, long sessionVersion,
        Guid? surfaceId = null, Guid? repeaterId = null, string? itemKey = null,
        int offset = 0, int limit = 32, int functionalPartOffset = 0, int functionalPartLimit = 32,
        CancellationToken ct = default, string? groupKey = null, bool groupsOnly = false, bool includeAllVariables = false)
    {
        if (McpReadTools.ValidatePage(offset, limit, 64) is { } invalidPage) return invalidPage;
        if (McpReadTools.ValidatePage(functionalPartOffset, functionalPartLimit, 64, "functionalPartOffset", "functionalPartLimit") is { } invalidPartPage) return invalidPartPage;
        if (sessionId == Guid.Empty || sessionVersion < 0 || repeaterId == Guid.Empty)
            return McpReadTools.Result("INVALID_QUERY", null);
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        if (grant.CaptureRevoked.IsCancellationRequested)
            return McpReadTools.Result("ACCESS_DENIED", null);
        var opened = await sessions.GetAsync(grant.DocumentId, sessionId,
            new(new DocumentActor(grant.UserId), grant.PreviewScope), ct);
        if (opened.State is not { } snapshot)
            return McpReadTools.Result(opened.Code, null);
        if (snapshot.Version != sessionVersion)
            return McpReadTools.Result("PREVIEW_VERSION_CONFLICT", null);
        var session = snapshot.Preview.Session;
        var surface = surfaceId ?? Guid.Empty;
        try
        {
            var inspection = snapshot.Preview.Data.InspectCollections(session, snapshot.Version, surface,
                repeaterId, itemKey, offset, limit, groupKey, groupsOnly);
            var relevant = repeaterId is Guid variableRepeater && itemKey is not null && !includeAllVariables
                ? snapshot.Preview.Data.RelevantCollectionVariables(session, surface, variableRepeater, itemKey) : null;
            var itemVariables = inspection.ItemVariables.Where(pair => relevant is null || relevant.Contains(pair.Key)).ToDictionary();
            var variables = session.VariableValues.Where(pair => includeAllVariables || relevant?.Contains(pair.Key) == true).ToDictionary();
            object[] parts = [];
            IReadOnlyList<Dictionary<string, object?>>? effectiveControls = null;
            var total = 0;
            if (repeaterId is Guid repeater && (itemKey is not null || groupKey is not null))
            {
                var runtimeDocument = snapshot.Preview.Data.RuntimeDocument;
                var selected = PortableUiProfileResolver.Require(runtimeDocument.Profile, profile);
                var scoped = session.ForSurface(surface);
                var projection = PreviewRuntimeProjection.Create(runtimeDocument, selected, scoped, snapshot.PartStates, captureAddresses: true);
                var recordNodes = groupKey is not null ? session.GroupOccurrences(surface, repeater, groupKey).ToHashSet() :
                    session.CollectionOccurrences(surface, repeater, itemKey).Select(item => item.OccurrenceId).ToHashSet();
                var matches = projection.Nodes.Where(node => FunctionalOwner(node) is Guid id && recordNodes.Contains(id)).ToArray();
                total = matches.Length;
                var scopedStates = ControlPartStateOverride.ForSurface(snapshot.PartStates, surface) ?? [];
                parts = matches.Skip(functionalPartOffset).Take(functionalPartLimit)
                    .Select(node => DescribeAddressedPart(node, scopedStates, projection, surface, compact: true)).ToArray();
                var effective = snapshot.Preview.Data.InspectEffectiveNodes(session, surface,
                    inspection.Controls.Select(control => control.OccurrenceId).ToHashSet(), snapshot.PartStates)
                    .ToDictionary(control => (Guid)control["occurrenceId"]!);
                effectiveControls = inspection.Controls.Select(control =>
                {
                    if (effective.TryGetValue(control.OccurrenceId, out var projected)) return projected;
                    return new Dictionary<string, object?> { ["nodeId"] = control.NodeId, ["occurrenceId"] = control.OccurrenceId,
                        ["name"] = control.Name, ["visible"] = false };
                }).ToArray();
            }
            if (grant.CaptureRevoked.IsCancellationRequested ||
                !await McpServiceRegistration.CanEditAsync(accessor.HttpContext!.RequestServices, grant.DocumentId, grant.UserId, ct) ||
                grant.CaptureRevoked.IsCancellationRequested)
                return McpReadTools.Result("ACCESS_DENIED", null);
            return McpReadTools.Result("OK", new { sessionId, sessionVersion, revision = snapshot.Preview.Revision,
                inspection = new { inspection.Version, inspection.SurfaceId, inspection.Collections, inspection.Collection, inspection.View,
                    inspection.Records, controls = effectiveControls ?? [], itemVariables, variables, inspection.Total, inspection.Offset,
                    inspection.Limit, inspection.Groups, inspection.Group, hasMore = (long)offset + limit < inspection.Total },
                functionalParts = parts, functionalPartsTotal = total, functionalPartOffset, functionalPartLimit,
                functionalPartsHasMore = (long)functionalPartOffset + functionalPartLimit < total },
                requestedLimit: limit, availableFilters: ["repeaterId", "itemKey", "groupKey", "groupsOnly", "offset", "limit", "functionalPartOffset", "functionalPartLimit"],
                suggestedArguments: new { limit = Math.Max(1, limit / 2), functionalPartLimit = Math.Max(1, functionalPartLimit / 2) });
        }
        catch (PreviewInteractionException error)
        {
            return McpReadTools.Result(error.Code, null, error.Message);
        }
    }

    private static Guid? FunctionalOwner(NodeStructure node) =>
        node.DisclosurePart?.ControlId ?? (node.RangePart is { Kind: "Slider" } range ? range.ControlId : (Guid?)null) ??
        node.TextInputPart?.ControlId ?? node.TogglePart?.ControlId ?? node.NumericPart?.ControlId ??
        (node.Kind == "Button" && !node.TemplateVisual ? node.Id : (Guid?)null) ?? node.TabHeader?.ControlId;

    private static object DescribeAddressedPart(NodeStructure node, IEnumerable<ControlPartStateOverride> states,
        PreviewRuntimeProjection projection, Guid surfaceId, bool compact = false)
    {
        var part = JsonSerializer.SerializeToElement(DescribePart(node, states), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var fields = part.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value);
        var occurrence = FunctionalOwner(node)!.Value;
        fields["occurrenceId"] = occurrence;
        fields["surfaceId"] = surfaceId;
        var address = projection.RuntimeAddress(occurrence);
        address["surfaceId"] = surfaceId;
        address["role"] = fields.GetValueOrDefault("role");
        if (fields.TryGetValue("tabId", out var tabId)) address["tabId"] = tabId;
        if (fields.TryGetValue("partKey", out var partKey)) address["partKey"] = partKey;
        if (compact)
        {
            if (fields.TryGetValue("actions", out var actions) && fields.TryGetValue("availableActions", out var available) &&
                actions is JsonElement a && available is JsonElement b && JsonElement.DeepEquals(a, b))
                fields.Remove("actions");
            foreach (var key in fields.Where(p => p.Value is null || p.Value is JsonElement { ValueKind: JsonValueKind.Null }).Select(p => p.Key).ToArray())
                fields.Remove(key);
            foreach (var key in address.Where(p => p.Value is null || p.Value is JsonElement { ValueKind: JsonValueKind.Null }).Select(p => p.Key).ToArray())
                address.Remove(key);
            // Ordinary controls are addressed directly by the top-level occurrence,
            // role and surface. Preserve full provenance for composed/collection nodes.
            var extra = address.Any(p => p.Key switch
            {
                "sourceNodeId" or "controlId" => !Equals(p.Value, occurrence),
                "occurrenceId" or "surfaceId" or "role" or "tabId" or "partKey" => false,
                _ => true
            });
            if (extra) fields["runtimeAddress"] = address;
        }
        else fields["runtimeAddress"] = address;
        return fields;
    }

    private static object DescribePart(NodeStructure node, IEnumerable<ControlPartStateOverride> states)
    {
        if (node.DisclosurePart is { } disclosure)
        {
            var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == disclosure.Kind);
            var actions = ControlTemplateContracts.ActionsForRole(contract, disclosure.Role);
            return new
            {
                nodeId = disclosure.ControlId, role = disclosure.Role, partKey = disclosure.Key,
                disclosure.Value, disclosure.Label, disclosure.Enabled, disclosure.Selected, disclosure.Active,
                disclosure.Invalid, state = disclosure.State.ToString(),
                actions, availableActions = disclosure.Enabled ? actions : ["Default"]
            };
        }
        if (node.RangePart is { Kind: "Slider" } range)
        {
            var actions = ControlTemplateContracts.ActionsForRole(ControlTemplateContracts.Slider, "SliderSurface");
            return new { nodeId = range.ControlId, role = "SliderSurface", roleOptional = true,
                range.Enabled, range.Value, range.Minimum, range.Maximum, range.Step, range.NormalizedValue,
                range.Orientation, range.Invalid, state = range.State.ToString(),
                actions, availableActions = range.Enabled ? actions : ["Default"] };
        }
        if (node.TextInputPart is { } input)
        {
            var actions = ControlTemplateContracts.ActionsForRole(ControlTemplateContracts.TextInput, input.Role);
            return new { nodeId = input.ControlId, role = input.Role, roleOptional = input.Role == "InputEditor",
                input.Enabled, input.HasValue, input.Invalid, input.Multiline, input.IsPassword, state = input.State.ToString(),
                actions, availableActions = input.Enabled ? actions : ["Default"] };
        }
        if (node.TogglePart is { } toggle)
        {
            var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == toggle.Kind);
            var actions = ControlTemplateContracts.ActionsForRole(contract, "ClickSurface");
            return new { nodeId = toggle.ControlId, role = "ClickSurface", roleOptional = true, toggle.Enabled, toggle.Checked,
                toggle.Indeterminate, toggle.AllowIndeterminate, toggle.Invalid, state = toggle.State.ToString(),
                actions, availableActions = toggle.Enabled ? actions : ["Default"] };
        }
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

    internal static string[] ActionsForRole(string role) => ControlTemplateContracts.ActionsForRole(role);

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
        ResetControlValue a => new { type = "resetControlValue", a.NodeId },
        CollectionAction a => new { type = "collectionAction", a.Operation, a.RepeaterId, a.Target, a.Scope,
            a.DestinationRepeaterId, changedPaths = a.Changes?.Select(change => string.Join('.', change.Path.OfType<DataProperty>().Select(p => p.Name))).ToArray() },
        SelectDataset a => new { type = "selectDataset", a.DatasetId },
        OpenOverlay a => new { type = "openOverlay", a.ScreenId, a.Configuration },
        CloseOverlay => new { type = "closeOverlay" },
        ResetPreview => new { type = "resetPreview" },
        SetVariable a => new { type = "setVariable", a.VariableId },
        ResetVariable a => new { type = "resetVariable", a.VariableId },
        ConditionalAction => new { type = "if" },
        _ => new { type = "unknown" }
    };
}
