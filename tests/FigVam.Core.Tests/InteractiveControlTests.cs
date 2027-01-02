using System.Collections.Immutable;
using System.Collections.ObjectModel;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Core.Tests;

public sealed class InteractiveControlTests
{
    private readonly VisualNodeProfile profile = new();

    [Fact]
    public void RegistryContainsAllInteractiveControlsWithSharedStateStyling()
    {
        var kinds = new[]
        {
            "Checkbox", "RadioButton", "Switch", "Select", "ComboBox", "Slider",
            "NumericInput", "ProgressBar", "DatePicker", "TimePicker", "ColorPicker"
        };
        foreach (var kind in kinds)
        {
            var definition = Assert.Single(profile.Kinds, item => item.Kind == kind);
            Assert.True(profile.SupportsDemoValue(kind));
            var initial = definition.Properties.TryGetValue("value", out var valueProperty)
                ? valueProperty.DefaultValue : definition.Properties.GetValueOrDefault("checked")?.DefaultValue;
            Assert.NotNull(initial);
        }

        foreach (var kind in new[] { "Button", "TextInput" })
        {
            Assert.NotNull(profile.GetProperty(kind, "enabled"));
            Assert.NotNull(profile.GetProperty(kind, "invalid"));
            Assert.NotNull(profile.GetProperty(kind, "designState"));
            Assert.Equal(TokenType.Color, profile.GetProperty(kind, "hoverBackgroundColor")!.TokenType);
            Assert.Equal(TokenType.Color, profile.GetProperty(kind, "pressedBackgroundColor")!.TokenType);
        }

        foreach (var kind in kinds.Where(kind => kind != "ProgressBar"))
        {
            Assert.NotNull(profile.GetProperty(kind, "enabled"));
            Assert.NotNull(profile.GetProperty(kind, "invalid"));
            Assert.NotNull(profile.GetProperty(kind, "designState"));
            Assert.Equal(TokenType.Color, profile.GetProperty(kind, "activeColor")!.TokenType);
            Assert.Equal(TokenType.Color, profile.GetProperty(kind, "focusBorderColor")!.TokenType);
            Assert.Equal(TokenType.Color, profile.GetProperty(kind, "invalidBorderColor")!.TokenType);
        }

        Assert.Equal([PreviewEvent.Change, PreviewEvent.Hover, PreviewEvent.Leave, PreviewEvent.ContextMenu, PreviewEvent.Focus],
            Assert.Single(profile.Kinds, k => k.Kind == "Checkbox").PreviewEvents);
        Assert.Equal([PreviewEvent.Change, PreviewEvent.Submit, PreviewEvent.Hover, PreviewEvent.Leave, PreviewEvent.ContextMenu, PreviewEvent.Focus],
            Assert.Single(profile.Kinds, k => k.Kind == "ComboBox").PreviewEvents);
        Assert.Equal([PreviewEvent.Hover, PreviewEvent.Leave, PreviewEvent.ContextMenu],
            Assert.Single(profile.Kinds, k => k.Kind == "Text").PreviewEvents);
        Assert.Equal([PreviewEvent.Hover, PreviewEvent.Leave, PreviewEvent.ContextMenu],
            Assert.Single(profile.Kinds, k => k.Kind == "Icon").PreviewEvents);
        Assert.Empty(Assert.Single(profile.Kinds, k => k.Kind == "ProgressBar").PreviewEvents);
        Assert.Equal("group", Assert.IsType<NodeStringValue>(profile.GetProperty("RadioButton", "group")!.DefaultValue).Value);
        Assert.Equal("Horizontal", Assert.IsType<NodeEnumValue>(profile.GetProperty("Slider", "orientation")!.DefaultValue).Value);
        Assert.Equal("INVALID_PROPERTY_VALUE",
            NodePropertyValidator.Validate(profile, "Select", "options", new NodeStringValue("a=One\na=Duplicate"))!.Code);
    }

    [Fact]
    public void NativeDisabledAppearanceIsOptionalAndTokenized()
    {
        foreach (var kind in new[] { "Button", "TextInput", "Select", "ComboBox", "Checkbox", "RadioButton", "Switch", "Slider", "DatePicker", "TimePicker", "ColorPicker" })
        {
            var opacity = profile.GetProperty(kind, "disabledOpacity")!;
            Assert.Equal(0.55, Assert.IsType<NodeNumberValue>(opacity.DefaultValue).Value);
            Assert.Equal(TokenType.Number, opacity.TokenType);
            Assert.Null(NodePropertyValidator.Validate(profile, kind, "disabledOpacity", new NodeNumberValue(1)));
            Assert.NotNull(NodePropertyValidator.Validate(profile, kind, "disabledOpacity", new NodeNumberValue(1.01)));
            if (kind == "Slider")
                Assert.Null(profile.GetProperty(kind, "focusBorderStyle"));
            else
            {
                var style = profile.GetProperty(kind, "focusBorderStyle")!;
                Assert.Equal(DesignStyleType.BorderStyle, style.StyleType);
                Assert.Null(style.DefaultValue);
                Assert.Null(NodePropertyValidator.Validate(profile, kind, "focusBorderStyle", new NodeStyleValue(Guid.NewGuid())));
            }
        }
        Assert.Null(profile.GetProperty("Frame", "disabledOpacity"));
        // NumericInput owns its state appearance through its component template.
        Assert.Null(profile.GetProperty("NumericInput", "disabledOpacity"));
    }

    [Fact]
    public void NativeTextStateColorsAreOptionalColorTokensOnNativeTextControls()
    {
        foreach (var name in new[] { "hoverTextColor", "pressedTextColor", "focusTextColor" })
        {
            foreach (var kind in new[] { "Button", "TextInput", "Checkbox", "RadioButton", "Switch" })
            {
                var property = profile.GetProperty(kind, name)!;
                Assert.Equal(TokenType.Color, property.TokenType);
                Assert.Null(property.DefaultValue);
                Assert.False(property.Required);
                Assert.Null(NodePropertyValidator.Validate(profile, kind, name, new NodeColorValue(10, 20, 30)));
                Assert.NotNull(NodePropertyValidator.Validate(profile, kind, name, new NodeNumberValue(1)));
            }
            foreach (var kind in new[] { "Frame", "Slider", "NumericInput", "Select", "ProgressBar" })
                Assert.Null(profile.GetProperty(kind, name));
        }
    }

    [Fact]
    public void CombinationValidationProtectsRangesChoicesAndCalendarValues()
    {
        static NodeStructure Node(string kind, params (string Name, NodePropertyValue Value)[] properties) =>
            new(Guid.NewGuid(), kind, [])
            {
                Properties = properties.ToImmutableSortedDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal)
            };

        var badRange = Node("Slider", ("minimum", new NodeNumberValue(10)), ("maximum", new NodeNumberValue(5)));
        var rangeError = VisualNodeProfile.ValidateControlCombination(profile, badRange)!;
        Assert.Equal("maximum", rangeError.Property);

        var badNumber = Node("NumericInput", ("minimum", new NodeNumberValue(0)), ("maximum", new NodeNumberValue(10)),
            ("value", new NodeNumberValue(20)));
        Assert.Equal("value", VisualNodeProfile.ValidateControlCombination(profile, badNumber)!.Property);

        var badSelect = Node("Select", ("options", new NodeStringValue("one=One\ntwo=Two")),
            ("value", new NodeStringValue("three")));
        Assert.Equal("value", VisualNodeProfile.ValidateControlCombination(profile, badSelect)!.Property);

        var badDate = Node("DatePicker", ("value", new NodeStringValue("2026-02-31")));
        Assert.Equal("value", VisualNodeProfile.ValidateControlCombination(profile, badDate)!.Property);

        var goodCombo = Node("ComboBox", ("options", new NodeStringValue("one=One")),
            ("value", new NodeStringValue("custom")), ("allowCustom", new NodeBooleanValue(true)));
        Assert.Null(VisualNodeProfile.ValidateControlCombination(profile, goodCombo));
    }

    [Theory]
    [InlineData("yyyy-MM-dd", "2024-02-29")]
    [InlineData("dd/MM/yyyy", "29/02/2024")]
    [InlineData("MM/dd/yyyy", "02/29/2024")]
    [InlineData("dd.MM.yyyy", "29.02.2024")]
    [InlineData("dd MMM yyyy", "29 Feb 2024")]
    [InlineData("d MMM yyyy", "29 Feb 2024")]
    [InlineData("MMM d, yyyy", "Feb 29, 2024")]
    [InlineData("MMMM d, yyyy", "February 29, 2024")]
    public void DatePickerDisplayFormatsRoundTripWithoutChangingCanonicalValue(string format, string display)
    {
        var owner = new NodeStructure(Guid.NewGuid(), "DatePicker", [])
        {
            Properties = ImmutableSortedDictionary<string, NodePropertyValue>.Empty
                .Add("dateFormat", new NodeEnumValue(format))
                .Add("value", new NodeStringValue("2024-02-29"))
        };
        Assert.Null(NodePropertyValidator.Validate(profile, "DatePicker", "dateFormat", new NodeEnumValue(format)));
        var occurrence = DisclosureControlPartOccurrence.Create(owner, profile, null);
        Assert.Equal("2024-02-29", occurrence.Value);
        Assert.Equal(display, occurrence.DisplayValue);
        Assert.Equal(new ComponentText(display), occurrence.Context()["DisplayValue"]);
        Assert.True(occurrence.TryParseDateInput(display, out var date));
        Assert.Equal(new DateOnly(2024, 2, 29), date);
        Assert.True(occurrence.TryParseDateInput("2024-02-29", out date));
        Assert.Equal(new DateOnly(2024, 2, 29), date);
        Assert.False(occurrence.TryParseDateInput("2024-02-30", out _));
        Assert.Equal("", DisclosureControlPartOccurrence.Create(owner, profile, "").DisplayValue);
        Assert.Equal("incomplete", DisclosureControlPartOccurrence.Create(owner, profile, null,
            draftValue: "incomplete").DisplayValue);
    }

    [Fact]
    public void DatePickerWithoutDisplayFormatOrTriggerRemainsCompatible()
    {
        var owner = new NodeStructure(Guid.NewGuid(), "DatePicker", [])
        {
            Properties = ImmutableSortedDictionary<string, NodePropertyValue>.Empty
                .Add("value", new NodeStringValue("2027-01-08"))
        };
        Assert.Equal("yyyy-MM-dd", Assert.IsType<NodeEnumValue>(
            profile.GetProperty("DatePicker", "dateFormat")!.DefaultValue).Value);
        Assert.NotNull(NodePropertyValidator.Validate(profile, "DatePicker", "dateFormat", new NodeEnumValue("yy")));
        Assert.Equal("2027-01-08", DisclosureControlPartOccurrence.Create(owner, profile, null).DisplayValue);
        var implicitTemplate = DefaultDisclosureTemplate.Create(Guid.NewGuid(), owner, profile);
        Assert.DoesNotContain("Trigger", implicitTemplate.Definition.ControlTemplate!.Roles.Values);
        var editable = DefaultDisclosureTemplate.Create(Guid.NewGuid(), owner, profile, includeDateTrigger: true);
        var trigger = editable.Definition.ControlTemplate!.Roles.Single(role => role.Value == "Trigger").Key;
        var icon = Assert.Single(editable.Nodes.Single(node => node.Id == trigger).ChildIds);
        Assert.Equal("Icon", editable.Nodes.Single(node => node.Id == icon).Kind);
        Assert.Equal(new NodeStringValue("calendar"), editable.Nodes.Single(node => node.Id == icon).Properties["iconName"]);
        Assert.Empty(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.DatePicker,
            editable.Definition, editable.Nodes, editable.Definition.ControlTemplate.Roles));
        Assert.Contains("Click", ControlTemplateContracts.ActionsForRole(ControlTemplateContracts.DatePicker, "Trigger"));
    }

    [Fact]
    public void DemoValueConstraintsRespectOptionsRangesStepsAndScreenVariants()
    {
        var select = new NodeStructure(Guid.NewGuid(), "Select", [])
        {
            Properties = new Dictionary<string, NodePropertyValue>
            {
                ["options"] = new NodeStringValue("one=One\ntwo=Two"),
                ["value"] = new NodeStringValue("one"),
                ["allowEmpty"] = new NodeBooleanValue(false)
            }.ToImmutableSortedDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
        };
        var selectConstraint = VisualNodeProfile.DemoValueConstraint(profile, select)!;
        Assert.IsType<PreviewOptionValue>(PreviewDemoValues.Parse(PreviewValueKind.OptionId, "two", selectConstraint));
        Assert.Throws<InvalidOperationException>(() => PreviewDemoValues.Parse(PreviewValueKind.OptionId, "three", selectConstraint));
        Assert.Throws<InvalidOperationException>(() => PreviewDemoValues.Parse(PreviewValueKind.OptionId, null, selectConstraint));

        var slider = new NodeStructure(Guid.NewGuid(), "Slider", [])
        {
            Properties = new Dictionary<string, NodePropertyValue>
            {
                ["minimum"] = new NodeNumberValue(0),
                ["maximum"] = new NodeNumberValue(10),
                ["step"] = new NodeNumberValue(.5),
                ["value"] = new NodeNumberValue(5)
            }.ToImmutableSortedDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
        };
        var baseConstraint = VisualNodeProfile.DemoValueConstraint(profile, slider)!;
        Assert.Equal(4.5, Assert.IsType<PreviewNumberValue>(
            PreviewDemoValues.Parse(PreviewValueKind.Number, "4.5", baseConstraint)).Value);
        Assert.Throws<InvalidOperationException>(() => PreviewDemoValues.Parse(PreviewValueKind.Number, "4.25", baseConstraint));
        Assert.Throws<InvalidOperationException>(() => PreviewDemoValues.Parse(PreviewValueKind.Number, "11", baseConstraint));

        var variantId = Guid.NewGuid();
        var variantConstraint = VisualNodeProfile.DemoValueConstraint(profile, slider,
            [new(slider.Id, "step", new NodeNumberValue(.25))])!;
        var screen = Guid.NewGuid();
        var definition = new PreviewDefinition([new(screen, [slider.Id])], [new(variantId, screen)], [], [],
            new(screen, variantId, null, TokenTheme.Light, new(320, 240)))
        {
            ValueKinds = new ReadOnlyDictionary<Guid, PreviewValueKind>(
                new Dictionary<Guid, PreviewValueKind> { [slider.Id] = PreviewValueKind.Number }),
            ValueConstraints = new ReadOnlyDictionary<Guid, PreviewValueConstraint>(
                new Dictionary<Guid, PreviewValueConstraint> { [slider.Id] = baseConstraint }),
            VariantValueConstraints = new ReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>>(
                new Dictionary<Guid, IReadOnlyDictionary<Guid, PreviewValueConstraint>>
                {
                    [variantId] = new ReadOnlyDictionary<Guid, PreviewValueConstraint>(
                        new Dictionary<Guid, PreviewValueConstraint> { [slider.Id] = variantConstraint })
                })
        };
        var variantSession = PreviewSession.Start(definition).WithInput(slider.Id, "4.25");
        Assert.Equal("4.25", variantSession.Values[slider.Id]);
        Assert.Throws<InvalidOperationException>(() => variantSession.Select(
            definition.InitialSelection with { VariantId = null }).WithInput(slider.Id, "4.25"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComboBoxDemoValueAllowsEmptySelectionRegardlessOfCustomValues(bool allowCustom)
    {
        var combo = new NodeStructure(Guid.NewGuid(), "ComboBox", [])
        {
            Properties = new Dictionary<string, NodePropertyValue>
            {
                ["options"] = new NodeStringValue("mal=Málaga\nmad=Madrid"),
                ["allowCustom"] = new NodeBooleanValue(allowCustom)
            }.ToImmutableSortedDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
        };
        var constraint = VisualNodeProfile.DemoValueConstraint(profile, combo)!;
        Assert.Equal("", Assert.IsType<PreviewStringValue>(
            PreviewDemoValues.Parse(PreviewValueKind.String, "", constraint)).Value);
        Assert.Equal("mal", Assert.IsType<PreviewStringValue>(
            PreviewDemoValues.Parse(PreviewValueKind.String, "mal", constraint)).Value);
        if (allowCustom)
            Assert.Equal("custom", Assert.IsType<PreviewStringValue>(
                PreviewDemoValues.Parse(PreviewValueKind.String, "custom", constraint)).Value);
        else
            Assert.Throws<InvalidOperationException>(() =>
                PreviewDemoValues.Parse(PreviewValueKind.String, "custom", constraint));
    }

    [Fact]
    public void PreviewSessionKeepsTypedValuesWithoutChangingLegacyStringContract()
    {
        var screen = Guid.NewGuid();
        var text = Guid.NewGuid();
        var number = Guid.NewGuid();
        var boolean = Guid.NewGuid();
        var option = Guid.NewGuid();
        var date = Guid.NewGuid();
        var time = Guid.NewGuid();
        var color = Guid.NewGuid();
        var definition = new PreviewDefinition([new(screen, [text, number, boolean, option, date, time, color])], [], [], [],
            new(screen, null, null, TokenTheme.Light, new(800, 600)))
        {
            ValueKinds = new ReadOnlyDictionary<Guid, PreviewValueKind>(new Dictionary<Guid, PreviewValueKind>
            {
                [text] = PreviewValueKind.String,
                [number] = PreviewValueKind.Number,
                [boolean] = PreviewValueKind.Boolean,
                [option] = PreviewValueKind.OptionId,
                [date] = PreviewValueKind.Date,
                [time] = PreviewValueKind.Time,
                [color] = PreviewValueKind.Color
            })
        };

        var session = PreviewSession.Start(definition)
            .WithInput(text, "hello")
            .WithInput(number, "1.25")
            .WithInput(boolean, "true")
            .WithInput(option, "stable-id")
            .WithInput(date, "2026-11-29")
            .WithInput(time, "17:30")
            .WithInput(color, "#33669980");

        Assert.IsType<PreviewStringValue>(session.TypedValues[text]);
        Assert.Equal(1.25, Assert.IsType<PreviewNumberValue>(session.TypedValues[number]).Value);
        Assert.True(Assert.IsType<PreviewBooleanValue>(session.TypedValues[boolean]).Value);
        Assert.Equal("stable-id", Assert.IsType<PreviewOptionValue>(session.TypedValues[option]).Id);
        Assert.IsType<PreviewDateValue>(session.TypedValues[date]);
        Assert.IsType<PreviewTimeValue>(session.TypedValues[time]);
        Assert.Equal("#33669980", Assert.IsType<PreviewColorValue>(session.TypedValues[color]).Value);
        Assert.Equal("hello", session.Values[text]);
        Assert.Equal("1.25", session.Values[number]);
        Assert.Equal("true", session.Values[boolean]);

        var absent = session.WithInput(option, null);
        Assert.True(absent.TypedValues.ContainsKey(option));
        Assert.Null(absent.TypedValues[option]);
        Assert.Null(absent.Values[option]);
        Assert.Throws<InvalidOperationException>(() => session.WithInput(number, "-"));
        Assert.Throws<InvalidOperationException>(() => session.WithInput(date, "2026-02-31"));
        Assert.Throws<InvalidOperationException>(() => session.WithInput(color, "#336699"));
        Assert.Empty(session.Reset().Values);
    }

    [Fact]
    public void InteractiveControlPropertiesWorkWithComponentParametersVariantsAndIndependentInstances()
    {
        var root = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var parameter = new ComponentParameter(Guid.NewGuid(), "Checked", ComponentParameterType.Bool, new ComponentBool(false));
        var selected = new ComponentVariant(Guid.NewGuid(), "Selected", ComponentVariantKind.Selected, null,
            new Dictionary<Guid, ComponentValue> { [parameter.Id] = new ComponentBool(true) });
        var definition = new ComponentDefinition(Guid.NewGuid(), "Reusable checkbox", "", root, [parameter], [], [selected])
        {
            Bindings = [new(parameter.Id, root, "checked")]
        };
        var document = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])],
            [new(screen, [root, first, second], new(320, 240))],
            [new(root, "Checkbox", []), new(first, "Checkbox", []), new(second, "Checkbox", [])]);
        var model = new ComponentModel(document, [definition],
            [
                new(first, definition.Id, selected.Id, new Dictionary<Guid, ComponentValue>(),
                    new Dictionary<Guid, IReadOnlyList<Guid>>()),
                new(second, definition.Id, null, new Dictionary<Guid, ComponentValue>(),
                    new Dictionary<Guid, IReadOnlyList<Guid>>())
            ], [], []);

        Assert.Empty(ComponentValidator.Validate(model, profile));
        Assert.Equal(new NodeBooleanValue(true),
            ComponentOperations.Resolve(model, first, profile).Nodes.Single().Properties["checked"]);
        Assert.Equal(new NodeBooleanValue(false),
            ComponentOperations.Resolve(model, second, profile).Nodes.Single().Properties["checked"]);
    }

    [Fact]
    public void DemoValuesAreIndependentForDistinctReusableInstanceNodeIds()
    {
        var screen = Guid.NewGuid();
        var firstInstance = Guid.NewGuid();
        var secondInstance = Guid.NewGuid();
        var definition = new PreviewDefinition([new(screen, [firstInstance, secondInstance])], [], [], [],
            new(screen, null, null, TokenTheme.Light, new(320, 240)))
        {
            ValueKinds = new ReadOnlyDictionary<Guid, PreviewValueKind>(new Dictionary<Guid, PreviewValueKind>
            {
                [firstInstance] = PreviewValueKind.Boolean,
                [secondInstance] = PreviewValueKind.Boolean
            })
        };

        var session = PreviewSession.Start(definition)
            .WithInput(firstInstance, "true")
            .WithInput(secondInstance, "false");
        Assert.Equal("true", session.Values[firstInstance]);
        Assert.Equal("false", session.Values[secondInstance]);

        var changed = session.WithInput(secondInstance, "true");
        Assert.Equal("true", changed.Values[firstInstance]);
        Assert.Equal("true", changed.Values[secondInstance]);
    }

    [Fact]
    public void DocumentRejectsMultipleInitiallyCheckedRadiosInTheSameGroup()
    {
        var screen = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        NodeStructure Radio(Guid id, string group) => new(id, "RadioButton", [])
        {
            Properties = new Dictionary<string, NodePropertyValue>
            {
                ["group"] = new NodeStringValue(group),
                ["checked"] = new NodeBooleanValue(true)
            }.ToImmutableSortedDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
        };
        var invalid = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])],
            [new(screen, [first, second], new(320, 240))], [Radio(first, "shipping"), Radio(second, "shipping")]);
        Assert.Contains(DocumentStructureValidator.Validate(invalid, profile),
            error => error.Code == "INVALID_RADIO_GROUP" && (error.ReferenceId == first || error.ReferenceId == second));

        var valid = invalid with { Nodes = [Radio(first, "shipping"), Radio(second, "billing")] };
        Assert.DoesNotContain(DocumentStructureValidator.Validate(valid, profile),
            error => error.Code == "INVALID_RADIO_GROUP");
    }

    [Fact]
    public void RadioGroupSelectionIsExclusiveForProgrammaticDemoChanges()
    {
        var screen = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var other = Guid.NewGuid();
        var definition = new PreviewDefinition([new(screen, [first, second, other])], [], [], [],
            new(screen, null, null, TokenTheme.Light, new(320, 240)))
        {
            ValueKinds = new ReadOnlyDictionary<Guid, PreviewValueKind>(new Dictionary<Guid, PreviewValueKind>
            {
                [first] = PreviewValueKind.Boolean,
                [second] = PreviewValueKind.Boolean,
                [other] = PreviewValueKind.Boolean
            }),
            RadioGroups = new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>
            {
                [first] = "shipping",
                [second] = "shipping",
                [other] = "billing"
            })
        };

        var session = PreviewSession.Start(definition)
            .WithInput(first, "true")
            .WithInput(other, "true")
            .WithInput(second, "true");
        Assert.Equal("false", session.Values[first]);
        Assert.Equal("true", session.Values[second]);
        Assert.Equal("true", session.Values[other]);
    }

    [Fact]
    public void ScenarioValidationRejectsTypedDemoValueMismatchBeforePreview()
    {
        var screen = Guid.NewGuid();
        var slider = Guid.NewGuid();
        DocumentStructure Document(string value) => new(Guid.NewGuid(), [], [new(screen, [slider], new(320, 240))],
            [new(slider, "Slider", [])])
        {
            Scenarios = [new(Guid.NewGuid(), screen, slider, PreviewEvent.Change, [new SetDemoValue(slider, value)])]
        };

        Assert.Contains(DocumentScenarioValidator.Validate(Document("not-a-number"), profile),
            error => error.Code == "INVALID_SCENARIO" && error.ReferenceId == slider);
        Assert.Empty(DocumentScenarioValidator.Validate(Document("5"), profile));
        Assert.Contains(DocumentScenarioValidator.Validate(Document("4.5"), profile),
            error => error.Code == "INVALID_SCENARIO" && error.ReferenceId == slider);
        Assert.Contains(DocumentScenarioValidator.Validate(Document("101"), profile),
            error => error.Code == "INVALID_SCENARIO" && error.ReferenceId == slider);
    }

    [Fact]
    public void SetDemoValueUsesTheTypedTargetKindAndResetRestoresInitialState()
    {
        var screen = Guid.NewGuid();
        var checkbox = Guid.NewGuid();
        var scenario = new PreviewScenario(Guid.NewGuid(), screen, checkbox, PreviewEvent.Change,
            [new SetDemoValue(checkbox, "true")]);
        var definition = new PreviewDefinition([new(screen, [checkbox])], [], [], [scenario],
            new(screen, null, null, TokenTheme.Light, new(320, 240)))
        {
            ValueKinds = new ReadOnlyDictionary<Guid, PreviewValueKind>(
                new Dictionary<Guid, PreviewValueKind> { [checkbox] = PreviewValueKind.Checkbox })
        };

        var changed = PreviewSession.Start(definition).Trigger(checkbox, PreviewEvent.Change);
        Assert.True(Assert.IsType<PreviewCheckboxValue>(changed.TypedValues[checkbox]).Value);
        Assert.Equal("true", changed.Values[checkbox]);

        var mixed = changed.WithInput(checkbox, "indeterminate");
        Assert.Null(Assert.IsType<PreviewCheckboxValue>(mixed.TypedValues[checkbox]).Value);
        Assert.Equal("indeterminate", mixed.Values[checkbox]);
        var absent = mixed.WithInput(checkbox, null);
        Assert.Null(absent.TypedValues[checkbox]);
        Assert.Null(absent.Values[checkbox]);
        Assert.Empty(changed.Reset().Values);
    }
}
