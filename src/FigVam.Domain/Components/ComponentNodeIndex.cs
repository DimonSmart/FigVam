using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

internal sealed class ComponentNodeIndex(IReadOnlyList<NodeStructure> nodes)
{
    public IReadOnlyDictionary<Guid, NodeStructure> ById { get; } = nodes.ToDictionary(node => node.Id);

    private readonly Dictionary<Guid, int> positions = nodes.Select((node, position) => (node.Id, position))
        .ToDictionary(item => item.Id, item => item.position);

    public IEnumerable<NodeStructure> InSourceOrder(Guid rootId) =>
        ComponentValidator.Descendants(ById, rootId).Where(ById.ContainsKey)
            .OrderBy(id => positions[id]).Select(id => ById[id]);
}
