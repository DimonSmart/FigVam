using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record UndoDocumentCommand(Guid DocumentId, Guid CommandId) : IDocumentCommand;
public sealed record RedoDocumentCommand(Guid DocumentId, Guid CommandId) : IDocumentCommand;
public sealed record EntityChange<T>(Guid Id, T? Before, T? After, int BeforeIndex, int AfterIndex, bool Reorder = false) where T : class;

// Only changed entities are carried; unrelated current entities are preserved.
public sealed record DocumentPatch(IReadOnlyList<EntityChange<PageStructure>> Pages,
    IReadOnlyList<EntityChange<ScreenStructure>> Screens, IReadOnlyList<EntityChange<NodeStructure>> Nodes)
{
    [System.Text.Json.Serialization.JsonRequired]
    public IReadOnlyList<EntityChange<DocumentDataset>> Datasets { get; init; } = [];
    [System.Text.Json.Serialization.JsonRequired]
    public IReadOnlyList<EntityChange<DesignToken>> Tokens { get; init; } = [];
    public IReadOnlyList<EntityChange<DesignStyle>> Styles { get; init; } = [];
    public IReadOnlyList<EntityChange<InstalledLibrary>> InstalledLibraries { get; init; } = [];

    [System.Text.Json.Serialization.JsonRequired]
    public IReadOnlyList<EntityChange<ComponentDefinition>> ComponentDefinitions { get; init; } = [];

    [System.Text.Json.Serialization.JsonRequired]
    public IReadOnlyList<EntityChange<ComponentInstance>> ComponentInstances { get; init; } = [];

    [System.Text.Json.Serialization.JsonRequired]
    public IReadOnlyList<EntityChange<FigVam.Domain.Preview.PreviewScenario>> Scenarios { get; init; } = [];

    [System.Text.Json.Serialization.JsonRequired]
    public IReadOnlyList<EntityChange<DocumentAsset>> Assets { get; init; } = [];
    public IReadOnlyList<EntityChange<DocumentGuide>> Guides { get; init; } = [];
    public IReadOnlyList<EntityChange<DocumentFontFamily>> Fonts { get; init; } = [];
    public IReadOnlyList<EntityChange<PrototypeVariable>> PrototypeVariables { get; init; } = [];

    public sealed record FolderChange(string Kind, IReadOnlyList<string> Before, IReadOnlyList<string> After);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FolderChange>? FolderChanges { get; init; }

    private static IReadOnlyList<FolderChange>? DiffFolders(DocumentStructure before, DocumentStructure after)
    {
        var changes = new[] { ResourceFolders.Tokens, ResourceFolders.Images }.Select(kind =>
            new FolderChange(kind, ResourceFolders.Explicit(before, kind), ResourceFolders.Explicit(after, kind)))
            .Where(change => !change.Before.SequenceEqual(change.After)).ToArray();
        return changes.Length == 0 ? null : changes;
    }

    public sealed record CoverChange(Guid? Before, Guid? After);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CoverChange? Cover { get; init; }

    public sealed record IntentChange(DesignIntent? Before, DesignIntent? After);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IntentChange? Intent { get; init; }

    public sealed record NameChange(string Before, string After);
    [System.Text.Json.Serialization.JsonRequired]
    public NameChange? Name { get; init; }

    public static DocumentPatch Between(DocumentStructure before, DocumentStructure after)
    {
        DocumentMutationMetrics.PatchCalculation();
        return new(
        Diff(before.Pages, after.Pages, p => p.Id), Diff(before.Screens, after.Screens, s => s.Id),
        Diff(before.Nodes, after.Nodes, n => n.Id))
    {
        FolderChanges = DiffFolders(before, after),
        Intent = before.Intent == after.Intent ? null : new(before.Intent, after.Intent),
        Name = before.Name == after.Name ? null : new(before.Name, after.Name),
        Cover = before.CoverAssetId == after.CoverAssetId ? null : new(before.CoverAssetId, after.CoverAssetId),
        Assets = Diff(before.Assets, after.Assets, a => a.Id),
        Fonts = Diff(before.Fonts, after.Fonts, f => f.Id),
        Guides = Diff(before.Guides, after.Guides, g => g.Id),
        Scenarios = Diff(before.Scenarios, after.Scenarios, s => s.Id),
        PrototypeVariables = Diff(before.PrototypeVariables, after.PrototypeVariables, v => v.Id),
        Datasets = Diff(before.Datasets, after.Datasets, d => d.Id),
        Tokens = Diff(before.Tokens, after.Tokens, t => t.Id),
        Styles = Diff(before.Styles, after.Styles, s => s.Id),
        InstalledLibraries = Diff(FigVam.Domain.Documents.InstalledLibraries.Of(before), FigVam.Domain.Documents.InstalledLibraries.Of(after), l => l.SourceDocumentId),
        ComponentInstances = Diff(before.ComponentInstances, after.ComponentInstances, i => i.NodeId),
        ComponentDefinitions = Diff(before.ComponentDefinitions, after.ComponentDefinitions, d => d.Id)
        };
    }

    // Node property events are independently replayed and checked at the journal
    // boundary, so they need not diff unrelated collections or search every node.
    public static DocumentPatch ForNodeEdit(DocumentStructure before, DocumentStructure after, Guid nodeId)
    {
        DocumentMutationMetrics.PatchCalculation();
        var beforeIndex = DocumentStructureEditor.FindNodeIndex(before, nodeId);
        var afterIndex = DocumentStructureEditor.FindNodeIndex(after, nodeId);
        if (beforeIndex < 0 || beforeIndex != afterIndex) throw new InvalidOperationException("Invalid local node edit.");
        var old = before.Nodes[beforeIndex];
        var next = after.Nodes[afterIndex];
        return new([], [], DocumentStructuralEquality.Equal(old, next) ? [] : [new(nodeId, old, next, beforeIndex, afterIndex)]);
    }

    private static EntityChange<T>[] Diff<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, Guid> id) where T : class
    {
        if (ReferenceEquals(before, after)) return [];
        var old = Index(before, id);
        var next = Index(after, id);
        var reordered = !before.Select(id).Where(next.ContainsKey)
            .SequenceEqual(after.Select(id).Where(old.ContainsKey));
        var changes = new List<EntityChange<T>>();
        foreach (var item in before)
        {
            var key = id(item);
            var prior = old[key];
            if (!next.TryGetValue(key, out var updated))
                changes.Add(new(key, item, null, prior.Index, -1));
            else if (reordered || !DocumentStructuralEquality.Equal(item, updated.Item))
                changes.Add(new(key, item, updated.Item, prior.Index, updated.Index, reordered));
        }
        foreach (var item in after)
        {
            var key = id(item);
            if (!old.ContainsKey(key))
                changes.Add(new(key, null, item, -1, next[key].Index));
        }
        return changes.ToArray();
    }

    private static Dictionary<Guid, (T Item, int Index)> Index<T>(IReadOnlyList<T> items, Func<T, Guid> id)
        => items.Select((item, index) => (Item: item, Index: index)).ToDictionary(x => id(x.Item));

    public DocumentPatch Reverse() => new(Reverse(Pages), Reverse(Screens), Reverse(Nodes))
    {
        FolderChanges = FolderChanges?.Select(change => new FolderChange(change.Kind, change.After, change.Before)).ToArray(),
        Intent = Intent is null ? null : new(Intent.After, Intent.Before),
        Name = Name is null ? null : new(Name.After, Name.Before),
        Cover = Cover is null ? null : new(Cover.After, Cover.Before),
        Assets = Reverse(Assets),
        Fonts = Reverse(Fonts),
        Guides = Reverse(Guides),
        Scenarios = Reverse(Scenarios),
        PrototypeVariables = Reverse(PrototypeVariables),
        Datasets = Reverse(Datasets),
        Tokens = Reverse(Tokens),
        Styles = Reverse(Styles),
        InstalledLibraries = Reverse(InstalledLibraries),
        ComponentInstances = Reverse(ComponentInstances),
        ComponentDefinitions = Reverse(ComponentDefinitions)
    };
    private static EntityChange<T>[] Reverse<T>(IReadOnlyList<EntityChange<T>> changes) where T : class
        => changes.Select(c => new EntityChange<T>(c.Id, c.After, c.Before, c.AfterIndex, c.BeforeIndex, c.Reorder)).ToArray();

    public DocumentStructure? Apply(DocumentStructure current)
    {
        if (Intent is not null && current.Intent != Intent.Before) return null;
        if (Name is not null && current.Name != Name.Before) return null;
        if (Cover is not null && current.CoverAssetId != Cover.Before) return null;
        foreach (var change in FolderChanges ?? [])
        {
            if (!ResourceFolders.IsKind(change.Kind)) return null;
            var paths = ResourceFolders.Explicit(current, change.Kind);
            if (paths.SequenceEqual(change.Before))
            {
                current = ResourceFolders.SetExplicit(current, change.Kind, change.After);
                continue;
            }
            // Compensation retains independent edits in the same namespace. Exact
            // preconditions on touched paths prevent overwriting a collaborator's work.
            var removed = change.Before.Except(change.After, StringComparer.Ordinal).ToArray();
            var added = change.After.Except(change.Before, StringComparer.Ordinal).ToArray();
            var existing = paths.ToHashSet(StringComparer.Ordinal);
            if (removed.Any(path => !existing.Contains(path))) return null;
            existing.ExceptWith(removed);
            var occupied = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (added.Any(path => !occupied.Add(path))) return null;
            existing.UnionWith(added);
            current = ResourceFolders.SetExplicit(current, change.Kind, existing.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray());
        }
        var assets = Apply(current.Assets, Assets, a => a.Id);
        var fonts = Apply(current.Fonts, Fonts, f => f.Id);
        var pages = Apply(current.Pages, Pages, p => p.Id);
        var screens = Apply(current.Screens, Screens, s => s.Id);
        var nodes = Apply(current.Nodes, Nodes, n => n.Id);
        var guides = Apply(current.Guides, Guides, g => g.Id);
        var scenarios = Apply(current.Scenarios, Scenarios, s => s.Id);
        var variables = Apply(current.PrototypeVariables, PrototypeVariables, v => v.Id);
        var datasets = Apply(current.Datasets, Datasets, d => d.Id);
        var tokens = Apply(current.Tokens, Tokens, t => t.Id);
        var styles = Apply(current.Styles, Styles, s => s.Id);
        var libraries = Apply(FigVam.Domain.Documents.InstalledLibraries.Of(current), InstalledLibraries, l => l.SourceDocumentId);
        var instances = Apply(current.ComponentInstances, ComponentInstances, i => i.NodeId);
        var components = Apply(current.ComponentDefinitions, ComponentDefinitions, d => d.Id);
        return libraries is null || guides is null || variables is null || fonts is null || assets is null || scenarios is null || datasets is null || instances is null || components is null || tokens is null || styles is null || pages is null || screens is null || nodes is null ? null : current with
        {
            Intent = Intent is null ? current.Intent : Intent.After,
            Name = Name?.After ?? current.Name,
            CoverAssetId = Cover is null ? current.CoverAssetId : Cover.After,
            Assets = assets,
            Fonts = fonts,
            Guides = guides,
            Scenarios = scenarios,
            PrototypeVariables = variables,
            Datasets = datasets,
            Pages = pages,
            Screens = screens,
            Nodes = nodes,
            Tokens = tokens,
            Styles = styles,
            InstalledLibraries = libraries.Count == 0 ? null : libraries,
            ComponentDefinitions = components,
            ComponentInstances = instances
        };
    }
    private static IReadOnlyList<T>? Apply<T>(IReadOnlyList<T> current, IReadOnlyList<EntityChange<T>> changes, Func<T, Guid> id) where T : class
    {
        if (changes.Count == 0) return current;
        var index = Index(current, id);
        var byId = new Dictionary<Guid, EntityChange<T>>(changes.Count);
        foreach (var change in changes)
        {
            if (!byId.TryAdd(change.Id, change)) return null;
            var found = index.TryGetValue(change.Id, out var prior);
            if (!DocumentStructuralEquality.Equal(found ? prior.Item : null, change.Before) ||
                (change.Reorder && (!found || prior.Index != change.BeforeIndex))) return null;
        }

        // Retain unrelated objects and their relative ordering. Merge insertions in
        // target-index order instead of repeatedly shifting and scanning the list.
        var retained = new List<T>(current.Count);
        foreach (var item in current)
        {
            if (!byId.TryGetValue(id(item), out var change)) retained.Add(item);
            else if (change.After is not null && !change.Reorder) retained.Add(change.After);
        }
        var result = new List<T>(retained.Count + changes.Count);
        var position = 0;
        var previousIndex = -1;
        foreach (var change in changes.Where(c => (c.Before is null || c.Reorder) && c.After is not null).OrderBy(c => c.AfterIndex))
        {
            // Generated patches have unique nonnegative target indices.
            if (change.AfterIndex < 0 || change.AfterIndex == previousIndex) return null;
            previousIndex = change.AfterIndex;
            while (position < retained.Count && result.Count < change.AfterIndex)
                result.Add(retained[position++]);
            result.Add(change.After!);
        }
        while (position < retained.Count) result.Add(retained[position++]);
        return result.ToArray();
    }
}

public sealed record HistoryCompensated(Guid TargetCommandId, bool IsRedo, DocumentPatch Patch) : DocumentEvent;
public sealed record DocumentCommandHistoryEntry(CommandResult Result, string Type, DocumentPatch? Patch,
    string Status, long HistoryOrder);
public sealed record DocumentCommandHistoryResult(string Code, IReadOnlyList<DocumentCommandHistoryEntry>? Entries = null);
public interface IDocumentCommandHistoryStore
{
    Task<DocumentCommandHistoryResult> ReadHistoryAsync(Guid documentId, string actorId, CancellationToken cancellationToken = default);
}
public sealed class DocumentCommandHistoryReader(IDocumentAuthorization authorization, IDocumentCommandHistoryStore store)
{
    public async Task<DocumentCommandHistoryResult> ReadAsync(Guid documentId, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, cancellationToken)) return new("FORBIDDEN");
        if (documentId == Guid.Empty) return new("INVALID_ID");
        return await store.ReadHistoryAsync(documentId, actor.Id, cancellationToken);
    }
}
