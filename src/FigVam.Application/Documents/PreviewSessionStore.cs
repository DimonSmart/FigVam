using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

// Scope is null for an authenticated browser actor; MCP uses a unique grant ID.
public sealed record PreviewSessionOwner(DocumentActor Actor, Guid? Scope = null);

// No raw interaction values, expressions, messages, item keys or password data.
public sealed record PlaygroundEventEntry(long Version, string Event, Guid? NodeId, string? Role, string Result);

public sealed record PreviewSessionSnapshot(Guid SessionId, long Version, DocumentPreview Preview,
    IReadOnlyList<ControlPartStateOverride> PartStates)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PlaygroundEventEntry>? PlaygroundEvents { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlaygroundInspecting { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ControlPartStateOverride? PlaygroundInspectControl { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PlaygroundInspectVariant { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal PreviewSession? InteractiveSession { get; init; }
    // A transport receipt, not part of retained runtime state.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PreviewSimulationReceipt? Simulation { get; init; }
}

public enum PreviewSessionOperation { Interact, Back, Reset, Restart, Presentation, AdvanceRevision, ConfigureComponent, RestoreComponent, ClearJournal, InspectState, SetPlaygroundVariable }

public sealed record PreviewSessionCommand(Guid OperationId, long ExpectedVersion, PreviewSessionOperation Operation,
    IReadOnlyList<ControlInteraction>? Interactions = null, PreviewPresentation? Presentation = null, long? Revision = null,
    ComponentPlaygroundStart? Component = null, IReadOnlyList<ControlPartStateOverride>? InspectStates = null, Guid? VariableId = null, PrototypeValue? VariableValue = null,
    ControlPartStateOverride? InspectControl = null, string? InspectVariant = null,
    PreviewCollectionAddress? VariableItem = null, Guid? VariableSurfaceId = null);

public sealed record PreviewPresentation(FigVam.Domain.Tokens.TokenTheme Theme, PreviewViewport Viewport);

public sealed record PreviewInteractionStep(Guid NodeId, string Event, string? Role, Guid? TabId,
    Guid ScreenIdBefore, Guid ScreenIdAfter, IReadOnlyList<PreviewScenario> Scenarios,
    string? Code = null, string? Message = null)
{
    public IReadOnlyList<PreviewBehaviorActionTrace> BehaviorTrace { get; init; } = [];
    public IReadOnlyList<Guid> ChangedVariableIds { get; init; } = [];
}

// Compact execution receipt shared by both transports; never include interaction values,
// authored scenario actions, or raw runtime state.
public sealed record PreviewSimulationStep(Guid NodeId, string Event, string? Role, Guid? TabId,
    string Status, string? Code, Guid ScreenIdBefore, Guid ScreenIdAfter);
public sealed record PreviewSimulationDiagnostic(string? Code, Guid NodeId, string Event, string? Role, Guid? TabId, string? Message);
public sealed record PreviewSimulationReceipt(string SimulationStatus, int CompletedEventCount, int RequestedEventCount,
    IReadOnlyList<PreviewSimulationStep> Steps, IReadOnlyList<PreviewSimulationDiagnostic> Diagnostics)
{
    public static PreviewSimulationReceipt From(IReadOnlyList<PreviewInteractionStep> steps, int requested) =>
        new(steps.Any(step => step.Code is not null) ? "Rejected" : "Completed",
            steps.Count(step => step.Code is null), requested,
            steps.Select(step => new PreviewSimulationStep(step.NodeId, step.Event, step.Role, step.TabId,
                step.Code is null ? "Completed" : "Rejected", step.Code, step.ScreenIdBefore, step.ScreenIdAfter)).ToArray(),
            steps.Where(step => step.Code is not null).Select(step => new PreviewSimulationDiagnostic(
                step.Code, step.NodeId, step.Event, step.Role, step.TabId, step.Message)).ToArray());
}

public sealed record PreviewSessionStoreResult(string Code, PreviewSessionSnapshot? State = null,
    IReadOnlyList<PreviewInteractionStep>? Steps = null)
{
    // One bounded prior snapshot, retained only with the cached last result.
    [System.Text.Json.Serialization.JsonIgnore]
    public PreviewSessionSnapshot? PreviousState { get; init; }
}

/// <summary>Bounded, process-local preview state. No document journal or database writes.</summary>
public sealed class PreviewSessionStore : IDisposable
{
    private const int MaxSessions = 16;
    private const int MaxSessionsPerActor = 4;
    // Projection construction can allocate far more than the retained snapshot.
    private const int MaxConcurrentStarts = 2;
    private const int MaxEarlyCancellations = 8192;
    private const int MaxDocumentBytes = 8 * 1024 * 1024;
    private const int MaxValueBytes = 64 * 1024;
    private readonly IDocumentPreviewFactory factory;
    private readonly IDocumentAuthorization authorization;
    private readonly IDocumentReconnectReader revisions;
    private readonly TimeProvider clock;
    private readonly TimeSpan idleTimeout;
    private readonly ITimer timer;
    private readonly object sync = new();
    private readonly Dictionary<Guid, Entry> entries = [];
    private readonly Dictionary<string, int> startingByActor = new(StringComparer.Ordinal);
    private int starting;
    private readonly record struct StartKey(Guid DocumentId, string ActorId, Guid? Scope, Guid StartId);
    private sealed class PendingStart
    {
        public bool Cancelled { get; set; }
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly Dictionary<StartKey, PendingStart> pendingStarts = [];
    // A close can arrive before the corresponding POST. Keep only a bounded,
    // expiring marker, never a document or configuration, for that case.
    private readonly HashSet<StartKey> earlyCancellations = [];
    private readonly Queue<(StartKey Key, DateTimeOffset Created)> cancellationExpiry = new();

    private sealed class Entry(PreviewSessionOwner owner, PreviewSessionSnapshot state, DateTimeOffset lastAccess, Guid? startId = null)
    {
        public PreviewSessionOwner Owner { get; } = owner;
        public Guid? StartId { get; } = startId;
        public PreviewSessionSnapshot State { get; set; } = state;
        public DateTimeOffset LastAccess { get; set; } = lastAccess;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public PreviewSessionCommand? LastCommand { get; set; }
        public PreviewSessionStoreResult? LastResult { get; set; }
        public HashSet<Guid> CompletedOperationIds { get; } = [];
    }

    public PreviewSessionStore(IDocumentPreviewFactory factory, IDocumentAuthorization authorization, IDocumentReconnectReader revisions,
        TimeProvider? clock = null, TimeSpan? idleTimeout = null)
    {
        this.factory = factory;
        this.authorization = authorization;
        this.revisions = revisions;
        this.clock = clock ?? TimeProvider.System;
        this.idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(10);
        timer = this.clock.CreateTimer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public async Task<PreviewSessionStoreResult> StartAsync(Guid documentId, long? revision, PreviewSelection selection,
        PreviewSessionOwner owner, CancellationToken ct = default, Guid? startId = null)
    {
        if (selection is null || startId == Guid.Empty) return new("INVALID_PREVIEW_REQUEST");
        return await StartReservedAsync(documentId, owner, false,
            () => factory.CreateAsync(documentId, revision, selection, owner.Actor, ct), ct, startId);
    }

    public async Task<PreviewSessionStoreResult> StartComponentAsync(Guid documentId, long? revision,
        ComponentPlaygroundStart configuration, PreviewSessionOwner owner, CancellationToken ct = default, Guid? startId = null)
    {
        if (configuration is null || startId == Guid.Empty) return new("INVALID_PREVIEW_REQUEST");
        return await StartReservedAsync(documentId, owner, true,
            () => factory.CreateComponentAsync(documentId, revision, configuration, owner.Actor, ct), ct, startId);
    }

    private async Task<PreviewSessionStoreResult> StartReservedAsync(Guid documentId, PreviewSessionOwner owner,
        bool playground, Func<Task<DocumentPreviewResult>> create, CancellationToken ct, Guid? startId)
    {
        if (string.IsNullOrWhiteSpace(owner.Actor.Id) || !await authorization.CanReadAsync(owner.Actor, documentId, ct))
            return new("FORBIDDEN");
        ct.ThrowIfCancellationRequested();
        var actor = owner.Actor.Id;
        StartKey? key = startId is Guid correlation ? new(documentId, actor, owner.Scope, correlation) : null;
        lock (sync)
        {
            SweepLocked();
            if (key is { } start)
            {
                if (earlyCancellations.Contains(start)) return new("PREVIEW_SESSION_NOT_FOUND");
                if (pendingStarts.ContainsKey(start) || FindStartLocked(start) is not null)
                    return new("PREVIEW_OPERATION_CONFLICT");
            }
            var actorStarts = startingByActor.GetValueOrDefault(actor);
            var owned = entries.Values.Where(e => e.Owner.Actor.Id == actor).ToArray();
            // Reserve capacity before projection. Screen starts can still replace idle screen
            // sessions, but never evict a Playground; defer actual eviction until success.
            static bool CanEvict(IEnumerable<Entry> candidates) =>
                candidates.Any(e => e.State.Preview.PlaygroundAnchorId is null && e.Gate.CurrentCount > 0);
            // Do not admit a start that would consume another in-flight
            // reservation. Legacy replacement is possible only when the
            // corresponding retained quota is full and no competing start
            // is already reserving it.
            if (starting >= MaxConcurrentStarts ||
                owned.Length + actorStarts >= MaxSessionsPerActor &&
                    (playground || actorStarts != 0 || !CanEvict(owned)) ||
                entries.Count + starting >= MaxSessions &&
                    (playground || starting != 0 || !CanEvict(entries.Values)))
                return new("PREVIEW_SESSION_LIMIT");
            starting++;
            startingByActor[actor] = actorStarts + 1;
            if (key is { } admitted) pendingStarts.Add(admitted, new());
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            return await RegisterAsync(documentId, await create(), owner, ct, key);
        }
        finally
        {
            lock (sync)
            {
                starting--;
                if (key is { } finished && pendingStarts.Remove(finished, out var pending))
                    pending.Completed.TrySetResult();
                if (startingByActor[actor] == 1) startingByActor.Remove(actor);
                else startingByActor[actor]--;
            }
        }
    }

    private async Task<PreviewSessionStoreResult> RegisterAsync(Guid documentId, DocumentPreviewResult created,
        PreviewSessionOwner owner, CancellationToken ct, StartKey? key)
    {
        if (created.Preview is not { } preview) return new(created.Code);
        if (preview.Data.DocumentBytes > MaxDocumentBytes || ValueBytes(preview.Session) > MaxValueBytes) return new("PREVIEW_SESSION_MEMORY_LIMIT");
        if (!await authorization.CanReadAsync(owner.Actor, documentId, ct)) return new("FORBIDDEN");
        ct.ThrowIfCancellationRequested();
        lock (sync)
        {
            SweepLocked();
            ct.ThrowIfCancellationRequested();
            if (key is { } start && pendingStarts.GetValueOrDefault(start)?.Cancelled == true)
                return new("PREVIEW_SESSION_NOT_FOUND");
            // Starting a comparison must not evict an existing experiment.
            // Retain legacy Screen Preview eviction only for ordinary sessions.
            var playground = preview.PlaygroundAnchorId is not null;
            if (entries.Values.Count(e => e.Owner.Actor.Id == owner.Actor.Id) >= MaxSessionsPerActor &&
                (playground || !EvictLocked(e => e.Owner.Actor.Id == owner.Actor.Id && e.State.Preview.PlaygroundAnchorId is null)))
                return new("PREVIEW_SESSION_LIMIT");
            if (entries.Count >= MaxSessions &&
                (playground || !EvictLocked(e => e.State.Preview.PlaygroundAnchorId is null))) return new("PREVIEW_SESSION_LIMIT");
            var snapshot = new PreviewSessionSnapshot(Guid.NewGuid(), 0, preview, [])
            { PlaygroundEvents = playground ? [] : null, PlaygroundInspecting = preview.PlaygroundDiagnostics is { Count: > 0 } };
            entries.Add(snapshot.SessionId, new(owner, snapshot, clock.GetUtcNow(), key?.StartId));
            return new("OK", snapshot);
        }
    }

    private Entry? FindStartLocked(StartKey key) => entries.Values.FirstOrDefault(e =>
        e.StartId == key.StartId && e.Owner.Actor.Id == key.ActorId && e.Owner.Scope == key.Scope &&
        e.State.Preview.DocumentId == key.DocumentId);

    public async Task<PreviewSessionStoreResult> CancelStartAsync(Guid documentId, Guid startId,
        PreviewSessionOwner owner, CancellationToken ct = default)
    {
        if (startId == Guid.Empty) return new("INVALID_PREVIEW_REQUEST");
        if (string.IsNullOrWhiteSpace(owner.Actor.Id) || !await authorization.CanReadAsync(owner.Actor, documentId, ct))
            return new("FORBIDDEN");
        ct.ThrowIfCancellationRequested();
        var key = new StartKey(documentId, owner.Actor.Id, owner.Scope, startId);
        Guid? registeredId;
        Task? pendingCompletion = null;
        lock (sync)
        {
            SweepLocked();
            registeredId = FindStartLocked(key)?.State.SessionId;
            if (pendingStarts.TryGetValue(key, out var pending))
            {
                pending.Cancelled = true;
                pendingCompletion = pending.Completed.Task;
            }
            else if (registeredId is null && !earlyCancellations.Contains(key))
            {
                if (earlyCancellations.Count >= MaxEarlyCancellations) return new("PREVIEW_SESSION_LIMIT");
                earlyCancellations.Add(key);
                cancellationExpiry.Enqueue((key, clock.GetUtcNow()));
            }
        }
        // A registered session may already exist even if the response was lost.
        // Drain its operation gate as for an ordinary close; never use an
        // unrelated request-aborted token after recording cancellation.
        // The acknowledged cancellation also releases its in-flight admission
        // slot. A replacement can start immediately after this response.
        if (pendingCompletion is not null) await pendingCompletion;
        return registeredId is Guid sessionId
            ? await CloseAsync(documentId, sessionId, owner, CancellationToken.None)
            : new("OK");
    }

    // Called after the MCP grant's admitted operation has drained. Scope IDs
    // are unique to grants; browser sessions and other grants are unaffected.
    public void ReleaseScope(Guid scope)
    {
        lock (sync)
            foreach (var pair in entries.Where(p => p.Value.Owner.Scope == scope).ToArray())
                entries.Remove(pair.Key);
    }

    public Task<PreviewSessionStoreResult> GetAsync(Guid documentId, Guid sessionId, PreviewSessionOwner owner,
        CancellationToken ct = default)
        => AccessAsync(documentId, sessionId, owner, e => ValueTask.FromResult(new PreviewSessionStoreResult("OK", e.State)), ct);

    public Task<PreviewSessionStoreResult> CloseAsync(Guid documentId, Guid sessionId, PreviewSessionOwner owner,
        CancellationToken ct = default)
        => AccessAsync(documentId, sessionId, owner, e =>
        {
            lock (sync) entries.Remove(sessionId);
            return ValueTask.FromResult(new PreviewSessionStoreResult("OK"));
        }, ct);

    public async Task<PreviewSessionStoreResult> ExecuteAsync(Guid documentId, Guid sessionId,
        PreviewSessionOwner owner, PreviewSessionCommand command, CancellationToken ct = default)
    {
        if (command is null || command.OperationId == Guid.Empty || command.ExpectedVersion < 0 ||
            !Enum.IsDefined(command.Operation) ||
            command.Operation == PreviewSessionOperation.Interact && (command.Interactions is not { Count: > 0 and <= 128 } ||
                command.Interactions.Any(i => i is null || i.NodeId == Guid.Empty && i.CollectionAddress is null && i.Event is not ("Escape" or "OutsideClick" or "BackdropClick" or "CloseOverlay") || string.IsNullOrEmpty(i.Event) ||
                    i.Event.Length > 32 || i.Value?.Length > 4096 || i.Role?.Length > 32 || i.PartKey?.Length > 256 || i.TabId == Guid.Empty)) ||
            command.Operation != PreviewSessionOperation.Interact && command.Interactions is { Count: > 0 } ||
            (command.Operation == PreviewSessionOperation.AdvanceRevision) != (command.Revision is not null) || command.Revision < 0 ||
            (command.Operation == PreviewSessionOperation.Presentation) != (command.Presentation is not null) ||
            (command.Operation == PreviewSessionOperation.ConfigureComponent) != (command.Component is not null) ||
            command.Operation != PreviewSessionOperation.InspectState && command.InspectStates is not null ||
            (command.Operation == PreviewSessionOperation.SetPlaygroundVariable
                ? command.VariableId is null || command.VariableId == Guid.Empty || command.VariableValue is null
                : command.VariableId is not null || command.VariableValue is not null || command.VariableItem is not null || command.VariableSurfaceId is not null) ||
            (command.VariableItem is null && command.VariableSurfaceId is not null) ||
            (command.VariableItem is { } item && (item.RepeaterId == Guid.Empty || item.NodeId == Guid.Empty ||
                string.IsNullOrEmpty(item.ItemKey) || item.ItemKey.Length > DataBindingEvaluator.MaxPropertyLength + 2)) ||
            (command.InspectControl is { } inspectControl &&
                (command.Operation != PreviewSessionOperation.InspectState || command.InspectStates is null ||
                 !(inspectControl with { State = "Default" }).IsValid() ||
                 inspectControl.State is not ("Disabled" or "Checked" or "Unchecked" or "Indeterminate" or "Selected" or "Unselected" or "Open" or "Closed"))) ||
            (command.InspectVariant is { } manualVariant && (command.Operation != PreviewSessionOperation.InspectState ||
                command.InspectStates is null || manualVariant != "Base" && !Guid.TryParseExact(manualVariant, "D", out _))) ||
            !ControlPartStateOverride.ValidList(command.InspectStates))
            return new("INVALID_PREVIEW_REQUEST");

        if (command.Presentation is { } presentation && (!Enum.IsDefined(presentation.Theme) || presentation.Viewport is null ||
            !double.IsFinite(presentation.Viewport.Width) || !double.IsFinite(presentation.Viewport.Height) ||
            presentation.Viewport.Width <= 0 || presentation.Viewport.Height <= 0))
            return new("INVALID_PREVIEW_REQUEST");

        // Detach caller-owned collections, including the idempotency fingerprint.
        command = command with { Interactions = command.Interactions?.ToArray(), Component = command.Component?.Snapshot(),
            InspectStates = command.InspectStates?.ToArray() };
        return await AccessAsync(documentId, sessionId, owner, async entry =>
        {
            if (entry.LastCommand is { } previous && previous.OperationId == command.OperationId)
                return SameCommand(previous, command) ? entry.LastResult! : new("PREVIEW_OPERATION_CONFLICT", entry.State);
            if (entry.CompletedOperationIds.Contains(command.OperationId))
                return new("PREVIEW_OPERATION_CONFLICT", entry.State);
            if (entry.CompletedOperationIds.Count >= 65536)
                return new("PREVIEW_OPERATION_LIMIT", entry.State);
            if (command.ExpectedVersion != entry.State.Version)
                return new("PREVIEW_VERSION_CONFLICT", entry.State);

            var original = entry.State;
            var preview = original.Preview;
            var partStates = original.PartStates;
            var inspecting = original.PlaygroundInspecting;
            var interactiveSession = original.InteractiveSession;
            var inspectControlState = original.PlaygroundInspectControl;
            var inspectVariant = original.PlaygroundInspectVariant;
            if (inspecting && command.Operation is PreviewSessionOperation.Interact or PreviewSessionOperation.Back or PreviewSessionOperation.SetPlaygroundVariable)
                return new("PLAYGROUND_INSPECT_ONLY", original);
            var steps = new List<PreviewInteractionStep>();
            if (command.Revision is long revision)
            {
                // A component experiment is pinned until an explicit source refresh.
                // Ordinary screen revision advancement cannot reconstruct its source.
                if (preview.PlaygroundAnchorId is not null) return new("PREVIEW_REVISION_CONFLICT", original);
                if (revision <= preview.Revision) return new("PREVIEW_REVISION_CONFLICT");
                var advanced = await AdvanceAsync(preview, revision, owner.Actor, ct);
                ct.ThrowIfCancellationRequested();
                if (advanced.Preview is null)
                {
                    lock (sync) entries.Remove(sessionId);
                    return new(advanced.Code);
                }
                preview = advanced.Preview;
            }
            else if (command.Operation == PreviewSessionOperation.InspectState)
            {
                if (preview.PlaygroundAnchorId is null) return new("INVALID_PLAYGROUND_CONFIGURATION", original);
                if (preview.PlaygroundDiagnostics is { Count: > 0 } && (command.InspectStates is not { Count: 0 } || command.InspectControl is not null || command.InspectVariant is not null))
                    return new("PLAYGROUND_VISUAL_ONLY", original);
                var states = new List<ControlPartStateOverride>();
                try
                {
                    var baseline = interactiveSession ?? preview.Session;
                    preview = preview with { Session = baseline };
                    if (command.InspectControl is { } control)
                        preview = preview with { Session = ControlInteractionEngine.InspectControl(preview, control) };
                    if (command.InspectVariant is { } manual)
                    {
                        var settings = preview.PlaygroundConfiguration!;
                        if (preview.PlaygroundContext is null) return new("INVALID_PLAYGROUND_CONFIGURATION", original);
                        var definition = preview.Data.RuntimeDocument.ComponentDefinitions.Single(d => d.Id == settings.DefinitionId);
                        Guid? variant = manual == "Base" ? null : Guid.ParseExact(manual, "D");
                        if (variant is Guid id && !definition.Variants.Any(v => v.Id == id))
                            return new("INVALID_PLAYGROUND_CONFIGURATION", original);
                        var anchor = preview.PlaygroundAnchorId!.Value;
                        var tab = settings.SourceTabId is Guid sourceTab ? ComponentPlaygroundInstance.TemporaryId(anchor, sourceTab.ToString("D")) : (Guid?)null;
                        preview = preview with { Session = preview.Data.NormalizeSurfaces(preview.Session.WithInspectionVariant(
                            anchor, settings.DefinitionId, settings.TemplateRole, tab, variant)) };
                    }
                    if (command.InspectControl is not null || command.InspectVariant is not null)
                    {
                        if (ValueBytes(baseline) + ValueBytes(preview.Session) > MaxValueBytes)
                            return new("PREVIEW_SESSION_MEMORY_LIMIT", original);
                        interactiveSession = baseline;
                    }
                    else interactiveSession = null;
                    inspectControlState = command.InspectControl;
                    inspectVariant = command.InspectVariant;
                    foreach (var requested in command.InspectStates ?? [])
                    {
                        ct.ThrowIfCancellationRequested();
                        var scoped = preview.Session.ForSurface(requested.SurfaceId ?? Guid.Empty);
                        var projection = preview.Data.ProjectRuntime(scoped);
                        var state = projection.ResolveState(requested, requireAvailability: false);
                        if (states.Any(s => s.NodeId == state.NodeId && s.Role == state.Role &&
                            s.TabId == state.TabId && s.PartKey == state.PartKey && s.SurfaceId == state.SurfaceId))
                            return new("INVALID_PART_STATE", original);
                        states.Add(state);
                    }
                }
                catch (InvalidOperationException error)
                { return new(error is PreviewInteractionException e ? e.Code : "INVALID_PREVIEW_TARGET", original); }
                inspecting = command.InspectStates is not null;
                partStates = Array.AsReadOnly(states.ToArray());
            }
            else if (command.Operation == PreviewSessionOperation.SetPlaygroundVariable)
            {
                if (preview.PlaygroundAnchorId is null) return new("INVALID_PLAYGROUND_CONFIGURATION", original);
                try
                {
                    var next = preview.Data.NormalizeSurfaces(command.VariableItem is { } target
                        ? preview.Session.WithItemVariable(command.VariableId!.Value, command.VariableValue!, target, command.VariableSurfaceId ?? Guid.Empty)
                        : preview.Session.WithGlobalVariable(command.VariableId!.Value, command.VariableValue!));
                    if (ValueBytes(next) > MaxValueBytes) return new("PREVIEW_SESSION_MEMORY_LIMIT", original);
                    preview = preview with { Session = next };
                }
                catch (InvalidOperationException error)
                {
                    return new(error is BehaviorEvaluationException behavior ? behavior.Code :
                        error is PreviewInteractionException interaction ? interaction.Code : "INVALID_PREVIEW_REQUEST", original);
                }
            }
            else if (command.Operation == PreviewSessionOperation.ClearJournal)
            {
                if (preview.PlaygroundAnchorId is null) return new("INVALID_PLAYGROUND_CONFIGURATION", original);
                // Journal clearing changes neither runtime state nor transient visual flags.
            }
            else if (command.Operation is PreviewSessionOperation.ConfigureComponent or PreviewSessionOperation.RestoreComponent)
            {
                if (preview.PlaygroundConfiguration is null || preview.PlaygroundInitialConfiguration is null)
                    return new("INVALID_PLAYGROUND_CONFIGURATION", original);
                var configuration = command.Component ?? preview.PlaygroundInitialConfiguration;
                var configured = await factory.ReconfigureComponentAsync(preview, configuration, owner.Actor, ct);
                ct.ThrowIfCancellationRequested();
                if (configured.Preview is not { } replacement)
                    return new(configured.Code, original);
                if (replacement.Data.DocumentBytes > MaxDocumentBytes || ValueBytes(replacement.Session) > MaxValueBytes)
                    return new("PREVIEW_SESSION_MEMORY_LIMIT", original);
                preview = replacement;
                interactiveSession = null;
                inspectControlState = null;
                inspectVariant = null;
                partStates = [];
                inspecting = preview.PlaygroundDiagnostics is { Count: > 0 };
            }
            else if (command.Operation == PreviewSessionOperation.Interact)
            {
                foreach (var interaction in command.Interactions!)
                {
                    ct.ThrowIfCancellationRequested();
                    var beforeSession = preview.Session;
                    var before = beforeSession.Selection.ScreenId;
                    try
                    {
                        var next = ControlInteractionEngine.Execute(preview, interaction, partStates);
                        if (next.PartStates.Count > 128 || ValueBytes(next.Session) > MaxValueBytes)
                            throw new PreviewInteractionException("PREVIEW_SESSION_MEMORY_LIMIT", "Preview state exceeds its resource budget.");
                        preview = preview with { Session = next.Session };
                        partStates = next.PartStates;
                        steps.Add(new(interaction.NodeId, interaction.Event, next.Role, next.TabId, before,
                            preview.Session.Selection.ScreenId, next.Scenarios)
                        {
                            BehaviorTrace = next.Scenarios.Count > 0 && !ReferenceEquals(beforeSession.ActionTrace, next.Session.ActionTrace)
                                ? next.Session.ActionTrace : [],
                            ChangedVariableIds = next.Session.ChangedVariableIdsFrom(beforeSession)
                        });
                    }
                    catch (InvalidOperationException error)
                    {
                        var specific = error as PreviewInteractionException;
                        var behavior = error as BehaviorEvaluationException;
                        steps.Add(new(interaction.NodeId, interaction.Event, interaction.Role, interaction.TabId,
                            before, before, [], specific?.Code ?? behavior?.Code ?? "INVALID_PREVIEW_EVENT",
                            specific?.Message ?? behavior?.Message ?? "Event is outside the active screen or its scenario cannot execute."));
                        break;
                    }
                }
            }
            else
            {
                preview = preview with { Session = command.Operation switch
                {
                    PreviewSessionOperation.Back => preview.Session.Back(),
                    PreviewSessionOperation.Reset => preview.Session.Reset(),
                    PreviewSessionOperation.Restart => preview.Session.RestartFlow(),
                    PreviewSessionOperation.Presentation => preview.Session.WithPresentation(command.Presentation!.Theme, command.Presentation.Viewport),
                    _ => throw new InvalidOperationException("Unsupported preview operation.")
                } };
                preview = preview with { Session = preview.Data.NormalizeSurfaces(preview.Session) };
                if (command.Operation != PreviewSessionOperation.Presentation)
                {
                    partStates = []; inspecting = preview.PlaygroundDiagnostics is { Count: > 0 };
                    interactiveSession = null; inspectControlState = null; inspectVariant = null;
                }
                else if (preview.PlaygroundConfiguration is { } configuration)
                {
                    preview = preview with { PlaygroundConfiguration = configuration with
                    {
                        Theme = command.Presentation!.Theme, Viewport = command.Presentation.Viewport
                    } };
                    if (interactiveSession is not null)
                        interactiveSession = preview.Data.NormalizeSurfaces(interactiveSession.WithPresentation(command.Presentation.Theme, command.Presentation.Viewport));
                }
            }

            ct.ThrowIfCancellationRequested();
            var rejection = steps.LastOrDefault()?.Code;
            var changed = command.Operation != PreviewSessionOperation.Interact || steps.Any(step => step.Code is null);
            if (changed)
                entry.State = original with { Version = original.Version + 1, Preview = preview, PartStates = partStates,
                    PlaygroundInspecting = inspecting, InteractiveSession = interactiveSession, PlaygroundInspectControl = inspectControlState, PlaygroundInspectVariant = inspectVariant };
            if (original.PlaygroundEvents is { } events)
            {
                if (command.Operation is PreviewSessionOperation.ClearJournal or PreviewSessionOperation.Restart or PreviewSessionOperation.Reset)
                    entry.State = entry.State with { PlaygroundEvents = [] };
                else if (command.Operation != PreviewSessionOperation.Presentation)
                {
                    var next = command.Operation == PreviewSessionOperation.Interact
                        ? steps.Select(step => new PlaygroundEventEntry(entry.State.Version,
                            JournalEvent(step.Event), step.NodeId == Guid.Empty ? null : step.NodeId,
                            step.Code is null ? JournalRole(step.Role) : null, step.Code is null ? "Completed" : "Rejected"))
                        : new[] { new PlaygroundEventEntry(entry.State.Version, command.Operation.ToString(), null, null, "Completed") };
                    entry.State = entry.State with { PlaygroundEvents = Array.AsReadOnly(events.Concat(next).TakeLast(100).ToArray()) };
                }
            }
            // The old projected document is not needed for a configuration
            // operation; do not retain another full document through retry metadata.
            var result = new PreviewSessionStoreResult(rejection ?? "OK", entry.State, steps.ToArray())
            {
                PreviousState = command.Operation is PreviewSessionOperation.ConfigureComponent or PreviewSessionOperation.RestoreComponent
                    ? null : original
            };
            entry.CompletedOperationIds.Add(command.OperationId);
            entry.LastCommand = command;
            entry.LastResult = result;
            return result;
        }, ct);
    }

    private async Task<DocumentPreviewResult> AdvanceAsync(DocumentPreview previous, long revision, DocumentActor actor,
        CancellationToken ct)
    {
        var changes = await revisions.ReadAsync(previous.DocumentId, previous.Revision, actor, ct);
        if (changes.Code == "FORBIDDEN") return new("FORBIDDEN");
        if (changes.Code != "EVENTS" || changes.Revision is not long latest || latest < revision || changes.Events is not { } events)
            return new("PREVIEW_REVISION_CONFLICT");

        var screens = previous.Session.DependentScreenIds();
        var confirmedRevision = previous.Revision;
        foreach (var change in events)
        {
            if (confirmedRevision == revision) break;
            ct.ThrowIfCancellationRequested();
            if (change.DocumentId != previous.DocumentId || change.Revision != confirmedRevision + 1 ||
                !IsIndependent(change, screens)) return new("PREVIEW_REVISION_CONFLICT");
            confirmedRevision = change.Revision;
        }
        if (confirmedRevision != revision) return new("PREVIEW_REVISION_CONFLICT");

        var replacement = await factory.CreateAsync(previous.DocumentId, revision, previous.Session.InitialSelection(), actor, ct);
        if (replacement.Preview is not { } preview) return new(replacement.Code);
        if (preview.DocumentId != previous.DocumentId || preview.Revision != revision) return new("PREVIEW_REVISION_CONFLICT");
        if (preview.Data.DocumentBytes > MaxDocumentBytes) return new("PREVIEW_SESSION_MEMORY_LIMIT");
        // A variable definition is document-global. Do not retain snapshots with
        // stale IDs, types, nullability or initial values after an authoring edit.
        if (!previous.Session.VariableDefinitions.SequenceEqual(preview.Session.VariableDefinitions))
            return new("PREVIEW_REVISION_CONFLICT");
        PreviewSession retained;
        try { retained = preview.Data.NormalizeSurfaces(previous.Session.WithRevisionDefinition(preview.Session)); }
        catch (InvalidOperationException) { return new("PREVIEW_REVISION_CONFLICT"); }
        return new("OK", preview with { Session = retained });
    }

    private static bool IsIndependent(CommittedDocumentEvent change, IReadOnlySet<Guid> screens) => change.Payload switch
    {
        DocumentRenamed or PageRenamed or ScreenRenamed or VersionSaved or PageAdded or ScreenAdded or DatasetAdded => true,
        ScreenResized resized => !screens.Contains(resized.ScreenId),
        ScreenVariantChanged variant => !screens.Contains(variant.ScreenId),
        _ => change.AffectedScreenIds is { } affected && !affected.Any(screens.Contains)
    };

    private async Task<PreviewSessionStoreResult> AccessAsync(Guid documentId, Guid id, PreviewSessionOwner owner,
        Func<Entry, ValueTask<PreviewSessionStoreResult>> operation, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(owner.Actor.Id)) return new("FORBIDDEN");
        if (!await authorization.CanReadAsync(owner.Actor, documentId, ct))
        {
            // Access revocation releases every retained session for this actor
            // and document, even when the denial occurs before lookup.
            lock (sync)
                foreach (var pair in entries.Where(p => p.Value.Owner.Actor.Id == owner.Actor.Id &&
                    p.Value.State.Preview.DocumentId == documentId).ToArray())
                    entries.Remove(pair.Key);
            return new("FORBIDDEN");
        }
        Entry? entry;
        lock (sync)
        {
            SweepLocked();
            if (!entries.TryGetValue(id, out entry) || entry.State.Preview.DocumentId != documentId ||
                entry.Owner.Actor.Id != owner.Actor.Id || entry.Owner.Scope != owner.Scope)
                return new("PREVIEW_SESSION_NOT_FOUND");
        }
        await entry.Gate.WaitAsync(ct);
        try
        {
            if (!await authorization.CanReadAsync(owner.Actor, documentId, ct))
            {
                lock (sync) entries.Remove(id);
                return new("FORBIDDEN");
            }
            lock (sync)
            {
                if (!entries.TryGetValue(id, out var current) || !ReferenceEquals(current, entry) ||
                    clock.GetUtcNow() - entry.LastAccess >= idleTimeout)
                    return new("PREVIEW_SESSION_NOT_FOUND");
                entry.LastAccess = clock.GetUtcNow();
            }
            var result = await operation(entry);
            if (!await authorization.CanReadAsync(owner.Actor, documentId, ct))
            {
                lock (sync) entries.Remove(id);
                return new("FORBIDDEN");
            }
            lock (sync) entry.LastAccess = clock.GetUtcNow();
            return result;
        }
        finally { entry.Gate.Release(); }
    }

    private static string JournalEvent(string name) => name is
        "Click" or "Change" or "Submit" or "SetState" or "Hover" or "Pressed" or "Focused" or "Default" or
        "ScenarioHover" or "Leave" or "Focus" or "ContextMenu" or "KeyDown" or "ScrollTo" or "ScrollBy" or
        "ScrollIntoView" or "Split" or "Escape" or "OutsideClick" or "BackdropClick" or "CloseOverlay" or
        "SetCollectionView" or "SelectCollectionItem" or "SelectAllCollectionItems"
        ? name : "Interaction";

    private static string? JournalRole(string? role) => role is not null &&
        ControlTemplateContracts.All.Any(contract => contract.Parts.Any(part => part.Name == role)) ? role : null;

    private static bool SameCommand(PreviewSessionCommand first, PreviewSessionCommand second) =>
        first.ExpectedVersion == second.ExpectedVersion && first.Operation == second.Operation && first.Presentation == second.Presentation &&
        first.Revision == second.Revision && first.InspectControl == second.InspectControl && first.InspectVariant == second.InspectVariant && first.VariableId == second.VariableId && first.VariableValue == second.VariableValue &&
        first.VariableItem == second.VariableItem && first.VariableSurfaceId == second.VariableSurfaceId &&
        (first.Component is null ? second.Component is null : first.Component.SameAs(second.Component)) &&
        (first.InspectStates is null) == (second.InspectStates is null) &&
        (first.InspectStates ?? []).SequenceEqual(second.InspectStates ?? []) &&
        (first.Interactions ?? []).SequenceEqual(second.Interactions ?? []);

    private static long ValueBytes(PreviewSession session) =>
        session.RuntimeControlStateBytes() +
        session.OverlayInstances.Where(instance => instance.ControlPopup is not null)
            .SelectMany(instance => instance.ControlPopup!.DynamicParts)
            .Sum(part => 96L + 2L * (part.Key.Length + part.Value.Length + part.Label.Length)) +
        session.OverlayInstances.Where(instance => instance.ControlPopup is not null)
            .SelectMany(instance => instance.ControlPopup!.SecondaryDynamicParts)
            .Sum(part => 96L + 2L * (part.Key.Length + part.Value.Length + part.Label.Length));

    private void Sweep()
    {
        lock (sync) SweepLocked();
    }

    private void SweepLocked()
    {
        var cutoff = clock.GetUtcNow() - idleTimeout;
        foreach (var pair in entries.Where(p => p.Value.LastAccess <= cutoff).ToArray())
            RemoveIdleLocked(pair.Key, pair.Value);
        while (cancellationExpiry.TryPeek(out var cancellation) && cancellation.Created <= cutoff)
        {
            cancellationExpiry.Dequeue();
            earlyCancellations.Remove(cancellation.Key);
        }
    }

    private bool EvictLocked(Func<Entry, bool> predicate)
    {
        foreach (var pair in entries.Where(p => predicate(p.Value)).OrderBy(p => p.Value.LastAccess).ToArray())
            if (RemoveIdleLocked(pair.Key, pair.Value)) return true;
        return false;
    }

    private bool RemoveIdleLocked(Guid id, Entry entry)
    {
        if (!entry.Gate.Wait(0)) return false;
        try { return entries.Remove(id); }
        finally { entry.Gate.Release(); }
    }

    public void Dispose()
    {
        timer.Dispose();
        lock (sync)
        {
            entries.Clear();
            earlyCancellations.Clear();
            cancellationExpiry.Clear();
        }
    }
}
