using System.Text;
using System.Text.Json;
using FigVam.Application.Connectors;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public enum PreviewDataStatus { Ready, Loading, Error, Empty }
public enum PreviewDataSource { Fixture, Remote }
public sealed record PreviewDatasetState(Guid DatasetId, PreviewDataStatus Status, PreviewDataSource Source,
    RemoteJsonStatus? RemoteError = null);
public sealed record PreviewDataResult(string Code, PreviewDatasetState? State = null);
public sealed record PreviewBindingResult(string Code, NodeDataResult? Evaluation = null);
public sealed record PreviewRepeaterResult(string Code, NodeRepeaterResult? Evaluation = null);


public sealed record ControlPopupLayoutProjection(Guid SurfaceId, Guid OwnerNodeId, Guid ContentRootNodeId,
    OverlaySurfaceLayout Surface, LayoutResult Layout, IReadOnlyList<NodeStructure> Nodes);

// A server-side, ephemeral capability. Payloads never enter Preview history or document state.
public sealed class DocumentPreviewData
{
    private sealed record Entry(PreviewDatasetState State, JsonElement? Remote = null, int Bytes = 0);
    private readonly DocumentStructure document;
    private readonly IDocumentAuthorization authorization;
    private readonly INodeProfile profile;
    private readonly IRemoteJsonReader reader;
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries = [];

    internal int DocumentBytes { get; }

    internal DocumentPreviewData(DocumentStructure document, IDocumentAuthorization authorization, INodeProfile profile, IRemoteJsonReader reader)
    {
        // Detach mutable collection implementations supplied by a state reader.
        var serialized = JsonSerializer.Serialize(document);
        DocumentBytes = Encoding.UTF8.GetByteCount(serialized);
        this.document = JsonSerializer.Deserialize<DocumentStructure>(serialized)!;
        this.authorization = authorization;
        this.profile = profile;
        this.reader = reader;
    }

    internal INodeProfile Profile => profile;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FigVam.Domain.Preview.PreviewSession, OverlayLayoutProjection> surfaceLayouts = new();

    internal OverlayLayoutProjection ProjectSurfaces(FigVam.Domain.Preview.PreviewSession session) =>
        surfaceLayouts.GetValue(session, current => OverlaySurfaceProjection.Calculate(document, profile, current));

    internal FigVam.Domain.Preview.PreviewSession NormalizeSurfaces(FigVam.Domain.Preview.PreviewSession session) =>
        session.OverlayInstances.Any(o => o.Configuration?.PlacementMode == FigVam.Domain.Preview.OverlayPlacementMode.Anchor)
            ? session.WithoutOverlayInstances(ProjectSurfaces(session).MissingAnchorInstances)
            : session;


    public ControlPopupLayoutProjection? ProjectControlPopup(PreviewSession session, Guid surfaceId,
        IReadOnlyList<ControlPartStateOverride>? partStates = null)
    {
        var surface = ProjectSurfaces(session).Surfaces.FirstOrDefault(item =>
            item.InstanceId == surfaceId && item.ContentSource == "ControlTemplatePart" &&
            item.OwnerNodeId is not null && item.ContentRootNodeId is not null);
        if (surface is null || surface.OwnerNodeId is not Guid ownerId || surface.ContentRootNodeId is not Guid rootId)
            return null;

        var runtime = PreviewRuntimeProjection.Create(document, profile, session, partStates);
        var nodes = runtime.Nodes.ToDictionary(pair => pair.Key, pair => pair.Value);
        if (!nodes.TryGetValue(rootId, out var popupRoot)) return null;
        if (nodes.Values.FirstOrDefault(node => node.DisclosureOwner?.ControlId == ownerId) is { } owner)
            nodes[owner.Id] = owner with { ChildIds = owner.ChildIds.Where(child => child != rootId).ToArray() };

        var rootProperties = popupRoot.Properties.SetItem("visible", new NodeBooleanValue(true));
        if (profile.GetProperty(popupRoot.Kind, "width") is not null)
            rootProperties = rootProperties.SetItem("width", new NodeNumberValue(surface.Bounds.Width));
        if (profile.GetProperty(popupRoot.Kind, "height") is not null)
            rootProperties = rootProperties.SetItem("height", new NodeNumberValue(surface.Bounds.Height));
        if (profile.GetProperty(popupRoot.Kind, "widthMode") is not null)
            rootProperties = rootProperties.SetItem("widthMode", new NodeEnumValue("Fixed"));
        if (profile.GetProperty(popupRoot.Kind, "heightMode") is not null)
            rootProperties = rootProperties.SetItem("heightMode", new NodeEnumValue("Fixed"));
        if (profile.GetProperty(popupRoot.Kind, "x") is not null)
            rootProperties = rootProperties.SetItem("x", new NodeNumberValue(0));
        if (profile.GetProperty(popupRoot.Kind, "y") is not null)
            rootProperties = rootProperties.SetItem("y", new NodeNumberValue(0));
        nodes[rootId] = popupRoot with { Properties = rootProperties };

        var screenId = Guid.NewGuid();
        var dimensions = new ScreenDimensions(surface.Bounds.Width, surface.Bounds.Height);
        var syntheticScreen = new ScreenStructure(screenId, [rootId], dimensions) { Name = "Control Popup" };
        var popupDocument = document with { Screens = [syntheticScreen], Nodes = nodes.Values.ToArray() };
        var layout = DocumentScreenLayout.Calculate(popupDocument, screenId, profile, dimensions,
            session.Selection.Theme, projectControls: false);

        var descendants = new List<NodeStructure>();
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(rootId);
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id) || !nodes.TryGetValue(id, out var node)) continue;
            descendants.Add(node);
            foreach (var child in node.ChildIds) pending.Push(child);
        }
        return new(surfaceId, ownerId, rootId, surface, layout, descendants);
    }

    internal PreviewRuntimeProjection ProjectRuntime(FigVam.Domain.Preview.PreviewSession session,
        IReadOnlyList<ControlPartStateOverride>? partStates = null)
        => PreviewRuntimeProjection.Create(document, profile, session, partStates);

    private async Task<bool> Allowed(DocumentActor actor, CancellationToken ct)
        => !string.IsNullOrWhiteSpace(actor.Id) && await authorization.CanReadAsync(actor, document.Id, ct);

    public async Task<PreviewDataResult> GetStateAsync(Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        lock (gate) return new("OK", EntryFor(dataset).State);
    }

    public async Task<PreviewDataResult> UseFixtureAsync(Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        lock (gate)
        {
            if (EntryFor(dataset).State.Status == PreviewDataStatus.Loading) return new("BUSY");
            entries.Remove(datasetId);
            return new("OK", EntryFor(dataset).State);
        }
    }

    public async Task<PreviewDataResult> RefreshAsync(Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        if (dataset.ConnectorId is not { } connectorId) return new("CONNECTOR_NOT_CONFIGURED");
        lock (gate)
        {
            if (EntryFor(dataset).State.Status == PreviewDataStatus.Loading) return new("BUSY");
            entries[datasetId] = new(new(datasetId, PreviewDataStatus.Loading, PreviewDataSource.Fixture));
        }
        RemoteJsonResult result;
        try { result = await reader.ReadAsync(connectorId, ct); }
        catch (OperationCanceledException) { result = new(RemoteJsonStatus.Cancelled); }
        catch (Exception) { result = new(RemoteJsonStatus.UpstreamFailure); }
        // Recheck after I/O so a revoked grant cannot release or retain a fetched payload.
        bool allowed;
        try { allowed = await Allowed(actor, CancellationToken.None); }
        catch { lock (gate) entries.Remove(datasetId); throw; }
        lock (gate)
        {
            if (!allowed) { entries.Remove(datasetId); return new("FORBIDDEN"); }
            if (ct.IsCancellationRequested) result = new(RemoteJsonStatus.Cancelled);
            if (result.Status == RemoteJsonStatus.Success)
            {
                if (result.Data is not { } root || root.ValueKind == JsonValueKind.Undefined)
                    result = new(RemoteJsonStatus.InvalidJson);
                else
                {
                    var json = root.GetRawText();
                    var bytes = Encoding.UTF8.GetByteCount(json);
                    if (bytes > DatasetValidator.MaxFixtureBytes || entries.Values.Sum(e => (long)e.Bytes) + bytes > DatasetValidator.MaxDocumentFixtureBytes)
                        result = new(RemoteJsonStatus.ResponseTooLarge);
                    else if (!DatasetValidator.IsValidFixture(json)) result = new(RemoteJsonStatus.InvalidJson);
                    else
                    {
                        var state = new PreviewDatasetState(datasetId, Status(root), PreviewDataSource.Remote);
                        entries[datasetId] = new(state, root.Clone(), bytes);
                        return new("OK", state);
                    }
                }
            }
            var error = new PreviewDatasetState(datasetId, PreviewDataStatus.Error, PreviewDataSource.Fixture, result.Status);
            entries[datasetId] = new(error);
            return new("REMOTE_DATA_ERROR", error);
        }
    }

    public async Task<PreviewBindingResult> EvaluateBindingAsync(Guid nodeId, string property, Guid datasetId,
        DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        ct.ThrowIfCancellationRequested();
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return new("NODE_NOT_FOUND");
        if (!node.DataBindings.TryGetValue(property, out var binding)) return new("DATA_BINDING_NOT_FOUND");
        // Selecting data changes the data axis only, while retaining the node's typed path contract.
        var evaluation = NodeDataBindingEvaluator.Evaluate(document, node, property, binding with { DatasetId = datasetId }, profile, Root(dataset));
        ct.ThrowIfCancellationRequested();
        return new("OK", evaluation);
    }

    public async Task<PreviewRepeaterResult> EvaluateRepeaterAsync(Guid nodeId, Guid datasetId, DocumentActor actor, CancellationToken ct = default)
    {
        if (!await Allowed(actor, ct)) return new("FORBIDDEN");
        ct.ThrowIfCancellationRequested();
        if (Dataset(datasetId) is not { } dataset) return new("DATASET_NOT_FOUND");
        var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return new("NODE_NOT_FOUND");
        if (node.Repeater is not { } repeater) return new("REPEATER_NOT_FOUND");
        var evaluation = NodeRepeaterEvaluator.Evaluate(document, node, repeater with { DatasetId = datasetId }, profile, Root(dataset));
        ct.ThrowIfCancellationRequested();
        return new("OK", evaluation);
    }

    private DocumentDataset? Dataset(Guid id) => document.Datasets.FirstOrDefault(d => d.Id == id);
    private Entry EntryFor(DocumentDataset dataset)
    {
        if (entries.TryGetValue(dataset.Id, out var entry)) return entry;
        using var json = JsonDocument.Parse(dataset.FixtureJson);
        return new(new(dataset.Id, Status(json.RootElement), PreviewDataSource.Fixture));
    }
    private JsonElement Root(DocumentDataset dataset)
    {
        lock (gate) if (EntryFor(dataset).Remote is { } remote) return remote;
        using var json = JsonDocument.Parse(dataset.FixtureJson);
        return json.RootElement.Clone();
    }
    private static PreviewDataStatus Status(JsonElement root)
        => root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 0 ? PreviewDataStatus.Empty : PreviewDataStatus.Ready;
}
