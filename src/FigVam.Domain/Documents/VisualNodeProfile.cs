using System.Collections.Frozen;
using System.Text.Json.Serialization;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

[JsonConverter(typeof(JsonStringEnumConverter<NodeSemanticRole>))]
public enum NodeSemanticRole { Container, Text, Button, TextInput, Image, Ellipse, Line, Icon, Path }

public sealed record NodeKindDefinition(string Kind, NodeSemanticRole SemanticRole, bool CanContainChildren,
    IReadOnlyDictionary<string, NodePropertyDefinition> Properties, IReadOnlyList<PreviewEvent> PreviewEvents,
    bool SupportsDemoValue);

public sealed class VisualNodeProfile : INodeProfile
{
    // Null is used by portable consumers without an installed renderer. Persisted
    // names remain syntactically valid; membership is checked on new mutations.
    public VisualNodeProfile(IEnumerable<string>? iconNames = null)
    {
        IconNames = iconNames?.ToFrozenSet(StringComparer.Ordinal);
    }

    public IReadOnlySet<string>? IconNames { get; }

    public bool IsUnknownIcon(string kind, string property, NodePropertyValue? value) =>
        kind == "Icon" && property == "iconName" && value is NodeStringValue name &&
        IconNames is not null && !IconNames.Contains(name.Value);

    private static readonly FrozenDictionary<Type, string> Actions = new Dictionary<Type, string>
    {
        [typeof(Navigate)] = "navigate",
        [typeof(ShowVariant)] = "showVariant",
        [typeof(SetDemoValue)] = "setDemoValue",
        [typeof(ResetControlValue)] = "resetControlValue",
        [typeof(SelectDataset)] = "selectDataset",
        [typeof(OpenOverlay)] = "openOverlay",
        [typeof(CloseOverlay)] = "closeOverlay",
        [typeof(ResetPreview)] = "resetPreview",
        [typeof(SetVariable)] = "setVariable",
        [typeof(ResetVariable)] = "resetVariable",
        [typeof(ConditionalAction)] = "if",
        [typeof(CollectionAction)] = "collectionAction"
    }.ToFrozenDictionary();

    private const double MaxGeometry = 1_000_000;
    private static readonly NodeColorValue Transparent = new(0, 0, 0, 0);
    private static readonly NodeColorValue Ink = new(28, 32, 40);
    private static readonly NodeColorValue White = new(255, 255, 255);
    private static readonly NodeColorValue Outline = new(122, 130, 142);
    private static readonly NodePropertyDefinition Alignment = Options(LayoutAlignment.Start, LayoutAlignment.Center, LayoutAlignment.End);
    private static readonly IReadOnlyList<string> ActionNames = Array.AsReadOnly(Actions.Values.Order(StringComparer.Ordinal).ToArray());
    public static IReadOnlyList<string> BorderSidePropertyNames { get; } = Array.AsReadOnly(
        new[] { "Top", "Right", "Bottom", "Left" }.SelectMany(side => new[] { $"border{side}Width", $"border{side}Color" }).ToArray());

    // Actual resolved appearance, not configuration for a native state or layout.
    // State variants can supply these through literal values, tokens or styles.
    internal static bool IsStateAppearanceProperty(string property) => property is
        "backgroundColor" or "linearGradient" or "fills" or "textColor" or "textStyle" or
        "borderColor" or "borderWidth" or "borderPattern" or "borderStyle" or
        "cornerRadius" or "radiusTopLeft" or "radiusTopRight" or "radiusBottomRight" or "radiusBottomLeft" or
        "opacity" or "shadow" or "innerShadow" or "effects" or "layerBlur" or "backgroundBlur" or "blendMode" ||
        BorderSidePropertyNames.Contains(property);

    private static readonly IReadOnlyList<NodeKindDefinition> NodeKinds = Array.AsReadOnly(new[]
    {
        Kind("Frame", NodeSemanticRole.Container, 240, 160, children: true, properties:
        [
            .. Decoration(Transparent, 0, Transparent, 0),
            ("borderStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.BorderStyle)),
            .. ContainerLayout(button: false),
            ("splitOrientation", Options(SplitOrientation.Horizontal, SplitOrientation.Vertical)),
            ("splitRatio", Number(0.5, 0, 1)),
            ("splitterThickness", Length(6)),
            ("splitterColor", Color(Outline))
        ]),
        Kind("TabControl", NodeSemanticRole.Container, 420, 300, children: true, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            .. Decoration(Transparent, 0, Transparent, 0),
            ("borderStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.BorderStyle)),
            ("headerSize", Length(48)),
            ("headerSizeMode", Options(LayoutSizeMode.Fixed, LayoutSizeMode.Content, LayoutSizeMode.Fill)),
            ("headerCrossAlignment", Options(LayoutAlignment.Center, LayoutAlignment.Start, LayoutAlignment.End)),
            ("headerOverflow", Options("Scroll", "Clip")),
            ("headerGap", Spacing()),
            ("headerPaddingTop", Spacing()),
            ("headerPaddingRight", Spacing()),
            ("headerPaddingBottom", Spacing()),
            ("headerPaddingLeft", Spacing()),
            ("headerAlignment", Options(LayoutAlignment.Start, LayoutAlignment.Center, LayoutAlignment.End,
                LayoutAlignment.SpaceBetween, LayoutAlignment.SpaceAround, LayoutAlignment.SpaceEvenly)),
            ("headerBackgroundColor", Color(Transparent)),
            ("headerBorderColor", Color(Transparent)),
            ("headerBorderWidth", Length(0)),
            ("headerScrollbarVisibility", Options(ScrollbarVisibility.Auto, ScrollbarVisibility.Always, ScrollbarVisibility.Hidden))
        ]),
        Kind("Group", NodeSemanticRole.Container, 0, 0, children: true, properties: []),
        Kind("Text", NodeSemanticRole.Text, 160, 36, properties:
        [
            ("text", String("Text") with { RichTextAllowed = true, DiscoveryHint = "String or rich runs: [{text:Hi,bold:true}]." }),
            ("textStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.TextStyle)),
            ("typography", new(NodePropertyType.TokenReference, TokenType: TokenType.Typography)),
            .. Typography(16, Ink),
            ("textAlignment", Alignment),
            ("lineHeight", Number(1.25, 0.1, 10)),
            ("wrap", Boolean(true)),
            ("breakLongWords", Boolean(true)),
            ("textDirection", Options("LTR", "Auto", "RTL")),
            ("digitWidth", Options("Default", "Proportional", "Tabular")),
            ("maxLines", Number(0, 0, 4096) with
            {
                DiscoveryHint = "Visible lines: int 0..4096 (0=unlimited).",
                ValidateValue = v => v is NodeNumberValue n && n.Value == Math.Truncate(n.Value)
                    ? null : "Maximum lines must be a whole number."
            }),
            ("textOverflow", Options("Auto", "Clip", "Ellipsis"))
        ]),
        Kind("Button", NodeSemanticRole.Button, 120, 40, children: true, events: [PreviewEvent.Click], properties:
        [
            .. ContainerLayout(button: true),
            ("text", String("Button")),
            ("textStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.TextStyle)),
            ("borderStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.BorderStyle)),
            ("typography", new(NodePropertyType.TokenReference, TokenType: TokenType.Typography)),
            .. Typography(14, White),
            ("lineHeight", Number(1.25, 0.1, 10) with { DefaultValue = null }),
            .. Decoration(new(47, 87, 191), 0, Transparent, 6),
            .. ControlState(new(47, 87, 191), new(40, 76, 168), new(33, 64, 143)),
            .. NativeStateTextColors()
        ]),
        Kind("TextInput", NodeSemanticRole.TextInput, 220, 40, children: true, events: [PreviewEvent.Change, PreviewEvent.Submit], demoValue: true, properties:
        [
            ("placeholder", String("")),
            ("value", String("")),
            ("multiline", Boolean(false)),
            ("inputType", Options("Text", "Password")),
            ("validationPattern", String("") with
            {
                MaxLength = TextInputValidation.MaxPatternLength,
                DiscoveryHint = TextInputValidation.Hint,
                ValidateValue = v => v is NodeStringValue s && TextInputValidation.IsSupported(s.Value)
                    ? null : TextInputValidation.Hint
            }),
            ("textStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.TextStyle)),
            ("borderStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.BorderStyle)),
            ("typography", new(NodePropertyType.TokenReference, TokenType: TokenType.Typography)),
            .. Typography(14, Ink),
            ("paddingTop", Length(0)),
            ("paddingRight", Length(4)),
            ("paddingBottom", Length(0)),
            ("paddingLeft", Length(4)),
            ("placeholderColor", Color(Ink) with { DefaultValue = null }),
            ("lineHeight", Number(1.25, 0.1, 10) with { DefaultValue = null }),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(Outline, focusByDefault: false),
            .. NativeStateTextColors()
        ]),
        Kind("Checkbox", NodeSemanticRole.Button, 180, 36, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("text", String("Checkbox")),
            ("checked", Boolean(false)),
            ("allowIndeterminate", Boolean(false)),
            ("indeterminate", Boolean(false)),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(new(47, 87, 191)),
            .. NativeStateTextColors()
        ]),
        Kind("RadioButton", NodeSemanticRole.Button, 180, 36, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("text", String("Radio option")),
            ("group", String("group") with { Pattern = @"^[^\s].{0,127}$" }),
            ("checked", Boolean(false)),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 18),
            .. ControlState(new(47, 87, 191)),
            .. NativeStateTextColors()
        ]),
        Kind("Switch", NodeSemanticRole.Button, 72, 36, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("text", String("")),
            ("checked", Boolean(false)),
            .. Typography(14, Ink),
            .. Decoration(new(220, 224, 230), 1, Outline, 18),
            .. ControlState(new(47, 87, 191)),
            .. NativeStateTextColors()
        ]),
        Kind("Select", NodeSemanticRole.TextInput, 220, 40, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("options", ChoiceOptions()),
            ("value", String("")),
            ("placeholder", String("Select…")),
            ("allowEmpty", Boolean(true)),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(new(47, 87, 191))
        ]),
        Kind("ComboBox", NodeSemanticRole.TextInput, 220, 40, events: [PreviewEvent.Change, PreviewEvent.Submit], demoValue: true, properties:
        [
            ("options", ChoiceOptions()),
            ("value", String("")),
            ("placeholder", String("Search…")),
            ("allowCustom", Boolean(false)),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(new(47, 87, 191))
        ]),
        Kind("Slider", NodeSemanticRole.TextInput, 220, 36, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("minimum", Number(0, -MaxGeometry, MaxGeometry)),
            ("maximum", Number(100, -MaxGeometry, MaxGeometry)),
            ("step", Number(1, 0.000001, MaxGeometry)),
            ("value", Number(50, -MaxGeometry, MaxGeometry)),
            ("orientation", Options("Horizontal", "Vertical")),
            ("trackColor", Color(new(214, 220, 230))),
            .. ControlState(new(47, 87, 191), nativeBorderStyle: false)
        ]),
        Kind("NumericInput", NodeSemanticRole.TextInput, 160, 40, events: [PreviewEvent.Change, PreviewEvent.Submit], demoValue: true, properties:
        [
            ("minimum", Number(0, -MaxGeometry, MaxGeometry)),
            ("maximum", Number(100, -MaxGeometry, MaxGeometry)),
            ("step", Number(1, 0.000001, MaxGeometry)),
            ("value", Number(0, -MaxGeometry, MaxGeometry)),
            ("placeholder", String("")),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(new(47, 87, 191), nativeAppearance: false)
        ]),
        Kind("ProgressBar", NodeSemanticRole.Container, 220, 16, demoValue: true, properties:
        [
            ("minimum", Number(0, -MaxGeometry, MaxGeometry)),
            ("maximum", Number(100, -MaxGeometry, MaxGeometry)),
            ("value", Number(50, -MaxGeometry, MaxGeometry)),
            ("indeterminate", Boolean(false)),
            ("trackColor", Color(new(214, 220, 230))),
            ("activeColor", Color(new(47, 87, 191))),
            ("cornerRadius", Length(8)),
            ("invalid", Boolean(false)),
            ("designState", Options("Default", "Invalid"))
        ]),
        Kind("DatePicker", NodeSemanticRole.TextInput, 180, 40, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("value", String("") with { Pattern = @"^(?:|\d{4}-\d{2}-\d{2})$" }),
            ("placeholder", String("Choose date…")),
            ("minimumDate", String("") with { Pattern = @"^(?:|\d{4}-\d{2}-\d{2})$" }),
            ("maximumDate", String("") with { Pattern = @"^(?:|\d{4}-\d{2}-\d{2})$" }),
            ("weekStartsOn", Options("Monday", "Sunday")),
            ("dateFormat", Options(DatePickerFormat.Iso, DatePickerFormat.Formats[1..])),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(new(47, 87, 191))
        ]),
        Kind("TimePicker", NodeSemanticRole.TextInput, 160, 40, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("value", String("") with { Pattern = @"^(?:|\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?)$" }),
            ("placeholder", String("Choose time…")),
            ("minimumTime", String("") with { Pattern = @"^(?:|\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?)$" }),
            ("maximumTime", String("") with { Pattern = @"^(?:|\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?)$" }),
            ("minuteStep", Number(15, 1, 60) with { ValidateValue = v => v is NodeNumberValue n && n.Value == Math.Truncate(n.Value) ? null : "Minute step must be an integer from 1 to 60." }),
            ("hourCycle", Options("24", "12")),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(new(47, 87, 191))
        ]),
        Kind("ColorPicker", NodeSemanticRole.TextInput, 190, 40, events: [PreviewEvent.Change], demoValue: true, properties:
        [
            ("value", String("#2F57BFFF") with { Pattern = "^#[0-9A-Fa-f]{8}$" }),
            ("showAlpha", Boolean(true)),
            ("swatches", String("") with { MaxLength = 4096, ValidateValue = v =>
                v is NodeStringValue s && s.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .All(color => System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9A-Fa-f]{8}$")) &&
                s.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 64
                    ? null : "Swatches must contain up to 64 unique #RRGGBBAA colors, one per line." }),
            .. Typography(14, Ink),
            .. Decoration(White, 1, Outline, 6),
            .. ControlState(new(47, 87, 191))
        ]),
        Kind("Image", NodeSemanticRole.Image, 160, 120, properties:
        [
            ("asset", new(NodePropertyType.Asset)),
            ("tintColor", new(NodePropertyType.Color, TokenType: TokenType.Color) { DiscoveryHint = "SVG only." }),
            ("fit", Options("Contain", "Cover", "Stretch")),
            ("focalX", Number(0.5, 0, 1)),
            ("focalY", Number(0.5, 0, 1)),
            ("altText", String("")),
            ("imageClip", Options("Rectangle", "RoundedRectangle", "Ellipse")),
            .. Corners(0)
        ]),
        Kind("Ellipse", NodeSemanticRole.Ellipse, 100, 100, properties:
        [
            ("backgroundColor", Color(new(47, 87, 191))),
            ("linearGradient", new(NodePropertyType.LinearGradient)),
            ("borderWidth", Length(0)),
            ("borderColor", Color(Outline)),
            ("borderPattern", Options("Solid", "Dashed", "Dotted")),
            ("borderStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.BorderStyle))
        ]),
        Kind("Line", NodeSemanticRole.Line, 120, 12, properties:
        [
            ("strokeColor", Color(Ink)),
            ("strokeWidth", Number(2, 0.1, 1024)),
            ("lineDirection", Options("Horizontal", "Vertical", "Descending", "Ascending")),
            ("borderPattern", Options("Solid", "Dashed", "Dotted")),
            ("startArrow", Options("None", "Open", "Filled")),
            ("endArrow", Options("None", "Open", "Filled"))
        ]),
        Kind("Path", NodeSemanticRole.Path, 160, 100, properties:
        [
            ("pathData", new(NodePropertyType.Path) { DefaultValue = new NodePathValue(false, [new(0, 0.75), new(0.5, 0.15, new(0.2, 0.15), new(0.8, 0.15), true), new(1, 0.75)]), DiscoveryHint = NodePathValue.ValidationHint }),
            ("backgroundColor", Color(Transparent)),
            ("linearGradient", new(NodePropertyType.LinearGradient)),
            ("borderWidth", Length(2)),
            ("borderColor", Color(Ink)),
            ("borderPattern", Options("Solid", "Dashed", "Dotted")),
            ("borderStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.BorderStyle)),
            ("pathStrokeAlignment", Options("Center", "Inside"))
        ]),
        Kind("Icon", NodeSemanticRole.Icon, 24, 24, properties:
        [
            ("iconName", String("circle") with { MaxLength = 100, Pattern = "^[a-z0-9]+(?:-[a-z0-9]+)*$" }),
            ("strokeColor", Color(Ink)),
            ("strokeWidth", Number(2, 0.1, 8))
        ])
    }.Select(kind => kind with
    {
        Properties = kind.Properties.Where(entry => kind.Kind != "Group" ||
            entry.Key is "x" or "y" or "rotation" or "rotationOrigin" or "transformScale" or "visible" or "editorLocked" or "gridRow" or "gridColumn" or "gridRowSpan" or "gridColumnSpan" or "positionMode" or "horizontalConstraint" or "verticalConstraint" or "rightOffset" or "bottomOffset")
            .ToDictionary(entry => entry.Key, entry => TokenizedProperty(entry.Key, entry.Value))
            .ToFrozenDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal)
    }).ToArray());
    private static NodePropertyDefinition TokenizedProperty(string name, NodePropertyDefinition old) => name switch
    {
        "shadow" or "innerShadow" => old with { TokenType = TokenType.Shadow },
        "layerBlur" or "backgroundBlur" => old with { TokenType = TokenType.Dimension, TokenCategory = TokenCategory.Radius },
        "width" or "height" or "headerSize" => old with { TokenType = TokenType.Dimension, TokenCategory = TokenCategory.Size },
        "opacity" or "disabledOpacity" => old with { TokenType = TokenType.Number, TokenCategory = TokenCategory.Opacity },
        "paddingTop" or "paddingRight" or "paddingBottom" or "paddingLeft" or "gap" or "lineGap" or "gridColumnGap" or "gridRowGap" or "headerGap" or "headerPaddingTop" or "headerPaddingRight" or "headerPaddingBottom" or "headerPaddingLeft" => old with
        { TokenType = TokenType.Dimension, TokenCategory = TokenCategory.Spacing, LegacyTokenType = TokenType.Spacing },
        "cornerRadius" or "radiusTopLeft" or "radiusTopRight" or "radiusBottomRight" or "radiusBottomLeft" => old with { TokenType = TokenType.Dimension, TokenCategory = TokenCategory.Radius,
            LegacyTokenType = TokenType.Geometry },
        "borderWidth" or "borderTopWidth" or "borderRightWidth" or "borderBottomWidth" or "borderLeftWidth" or "focusBorderWidth" or "strokeWidth" or "splitterThickness" or "headerBorderWidth" => old with { TokenType = TokenType.Dimension, TokenCategory = TokenCategory.BorderWidth },
        "fontSize" => old with { TokenType = TokenType.Dimension, TokenCategory = TokenCategory.FontSize },
        "fontFamily" => old with { TokenType = TokenType.FontFamily },
        "fontWeight" => old with { TokenType = TokenType.FontWeight, NumericFontWeight = true,
            Minimum = 1, Maximum = 1000 },
        "lineHeight" => old with { TokenType = TokenType.Number, TokenCategory = TokenCategory.LineHeight },
        "letterSpacing" => old with { TokenType = TokenType.Dimension, TokenCategory = TokenCategory.LetterSpacing },
        _ => old
    };
    private static readonly FrozenDictionary<string, NodeKindDefinition> Registry =
        NodeKinds.ToFrozenDictionary(kind => kind.Kind, StringComparer.Ordinal);

    public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
    public IReadOnlyList<NodeKindDefinition> Kinds => NodeKinds;
    public IReadOnlyList<string> PreviewActions => ActionNames;
    public bool IsKnownKind(string kind) => Find(kind) is not null;
    public bool CanContainChildren(string kind) => Find(kind)?.CanContainChildren == true;
    public NodePropertyDefinition? GetProperty(string kind, string property) => Find(kind)?.Properties.GetValueOrDefault(property);
    public bool SupportsPreviewEvent(string kind, PreviewEvent @event) => Find(kind)?.PreviewEvents.Contains(@event) == true;
    public bool SupportsDemoValue(string kind) => Find(kind)?.SupportsDemoValue == true;
    public bool SupportsPreviewAction(PreviewAction action) => Actions.ContainsKey(action.GetType());

    private static NodeKindDefinition? Find(string? kind) => kind is null ? null : Registry.GetValueOrDefault(kind);

    public sealed record ControlCombinationError(string Code, string Property, string Reason);

    public static ControlCombinationError? ValidateControlCombination(INodeProfile profile, NodeStructure node,
        IReadOnlyList<ScreenPropertyOverride>? overrides = null)
    {
        NodePropertyValue? Effective(string name) =>
            overrides?.LastOrDefault(item => item.NodeId == node.Id && item.Property == name)?.Value
            ?? node.Properties.GetValueOrDefault(name) ?? profile.GetProperty(node.Kind, name)?.DefaultValue;
        string Text(string name) => (Effective(name) as NodeStringValue)?.Value ?? "";
        double NumberValue(string name) => (Effective(name) as NodeNumberValue)?.Value ?? 0;
        bool Flag(string name) => (Effective(name) as NodeBooleanValue)?.Value == true;

        if (node.Kind == "Checkbox" && Flag("indeterminate") && !Flag("allowIndeterminate"))
            return new("INVALID_PROPERTY_VALUE", "indeterminate", "Indeterminate state requires three-state Checkbox mode.");

        if (node.Kind == "TextInput" && Effective("inputType") is NodeEnumValue { Value: "Password" }
            && Effective("multiline") is NodeBooleanValue { Value: true })
            return new("INVALID_PROPERTY_VALUE", "inputType", "Password input cannot be multiline.");

        if (node.Kind == "TextInput" && Effective("inputType") is NodeEnumValue { Value: "Password" }
            && Text("validationPattern").Length != 0)
            return new("INVALID_PROPERTY_VALUE", "validationPattern", "Password inputs do not support validation patterns.");

        if (node.Kind is "Slider" or "NumericInput" or "ProgressBar")
        {
            var minimum = NumberValue("minimum");
            var maximum = NumberValue("maximum");
            var current = NumberValue("value");
            if (!(minimum < maximum))
                return new("INVALID_PROPERTY_VALUE", "maximum", "Maximum must be greater than minimum.");
            if (current < minimum || current > maximum)
                return new("INVALID_PROPERTY_VALUE", "value", "Initial value must be inside the configured range.");
        }

        if (node.Kind is "Select" or "ComboBox")
        {
            var options = Text("options").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('=', 2)[0].Trim()).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
            var selected = Text("value");
            if (node.Kind == "Select" && selected.Length == 0 && !Flag("allowEmpty"))
                return new("INVALID_PROPERTY_VALUE", "value", "Select requires an initial option when empty selection is disabled.");
            if (selected.Length > 0 && !options.Contains(selected) && (node.Kind == "Select" || !Flag("allowCustom")))
                return new("INVALID_PROPERTY_VALUE", "value", "Initial value must reference a declared option ID.");
        }

        if (node.Kind == "DatePicker")
        {
            DateOnly? ParseDate(string property)
            {
                var value = Text(property);
                if (value.Length == 0) return null;
                if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var parsed))
                    throw new FormatException(property);
                return parsed;
            }
            DateOnly? minimum;
            DateOnly? maximum;
            DateOnly? selected;
            try
            {
                minimum = ParseDate("minimumDate");
                maximum = ParseDate("maximumDate");
                selected = ParseDate("value");
            }
            catch (FormatException error)
            {
                return new("INVALID_PROPERTY_VALUE", error.Message, "Date properties must use a valid yyyy-MM-dd calendar date.");
            }
            if (minimum is not null && maximum is not null && minimum > maximum)
                return new("INVALID_PROPERTY_VALUE", "maximumDate", "Maximum date must not be earlier than minimum date.");
            if (selected is not null && (minimum is not null && selected.Value < minimum.Value || maximum is not null && selected.Value > maximum.Value))
                return new("INVALID_PROPERTY_VALUE", "value", "Selected date must be inside the configured inclusive range.");
        }
        if (node.Kind == "TimePicker")
        {
            TimeOnly? ParseTime(string property)
            {
                var value = Text(property);
                if (value.Length == 0) return null;
                if (!TimeOnly.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var parsed))
                    throw new FormatException(property);
                return parsed;
            }
            TimeOnly? minimum;
            TimeOnly? maximum;
            TimeOnly? selected;
            try
            {
                minimum = ParseTime("minimumTime");
                maximum = ParseTime("maximumTime");
                selected = ParseTime("value");
            }
            catch (FormatException error)
            {
                return new("INVALID_PROPERTY_VALUE", error.Message, "Time properties must contain a valid local time.");
            }
            if (minimum is not null && maximum is not null && minimum > maximum)
                return new("INVALID_PROPERTY_VALUE", "maximumTime", "Maximum time must not be earlier than minimum time.");
            if (selected is not null && (minimum is not null && selected.Value < minimum.Value || maximum is not null && selected.Value > maximum.Value))
                return new("INVALID_PROPERTY_VALUE", "value", "Selected time must be inside the configured inclusive range.");
            // Existing authored values may contain seconds or minutes off the picker step.
        }
        return null;
    }

    public static PreviewValueConstraint? DemoValueConstraint(INodeProfile profile, NodeStructure node,
        IReadOnlyList<ScreenPropertyOverride>? overrides = null)
    {
        if (!profile.SupportsDemoValue(node.Kind)) return null;
        NodePropertyValue? Effective(string name) =>
            overrides?.LastOrDefault(item => item.NodeId == node.Id && item.Property == name)?.Value
            ?? node.Properties.GetValueOrDefault(name) ?? profile.GetProperty(node.Kind, name)?.DefaultValue;
        string TextValue(string name) => (Effective(name) as NodeStringValue)?.Value ?? "";
        double NumberValue(string name) => (Effective(name) as NodeNumberValue)?.Value ?? 0;
        bool FlagValue(string name) => (Effective(name) as NodeBooleanValue)?.Value == true;
        IReadOnlySet<string> Options(bool includeEmpty = false)
        {
            var options = TextValue("options").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('=', 2)[0].Trim()).Where(id => id.Length > 0)
                .ToHashSet(StringComparer.Ordinal);
            if (includeEmpty) options.Add("");
            return options;
        }

        return node.Kind switch
        {
            "TextInput" => new(true),
            "Checkbox" => new(false, FlagValue("allowIndeterminate")
                ? new HashSet<string>(["true", "false", "indeterminate"], StringComparer.Ordinal)
                : new HashSet<string>(["true", "false"], StringComparer.Ordinal)),
            "RadioButton" or "Switch" => new(false,
                new HashSet<string>(["true", "false"], StringComparer.Ordinal)),
            "Select" => new(FlagValue("allowEmpty"), Options()),
            "TabControl" => new(node.TabControl?.Tabs.Any(t => t.Enabled) != true,
                (node.TabControl?.Tabs ?? []).Where(t => t.Enabled).Select(t => t.ContentNodeId.ToString("D")).ToHashSet(StringComparer.Ordinal)),
            "ComboBox" => new(true, FlagValue("allowCustom") ? null : Options(includeEmpty: true)),
            "Slider" or "NumericInput" => new(false, null, NumberValue("minimum"), NumberValue("maximum"), NumberValue("step")),
            "ProgressBar" => new(false, null, NumberValue("minimum"), NumberValue("maximum")),
            "DatePicker" or "TimePicker" => new(true),
            "ColorPicker" => new(false),
            _ => null
        };
    }

    private static NodeKindDefinition Kind(string name, NodeSemanticRole role, double width, double height,
        (string Name, NodePropertyDefinition Definition)[] properties,
        bool children = false, PreviewEvent[]? events = null, bool demoValue = false)
    {
        (string Name, NodePropertyDefinition Definition)[] all =
        [
            ("x", Number(0, -MaxGeometry, MaxGeometry)),
            ("y", Number(0, -MaxGeometry, MaxGeometry)),
            ("width", Length(width)),
            ("height", Length(height)),
            ("widthMode", Options(LayoutSizeMode.Fixed, LayoutSizeMode.Content, LayoutSizeMode.Fill)),
            ("heightMode", Options(LayoutSizeMode.Fixed, LayoutSizeMode.Content, LayoutSizeMode.Fill)),
            ("widthWeight", Number(1, 0.000001, MaxGeometry)),
            ("heightWeight", Number(1, 0.000001, MaxGeometry)),
            ("minWidth", Length(0)),
            ("maxWidth", Length(MaxGeometry)),
            ("minHeight", Length(0)),
            ("maxHeight", Length(MaxGeometry)),
            ("controlSlot", String("") with { DefaultValue = null, MaxLength = 256 }),
            ("opacity", Number(1, 0, 1)),
            ("layerBlur", Number(0, 0, 256)),
            .. (name is "Frame" or "Ellipse" ? new (string, NodePropertyDefinition)[] {
                ("fills", new(NodePropertyType.Fills) { DiscoveryHint = "Replace up to 16 layers, top first. properties: {fills:[{kind:solid,color:#RRGGBB}]} or {fills:[{tokenId:Fill UUID}]}. Gradient stops: position 0..1, color/tokenId; image: assetId. New layers omit IDs; [] clears. No type/layers wrapper." }),
                ("effects", new(NodePropertyType.Effects) { DiscoveryHint = "Replace up to 16 layers. properties: {effects:[{kind:shadow,offsetX:0,offsetY:4,blurRadius:8,spreadRadius:0,color:#00000040}]} or {effects:[{kind:blur,radius:4}]}. inner:true=inner shadow; background:true=background blur. tokenId: Shadow/Radius token; omit new IDs; [] clears." })
            } : Array.Empty<(string, NodePropertyDefinition)>()),
            ("blendMode", Options("Normal", "Multiply", "Screen", "Overlay", "Darken", "Lighten",
                "SoftLight", "HardLight", "Difference", "Exclusion")),
            .. (name is "Frame" or "Ellipse" ? new (string, NodePropertyDefinition)[] { ("backgroundBlur", Number(0, 0, 256)) } :
                Array.Empty<(string, NodePropertyDefinition)>()),
            .. (name is "Frame" or "Ellipse" or "Button" or "TextInput" ? new (string, NodePropertyDefinition)[] { ("innerShadow", new(NodePropertyType.Shadow)) } :
                Array.Empty<(string, NodePropertyDefinition)>()),
            ("rotation", Number(0, -MaxGeometry, MaxGeometry)),
            ("rotationOrigin", Options("LayoutOrigin", "Center")),
            ("transformScale", Number(1, 0.000001, MaxGeometry)),
            ("visible", Boolean(true)),
            ("editorLocked", Boolean(false)),
            ("aspectRatioLocked", Boolean(false)),
            ("positionMode", Options(LayoutPosition.Auto, LayoutPosition.Absolute)),
            ("stickyHorizontal", Options("None", "Left", "Right")),
            ("stickyVertical", Options("None", "Top", "Bottom")),
            ("stickyOffsetX", Number(0, 0, MaxGeometry)),
            ("stickyOffsetY", Number(0, 0, MaxGeometry)),
            ("horizontalConstraint", Options(LayoutAnchor.Start, LayoutAnchor.End, LayoutAnchor.Center, LayoutAnchor.Stretch)),
            ("verticalConstraint", Options(LayoutAnchor.Start, LayoutAnchor.End, LayoutAnchor.Center, LayoutAnchor.Stretch)),
            ("rightOffset", Number(0, -MaxGeometry, MaxGeometry)),
            ("bottomOffset", Number(0, -MaxGeometry, MaxGeometry)),
            ("gridRow", GridIndex()),
            ("gridColumn", GridIndex()),
            ("gridRowSpan", GridSpan()),
            ("gridColumnSpan", GridSpan()),
            .. (role is NodeSemanticRole.Text or NodeSemanticRole.Path ? Array.Empty<(string, NodePropertyDefinition)>() :
                new (string, NodePropertyDefinition)[] { ("shadow", new(NodePropertyType.Shadow)) }),
            .. properties
        ];
        return new(name, role, children, all.ToFrozenDictionary(pair => pair.Name, pair => pair.Definition, StringComparer.Ordinal),
            Array.AsReadOnly(name switch
            {
                "ProgressBar" => events ?? [],
                _ => (events ?? []).Concat(new[] { PreviewEvent.Hover, PreviewEvent.Leave, PreviewEvent.ContextMenu })
                    .Concat(role is NodeSemanticRole.Button or NodeSemanticRole.TextInput || name == "TabControl"
                        ? new[] { PreviewEvent.Focus } : Array.Empty<PreviewEvent>()).Distinct().ToArray()
            }), demoValue);
    }

    private static (string, NodePropertyDefinition)[] ContainerLayout(bool button) =>
    [
        ("layout", button ? Options(LayoutFlow.Horizontal, LayoutFlow.Vertical, LayoutFlow.Free, LayoutFlow.Grid) :
            Options(LayoutFlow.Free, LayoutFlow.Horizontal, LayoutFlow.Vertical, LayoutFlow.Grid, LayoutFlow.Split)),
        ("paddingTop", Spacing()),
        ("paddingRight", Spacing()),
        ("paddingBottom", Spacing()),
        ("paddingLeft", Spacing()),
        ("gap", Spacing()),
        ("layoutWrap", Boolean(false)),
        ("lineGap", Spacing()),
        ("gridColumns", GridTracks("Fill:1, Fill:1")),
        ("gridRows", GridTracks("Content")),
        ("gridColumnGap", Spacing()),
        ("gridRowGap", Spacing()),
        ("gridHorizontalAlignment", Alignment),
        ("gridVerticalAlignment", Alignment),
        ("mainAlignment", Options(button ? LayoutAlignment.Center : LayoutAlignment.Start, button ? LayoutAlignment.Start : LayoutAlignment.Center, LayoutAlignment.End,
            LayoutAlignment.SpaceBetween, LayoutAlignment.SpaceAround, LayoutAlignment.SpaceEvenly)),
        ("crossAlignment", button ? Options(LayoutAlignment.Center, LayoutAlignment.Start, LayoutAlignment.End) : Alignment),
        ("overflow", Options(button ? LayoutOverflow.Clip : LayoutOverflow.Visible, button ? LayoutOverflow.Visible : LayoutOverflow.Clip, LayoutOverflow.ScrollVertical,
            LayoutOverflow.ScrollHorizontal, LayoutOverflow.ScrollBoth)),
        ("scrollbarVisibility", Options(ScrollbarVisibility.Auto, ScrollbarVisibility.Always, ScrollbarVisibility.Hidden))
    ];

    private static (string, NodePropertyDefinition)[] ControlState(NodeColorValue active,
        NodeColorValue? hover = null, NodeColorValue? pressed = null, bool focusByDefault = true, bool nativeAppearance = true, bool nativeBorderStyle = true) =>
    [
        ("enabled", Boolean(true)),
        ("invalid", Boolean(false)),
        ("designState", Options("Default", "Hover", "Pressed", "Focused", "Disabled", "Selected", "Invalid")),
        ("activeColor", Color(active)),
        ("hoverBackgroundColor", Color(hover ?? new(239, 243, 250))),
        ("pressedBackgroundColor", Color(pressed ?? new(225, 232, 244))),
        ("focusBorderColor", focusByDefault ? Color(active) : Color(active) with { DefaultValue = null }),
        ("focusBorderWidth", focusByDefault ? Length(2) : Length(2) with { DefaultValue = null }),
        ("invalidBorderColor", Color(new(190, 55, 55))),
        .. (nativeAppearance ? new (string, NodePropertyDefinition)[]
        {
            ("disabledOpacity", Number(0.55, 0, 1) with
            { DiscoveryHint = "1 = exact colors; still disabled." })
        } : []),
        .. (nativeAppearance && nativeBorderStyle ? new (string, NodePropertyDefinition)[]
        {
            ("focusBorderStyle", new(NodePropertyType.StyleReference, StyleType: DesignStyleType.BorderStyle)
            { DiscoveryHint = "Focused BorderStyle; omitted fields inherit normal." })
        } : [])
    ];

    // Native label/editor colors are optional, just like the normal text color.
    // Composite control visuals continue to use their existing template variants.
    private static (string, NodePropertyDefinition)[] NativeStateTextColors() =>
    [
        ("hoverTextColor", Color(Ink) with { DefaultValue = null }),
        ("pressedTextColor", Color(Ink) with { DefaultValue = null }),
        ("focusTextColor", Color(Ink) with { DefaultValue = null })
    ];

    private const string ChoiceFormat = "Each option must use id=Label on its own line.";

    private static NodePropertyDefinition ChoiceOptions() =>
        String("one=Option 1\ntwo=Option 2") with
        {
            DiscoveryHint = ChoiceFormat,
            ValidateValue = value =>
            {
                var text = ((NodeStringValue)value).Value;
                if (text.Length == 0) return null;
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var line in text.Split('\n'))
                {
                    var separator = line.IndexOf('=');
                    if (separator <= 0 || separator == line.Length - 1) return ChoiceFormat;
                    var id = line[..separator].Trim();
                    if (id.Length is < 1 or > 128 || !ids.Add(id)) return "Option IDs must be unique and 1-128 characters.";
                }
                return null;
            }
        };

    private static (string, NodePropertyDefinition)[] Decoration(NodeColorValue background, double borderWidth,
        NodeColorValue border, double radius) =>
    [
        ("backgroundColor", Color(background)),
        ("linearGradient", new(NodePropertyType.LinearGradient)),
        ("borderWidth", Length(borderWidth)),
        ("borderColor", Color(border)),
        ("borderPattern", Options("Solid", "Dashed", "Dotted")),
        .. BorderSides(),
        .. Corners(radius)
    ];

    // Missing sides inherit the existing uniform border. Explicit zero is a valid override.
    private static (string, NodePropertyDefinition)[] BorderSides() =>
        BorderSidePropertyNames.Select(name => (name,
            (name.EndsWith("Width", StringComparison.Ordinal) ? Length(0) : Color(Outline)) with { DefaultValue = null })).ToArray();

    private static (string, NodePropertyDefinition)[] Corners(double radius) =>
    [
        ("cornerRadius", Length(radius)),
        ("radiusTopLeft", Length(0) with { DefaultValue = null }),
        ("radiusTopRight", Length(0) with { DefaultValue = null }),
        ("radiusBottomRight", Length(0) with { DefaultValue = null }),
        ("radiusBottomLeft", Length(0) with { DefaultValue = null })
    ];

    private static (string, NodePropertyDefinition)[] Typography(double size, NodeColorValue color) =>
    [
        ("fontSize", Number(size, 1, 1024)),
        ("letterSpacing", Number(0, -100, 100)),
        ("fontFamily", String("") with { MaxLength = 128, Pattern = @"^(?:[\p{L}\p{N}][\p{L}\p{M}\p{N} _-]*)?$" }),
        ("fontFallback", Options("SansSerif", "Serif", "Monospace")),
        ("fontWeight", Options("Normal", "Medium", "Semibold", "Bold")),
        ("fontStyle", Options("Normal", "Italic")),
        ("underline", Boolean(false)),
        ("strikethrough", Boolean(false)),
        ("textColor", Color(color))
    ];

    private static NodePropertyDefinition Number(double value, double min, double max) =>
        new(NodePropertyType.Number) { DefaultValue = new NodeNumberValue(value), Minimum = min, Maximum = max };
    private static NodePropertyDefinition GridTracks(string value) => String(value) with
    {
        DiscoveryHint = GridTrackDefinitions.FormatError,
        Pattern = GridTrackDefinitions.Pattern,
        ValidateValue = v => v is NodeStringValue s && GridTrackDefinitions.TryParse(s.Value, out _)
            ? null : GridTrackDefinitions.FormatError
    };
    private const string GridSpanFormat = "Grid span must be an integer from 1 to 128.";
    private const string GridIndexFormat = "Grid integer 0..128 (0 = automatic, 1=first track). Last row of 3x3: gridRow=3, gridColumn=1, gridColumnSpan=3.";
    private static NodePropertyDefinition GridSpan() => Number(1, 1, GridTrackDefinitions.MaxTracks) with
    {
        DiscoveryHint = GridSpanFormat,
        ValidateValue = v => v is NodeNumberValue n && n.Value == Math.Truncate(n.Value)
            ? null : GridSpanFormat
    };
    private static NodePropertyDefinition GridIndex() => Number(0, 0, GridTrackDefinitions.MaxTracks) with
    {
        DiscoveryHint = GridIndexFormat,
        ValidateValue = v => v is NodeNumberValue n && n.Value == Math.Truncate(n.Value)
            ? null : GridIndexFormat
    };
    private static NodePropertyDefinition Length(double value) => Number(value, 0, MaxGeometry);
    private static NodePropertyDefinition Spacing() => Length(0) with { TokenType = TokenType.Spacing };
    private static NodePropertyDefinition String(string value) => new(NodePropertyType.String) { DefaultValue = new NodeStringValue(value), MaxLength = 4096 };
    private static NodePropertyDefinition Boolean(bool value) => new(NodePropertyType.Boolean) { DefaultValue = new NodeBooleanValue(value) };
    private static NodePropertyDefinition Color(NodeColorValue value) =>
        new(NodePropertyType.Color, TokenType: TokenType.Color) { DefaultValue = value };
    private static NodePropertyDefinition Options<T>(T value, params T[] otherValues) where T : struct, Enum =>
        Options(value.ToString(), otherValues.Select(option => option.ToString()).ToArray());
    private static NodePropertyDefinition Options(string value, params string[] otherValues) =>
        new(NodePropertyType.Enum, EnumValues: Array.AsReadOnly<string>([value, .. otherValues]))
        { DefaultValue = new NodeEnumValue(value) };
}

