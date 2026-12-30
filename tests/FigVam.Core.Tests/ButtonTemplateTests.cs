using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

namespace FigVam.Core.Tests;

public sealed class ButtonTemplateTests
{
    private static readonly VisualNodeProfile Profile = new();

    [Fact]
    public void SharedTemplateReplacesFallbackAndPreservesContentAcrossAssignments()
    {
        var icon = new NodeStructure(Guid.NewGuid(), "Icon", []);
        var text = new NodeStructure(Guid.NewGuid(), "Text", []);
        var first = new NodeStructure(Guid.NewGuid(), "Button", [icon.Id]);
        var second = new NodeStructure(Guid.NewGuid(), "Button", [text.Id]);
        var screen = new ScreenStructure(Guid.NewGuid(), [first.Id, second.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [first, second, icon, text]);
        var definitionId = Guid.NewGuid();
        doc = DefaultButtonTemplate.CreateEditableCopy(doc, first.Id, definitionId, Profile);
        var config = doc.Nodes.Single(n => n.Id == first.Id).ControlTemplate!;
        doc = doc with { Nodes = doc.Nodes.Select(n => n.Id == second.Id ? n with { ControlTemplate = config } : n).ToArray() };
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));

        DocumentStructure Expand(DocumentStructure source)
        {
            var diagnostics = new List<LayoutDiagnostic>();
            var result = PreviewTreeProjection.Expand(source, screen.Id, Profile, null, TokenTheme.Light, diagnostics);
            Assert.Empty(diagnostics);
            return result;
        }

        var projection = Expand(doc);
        var root1 = projection.Nodes.Single(n => n.Id == first.Id);
        var root2 = projection.Nodes.Single(n => n.Id == second.Id);
        Assert.NotEqual(root1.Id, root2.Id);
        Assert.False(root1.TemplateVisual);
        Assert.Equal(new[] { icon.Id }, root1.ChildIds);
        Assert.Equal(new[] { text.Id }, root2.ChildIds);
        Assert.False(projection.Nodes.Single(n => n.Id == icon.Id).TemplateVisual);
        Assert.Equal(new[] { icon.Id }, doc.Nodes.Single(n => n.Id == first.Id).ChildIds);
        var incompatible = doc with { ComponentDefinitions = doc.ComponentDefinitions.Select(d => d.Id == definitionId ? d with { Slots = [] } : d).ToArray() };
        Assert.Contains(DocumentStructureValidator.Validate(incompatible, Profile), e => e.Code == "INVALID_CONTROL_TEMPLATE");

        doc = DefaultButtonTemplate.CreateEditableCopy(doc, first.Id, Guid.NewGuid(), Profile);
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        projection = Expand(doc);
        Assert.Equal(new[] { icon.Id }, projection.Nodes.Single(n => n.Id == first.Id).ChildIds);
        doc = doc with { Nodes = doc.Nodes.Select(n => n.Id == first.Id ? n with { ControlTemplate = null } : n).ToArray() };
        Assert.Equal(new[] { icon.Id }, Expand(doc).Nodes.Single(n => n.Id == first.Id).ChildIds);
    }

    [Fact]
    public void GeneralSemanticSlotsGroupOwnedChildrenByNameNotDefinitionIds()
    {
        var leading = new NodeStructure(Guid.NewGuid(), "Icon", []);
        leading = leading with { Properties = leading.Properties.SetItem("controlSlot", new NodeStringValue("Leading")) };
        var body = new NodeStructure(Guid.NewGuid(), "Text", []);
        var owner = new NodeStructure(Guid.NewGuid(), "FutureControl", [leading.Id, body.Id]);
        var contract = new ControlTemplateContract("FutureControl", [], new Dictionary<string, ComponentParameterType>(), ControlVisualState.Default)
        {
            ContentSlots = [new("Leading", 0, 1), new("Content", 0, 1)]
        };
        var left = Guid.NewGuid(); var right = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Future", "", Guid.NewGuid(), [],
            [new(Guid.NewGuid(), "Leading", left), new(Guid.NewGuid(), "Content", right)], []);
        var nodes = new[] { leading, body }.ToDictionary(n => n.Id);
        var supplied = ControlTemplateDocument.ResolveContent(contract, definition, owner, id => nodes[id]);
        Assert.Equal(new[] { leading.Id }, supplied[left]);
        Assert.Equal(new[] { body.Id }, supplied[right]);
        var otherLeft = Guid.NewGuid(); var otherRight = Guid.NewGuid();
        var second = definition with { Id = Guid.NewGuid(),
            Slots = [new(Guid.NewGuid(), "Content", otherRight), new(Guid.NewGuid(), "Leading", otherLeft)] };
        supplied = ControlTemplateDocument.ResolveContent(contract, second, owner, id => nodes[id]);
        Assert.Equal(new[] { leading.Id }, supplied[otherLeft]);
        Assert.Equal(new[] { body.Id }, supplied[otherRight]);
        Assert.Throws<InvalidOperationException>(() => ControlTemplateDocument.ResolveContent(contract,
            second with { Slots = [second.Slots[0]] }, owner, id => nodes[id]));
    }

    [Fact]
    public void CustomFrameSlotReplacesOnlyItsFallbackAndReflectsSharedEdits()
    {
        var icon = new NodeStructure(Guid.NewGuid(), "Icon", []);
        var label = new NodeStructure(Guid.NewGuid(), "Text", []);
        var fallback = new NodeStructure(Guid.NewGuid(), "Text", []);
        var decoration = new NodeStructure(Guid.NewGuid(), "Ellipse", []);
        var slot = new NodeStructure(Guid.NewGuid(), "Frame", [fallback.Id]);
        var root = new NodeStructure(Guid.NewGuid(), "Frame", [decoration.Id, slot.Id]);
        var definition = new ComponentDefinition(Guid.NewGuid(), "Custom", "", root.Id, [],
            [new(Guid.NewGuid(), "Content", slot.Id)], [])
            { ControlTemplate = new("Button", new Dictionary<Guid, string> { [root.Id] = "ClickSurface" }) };
        var config = new ControlTemplateConfiguration(new(new(definition.Id, new Dictionary<Guid, string>(), []),
            new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>());
        var first = new NodeStructure(Guid.NewGuid(), "Button", [icon.Id]) { ControlTemplate = config };
        var second = new NodeStructure(Guid.NewGuid(), "Button", [label.Id]) { ControlTemplate = config };
        var empty = new NodeStructure(Guid.NewGuid(), "Button", []) { ControlTemplate = config };
        var screen = new ScreenStructure(Guid.NewGuid(), [first.Id, second.Id, empty.Id], new(800, 600));
        var library = new ScreenStructure(Guid.NewGuid(), [root.Id], new(800, 600));
        var document = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id, library.Id])],
            [screen, library], [first, second, empty, icon, label, root, slot, fallback, decoration]) { ComponentDefinitions = [definition] };
        Assert.Empty(DocumentStructureValidator.Validate(document, Profile));
        DocumentStructure Expand(DocumentStructure source)
        {
            var diagnostics = new List<LayoutDiagnostic>();
            var result = PreviewTreeProjection.Expand(source, screen.Id, Profile, null, TokenTheme.Light, diagnostics);
            Assert.Empty(diagnostics);
            return result;
        }
        var projected = Expand(document);
        NodeStructure Child(DocumentStructure tree, Guid parent, int index) =>
            tree.Nodes.Single(n => n.Id == tree.Nodes.Single(p => p.Id == parent).ChildIds[index]);
        var firstRoot = Child(projected, first.Id, 0);
        var secondRoot = Child(projected, second.Id, 0);
        Assert.True(firstRoot.TemplateVisual);
        Assert.NotEqual(firstRoot.Id, secondRoot.Id);
        Assert.Equal(new[] { icon.Id }, Child(projected, firstRoot.Id, 1).ChildIds);
        Assert.Equal(new[] { label.Id }, Child(projected, secondRoot.Id, 1).ChildIds);
        Assert.Equal("Text", Child(projected, Child(projected, Child(projected, empty.Id, 0).Id, 1).Id, 0).Kind);
        Assert.False(projected.Nodes.Single(n => n.Id == icon.Id).TemplateVisual);
        var edited = document with { Nodes = document.Nodes.Select(n => n.Id == root.Id
            ? n with { Properties = n.Properties.SetItem("gap", new NodeNumberValue(18)) } : n).ToArray() };
        projected = Expand(edited);
        Assert.Equal(new NodeNumberValue(18), Child(projected, first.Id, 0).Properties["gap"]);
        Assert.Equal(new NodeNumberValue(18), Child(projected, second.Id, 0).Properties["gap"]);
        Assert.Equal(new[] { icon.Id }, edited.Nodes.Single(n => n.Id == first.Id).ChildIds);
        Assert.Equal(new[] { fallback.Id }, edited.Nodes.Single(n => n.Id == slot.Id).ChildIds);
    }

    [Fact]
    public void ImplicitButtonRetainsNativeInteractionUnlessAnExplicitStateIsRequested()
    {
        var owner = new NodeStructure(Guid.NewGuid(), "Button", []);
        owner = owner with { Properties = owner.Properties.SetItem("text", new NodeStringValue("Legacy")) };
        var screen = new ScreenStructure(Guid.NewGuid(), [owner.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [owner]);
        var diagnostics = new List<LayoutDiagnostic>();
        var ordinary = PreviewTreeProjection.Expand(doc, screen.Id, Profile, null, TokenTheme.Light, diagnostics);
        Assert.Empty(diagnostics);
        var native = ordinary.Nodes.Single(n => n.Id == owner.Id);
        Assert.Null(native.ButtonState);
        Assert.Equal(new NodeStringValue("Legacy"), native.Properties["text"]);
        var explicitPreview = PreviewTreeProjection.Expand(doc, screen.Id, Profile, null, TokenTheme.Light, diagnostics,
            new PreviewProjectionOptions {
            ControlPartStates = new Dictionary<Guid, ControlVisualState> { [owner.Id] = ControlVisualState.Hover }
        });
        Assert.Empty(diagnostics);
        var hovered = explicitPreview.Nodes.Single(n => n.Id == owner.Id);
        Assert.Equal(ControlVisualState.Hover, hovered.ButtonState);
        Assert.Equal(new NodeEnumValue("Hover"), hovered.Properties["designState"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AuthoredFocusedBorderStyleSurvivesOptionalBindingAndSuppressesNativeChrome(bool clearWhenDefault)
    {
        var owner = new NodeStructure(Guid.NewGuid(), "Button", []);
        var screen = new ScreenStructure(Guid.NewGuid(), [owner.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [owner]);
        doc = DefaultButtonTemplate.CreateEditableCopy(doc, owner.Id, Guid.NewGuid(), Profile);
        var definition = doc.ComponentDefinitions.Single();
        var normal = Guid.NewGuid();
        var focused = Guid.NewGuid();
        var parameter = Guid.NewGuid();
        DesignStyle[] styles =
        [
            new(normal, "Normal", DesignStyleType.BorderStyle, new Dictionary<string, NodePropertyValue>
                { ["borderBottomWidth"] = new NodeNumberValue(1) }),
            new(focused, "Focused", DesignStyleType.BorderStyle, new Dictionary<string, NodePropertyValue>
                { ["borderLeftWidth"] = new NodeNumberValue(4), ["borderLeftColor"] = new NodeColorValue(20, 90, 150) })
        ];
        var contract = clearWhenDefault
            ? new ComponentParameter(parameter, "Focus border", ComponentParameterType.Bool, new ComponentBool(false))
            : new ComponentParameter(parameter, "Focus border", ComponentParameterType.StyleReference, new ComponentStyle(normal),
                StyleType: DesignStyleType.BorderStyle);
        var binding = new ComponentParameterBinding(parameter, definition.RootNodeId, "borderStyle");
        if (clearWhenDefault)
            binding = binding with { Match = new BindingMatch([new(new NodeBooleanValue(true), new NodeStyleValue(focused))], null) };
        var variant = definition.Variants.Single(v => v.Name == "Focused");
        var changes = variant.ParameterChanges.ToDictionary(kv => kv.Key, kv => kv.Value);
        changes[parameter] = clearWhenDefault ? new ComponentBool(true) : new ComponentStyle(focused);
        definition = definition with
        {
            Parameters = [.. definition.Parameters, contract],
            Bindings = [.. definition.Bindings, binding],
            Variants = definition.Variants.Select(v => v.Id == variant.Id
                ? v with { ParameterChanges = changes } : v).ToArray()
        };
        doc = doc with { ComponentDefinitions = [definition], Styles = styles };
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));

        NodeStructure Project(ControlVisualState state)
        {
            var diagnostics = new List<LayoutDiagnostic>();
            var result = PreviewTreeProjection.Expand(doc, screen.Id, Profile, null, TokenTheme.Light, diagnostics,
                new PreviewProjectionOptions { ControlPartStates = new Dictionary<Guid, ControlVisualState> { [owner.Id] = state } });
            Assert.Empty(diagnostics);
            return result.Nodes.Single(n => n.Id == owner.Id);
        }

        var baseline = Project(ControlVisualState.Default);
        Assert.NotEqual(false, baseline.ButtonUsesNativeState);
        if (clearWhenDefault)
            Assert.False(baseline.Properties.ContainsKey("borderStyle"));
        else
            Assert.Equal(new NodeStyleValue(normal), baseline.Properties["borderStyle"]);
        var active = Project(ControlVisualState.Focused);
        Assert.Equal(false, active.ButtonUsesNativeState);
        Assert.Equal(new NodeStyleValue(focused), active.Properties["borderStyle"]);
        var effective = new DesignStyleResolver(doc, Profile).EffectiveNode(active, TokenTheme.Light);
        Assert.Equal(new NodeNumberValue(4), effective["borderLeftWidth"]);
        Assert.Equal(new NodeColorValue(20, 90, 150), effective["borderLeftColor"]);
    }

    [Fact]
    public void EmptyContentUsesTextContextAndPressedVariant()
    {
        var owner = new NodeStructure(Guid.NewGuid(), "Button", []);
        owner = owner with { Properties = owner.Properties.SetItem("text", new NodeStringValue("Saved text")) };
        var screen = new ScreenStructure(Guid.NewGuid(), [owner.Id], new(800, 600));
        var doc = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen.Id])], [screen], [owner]);
        doc = DefaultButtonTemplate.CreateEditableCopy(doc, owner.Id, Guid.NewGuid(), Profile);
        Assert.Empty(DocumentStructureValidator.Validate(doc, Profile));
        var diagnostics = new List<LayoutDiagnostic>();
        var projection = PreviewTreeProjection.Expand(doc, screen.Id, Profile, null, TokenTheme.Light, diagnostics,
            new PreviewProjectionOptions {
            ControlPartStates = new Dictionary<Guid, ControlVisualState> { [owner.Id] = ControlVisualState.Pressed }
        });
        Assert.Empty(diagnostics);
        var root = projection.Nodes.Single(n => n.Id == owner.Id);
        Assert.Equal(ControlVisualState.Pressed, root.ButtonState);
        Assert.Equal(new NodeEnumValue("Pressed"), root.Properties["designState"]);
        Assert.Equal(new NodeStringValue("Saved text"), root.Properties["text"]);
        Assert.Empty(root.ChildIds);
    }
}
