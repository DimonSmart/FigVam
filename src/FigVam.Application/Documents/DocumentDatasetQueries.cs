using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record DatasetSummary(Guid Id, string Name, int FixtureBytes, string? ConnectorId = null, string? RootKind = null, int? ItemCount = null);
public sealed record DatasetListResponse(Guid DocumentId, long Revision, IReadOnlyList<DatasetSummary> Items, int Offset, int Limit, int Total);
public sealed record DatasetResponse(Guid DocumentId, long Revision, DatasetSummary Dataset);
public sealed record DatasetFixtureResponse(Guid DocumentId, long Revision, Guid DatasetId, string FixtureJson);
public sealed record DatasetUsage(string Kind, Guid NodeId, string NodeName, Guid? PageId, string? PageName,
    Guid? ScreenId, string? ScreenName, Guid? OwnerComponentId, string? OwnerComponentName,
    string? Property = null, Guid? ScenarioId = null, DataBinding? Binding = null, DataDiagnostic? Diagnostic = null, DataBinding? ItemSource = null);
public sealed record DatasetUsagesResponse(Guid DocumentId, long Revision, Guid DatasetId, IReadOnlyList<DatasetUsage> Items, int Offset, int Limit, int Total);
public sealed record DatasetQueryResult<T>(string Code, T? Response = default) where T : class;

public interface IDocumentDatasetQueries
{
    Task<DatasetQueryResult<DatasetListResponse>> ListAsync(Guid documentId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default);
    Task<DatasetQueryResult<DatasetResponse>> ReadAsync(Guid documentId, Guid datasetId, long? revision, DocumentActor actor, CancellationToken ct = default);
    Task<DatasetQueryResult<DatasetUsagesResponse>> UsagesAsync(Guid documentId, Guid datasetId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default);
    Task<DatasetQueryResult<DatasetFixtureResponse>> ReadFixtureAsync(Guid documentId, Guid datasetId, long? revision, DocumentActor actor, CancellationToken ct = default);
}

public sealed class DocumentDatasetQueries(IDocumentAuthorization authorization, IDocumentStateReader reader) : IDocumentDatasetQueries
{
    private async Task<DocumentStateReadResult> StateAsync(Guid documentId, Guid? datasetId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, ct)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || datasetId == Guid.Empty) return new("INVALID_ID");
        if (offset < 0 || limit is < 1 or > 100) return new("INVALID_QUERY");
        if (revision < 0) return new("INVALID_REVISION");
        return await reader.ReadAsync(documentId, revision, ct);
    }

    private static readonly ConditionalWeakTable<DocumentDataset, DatasetSummary> Summaries = new();
    private static DatasetSummary Summary(DocumentDataset dataset) => Summaries.GetValue(dataset, d =>
    {
        using var json = JsonDocument.Parse(d.FixtureJson);
        var root = json.RootElement;
        int? count = root.ValueKind switch
        {
            JsonValueKind.Array => root.GetArrayLength(),
            JsonValueKind.Object => root.EnumerateObject().Count(),
            _ => null
        };
        return new(d.Id, d.Name, Encoding.UTF8.GetByteCount(d.FixtureJson), d.ConnectorId, root.ValueKind.ToString(), count);
    });

    public async Task<DatasetQueryResult<DatasetListResponse>> ListAsync(Guid documentId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, null, revision, offset, limit, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        var datasets = state.Document.Datasets.OrderBy(d => d.Id).ToArray();
        return new("OK", new(documentId, state.Revision, datasets.Skip(offset).Take(limit).Select(Summary).ToArray(), offset, limit, datasets.Length));
    }

    public async Task<DatasetQueryResult<DatasetResponse>> ReadAsync(Guid documentId, Guid datasetId, long? revision, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, datasetId, revision, 0, 1, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        var dataset = state.Document.Datasets.FirstOrDefault(d => d.Id == datasetId);
        return dataset is null ? new("DATASET_NOT_FOUND") : new("OK", new(documentId, state.Revision, Summary(dataset)));
    }

    public async Task<DatasetQueryResult<DatasetUsagesResponse>> UsagesAsync(Guid documentId, Guid datasetId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, datasetId, revision, offset, limit, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        var document = state.Document;
        var dataset = document.Datasets.FirstOrDefault(d => d.Id == datasetId);
        if (dataset is null) return new("DATASET_NOT_FOUND");
        var references = DatasetDependencies.Find(document, datasetId).ToArray();
        var model = read.Model!;
        var owners = DocumentBehaviorValidator.OwningScreens(document);
        var components = document.ComponentDefinitions.ToDictionary(d => d.RootNodeId);
        var pages = document.Pages.SelectMany(p => p.ScreenIds.Select(id => (id, p))).ToDictionary(x => x.id, x => x.p);
        using var json = JsonDocument.Parse(dataset.FixtureJson);
        var usages = new List<DatasetUsage>();
        foreach (var reference in references.Skip(offset).Take(limit))
        {
            ct.ThrowIfCancellationRequested();
            var node = model.NodesById[reference.NodeId];
            var screen = owners.TryGetValue(node.Id, out var owner) ? model.ScreensById.GetValueOrDefault(owner) : null;
            var page = screen is not null ? pages.GetValueOrDefault(screen.Id) : null;
            var cursor = node.Id;
            FigVam.Domain.Components.ComponentDefinition? component = null;
            while (true)
            {
                if (components.TryGetValue(cursor, out component)) break;
                if (!model.ParentByNodeId.TryGetValue(cursor, out cursor)) break;
            }
            var diagnostic = Diagnose(json.RootElement, reference);
            
            usages.Add(new(reference.Kind, node.Id, string.IsNullOrEmpty(node.Name) ? node.Kind : node.Name,
                page?.Id, page?.Name, screen?.Id, screen?.Name, component?.Id, component?.Name,
                reference.Property, reference.ScenarioId, reference.Binding, diagnostic, reference.ItemSource));
        }
        return new("OK", new(documentId, state.Revision, datasetId, usages, offset, limit, references.Length));
    }

    private static DataDiagnostic? Diagnose(JsonElement root, DatasetReference reference)
    {
        if (reference.Binding is not { } binding) return null;
        if (reference.ItemSource is not { } source) return DataBindingEvaluator.Evaluate(root, binding).Diagnostic;
        var array = DataBindingEvaluator.Evaluate(root, source);
        if (array.Diagnostic is { } error) return error;
        var items = array.Value!.Value;
        if (items.GetArrayLength() > DataBindingEvaluator.MaxRepeaterItems)
            return new("repeater-limit", "Collection exceeds the record limit.");
        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            if (DataBindingEvaluator.Evaluate(item, binding).Diagnostic is { } itemError)
                return new(itemError.Code, $"Record {index + 1}: {itemError.Message}");
            index++;
        }
        return null;
    }

    public async Task<DatasetQueryResult<DatasetFixtureResponse>> ReadFixtureAsync(Guid documentId, Guid datasetId, long? revision, DocumentActor actor, CancellationToken ct = default)
    {
        var read = await StateAsync(documentId, datasetId, revision, 0, 1, actor, ct);
        if (read.State is not { } state) return new(read.Code);
        var dataset = state.Document.Datasets.FirstOrDefault(d => d.Id == datasetId);
        return dataset is null ? new("DATASET_NOT_FOUND") : new("OK", new(documentId, state.Revision, datasetId, dataset.FixtureJson));
    }
}
