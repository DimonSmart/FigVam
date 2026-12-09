using System.Collections.Immutable;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public static class DefaultTextInputTemplate
{
    public sealed record Result(ComponentDefinition Definition, IReadOnlyList<NodeStructure> Nodes,
        ControlTemplateConfiguration Configuration);

    public static Result Create(Guid componentId, NodeStructure owner, INodeProfile profile)
    {
        Guid Id(string name) => DefaultNumericTemplate.StableId(componentId, "text-input:" + name);
        var root = Id("root");
        var context = TextInputPartOccurrence.Create(owner, profile, null).Context();
        var values = context.Where(p => p.Key is "Value" or "Placeholder" or "Enabled" or "Invalid" or "Multiline").ToArray();
        var parameters = values.Select(p => new ComponentParameter(Id(p.Key), p.Key, ControlTemplateContracts.TextInput.Context[p.Key], p.Value)).ToList();
        var state = Id("state");
        var states = new[] { ControlVisualState.Default, ControlVisualState.Hover, ControlVisualState.Pressed,
            ControlVisualState.Focused, ControlVisualState.Disabled, ControlVisualState.Invalid };
        parameters.Add(new(state, "Visual state", ComponentParameterType.Enum, new ComponentEnum("Default"),
            EnumValues: states.Select(s => s.ToString()).ToArray()));
        var variants = states.Select(s => new ComponentVariant(Id("variant:" + s), s.ToString(),
            s switch { ControlVisualState.Default => ComponentVariantKind.Default, ControlVisualState.Hover => ComponentVariantKind.Hover,
                ControlVisualState.Disabled => ComponentVariantKind.Disabled, _ => ComponentVariantKind.Custom }, null,
            new Dictionary<Guid, ComponentValue> { [state] = new ComponentEnum(s.ToString()) })).ToArray();
        var definition = new ComponentDefinition(componentId, "TextInput template", "Editable standard input", root, parameters, [], variants)
        {
            Bindings = [.. values.Select(p => new ComponentParameterBinding(Id(p.Key), root, char.ToLowerInvariant(p.Key[0]) + p.Key[1..])),
                new(state, root, "designState")],
            ControlTemplate = new("TextInput", new Dictionary<Guid, string> { [root] = "InputEditor" })
        };
        var properties = owner.Properties.Where(p => profile.GetProperty("TextInput", p.Key) is not null)
            .ToImmutableSortedDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return new(definition, [new NodeStructure(root, "TextInput", []) { Name = "InputEditor", Properties = properties }],
            new(new(new(componentId, values.ToDictionary(p => Id(p.Key), p => p.Key),
                states.Select(s => new ControlTemplateVariant(s, Id("variant:" + s))).ToArray()),
                new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>()));
    }

    public static DocumentStructure CreateEditableCopy(DocumentStructure document, Guid nodeId, Guid componentId, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == nodeId && n.Kind == "TextInput");
        var copy = Create(componentId, owner, profile);
        var page = DefaultNumericTemplate.StableId(componentId, "text-input:page");
        var screen = DefaultNumericTemplate.StableId(componentId, "text-input:screen");
        return document with
        {
            Pages = [.. document.Pages, new PageStructure(page, [screen]) { Name = "Control Templates" }],
            Screens = [.. document.Screens, new ScreenStructure(screen, [copy.Definition.RootNodeId], new(400, 200)) { Name = "TextInput template" }],
            Nodes = [.. document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = copy.Configuration } : n), .. copy.Nodes],
            ComponentDefinitions = [.. document.ComponentDefinitions, copy.Definition]
        };
    }
}
