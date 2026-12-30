using FigVam.Domain.Components;

namespace FigVam.Domain.Documents;

// One document-wide identity space for independently addressable objects.
// Instance node IDs are references; layer IDs and other nested keys are local to
// their owning value and are validated by that value's own contract.
public static class DocumentIds
{
    public static bool Contains(DocumentStructure document, Guid id) =>
        StructureIds(document).Any(item => item.Id == id) ||
        ComponentIds(document.ComponentDefinitions).Any(item => item.Id == id);

    internal static void RegisterStructure(Dictionary<Guid, string> kinds, DocumentStructure document,
        Action<StructureError> report, IEnumerable<Guid>? tokenIds = null, IEnumerable<Guid>? assetIds = null)
        => Register(kinds, StructureIds(document, tokenIds, assetIds), report);

    internal static void RegisterComponents(Dictionary<Guid, string> kinds, IReadOnlyList<ComponentDefinition> definitions,
        Action<StructureError> report) => Register(kinds, ComponentIds(definitions), report);

    private static void Register(Dictionary<Guid, string> kinds, IEnumerable<(Guid Id, string Kind)> entries,
        Action<StructureError> report)
    {
        foreach (var (id, kind) in entries)
        {
            if (id == Guid.Empty) report(new("empty-id", id, null, $"{kind} must have a nonempty ID."));
            if (!kinds.TryAdd(id, kind)) report(new("duplicate-id", id, null, $"ID is used by more than one object, including {kind}."));
        }
    }

    private static IEnumerable<(Guid Id, string Kind)> StructureIds(DocumentStructure document,
        IEnumerable<Guid>? tokenIds = null, IEnumerable<Guid>? assetIds = null)
    {
        foreach (var id in assetIds ?? (document.Assets ?? []).Where(a => a is not null).Select(a => a.Id)) yield return (id, "asset");
        foreach (var family in document.Fonts ?? [])
        {
            if (family is null) continue;
            yield return (family.Id, "font family");
            foreach (var face in family.Faces ?? [])
                if (face is not null) yield return (face.Id, "font face");
        }
        foreach (var variable in document.PrototypeVariables ?? [])
            if (variable is not null) yield return (variable.Id, "prototype variable");
        foreach (var scenario in document.Scenarios ?? [])
            if (scenario is not null) yield return (scenario.Id, "scenario");
        foreach (var guide in document.Guides ?? [])
            if (guide is not null) yield return (guide.Id, "guided scenario");
        foreach (var dataset in document.Datasets ?? [])
            if (dataset is not null) yield return (dataset.Id, "dataset");
        foreach (var id in tokenIds ?? (document.Tokens ?? []).Where(t => t is not null).Select(t => t.Id)) yield return (id, "token");
        foreach (var style in document.Styles ?? [])
            if (style is not null) yield return (style.Id, "design style");
        yield return (document.Id, "document");
        foreach (var page in document.Pages) yield return (page.Id, "page");
        foreach (var screen in document.Screens) yield return (screen.Id, "screen");
        foreach (var node in document.Nodes) yield return (node.Id, "node");
        foreach (var screen in document.Screens)
        {
            foreach (var guide in screen.Guides ?? [])
                if (guide is not null) yield return (guide.Id, "screen guide");
            foreach (var variant in screen.Variants ?? [])
                if (variant is not null) yield return (variant.Id, "screen variant");
        }
    }

    private static IEnumerable<(Guid Id, string Kind)> ComponentIds(IReadOnlyList<ComponentDefinition> definitions)
    {
        foreach (var definition in definitions ?? [])
        {
            if (definition is null) continue;
            yield return (definition.Id, "component");
            foreach (var parameter in definition.Parameters) yield return (parameter.Id, "parameter");
            foreach (var slot in definition.Slots) yield return (slot.Id, "slot");
            foreach (var variant in definition.Variants) yield return (variant.Id, "variant");
            foreach (var point in definition.InteractionPoints ?? []) yield return (point.Id, "interaction point");
        }
    }
}
