using FigVam.Application.Connectors;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Tokens;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record DocumentPreview(Guid DocumentId, long Revision, PreviewSession Session,
    [property: System.Text.Json.Serialization.JsonIgnore] DocumentPreviewData Data)
{
    public IReadOnlyList<OverlaySurfaceLayout> OverlaySurfaces => Data.ProjectSurfaces(Session).Surfaces;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PlaygroundAnchorId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PlaygroundControlContext? PlaygroundContext { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<Guid, string>? PlaygroundContextBindings { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ControlTemplateContract? PlaygroundTemplateContract { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PlaygroundTemplateRole { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PreviewScenarioEvent>? PlaygroundScenarioEvents => PlaygroundAnchorId is null ? null : Session.ScenarioEvents();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PlaygroundDatasetChoice>? PlaygroundDatasets { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal ComponentPlaygroundStart? PlaygroundConfiguration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StructureError>? PlaygroundDiagnostics { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PlaygroundContextField>? PlaygroundSizeFields { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal ComponentPlaygroundStart? PlaygroundInitialConfiguration { get; init; }
}
public sealed record DocumentPreviewResult(string Code, DocumentPreview? Preview = null,
    IReadOnlyList<StructureError>? DocumentDiagnostics = null, IReadOnlyList<PreviewDiagnostic>? PreviewDiagnostics = null);
public sealed record PreviewTrigger(Guid NodeId, PreviewEvent Event, Guid? TabId = null, double? NumericValue = null, double? PointX = null, double? PointY = null, Guid? TargetSurfaceId = null);

// Temporary slot content has no persisted node IDs. Source items refer only
// to the original instance's assigned children; other items are client-local keys.
public sealed record ComponentPlaygroundSlotItem(Guid ItemId, string Kind, string? Text = null,
    double? Width = null, double? Height = null, Guid? AssetId = null, Guid? DefinitionId = null, Guid? VariantId = null);

// Application-level start configuration for a component experiment.
public sealed record ComponentPlaygroundStart(Guid DefinitionId, Guid? VariantId, TokenTheme Theme,
    PreviewViewport Viewport, IReadOnlyDictionary<Guid, ComponentValue>? Overrides = null, Guid? DatasetId = null,
    string? TemplateRole = null, Guid? SourceInstanceId = null,
    bool IgnoreSourceOverrides = false, bool? UseSourceVariant = null,
    IReadOnlyDictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>>? Slots = null,
    Guid? SourceControlId = null, Guid? SourceTabId = null,
    IReadOnlyDictionary<string, NodePropertyValue>? ControlContext = null, PlaygroundTabSettings? Tabs = null,
    string? DatasetFixtureJson = null, IReadOnlyDictionary<Guid, PrototypeValue>? InitialVariables = null,
    IReadOnlyDictionary<string, NodePropertyValue>? RootSize = null)
{
    internal ComponentPlaygroundStart Snapshot() => this with
    {
        Overrides = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, ComponentValue>(
            Overrides?.ToDictionary(p => p.Key, p => p.Value) ?? []),
        Slots = Slots is null ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>>(
            Slots.ToDictionary(p => p.Key, p => p.Value is null ? null! : (IReadOnlyList<ComponentPlaygroundSlotItem>)Array.AsReadOnly(p.Value.ToArray()))),
        ControlContext = ControlContext is null ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<string, NodePropertyValue>(
            ControlContext.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)),
        Tabs = Tabs is null ? null : Tabs with { Items = Tabs.Items is null ? null! : Array.AsReadOnly(Tabs.Items.ToArray()) },
        RootSize = RootSize is null ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<string, NodePropertyValue>(
            RootSize.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)),
        InitialVariables = InitialVariables is null ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PrototypeValue>(
            InitialVariables.ToDictionary(p => p.Key, p => p.Value))
    };

    internal bool SameAs(ComponentPlaygroundStart? other) => other is not null &&
        DefinitionId == other.DefinitionId && VariantId == other.VariantId && Theme == other.Theme &&
        Viewport == other.Viewport && DatasetId == other.DatasetId && TemplateRole == other.TemplateRole &&
        SourceInstanceId == other.SourceInstanceId && SourceControlId == other.SourceControlId &&
        SourceTabId == other.SourceTabId && IgnoreSourceOverrides == other.IgnoreSourceOverrides &&
        UseSourceVariant == other.UseSourceVariant && DatasetFixtureJson == other.DatasetFixtureJson &&
        (RootSize?.Count ?? 0) == (other.RootSize?.Count ?? 0) &&
        (RootSize ?? new Dictionary<string, NodePropertyValue>()).All(p => other.RootSize is not null &&
            other.RootSize.TryGetValue(p.Key, out var size) && p.Value == size) &&
        (InitialVariables?.Count ?? 0) == (other.InitialVariables?.Count ?? 0) &&
        (InitialVariables ?? new Dictionary<Guid, PrototypeValue>()).All(p =>
            other.InitialVariables is not null && other.InitialVariables.TryGetValue(p.Key, out var initial) && p.Value == initial) &&
        (Tabs is null ? other.Tabs is null : other.Tabs is not null && Tabs.Placement == other.Tabs.Placement &&
            Tabs.SelectedIndex == other.Tabs.SelectedIndex && Tabs.Items is not null && other.Tabs.Items is not null && Tabs.Items.SequenceEqual(other.Tabs.Items)) &&
        (ControlContext?.Count ?? 0) == (other.ControlContext?.Count ?? 0) &&
        (ControlContext ?? new Dictionary<string, NodePropertyValue>()).All(p => other.ControlContext is not null &&
            other.ControlContext.TryGetValue(p.Key, out var value) && p.Value == value) &&
        (Slots?.Count ?? 0) == (other.Slots?.Count ?? 0) &&
        (Slots ?? new Dictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>>()).All(p =>
            other.Slots is not null && other.Slots.TryGetValue(p.Key, out var items) && p.Value is not null && items is not null && p.Value.SequenceEqual(items)) &&
        (Overrides?.Count ?? 0) == (other.Overrides?.Count ?? 0) &&
        (Overrides ?? new Dictionary<Guid, ComponentValue>()).All(p =>
            other.Overrides is not null && other.Overrides.TryGetValue(p.Key, out var value) && p.Value == value);
}

public interface IDocumentPreviewFactory
{
    Task<DocumentPreviewResult> CreateAsync(Guid documentId, long? revision, PreviewSelection selection,
        DocumentActor actor, CancellationToken cancellationToken = default);
    Task<DocumentPreviewResult> CreateComponentAsync(Guid documentId, long? revision, ComponentPlaygroundStart configuration,
        DocumentActor actor, CancellationToken cancellationToken = default);
    Task<DocumentPreviewResult> ReconfigureComponentAsync(DocumentPreview previous, ComponentPlaygroundStart configuration,
        DocumentActor actor, CancellationToken cancellationToken = default);
    Task<DocumentPreviewResult> ReplayAsync(Guid documentId, long revision, PreviewSelection selection, IReadOnlyList<PreviewTrigger> triggers,
        DocumentActor actor, CancellationToken cancellationToken = default);
}

public sealed class DocumentPreviewFactory(IDocumentAuthorization authorization, IDocumentStateReader reader, INodeProfile profile, IRemoteJsonReader remoteReader) : IDocumentPreviewFactory
{
    public async Task<DocumentPreviewResult> ReplayAsync(Guid documentId, long revision, PreviewSelection selection,
        IReadOnlyList<PreviewTrigger> triggers, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        if (selection is null || triggers is null || triggers.Count > 128 ||
            triggers.Any(trigger => trigger is null || trigger.NodeId == Guid.Empty || !Enum.IsDefined(trigger.Event) ||
                trigger.TabId is { } tab && (tab == Guid.Empty || trigger.Event != PreviewEvent.Change) ||
                 trigger.NumericValue is { } number && (!double.IsFinite(number) || trigger.TabId is not null || trigger.Event is not (PreviewEvent.Change or PreviewEvent.Submit))))
            return new("INVALID_PREVIEW_REQUEST");
        var result = await CreateAsync(documentId, revision, selection, actor, cancellationToken);
        if (result.Preview is not { } preview)
            return result;
        var session = preview.Session;
        try
        {
            foreach (var trigger in triggers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                session = ControlInteractionEngine.ExecuteReplay(preview with { Session = session }, trigger).Session;
            }
        }
        catch (PreviewInteractionException error)
        {
            return new(error.Code);
        }
        catch (BehaviorEvaluationException error)
        {
            return new(error.Code, PreviewDiagnostics: [new(error.Code, error.NodeId ?? Guid.Empty, null, error.Message)]);
        }
        catch (InvalidOperationException)
        {
            return new("INVALID_PREVIEW_EVENT");
        }
        return result with { Preview = preview with { Session = session } };
    }

    public async Task<DocumentPreviewResult> CreateAsync(Guid documentId, long? revision, PreviewSelection selection,
        DocumentActor actor, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken)) return new("FORBIDDEN");
        if (documentId == Guid.Empty) return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        // One read supplies both the revision and every reference used by the session.
        var read = await reader.ReadAsync(documentId, revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        var document = state.Document;
        var errors = DocumentStructureValidator.Validate(document, profile);
        if (errors.Count > 0) return new("INVALID_DOCUMENT", DocumentDiagnostics: errors);
        return CreateRuntime(document, state.Revision, selection);
    }

    public Task<DocumentPreviewResult> CreateComponentAsync(Guid documentId, long? revision,
        ComponentPlaygroundStart configuration, DocumentActor actor, CancellationToken cancellationToken = default)
        => CreateComponentCoreAsync(documentId, revision, configuration, actor, null, cancellationToken);

    public Task<DocumentPreviewResult> ReconfigureComponentAsync(DocumentPreview previous, ComponentPlaygroundStart configuration,
        DocumentActor actor, CancellationToken cancellationToken = default)
        => CreateComponentCoreAsync(previous.DocumentId, previous.Revision, configuration, actor, previous, cancellationToken);

    private async Task<DocumentPreviewResult> CreateComponentCoreAsync(Guid documentId, long? revision,
        ComponentPlaygroundStart configuration, DocumentActor actor, DocumentPreview? previous, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken))
            return new("FORBIDDEN");
        if (documentId == Guid.Empty || configuration is null || configuration.DefinitionId == Guid.Empty)
            return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        if (previous is not null && (previous.PlaygroundConfiguration?.DefinitionId != configuration.DefinitionId ||
            previous.PlaygroundConfiguration?.SourceInstanceId != configuration.SourceInstanceId ||
            previous.PlaygroundConfiguration?.SourceControlId != configuration.SourceControlId ||
            previous.PlaygroundConfiguration?.SourceTabId != configuration.SourceTabId ||
            previous.PlaygroundConfiguration?.SourceControlId is not null && previous.PlaygroundConfiguration.TemplateRole != configuration.TemplateRole ||
            previous.PlaygroundAnchorId is null))
            return new("INVALID_PLAYGROUND_CONFIGURATION");
        configuration = configuration.Snapshot();
        if (!Enum.IsDefined(configuration.Theme) || configuration.Viewport is not { } viewport ||
            !double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height) || viewport.Width <= 0 || viewport.Height <= 0)
            return new("INVALID_PREVIEW_REQUEST");
        var read = await reader.ReadAsync(documentId, revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        var source = state.Document;
        var definition = source.ComponentDefinitions.FirstOrDefault(d => d.Id == configuration.DefinitionId);
        if (definition is null) return new("COMPONENT_NOT_FOUND");
        ComponentInstance? existingInstance = null;
        NodeStructure? existingControl = null;
        if (configuration.SourceInstanceId is not null && configuration.SourceControlId is not null ||
            configuration.SourceTabId is not null && configuration.SourceControlId is null)
            return new("INVALID_PLAYGROUND_SOURCE");
        if (configuration.SourceControlId is Guid sourceControlId)
        {
            existingControl = source.Nodes.FirstOrDefault(n => n.Id == sourceControlId);
            var assignment = existingControl is null ? null : ComponentPlaygroundExistingControl.Assignment(existingControl, configuration);
            if (assignment is null || assignment.DefinitionId != definition.Id)
                return new("INVALID_PLAYGROUND_SOURCE");
            if (configuration.UseSourceVariant == true ||
                previous is null && configuration.UseSourceVariant is null && configuration.VariantId is null)
                configuration = configuration with
                {
                    VariantId = assignment.StateVariants.FirstOrDefault(v => v.State == ControlVisualState.Default)?.VariantId,
                    UseSourceVariant = false
                };
        }
        else if (configuration.SourceInstanceId is Guid sourceInstanceId)
        {
            existingInstance = source.ComponentInstances.FirstOrDefault(i => i.NodeId == sourceInstanceId);
            if (existingInstance is null || existingInstance.DefinitionId != definition.Id || configuration.TemplateRole is not null)
                return new("INVALID_PLAYGROUND_SOURCE");
            if (configuration.UseSourceVariant == true ||
                previous is null && configuration.UseSourceVariant is null && configuration.VariantId is null)
                configuration = configuration with { VariantId = existingInstance.VariantId, UseSourceVariant = false };
        }
        else if (configuration.IgnoreSourceOverrides || configuration.UseSourceVariant == true)
            return new("INVALID_PLAYGROUND_SOURCE");
        if (configuration.VariantId is Guid variant && !definition.Variants.Any(v => v.Id == variant) ||
            configuration.DatasetId is Guid dataset && !source.Datasets.Any(d => d.Id == dataset))
            return new("INVALID_PREVIEW_REQUEST");
        var overrides = configuration.Overrides?.ToDictionary(p => p.Key, p => p.Value) ?? [];
        // Check the contract through the ordinary component/document validator.
        // Reject non-finite numeric values before JSON serialization.
        if (overrides.Count > definition.Parameters.Count ||
            overrides.Values.Any(v => v is null || v is ComponentNumber number && !double.IsFinite(number.Value)))
            return new("INVALID_PREVIEW_REQUEST");
        if (configuration.Slots is { } slots && (slots.Count > definition.Slots.Count || slots.Any(p =>
            !definition.Slots.Any(s => s.Id == p.Key) || p.Value is null || p.Value.Count > 64 ||
            p.Value.Any(item => item is null || item.ItemId == Guid.Empty || item.Kind is not ("Source" or "Text" or "Frame" or "Image" or "Component") ||
                item.Text?.Length > 4096 || item.Width is double w && (!double.IsFinite(w) || w <= 0 || w > 10000) ||
                item.Height is double h && (!double.IsFinite(h) || h <= 0 || h > 10000))) ||
            slots.Values.Sum(items => items.Count) > 64))
            return new("INVALID_PLAYGROUND_SLOT");
        if (configuration.ControlContext is { } contextFields && (contextFields.Count > 32 ||
            contextFields.Any(p => p.Key.Length > 64 || p.Value is not (NodeStringValue or NodeNumberValue or NodeBooleanValue or NodeEnumValue) ||
                p.Value is NodeNumberValue n && !double.IsFinite(n.Value) || p.Value is NodeStringValue s && (s.Value is null || s.Value.Length > 4096))) ||
            configuration.Tabs is { } tabs && (tabs.Items is null || tabs.Items.Count is < 1 or > 32 ||
                tabs.Items.Any(t => t is null || !NodeMetadataValidator.IsValidName(t.Title) || string.IsNullOrWhiteSpace(t.Title)) ||
                !Enum.IsDefined(tabs.Placement) || tabs.SelectedIndex is < 0))
            return new("INVALID_PLAYGROUND_CONTEXT");
        if (configuration.DatasetFixtureJson is not null &&
            (configuration.DatasetId is null || !DatasetValidator.IsValidFixture(configuration.DatasetFixtureJson)))
            return new("INVALID_PLAYGROUND_FIXTURE");
        if (configuration.InitialVariables is { } initialVariables)
        {
            if (initialVariables.Count > PrototypeVariable.MaxVariables) return new("INVALID_PLAYGROUND_VARIABLE");
            var variables = source.PrototypeVariables.ToDictionary(v => v.Id);
            try
            {
                foreach (var (id, value) in initialVariables)
                {
                    if (!variables.TryGetValue(id, out var variable)) return new("INVALID_PLAYGROUND_VARIABLE");
                    variable.ValidateValue(value);
                }
            }
            catch (BehaviorEvaluationException) { return new("INVALID_PLAYGROUND_VARIABLE"); }
        }
        if (System.Text.Encoding.UTF8.GetByteCount(System.Text.Json.JsonSerializer.Serialize(configuration)) > 64 * 1024)
            return new("PREVIEW_SESSION_MEMORY_LIMIT");
        var sourceErrors = DocumentStructureValidator.Validate(source, profile);
        if (sourceErrors.Count > 0) return new("INVALID_DOCUMENT", DocumentDiagnostics: sourceErrors);
        var effectiveProfile = PortableUiProfileResolver.Require(source.Profile, profile);
        var root = source.Nodes.Single(n => n.Id == definition.RootNodeId);
        // A non-structural experiment retains the same owner and screen IDs.
        // Nested occurrences and the standard template derive their IDs from the owner.
        var anchorId = previous?.PlaygroundAnchorId ?? Guid.NewGuid();
        var screenId = previous?.Session.InitialSelection().ScreenId ?? Guid.NewGuid();
        var anchor = ComponentVisualProjection.CreateAnchor(definition, root, effectiveProfile, anchorId);
        var page = new PageStructure(Guid.NewGuid(), [screenId]);
        var screen = new ScreenStructure(screenId, [anchorId], new(viewport.Width, viewport.Height));
        DocumentStructure validationDocument;
        IReadOnlyList<StructureError>? visualOnlyDiagnostics = null;
        DocumentStructure ProjectDesign()
        {
            var instance = new ComponentInstance(anchorId, definition.Id, configuration.VariantId, overrides,
                new Dictionary<Guid, IReadOnlyList<Guid>>());
            return ComponentVisualProjection.ProjectInstance(source, anchor, instance, screenId, screen.Dimensions) with
            { Pages = [.. source.Pages, page], Screens = [.. source.Screens, screen] };
        }
        var templateKind = definition.ControlTemplate?.ControlKind ??
            (source.Nodes.Any(n => TabControlDocument.TemplateDependencies(n.TabControl).Contains(definition.Id)) ? "TabControl" : null);
        if (existingControl is not null)
        {
            var copied = ComponentPlaygroundExistingControl.Create(source, definition, existingControl, anchorId,
                page, screen, configuration, overrides, effectiveProfile);
            if (copied.Document is null) return new(copied.Code);
            validationDocument = copied.Document;
        }
        else if (existingInstance is not null)
        {
            var copied = ComponentPlaygroundInstance.Create(source, definition, root, existingInstance, anchorId,
                page, screen, configuration, overrides, effectiveProfile);
            if (copied.Document is null) return new(copied.Code);
            validationDocument = copied.Document;
        }
        else if (templateKind is not null)
        {
            var template = ComponentPlaygroundTemplate.Create(source, definition, root, anchor, page, screen,
                templateKind, configuration, overrides, effectiveProfile);
            if (template.Document is null)
            {
                // Incomplete unassigned full templates are authored designs,
                // never substitute a native control or claim functional success.
                if (template.Code != "INVALID_PLAYGROUND_TEMPLATE" ||
                    configuration.TemplateRole is not (null or "Full") ||
                    template.Diagnostics is not { Count: > 0 } diagnostics)
                    return new(template.Code, DocumentDiagnostics: template.Diagnostics);
                visualOnlyDiagnostics = diagnostics;
                validationDocument = ProjectDesign();
            }
            else validationDocument = template.Document;
        }
        else
        {
            if (configuration.TemplateRole is not null) return new("INVALID_PLAYGROUND_CONFIGURATION");
            validationDocument = ProjectDesign();
        }
        if (configuration.Slots is { Count: > 0 })
        {
            if (existingControl is not null || templateKind is not null && existingInstance is null) return new("INVALID_PLAYGROUND_SLOT");
            var changedSlots = ComponentPlaygroundSlots.Apply(source, validationDocument, definition, existingInstance,
                anchorId, configuration.Slots, effectiveProfile);
            if (changedSlots is null) return new("INVALID_PLAYGROUND_SLOT");
            validationDocument = changedSlots;
        }
        var specialized = visualOnlyDiagnostics is null && (existingControl is not null || templateKind is not null && existingInstance is null);
        PlaygroundControlContext? contextInfo = null;
        if (specialized)
        {
            var contextResult = ComponentPlaygroundContext.Apply(validationDocument, anchorId, configuration, effectiveProfile);
            if (contextResult.Document is null) return new(contextResult.Code);
            validationDocument = contextResult.Document;
            contextInfo = contextResult.Context;
        }
        else if (configuration.ControlContext is { Count: > 0 } || configuration.Tabs is not null)
            return new("INVALID_PLAYGROUND_CONTEXT");
        var sizing = ComponentPlaygroundSizing.Apply(validationDocument, definition, root, anchorId, configuration.RootSize, specialized, effectiveProfile);
        if (sizing.Document is null) return new("INVALID_PLAYGROUND_SIZE");
        validationDocument = sizing.Document;
        var owner = validationDocument.Nodes.Single(n => n.Id == anchorId);
        if (specialized && owner.Kind == "RadioButton")
        {
            // A real second radio exercises the normal exclusive-selection engine.
            var peerId = ComponentPlaygroundInstance.TemporaryId(anchorId, "radio-peer");
            var group = owner.Properties.GetValueOrDefault("group") ?? effectiveProfile.GetProperty(owner.Kind, "group")?.DefaultValue ?? new NodeStringValue("group");
            var height = (owner.Properties.GetValueOrDefault("height") as NodeNumberValue)?.Value ?? 32;
            validationDocument = DocumentStructureEditor.AddNode(validationDocument, screenId, peerId, "RadioButton");
            validationDocument = validationDocument with { Nodes = validationDocument.Nodes.Select(n => n.Id != peerId ? n : n with
            {
                Name = "Demonstration peer",
                Properties = n.Properties.SetItem("group", group).SetItem("checked", new NodeBooleanValue(false))
                    .SetItem("text", new NodeStringValue("Another option")).SetItem("y", new NodeNumberValue(Math.Clamp(height + 12, 0, 10000)))
            }).ToArray() };
        }
        ControlTemplateAssignment? resolvedAssignment = null;
        string? actualRole = null;
        if (specialized && owner.ControlTemplate is { } templates)
        {
            if (templates.Full.Assignment.DefinitionId == definition.Id && configuration.TemplateRole is null or "Full")
                (actualRole, resolvedAssignment) = ("Full", templates.Full.Assignment);
            else foreach (var part in templates.PartTemplates)
                if (part.Value.Assignment.DefinitionId == definition.Id && (configuration.TemplateRole is null || configuration.TemplateRole == part.Key))
                { (actualRole, resolvedAssignment) = (part.Key, part.Value.Assignment); break; }
        }
        else if (specialized && owner.TabControl is { } resolvedTabs)
        {
            if (configuration.TemplateRole != "IndividualHeader" && resolvedTabs.HeaderTemplate.DefinitionId == definition.Id)
                (actualRole, resolvedAssignment) = ("Header", resolvedTabs.HeaderTemplate);
            else
            {
                var mappedTab = configuration.SourceTabId is Guid sourceTab
                    ? ComponentPlaygroundInstance.TemporaryId(anchorId, sourceTab.ToString("D"))
                    : (Guid?)null;
                var individual = resolvedTabs.Tabs.FirstOrDefault(t =>
                    (mappedTab is null || t.ContentNodeId == mappedTab) &&
                    t.HeaderTemplate?.DefinitionId == definition.Id)?.HeaderTemplate;
                if (individual is not null)
                    (actualRole, resolvedAssignment) = ("IndividualHeader", individual);
            }
        }
        // Apply only to the temporary projection. A custom fixture must not
        // access a remote connector or mutate the saved dataset.
        if (configuration.DatasetFixtureJson is { } fixture)
            validationDocument = validationDocument with { Datasets = validationDocument.Datasets.Select(d =>
                d.Id == configuration.DatasetId ? d with { FixtureJson = fixture, ConnectorId = null } : d).ToArray() };
        if (configuration.InitialVariables is { Count: > 0 } initialValues)
            validationDocument = validationDocument with { PrototypeVariables = validationDocument.PrototypeVariables.Select(v =>
                initialValues.TryGetValue(v.Id, out var initial) ? v with { InitialValue = initial } : v).ToArray() };
        var errors = DocumentStructureValidator.Validate(validationDocument, profile);
        if (errors.Count > 0) return new("INVALID_PLAYGROUND_CONFIGURATION", DocumentDiagnostics: errors);
        cancellationToken.ThrowIfCancellationRequested();
        // Keep authored screens as structural owners of the dependency nodes.
        // Repeaters revalidate the complete document during projection. Dropping
        // those screens orphaned definition roots and invalidated every collection.
        // Runtime reachability is restricted separately by the session index.
        var isolated = validationDocument;
        // Map only retained authored copies. Definition occurrences are resolved by the common runtime index.
        var copiedSources = new Dictionary<Guid, Guid>();
        if ((existingControl?.Id ?? existingInstance?.NodeId) is Guid copiedRoot)
        {
            var retainedIds = isolated.Nodes.Select(n => n.Id).ToHashSet();
            foreach (var node in source.Nodes)
            {
                var target = node.Id == copiedRoot ? anchorId : ComponentPlaygroundInstance.TemporaryId(anchorId, node.Id.ToString("D"));
                if (retainedIds.Contains(target)) copiedSources.Add(node.Id, target);
            }
        }
        var result = CreateRuntime(isolated, state.Revision, new(screenId, null, configuration.DatasetId, configuration.Theme, viewport),
            anchorId, copiedSources, configuration);
        return result.Preview is { } preview ? result with { Preview = preview with
        {
            PlaygroundConfiguration = configuration,
            PlaygroundInitialConfiguration = previous?.PlaygroundInitialConfiguration ?? configuration,
            PlaygroundContext = contextInfo,
            PlaygroundContextBindings = resolvedAssignment?.ContextBindings,
            PlaygroundTemplateRole = actualRole,
            PlaygroundTemplateContract = templateKind is null ? null : ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == templateKind),
            PlaygroundDiagnostics = visualOnlyDiagnostics,
            PlaygroundSizeFields = sizing.Fields,
            PlaygroundDatasets = source.Datasets.Take(100).Select(d => new PlaygroundDatasetChoice(d.Id, d.Name)).ToArray()
        } } : result;
    }

    private DocumentPreviewResult CreateRuntime(DocumentStructure document, long revision, PreviewSelection selection,
        Guid? playgroundAnchorId = null, IReadOnlyDictionary<Guid, Guid>? playgroundSources = null,
        ComponentPlaygroundStart? playgroundConfiguration = null)
    {
        PreviewTabRuntimeIndex runtime;
        try
        {
            document = BindingContexts.Compile(document, profile);
            runtime = PreviewTabRuntimeIndex.Build(document, profile, selection.Theme, selection.DatasetId, playgroundSources: playgroundSources, playgroundScreenId: playgroundAnchorId is null ? null : selection.ScreenId);
        }
        catch (InvalidOperationException) { return new("INVALID_PREVIEW"); }
        var definition = BuildDefinition(document, profile, selection, runtime);
        var effectiveProfile = PortableUiProfileResolver.Require(document.Profile, profile);
        var diagnostics = PreviewValidator.Validate(definition);
        if (diagnostics.Count > 0) return new("INVALID_PREVIEW", PreviewDiagnostics: diagnostics);
        var session = PreviewSession.Start(definition);
        var data = new DocumentPreviewData(document, authorization, effectiveProfile, remoteReader, playgroundSources,
            playgroundAnchorId is null ? null : selection.ScreenId, playgroundAnchorId, playgroundConfiguration);
        try { session = data.NormalizeSurfaces(session); }
        catch (BehaviorEvaluationException error)
        { return new(error.Code, PreviewDiagnostics: [new(error.Code, error.NodeId ?? Guid.Empty, null, error.Message)]); }
        return new("OK", new(document.Id, revision, session, data) { PlaygroundAnchorId = playgroundAnchorId });
    }

    internal static PreviewDefinition BuildDefinition(DocumentStructure document, INodeProfile profile, PreviewSelection selection, PreviewTabRuntimeIndex runtime, RuntimeDatasetState? datasets = null)
    {
        var effectiveData = datasets?.Project(document) ?? document;
        var reachable = runtime.Screens.Select(s => s.Id).ToHashSet();
        var screens = document.Screens.Where(s => reachable.Contains(s.Id)).ToArray();
        PreviewScreen Screen(ScreenStructure screen) => runtime.Screens.Single(s => s.Id == screen.Id);
        var valueConstraints = runtime.Nodes.Values
            .Select(node => (node.Id, Constraint: VisualNodeProfile.DemoValueConstraint(profile, node)))
            .Where(item => item.Constraint is not null)
            .ToDictionary(item => item.Id, item => item.Constraint!);
        var radioGroups = runtime.Nodes.Values.Where(node => node.Kind == "RadioButton")
            .ToDictionary(node => node.Id, node =>
                (node.Properties.GetValueOrDefault("group") as NodeStringValue)?.Value ??
                (profile.GetProperty(node.Kind, "group")?.DefaultValue as NodeStringValue)?.Value ?? "group");
        var variantConstraints = new Dictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>>();
        var variantRadioGroups = new Dictionary<Guid, IReadOnlyDictionary<Guid, string>>();
        foreach (var screen in screens)
        {
            var memberIds = Screen(screen).NodeIds.ToHashSet();
            foreach (var variant in screen.Variants.Where(v => v.WidthRange is null))
            {
                variantConstraints[variant.Id] = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueConstraint>(
                    runtime.Nodes.Values.Where(node => memberIds.Contains(node.Id))
                        .Select(node => (node.Id, Constraint: VisualNodeProfile.DemoValueConstraint(profile, node, variant.Overrides)))
                        .Where(item => item.Constraint is not null)
                        .ToDictionary(item => item.Id, item => item.Constraint!));
                variantRadioGroups[variant.Id] = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(
                    runtime.Nodes.Values.Where(node => memberIds.Contains(node.Id) && node.Kind == "RadioButton")
                        .ToDictionary(node => node.Id, node =>
                            (variant.Overrides.LastOrDefault(item => item.NodeId == node.Id && item.Property == "group")?.Value as NodeStringValue)?.Value ??
                            radioGroups.GetValueOrDefault(node.Id, "group")));
            }
        }
        // A value entered in Password mode must remain private even when a later
        // variant, dataset or component parameter changes the visual editor mode.
        var sensitiveSources = document.Nodes.Where(n => n.Kind == "TextInput" &&
                (n.Properties.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" } ||
                 n.DataBindings.ContainsKey("inputType"))).Select(n => n.Id).ToHashSet();
        sensitiveSources.UnionWith(document.Screens.SelectMany(s => s.Variants).SelectMany(v => v.Overrides)
            .Where(o => o.Property == "inputType" && o.Value is NodeEnumValue { Value: "Password" }).Select(o => o.NodeId));
        sensitiveSources.UnionWith(document.ComponentDefinitions.SelectMany(d => d.Bindings)
            .Where(b => b.Property == "inputType").Select(b => b.NodeId));
        var sensitiveInputs = runtime.Nodes.Values.Where(n => n.Kind == "TextInput" &&
                (sensitiveSources.Contains(n.Id) || sensitiveSources.Contains(runtime.SourceIds.GetValueOrDefault(n.Id, n.Id)) ||
                 n.Properties.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" } ||
                 n.DataBindings.ContainsKey("inputType"))).Select(n => n.Id).ToHashSet();
        var effectiveProfile = PortableUiProfileResolver.Require(document.Profile, profile);
        var boundValues = runtime.Nodes.Values.Where(n => n.PrototypeBindings.ContainsKey("value"))
            .ToDictionary(n => n.Id, n => n.PrototypeBindings["value"]);
        var hasBindings = runtime.Nodes.Values.Any(n => n.PrototypeBindings.Count > 0);
        var variantsById = document.Screens.SelectMany(s => s.Variants).ToDictionary(v => v.Id);
        PreviewDemoValue? ResolveDefault(Guid id, Guid? variantId, Guid? datasetId)
        {
            var node = runtime.Nodes[id];
            if (PreviewDemoValues.KindForNode(node.Kind) is not { } kind) return null;
            if (node.TabControl is { } tabs)
                return TabControlSelection.Initial(tabs) is Guid tab ? new PreviewOptionValue(tab.ToString("D")) : null;
            var fields = variantId is Guid variant && variantsById.TryGetValue(variant, out var selected)
                ? selected.Overrides.Where(o => o.NodeId == id).ToDictionary(o => o.Property, o => o.Value)
                : new Dictionary<string, NodePropertyValue>();
            NodePropertyValue? Effective(string property)
            {
                if (node.DataBindings.TryGetValue(property, out var binding))
                {
                    var value = NodeDataBindingEvaluator.Evaluate(effectiveData, node, property,
                        datasetId is Guid dataset ? binding with { DatasetId = dataset } : binding, effectiveProfile);
                    if (value.Diagnostic is null) return value.Value;
                }
                return fields.GetValueOrDefault(property) ?? node.Properties.GetValueOrDefault(property) ??
                    effectiveProfile.GetProperty(node.Kind, property)?.DefaultValue;
            }
            if (kind is PreviewValueKind.Boolean or PreviewValueKind.Checkbox)
            {
                var flag = Effective("checked") is NodeBooleanValue { Value: true };
                return kind == PreviewValueKind.Checkbox
                    ? new PreviewCheckboxValue(Effective("indeterminate") is NodeBooleanValue { Value: true } ? null : flag)
                    : new PreviewBooleanValue(flag);
            }
            return Effective("value") switch
            {
                NodeStringValue text when kind == PreviewValueKind.String => new PreviewStringValue(text.Value),
                NodeStringValue text when kind == PreviewValueKind.OptionId => new PreviewOptionValue(text.Value),
                NodeStringValue text when kind == PreviewValueKind.Date => new PreviewDateValue(text.Value),
                NodeStringValue text when kind == PreviewValueKind.Time => new PreviewTimeValue(text.Value),
                NodeStringValue text when kind == PreviewValueKind.Color => new PreviewColorValue(text.Value),
                NodeNumberValue number => new PreviewNumberValue(number.Value),
                _ => null
            };
        }
        var collectionSources = document.Nodes.Where(n => n.Repeater?.ItemKey is not null).ToDictionary(n => n.Id);
        RepeaterCollectionInfo ResolveCollection(PreviewControlAddress address, Guid sourceId, Guid? datasetId,
            CollectionView? view, IReadOnlyDictionary<Guid, PrototypeValue> variables, Func<string, bool> expanded, RuntimeDatasetState datasets)
        {
            var source = collectionSources[sourceId];
            var config = source.Repeater! with { View = view, DatasetId = datasetId ?? source.Repeater!.DatasetId };
            var parent = runtime.SurfaceItemContexts.GetValueOrDefault(address.SurfaceId)?.GetValueOrDefault(address.NodeId)
                ?? runtime.ItemContexts.GetValueOrDefault(address.NodeId);
            if (parent?.RuntimeAddress is { } parentAddress)
                parent = parent with { Item = datasets.Read(parentAddress) };
            var effectiveDocument = datasets.Project(document);
            PrototypeValue Variable(Guid id) => variables[id];
            var result = config.UseParentItem && parent is not null
                ? NodeRepeaterEvaluator.Evaluate(effectiveDocument, source, config, profile, parent.Item, parent, variableValue: Variable)
                : NodeRepeaterEvaluator.Evaluate(effectiveDocument, source, config, profile, Variable, parent: parent);
            return RepeaterCollectionInfo.From(sourceId, config, result, expanded);
        }
        return new PreviewDefinition(screens.Select(Screen).ToArray(),
            screens.SelectMany(s => s.Variants.Where(v => v.WidthRange is null).Select(v => new PreviewVariant(v.Id, s.Id))).ToArray(),
            document.Datasets.Select(d => d.Id).ToArray(), runtime.Scenarios, selection)
        {
            Variables = document.PrototypeVariables,
            BlockedScenarioEvents = runtime.BlockedScenarioEvents,
            DatasetFixtures = document.Datasets.ToDictionary(d => d.Id, d => d.FixtureJson),
            ControlDefaultResolver = ResolveDefault,
            BoundValues = boundValues,
            EditableBoundValueIds = runtime.Nodes.Values.Where(n => n.Kind != "ProgressBar" && n.PrototypeBindings.ContainsKey("value")).Select(n => n.Id).ToHashSet(),
            DefaultCheckedBindings = runtime.Nodes.Values.Where(n => (n.Kind is "RadioButton" or "Switch") && n.PrototypeBindings.ContainsKey("checked"))
                .ToDictionary(n => n.Id, n => n.PrototypeBindings["checked"]),
            CheckedBindings = runtime.Nodes.Values.Where(n => n.Kind == "Checkbox" && n.PrototypeBindings.ContainsKey("checked")).ToDictionary(n => n.Id, n => n.PrototypeBindings["checked"]),
            IndeterminateBindings = runtime.Nodes.Values.Where(n => n.Kind == "Checkbox" && n.PrototypeBindings.ContainsKey("indeterminate")).ToDictionary(n => n.Id, n => n.PrototypeBindings["indeterminate"]),
            HasBehaviorBindings = hasBindings,
            ControlReferenceScopes = runtime.ReferenceScopes,
            ItemContexts = runtime.ItemContexts,
            CollectionContexts = runtime.Collections,
            AuthoredCollectionViews = collectionSources.ToDictionary(p => p.Key, p => p.Value.Repeater!.View),
            RepeaterDefinitions = collectionSources.ToDictionary(p => p.Key, p => p.Value.Repeater!),
            CollectionResolver = ResolveCollection,
            GroupContexts = runtime.Groups,
            GroupSourceNodeIds = DocumentBehaviorValidator.GroupContextSources(document),
            GroupHeaderRepeaters = document.Nodes.Where(n => n.Repeater?.GroupHeaderTemplateNodeId is not null).Select(n => n.Id).ToHashSet(),
            SurfaceItemContexts = runtime.SurfaceItemContexts,
            SurfaceMembers = runtime.SurfaceMembers,
            DefaultMembers = runtime.DefaultMembers,
            ItemSourceNodeIds = DocumentBehaviorValidator.ItemContextSources(document),
            TabAncestors = runtime.Ancestors,
            TabAliases = runtime.TabAliases,
            SourceNodeIds = runtime.SourceIds,
            SensitiveTextInputs = sensitiveInputs,
            TextInputIds = runtime.Nodes.Values.Where(n => n.Kind == "TextInput").Select(n => n.Id).ToHashSet(),
            TabDefaults = runtime.Nodes.Values.Where(n => n.TabControl is not null)
                .ToDictionary(n => n.Id, n => TabControlSelection.Initial(n.TabControl!)),
            ValueKinds = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueKind>(
                runtime.Nodes.Values.Select(node => (node.Id, Kind: PreviewDemoValues.KindForNode(node.Kind)))
                    .Where(item => item.Kind is not null)
                    .ToDictionary(item => item.Id, item => item.Kind!.Value)),
            ValueConstraints = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, PreviewValueConstraint>(valueConstraints),
            VariantValueConstraints = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>>(variantConstraints),
            RadioGroups = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(radioGroups),
            VariantRadioGroups = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, string>>(variantRadioGroups)
        };
    }

}
