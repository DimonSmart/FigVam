using System.Collections.Immutable;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

// The native visual root is a regular component. Folding it into the functional
// owner preserves legacy Button geometry, text metrics and interaction chrome.
public static class DefaultButtonTemplate
{
    public sealed record Result(ComponentDefinition Definition, IReadOnlyList<NodeStructure> Nodes,
        ControlTemplateConfiguration Configuration);

    public static Result Create(Guid componentId, NodeStructure owner, INodeProfile profile)
    {
        Guid Id(string name) => DefaultNumericTemplate.StableId(componentId, "button:" + name);
        var rootId = Id("root");
        var textParameter = Id("text");
        var enabledParameter = Id("enabled");
        var stateParameter = Id("state");
        var properties = owner.Properties.Where(p => profile.GetProperty("Button", p.Key) is not null)
            .ToImmutableSortedDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var states = new[] { ControlVisualState.Default, ControlVisualState.Hover, ControlVisualState.Pressed,
            ControlVisualState.Focused, ControlVisualState.Disabled };
        var variants = states.Select(state => new ComponentVariant(Id(state.ToString()), state.ToString(),
            state switch { ControlVisualState.Default => ComponentVariantKind.Default,
                ControlVisualState.Hover => ComponentVariantKind.Hover, ControlVisualState.Disabled => ComponentVariantKind.Disabled,
                _ => ComponentVariantKind.Custom }, null,
            new Dictionary<Guid, ComponentValue> { [stateParameter] = new ComponentEnum(state.ToString()) })).ToArray();
        var definition = new ComponentDefinition(componentId, "Button template", "Editable standard Button template", rootId,
            [new(textParameter, "Text", ComponentParameterType.Text, new ComponentText("Button")),
             new(enabledParameter, "Enabled", ComponentParameterType.Bool, new ComponentBool(true)),
             new(stateParameter, "Visual state", ComponentParameterType.Enum, new ComponentEnum("Default"),
                 EnumValues: states.Select(s => s.ToString()).ToArray())],
            [new(Id("content"), "Content", rootId)], variants)
        {
            Bindings = [new(textParameter, rootId, "text"), new(enabledParameter, rootId, "enabled"),
                new(stateParameter, rootId, "designState")],
            ControlTemplate = new("Button", new Dictionary<Guid, string> { [rootId] = "ClickSurface" })
        };
        var configuration = new ControlTemplateConfiguration(new(new(componentId,
            new Dictionary<Guid, string> { [textParameter] = "Text", [enabledParameter] = "Enabled" },
            states.Select(s => new ControlTemplateVariant(s, Id(s.ToString()))).ToArray()),
            new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>());
        return new(definition, [new NodeStructure(rootId, "Button", []) { Name = "ClickSurface / Content", Properties = properties }],
            configuration);
    }

    public static DocumentStructure CreateEditableCopy(DocumentStructure document, Guid nodeId, Guid componentId, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == nodeId && n.Kind == "Button");
        var copy = Create(componentId, owner, profile);
        var pageId = DefaultNumericTemplate.StableId(componentId, "button:page");
        var screenId = DefaultNumericTemplate.StableId(componentId, "button:screen");
        return document with
        {
            Pages = [.. document.Pages, new PageStructure(pageId, [screenId]) { Name = "Control Templates" }],
            Screens = [.. document.Screens, new ScreenStructure(screenId, [copy.Definition.RootNodeId], new(400, 200)) { Name = "Button template" }],
            Nodes = [.. document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = copy.Configuration } : n), .. copy.Nodes],
            ComponentDefinitions = [.. document.ComponentDefinitions, copy.Definition]
        };
    }
}
