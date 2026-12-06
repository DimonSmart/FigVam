using System.Collections.Immutable;
using System.Collections.ObjectModel;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed class DocumentReadModel
{
    public readonly record struct ScreenNode(NodeStructure Node, int Depth);

    public IReadOnlyDictionary<Guid, NodeStructure> NodesById { get; }
    public IReadOnlyDictionary<Guid, ScreenStructure> ScreensById { get; }
    public IReadOnlyDictionary<Guid, PageStructure> PagesById { get; }
    public IReadOnlyList<Guid> PageIds { get; }
    public IReadOnlyDictionary<Guid, Guid> ParentByNodeId { get; }
    public IReadOnlyDictionary<Guid, ImmutableArray<ScreenNode>> NodesByScreenId { get; }
    public IReadOnlyDictionary<Guid, ComponentDefinition> ComponentsById { get; }
    public IReadOnlyDictionary<Guid, DocumentAsset> AssetsById { get; }
    public long EstimatedIndexBytes { get; }

    internal DocumentReadModel(DocumentStructure document)
    {
        NodesById = IndexById(document.Nodes, node => node.Id);
        ScreensById = IndexById(document.Screens, screen => screen.Id);
        PagesById = IndexById(document.Pages, page => page.Id);
        PageIds = document.Pages.Select(page => page.Id).ToImmutableArray();
        ComponentsById = IndexById(document.ComponentDefinitions, component => component.Id);
        AssetsById = IndexById(document.Assets, asset => asset.Id);

        var parents = new Dictionary<Guid, Guid>();
        foreach (var screen in document.Screens)
            foreach (var child in screen.ChildIds)
                parents.Add(child, screen.Id);
        foreach (var node in document.Nodes)
            foreach (var child in node.ChildIds)
                parents.Add(child, node.Id);
        ParentByNodeId = new ReadOnlyDictionary<Guid, Guid>(parents);

        var screens = new Dictionary<Guid, ImmutableArray<ScreenNode>>(document.Screens.Count);
        var pending = new Stack<(Guid Id, int Depth)>();
        var descendants = ImmutableArray.CreateBuilder<ScreenNode>();
        foreach (var screen in document.Screens)
        {
            PushChildren(screen.ChildIds, 1);
            while (pending.TryPop(out var item))
            {
                var node = NodesById[item.Id];
                descendants.Add(new(node, item.Depth));
                PushChildren(node.ChildIds, item.Depth + 1);
            }
            screens.Add(screen.Id, descendants.ToImmutable());
            descendants.Clear();
        }
        NodesByScreenId = new ReadOnlyDictionary<Guid, ImmutableArray<ScreenNode>>(screens);

        // Account for dictionary capacity and ordered arrays. Indexed objects are shared with the state.
        EstimatedIndexBytes = 512L + 96L * (NodesById.Count + ScreensById.Count + PagesById.Count
            + ParentByNodeId.Count + NodesByScreenId.Count + ComponentsById.Count + AssetsById.Count)
            + 16L * PageIds.Count + 16L * screens.Values.Sum(nodes => nodes.Length);

        void PushChildren(IReadOnlyList<Guid> children, int depth)
        {
            for (var index = children.Count - 1; index >= 0; index--)
                pending.Push((children[index], depth));
        }
    }

    // The full index is lazy. Reserve its upper-bound size without building it for write-only revisions.
    public static long EstimateIndexBytes(DocumentStructure document) =>
        512L + 96L * (2L * document.Nodes.Count + 2L * document.Screens.Count + document.Pages.Count
            + document.ComponentDefinitions.Count + document.Assets.Count)
        + 16L * (document.Pages.Count + document.Nodes.Count)
        + 64L * document.Nodes.Count; // Immutable node-position lookup.

    private static IReadOnlyDictionary<Guid, T> IndexById<T>(IReadOnlyList<T> items, Func<T, Guid> id)
        => new ReadOnlyDictionary<Guid, T>(items.ToDictionary(id));
}
