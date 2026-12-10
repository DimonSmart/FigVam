using FigVam.Application.Connectors;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record DocumentPreview(Guid DocumentId, long Revision, PreviewSession Session,
    [property: System.Text.Json.Serialization.JsonIgnore] DocumentPreviewData Data)
{
    public IReadOnlyList<OverlaySurfaceLayout> OverlaySurfaces => Data.ProjectSurfaces(Session).Surfaces;
}
public sealed record DocumentPreviewResult(string Code, DocumentPreview? Preview = null,
    IReadOnlyList<StructureError>? DocumentDiagnostics = null, IReadOnlyList<PreviewDiagnostic>? PreviewDiagnostics = null);
public sealed record PreviewTrigger(Guid NodeId, PreviewEvent Event, Guid? TabId = null, double? NumericValue = null, double? PointX = null, double? PointY = null, Guid? TargetSurfaceId = null);

public interface IDocumentPreviewFactory
{
    Task<DocumentPreviewResult> CreateAsync(Guid documentId, long? revision, PreviewSelection selection,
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
        PreviewTabRuntimeIndex runtime;
        try { runtime = PreviewTabRuntimeIndex.Build(document, profile, selection.Theme); }
        catch (InvalidOperationException) { return new("INVALID_PREVIEW"); }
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
        foreach (var screen in document.Screens)
        {
            var memberIds = Screen(screen).NodeIds.ToHashSet();
            foreach (var variant in screen.Variants)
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
        var definition = new PreviewDefinition(document.Screens.Select(Screen).ToArray(),
            document.Screens.SelectMany(s => s.Variants.Select(v => new PreviewVariant(v.Id, s.Id))).ToArray(),
            document.Datasets.Select(d => d.Id).ToArray(), runtime.Scenarios, selection)
        {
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
        var diagnostics = PreviewValidator.Validate(definition);
        if (diagnostics.Count > 0) return new("INVALID_PREVIEW", PreviewDiagnostics: diagnostics);
        return new("OK", new(documentId, state.Revision, PreviewSession.Start(definition),
            new(document, authorization, PortableUiProfileResolver.Require(document.Profile, profile), remoteReader)));
    }
}
