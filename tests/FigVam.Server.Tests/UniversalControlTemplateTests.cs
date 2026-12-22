using System.Collections.Immutable;
using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class UniversalControlTemplateTests
{
    [Theory]
    [InlineData("Checkbox", "CheckMark")]
    [InlineData("RadioButton", "SelectionMark")]
    [InlineData("Switch", "Thumb")]
    public void ToggleContractsDistinguishFunctionalAndVisualRoles(string kind, string visual)
    {
        var contract = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == kind);
        Assert.Equal("ClickSurface", contract.PrimaryVisualRole);
        Assert.True(contract.Parts.Single(p => p.Name == "ClickSurface").IsFunctional);
        Assert.False(contract.Parts.Single(p => p.Name == visual).IsFunctional);
        Assert.Empty(ControlTemplateContracts.ActionsForRole(contract, visual));
        Assert.Contains("Change", ControlTemplateContracts.ActionsForRole(contract, "ClickSurface"));
        Assert.DoesNotContain("Change", ControlTemplateContracts.ActionsForRole(ControlTemplateContracts.Button, "ClickSurface"));
        var profile = new VisualNodeProfile();
        var owner = new NodeStructure(Guid.NewGuid(), kind, []);
        var occurrence = TogglePartOccurrence.Create(owner, profile, "true");
        Assert.True(occurrence.Checked);
        Assert.Equal(ControlVisualState.Selected | ControlVisualState.Hover, occurrence.ResolveState(ControlVisualState.Hover));
        Assert.Equal(ControlVisualState.Selected | ControlVisualState.Disabled,
            (occurrence with { Enabled = false }).ResolveState(ControlVisualState.Hover));
        var standard = DefaultToggleTemplate.Create(Guid.NewGuid(), owner, profile);
        Assert.Empty(ControlTemplateContracts.ValidateAssignment(contract, standard.Definition, standard.Configuration.Full.Assignment));
        Assert.Empty(ControlTemplateContracts.ValidateRoles(contract, standard.Definition, standard.Nodes, standard.Definition.ControlTemplate!.Roles));
    }

    [Theory]
    [InlineData("Checkbox")]
    [InlineData("RadioButton")]
    [InlineData("Switch")]
    [InlineData("TextInput")]
    [InlineData("Slider")]
    [InlineData("ProgressBar")]
    public void EditableDefaultTemplatesHaveDistinctIdsAndPassDocumentValidation(string kind)
    {
        var screen = Guid.NewGuid(); var owner = Guid.NewGuid(); var component = Guid.NewGuid();
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])], [new(screen, [], new(800, 600))], []);
        doc = DocumentStructureEditor.AddNode(doc, screen, owner, kind);
        var profile = new VisualNodeProfile();
        doc = kind == "TextInput" ? DefaultTextInputTemplate.CreateEditableCopy(doc, owner, component, profile) :
            ControlTemplateContracts.IsRange(kind) ? DefaultRangeTemplate.CreateEditableCopy(doc, owner, component, profile) :
            DefaultToggleTemplate.CreateEditableCopy(doc, owner, component, profile);
        var definition = Assert.Single(doc.ComponentDefinitions);
        var ids = definition.Parameters.Select(p => p.Id).Concat(definition.Variants.Select(v => v.Id)).Append(definition.Id).Append(definition.RootNodeId).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Empty(DocumentStructureValidator.Validate(doc, profile));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 0.5)]
    [InlineData(10, 1)]
    public void RangeTemplatesShareContinuousGeometry(double value, double fraction)
    {
        foreach (var kind in new[] { "Slider", "ProgressBar" })
        {
            var slider = kind == "Slider";
            var screen = Guid.NewGuid(); var library = Guid.NewGuid(); var owner = Guid.NewGuid();
            var root = Guid.NewGuid(); var track = Guid.NewGuid(); var fill = Guid.NewGuid();
            var thumb = Guid.NewGuid(); var label = Guid.NewGuid(); var component = Guid.NewGuid();
            NodeStructure Node(Guid id, string type, Guid[] children, params (string Key, NodePropertyValue Value)[] props) =>
                new(id, type, children) { Properties = props.ToImmutableSortedDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) };
            NodeNumberValue N(double n) => new(n);
            var roles = new Dictionary<Guid, string> { [track] = "Track", [fill] = slider ? "FilledTrack" : "Indicator", [label] = "ValueLabel" };
            if (slider) { roles[root] = "SliderSurface"; roles[thumb] = "Thumb"; }
            var bindings = new List<NormalizedGeometryBinding> { new("NormalizedValue", fill, track, NormalizedGeometryOperation.Fill, NormalizedGeometryAxis.Horizontal) };
            if (slider) bindings.Add(new("NormalizedValue", thumb, track, NormalizedGeometryOperation.Position, NormalizedGeometryAxis.Horizontal));
            var definition = new ComponentDefinition(component, kind, "", root, [], [], [])
            {
                ControlTemplate = new(kind, roles) { GeometryBindings = bindings, TextBindings = [new("NormalizedValue", label, RangeTextFormat.Percent)] }
            };
            var configuration = new ControlTemplateConfiguration(new(new(component, new Dictionary<Guid, string>(), []),
                new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>());
            var nodes = new List<NodeStructure>
            {
                Node(owner, kind, [], ("x", N(30)), ("y", N(20)), ("width", N(240)), ("height", N(40)),
                    ("minimum", N(0)), ("maximum", N(10)), ("value", N(0))) with { ControlTemplate = configuration },
                Node(root, "Frame", slider ? [track, fill, thumb, label] : [track, fill, label],
                    ("width", N(240)), ("height", N(40)), ("layout", new NodeEnumValue("Free"))),
                Node(track, "Frame", [], ("x", N(20)), ("y", N(15)), ("width", N(200)), ("height", N(8))),
                Node(fill, "Frame", [], ("x", N(20)), ("y", N(15)), ("width", N(20)), ("height", N(8))),
                Node(label, "Text", [], ("x", N(0)), ("y", N(0)), ("width", N(100)), ("height", N(14)))
            };
            if (slider) nodes.Add(Node(thumb, "Ellipse", [], ("x", N(20)), ("y", N(10)), ("width", N(20)), ("height", N(20))));
            var document = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [owner], new(400, 200)), new(library, [root], new(400, 200))], nodes)
            { ComponentDefinitions = [definition] };
            var profile = new VisualNodeProfile();
            var diagnostics = new List<LayoutDiagnostic>();
            var projected = PreviewTreeProjection.Expand(document, screen, profile, null, TokenTheme.Light, diagnostics,
                new PreviewProjectionOptions {
            NumericValues = new Dictionary<Guid, double> { [owner] = value }
        });
            Assert.Empty(diagnostics);
            var geometry = projected.Nodes.Where(n => n.RangeGeometry is not null).ToArray();
            Assert.Equal(slider ? 2 : 1, geometry.Length);
            var layout = DocumentScreenLayout.Calculate(projected, screen, profile, projectControls: false);
            Assert.Empty(layout.Diagnostics);
            var boxes = layout.Boxes.ToDictionary(b => b.ObjectId, b => b.Bounds);
            var filled = geometry.Single(n => n.RangeGeometry!.Operation == NormalizedGeometryOperation.Fill);
            var reference = boxes[filled.RangeGeometry!.ReferenceId];
            var inset = slider ? 10d : 0d;
            Assert.Equal(reference.X + inset, boxes[filled.Id].X, 6);
            Assert.Equal((reference.Width - 2 * inset) * fraction, boxes[filled.Id].Width, 6);
            if (slider)
            {
                var positioned = geometry.Single(n => n.RangeGeometry!.Operation == NormalizedGeometryOperation.Position);
                Assert.Equal(reference.X + inset + (reference.Width - 2 * inset) * fraction,
                    boxes[positioned.Id].X + boxes[positioned.Id].Width / 2, 6);
                Assert.Equal(fraction, projected.Nodes.Single(n => n.RangePart is not null).RangePart!.NormalizedValue, 6);
            }
            else Assert.DoesNotContain(projected.Nodes, n => n.RangePart is not null);
            Assert.Contains(projected.Nodes, n => n.Kind == "Text" && n.Properties.GetValueOrDefault("text") is NodeStringValue s &&
                s.Value == NormalizedGeometry.Format(fraction, RangeTextFormat.Percent));
            Assert.Equal(new NodeNumberValue(0), document.Nodes.Single(n => n.Id == owner).Properties["value"]);
        }
    }

    [Fact]
    public void RangeGeometryDegenerateAndVerticalIntervalsStayFinite()
    {
        Assert.Equal(0d, RangePartOccurrence.Normalize(1, 1, 1));
        Assert.Equal(0d, RangePartOccurrence.Normalize(double.NaN, 0, 10));
        Assert.Equal(1d, RangePartOccurrence.Normalize(11, 0, 10));
        var track = new LayoutRect(0, 10, 8, 100);
        var thumb = new LayoutRect(0, 0, 20, 20);
        var fill = new LayoutRect(0, 0, 8, 1);
        Assert.Equal(new LayoutRect(0, 60, 8, 40),
            NormalizedGeometry.Apply(fill, track, thumb, 0.5, NormalizedGeometryOperation.Fill, true));
        Assert.Equal(0d, NormalizedGeometry.Interval(new(0, 0, 2, 2), thumb, false).Length);
        Assert.Equal("50%", NormalizedGeometry.Format(0.5, RangeTextFormat.Percent));
    }

    [Fact]
    public void PasswordContextNeverExposesCurrentValue()
    {
        var profile = new VisualNodeProfile();
        var input = new NodeStructure(Guid.NewGuid(), "TextInput", []) { Properties =
            ImmutableSortedDictionary<string, NodePropertyValue>.Empty.Add("inputType", new NodeEnumValue("Password")) };
        var occurrence = TextInputPartOccurrence.Create(input, profile, "temporary-secret");
        Assert.Equal("", ((ComponentText)occurrence.Context()["Value"]).Value);
        Assert.Equal(new ComponentBool(true), occurrence.Context()["HasValue"]);
        Assert.Equal(new string('•', "temporary-secret".Length), occurrence.Value);
        Assert.Equal(ControlVisualState.HasValue | ControlVisualState.Focused, occurrence.ResolveState(ControlVisualState.Focused));
        Assert.DoesNotContain("temporary-secret", System.Text.Json.JsonSerializer.Serialize(occurrence));
    }

    [Fact]
    public void FullTemplateRequiresOnlyOneEditorAndAllowsArbitraryButtonShapes()
    {
        var root = Guid.NewGuid(); var field = Guid.NewGuid(); var up = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Stepper", "", root, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [field, up]), new(field, "TextInput", []), new(up, "Ellipse", [])];
        var roles = new Dictionary<Guid, string> { [field] = "ValueEditor", [up] = "Increment" };
        Assert.Empty(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles));
        roles.Remove(up);
        Assert.Empty(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles));
        roles.Clear();
        Assert.Contains(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles),
            d => d.Code == "INVALID_CONTROL_PART_COUNT");
        roles[up] = "ValueEditor";
        Assert.Contains(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles),
            d => d.Code == "INVALID_CONTROL_PART_KIND");
        roles[field] = "ValueEditor";
        Assert.Contains(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition, nodes, roles),
            d => d.Code == "INVALID_CONTROL_PART_COUNT");
    }

    [Fact]
    public void DecorativeRolesMayNestButFunctionalRolesMayNot()
    {
        var root = Guid.NewGuid(); var surface = Guid.NewGuid(); var indicator = Guid.NewGuid(); var mark = Guid.NewGuid();
        var contract = new ControlTemplateContract("Example",
            [new("Surface", 1, 1, []), new("Indicator", 0, 1, []) { IsFunctional = false },
             new("Mark", 0, 1, []) { IsFunctional = false }, new("Other", 0, 1, [])],
            new Dictionary<string, ComponentParameterType>(), ControlVisualState.Hover);
        var definition = new ComponentDefinition(Guid.NewGuid(), "Example", "", root, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [surface]), new(surface, "Frame", [indicator]),
            new(indicator, "Frame", [mark]), new(mark, "Ellipse", [])];
        var roles = new Dictionary<Guid, string> { [surface] = "Surface", [indicator] = "Indicator", [mark] = "Mark" };
        Assert.Empty(ControlTemplateContracts.ValidateRoles(contract, definition, nodes, roles));
        roles[mark] = "Other";
        Assert.Contains(ControlTemplateContracts.ValidateRoles(contract, definition, nodes, roles), d => d.Code == "NESTED_CONTROL_PART");
    }

    [Fact]
    public void NestedVisualRolesInheritStateWithoutOverwritingIndependentFunctionalParts()
    {
        var root = Guid.NewGuid(); var field = Guid.NewGuid(); var decoration = Guid.NewGuid(); var parameter = Guid.NewGuid();
        var hovered = Guid.NewGuid(); var replacementId = Guid.NewGuid(); var replacementRoot = Guid.NewGuid();
        var contract = new ControlTemplateContract("Example",
            [new("Container", 1, 1, []) { IsFunctional = false }, new("Editor", 1, 1, []),
             new("Mark", 0, 1, []) { IsFunctional = false }], new Dictionary<string, ComponentParameterType>(), ControlVisualState.Hover);
        var definition = new ComponentDefinition(Guid.NewGuid(), "Example", "", root,
            [new(parameter, "Opacity", ComponentParameterType.Number, new ComponentNumber(1))], [],
            [new(hovered, "Hover", ComponentVariantKind.Hover, null,
                new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentNumber(0.5) })])
        { Bindings = [new(parameter, field, "opacity"), new(parameter, decoration, "opacity"), new(parameter, root, "opacity")] };
        var replacement = new ComponentDefinition(replacementId, "Replacement", "", replacementRoot, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [field]), new(field, "Frame", [decoration]),
            new(decoration, "Ellipse", []), new(replacementRoot, "Frame", [])];
        var document = new DocumentStructure(Guid.NewGuid(), [], [], nodes);
        var model = new ComponentModel(document, [definition, replacement], [], [], []);
        var assignment = new ControlTemplateAssignment(definition.Id, new Dictionary<Guid, string>(), [new(ControlVisualState.Hover, hovered)]);
        var roles = new Dictionary<Guid, string> { [root] = "Container", [field] = "Editor", [decoration] = "Mark" };
        var states = new Dictionary<string, ControlVisualState> { ["Editor"] = ControlVisualState.Hover };
        var context = new Dictionary<string, ComponentValue>();
        var profile = new VisualNodeProfile();
        foreach (var order in new[] { roles, roles.Reverse().ToDictionary(p => p.Key, p => p.Value) })
        {
            var result = ControlTemplateCompositionResolver.Resolve(model, contract,
                new(new(assignment, order), new Dictionary<string, ControlTemplateSource>()),
                context, ControlVisualState.Default, states, profile);
            Assert.Equal(new NodeNumberValue(1), result.Full.Nodes.Single(n => n.Id == root).Properties["opacity"]);
            Assert.Equal(new NodeNumberValue(0.5), result.Full.Nodes.Single(n => n.Id == field).Properties["opacity"]);
            Assert.Equal(new NodeNumberValue(0.5), result.Full.Nodes.Single(n => n.Id == decoration).Properties["opacity"]);
        }
        var part = new ControlTemplateSource(new(replacementId, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, string> { [replacementRoot] = "Container" });
        Assert.Throws<InvalidOperationException>(() => ControlTemplateCompositionResolver.Resolve(model, contract,
            new(new(assignment, roles), new Dictionary<string, ControlTemplateSource> { ["Container"] = part }),
            context, ControlVisualState.Default, states, profile));
        Assert.Throws<InvalidOperationException>(() => ControlTemplateCompositionResolver.Resolve(model, contract,
            new(new(assignment, roles), new Dictionary<string, ControlTemplateSource>()),
            context, ControlVisualState.Default, new Dictionary<string, ControlVisualState> { ["Mark"] = ControlVisualState.Hover }, profile));
    }

    [Fact]
    public void PartTemplateDoesNotRequireOtherRoles()
    {
        var root = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Round button", "", root, [], [], []);
        Assert.Empty(ControlTemplateContracts.ValidateRoles(ControlTemplateContracts.NumericInput, definition,
            [new(root, "Ellipse", [])], new Dictionary<Guid, string> { [root] = "Increment" }, "Increment"));
    }

    [Fact]
    public void NumericContextAndPartStatesAreIndependent()
    {
        var context = NumericInputTemplateContext.Create(10, 0, 10, 1, "", true, false);
        Assert.Equal(new ComponentBool(false), context["CanIncrement"]);
        Assert.Equal(new ComponentBool(true), context["CanDecrement"]);
        Assert.True(NumericInputTemplateContext.PartState("Increment", ControlVisualState.Hover, 10, 0, 10, true, false)
            .HasFlag(ControlVisualState.Disabled));
        Assert.Equal(ControlVisualState.Hover,
            NumericInputTemplateContext.PartState("Decrement", ControlVisualState.Hover, 10, 0, 10, true, false));
        Assert.Equal(ControlVisualState.Invalid,
            NumericInputTemplateContext.PartState("ValueEditor", ControlVisualState.Default, 5, 0, 10, true, true));
    }

    [Fact]
    public void InvalidFallbackSurvivesFocusAndDisabledWins()
    {
        var normal = Guid.NewGuid(); var invalid = Guid.NewGuid(); var disabled = Guid.NewGuid(); var focus = Guid.NewGuid();
        var assignment = new ControlTemplateAssignment(Guid.NewGuid(), new Dictionary<Guid, string>(),
            [new(ControlVisualState.Default, normal), new(ControlVisualState.Invalid, invalid),
             new(ControlVisualState.Disabled, disabled), new(ControlVisualState.Focused, focus)]);
        Assert.Equal(invalid, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Invalid | ControlVisualState.Focused));
        Assert.Equal(disabled, ControlTemplateResolver.SelectVariant(assignment, ControlVisualState.Invalid | ControlVisualState.Disabled));
    }

    [Fact]
    public void ContextAndStateContractsAreControlSpecific()
    {
        var parameter = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Template", "", Guid.NewGuid(),
            [new(parameter, "Value", ComponentParameterType.Text, new ComponentText(""))], [], []);
        var assignment = new ControlTemplateAssignment(definition.Id, new Dictionary<Guid, string> { [parameter] = "Value" },
            [new(ControlVisualState.Selected, Guid.NewGuid())]);
        var errors = ControlTemplateContracts.ValidateAssignment(ControlTemplateContracts.NumericInput, definition, assignment);
        Assert.Contains(errors, e => e.Code == "INVALID_CONTROL_TEMPLATE_CONTEXT");
        Assert.Contains(errors, e => e.Code == "INVALID_CONTROL_TEMPLATE_STATE");
    }

    [Fact]
    public void StepAvailabilityUsesTheExistingPreviewNumberContract()
    {
        Assert.Null(NumericInputTemplateContext.TryStep(9, 0, 10, 3, 1));
        Assert.Equal(6d, NumericInputTemplateContext.TryStep(9, 0, 10, 3, -1));
        Assert.Equal(0.3d, NumericInputTemplateContext.TryStep(0.2, 0, 0.3, 0.1, 1));
        Assert.Equal(new ComponentBool(false), NumericInputTemplateContext.Create(9, 0, 10, 3, "", true, false)["CanIncrement"]);
    }

    [Fact]
    public void CompositionResolvesIndependentPartVariantsAndReplacementWithoutCopyingDocument()
    {
        var root = Guid.NewGuid(); var field = Guid.NewGuid(); var up = Guid.NewGuid(); var down = Guid.NewGuid();
        var replacementRoot = Guid.NewGuid(); var parameter = Guid.NewGuid(); var disabled = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Stepper", "", root,
            [new(parameter, "Opacity", ComponentParameterType.Number, new ComponentNumber(1))], [],
            [new(disabled, "Disabled", ComponentVariantKind.Disabled, null,
                new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentNumber(0.5) })])
            { Bindings = [new(parameter, up, "opacity"), new(parameter, down, "opacity")] };
        var replacement = new ComponentDefinition(Guid.NewGuid(), "Round", "", replacementRoot, [], [], []);
        NodeStructure[] nodes = [new(root, "Frame", [field, up, down]), new(field, "TextInput", []),
            new(up, "Ellipse", []), new(down, "Ellipse", []), new(replacementRoot, "Ellipse", [])];
        var document = new DocumentStructure(Guid.NewGuid(), [], [], nodes);
        var model = new ComponentModel(document, [definition, replacement], [], [], []);
        var full = new ControlTemplateSource(new(definition.Id, new Dictionary<Guid, string>(), [new(ControlVisualState.Disabled, disabled)]),
            new Dictionary<Guid, string> { [field] = "ValueEditor", [up] = "Increment", [down] = "Decrement" });
        var part = new ControlTemplateSource(new(replacement.Id, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, string> { [replacementRoot] = "Decrement" });
        var context = NumericInputTemplateContext.Create(10, 0, 10, 1, "", true, false);
        var states = new Dictionary<string, ControlVisualState> { ["Increment"] = ControlVisualState.Disabled };
        var resolved = ControlTemplateCompositionResolver.Resolve(model, ControlTemplateContracts.NumericInput,
            new(full, new Dictionary<string, ControlTemplateSource>()), context, ControlVisualState.Default, states, new VisualNodeProfile());
        Assert.Equal(new NodeNumberValue(0.5), resolved.Full.Nodes.Single(n => n.Id == up).Properties["opacity"]);
        Assert.Equal(new NodeNumberValue(1), resolved.Full.Nodes.Single(n => n.Id == down).Properties["opacity"]);
        var replaced = ControlTemplateCompositionResolver.Resolve(model, ControlTemplateContracts.NumericInput,
            new(full, new Dictionary<string, ControlTemplateSource> { ["Decrement"] = part }), context,
            ControlVisualState.Default, states, new VisualNodeProfile());
        var decrement = replaced.Parts.Single(p => p.Role == "Decrement");
        Assert.Equal(down, decrement.PlacementNodeId);
        Assert.Equal(replacementRoot, decrement.RoleNodeId);
        Assert.Equal(replacement.Id, decrement.Replacement!.DefinitionId);
        Assert.Empty(nodes.Single(n => n.Id == up).Properties);
        Assert.Empty(model.Instances);
    }

    [Theory]
    [InlineData("Select")]
    [InlineData("ComboBox")]
    [InlineData("DatePicker")]
    [InlineData("TimePicker")]
    [InlineData("ColorPicker")]
    public void DisclosureDefaultTemplatesAreEditableAndPassDocumentValidation(string kind)
    {
        var screen = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var page = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [], new(960, 720))], []);
        document = DocumentStructureEditor.AddNode(document, screen, owner, kind);
        var profile = new VisualNodeProfile();
        var copy = DefaultDisclosureTemplate.CreateEditableCopy(document, owner, Guid.NewGuid(), profile);
        var definition = Assert.Single(copy.ComponentDefinitions);
        var contract = ControlTemplateContracts.FullControls.Single(item => item.ControlKind == kind);

        Assert.Empty(ControlTemplateContracts.ValidateAssignment(contract, definition,
            definition.ControlTemplate is null ? throw new InvalidOperationException("Missing template contract.") :
                copy.Nodes.Single(node => node.Id == owner).ControlTemplate!.Full.Assignment));
        Assert.Empty(ControlTemplateContracts.ValidateRoles(contract, definition,
            copy.Nodes.Where(node => definition.RootNodeId == node.Id || definition.Id == node.Id ||
                node.TemplateVisual).ToArray(), definition.ControlTemplate!.Roles));
        Assert.Empty(DocumentStructureValidator.Validate(copy, profile));
    }

    [Theory]
    [InlineData("Select")]
    [InlineData("ComboBox")]
    [InlineData("DatePicker")]
    [InlineData("TimePicker")]
    [InlineData("ColorPicker")]
    public void StandardDisclosurePopupHasAnOpaqueSurfaceInBothThemes(string kind)
    {
        var owner = new NodeStructure(Guid.NewGuid(), kind, []);
        var profile = new VisualNodeProfile();
        foreach (var theme in new[] { TokenTheme.Light, TokenTheme.Dark })
        {
            var template = DefaultDisclosureTemplate.Create(Guid.NewGuid(), owner, profile, theme);
            var role = kind == "DatePicker" ? "CalendarPopup" : "Popup";
            var id = template.Definition.ControlTemplate!.Roles.Single(item => item.Value == role).Key;
            var popup = template.Nodes.Single(node => node.Id == id);
            Assert.Equal(255, (int)Assert.IsType<NodeColorValue>(popup.Properties["backgroundColor"]).Alpha);
            Assert.True(Assert.IsType<NodeNumberValue>(popup.Properties["paddingTop"]).Value > 0);
            Assert.Equal("ScrollVertical", Assert.IsType<NodeEnumValue>(popup.Properties["overflow"]).Value);
        }
    }

    [Theory]
    [InlineData("Select")]
    [InlineData("ComboBox")]
    public void StandardListPopupHasContentHeight(string kind)
    {
        var template = DefaultDisclosureTemplate.Create(Guid.NewGuid(), new NodeStructure(Guid.NewGuid(), kind, []), new VisualNodeProfile());
        var id = template.Definition.ControlTemplate!.Roles.Single(r => r.Value == "Popup").Key;
        Assert.Equal("Content", Assert.IsType<NodeEnumValue>(template.Nodes.Single(n => n.Id == id).Properties["heightMode"]).Value);
    }

    [Fact]
    public void ColorTemplateUsesGridFillAndIndependentActionArea()
    {
        var template = DefaultDisclosureTemplate.Create(Guid.NewGuid(), new NodeStructure(Guid.NewGuid(), "ColorPicker", []), new VisualNodeProfile());
        var roles = template.Definition.ControlTemplate!.Roles;
        NodeStructure Role(string role) => template.Nodes.Single(n => n.Id == roles.Single(r => r.Value == role).Key);
        Assert.Equal("Fill", Assert.IsType<NodeEnumValue>(Role("PresetSwatch").Properties["widthMode"]).Value);
        var content = template.Nodes.Single(n => n.Name == "ColorContent");
        var actions = template.Nodes.Single(n => n.Name == "ColorActions");
        Assert.Equal("ScrollVertical", Assert.IsType<NodeEnumValue>(content.Properties["overflow"]).Value);
        Assert.Contains(Role("Apply").Id, actions.ChildIds);
        Assert.Contains(Role("Cancel").Id, actions.ChildIds);
        Assert.Contains(content.Id, Role("Popup").ChildIds);
        Assert.Contains(actions.Id, Role("Popup").ChildIds);
    }

    [Fact]
    public void SelectTemplateAllocatesOneRegionForBothLabels()
    {
        var owner = new NodeStructure(Guid.NewGuid(), "Select", []);
        var template = DefaultDisclosureTemplate.Create(Guid.NewGuid(), owner, new VisualNodeProfile());
        var roles = template.Definition.ControlTemplate!.Roles;
        NodeStructure Role(string role) => template.Nodes.Single(node => node.Id == roles.Single(item => item.Value == role).Key);
        var value = Role("Value");
        var placeholder = Role("Placeholder");
        var trigger = Role("Trigger");
        var container = Assert.Single(template.Nodes, node => node.ChildIds.Contains(value.Id));
        Assert.Contains(placeholder.Id, container.ChildIds);
        Assert.Contains(container.Id, trigger.ChildIds);
        Assert.Contains(Role("Chevron").Id, trigger.ChildIds);
        foreach (var label in new[] { value, placeholder })
        {
            Assert.Equal("Fill", Assert.IsType<NodeEnumValue>(label.Properties["widthMode"]).Value);
            Assert.Equal("Center", Assert.IsType<NodeEnumValue>(label.Properties["verticalConstraint"]).Value);
            Assert.False(Assert.IsType<NodeBooleanValue>(label.Properties["wrap"]).Value);
        }
    }

}
