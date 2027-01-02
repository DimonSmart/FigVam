using System.Collections.Immutable;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Components;

// The standard templates are ordinary editable component definitions. Their
// dynamic role nodes are authored once and expanded into runtime occurrences.
public static class DefaultDisclosureTemplate
{
    public sealed record Result(ComponentDefinition Definition, IReadOnlyList<NodeStructure> Nodes,
        ControlTemplateConfiguration Configuration);

    private sealed record RoleNode(string Role, string Kind, Guid Id, Guid Parent, string Text = "");

    public static Result Create(Guid componentId, NodeStructure owner, INodeProfile profile, TokenTheme theme = TokenTheme.Light, bool includeDateTrigger = false)
    {
        if (!ControlTemplateContracts.IsDisclosure(owner.Kind))
            throw new InvalidOperationException("Unsupported disclosure control.");

        Guid Id(string name) => DefaultNumericTemplate.StableId(componentId, "disclosure:" + name);
        var root = Id("root");
        var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == owner.Kind);
        var occurrence = DisclosureControlPartOccurrence.Create(owner, profile, null);
        var context = occurrence.Context();
        var parameters = context.Select(p =>
        {
            var enumValues = p.Key switch
            {
                "WeekStartsOn" => new[] { "Monday", "Sunday" },
                "HourCycle" => new[] { "24", "12" },
                _ => null
            };
            return new ComponentParameter(Id("parameter:" + p.Key), p.Key,
                contract.Context[p.Key], p.Value, EnumValues: enumValues);
        }).ToList();

        var supportedStates = new[]
        {
            ControlVisualState.Default, ControlVisualState.Hover, ControlVisualState.Pressed,
            ControlVisualState.Focused, ControlVisualState.Disabled, ControlVisualState.Invalid,
            ControlVisualState.Selected, ControlVisualState.Expanded, ControlVisualState.Active,
            ControlVisualState.Today, ControlVisualState.AdjacentMonth
        }.Where(state => (state & ~contract.States) == 0).Distinct().ToArray();
        var stateParameter = Id("parameter:state");
        parameters.Add(new(stateParameter, "Visual state", ComponentParameterType.Enum,
            new ComponentEnum("Default"), EnumValues: supportedStates.Select(s => s.ToString()).ToArray()));
        var variants = supportedStates.Select(state => new ComponentVariant(Id("variant:" + state), state.ToString(),
            state switch
            {
                ControlVisualState.Default => ComponentVariantKind.Default,
                ControlVisualState.Hover => ComponentVariantKind.Hover,
                ControlVisualState.Disabled => ComponentVariantKind.Disabled,
                _ => ComponentVariantKind.Custom
            }, null, new Dictionary<Guid, ComponentValue>
            {
                [stateParameter] = new ComponentEnum(state.ToString())
            })).ToArray();

        var roles = new Dictionary<Guid, string>();
        var nodes = new List<NodeStructure>();
        var roleNodes = new List<RoleNode>();
        var rootChildren = new List<Guid>();

        void AddRole(string role, string kind, Guid parent, string text = "", bool registerRole = true)
        {
            var id = Id("role:" + role);
            roleNodes.Add(new(role, kind, id, parent, text));
            if (registerRole && role is not ("LabelContainer" or "ColorContent" or "ColorActions")) roles.Add(id, role);
            if (parent == root) rootChildren.Add(id);
        }

        // Every role is represented by an ordinary FigVam node. Repeated roles
        // are runtime-expanded from this single authored node.
        switch (owner.Kind)
        {
            case "Select":
                AddRole("Trigger", "Button", root);
                // The two alternative labels share a single allocated region.
                AddRole("LabelContainer", "Frame", Id("role:Trigger"));
                AddRole("Value", "Text", Id("role:LabelContainer"), occurrence.DisplayValue);
                AddRole("Placeholder", "Text", Id("role:LabelContainer"), occurrence.Placeholder);
                AddRole("Chevron", "Text", Id("role:Trigger"), "▾");
                AddRole("ClearButton", "Button", root, "×");
                AddRole("Popup", "Frame", root);
                AddRole("OptionItem", "Button", Id("role:Popup"), "Option");
                AddRole("EmptyState", "Text", Id("role:Popup"), "No options");
                break;
            case "ComboBox":
                AddRole("InputEditor", "TextInput", root);
                AddRole("ClearButton", "Button", root, "×");
                AddRole("Popup", "Frame", root);
                AddRole("OptionItem", "Button", Id("role:Popup"), "Option");
                AddRole("NoResults", "Text", Id("role:Popup"), "No results");
                break;
            case "DatePicker":
                AddRole("InputEditor", "TextInput", root);
                if (includeDateTrigger)
                {
                    AddRole("Trigger", "Button", root);
                    AddRole("CalendarIcon", "Icon", Id("role:Trigger"), registerRole: false);
                }
                AddRole("ClearButton", "Button", root, "×");
                AddRole("CalendarPopup", "Frame", root);
                AddRole("CalendarHeader", "Frame", Id("role:CalendarPopup"));
                AddRole("CalendarWeekdays", "Frame", Id("role:CalendarPopup"));
                AddRole("CalendarGrid", "Frame", Id("role:CalendarPopup"));
                AddRole("CalendarFooter", "Frame", Id("role:CalendarPopup"));
                AddRole("PreviousMonth", "Button", Id("role:CalendarHeader"), "‹");
                AddRole("MonthLabel", "Text", Id("role:CalendarHeader"), "Month");
                AddRole("NextMonth", "Button", Id("role:CalendarHeader"), "›");
                AddRole("WeekdayHeader", "Text", Id("role:CalendarWeekdays"), "Mon");
                AddRole("CalendarDay", "Button", Id("role:CalendarGrid"), "1");
                AddRole("TodayAction", "Button", Id("role:CalendarFooter"), "Today");
                break;
            case "TimePicker":
                AddRole("InputEditor", "TextInput", root);
                AddRole("ClearButton", "Button", root, "×");
                AddRole("Popup", "Frame", root);
                AddRole("TimeColumns", "Frame", Id("role:Popup"));
                AddRole("HourColumn", "Frame", Id("role:TimeColumns"));
                AddRole("MinuteColumn", "Frame", Id("role:TimeColumns"));
                AddRole("HourLabel", "Text", Id("role:HourColumn"), "Hour");
                AddRole("MinuteLabel", "Text", Id("role:MinuteColumn"), "Minute");
                AddRole("HourOption", "Button", Id("role:HourColumn"), "00");
                AddRole("MinuteOption", "Button", Id("role:MinuteColumn"), "00");
                AddRole("TimeOption", "Button", Id("role:MinuteColumn"), "00:00");
                break;
            case "ColorPicker":
                AddRole("Trigger", "Button", root, occurrence.DisplayValue);
                AddRole("Popup", "Frame", root);
                AddRole("ColorContent", "Frame", Id("role:Popup"));
                AddRole("ColorActions", "Frame", Id("role:Popup"));
                AddRole("ColorField", "Ellipse", Id("role:ColorContent"));
                AddRole("HueSlider", "Slider", Id("role:ColorContent"));
                AddRole("AlphaSlider", "Slider", Id("role:ColorContent"));
                AddRole("HexEditor", "TextInput", Id("role:ColorContent"));
                AddRole("ColorSwatches", "Frame", Id("role:ColorContent"));
                AddRole("PresetSwatch", "Button", Id("role:ColorSwatches"), "#2F57BFFF");
                AddRole("PreviewSwatch", "Ellipse", Id("role:ColorContent"));
                AddRole("Apply", "Button", Id("role:ColorActions"), "Apply");
                AddRole("Cancel", "Button", Id("role:ColorActions"), "Cancel");
                break;
        }

        ImmutableSortedDictionary<string, NodePropertyValue> Props(string kind,
            params (string Name, NodePropertyValue Value)[] extra)
        {
            var values = profile.Kinds.Single(k => k.Kind == kind).Properties
                .Where(p => p.Value.DefaultValue is not null)
                .ToImmutableSortedDictionary(p => p.Key, p => p.Value.DefaultValue!, StringComparer.Ordinal);
            return values.SetItems(extra.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal));
        }

        var childrenByParent = roleNodes.GroupBy(n => n.Parent)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(n => n.Id).ToArray());
        var rootProps = Props("Frame",
            ("layout", new NodeEnumValue("Horizontal")),
            ("widthMode", new NodeEnumValue("Fill")),
            ("heightMode", new NodeEnumValue("Fill")),
            ("gap", new NodeNumberValue(4)));
        nodes.Add(new(root, "Frame", childrenByParent.GetValueOrDefault(root) ?? [])
        {
            Name = owner.Kind + " template",
            Properties = rootProps
        });

        var dark = theme == TokenTheme.Dark;
        var paper = dark ? new NodeColorValue(35, 40, 50) : new NodeColorValue(255, 255, 255);
        var ink = dark ? new NodeColorValue(235, 239, 245) : new NodeColorValue(28, 32, 40);
        var outline = dark ? new NodeColorValue(100, 110, 125) : new NodeColorValue(170, 179, 192);
        var muted = dark ? new NodeColorValue(170, 180, 195) : new NodeColorValue(100, 110, 125);
        var hover = dark ? new NodeColorValue(53, 65, 87) : new NodeColorValue(232, 239, 252);
        var pressed = dark ? new NodeColorValue(65, 80, 107) : new NodeColorValue(214, 226, 249);

        // Only the standard template's documented appearance is forwarded.
        // Authored custom templates retain their own parameters and variants.
        ImmutableSortedDictionary<string, NodePropertyValue> OwnerAppearance(
            ImmutableSortedDictionary<string, NodePropertyValue> properties, string kind, params string[] names)
        {
            foreach (var name in names.Concat(names.Contains("borderWidth") ? VisualNodeProfile.BorderSidePropertyNames : []))
                if (profile.GetProperty(kind, name) is not null && owner.Properties.TryGetValue(name, out var value))
                    properties = properties.SetItem(name, value);
            return properties;
        }

        foreach (var role in roleNodes)
        {
            var properties = Props(role.Kind);
            if (role.Kind == "Button")
                properties = properties.SetItem("text", new NodeStringValue(role.Text))
                    .SetItem("widthMode", new NodeEnumValue(role.Role is "Trigger" or "HourOption" or "MinuteOption" or "OptionItem" or "CalendarDay" or "PresetSwatch" ? "Fill" : role.Role == "ClearButton" ? "Fixed" : "Content"))
                    .SetItem("heightMode", new NodeEnumValue(role.Role is "Trigger" or "ClearButton" ? "Fill" : "Fixed"))
                    .SetItem("height", new NodeNumberValue(32));
            if (role.Kind == "Button")
                properties = properties.SetItem("backgroundColor", paper)
                    .SetItem("textColor", ink)
                    .SetItem("borderColor", outline)
                    .SetItem("borderWidth", new NodeNumberValue(1))
                    .SetItem("hoverBackgroundColor", hover)
                    .SetItem("pressedBackgroundColor", pressed);
            if (role.Role == "PresetSwatch")
                properties = properties.SetItem("height", new NodeNumberValue(28));
            if (role.Role is "EmptyState" or "NoResults")
                properties = properties.SetItem("widthMode", new NodeEnumValue("Fill"))
                    .SetItem("heightMode", new NodeEnumValue("Content"));
            if (role.Role == "ClearButton")
                properties = properties.SetItem("width", new NodeNumberValue(28));
            if (role.Role == "Trigger")
            {
                properties = OwnerAppearance(properties, role.Kind, "backgroundColor", "borderColor", "borderWidth",
                    "cornerRadius", "radiusTopLeft", "radiusTopRight", "radiusBottomLeft", "radiusBottomRight",
                    "shadow", "linearGradient", "fontSize", "fontFamily", "fontFallback", "fontWeight", "fontStyle", "underline", "strikethrough",
                    "textColor", "hoverBackgroundColor", "pressedBackgroundColor", "focusBorderColor",
                    "focusBorderWidth", "focusBorderStyle", "disabledOpacity", "invalidBorderColor", "activeColor", "invalid");
                if (owner.Kind == "DatePicker")
                    properties = properties.SetItem("widthMode", new NodeEnumValue("Fixed"))
                        .SetItem("width", new NodeNumberValue(32))
                        .SetItem("layout", new NodeEnumValue("Horizontal"))
                        .SetItem("mainAlignment", new NodeEnumValue("Center"))
                        .SetItem("crossAlignment", new NodeEnumValue("Center"));
                if (owner.Kind == "Select")
                    properties = properties.SetItem("layout", new NodeEnumValue("Horizontal"))
                        .SetItem("mainAlignment", new NodeEnumValue("Start"))
                        .SetItem("crossAlignment", new NodeEnumValue("Center"))
                        .SetItem("paddingLeft", new NodeNumberValue(8))
                        .SetItem("paddingRight", new NodeNumberValue(8))
                        .SetItem("gap", new NodeNumberValue(4));
            }
            if (role.Role == "CalendarIcon")
                properties = properties.SetItem("iconName", new NodeStringValue("calendar"))
                    .SetItem("width", new NodeNumberValue(16))
                    .SetItem("height", new NodeNumberValue(16))
                    .SetItem("strokeColor", owner.Properties.GetValueOrDefault("textColor") ?? ink);
            if (role.Kind == "Text")
            {
                properties = properties.SetItem("text", new NodeStringValue(role.Text))
                    .SetItem("textColor", ink);
                if (role.Role is "Value" or "Placeholder" or "Chevron")
                {
                    properties = properties.SetItem("widthMode", new NodeEnumValue(role.Role == "Chevron" ? "Fixed" : "Fill"))
                        .SetItem("heightMode", new NodeEnumValue("Content"))
                        .SetItem("wrap", new NodeBooleanValue(false))
                        .SetItem("fontSize", new NodeNumberValue(14));
                    properties = OwnerAppearance(properties, role.Kind, "textColor", "fontSize", "fontFamily", "fontFallback",
                        "fontWeight", "fontStyle", "underline", "strikethrough", "lineHeight", "letterSpacing");
                    if (role.Role == "Chevron")
                        properties = properties.SetItem("width", new NodeNumberValue(16))
                            .SetItem("textAlignment", new NodeEnumValue("Center"));
                    else
                    {
                        properties = properties.SetItem("positionMode", new NodeEnumValue("Absolute"))
                            .SetItem("verticalConstraint", new NodeEnumValue("Center"));
                        if (role.Role == "Placeholder") properties = properties.SetItem("textColor", muted);
                    }
                }
                if (role.Role == "WeekdayHeader")
                    properties = properties.SetItem("widthMode", new NodeEnumValue("Fill"))
                        .SetItem("heightMode", new NodeEnumValue("Fixed")).SetItem("height", new NodeNumberValue(24));
            }
            if (role.Kind == "TextInput")
                properties = properties.SetItem("value", new NodeStringValue(occurrence.DisplayValue))
                    .SetItem("placeholder", new NodeStringValue(occurrence.Placeholder))
                    .SetItem("widthMode", new NodeEnumValue("Fill"))
                    .SetItem("heightMode", new NodeEnumValue(role.Role == "InputEditor" ? "Fill" : "Fixed"));
            if (role.Role == "InputEditor")
                properties = OwnerAppearance(properties.SetItem("backgroundColor", paper).SetItem("textColor", ink)
                    .SetItem("borderColor", outline), role.Kind, "backgroundColor", "borderColor", "borderWidth",
                    "cornerRadius", "radiusTopLeft", "radiusTopRight", "radiusBottomLeft", "radiusBottomRight",
                    "textColor", "fontSize", "fontFamily", "fontFallback", "fontWeight", "fontStyle", "underline", "strikethrough",
                    "focusBorderColor", "focusBorderWidth", "focusBorderStyle", "disabledOpacity", "invalidBorderColor", "invalid");
            if (role.Kind == "Slider")
            {
                var hue = role.Role == "HueSlider";
                properties = properties.SetItem("minimum", new NodeNumberValue(0))
                    .SetItem("maximum", new NodeNumberValue(hue ? 360 : 1))
                    .SetItem("step", new NodeNumberValue(hue ? 1 : 0.01))
                    .SetItem("value", new NodeNumberValue(hue ? occurrence.Hue : occurrence.Alpha))
                    .SetItem("widthMode", new NodeEnumValue("Fill"));
            }
            if (role.Kind is "Frame" or "Ellipse")
            {
                var popup = role.Role is "Popup" or "CalendarPopup";
                var width = role.Role switch
                {
                    "CalendarPopup" => 280d, "Popup" when owner.Kind == "TimePicker" => 200d,
                    "Popup" when owner.Kind == "ColorPicker" => 320d, "Popup" => 240d,
                    "ColorField" => 180d, "HueTrack" or "AlphaTrack" => 280d, _ => 24d
                };
                var height = role.Role switch
                {
                    "CalendarPopup" => 320d, "Popup" when owner.Kind == "TimePicker" => 320d,
                    "Popup" when owner.Kind == "ColorPicker" => 420d, "Popup" => 240d,
                    "ColorField" => 160d, "HueTrack" or "AlphaTrack" => 8d, _ => 24d
                };
                properties = properties.SetItem("width", new NodeNumberValue(width))
                    .SetItem("height", new NodeNumberValue(height))
                    .SetItem("widthMode", new NodeEnumValue(popup ? "Fixed" : role.Role is "CalendarHeader" or "CalendarWeekdays" or "CalendarGrid" or "CalendarFooter" or "ColorSwatches" or "HourColumn" or "MinuteColumn" or "HueTrack" or "AlphaTrack" ? "Fill" : "Fixed"))
                    .SetItem("heightMode", new NodeEnumValue(popup ? owner.Kind is "Select" or "ComboBox" ? "Content" : "Fixed" : role.Role is "CalendarHeader" or "CalendarWeekdays" or "CalendarFooter" ? "Content" : role.Role is "CalendarGrid" or "ColorSwatches" or "HourColumn" or "MinuteColumn" ? "Fill" : "Fixed"));
                if (popup)
                {
                    properties = properties.SetItem("layout", new NodeEnumValue("Vertical"))
                        .SetItem("gap", new NodeNumberValue(6))
                        .SetItem("backgroundColor", paper)
                        .SetItem("borderColor", outline)
                        .SetItem("borderWidth", new NodeNumberValue(1))
                        .SetItem("cornerRadius", new NodeNumberValue(8))
                        .SetItem("paddingTop", new NodeNumberValue(8))
                        .SetItem("paddingRight", new NodeNumberValue(8))
                        .SetItem("paddingBottom", new NodeNumberValue(8))
                        .SetItem("paddingLeft", new NodeNumberValue(8))
                        .SetItem("overflow", new NodeEnumValue("ScrollVertical"));
                }
                if (role.Role == "LabelContainer")
                    properties = properties.SetItem("layout", new NodeEnumValue("Free"))
                        .SetItem("widthMode", new NodeEnumValue("Fill"))
                        .SetItem("heightMode", new NodeEnumValue("Fill"))
                        .SetItem("overflow", new NodeEnumValue("Clip"));
                if (role.Role is "ColorField" or "PreviewSwatch")
                    properties = properties.SetItem("widthMode", new NodeEnumValue("Fill"));
                if (role.Role is "ColorContent" or "ColorActions")
                    properties = properties.SetItem("widthMode", new NodeEnumValue("Fill"))
                        .SetItem("heightMode", new NodeEnumValue(role.Role == "ColorContent" ? "Fill" : "Content"))
                        .SetItem("layout", new NodeEnumValue(role.Role == "ColorContent" ? "Vertical" : "Horizontal"))
                        .SetItem("gap", new NodeNumberValue(6))
                        .SetItem("overflow", new NodeEnumValue(role.Role == "ColorContent" ? "ScrollVertical" : "Visible"));
                if (role.Role == "ColorSwatches")
                    properties = properties.SetItem("heightMode", new NodeEnumValue("Content"));
                if (role.Role == "TimeColumns")
                    properties = properties.SetItem("layout", new NodeEnumValue("Horizontal"))
                        .SetItem("widthMode", new NodeEnumValue("Fill"))
                        .SetItem("heightMode", new NodeEnumValue("Fill"))
                        .SetItem("gap", new NodeNumberValue(8));
                if (role.Role == "TimeActions")
                    properties = properties.SetItem("layout", new NodeEnumValue("Horizontal"))
                        .SetItem("widthMode", new NodeEnumValue("Fill"))
                        .SetItem("heightMode", new NodeEnumValue("Content"))
                        .SetItem("gap", new NodeNumberValue(4));
                if (role.Role is "CalendarHeader" or "CalendarWeekdays" or "CalendarFooter")
                    properties = properties.SetItem("layout", new NodeEnumValue("Horizontal"))
                        .SetItem("gap", new NodeNumberValue(4));
                if (role.Role is "CalendarGrid" or "ColorSwatches")
                {
                    var columns = role.Role == "CalendarGrid" ? 7 : 8;
                    var rows = role.Role == "CalendarGrid" ? 6 : 1;
                    properties = properties.SetItem("layout", new NodeEnumValue("Grid"))
                        .SetItem("gridColumns", new NodeStringValue(string.Join(", ", Enumerable.Repeat("Fill:1", columns))))
                        .SetItem("gridRows", new NodeStringValue(string.Join(", ", Enumerable.Repeat("Content", rows))))
                        .SetItem("gridColumnGap", new NodeNumberValue(2))
                        .SetItem("gridRowGap", new NodeNumberValue(2));
                }
                if (role.Role is "HourColumn" or "MinuteColumn")
                    properties = properties.SetItem("layout", new NodeEnumValue("Vertical"))
                        .SetItem("widthMode", new NodeEnumValue("Fill"))
                        .SetItem("heightMode", new NodeEnumValue("Fill"))
                        .SetItem("gap", new NodeNumberValue(2))
                        .SetItem("overflow", new NodeEnumValue("ScrollVertical"));
            }
            nodes.Add(new(role.Id, role.Kind, childrenByParent.GetValueOrDefault(role.Id) ?? [])
            {
                Name = role.Role,
                Properties = properties,
                TemplateVisual = true
            });
        }

        var bindings = new List<ComponentParameterBinding>();
        void Bind(string field, Guid nodeId, string property)
        {
            var parameter = parameters.Single(p => p.Name == field);
            if (profile.GetProperty(roleNodes.Single(n => n.Id == nodeId).Kind, property) is not null)
                bindings.Add(new(parameter.Id, nodeId, property));
        }

        if (owner.Kind == "Select")
        {
            Bind("SelectedLabel", roleNodes.Single(n => n.Role == "Value").Id, "text");
            Bind("Placeholder", roleNodes.Single(n => n.Role == "Placeholder").Id, "text");
        }
        if (owner.Kind == "ColorPicker")
        {
            Bind("Value", roleNodes.Single(n => n.Role == "Trigger").Id, "text");
            Bind("DraftColor", roleNodes.Single(n => n.Role == "HexEditor").Id, "value");
            Bind("Hue", roleNodes.Single(n => n.Role == "HueSlider").Id, "value");
            Bind("Alpha", roleNodes.Single(n => n.Role == "AlphaSlider").Id, "value");
        }
        if (owner.Kind is "ComboBox" or "DatePicker" or "TimePicker")
        {
            var editor = roleNodes.Single(n => n.Role == "InputEditor").Id;
            Bind("DisplayValue", editor, "value");
            Bind("Placeholder", editor, "placeholder");
        }
        if (owner.Kind == "DatePicker")
            Bind("MonthLabel", roleNodes.Single(n => n.Role == "MonthLabel").Id, "text");
        foreach (var role in roleNodes.Where(n => n.Kind == "Button" || n.Kind == "TextInput" || n.Kind == "Slider"))
        {
            if (profile.GetProperty(role.Kind, "enabled") is not null)
                Bind("Enabled", role.Id, "enabled");
        }
        if (profile.GetProperty("Frame", "designState") is not null)
            bindings.Add(new(stateParameter, root, "designState"));

        var definition = new ComponentDefinition(componentId, owner.Kind + " template",
            "Editable standard disclosure control template", root, parameters, [], variants)
        {
            Bindings = bindings,
            ControlTemplate = new(owner.Kind, roles)
        };
        var assignment = new ControlTemplateAssignment(definition.Id,
            context.Keys.ToDictionary(key => Id("parameter:" + key), key => key),
            supportedStates.Select(state => new ControlTemplateVariant(state, Id("variant:" + state))).ToArray());
        var configuration = new ControlTemplateConfiguration(
            new ControlTemplateUse(assignment, new Dictionary<Guid, ComponentValue>()),
            new Dictionary<string, ControlTemplateUse>(StringComparer.Ordinal));
        return new(definition, nodes, configuration);
    }

    public static DocumentStructure CreateEditableCopy(DocumentStructure document, Guid nodeId, Guid componentId,
        INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == nodeId && ControlTemplateContracts.IsDisclosure(n.Kind));
        // Creating an editable template is an explicit opt-in to the separate date trigger.
        // Implicit rendering and already-authored templates are left unchanged.
        var copy = Create(componentId, owner, profile, includeDateTrigger: true);
        var pageId = DefaultNumericTemplate.StableId(componentId, "disclosure:page");
        var screenId = DefaultNumericTemplate.StableId(componentId, "disclosure:screen");
        return document with
        {
            Pages = ControlTemplatePages.AddScreen(document, pageId, screenId),
            Screens = [.. document.Screens, new ScreenStructure(screenId, [copy.Definition.RootNodeId], new(420, 260))
                { Name = owner.Kind + " template" }],
            Nodes = [.. document.Nodes.Select(n => n.Id == nodeId ? n with { ControlTemplate = copy.Configuration } : n), .. copy.Nodes],
            ComponentDefinitions = [.. document.ComponentDefinitions, copy.Definition]
        };
    }
}
