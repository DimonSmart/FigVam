using System.Runtime.CompilerServices;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record StructureDiagnostic(
    [property: System.ComponentModel.Description("Structure validator code: empty-id, duplicate-id, missing-reference, wrong-reference-type, INVALID_NODE_METADATA, unknown-node-kind, children-not-allowed, invalid-properties, UNSUPPORTED_PROPERTY, INVALID_PROPERTY_TYPE, INVALID_PROPERTY_VALUE, node-ownership, or cycle.")] string Code,
    [property: System.ComponentModel.Description("ID-based document element path; property names use JSON Pointer escaping.")] string Path,
    string Message, Guid? ReferenceId, string? Property)
{
    public Guid? NodeId { get; init; }
    public string? NodeName { get; init; }
    public Guid? DatasetId { get; init; }
    public string? DatasetName { get; init; }
    public string? DataPath { get; init; }
    public string? ItemKey { get; init; }
    public string? BindingProperty { get; init; }
}
public sealed record StructureDiagnosticsResponse(Guid DocumentId, long Revision, Guid? ScreenId,
    IReadOnlyList<StructureDiagnostic> Items, int Offset, int Limit, int Total);
public sealed record StructureDiagnosticsResult(string Code, StructureDiagnosticsResponse? Response = null);

public interface IDocumentDiagnostics
{
    Task<StructureDiagnosticsResult> ReadAsync(Guid documentId, Guid? screenId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken cancellationToken = default);
}

public sealed class DocumentDiagnostics(IDocumentAuthorization authorization, IDocumentStateReader reader, INodeProfile profile) : IDocumentDiagnostics
{
    private sealed record DiagnosticEntry(StructureError Error, Guid? DatasetId = null,
        DataBinding? Binding = null, string? ItemKey = null, string? BindingProperty = null);

    private sealed class RevisionDiagnostics
    {
        private const long MaxEstimatedBytes = 512 * 1024;
        private readonly object gate = new();
        private Task<DiagnosticEntry[]>? calculation;

        public Task<DiagnosticEntry[]> GetOrCalculate(Func<DiagnosticEntry[]> calculate)
        {
            lock (gate) return calculation ??= Task.Run(() => Calculate(calculate));
        }

        private DiagnosticEntry[] Calculate(Func<DiagnosticEntry[]> calculate)
        {
            try
            {
                var result = calculate();
                var size = result.Sum(entry => 192L + sizeof(char) *
                    ((long)entry.Error.Code.Length + entry.Error.Message.Length + (entry.Error.Property?.Length ?? 0)
                    + (entry.ItemKey?.Length ?? 0) + (entry.BindingProperty?.Length ?? 0)));
                if (size > MaxEstimatedBytes) Clear();
                return result;
            }
            catch
            {
                Clear();
                throw;
            }
        }

        private void Clear()
        {
            lock (gate) calculation = null;
        }
    }

    // Both the installed profile and its cache belong to this service instance.
    // Weak keys tie retention to the journal's bounded immutable read cache.
    private readonly ConditionalWeakTable<DocumentStateReadResult, RevisionDiagnostics> revisions = new();

    public async Task<StructureDiagnosticsResult> ReadAsync(Guid documentId, Guid? screenId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || screenId == Guid.Empty) return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        if (offset < 0 || limit is < 1 or > 100) return new("INVALID_QUERY");
        var read = await reader.ReadAsync(documentId, revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        var result = await ReadSnapshotAsync(read, screenId, cancellationToken, offset, limit);
        if (result.Items is null) return new(result.Code);
        return new("OK", new(documentId, state.Revision, screenId, result.Items,
            offset, limit, result.Total));
    }

    // Shared with Design Inspector after authorization and pinning the same snapshot.
    internal async Task<(string Code, IReadOnlyList<StructureDiagnostic>? Items, int Total)> ReadSnapshotAsync(
        DocumentStateReadResult read, Guid? screenId, CancellationToken cancellationToken, int offset = 0, int limit = int.MaxValue)
    {
        if (read.State is not { } state) return (read.Code, null, 0);
        var model = read.IsValidatedImmutableRevision ? read.Model : null;
        ScreenStructure? screen = null;
        if (screenId is { } id)
        {
            screen = model is null
                ? state.Document.Screens.FirstOrDefault(s => s.Id == id)
                : model.ScreensById.GetValueOrDefault(id);
            if (screen is null) return ("SCREEN_NOT_FOUND", null, 0);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = read.IsValidatedImmutableRevision
            ? await revisions.GetValue(read, static _ => new RevisionDiagnostics())
                .GetOrCalculate(() => CalculateDiagnostics(state.Document)).WaitAsync(cancellationToken)
            : CalculateDiagnostics(state.Document);
        if (screen is not null && diagnostics.Length != 0)
        {
            var scope = ScreenScope(state.Document, screen, model);
            diagnostics = diagnostics.Where(error => scope.Contains(error.Error.ObjectId)).ToArray();
        }
        return ("OK", diagnostics.Skip(offset).Take(limit).Select(entry => Describe(state.Document, model, entry)).ToArray(), diagnostics.Length);
    }

    private static HashSet<Guid> ScreenScope(DocumentStructure document, ScreenStructure screen, DocumentReadModel? model)
    {
        HashSet<Guid> scope = [screen.Id, .. screen.Variants.Select(v => v.Id),
            .. document.Scenarios.Where(s => s.ScreenId == screen.Id).Select(s => s.Id)];
        if (model is not null)
        {
            scope.UnionWith(model.NodesByScreenId[screen.Id].Select(item => item.Node.Id));
            return scope;
        }

        var nodes = document.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.ToArray());
        var pending = new Stack<Guid>(screen.ChildIds);
        while (pending.TryPop(out var child))
            if (scope.Add(child) && nodes.TryGetValue(child, out var matches))
                foreach (var node in matches)
                    foreach (var next in node.ChildIds)
                        pending.Push(next);
        return scope;
    }

    private static string Path(DocumentStructure document, StructureError error)
    {
        var variantScreen = document.Screens.FirstOrDefault(s => s.Variants.Any(v => v.Id == error.ObjectId));
        var category = document.Scenarios.Any(s => s.Id == error.ObjectId) ? "/scenarios/" + error.ObjectId : variantScreen is not null ? "/screens/" + variantScreen.Id + "/variants/" + error.ObjectId : error.ObjectId == document.Id ? "" : document.Pages.Any(p => p.Id == error.ObjectId) ? "/pages/" + error.ObjectId :
            document.Screens.Any(s => s.Id == error.ObjectId) ? "/screens/" + error.ObjectId :
            document.ComponentDefinitions.Any(d => d.Id == error.ObjectId) ? "/components/" + error.ObjectId : "/nodes/" + error.ObjectId;
        var property = error.Property is null ? "" : "/properties/" + error.Property.Replace("~", "~0").Replace("/", "~1");
        return "/documents/" + document.Id + category + property;
    }

    private static StructureDiagnostic Describe(DocumentStructure document, DocumentReadModel? model, DiagnosticEntry entry)
    {
        var error = entry.Error;
        var node = model is null ? document.Nodes.FirstOrDefault(n => n.Id == error.ObjectId)
            : model.NodesById.GetValueOrDefault(error.ObjectId);
        // Structural validation may report an identical error before the evaluator.
        // Recover its binding context without re-evaluating the fixture.
        var sourceId = entry.DatasetId;
        var binding = entry.Binding;
        if (sourceId is null && node is not null && error.ReferenceId is Guid reference)
        {
            if (error.Property == "repeater" && node.Repeater is { } repeater && repeater.DatasetId == reference)
                (sourceId, binding) = (reference, repeater.Items);
            else if (error.Property is { } property && node.DataBindings is { } bindings &&
                     bindings.TryGetValue(property, out var direct) && direct is not null && direct.DatasetId == reference)
                (sourceId, binding) = (reference, direct.Binding);
        }
        var dataset = sourceId is Guid datasetId ? document.Datasets.FirstOrDefault(d => d.Id == datasetId) : null;
        return new(error.Code, Path(document, error), error.Message, error.ReferenceId, error.Property)
        {
            NodeId = node?.Id,
            NodeName = node is null ? null : string.IsNullOrWhiteSpace(node.Name) ? node.Kind : node.Name,
            DatasetId = dataset?.Id,
            DatasetName = dataset?.Name,
            DataPath = binding?.Path is { } path ? FormatDataPath(path) : null,
            ItemKey = entry.ItemKey,
            BindingProperty = entry.BindingProperty
        };
    }

    private static string FormatDataPath(IReadOnlyList<DataPathSegment> path) => "$" + string.Concat(path.Select(segment => segment switch
    {
        DataProperty p when !string.IsNullOrEmpty(p.Name) && (char.IsLetter(p.Name[0]) || p.Name[0] == '_')
            && p.Name.All(c => char.IsLetterOrDigit(c) || c == '_') => "." + p.Name,
        DataProperty p => "[" + System.Text.Json.JsonSerializer.Serialize(p.Name) + "]",
        DataIndex i => "[" + i.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]",
        _ => "[?]"
    }));

    private DiagnosticEntry[] CalculateDiagnostics(DocumentStructure document)
    {
        PortableUiProfileResolver.Resolve(document.Profile, profile, out var selected);
        return DocumentStructureValidator.Validate(document, profile)
            .Concat(document.Nodes.Where(n => selected is VisualNodeProfile visual &&
                visual.IsUnknownIcon(n.Kind, "iconName", n.Properties.GetValueOrDefault("iconName")))
                .Select(n => new StructureError("UNKNOWN_ICON_NAME", n.Id, null, "Icon is not in the installed Lucide catalog.", "iconName")))
            .Concat(document.Screens.SelectMany(s => s.Variants).SelectMany(v => v.Overrides
                .Where(o => selected is VisualNodeProfile visual &&
                    visual.IsUnknownIcon(document.Nodes.FirstOrDefault(n => n.Id == o.NodeId)?.Kind ?? "", o.Property, o.Value))
                .Select(o => new StructureError("UNKNOWN_ICON_NAME", v.Id, o.NodeId, "Variant icon is not in the installed Lucide catalog.", "iconName"))))
            .Select(error => new DiagnosticEntry(error))
            .Concat(document.Nodes.Where(n => selected is not null && n.DataBindings is not null).SelectMany(node => node.DataBindings.Select(pair =>
                (pair.Key, Binding: pair.Value, Result: NodeDataBindingEvaluator.Evaluate(document, node, pair.Key, pair.Value, selected!)))
                .Where(item => item.Result.Diagnostic is not null)
                .Select(item => new DiagnosticEntry(new StructureError(item.Result.Diagnostic!.Code, node.Id, item.Binding.DatasetId,
                    item.Result.Diagnostic.Message, item.Key), item.Binding.DatasetId, item.Binding.Binding))))
            .Concat(document.Nodes.Where(n => selected is not null && n.Repeater is { UseParentItem: false }).Select(node =>
                (Node: node, Config: node.Repeater!, Result: NodeRepeaterEvaluator.Evaluate(document, node, node.Repeater!, selected!)))
                .SelectMany(item => item.Result.Diagnostic is { } error
                    ? new[] { new DiagnosticEntry(error.ToStructureError(item.Node.Id, item.Config.DatasetId, "repeater"),
                        item.Config.DatasetId, item.Config.Items) }
                    : item.Result.ItemDiagnostics.Select(d => new DiagnosticEntry(new StructureError(d.Code, item.Node.Id,
                        item.Config.DatasetId, $"Record {d.ItemKey}, node {d.NodeId}, property {d.Property}: {d.Message}", "repeater"),
                        item.Config.DatasetId,
                        item.Config.Bindings.FirstOrDefault(b => b.NodeId == d.NodeId && b.Property == d.Property)?.Binding,
                        d.ItemKey, d.Property))))
            .DistinctBy(entry => entry.Error)
            .ToArray();
    }
}

