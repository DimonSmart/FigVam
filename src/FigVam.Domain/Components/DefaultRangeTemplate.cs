using System.Collections.Immutable;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public static class DefaultRangeTemplate
{
    public sealed record Result(ComponentDefinition Definition, IReadOnlyList<NodeStructure> Nodes,
        ControlTemplateConfiguration Configuration);

    public static Result Create(Guid componentId, NodeStructure owner, INodeProfile profile)
    {
        Guid Id(string name) => DefaultNumericTemplate.StableId(componentId, "range:" + name);
        var root = Id("root");
        var context = RangePartOccurrence.Create(owner, profile, null).Context();
        var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == owner.Kind);
        var values = context.Where(p => p.Key is not ("NormalizedValue" or "Orientation")).ToArray();
        var parameters = values.Select(p => new ComponentParameter(Id(p.Key), p.Key, contract.Context[p.Key], p.Value)).ToList();
        var state = Id("state");
        var states = owner.Kind == "Slider"
            ? new[] { ControlVisualState.Default, ControlVisualState.Hover, ControlVisualState.Pressed, ControlVisualState.Focused, ControlVisualState.Disabled, ControlVisualState.Invalid }
            : new[] { ControlVisualState.Default, ControlVisualState.Invalid };
        parameters.Add(new(state, "Visual state", ComponentParameterType.Enum, new ComponentEnum("Default"),
            EnumValues: states.Select(s => s.ToString()).ToArray()));
        var variants = states.Select(s => new ComponentVariant(Id("variant:" + s), s.ToString(),
            s switch { ControlVisualState.Default => ComponentVariantKind.Default, ControlVisualState.Hover => ComponentVariantKind.Hover,
                ControlVisualState.Disabled => ComponentVariantKind.Disabled, _ => ComponentVariantKind.Custom }, null,
            new Dictionary<Guid, ComponentValue> { [state] = new ComponentEnum(s.ToString()) })).ToArray();
        var role = owner.Kind == "Slider" ? "SliderSurface" : "Indicator";
        var definition = new ComponentDefinition(componentId, owner.Kind + " template", "Editable standard range control", root, parameters, [], variants)
        {
            Bindings = [.. values.Select(p => new ComponentParameterBinding(Id(p.Key), root, char.ToLowerInvariant(p.Key[0]) + p.Key[1..])),
                new(state, root, "designState")],
            ControlTemplate = new(owner.Kind, new Dictionary<Guid, string> { [root] = role })
        };
        var properties = owner.Properties.Where(p => profile.GetProperty(owner.Kind, p.Key) is not null)
            .ToImmutableSortedDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return new(definition, [new NodeStructure(root, owner.Kind, []) { Name = role, Properties = properties }],
            new(new(new(componentId, values.ToDictionary(p => Id(p.Key), p => p.Key),
                states.Select(s => new ControlTemplateVariant(s, Id("variant:" + s))).ToArray()),
                new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>()));
    }

    public static DocumentStructure CreateEditableCopy(DocumentStructure document, Guid nodeId, Guid componentId, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == nodeId && ControlTemplateContracts.IsRange(n.Kind));
        var copy = Create(componentId, owner, profile);
        var page = DefaultNumericTemplate.StableId(componentId, "range:page");
        var screen = DefaultNumericTemplate.StableId(componentId, "range:screen");
        return document with
        {
            Pages = [.. document.Pages, new PageStructure(page, [screen]) { Name = "Control Templates" }],
            Screens = [.. document.Screens, new ScreenStructure(screen, [copy.Definition.RootNodeId], new(400, 200)) { Name = owner.Kind + " template" }],
            Nodes = [.. document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = copy.Configuration } : n), .. copy.Nodes],
            ComponentDefinitions = [.. document.ComponentDefinitions, copy.Definition]
        };
    }
}
