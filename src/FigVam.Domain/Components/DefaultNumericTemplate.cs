using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

// Both the implicit standard template and an editable copy are ordinary component
// definitions. Only the explicit copy is added to the document.
public static class DefaultNumericTemplate
{
    public sealed record Result(ComponentDefinition Definition, IReadOnlyList<NodeStructure> Nodes,
        ControlTemplateConfiguration Configuration);

    public static Guid StableId(Guid seed, string name) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed:D}:numeric-template-v1:{name}")).AsSpan(0, 16));

    public static Result Create(Guid seed, NodeStructure owner, INodeProfile profile)
    {
        Guid Id(string name) => StableId(seed, name);
        var root = Id("root"); var editor = Id("editor"); var column = Id("buttons");
        var up = Id("up"); var down = Id("down"); var opacity = Id("opacity");
        var borderWidth = Id("border-width");
        var placeholder = Id("placeholder");
        ImmutableSortedDictionary<string, NodePropertyValue> Props(params (string Name, NodePropertyValue Value)[] properties) =>
            properties.ToImmutableSortedDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        NodeNumberValue N(double n) => new(n);
        NodeEnumValue E(string n) => new(n);
        var field = Props(("widthMode", E("Fill")), ("heightMode", E("Fill")));
        // Retain legacy NumericInput appearance when no custom component is assigned.
        foreach (var name in new[] { "backgroundColor", "borderColor", "borderWidth", "cornerRadius",
                     "textColor", "fontSize", "fontFamily", "fontFallback", "fontWeight", "fontStyle", "underline", "strikethrough",
                     "letterSpacing", "placeholderColor", "focusBorderColor", "focusBorderWidth", "invalidBorderColor" }.Concat(VisualNodeProfile.BorderSidePropertyNames))
            if (profile.GetProperty("TextInput", name) is not null &&
                (owner.Properties.GetValueOrDefault(name) ?? profile.GetProperty("NumericInput", name)?.DefaultValue) is { } value)
                field = field.SetItem(name, value);
        var baseWidth = field.GetValueOrDefault("borderWidth") as NodeNumberValue ?? N(1);
        NodeStructure Button(Guid id, string label) => new(id, "Button", [])
        {
            Name = label == "▲" ? "Increment" : "Decrement",
            Properties = Props(("text", new NodeStringValue(label)), ("width", N(25)), ("widthMode", E("Fill")),
                ("heightMode", E("Fill")), ("fontSize", N(10)), ("cornerRadius", N(3)),
                ("backgroundColor", new NodeColorValue(225, 232, 244)), ("textColor", new NodeColorValue(38, 51, 72)))
        };
        NodeStructure[] nodes =
        [
            new(root, "Frame", [editor, column]) { Name = "NumericInput template",
                Properties = Props(("layout", E("Horizontal")), ("width", N(160)), ("height", N(40)), ("gap", N(2))) },
            new(editor, "TextInput", []) { Name = "Number field", Properties = field },
            new(column, "Frame", [up, down]) { Name = "Spin buttons",
                Properties = Props(("layout", E("Vertical")), ("width", N(25)), ("heightMode", E("Fill")), ("gap", N(2))) },
            Button(up, "▲"), Button(down, "▼")
        ];
        var states = new[] { ControlVisualState.Default, ControlVisualState.Hover, ControlVisualState.Pressed,
            ControlVisualState.Focused, ControlVisualState.Disabled, ControlVisualState.Invalid };
        var variants = states.Select(state => new ComponentVariant(Id(state.ToString()), state.ToString(),
            state switch { ControlVisualState.Default => ComponentVariantKind.Default, ControlVisualState.Hover => ComponentVariantKind.Hover,
                ControlVisualState.Disabled => ComponentVariantKind.Disabled, _ => ComponentVariantKind.Custom }, null,
            state switch
            {
                ControlVisualState.Hover => new Dictionary<Guid, ComponentValue> { [opacity] = new ComponentNumber(0.85) },
                ControlVisualState.Pressed => new Dictionary<Guid, ComponentValue> { [opacity] = new ComponentNumber(0.7) },
                ControlVisualState.Disabled => new Dictionary<Guid, ComponentValue> { [opacity] = new ComponentNumber(0.45) },
                ControlVisualState.Focused or ControlVisualState.Invalid => new Dictionary<Guid, ComponentValue> { [borderWidth] = new ComponentNumber(2) },
                _ => new Dictionary<Guid, ComponentValue>()
            })).ToArray();
        var definition = new ComponentDefinition(seed, "NumericInput template", "Editable standard numeric template", root,
            [new(opacity, "Opacity", ComponentParameterType.Number, new ComponentNumber(1)),
             new(borderWidth, "Editor border width", ComponentParameterType.Number, new ComponentNumber(baseWidth.Value)),
             new(placeholder, "Placeholder", ComponentParameterType.Text, new ComponentText(""))], [], variants)
        {
            Bindings = [new(opacity, up, "opacity"), new(opacity, down, "opacity"), new(opacity, editor, "opacity"),
                new(borderWidth, editor, "borderWidth"), new(placeholder, editor, "placeholder")],
            ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [editor] = "ValueEditor", [up] = "Increment", [down] = "Decrement" })
        };
        var assignment = new ControlTemplateAssignment(definition.Id, new Dictionary<Guid, string> { [placeholder] = "Placeholder" },
            states.Select(s => new ControlTemplateVariant(s, Id(s.ToString()))).ToArray());
        return new(definition, nodes, new(new(assignment, new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>()));
    }

    public static DocumentStructure CreateEditableCopy(DocumentStructure document, Guid nodeId, Guid componentId, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == nodeId && n.Kind == "NumericInput");
        var copy = Create(componentId, owner, profile);
        var pageId = StableId(componentId, "page");
        var screenId = StableId(componentId, "screen");
        return document with
        {
            Pages = [.. document.Pages, new PageStructure(pageId, [screenId]) { Name = "Control Templates" }],
            Screens = [.. document.Screens, new ScreenStructure(screenId, [copy.Definition.RootNodeId], new(400, 200)) { Name = "NumericInput template" }],
            Nodes = [.. document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = copy.Configuration } : n), .. copy.Nodes],
            ComponentDefinitions = [.. document.ComponentDefinitions, copy.Definition]
        };
    }
}
