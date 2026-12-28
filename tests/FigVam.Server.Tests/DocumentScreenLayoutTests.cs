using System.Collections.Immutable;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Tests;

public sealed class DocumentScreenLayoutTests
{
    private static readonly VisualNodeProfile Profile = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RuntimeVisibilityCollapsesSubtreeAndGapWithoutMutatingDesign(bool behaviorBound)
    {
        var child = Node("Text");
        var hidden = Node("Frame", [child.Id], ("height", new NodeNumberValue(60)),
            ("visible", new NodeBooleanValue(false))) with
        {
            PrototypeBindings = behaviorBound
                ? ImmutableSortedDictionary<string, BehaviorExpression>.Empty.Add("visible", new BehaviorLiteral(PrototypeValue.From(false)))
                : ImmutableSortedDictionary<string, BehaviorExpression>.Empty
        };
        var footer = Node("Text", properties: [("height", new NodeNumberValue(20))]);
        var parent = Node("Frame", [hidden.Id, footer.Id],
            ("layout", new NodeEnumValue("Vertical")), ("gap", new NodeNumberValue(8)));
        var document = Document([parent.Id], parent, hidden, child, footer);
        var design = DocumentScreenLayout.Calculate(document, document.Screens[0].Id, Profile);
        var preview = DocumentScreenLayout.Calculate(document, document.Screens[0].Id, Profile,
            collapseBehaviorHidden: true);

        Assert.Empty(preview.Diagnostics);
        Assert.DoesNotContain(preview.Boxes, b => b.ObjectId == hidden.Id || b.ObjectId == child.Id);
        Assert.Equal(68, Box(design, footer).Bounds.Y - Box(preview, footer).Bounds.Y);
        Assert.Contains(hidden.Id, document.Nodes.Single(n => n.Id == parent.Id).ChildIds);
    }

    [Theory]
    [InlineData("Vertical", false, false)]
    [InlineData("Horizontal", false, false)]
    [InlineData("Horizontal", true, false)]
    [InlineData("Vertical", true, false)]
    [InlineData("Grid", false, false)]
    [InlineData("Free", false, false)]
    [InlineData("Vertical", false, true)]
    [InlineData("Horizontal", false, true)]
    public void EffectiveVisibilityMatchesPhysicallyAbsentChildAcrossLayoutModes(string flow, bool wrap, bool fill)
    {
        var a = Node("Text", properties: [("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(20))]);
        var b = Node("Frame", properties: [("width", new NodeNumberValue(80)), ("height", new NodeNumberValue(60)),
            ("visible", new NodeBooleanValue(false))]);
        var c = Node("Text", properties: [("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(20))]);
        if (fill) c = c with { Properties = c.Properties.SetItem(flow == "Vertical" ? "heightMode" : "widthMode", new NodeEnumValue("Fill")) };
        var parent = Node("Frame", [a.Id,b.Id,c.Id], ("layout", new NodeEnumValue(flow)),
            ("layoutWrap", new NodeBooleanValue(wrap)), ("gap", new NodeNumberValue(8)),
            ("width", new NodeNumberValue(100)), ("height", new NodeNumberValue(100)),
            ("gridColumns", new NodeStringValue("Fixed:40, Fixed:40")), ("gridRows", new NodeStringValue("Fixed:30, Fixed:30")));
        var original = Document([parent.Id], parent,a,b,c);
        var without = original with { Nodes = [parent with { ChildIds = [a.Id,c.Id] },a,c] };
        var expected = Calculate(without);
        var actual = DocumentScreenLayout.Calculate(original, original.Screens[0].Id, Profile, collapseBehaviorHidden:true);
        Assert.Empty(expected.Diagnostics);
        Assert.Empty(actual.Diagnostics);
        // LayoutBox includes collection-valued grid metadata; compare its contents, not list identity.
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expected.Boxes),
            System.Text.Json.JsonSerializer.Serialize(actual.Boxes));
    }

    [Fact]
    public void FreePlacementUsesProfileDefaultsAndScreenLayerOrder()
    {
        var first = Node("Text", properties: [("x", new NodeNumberValue(-4)), ("y", new NodeNumberValue(170))]);
        var second = Node("Button");
        var document = Document([first.Id, second.Id], second, first);
        var layout = Calculate(document);

        Assert.Empty(layout.Diagnostics);
        Assert.Equal(new[] { document.Screens[0].Id, first.Id, second.Id }, layout.Boxes.Select(box => box.ObjectId));
        Assert.Equal(new LayoutRect(-4, 170, 160, 36), Box(layout, first).Bounds);
        Assert.Equal(new LayoutRect(0, 0, 120, 40), Box(layout, second).Bounds);
        Assert.Equal(new LayoutRect(0, 0, 300, 200), Box(layout, first).Clip);
        Assert.Empty(second.Properties);
    }

    [Fact]
    public void AbsoluteOverlayUsesDocumentPropertiesAndResizesWithPaddedParent()
    {
        var flow = Node("Button", properties: [("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(20))]);
        var overlay = Node("Button", properties: [("positionMode", new NodeEnumValue("Absolute")),
            ("horizontalConstraint", new NodeEnumValue("Stretch")), ("verticalConstraint", new NodeEnumValue("End")),
            ("x", new NodeNumberValue(8)), ("y", new NodeNumberValue(6)), ("rightOffset", new NodeNumberValue(12)),
            ("height", new NodeNumberValue(20))]);
        var parent = Node("Frame", [flow.Id, overlay.Id], ("layout", new NodeEnumValue("Horizontal")),
            ("width", new NodeNumberValue(160)), ("height", new NodeNumberValue(100)),
            ("paddingLeft", new NodeNumberValue(10)), ("paddingRight", new NodeNumberValue(10)),
            ("paddingTop", new NodeNumberValue(4)), ("paddingBottom", new NodeNumberValue(6)));
        var document = Document([parent.Id], parent, flow, overlay);
        Assert.Equal(new LayoutRect(10, 4, 40, 20), Box(Calculate(document), flow).Bounds);
        Assert.Equal(new LayoutRect(18, 68, 120, 20), Box(Calculate(document), overlay).Bounds);
        var resized = DocumentStructureEditor.SetNodeProperties(document, parent.Id,
            [new("width", new NodeNumberValue(200)), new("height", new NodeNumberValue(130))]);
        Assert.Equal(new LayoutRect(18, 98, 160, 20), Box(Calculate(resized), overlay).Bounds);
    }

    [Fact]
    public void NestedStacksUseBothAlignmentsPaddingGapAndCurrentParentSize()
    {
        var first = Node("Text", properties: [("width", new NodeNumberValue(20)), ("height", new NodeNumberValue(10)), ("x", new NodeNumberValue(900))]);
        var second = Node("Text", properties: [("width", new NodeNumberValue(30)), ("height", new NodeNumberValue(12))]);
        var nested = Node("Frame", [first.Id, second.Id],
            ("width", new NodeNumberValue(80)), ("height", new NodeNumberValue(50)), ("layout", new NodeEnumValue("Vertical")),
            ("paddingLeft", new NodeNumberValue(3)), ("paddingTop", new NodeNumberValue(4)),
            ("paddingRight", new NodeNumberValue(7)), ("paddingBottom", new NodeNumberValue(6)),
            ("gap", new NodeNumberValue(6)), ("mainAlignment", new NodeEnumValue("End")), ("crossAlignment", new NodeEnumValue("Center")));
        var button = Node("Button", properties: [("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(30))]);
        var parent = Node("Frame", [nested.Id, button.Id],
            ("width", new NodeNumberValue(200)), ("height", new NodeNumberValue(120)), ("layout", new NodeEnumValue("Horizontal")),
            ("x", new NodeNumberValue(20)), ("y", new NodeNumberValue(15)), ("paddingLeft", new NodeNumberValue(11)),
            ("paddingTop", new NodeNumberValue(8)), ("paddingRight", new NodeNumberValue(9)), ("paddingBottom", new NodeNumberValue(12)),
            ("gap", new NodeNumberValue(10)), ("mainAlignment", new NodeEnumValue("Center")), ("crossAlignment", new NodeEnumValue("End")));
        var document = Document([parent.Id], first, second, nested, button, parent);

        var layout = Calculate(document);
        Assert.Empty(layout.Diagnostics);
        Assert.Equal(new[] { document.Screens[0].Id, parent.Id, nested.Id, first.Id, second.Id, button.Id }, layout.Boxes.Select(box => box.ObjectId));
        Assert.Equal(new LayoutRect(56, 73, 80, 50), Box(layout, nested).Bounds);
        Assert.Equal(new LayoutRect(84, 89, 20, 10), Box(layout, first).Bounds);
        Assert.Equal(new LayoutRect(79, 105, 30, 12), Box(layout, second).Bounds);
        Assert.Equal(new LayoutRect(146, 93, 40, 30), Box(layout, button).Bounds);

        var resized = DocumentStructureEditor.SetNodeProperties(document, parent.Id,
            [new("width", new NodeNumberValue(260)), new("height", new NodeNumberValue(140))]);
        Assert.Equal(new LayoutRect(114, 109, 20, 10), Box(Calculate(resized), first).Bounds);
        Assert.Equal(new NodeNumberValue(900), first.Properties["x"]);
    }

    [Theory]
    [InlineData(TokenTheme.Light, 8)]
    [InlineData(TokenTheme.Dark, 16)]
    public void SpacingTokensAndAliasesUseThemeWithoutChangingNodeProperties(TokenTheme theme, double spacing)
    {
        var token = Token(TokenType.Spacing, new SpacingValue(8), new SpacingValue(16));
        var alias = token with { Id = Guid.NewGuid(), Values = new Dictionary<TokenTheme, TokenExpression>
            { [TokenTheme.Light] = new TokenAlias(token.Id), [TokenTheme.Dark] = new TokenAlias(token.Id) } };
        var first = Node("Text");
        var second = Node("Text");
        var parent = Node("Frame", [first.Id, second.Id], ("layout", new NodeEnumValue("Vertical")),
            ("paddingLeft", new NodeTokenValue(token.Id)), ("paddingTop", new NodeNumberValue(3)),
            ("gap", new NodeTokenValue(alias.Id)));
        var document = Document([parent.Id], first, second, parent) with { Tokens = [token, alias] };

        var result = DocumentScreenLayout.Calculate(document, document.Screens[0].Id, Profile, theme: theme);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(new LayoutRect(spacing, 3, 160, 36), Box(result, first).Bounds);
        Assert.Equal(new LayoutRect(spacing, 39 + spacing, 160, 36), Box(result, second).Bounds);
        Assert.Equal(new NodeTokenValue(alias.Id), document.Nodes.Single(node => node.Id == parent.Id).Properties["gap"]);
    }

    [Theory]
    [InlineData("missing-reference")]
    [InlineData("type-mismatch")]
    [InlineData("alias-cycle")]
    [InlineData("incomplete-theme")]
    [InlineData("INVALID_PROPERTY_VALUE")]
    public void InvalidSpacingReferencesReportNodeAndProperty(string code)
    {
        var id = Guid.NewGuid();
        var token = Token(TokenType.Spacing, new SpacingValue(3), new SpacingValue(-1)) with { Id = id };
        DesignToken[] tokens = code switch
        {
            "missing-reference" => [token with { Values = token.Values.ToDictionary(item => item.Key, _ => (TokenExpression)new TokenAlias(Guid.NewGuid())) }],
            "type-mismatch" => [Token(TokenType.Color, new ColorValue(0, 0, 0), new ColorValue(0, 0, 0)) with { Id = id }],
            "alias-cycle" => [token with { Values = token.Values.ToDictionary(item => item.Key, _ => (TokenExpression)new TokenAlias(id)) }],
            "incomplete-theme" => [token with { Values = new Dictionary<TokenTheme, TokenExpression> { [TokenTheme.Light] = token.Values[TokenTheme.Light] } }],
            _ => [token]
        };
        var parent = Node("Frame", properties: [("paddingRight", new NodeTokenValue(id))]);
        var document = Document([parent.Id], parent) with { Tokens = tokens };

        var result = DocumentScreenLayout.Calculate(document, document.Screens[0].Id, Profile, theme: TokenTheme.Dark);
        Assert.Empty(result.Boxes);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal((code, parent.Id, "paddingRight"), (diagnostic.Code, diagnostic.ObjectId, diagnostic.Property));
        if (code == "INVALID_PROPERTY_VALUE")
        {
            Assert.Contains("Dark", diagnostic.Message);
            Assert.Empty(Calculate(document).Diagnostics);
        }
    }

    [Theory]
    [InlineData("Clip", 60, 50, 40, 30)]
    [InlineData("Visible", 0, 0, 100, 80)]
    public void FrameOverflowPreservesBoundsAndControlsDescendantClipping(string overflow,
        double clipX, double clipY, double clipWidth, double clipHeight)
    {
        var child = Node("Text", properties: [("x", new NodeNumberValue(-20)), ("y", new NodeNumberValue(-5))]);
        var frame = Node("Frame", [child.Id], ("x", new NodeNumberValue(60)), ("y", new NodeNumberValue(50)),
            ("width", new NodeNumberValue(70)), ("height", new NodeNumberValue(70)), ("overflow", new NodeEnumValue(overflow)));
        var document = Document([frame.Id], child, frame);
        document = document with { Screens = [document.Screens[0] with { Dimensions = new(100, 80) }] };

        var layout = Calculate(document);
        Assert.Empty(layout.Diagnostics);
        Assert.Equal(new LayoutRect(40, 45, 160, 36), Box(layout, child).Bounds);
        Assert.Equal(new LayoutRect(clipX, clipY, clipWidth, clipHeight), Box(layout, child).Clip);
    }

    [Fact]
    public void NestedContentAndWeightedFillUseViewportPaddingAndGap()
    {
        var text = Node("Text", properties: [("width", new NodeNumberValue(30)), ("height", new NodeNumberValue(12))]);
        var content = Node("Frame", [text.Id], ("widthMode", new NodeEnumValue("Content")),
            ("heightMode", new NodeEnumValue("Content")), ("layout", new NodeEnumValue("Vertical")),
            ("paddingLeft", new NodeNumberValue(5)), ("paddingRight", new NodeNumberValue(5)));
        var first = Node("Button", properties: [("widthMode", new NodeEnumValue("Fill")), ("widthWeight", new NodeNumberValue(1))]);
        var second = Node("Button", properties: [("widthMode", new NodeEnumValue("Fill")), ("widthWeight", new NodeNumberValue(3))]);
        var root = Node("Frame", [content.Id, first.Id, second.Id], ("width", new NodeNumberValue(260)),
            ("height", new NodeNumberValue(100)), ("layout", new NodeEnumValue("Horizontal")),
            ("paddingLeft", new NodeNumberValue(10)), ("paddingRight", new NodeNumberValue(10)),
            ("gap", new NodeNumberValue(10)), ("overflow", new NodeEnumValue("ScrollHorizontal")));
        var doc = Document([root.Id], root, content, text, first, second);
        var result = Calculate(doc);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(40, Box(result, content).Bounds.Width);
        Assert.Equal(45, Box(result, first).Bounds.Width);
        Assert.Equal(135, Box(result, second).Bounds.Width);
        var resized = DocumentStructureEditor.SetNodeProperty(doc, root.Id, "width", new NodeNumberValue(340));
        Assert.Equal(65, Box(Calculate(resized), first).Bounds.Width);
        Assert.Equal(195, Box(Calculate(resized), second).Bounds.Width);
        Assert.False(first.Properties.ContainsKey("width"));
    }

    [Fact]
    public void TextContentReflowsOnParentResizeAndContentChanges()
    {
        var text = Node("Text", properties: [("text", new NodeStringValue("abcdefghij")),
            ("widthMode", new NodeEnumValue("Fill")), ("heightMode", new NodeEnumValue("Content"))]);
        var root = Node("Frame", [text.Id], ("width", new NodeNumberValue(120)),
            ("layout", new NodeEnumValue("Vertical")));
        var doc = Document([root.Id], root, text);
        var original = Calculate(doc);
        Assert.Empty(original.Diagnostics);
        Assert.Equal(20, Box(original, text).Bounds.Height);
        var resized = DocumentStructureEditor.SetNodeProperty(doc, root.Id, "width", new NodeNumberValue(40));
        Assert.True(Box(Calculate(resized), text).Bounds.Height > Box(original, text).Bounds.Height);
        var updated = DocumentStructureEditor.SetNodeProperty(doc, text.Id, "text", new NodeStringValue(new string('W', 40)));
        Assert.True(Box(Calculate(updated), text).Bounds.Height > Box(original, text).Bounds.Height);
        Assert.False(text.Properties.ContainsKey("height"));
    }

    [Fact]
    public void TextCanKeepLongWordsUnbrokenInContentHeight()
    {
        var text = Node("Text", properties: [("text", new NodeStringValue("WWWWWWWWWW")),
            ("width", new NodeNumberValue(40)), ("heightMode", new NodeEnumValue("Content"))]);
        var document = Document([text.Id], text);
        var wrapping = Box(Calculate(document), text).Bounds.Height;
        var wordOnly = DocumentStructureEditor.SetNodeProperty(document, text.Id, "breakLongWords", new NodeBooleanValue(false));
        Assert.True(wrapping > 20);
        Assert.Equal(20, Box(Calculate(wordOnly), text).Bounds.Height);
        var next = DocumentStructureEditor.SetNodeProperty(wordOnly, text.Id, "text", new NodeStringValue("WWWWWWWWWW short"));
        Assert.Equal(40, Box(Calculate(next), text).Bounds.Height);
        var nbsp = DocumentStructureEditor.SetNodeProperty(wordOnly, text.Id, "text", new NodeStringValue("WWWW\u00a0WWWW"));
        Assert.Equal(20, Box(Calculate(nbsp), text).Bounds.Height);
        var space = DocumentStructureEditor.SetNodeProperty(wordOnly, text.Id, "text", new NodeStringValue("WWWW WWWW"));
        Assert.Equal(40, Box(Calculate(space), text).Bounds.Height);
    }

    [Fact]
    public void TextContentHeightRespectsExplicitLineLimitWithoutChangingText()
    {
        const string content = "one\ntwo\nthree";
        var text = Node("Text", properties: [("text", new NodeStringValue(content)),
            ("width", new NodeNumberValue(120)), ("heightMode", new NodeEnumValue("Content")),
            ("maxLines", new NodeNumberValue(2)), ("textOverflow", new NodeEnumValue("Ellipsis"))]);
        var document = Document([text.Id], text);
        Assert.Equal(40, Box(Calculate(document), text).Bounds.Height);
        var unlimited = DocumentStructureEditor.SetNodeProperty(document, text.Id, "maxLines", new NodeNumberValue(0));
        Assert.Equal(60, Box(Calculate(unlimited), text).Bounds.Height);
        Assert.Equal(content, Assert.IsType<NodeStringValue>(text.Properties["text"]).Value);
    }

    [Theory]
    [InlineData("Content", "Fill", "cyclic-constraint")]
    [InlineData("Fixed", "Fixed", "impossible-constraint")]
    public void SizeConflictsHaveAddressedDiagnostics(string parentMode, string childMode, string expected)
    {
        var child = Node("Frame", properties: [("widthMode", new NodeEnumValue(childMode))]);
        var parent = Node("Frame", [child.Id], ("widthMode", new NodeEnumValue(parentMode)));
        if (expected == "impossible-constraint")
            child = child with { Properties = child.Properties.SetItem("minWidth", new NodeNumberValue(100))
                .SetItem("maxWidth", new NodeNumberValue(50)) };
        var result = Calculate(Document([parent.Id], parent, child));
        Assert.Empty(result.Boxes);
        Assert.Equal(expected, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void FillMinimumAndMaximumRedistributeWithoutChangingProperties()
    {
        var a = Node("Button", properties: [("widthMode", new NodeEnumValue("Fill")), ("maxWidth", new NodeNumberValue(30))]);
        var b = Node("Button", properties: [("widthMode", new NodeEnumValue("Fill")), ("minWidth", new NodeNumberValue(60))]);
        var parent = Node("Frame", [a.Id, b.Id], ("width", new NodeNumberValue(150)), ("layout", new NodeEnumValue("Horizontal")));
        var result = Calculate(Document([parent.Id], parent, a, b));
        Assert.Empty(result.Diagnostics);
        Assert.Equal(30, Box(result, a).Bounds.Width);
        Assert.Equal(120, Box(result, b).Bounds.Width);
        Assert.False(a.Properties.ContainsKey("width"));
    }

    [Fact]
    public void ImageContentUsesAssetDimensionsAndTextInputContentUsesPadding()
    {
        var asset = new DocumentAsset(Guid.NewGuid(), "image/png", new string('0', 64), 100, 64, 32);
        var image = Node("Image", properties: [("asset", new NodeAssetValue(asset.Id)),
            ("widthMode", new NodeEnumValue("Content")), ("heightMode", new NodeEnumValue("Content"))]);
        var input = Node("TextInput", properties: [("placeholder", new NodeStringValue("Name")),
            ("heightMode", new NodeEnumValue("Content")), ("widthMode", new NodeEnumValue("Content")),
            ("paddingTop", new NodeNumberValue(10)), ("paddingBottom", new NodeNumberValue(6))]);
        var document = Document([image.Id, input.Id], image, input) with { Assets = [asset] };
        var result = Calculate(document);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(new LayoutRect(0, 0, 64, 32), Box(result, image).Bounds);
        Assert.Equal(35.5, Box(result, input).Bounds.Height);
        var longer = DocumentStructureEditor.SetNodeProperty(document, input.Id, "placeholder", new NodeStringValue("Full name"));
        Assert.True(Box(Calculate(longer), input).Bounds.Width > Box(result, input).Bounds.Width);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1_000_001)]
    public void DimensionsMustSatisfyProfileLimits(double width)
    {
        var node = Node("Text", properties: [("width", new NodeNumberValue(width))]);
        var result = Calculate(Document([node.Id], node));
        Assert.Empty(result.Boxes);
        Assert.Contains(result.Diagnostics, item => item.Code == "INVALID_PROPERTY_VALUE" && item.ObjectId == node.Id && item.Property == "width");
    }

    [Fact]
    public void MalformedNestingAndScreenDimensionsProduceAddressedDiagnostics()
    {
        var child = Node("Text");
        var parent = Node("Text", [child.Id]);
        var document = Document([parent.Id], parent, child);
        var diagnostic = Assert.Single(Calculate(document).Diagnostics);
        Assert.Equal("children-not-allowed", diagnostic.Code);
        Assert.Equal(parent.Id, diagnostic.ObjectId);

        var screen = document.Screens[0] with { Dimensions = new(-1, 80) };
        var invalidScreen = Assert.Single(Calculate(document with { Screens = [screen] }).Diagnostics);
        Assert.Equal("INVALID_SCREEN_DIMENSIONS", invalidScreen.Code);
        Assert.Equal(screen.Id, invalidScreen.ObjectId);

        var missingChild = Assert.Single(Calculate(document with { Nodes = [] }).Diagnostics);
        Assert.Equal("missing-child", missingChild.Code);
        Assert.Equal(screen.Id, missingChild.ObjectId);
    }

    [Fact]
    public void DropShadowDoesNotAffectLayoutBoundsClipOrDiagnostics()
    {
        var button = Node("Button", properties: [("width", new NodeNumberValue(100)), ("height", new NodeNumberValue(40))]);
        var frame = Node("Frame", [button.Id], ("overflow", new NodeEnumValue("Clip")), ("layout", new NodeEnumValue("Vertical")));
        var document = Document([frame.Id], frame, button);
        var initial = Calculate(document);
        var shadow = new NodeShadowValue(-10, 12, 32, 3, new(15, 23, 42, 41));
        var changed = DocumentStructureEditor.SetNodeProperty(document, frame.Id, "shadow", shadow);
        changed = DocumentStructureEditor.SetNodeProperty(changed, button.Id, "shadow", shadow with { SpreadRadius = -5 });
        var withShadow = Calculate(changed);
        Assert.Empty(withShadow.Diagnostics);
        Assert.Equal(initial.Boxes.ToArray(), withShadow.Boxes.ToArray());
        changed = DocumentStructureEditor.SetNodeProperty(changed, button.Id, "shadow",
            shadow with { OffsetX = 100, BlurRadius = 200, SpreadRadius = 120 });
        var updated = Calculate(changed);
        Assert.Empty(updated.Diagnostics);
        Assert.Equal(initial.Boxes.ToArray(), updated.Boxes.ToArray());
    }

    [Fact]
    public void GridPropertiesProjectThroughPortableProfileAndDocumentLayout()
    {
        var first = Node("Button", properties: [("widthMode", new NodeEnumValue("Fill")), ("height", new NodeNumberValue(20))]);
        var second = Node("Text", properties: [("gridRow", new NodeNumberValue(1)), ("gridColumn", new NodeNumberValue(1)),
            ("width", new NodeNumberValue(40)), ("height", new NodeNumberValue(20))]);
        var frame = Node("Frame", [first.Id, second.Id], ("layout", new NodeEnumValue("Grid")),
            ("width", new NodeNumberValue(200)), ("height", new NodeNumberValue(100)),
            ("gridColumns", new NodeStringValue("Fixed:60, Fill:1")), ("gridRows", new NodeStringValue("Fixed:40")),
            ("gridColumnGap", new NodeNumberValue(10)), ("gridVerticalAlignment", new NodeEnumValue("Center")));
        var document = Document([frame.Id], frame, first, second);
        var result = Calculate(document);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(new LayoutRect(70, 10, 130, 20), Box(result, first).Bounds);
        Assert.Equal(new LayoutRect(0, 10, 40, 20), Box(result, second).Bounds);
        Assert.Equal(new NodeNumberValue(1), second.Properties["gridColumn"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Fill:0")]
    [InlineData("Fixed:-1")]
    [InlineData("Fixed:NaN")]
    [InlineData("1fr")]
    [InlineData("Content,")]
    public void GridTrackSyntaxIsValidatedByPortableProfile(string value) =>
        Assert.NotNull(NodePropertyValidator.Validate(Profile, "Frame", "gridColumns", new NodeStringValue(value)));

    [Theory]
    [InlineData(0)]
    [InlineData(129)]
    [InlineData(1.5)]
    public void GridSpanRequiresAnIntegerWithinRange(double value)
    {
        foreach (var name in new[] { "gridRowSpan", "gridColumnSpan" })
            Assert.NotNull(NodePropertyValidator.Validate(Profile, "Frame", name, new NodeNumberValue(value)));
    }

    [Fact]
    public void GridSpanProjectsAndPublishesTrackGeometry()
    {
        var child = Node("Frame", properties: [("gridColumnSpan", new NodeNumberValue(2)), ("gridRowSpan", new NodeNumberValue(2)),
            ("widthMode", new NodeEnumValue("Fill")), ("heightMode", new NodeEnumValue("Fill"))]);
        var frame = Node("Frame", [child.Id], ("layout", new NodeEnumValue("Grid")),
            ("width", new NodeNumberValue(100)), ("height", new NodeNumberValue(100)),
            ("gridColumns", new NodeStringValue("Fixed:20, Fill:1")), ("gridRows", new NodeStringValue("Fixed:30")),
            ("gridColumnGap", new NodeNumberValue(10)), ("gridRowGap", new NodeNumberValue(5)));
        var result = Calculate(Document([frame.Id], frame, child));
        Assert.Empty(result.Diagnostics);
        var parentBox = Assert.Single(result.Boxes, b => b.ObjectId == frame.Id);
        var childBox = Assert.Single(result.Boxes, b => b.ObjectId == child.Id);
        Assert.Equal(2, parentBox.GridColumnBounds!.Count);
        Assert.Equal(2, parentBox.GridRowBounds!.Count);
        Assert.Equal(100, childBox.Bounds.Width);
        Assert.Equal(35, childBox.Bounds.Height);
        Assert.Equal(1, childBox.GridRow);
        Assert.Equal(1, childBox.GridColumn);
    }

    [Fact]
    public void ButtonContentUsesSharedLayoutAndRestoresTextMeasurement()
    {
        var icon = Node("Ellipse", properties: [("width", new NodeNumberValue(20)), ("height", new NodeNumberValue(20))]);
        var label = Node("Text", properties: [("width", new NodeNumberValue(60)), ("height", new NodeNumberValue(16))]);
        var button = Node("Button", [icon.Id, label.Id],
            ("text", new NodeStringValue("Fallback")),
            ("widthMode", new NodeEnumValue("Content")), ("heightMode", new NodeEnumValue("Content")),
            ("paddingLeft", new NodeNumberValue(8)), ("paddingRight", new NodeNumberValue(8)),
            ("paddingTop", new NodeNumberValue(4)), ("paddingBottom", new NodeNumberValue(4)),
            ("gap", new NodeNumberValue(6)));
        var document = Document([button.Id], button, icon, label);
        var result = Calculate(document);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(new LayoutRect(0, 0, 102, 28), Box(result, button).Bounds);
        Assert.Equal(new LayoutRect(8, 4, 20, 20), Box(result, icon).Bounds);
        Assert.Equal(new LayoutRect(34, 6, 60, 16), Box(result, label).Bounds);
        Assert.Empty(DocumentStructureValidator.Validate(document, Profile));

        var empty = button with { ChildIds = [] };
        var legacy = empty with { Properties = empty.Properties.Remove("paddingLeft").Remove("paddingRight")
            .Remove("paddingTop").Remove("paddingBottom").Remove("gap") };
        var cleared = Calculate(Document([empty.Id], empty));
        Assert.Empty(cleared.Diagnostics);
        Assert.Equal(Box(Calculate(Document([legacy.Id], legacy)), legacy).Bounds, Box(cleared, empty).Bounds);
        Assert.Equal(new NodeStringValue("Fallback"), empty.Properties["text"]);
    }

    [Fact]
    public void ButtonRejectsDecorativeDescendantWithItsOwnScenario()
    {
        var label = Node("Text");
        var button = Node("Button", [label.Id]);
        var document = Document([button.Id], button, label);
        document = document with
        {
            Scenarios = [new(Guid.NewGuid(), document.Screens[0].Id,
                label.Id, PreviewEvent.ContextMenu, [new ResetPreview()])]
        };

        Assert.Contains(DocumentStructureValidator.Validate(document, Profile),
            e => e.Code == "INVALID_BUTTON_CONTENT" && e.ObjectId == button.Id && e.ReferenceId == label.Id);
    }

    [Theory]
    [InlineData("Button")]
    [InlineData("TextInput")]
    [InlineData("Checkbox")]
    public void ButtonRejectsIndependentlyInteractiveDescendants(string kind)
    {
        var interactive = Node(kind);
        var frame = Node("Frame", [interactive.Id]);
        var button = Node("Button", [frame.Id]);
        var document = Document([button.Id], button, frame, interactive);
        Assert.Contains(DocumentStructureValidator.Validate(document, Profile),
            e => e.Code == "INVALID_BUTTON_CONTENT" && e.ObjectId == button.Id && e.ReferenceId == interactive.Id);
    }

    private static NodeStructure Node(string kind, Guid[]? children = null, params (string Name, NodePropertyValue Value)[] properties) =>
        new(Guid.NewGuid(), kind, children ?? [])
        {
            Properties = properties.ToImmutableSortedDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal)
        };

    private static DocumentStructure Document(Guid[] children, params NodeStructure[] nodes) =>
        new(Guid.NewGuid(), [], [new(Guid.NewGuid(), children, new(300, 200))], nodes)
        {
            Profile = Profile.Identity
        };

    private static LayoutResult Calculate(DocumentStructure document) => DocumentScreenLayout.Calculate(document, document.Screens[0].Id, Profile);
    private static LayoutBox Box(LayoutResult result, NodeStructure node) => Assert.Single(result.Boxes, box => box.ObjectId == node.Id);
    private static DesignToken Token(TokenType type, TokenValue light, TokenValue dark) =>
        new(Guid.NewGuid(), "Spacing", type, new Dictionary<TokenTheme, TokenExpression>
        {
            [TokenTheme.Light] = new LiteralTokenValue(light),
            [TokenTheme.Dark] = new LiteralTokenValue(dark)
        });
}
