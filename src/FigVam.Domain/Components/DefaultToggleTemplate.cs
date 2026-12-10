using System.Collections.Immutable;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public static class DefaultToggleTemplate
{
    public sealed record Result(ComponentDefinition Definition, IReadOnlyList<NodeStructure> Nodes,
        ControlTemplateConfiguration Configuration);

    public static Result Create(Guid componentId, NodeStructure owner, INodeProfile profile)
    {
        Guid Id(string name) => DefaultNumericTemplate.StableId(componentId, "toggle:" + name);
        var root = Id("root");
        var values = TogglePartOccurrence.Create(owner, profile, null).Context();
        var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == owner.Kind);
        var parameters = values.Select(p => new ComponentParameter(Id(p.Key), p.Key, contract.Context[p.Key], p.Value)).ToList();
        var stateParam = Id("state");
        var nativeStates = new[] { ControlVisualState.Default, ControlVisualState.Hover, ControlVisualState.Pressed,
            ControlVisualState.Focused, ControlVisualState.Disabled, ControlVisualState.Invalid };
        parameters.Add(new(stateParam, "Visual state", ComponentParameterType.Enum, new ComponentEnum("Default"),
            EnumValues: nativeStates.Select(s => s.ToString()).ToArray()));
        var variants = nativeStates.Select(s => new ComponentVariant(Id("variant:" + s), s.ToString(),
            s switch { ControlVisualState.Default => ComponentVariantKind.Default, ControlVisualState.Hover => ComponentVariantKind.Hover,
                ControlVisualState.Disabled => ComponentVariantKind.Disabled, _ => ComponentVariantKind.Custom }, null,
            new Dictionary<Guid, ComponentValue> { [stateParam] = new ComponentEnum(s.ToString()) })).ToArray();
        var definition = new ComponentDefinition(componentId, owner.Kind + " template", "Editable standard control template", root,
            parameters, [], variants)
        {
            Bindings = [.. values.Keys.Select(k => new ComponentParameterBinding(Id(k), root, char.ToLowerInvariant(k[0]) + k[1..])),
                new(stateParam, root, "designState")],
            ControlTemplate = new(owner.Kind, new Dictionary<Guid, string> { [root] = "ClickSurface" })
        };
        var properties = owner.Properties.Where(p => profile.GetProperty(owner.Kind, p.Key) is not null)
            .ToImmutableSortedDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return new(definition, [new NodeStructure(root, owner.Kind, []) { Name = "ClickSurface", Properties = properties }],
            new(new(new(componentId, values.Keys.ToDictionary(Id, k => k),
                nativeStates.Select(s => new ControlTemplateVariant(s, Id("variant:" + s))).ToArray()),
                new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>()));
    }

    public static DocumentStructure CreateEditableCopy(DocumentStructure document, Guid nodeId, Guid componentId, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == nodeId && ControlTemplateContracts.IsToggle(n.Kind));
        var copy = Create(componentId, owner, profile);
        var page = DefaultNumericTemplate.StableId(componentId, "toggle:page");
        var screen = DefaultNumericTemplate.StableId(componentId, "toggle:screen");
        return document with
        {
            Pages = [.. document.Pages, new PageStructure(page, [screen]) { Name = "Control Templates" }],
            Screens = [.. document.Screens, new ScreenStructure(screen, [copy.Definition.RootNodeId], new(400, 200)) { Name = owner.Kind + " template" }],
            Nodes = [.. document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = copy.Configuration } : n), .. copy.Nodes],
            ComponentDefinitions = [.. document.ComponentDefinitions, copy.Definition]
        };
    }
}
