using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

// A role identifies behavior, never a renderer or a particular visual shape.
public sealed record ControlPartDefinition(string Name, int MinimumCount, int MaximumCount,
    IReadOnlyList<string> AllowedKinds)
{
    public bool IsFunctional { get; init; } = true;
    public bool SupportsPartTemplate { get; init; } = true;
    public bool IsDynamic { get; init; }
}

public sealed record ControlContentSlotDefinition(string Name, int MinimumCount, int MaximumCount);
public sealed record ControlGeometryContract(IReadOnlyDictionary<string, NormalizedGeometryOperation> Targets,
    IReadOnlyList<NormalizedGeometryAxis> Axes, IReadOnlyList<string> ReferenceRoles,
    bool AllowRootReference, IReadOnlyList<RangeTextFormat> TextFormats)
{
    public string ContextField => "NormalizedValue";
}

public sealed record ControlActionContract(string Event, string Value, bool RequiresTabId = false,
    IReadOnlyList<string>? AllowedValues = null);

public sealed record ControlTemplateContract(string ControlKind,
    IReadOnlyList<ControlPartDefinition> Parts,
    IReadOnlyDictionary<string, ComponentParameterType> Context,
    ControlVisualState States)
{
    public IReadOnlyList<ControlContentSlotDefinition> ContentSlots { get; init; } = [];
    public ControlGeometryContract? NormalizedGeometry { get; init; }
    public bool SupportsOmitEmptyLabel => Context.ContainsKey("Text") && Parts.Any(p => p.Name == "Label" && !p.IsFunctional);
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PrimaryVisualRole { get; init; }
}

public static class ControlTemplateContracts
{
    private const ControlVisualState CommonStates = ControlVisualState.Hover | ControlVisualState.Pressed |
        ControlVisualState.Focused | ControlVisualState.Disabled;

    public static ControlTemplateContract NumericInput { get; } = new("NumericInput",
        [new("ValueEditor", 1, 1, ["TextInput"]), new("Increment", 0, 1, []), new("Decrement", 0, 1, [])],
        new Dictionary<string, ComponentParameterType>(StringComparer.Ordinal)
        {
            ["Value"] = ComponentParameterType.Number, ["Minimum"] = ComponentParameterType.Number,
            ["Maximum"] = ComponentParameterType.Number, ["Step"] = ComponentParameterType.Number,
            ["Placeholder"] = ComponentParameterType.Text, ["Enabled"] = ComponentParameterType.Bool,
            ["CanIncrement"] = ComponentParameterType.Bool, ["CanDecrement"] = ComponentParameterType.Bool,
            ["Invalid"] = ComponentParameterType.Bool
        }, CommonStates | ControlVisualState.Invalid);

    public static ControlTemplateContract TabHeader { get; } = new("TabControl",
        [new("Header", 1, 1, [])],
        new Dictionary<string, ComponentParameterType>(StringComparer.Ordinal)
        {
            ["Id"] = ComponentParameterType.Text, ["Title"] = ComponentParameterType.Text,
            ["Index"] = ComponentParameterType.Number, ["Selected"] = ComponentParameterType.Bool,
            ["Enabled"] = ComponentParameterType.Bool
        }, CommonStates | ControlVisualState.Selected);

    public static ControlTemplateContract Button { get; } = new("Button",
        [new("ClickSurface", 1, 1, []) { SupportsPartTemplate = false }],
        new Dictionary<string, ComponentParameterType>(StringComparer.Ordinal)
        {
            ["Text"] = ComponentParameterType.Text, ["Enabled"] = ComponentParameterType.Bool
        }, CommonStates)
    {
        ContentSlots = [new("Content", 0, 1)],
        PrimaryVisualRole = "ClickSurface"
    };


    private static ControlPartDefinition Visual(string role) => new(role, 0, 1, []) { IsFunctional = false };
    private static ControlTemplateContract Toggle(string kind, params string[] visuals)
    {
        var context = new Dictionary<string, ComponentParameterType>(StringComparer.Ordinal)
        {
            ["Text"] = ComponentParameterType.Text, ["Checked"] = ComponentParameterType.Bool,
            ["Enabled"] = ComponentParameterType.Bool, ["Invalid"] = ComponentParameterType.Bool
        };
        if (kind == "Checkbox")
        {
            context["Indeterminate"] = ComponentParameterType.Bool;
            context["AllowIndeterminate"] = ComponentParameterType.Bool;
        }
        if (kind == "RadioButton") context["Group"] = ComponentParameterType.Text;
        return new(kind, [new("ClickSurface", 1, 1, []), .. visuals.Select(Visual)], context,
            CommonStates | ControlVisualState.Selected | ControlVisualState.Invalid |
            (kind == "Checkbox" ? ControlVisualState.Indeterminate : ControlVisualState.Default))
        { PrimaryVisualRole = "ClickSurface" };
    }
    public static ControlTemplateContract Checkbox { get; } = Toggle("Checkbox", "Indicator", "CheckMark", "IndeterminateMark", "Label");
    public static ControlTemplateContract RadioButton { get; } = Toggle("RadioButton", "Indicator", "SelectionMark", "Label");
    public static ControlTemplateContract Switch { get; } = Toggle("Switch", "Track", "Thumb", "Label");
    public static bool IsToggle(string kind) => kind is "Checkbox" or "RadioButton" or "Switch";

    public static ControlTemplateContract TextInput { get; } = new("TextInput",
        [new("InputEditor", 1, 1, ["TextInput"]), Visual("FieldContainer"), Visual("Label"),
            Visual("SupportingText"), new("ClearButton", 0, 1, [])],
        new Dictionary<string, ComponentParameterType>(StringComparer.Ordinal)
        {
            ["Value"] = ComponentParameterType.Text, ["DisplayValue"] = ComponentParameterType.Text,
            ["Placeholder"] = ComponentParameterType.Text, ["HasValue"] = ComponentParameterType.Bool, ["Enabled"] = ComponentParameterType.Bool,
            ["Invalid"] = ComponentParameterType.Bool, ["Multiline"] = ComponentParameterType.Bool,
            ["IsPassword"] = ComponentParameterType.Bool
        }, CommonStates | ControlVisualState.Invalid | ControlVisualState.HasValue)
    {
        PrimaryVisualRole = "InputEditor",
        ContentSlots = [new("Prefix", 0, 1), new("Suffix", 0, 1)]
    };

    private static Dictionary<string, ComponentParameterType> RangeContext(bool slider)
    {
        var fields = new Dictionary<string, ComponentParameterType>(StringComparer.Ordinal)
        {
            ["Value"] = ComponentParameterType.Number, ["Minimum"] = ComponentParameterType.Number,
            ["Maximum"] = ComponentParameterType.Number, ["NormalizedValue"] = ComponentParameterType.Number,
            ["Invalid"] = ComponentParameterType.Bool
        };
        if (slider)
        {
            fields["Step"] = ComponentParameterType.Number;
            fields["Orientation"] = ComponentParameterType.Text;
            fields["Enabled"] = ComponentParameterType.Bool;
        }
        else fields["Indeterminate"] = ComponentParameterType.Bool;
        return fields;
    }

    public static ControlTemplateContract Slider { get; } = new("Slider",
        [new("SliderSurface", 1, 1, []), Visual("Track"), Visual("FilledTrack"), Visual("Thumb"), Visual("ValueLabel")],
        RangeContext(true), CommonStates | ControlVisualState.Invalid)
    {
        PrimaryVisualRole = "SliderSurface",
        NormalizedGeometry = new(new Dictionary<string, NormalizedGeometryOperation> {
            ["Thumb"] = NormalizedGeometryOperation.Position, ["FilledTrack"] = NormalizedGeometryOperation.Fill },
            [NormalizedGeometryAxis.Horizontal, NormalizedGeometryAxis.Vertical, NormalizedGeometryAxis.Orientation],
            ["SliderSurface", "Track"], false, [RangeTextFormat.Number, RangeTextFormat.Percent])
    };
    public static ControlTemplateContract ProgressBar { get; } = new("ProgressBar",
        [Visual("Track"), new("Indicator", 1, 1, []) { IsFunctional = false }, Visual("ValueLabel")],
        RangeContext(false), ControlVisualState.Invalid | ControlVisualState.Indeterminate)
    {
        NormalizedGeometry = new(new Dictionary<string, NormalizedGeometryOperation> { ["Indicator"] = NormalizedGeometryOperation.Fill },
            [NormalizedGeometryAxis.Horizontal, NormalizedGeometryAxis.Vertical], ["Track"], true,
            [RangeTextFormat.Number, RangeTextFormat.Percent])
    };
    public static bool IsRange(string kind) => kind is "Slider" or "ProgressBar";

    private static ControlPartDefinition Dynamic(string role) => new(role, 1, 1, []) { IsDynamic = true };
    private static ControlPartDefinition DynamicVisual(string role) => new(role, 1, 1, [])
        { IsFunctional = false, IsDynamic = true };

    private static ControlTemplateContract Disclosure(string kind, IReadOnlyList<ControlPartDefinition> parts,
        IReadOnlyDictionary<string, ComponentParameterType> context, string primaryRole) =>
        new(kind, parts, context, CommonStates | ControlVisualState.Selected | ControlVisualState.Invalid |
            ControlVisualState.HasValue | ControlVisualState.Expanded | ControlVisualState.Active |
            ControlVisualState.Today | ControlVisualState.AdjacentMonth)
        { PrimaryVisualRole = primaryRole };

    private static Dictionary<string, ComponentParameterType> DisclosureContext() =>
        new(StringComparer.Ordinal)
        {
            ["Value"] = ComponentParameterType.Text, ["DisplayValue"] = ComponentParameterType.Text, ["Placeholder"] = ComponentParameterType.Text,
            ["HasValue"] = ComponentParameterType.Bool, ["Enabled"] = ComponentParameterType.Bool,
            ["Invalid"] = ComponentParameterType.Bool, ["Expanded"] = ComponentParameterType.Bool,
            ["ActiveKey"] = ComponentParameterType.Text
        };

    public static ControlTemplateContract Select { get; } = Disclosure("Select",
        [new("Trigger", 1, 1, []), Dynamic("OptionItem"), new("ClearButton", 0, 1, []),
         Visual("Value"), Visual("Placeholder"), Visual("Chevron"), Visual("Popup"),
         Visual("SelectedIndicator"), Visual("EmptyState")],
        new Dictionary<string, ComponentParameterType>(DisclosureContext(), StringComparer.Ordinal)
        {
            ["AllowEmpty"] = ComponentParameterType.Bool, ["OptionCount"] = ComponentParameterType.Number,
            ["SelectedLabel"] = ComponentParameterType.Text
        }, "Trigger");

    public static ControlTemplateContract ComboBox { get; } = Disclosure("ComboBox",
        [new("InputEditor", 1, 1, ["TextInput"]), Dynamic("OptionItem"), new("ClearButton", 0, 1, []),
         Visual("Popup"), Visual("NoResults"), Visual("SelectedIndicator"), Visual("Value"), Visual("Placeholder")],
        new Dictionary<string, ComponentParameterType>(DisclosureContext(), StringComparer.Ordinal)
        {
            ["Query"] = ComponentParameterType.Text, ["AllowCustom"] = ComponentParameterType.Bool,
            ["HasResults"] = ComponentParameterType.Bool, ["ResultCount"] = ComponentParameterType.Number
        }, "InputEditor");

    public static ControlTemplateContract DatePicker { get; } = Disclosure("DatePicker",
        [new("InputEditor", 1, 1, ["TextInput"]), new("Trigger", 0, 1, []), new("PreviousMonth", 1, 1, []),
         new("NextMonth", 1, 1, []), Dynamic("CalendarDay"), new("TodayAction", 1, 1, []),
         new("ClearButton", 0, 1, []), Visual("CalendarPopup"), Visual("CalendarHeader"), Visual("CalendarWeekdays"), Visual("CalendarGrid"), Visual("CalendarFooter"),
         Visual("MonthLabel"), DynamicVisual("WeekdayHeader"), Visual("SelectedIndicator")],
        new Dictionary<string, ComponentParameterType>(DisclosureContext(), StringComparer.Ordinal)
        {
            ["MinimumDate"] = ComponentParameterType.Text, ["MaximumDate"] = ComponentParameterType.Text,
            ["WeekStartsOn"] = ComponentParameterType.Enum, ["Month"] = ComponentParameterType.Number,
            ["Year"] = ComponentParameterType.Number, ["MonthLabel"] = ComponentParameterType.Text, ["Today"] = ComponentParameterType.Text,
            ["SelectedDate"] = ComponentParameterType.Text, ["ActiveDate"] = ComponentParameterType.Text
        }, "InputEditor");

    public static ControlTemplateContract TimePicker { get; } = Disclosure("TimePicker",
        [new("InputEditor", 1, 1, ["TextInput"]), new("TimeOption", 0, 1, ["Button"]) { IsDynamic = true },
         new("HourOption", 0, 1, ["Button"]) { IsDynamic = true },
         new("MinuteOption", 0, 1, ["Button"]) { IsDynamic = true }, new("ClearButton", 0, 1, []),
         Visual("Popup"), Visual("TimeColumns"), Visual("HourColumn"), Visual("MinuteColumn"),
         Visual("HourLabel"), Visual("MinuteLabel"), Visual("SelectedIndicator")],
        new Dictionary<string, ComponentParameterType>(DisclosureContext(), StringComparer.Ordinal)
        {
            ["MinimumTime"] = ComponentParameterType.Text, ["MaximumTime"] = ComponentParameterType.Text,
            ["MinuteStep"] = ComponentParameterType.Number, ["HourCycle"] = ComponentParameterType.Enum,
            ["Hour"] = ComponentParameterType.Number, ["Minute"] = ComponentParameterType.Number,
            ["DraftTime"] = ComponentParameterType.Text
        }, "InputEditor");

    public static ControlTemplateContract ColorPicker { get; } = Disclosure("ColorPicker",
        [new("Trigger", 1, 1, []), new("ColorField", 1, 1, []), new("HueSlider", 1, 1, []),
         new("AlphaSlider", 0, 1, []), new("HexEditor", 1, 1, ["TextInput"]),
         Dynamic("PresetSwatch"), new("Apply", 1, 1, []), new("Cancel", 1, 1, []),
         Visual("Popup"), Visual("ColorSwatches"), Visual("PreviewSwatch"), Visual("HueTrack"), Visual("AlphaTrack"),
         Visual("SelectedIndicator")],
        new Dictionary<string, ComponentParameterType>(DisclosureContext(), StringComparer.Ordinal)
        {
            ["ShowAlpha"] = ComponentParameterType.Bool, ["DraftColor"] = ComponentParameterType.Text,
            ["Hue"] = ComponentParameterType.Number, ["Alpha"] = ComponentParameterType.Number,
            ["SwatchCount"] = ComponentParameterType.Number
        }, "Trigger");

    public static bool IsDisclosure(string kind) =>
        kind is "Select" or "ComboBox" or "DatePicker" or "TimePicker" or "ColorPicker";


    public static IReadOnlyList<ControlTemplateContract> FullControls { get; } = [NumericInput, Button, Checkbox, RadioButton, Switch, TextInput, Slider, ProgressBar, Select, ComboBox, DatePicker, TimePicker, ColorPicker];
    public static IReadOnlyList<ControlTemplateContract> All { get; } = [NumericInput, TabHeader, Button, Checkbox, RadioButton, Switch, TextInput, Slider, ProgressBar, Select, ComboBox, DatePicker, TimePicker, ColorPicker];

    public static string[] ActionsForRole(ControlTemplateContract contract, string role)
    {
        if (!contract.Parts.Any(p => p.Name == role && p.IsFunctional)) return [];
        var actions = IsToggle(contract.ControlKind) && role == "ClickSurface"
            ? new[] { "Click", "Change", "Hover", "Pressed", "Focused", "Default", "SetState" }
            : ActionsForRole(role);
        if (!IsDisclosure(contract.ControlKind)) return actions;
        if (role == "InputEditor") return [.. actions, "Click", "KeyDown"];
        if (role is "Trigger" or "OptionItem" or "CalendarDay" or "TimeOption" or "HourOption" or "MinuteOption" or "HexEditor")
            return [.. actions.Where(action => role != "HexEditor" || action != "Submit"), "KeyDown"];
        return actions;
    }

    public static IReadOnlyList<ControlActionContract> ActionContractsForRole(ControlTemplateContract contract, string role) =>
        ActionsForRole(contract, role).Select(action => action switch
        {
            "SetState" => new ControlActionContract(action, "required-state-flags", role == "Header", ["Default", "Hover", "Pressed", "Focused"]),
            "KeyDown" => new ControlActionContract(action, "required-key", false,
                ["ArrowDown", "ArrowUp", "ArrowLeft", "ArrowRight", "Home", "End", "PageUp", "PageDown", "Enter", "Space", "Escape", "Tab"]),
            "Change" when contract.ControlKind == "Checkbox" =>
                new(action, "required-checkbox-value", false, ["true", "false", "indeterminate (when AllowIndeterminate)"]),
            "Change" when IsToggle(contract.ControlKind) => new(action, "required-boolean", false, ["true", "false"]),
            "Change" when role == "ColorField" => new(action, "required-color"),
            "Change" when role is "ValueEditor" or "SliderSurface" or "HueSlider" or "AlphaSlider" => new(action, "required-number"),
            "Change" when role is "InputEditor" or "HexEditor" => new(action, "required-text"),
            "Click" when role is "OptionItem" => new(action, "required-option-id"),
            "Click" when role is "CalendarDay" => new(action, "required-iso-date"),
            "Click" when role == "TimeOption" => new(action, "required-local-time"),
            "Click" when role == "HourOption" => new(action, "required-hour"),
            "Click" when role == "MinuteOption" => new(action, "required-minute"),
            "Click" when role is "PresetSwatch" => new(action, "required-color"),
            "Submit" when role == "InputEditor" => new(action, "optional-text"),
            "Submit" when role == "ValueEditor" => new(action, "optional-number"),
            _ => new(action, "none", role == "Header")
        }).ToArray();

    public static string[] ActionsForRole(string role)
    {
        if (!All.Any(contract => contract.Parts.Any(part => part.Name == role && part.IsFunctional))) return [];
        if (role is "SliderSurface" or "ColorField" or "HueSlider" or "AlphaSlider") return ["Change", "Hover", "Pressed", "Focused", "Default", "SetState"];
        if (role is "HexEditor" or "InputEditor" or "ValueEditor") return ["Change", "Submit", "Hover", "Pressed", "Focused", "Default", "SetState"];
        return role is "ValueEditor" or "InputEditor"
            ? ["Change", "Submit", "Hover", "Pressed", "Focused", "Default", "SetState"]
            : ["Click", "Hover", "Pressed", "Focused", "Default", "SetState"];
    }

    // The map uses source node IDs within the ordinary component definition.
    // In a part template only the selected role must be present.
    public static IReadOnlyList<ComponentDiagnostic> ValidateRoles(ControlTemplateContract contract,
        ComponentDefinition definition, IReadOnlyList<NodeStructure> nodes,
        IReadOnlyDictionary<Guid, string> roles, string? part = null)
        => ValidateRoles(contract, definition, nodes.DistinctBy(n => n.Id).ToDictionary(n => n.Id), roles, part);

    internal static IReadOnlyList<ComponentDiagnostic> ValidateRoles(ControlTemplateContract contract,
        ComponentDefinition definition, IReadOnlyDictionary<Guid, NodeStructure> nodes,
        IReadOnlyDictionary<Guid, string> roles, string? part = null)
    {
        var errors = new List<ComponentDiagnostic>();
        var members = ComponentValidator.Descendants(nodes, definition.RootNodeId);
        if (part is not null)
        {
            var descriptor = contract.Parts.FirstOrDefault(p => p.Name == part);
            if (descriptor is null)
                errors.Add(new("UNKNOWN_CONTROL_PART", definition.Id, null, $"Unknown part '{part}'."));
            else if (!descriptor.SupportsPartTemplate)
                errors.Add(new("CONTROL_PART_NOT_REPLACEABLE", definition.Id, null, $"Role '{part}' cannot be replaced independently."));
        }

        foreach (var (id, role) in roles)
        {
            var descriptor = contract.Parts.FirstOrDefault(p => p.Name == role);
            if (descriptor is null || (part is not null && role != part))
            {
                errors.Add(new("UNKNOWN_CONTROL_PART", definition.Id, id, $"Role '{role}' is not supported here."));
                continue;
            }
            if (!members.Contains(id) || !nodes.TryGetValue(id, out var node))
            {
                errors.Add(new("INVALID_CONTROL_PART_NODE", definition.Id, id, "Role must target a node in the template definition."));
                continue;
            }
            if (contract.ControlKind == "Button" && role == "ClickSurface" && id != definition.RootNodeId)
                errors.Add(new("INVALID_CONTROL_PART_NODE", definition.Id, id, "ClickSurface must cover the entire Button template root."));
            if (descriptor.AllowedKinds.Count > 0 && !descriptor.AllowedKinds.Contains(node.Kind))
                errors.Add(new("INVALID_CONTROL_PART_KIND", definition.Id, id, $"Role '{role}' does not accept '{node.Kind}'."));
            if (contract.ControlKind == "TextInput" && role == "InputEditor" &&
                (node.ControlTemplate is not null || node.ChildIds.Count != 0))
                errors.Add(new("INVALID_CONTROL_PART_KIND", definition.Id, id, "InputEditor must be a native leaf without a control template."));
            if (node.Kind == "TextInput" && role == "ValueEditor" &&
                (node.Properties.GetValueOrDefault("multiline") is NodeBooleanValue { Value: true } ||
                 node.Properties.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" }))
                errors.Add(new("INVALID_CONTROL_PART_KIND", definition.Id, id, "ValueEditor requires a single-line non-password input."));
            // A functional part owns its interaction; nested roles would create ambiguous ownership.
            if (descriptor.IsFunctional && ComponentValidator.Descendants(nodes, id).Any(child => child != id &&
                roles.TryGetValue(child, out var nestedRole) && contract.Parts.Any(p => p.Name == nestedRole && p.IsFunctional)))
                errors.Add(new("NESTED_CONTROL_PART", definition.Id, id, "Functional roles must not contain other functional roles."));
        }

        foreach (var descriptor in contract.Parts.Where(p => part is null || p.Name == part))
        {
            var count = roles.Values.Count(role => role == descriptor.Name);
            var minimum = part is null ? descriptor.MinimumCount : 1;
            if (count < minimum || count > descriptor.MaximumCount)
                errors.Add(new("INVALID_CONTROL_PART_COUNT", definition.Id, null,
                    $"Role '{descriptor.Name}' requires {minimum} to {descriptor.MaximumCount} nodes."));
        }
        if (part is null && IsDisclosure(contract.ControlKind) && !roles.Values.Contains(contract.ControlKind == "DatePicker" ? "CalendarPopup" : "Popup"))
            errors.Add(new("INVALID_CONTROL_PART_COUNT", definition.Id, null, "Disclosure templates require a Popup role."));
        if (part is null && contract.ControlKind == "TimePicker" && !roles.Values.Contains("TimeOption") &&
            !(roles.Values.Contains("HourOption") && roles.Values.Contains("MinuteOption")))
            errors.Add(new("INVALID_CONTROL_PART_COUNT", definition.Id, null, "TimePicker requires TimeOption or both HourOption and MinuteOption."));
        return errors;
    }

    public static IReadOnlyList<ComponentDiagnostic> ValidateAssignment(ControlTemplateContract contract,
        ComponentDefinition definition, ControlTemplateAssignment assignment)
    {
        var errors = new List<ComponentDiagnostic>();
        if (assignment.DefinitionId != definition.Id || assignment.ContextBindings is null ||
            assignment.StateVariants is null)
        {
            errors.Add(new("INVALID_CONTROL_TEMPLATE", definition.Id, assignment.DefinitionId, "Template assignment must reference its definition and contain bindings and states."));
            return errors;
        }
        foreach (var (id, field) in assignment.ContextBindings)
        {
            var parameter = definition.Parameters.FirstOrDefault(p => p.Id == id);
            if (field is null || !contract.Context.TryGetValue(field, out var type) || parameter?.Type != type)
                errors.Add(new("INVALID_CONTROL_TEMPLATE_CONTEXT", definition.Id, id, "Context binding must target a compatible parameter and declared context field."));
        }
        var seen = new HashSet<ControlVisualState>();
        foreach (var item in assignment.StateVariants)
        {
            if (item is null || (item.State & ~contract.States) != 0 || !seen.Add(item.State) ||
                !definition.Variants.Any(v => v.Id == item.VariantId))
                errors.Add(new("INVALID_CONTROL_TEMPLATE_STATE", definition.Id, item?.VariantId, "State must be supported, unique and reference a variant of the template."));
        }
        return errors;
    }
}
