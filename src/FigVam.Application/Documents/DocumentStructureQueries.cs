using System.Text.Json.Serialization;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

public interface IDocumentStateReader
{
    Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken cancellationToken = default);
}

public sealed record DocumentStateReadResult(string Code, DocumentState? State = null);

public sealed record StructureQuery(string Resource, Guid? ObjectId = null, int Offset = 0, int Limit = 50,
    int Depth = 0, string? Fields = null, Guid? ScreenId = null, string? Kind = null, string? SemanticKey = null, string? NamePrefix = null, long? Revision = null, int? MaxDepth = null, bool IncludeResolvedProperties = false, TokenTheme Theme = TokenTheme.Light);
public sealed record StructureItem(Guid Id, string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, NodePropertyValue>? Properties = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<StructureItem>? Children = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ChildCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ChildrenTruncated = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SemanticKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, NodeDataBinding>? DataBindings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NodeRepeater? Repeater = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScreenDimensions? Dimensions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ParentId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? CanContainChildren = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, NodePropertyValue>? ResolvedProperties = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LayoutDiagnostic>? ResolutionDiagnostics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ScreenGuide>? Guides = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TabControlDefinition? TabControl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TabHeaderOccurrence? TabHeader = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? TemplateVisual = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? TabHeaderPanel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ControlTemplateConfiguration? ControlTemplate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NumericPartOccurrence? NumericPart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? NumericTemplateOwner = null);
public sealed record StructureResponse(Guid DocumentId, long Revision, IReadOnlyList<StructureItem> Items,
    int Offset, int Limit, int Total);
public sealed record StructureQueryResult(string Code, StructureResponse? Response = null);
public sealed record DocumentProfileResponse(Guid DocumentId, long Revision, PortableUiProfileReference Profile,
    IReadOnlyList<NodeKindDefinition> Kinds, IReadOnlyList<string> PreviewActions,
    IReadOnlyList<ControlTemplateContract>? ControlTemplates = null);
public sealed record DocumentProfileQueryResult(string Code, DocumentProfileResponse? Response = null);
public sealed record ScreenLayoutQuery(Guid ScreenId, long? Revision = null, int Offset = 0, int Limit = 100,
    ScreenDimensions? Viewport = null, Guid? VariantId = null, Guid? DatasetId = null, TokenTheme Theme = TokenTheme.Light)
{
    public IReadOnlyDictionary<Guid, double>? SplitRatios { get; init; }
    public IReadOnlyDictionary<Guid, Guid?>? TabSelections { get; init; }
    public IReadOnlyDictionary<Guid, ControlVisualState>? TabHeaderStates { get; init; }
    public IReadOnlyDictionary<Guid, double>? NumericValues { get; init; }
    public IReadOnlyDictionary<Guid, ControlVisualState>? ControlPartStates { get; init; }
    public IReadOnlyList<ControlPartStateOverride>? SemanticPartStates { get; init; }
}
public sealed record ScreenLayoutOverride(Guid NodeId, IReadOnlyDictionary<string, NodePropertyValue> Properties);
public sealed record ScreenLayoutResponse(Guid DocumentId, long Revision, Guid ScreenId,
    [property: System.ComponentModel.Description("Screen-local bounds and accumulated clipping rectangles in tree order, beginning with the screen itself.")]
    IReadOnlyList<LayoutBox> Boxes, IReadOnlyList<LayoutDiagnostic> Diagnostics, int Offset, int Limit, int Total,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ScreenLayoutOverride>? Overrides = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<StructureItem>? RenderNodes = null);
public sealed record ScreenLayoutQueryResult(string Code, ScreenLayoutResponse? Response = null);

public interface IDocumentStructureQueries
{
    Task<StructureQueryResult> QueryAsync(Guid documentId, StructureQuery query, DocumentActor actor, CancellationToken cancellationToken = default);
    Task<DocumentProfileQueryResult> ReadProfileAsync(Guid documentId, long? revision, DocumentActor actor, CancellationToken cancellationToken = default);
    Task<ScreenLayoutQueryResult> ReadScreenLayoutAsync(Guid documentId, ScreenLayoutQuery query, DocumentActor actor,
        CancellationToken cancellationToken = default);
}

public sealed class DocumentStructureQueries(IDocumentAuthorization authorization, IDocumentStateReader reader, INodeProfile profile) : IDocumentStructureQueries
{
    public async Task<ScreenLayoutQueryResult> ReadScreenLayoutAsync(Guid documentId, ScreenLayoutQuery query, DocumentActor actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken))
            return new("FORBIDDEN");
        if (documentId == Guid.Empty || query.ScreenId == Guid.Empty) return new("INVALID_ID");
        if (query.Revision < 0) return new("INVALID_REVISION");
        if (query.Offset < 0 || query.Limit is < 1 or > 100 || !Enum.IsDefined(query.Theme) ||
            (query.Viewport is null ? query.DatasetId is not null : !ScreenDimensions.IsValid(query.Viewport)))
            return new("INVALID_QUERY");
        if (query.SplitRatios is { } ratios && (ratios.Count > 64 || ratios.Any(pair => pair.Key == Guid.Empty || !double.IsFinite(pair.Value) || pair.Value is < 0 or > 1)))
            return new("INVALID_QUERY");
        if (query.TabSelections is { } tabs && (tabs.Count > 64 || tabs.Any(p => p.Key == Guid.Empty || p.Value == Guid.Empty)) ||
            query.TabHeaderStates is { } states && (states.Count > 128 || states.Any(p => p.Key == Guid.Empty || ((int)p.Value & ~7) != 0)))
            return new("INVALID_QUERY");
        if (query.NumericValues is { } numeric && (numeric.Count > 128 || numeric.Any(p => p.Key == Guid.Empty || !double.IsFinite(p.Value))) ||
            query.ControlPartStates is { } partStates && (partStates.Count > 128 || partStates.Any(p => p.Key == Guid.Empty || ((int)p.Value & ~39) != 0)))
            return new("INVALID_QUERY");
        if (!ControlPartStateOverride.ValidList(query.SemanticPartStates)) return new("INVALID_QUERY");
        var read = await reader.ReadAsync(documentId, query.Revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);

        var document = state.Document;
        var diagnostics = new List<LayoutDiagnostic>();
        var overrides = new Dictionary<Guid, Dictionary<string, NodePropertyValue>>();
        // Resolve styles for base and variants; do not mutate the persisted document.
        {
            if (document.Screens.FirstOrDefault(screen => screen.Id == query.ScreenId) is not { } screen)
                return new("SCREEN_NOT_FOUND");
            var variant = screen.Variants.FirstOrDefault(item => item.Id == query.VariantId);
            if (query.VariantId is not null && variant is null) return new("SCREEN_VARIANT_NOT_FOUND");
            if (query.DatasetId is { } dataset && !document.Datasets.Any(item => item.Id == dataset)) return new("DATASET_NOT_FOUND");
            if (PortableUiProfileResolver.Resolve(document.Profile, profile, out var selected) is { } invalid)
                return new(invalid.Code);
            document = ScreenLayoutPreview.Project(document, screen, variant, query.DatasetId, selected!, overrides, diagnostics, query.Theme);
        }
        IReadOnlyDictionary<Guid, NodeStructure>? renderNodes = null;
        Dictionary<Guid, Guid>? renderParents = null;
        if (query.Viewport is not null || document.Nodes.Any(n => n.TabControl is not null || n.Kind == "NumericInput"))
        {
            var projected = PreviewTreeProjection.Expand(document, query.ScreenId, profile, query.DatasetId, query.Theme, diagnostics,
                query.TabSelections, query.TabHeaderStates, expandComponents: query.Viewport is not null, numericValues: query.NumericValues, controlPartStates: query.ControlPartStates, semanticPartStates: query.SemanticPartStates);
            if (!ReferenceEquals(projected, document))
            {
                document = projected;
                renderNodes = document.Nodes.ToDictionary(n => n.Id);
                renderParents = document.Screens.SelectMany(s => s.ChildIds.Select(id => (Child: id, Parent: s.Id)))
                    .Concat(document.Nodes.SelectMany(n => n.ChildIds.Select(id => (Child: id, Parent: n.Id))))
                    .ToDictionary(pair => pair.Child, pair => pair.Parent);
                // Preserve the public override contract for surviving nodes, but use the
                // projected values rather than overwriting them with pre-projection values.
                foreach (var id in overrides.Keys.ToArray())
                {
                    if (!renderNodes.TryGetValue(id, out var node))
                    {
                        overrides.Remove(id);
                        continue;
                    }
                    var effective = overrides[id].Keys.Where(node.Properties.ContainsKey)
                        .ToDictionary(key => key, key => node.Properties[key], StringComparer.Ordinal);
                    if (effective.Count == 0) overrides.Remove(id);
                    else overrides[id] = effective;
                }
            }
        }
        // Apply occurrence-local, transient values after variant, data and component expansion.
        if (query.SplitRatios is { Count: > 0 } splitRatios)
        {
            var byId = document.Nodes.ToDictionary(n => n.Id);
            var pending = new Stack<Guid>(document.Screens.Single(s => s.Id == query.ScreenId).ChildIds);
            var reachable = new HashSet<Guid>();
            while (pending.TryPop(out var pendingId))
                if (reachable.Add(pendingId) && byId.TryGetValue(pendingId, out var pendingNode))
                    foreach (var child in pendingNode.ChildIds) pending.Push(child);
            foreach (var id in splitRatios.Keys)
                if (!reachable.Contains(id) && query.TabSelections is { Count: > 0 }) continue;
                else if (!reachable.Contains(id) || !byId.TryGetValue(id, out var node) ||
                    node.Kind != "Frame" || node.Properties.GetValueOrDefault("layout") is not NodeEnumValue { Value: "Split" })
                    return new("INVALID_QUERY");
            document = document with
            {
                Nodes = document.Nodes.Select(node => splitRatios.TryGetValue(node.Id, out var ratio)
                    ? node with { Properties = node.Properties.SetItem("splitRatio", new NodeNumberValue(ratio)) } : node).ToArray()
            };
            foreach (var (id, ratio) in splitRatios)
            {
                if (!reachable.Contains(id)) continue;
                if (!overrides.TryGetValue(id, out var values)) overrides[id] = values = new(StringComparer.Ordinal);
                values["splitRatio"] = new NodeNumberValue(ratio);
            }
            if (renderNodes is not null) renderNodes = document.Nodes.ToDictionary(n => n.Id);
        }
        var layout = DocumentScreenLayout.Calculate(document, query.ScreenId, profile, query.Viewport, query.Theme, projectControls: renderNodes is null);
        if (layout.Diagnostics is [{ Code: "SCREEN_NOT_FOUND" }]) return new("SCREEN_NOT_FOUND");
        var boxes = layout.Boxes.Skip(query.Offset).Take(query.Limit).ToArray();
        return new("OK", new(documentId, state.Revision, query.ScreenId, boxes,
            [.. layout.Diagnostics, .. diagnostics], query.Offset, query.Limit, layout.Boxes.Count,
            boxes.Where(box => overrides.ContainsKey(box.ObjectId))
                .Select(box => new ScreenLayoutOverride(box.ObjectId, overrides[box.ObjectId])).ToArray(),
            renderNodes is null ? null : boxes.Where(box => renderNodes.ContainsKey(box.ObjectId)).Select(box =>
            {
                var node = renderNodes[box.ObjectId];
                return new StructureItem(node.Id, "node", Kind: node.Kind, Properties: node.Properties,
                    ChildCount: node.ChildIds.Count, Name: node.Name, ParentId: renderParents![node.Id],
                    CanContainChildren: profile.CanContainChildren(node.Kind), TabControl: node.TabControl, TabHeader: node.TabHeader,
                    TemplateVisual: node.TemplateVisual ? true : null, TabHeaderPanel: node.TabHeaderPanel ? true : null, ControlTemplate: node.ControlTemplate,
                    NumericPart: node.NumericPart, NumericTemplateOwner: node.NumericTemplateOwner ? true : null);
            }).ToArray()));
    }

    public async Task<DocumentProfileQueryResult> ReadProfileAsync(Guid documentId, long? revision, DocumentActor actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken))
            return new("FORBIDDEN");
        if (documentId == Guid.Empty) return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        var read = await reader.ReadAsync(documentId, revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        if (PortableUiProfileResolver.Resolve(state.Document.Profile, profile, out var selected) is { } invalid)
            return new(invalid.Code);
        return new("OK", new(documentId, state.Revision, selected!.Identity, selected.Kinds, selected.PreviewActions,
            ControlTemplateContracts.All.Where(c => selected.IsKnownKind(c.ControlKind)).ToArray()));
    }

    public async Task<StructureQueryResult> QueryAsync(Guid documentId, StructureQuery query, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || query.ObjectId == Guid.Empty || query.ScreenId == Guid.Empty) return new("INVALID_ID");
        var fields = query.Fields is null ? new HashSet<string>(["kind", "properties", "childCount", "name", "semanticKey", "dataBindings", "repeater", "dimensions", "tabControl", "controlTemplate"], StringComparer.Ordinal) : query.Fields.Split(',').ToHashSet(StringComparer.Ordinal);
        if (!Enum.IsDefined(query.Theme) || query.Offset < 0 || query.Limit is < 1 or > 100 || query.Depth is < 0 or > 2 || query.MaxDepth is < 1 or > 100 || fields.Any(f => f is not ("kind" or "properties" or "childCount" or "name" or "semanticKey" or "dataBindings" or "repeater" or "dimensions" or "parentId" or "canContainChildren" or "guides" or "tabControl" or "controlTemplate")) || query.Kind?.Length > 256 || query.SemanticKey?.Length > 256 || query.NamePrefix?.Length > 256)
            return new("INVALID_QUERY");
        if (query.ScreenId is not null && query.Resource != "nodes" || (query.Kind is not null || query.SemanticKey is not null || query.NamePrefix is not null) && query.Resource is not ("nodes" or "children")) return new("INVALID_QUERY");
        if (query.Revision < 0) return new("INVALID_REVISION");
        var read = await reader.ReadAsync(documentId, query.Revision, cancellationToken);
        if (read.State is not { } state) return new(read.Code);
        var doc = state.Document;
        if (PortableUiProfileResolver.Resolve(doc.Profile, profile, out var selected) is { } invalid)
            return new(invalid.Code);
        var nodes = doc.Nodes.ToDictionary(n => n.Id);
        var screens = doc.Screens.ToDictionary(s => s.Id);
        IEnumerable<Guid> Descendants(Guid screenId)
        {
            var pending = new Stack<(Guid Id, int Depth)>(screens[screenId].ChildIds.Reverse().Select(id => (id, 1)));
            while (pending.TryPop(out var item))
            {
                yield return item.Id;
                if (query.MaxDepth is null || item.Depth < query.MaxDepth)
                    foreach (var child in nodes[item.Id].ChildIds.Reverse()) pending.Push((child, item.Depth + 1));
            }
        }
        if (query.ScreenId is { } screen && !screens.ContainsKey(screen)) return new("SCREEN_NOT_FOUND");
        bool Matches(NodeStructure n) => (query.Kind is null || n.Kind == query.Kind) &&
            (query.SemanticKey is null || n.SemanticKey == query.SemanticKey) &&
            (query.NamePrefix is null || n.Name.StartsWith(query.NamePrefix, StringComparison.Ordinal));
        IEnumerable<(Guid Id, string Type)> items;
        switch (query.Resource)
        {
            case "document": items = [(doc.Id, "document")]; break;
            case "pages": items = doc.Pages.Select(p => (p.Id, "page")); break;
            case "page": if (!doc.Pages.Any(p => p.Id == query.ObjectId)) return new("PAGE_NOT_FOUND"); items = [(query.ObjectId!.Value, "page")]; break;
            case "page-screens":
                var page = doc.Pages.FirstOrDefault(p => p.Id == query.ObjectId);
                if (page is null) return new("PAGE_NOT_FOUND");
                items = page.ScreenIds.Select(id => (id, "screen")); break;
            case "screens": items = doc.Screens.Select(s => (s.Id, "screen")); break;
            case "screen": if (!screens.ContainsKey(query.ObjectId!.Value)) return new("SCREEN_NOT_FOUND"); items = [(query.ObjectId.Value, "screen")]; break;
            case "nodes": items = (query.ScreenId is { } sid ? Descendants(sid).Select(id => nodes[id]) : doc.Nodes).Where(Matches).Select(n => (n.Id, "node")); break;
            case "node": if (!nodes.ContainsKey(query.ObjectId!.Value)) return new("NODE_NOT_FOUND"); items = [(query.ObjectId.Value, "node")]; break;
            case "children":
                if (screens.TryGetValue(query.ObjectId!.Value, out var s)) items = s.ChildIds.Select(id => (id, "node"));
                else if (nodes.TryGetValue(query.ObjectId.Value, out var n)) items = n.ChildIds.Select(id => (id, "node"));
                else return new("PARENT_NOT_FOUND");
                items = items.Where(x => Matches(nodes[x.Id])); break;
            default: return new("INVALID_QUERY");
        }
        var all = items.ToArray();
        var parents = fields.Contains("parentId")
            ? doc.Screens.SelectMany(s => s.ChildIds.Select(id => (Child: id, Parent: s.Id)))
                .Concat(doc.Nodes.SelectMany(n => n.ChildIds.Select(id => (Child: id, Parent: n.Id))))
                .ToDictionary(pair => pair.Child, pair => pair.Parent)
            : null;
        // Expansion is bounded independently of tree width; use children pagination for larger trees.
        var resultPage = all.Skip(query.Offset).Take(query.Limit).ToArray();
        var budget = 100 - resultPage.Length;
        var resolver = query.IncludeResolvedProperties ? new DesignStyleResolver(doc, selected!) : null;
        StructureItem Project((Guid Id, string Type) item, int depth)
        {

            var ids = item.Type switch { "document" => doc.Pages.Select(p => p.Id).ToArray(), "page" => doc.Pages.First(p => p.Id == item.Id).ScreenIds.ToArray(), "screen" => screens[item.Id].ChildIds.ToArray(), _ => nodes[item.Id].ChildIds.ToArray() };
            var childType = item.Type switch { "document" => "page", "page" => "screen", _ => "node" };
            IReadOnlyList<StructureItem>? children = null;
            if (depth > 0)
            {
                var expanded = new List<StructureItem>();
                foreach (var id in ids)
                {
                    if (budget == 0) break;
                    budget--;
                    expanded.Add(Project((id, childType), depth - 1));
                }
                children = expanded;
            }
            var node = item.Type == "node" ? nodes[item.Id] : null;
            Dictionary<string, NodePropertyValue>? resolved = null;
            IReadOnlyList<LayoutDiagnostic>? resolutionDiagnostics = null;
            if (node is not null && resolver is not null)
            {
                resolved = new(StringComparer.Ordinal);
                foreach (var (name, definition) in selected!.Kinds.Single(k => k.Kind == node.Kind).Properties)
                    if (definition.DefaultValue is { } value) resolved[name] = value;
                try
                {
                    foreach (var (name, value) in resolver.EffectiveNode(node, query.Theme))
                        resolved[name] = value;
                }
                catch (DesignStyleException error)
                {
                    resolved = null;
                    resolutionDiagnostics = [new(error.Code, node.Id, error.Field, error.Message)];
                }
                var bindingDiagnostics = new List<LayoutDiagnostic>();
                foreach (var (property, binding) in node.DataBindings)
                {
                    var evaluated = NodeDataBindingEvaluator.Evaluate(doc, node, property, binding, selected!);
                    if (evaluated.Value is { } value && resolved is not null) resolved[property] = value;
                    if (evaluated.Diagnostic is { } error) bindingDiagnostics.Add(new(error.Code, node.Id, property, error.Message));
                }
                if (bindingDiagnostics.Count != 0)
                    resolutionDiagnostics = [.. resolutionDiagnostics ?? [], .. bindingDiagnostics];
            }
            return new(item.Id, item.Type, fields.Contains("kind") ? node?.Kind : null, fields.Contains("properties") ? node?.Properties : null, children, fields.Contains("childCount") ? ids.Length : null, children is not null && children.Count < ids.Length ? true : null, fields.Contains("name") ? (item.Type == "document" ? doc.Name : item.Type == "page" ? doc.Pages.First(p => p.Id == item.Id).Name : item.Type == "screen" ? screens[item.Id].Name : node?.Name) : null, fields.Contains("semanticKey") ? node?.SemanticKey : null, fields.Contains("dataBindings") ? node?.DataBindings : null, fields.Contains("repeater") ? node?.Repeater : null, fields.Contains("dimensions") && item.Type == "screen" ? screens[item.Id].Dimensions : null,
                node is not null && parents?.TryGetValue(node.Id, out var parent) == true ? parent : null,
                node is not null && fields.Contains("canContainChildren") ? selected!.CanContainChildren(node.Kind) : null, resolved, resolutionDiagnostics,
                fields.Contains("guides") && item.Type == "screen" ? screens[item.Id].Guides : null,
                TabControl: fields.Contains("tabControl") ? node?.TabControl : null,
                ControlTemplate: fields.Contains("controlTemplate") ? node?.ControlTemplate : null);
        }
        return new("OK", new(documentId, state.Revision, resultPage.Select(x => Project(x, query.Depth)).ToArray(), query.Offset, query.Limit, all.Length));
    }
}


