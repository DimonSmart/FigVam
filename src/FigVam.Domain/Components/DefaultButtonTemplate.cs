using System.Collections.Immutable;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public static class DefaultButtonTemplate
{
    public static DocumentStructure CreateEditableCopy(DocumentStructure document, Guid nodeId, Guid componentId, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == nodeId && n.Kind == "Button");
        Guid Id(string name) => DefaultNumericTemplate.StableId(componentId, "button:" + name);
        var rootId = Id("root");
        var textId = Id("text");
        var textParameter = Id("text-parameter");
        var opacity = Id("opacity");
        var root = ImmutableSortedDictionary.Create<string, NodePropertyValue>(StringComparer.Ordinal);
        var text = root;
        foreach (var name in new[] { "layout", "paddingTop", "paddingRight", "paddingBottom", "paddingLeft", "gap",
            "layoutWrap", "lineGap", "gridColumns", "gridRows", "gridColumnGap", "gridRowGap", "gridHorizontalAlignment",
            "gridVerticalAlignment", "mainAlignment", "crossAlignment", "overflow", "scrollbarVisibility",
            "backgroundColor", "linearGradient", "borderWidth", "borderColor", "borderPattern", "borderStyle",
            "cornerRadius", "radiusTopLeft", "radiusTopRight", "radiusBottomLeft", "radiusBottomRight", "shadow" })
            if (profile.GetProperty("Frame", name) is not null &&
                (owner.Properties.GetValueOrDefault(name) ?? profile.GetProperty("Button", name)?.DefaultValue) is { } value)
                root = root.SetItem(name, value);
        foreach (var name in new[] { "textStyle", "typography", "fontSize", "fontFamily", "fontFallback", "fontWeight",
            "fontStyle", "letterSpacing", "textColor", "lineHeight" })
            if (profile.GetProperty("Text", name) is not null &&
                (owner.Properties.GetValueOrDefault(name) ?? profile.GetProperty("Button", name)?.DefaultValue) is { } value)
                text = text.SetItem(name, value);
        if (owner.ChildIds.Count == 0)
            foreach (var name in new[] { "paddingTop", "paddingRight", "paddingBottom", "paddingLeft" })
                if (!owner.Properties.ContainsKey(name)) root = root.SetItem(name, new NodeNumberValue(4));
        root = root.SetItem("widthMode", new NodeEnumValue("Content")).SetItem("heightMode", new NodeEnumValue("Content"));
        text = text.SetItem("widthMode", new NodeEnumValue("Content")).SetItem("heightMode", new NodeEnumValue("Content"))
            .SetItem("textAlignment", new NodeEnumValue("Center")).SetItem("wrap", new NodeBooleanValue(false))
            .SetItem("text", new NodeStringValue("Button"));
        var states = new[] { ControlVisualState.Default, ControlVisualState.Hover, ControlVisualState.Pressed,
            ControlVisualState.Focused, ControlVisualState.Disabled };
        var variants = states.Select(state => new ComponentVariant(Id(state.ToString()), state.ToString(),
            state switch { ControlVisualState.Default => ComponentVariantKind.Default,
                ControlVisualState.Hover => ComponentVariantKind.Hover, ControlVisualState.Disabled => ComponentVariantKind.Disabled,
                _ => ComponentVariantKind.Custom }, null,
            new Dictionary<Guid, ComponentValue> { [opacity] = new ComponentNumber(state switch
            {
                ControlVisualState.Hover => 0.9, ControlVisualState.Pressed => 0.75,
                ControlVisualState.Disabled => 0.55, _ => 1
            }) })).ToArray();
        var definition = new ComponentDefinition(componentId, "Button template", "Editable standard Button template", rootId,
            [new(textParameter, "Text", ComponentParameterType.Text, new ComponentText("Button")),
             new(opacity, "Opacity", ComponentParameterType.Number, new ComponentNumber(1))],
            [new(Id("content"), "Content", rootId)], variants)
        {
            Bindings = [new(textParameter, textId, "text"), new(opacity, rootId, "opacity")],
            ControlTemplate = new("Button", new Dictionary<Guid, string> { [rootId] = "ClickSurface" })
        };
        var configuration = new ControlTemplateConfiguration(new(new(componentId,
            new Dictionary<Guid, string> { [textParameter] = "Text" },
            states.Select(s => new ControlTemplateVariant(s, Id(s.ToString()))).ToArray()),
            new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>());
        var pageId = Id("page");
        var screenId = Id("screen");
        return document with
        {
            Pages = [.. document.Pages, new PageStructure(pageId, [screenId]) { Name = "Control Templates" }],
            Screens = [.. document.Screens, new ScreenStructure(screenId, [rootId], new(400, 200)) { Name = "Button template" }],
            Nodes = [.. document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = configuration } : n),
                new NodeStructure(rootId, "Frame", [textId]) { Name = "ClickSurface / Content", Properties = root },
                new NodeStructure(textId, "Text", []) { Name = "Fallback text", Properties = text }],
            ComponentDefinitions = [.. document.ComponentDefinitions, definition]
        };
    }
}
