using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

internal static class ComponentPlaygroundSizing
{
    internal sealed record Result(DocumentStructure? Document, IReadOnlyList<PlaygroundContextField>? Fields = null);
    private static readonly string[] Names = ["widthMode", "width", "heightMode", "height", "minWidth", "maxWidth", "minHeight", "maxHeight"];

    internal static Result Apply(DocumentStructure document, ComponentDefinition definition, NodeStructure root, Guid anchorId,
        IReadOnlyDictionary<string, NodePropertyValue>? requested, bool specialized, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == anchorId);
        bool Bound(string name) => owner.DataBindings.ContainsKey(name) || owner.PrototypeBindings.ContainsKey(name) ||
            !specialized && (definition.Bindings.Any(b => b.NodeId == root.Id && b.Property == name) ||
                root.DataBindings.ContainsKey(name) || root.PrototypeBindings.ContainsKey(name));
        var properties = owner.Properties;
        foreach (var (name, value) in requested ?? new Dictionary<string, NodePropertyValue>())
        {
            if (!Names.Contains(name, StringComparer.Ordinal) || Bound(name) ||
                value is not (NodeEnumValue or NodeNumberValue) ||
                value is NodeNumberValue n && (!double.IsFinite(n.Value) || n.Value < 0 || n.Value > 10000) ||
                NodePropertyValidator.Validate(profile, owner.Kind, name, value) is not null)
                return new(null);
            properties = properties.SetItem(name, value);
        }
        var fields = new List<PlaygroundContextField>();
        foreach (var name in Names)
        {
            var field = profile.GetProperty(owner.Kind, name);
            if (field is null || field.Type is not (NodePropertyType.Number or NodePropertyType.Enum)) continue;
            var bound = Bound(name);
            var value = bound ? null : properties.GetValueOrDefault(name) ??
                (!specialized ? root.Properties.GetValueOrDefault(name) : null) ?? field.DefaultValue;
            fields.Add(new(name, value, field, bound));
        }
        return new(document with { Nodes = document.Nodes.Select(n => n.Id == anchorId ? owner with { Properties = properties } : n).ToArray() }, fields);
    }
}
