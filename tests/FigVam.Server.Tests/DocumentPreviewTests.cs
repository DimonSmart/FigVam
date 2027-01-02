using FigVam.Application.Connectors;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using FigVam.Infrastructure.Documents;
using FigVam.Server.Documents;

namespace FigVam.Server.Tests;

public sealed class DocumentPreviewTests
{
    private sealed class NoRemoteReader : IRemoteJsonReader
    {
        public Task<RemoteJsonResult> ReadAsync(string connectorId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Preview creation must not fetch remote data.");
    }
    private sealed class Profile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool IsKnownKind(string kind) => kind == "test";
        public bool CanContainChildren(string kind) => true;
        public NodePropertyDefinition? GetProperty(string kind, string property) => null;
        public bool SupportsPreviewEvent(string kind, PreviewEvent @event) => kind == "test" && Enum.IsDefined(@event);
        public bool SupportsPreviewAction(PreviewAction action) => action is Navigate or ShowVariant or SelectDataset or SetDemoValue or OpenOverlay or CloseOverlay or ResetPreview;
        public bool SupportsDemoValue(string kind) => kind == "test";
    }
    private sealed class Authorization(bool allowSecond = false) : IDocumentAuthorization
    {
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken token) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(actor.Id == "viewer" || allowSecond && actor.Id == "second");
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
    }
    private sealed class CountingFactory(IDocumentPreviewFactory inner) : IDocumentPreviewFactory
    {
        private int starts;
        public int Starts => Volatile.Read(ref starts);
        public Func<CancellationToken, Task>? BeforeStart { get; set; }
        private async Task<DocumentPreviewResult> Count(Func<Task<DocumentPreviewResult>> create, CancellationToken ct)
        {
            Interlocked.Increment(ref starts);
            if (BeforeStart is { } before) await before(ct);
            return await create();
        }
        public Task<DocumentPreviewResult> CreateAsync(Guid id, long? revision, PreviewSelection selection,
            DocumentActor actor, CancellationToken cancellationToken = default) =>
            Count(() => inner.CreateAsync(id, revision, selection, actor, cancellationToken), cancellationToken);
        public Task<DocumentPreviewResult> CreateComponentAsync(Guid id, long? revision, ComponentPlaygroundStart configuration,
            DocumentActor actor, CancellationToken cancellationToken = default) =>
            Count(() => inner.CreateComponentAsync(id, revision, configuration, actor, cancellationToken), cancellationToken);
        public Task<DocumentPreviewResult> ReconfigureComponentAsync(DocumentPreview previous, ComponentPlaygroundStart configuration,
            DocumentActor actor, CancellationToken cancellationToken = default) =>
            inner.ReconfigureComponentAsync(previous, configuration, actor, cancellationToken);
        public Task<DocumentPreviewResult> ReplayAsync(Guid id, long revision, PreviewSelection selection,
            IReadOnlyList<PreviewTrigger> triggers, DocumentActor actor, CancellationToken cancellationToken = default) =>
            inner.ReplayAsync(id, revision, selection, triggers, actor, cancellationToken);
    }
    private sealed class Reader(DocumentStructure document) : IDocumentStateReader, IDocumentReconnectReader
    {
        public int Reads { get; private set; }
        public DocumentStructure? NextDocument { get; set; }
        public Func<CancellationToken, Task<DocumentReconnectResult>>? Reconnect { get; set; }
        public Task<DocumentStateReadResult> ReadAsync(Guid id, long? revision, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(revision switch
            {
                null or 7 => new DocumentStateReadResult("OK", new(document, 7)),
                8 when NextDocument is { } next => new("OK", new(next, 8)),
                _ => new("REVISION_NOT_FOUND")
            });
        }
        public Task<DocumentReconnectResult> ReadAsync(Guid id, long revision, DocumentActor actor, CancellationToken ct)
            => Reconnect?.Invoke(ct) ?? Task.FromResult(new DocumentReconnectResult("SNAPSHOT", 8));
    }
    private sealed class Fixture
    {
        public Guid Screen = Guid.NewGuid(), Other = Guid.NewGuid(), Overlay = Guid.NewGuid(), Node = Guid.NewGuid(), Child = Guid.NewGuid(), OtherNode = Guid.NewGuid(), OverlayNode = Guid.NewGuid();
        public Guid Variant = Guid.NewGuid(), OtherVariant = Guid.NewGuid(), Dataset = Guid.NewGuid();
        public DocumentStructure Document { get; }
        public PreviewSelection Selection => new(Screen, Variant, Dataset, TokenTheme.Dark, new(1024, 768));
        public Fixture()
        {
            Document = new(Guid.NewGuid(), [],
                [new(Screen, [Node], new(800, 600)) { Variants = [new(Variant, "First", [])] }, new(Other, [OtherNode], new(800, 600)) { Variants = [new(OtherVariant, "Second", [])] }, new(Overlay, [OverlayNode], new(800, 600))],
                [new(Node, "test", [Child]), new(Child, "test", []), new(OtherNode, "test", []), new(OverlayNode, "test", [])])
            { Datasets = [new(Dataset, "Examples", "[]")] };
        }
        public PreviewScenario Scenario(Guid screen, Guid node, PreviewEvent @event, params PreviewAction[] actions) => new(Guid.NewGuid(), screen, node, @event, actions);
        public Task<DocumentPreviewResult> Create(DocumentStructure? document = null, PreviewSelection? selection = null) => new DocumentPreviewFactory(new Authorization(), new Reader(document ?? Document), new Profile(), new NoRemoteReader())
            .CreateAsync(Document.Id, 7, selection ?? Selection, new("viewer"));
    }

    private static async Task<(DocumentPreview Preview, DocumentStructure Document, Guid Owner)> DisclosureFixture(
        string kind, string optionsOrValue, int viewportHeight = 600, double y = 20, bool fixedTemplate = false, TokenTheme theme = TokenTheme.Light, int swatchCount = 0, int minuteStep = 15)
    {
        var screen = Guid.NewGuid(); var owner = Guid.NewGuid(); var page = Guid.NewGuid();
        var doc = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, viewportHeight))], []);
        doc = DocumentStructureEditor.AddNode(doc, screen, owner, kind);
        doc = doc with { Nodes = doc.Nodes.Select(n => n.Id != owner ? n : n with
        {
            Properties = n.Properties.SetItem("x", new NodeNumberValue(20))
                .SetItem("y", new NodeNumberValue(y)).SetItem("width", new NodeNumberValue(220))
                .SetItem(kind is "Select" or "ComboBox" ? "options" : "value", new NodeStringValue(optionsOrValue))
        }).ToArray() };
        if (swatchCount > 0 || kind == "TimePicker")
            doc = doc with { Nodes = doc.Nodes.Select(n => n.Id != owner ? n : n with
            {
                Properties = swatchCount > 0
                    ? n.Properties.SetItem("swatches", new NodeStringValue(string.Join("\n", Enumerable.Range(0, swatchCount).Select(i => $"#{i:X2}1122FF"))))
                    : n.Properties.SetItem("minuteStep", new NodeNumberValue(minuteStep))
            }).ToArray() };
        var profile = new VisualNodeProfile();
        if (fixedTemplate)
        {
            doc = DefaultDisclosureTemplate.CreateEditableCopy(doc, owner, Guid.NewGuid(), profile);
            var popupId = doc.ComponentDefinitions.Single().ControlTemplate!.Roles.Single(r => r.Value == "Popup").Key;
            doc = doc with { Nodes = doc.Nodes.Select(n => n.Id != popupId ? n : n with
            { Properties = n.Properties.SetItem("heightMode", new NodeEnumValue("Fixed")).SetItem("height", new NodeNumberValue(180)) }).ToArray() };
        }
        var result = await new DocumentPreviewFactory(new Authorization(), new Reader(doc), profile, new NoRemoteReader())
            .CreateAsync(doc.Id, 7, new(screen, null, null, theme, new(800, viewportHeight)), new("viewer"));
        Assert.Equal("OK", result.Code);
        return (result.Preview!, doc, owner);
    }

    private static DocumentPreview Interact(DocumentPreview preview, ControlInteraction interaction) =>
        preview with { Session = ControlInteractionEngine.Execute(preview, interaction).Session };

    private static OverlaySurfaceLayout DisclosureSurface(DocumentPreview preview) =>
        Assert.Single(preview.OverlaySurfaces, s => s.ContentSource == "ControlTemplatePart");

    private static ControlPopupLayoutProjection DisclosureLayout(DocumentPreview preview) =>
        Assert.IsType<ControlPopupLayoutProjection>(preview.Data.ProjectControlPopup(preview.Session,
            DisclosureSurface(preview).InstanceId!.Value));

    private static LayoutBox PartBox(ControlPopupLayoutProjection layout, string role) =>
        layout.Layout.Boxes.Single(b => b.ObjectId == layout.Nodes.Single(n =>
            n.DisclosureVisualPart?.Role == role || n.DisclosurePart?.Role == role).Id);

    [Theory]
    [InlineData(false, TokenTheme.Light)]
    [InlineData(false, TokenTheme.Dark)]
    [InlineData(true, TokenTheme.Light)]
    [InlineData(true, TokenTheme.Dark)]
    public async Task RequiredSelectHidesClearRoleAndReclaimsItsSpace(bool editableTemplate, TokenTheme theme)
    {
        var screen = Guid.NewGuid(); var owner = Guid.NewGuid(); var page = Guid.NewGuid();
        var profile = new VisualNodeProfile();
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, owner, "Select");
        document = document with { Nodes = document.Nodes.Select(n => n.Id != owner ? n : n with
        {
            Properties = n.Properties.SetItem("width", new NodeNumberValue(220))
                .SetItem("options", new NodeStringValue("a=Alpha\nb=Beta"))
                .SetItem("value", new NodeStringValue("a"))
        }).ToArray() };
        if (editableTemplate)
            document = DefaultDisclosureTemplate.CreateEditableCopy(document, owner, Guid.NewGuid(), profile);

        foreach (var allowEmpty in new[] { false, true })
        {
            var authored = document with { Nodes = document.Nodes.Select(n => n.Id != owner ? n : n with
            { Properties = n.Properties.SetItem("allowEmpty", new NodeBooleanValue(allowEmpty)) }).ToArray() };
            var original = JsonSerializer.Serialize(authored);
            Assert.Empty(DocumentStructureValidator.Validate(authored, profile));
            var diagnostics = new List<LayoutDiagnostic>();
            var design = PreviewTreeProjection.Expand(authored, screen, profile, null, theme, diagnostics,
                new PreviewProjectionOptions { ExpandComponents = false, ExpandDesignComponents = true });
            Assert.Empty(diagnostics);
            var designTrigger = Assert.Single(design.Nodes, n => n.DisclosurePart is { Role: "Trigger" });
            var designClear = Assert.Single(design.Nodes, n => n.DisclosurePart is { Role: "ClearButton" });
            Assert.Equal(allowEmpty, designClear.DisclosurePart!.Enabled);
            Assert.Equal(allowEmpty, designClear.Properties.GetValueOrDefault("visible") is not NodeBooleanValue { Value: false });
            var designLayout = DocumentScreenLayout.Calculate(design, screen, profile, theme: theme, projectControls: false);
            Assert.Empty(designLayout.Diagnostics);
            Assert.Equal(allowEmpty ? 188d : 220d, designLayout.Boxes.Single(b => b.ObjectId == designTrigger.Id).Bounds.Width, 6);

            var created = await new DocumentPreviewFactory(new Authorization(), new Reader(authored), profile, new NoRemoteReader())
                .CreateAsync(authored.Id, 7, new(screen, null, null, theme, new(800, 600)), new("viewer"));
            Assert.Equal("OK", created.Code);
            var preview = created.Preview!;
            var layout = preview.Data.ReadSessionLayout(preview.Session, 7, screen, null, 0, 100);
            Assert.Equal("OK", layout.Code);
            Assert.Empty(layout.Response!.Diagnostics);
            var trigger = Assert.Single(layout.Response.RenderNodes!, n => n.DisclosurePart is { Role: "Trigger" });
            var clearParts = layout.Response.RenderNodes!.Where(n => n.DisclosurePart is { Role: "ClearButton" });
            Assert.Equal(allowEmpty ? 1 : 0, clearParts.Count());
            Assert.Equal(allowEmpty ? 188d : 220d, layout.Response.Boxes.Single(b => b.ObjectId == trigger.Id).Bounds.Width, 6);

            preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
            preview = Interact(preview, new(owner, "Click", Role: "OptionItem", PartKey: "b"));
            Assert.Equal("b", preview.Session.Values[owner]);
            if (allowEmpty)
            {
                preview = Interact(preview, new(owner, "Click", Role: "ClearButton"));
                Assert.Equal("", preview.Session.Values[owner]);
            }
            else
            {
                var error = Assert.Throws<PreviewInteractionException>(() => Interact(preview, new(owner, "Click", Role: "ClearButton")));
                Assert.Equal("CONTROL_ROLE_NOT_FOUND", error.Code);
                Assert.Equal("b", preview.Session.Values[owner]);
            }
            Assert.Equal(original, JsonSerializer.Serialize(authored));
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, false)]
    [InlineData(100, false)]
    [InlineData(1, true)]
    public async Task SelectMeasuresActualItemsBeforePlacement(int count, bool fixedTemplate)
    {
        var (preview, document, owner) = await DisclosureFixture("Select",
            string.Join("\n", Enumerable.Range(1, count).Select(i => $"item{i}=Option {i}")), fixedTemplate: fixedTemplate);
        var original = JsonSerializer.Serialize(document);
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        var surface = DisclosureSurface(preview);
        var layout = DisclosureLayout(preview);
        Assert.Empty(layout.Layout.Diagnostics);
        Assert.Equal(count, layout.Nodes.Count(n => n.DisclosurePart?.Role == "OptionItem"));
        if (fixedTemplate) Assert.Equal(180d, surface.Bounds.Height);
        else if (count < 4) Assert.InRange(surface.Bounds.Height, count * 32d, count * 32d + 40);
        else
        {
            Assert.InRange(surface.Bounds.Height, 200d, 420d);
            Assert.True(PartBox(layout, "Popup").ScrollState!.MaximumY > 0);
        }
        Assert.Equal(original, JsonSerializer.Serialize(document));
        Assert.Equal(7, preview.Revision);
    }

    [Theory]
    [InlineData(false, TokenTheme.Light)]
    [InlineData(false, TokenTheme.Dark)]
    [InlineData(true, TokenTheme.Light)]
    [InlineData(true, TokenTheme.Dark)]
    public async Task DynamicOptionResolvesItsOwnVariantAndPreservesItemIdentity(bool replacePart, TokenTheme theme)
    {
        var screen = Guid.NewGuid(); var owner = Guid.NewGuid(); var page = Guid.NewGuid();
        var profile = new VisualNodeProfile(); var fullId = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, owner, "Select");
        source = source with { Nodes = source.Nodes.Select(n => n.Id != owner ? n : n with
        {
            Properties = n.Properties.SetItem("options", new NodeStringValue("a=Alpha\nb=Beta\nc=Gamma"))
                .SetItem("value", new NodeStringValue("a"))
        }).ToArray() };
        source = DefaultDisclosureTemplate.CreateEditableCopy(source, owner, fullId, profile);
        var full = source.ComponentDefinitions.Single();
        var optionRoot = full.ControlTemplate!.Roles.Single(role => role.Value == "OptionItem").Key;
        var definition = full;
        var definitionId = fullId;
        if (replacePart)
        {
            optionRoot = Guid.NewGuid(); definitionId = Guid.NewGuid();
            source = DocumentStructureEditor.AddNode(source, source.Screens.Last().Id, optionRoot, "Button");
            definition = new ComponentDefinition(definitionId, "Custom option", "", optionRoot, [], [], [])
            {
                ControlTemplate = new("Select", new Dictionary<Guid, string> { [optionRoot] = "OptionItem" })
            };
        }
        var normal = Guid.NewGuid(); var selected = Guid.NewGuid(); var hovered = Guid.NewGuid();
        var parameter = Guid.NewGuid();
        DesignToken Color(Guid tokenId, string name, ColorValue light, ColorValue dark) =>
            new(tokenId, name, TokenType.Color, new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = new LiteralTokenValue(light), [TokenTheme.Dark] = new LiteralTokenValue(dark)
            });
        var parameterDefinition = new ComponentParameter(parameter, "Fill", ComponentParameterType.TokenReference,
            new ComponentToken(normal), TokenType.Color);
        ComponentVariant WithColor(ComponentVariant variant, Guid tokenId) => variant with
        {
            ParameterChanges = variant.ParameterChanges.Append(KeyValuePair.Create<Guid, ComponentValue>(parameter, new ComponentToken(tokenId)))
                .ToDictionary(pair => pair.Key, pair => pair.Value)
        };
        var selectedVariant = replacePart
            ? new ComponentVariant(Guid.NewGuid(), "Selected", ComponentVariantKind.Selected, null, new Dictionary<Guid, ComponentValue>())
            : definition.Variants.Single(v => v.Name == "Selected");
        var hoverVariant = replacePart
            ? new ComponentVariant(Guid.NewGuid(), "Hover", ComponentVariantKind.Hover, null, new Dictionary<Guid, ComponentValue>())
            : definition.Variants.Single(v => v.Name == "Hover");
        definition = definition with
        {
            Parameters = [.. definition.Parameters, parameterDefinition],
            Bindings = [.. definition.Bindings, new(parameter, optionRoot, "backgroundColor")],
            Variants = replacePart
                ? [WithColor(selectedVariant, selected), WithColor(hoverVariant, hovered)]
                : definition.Variants.Select(v => v.Id == selectedVariant.Id ? WithColor(v, selected) :
                    v.Id == hoverVariant.Id ? WithColor(v, hovered) : v).ToArray()
        };
        source = source with
        {
            ComponentDefinitions = replacePart ? [full, definition] : [definition],
            Tokens =
            [
                Color(normal, "Normal", new(240, 233, 220), new(46, 40, 35)),
                Color(selected, "Selected", new(225, 190, 130), new(191, 170, 130)),
                Color(hovered, "Hovered", new(90, 140, 180), new(75, 120, 164))
            ]
        };
        if (replacePart)
        {
            var assignment = new ControlTemplateAssignment(definitionId, new Dictionary<Guid, string>(),
                [new(ControlVisualState.Selected, selectedVariant.Id), new(ControlVisualState.Hover, hoverVariant.Id)]);
            source = source with { Nodes = source.Nodes.Select(n => n.Id != owner ? n : n with
            {
                ControlTemplate = n.ControlTemplate! with
                {
                    PartTemplates = new Dictionary<string, ControlTemplateUse>
                    {
                        ["OptionItem"] = new(assignment, new Dictionary<Guid, ComponentValue>())
                    }
                }
            }).ToArray() };
        }
        Assert.Empty(DocumentStructureValidator.Validate(source, profile));
        var before = JsonSerializer.Serialize(source);
        var opened = await new DocumentPreviewFactory(new Authorization(), new Reader(source), profile, new NoRemoteReader())
            .CreateAsync(source.Id, 7, new(screen, null, null, theme, new(800, 600)), new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = Interact(opened.Preview!, new(owner, "Click", Role: "Trigger"));
        NodeStructure Item(ControlPopupLayoutProjection layout, string key) =>
            Assert.Single(layout.Nodes, n => n.DisclosurePart is { Role: "OptionItem" } role && role.Key == key);
        var unhovered = DisclosureLayout(preview);
        Assert.Empty(unhovered.Layout.Diagnostics);
        var first = Item(unhovered, "a");
        Assert.Equal(new NodeTokenValue(selected), first.Properties["backgroundColor"]);
        Assert.False(first.DisclosurePart!.Native);
        Assert.Equal(new NodeTokenValue(normal), Item(unhovered, "b").Properties["backgroundColor"]);
        Assert.True(Item(unhovered, "b").DisclosurePart!.Native);
        var hover = Assert.IsType<ControlPopupLayoutProjection>(preview.Data.ProjectControlPopup(preview.Session,
            DisclosureSurface(preview).InstanceId!.Value, [new(owner, "OptionItem", "Hover", PartKey: "b")]));
        Assert.Empty(hover.Layout.Diagnostics);
        Assert.Equal(first.Id, Item(hover, "a").Id);
        Assert.Equal(new NodeTokenValue(selected), Item(hover, "a").Properties["backgroundColor"]);
        Assert.Equal(Item(unhovered, "b").Id, Item(hover, "b").Id);
        Assert.Equal(new NodeTokenValue(hovered), Item(hover, "b").Properties["backgroundColor"]);
        Assert.False(Item(hover, "b").DisclosurePart!.Native);
        Assert.Equal(new NodeTokenValue(normal), Item(hover, "c").Properties["backgroundColor"]);

        preview = Interact(preview, new(owner, "Click", Role: "OptionItem", PartKey: "b"));
        Assert.Equal("b", preview.Session.Values[owner]);
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        var changed = DisclosureLayout(preview);
        Assert.Equal(Item(unhovered, "b").Id, Item(changed, "b").Id);
        Assert.Equal(new NodeTokenValue(selected), Item(changed, "b").Properties["backgroundColor"]);
        Assert.Equal(new NodeTokenValue(normal), Item(changed, "a").Properties["backgroundColor"]);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComboBoxRemeasuresFilteringAndEmptyState()
    {
        var (preview, _, owner) = await DisclosureFixture("ComboBox",
            string.Join("\n", Enumerable.Range(1, 20).Select(i => $"item{i}=Option {i:00}")));
        double Filter(string value)
        {
            preview = Interact(preview, new(owner, "Change", value, "InputEditor"));
            return DisclosureSurface(preview).Bounds.Height;
        }
        var many = Filter("Option");
        var one = Filter("Option 01");
        Assert.True(one < many);
        Assert.Equal(many, Filter("Option"));
        var empty = Filter("not-found");
        Assert.InRange(empty, 1, one + 10);
        Assert.Equal(one, Filter("Option 02"));
        Assert.Equal(many, Filter("Option"));
    }

    [Fact]
    public async Task TimePopupScrollsMaterializedColumnsAndRejectsClosedSurface()
    {
        var (preview, document, owner) = await DisclosureFixture("TimePicker", "18:45", minuteStep: 1);
        var original = JsonSerializer.Serialize(document);
        preview = Interact(preview, new(owner, "Click", Role: "InputEditor"));
        var surface = DisclosureSurface(preview);
        var sid = surface.InstanceId!.Value;
        var layout = DisclosureLayout(preview);
        var hour = PartBox(layout, "HourColumn");
        var minute = PartBox(layout, "MinuteColumn");
        Assert.True(hour.ScrollState!.Y > 0);
        Assert.True(minute.ScrollState!.Y > 0);
        var selectedMinute = layout.Nodes.Single(n => n.DisclosurePart?.Role == "MinuteOption" && n.DisclosurePart.Key == "45");
        var minuteBounds = layout.Layout.Boxes.Single(b => b.ObjectId == selectedMinute.Id).ViewportBounds!.Value;
        var minuteViewport = minute.ViewportBounds!.Value;
        Assert.InRange(minuteBounds.Y, minuteViewport.Y, minuteViewport.Y + minuteViewport.Height - minuteBounds.Height + 0.01);
        var selectedHour = layout.Nodes.Single(n => n.DisclosurePart?.Role == "HourOption" && n.DisclosurePart.Key == "18");
        var selected = layout.Layout.Boxes.Single(b => b.ObjectId == selectedHour.Id).ViewportBounds!.Value;
        var viewport = hour.ViewportBounds!.Value;
        Assert.InRange(selected.Y, viewport.Y, viewport.Y + viewport.Height - selected.Height + 0.01);
        Assert.Contains(preview.Data.GetScrollStates(preview.Session, sid), s => s.NodeId == hour.ObjectId);
        Assert.DoesNotContain(preview.Data.GetScrollStates(preview.Session, Guid.Empty), s => s.NodeId == hour.ObjectId);
        preview = Interact(preview, new(hour.ObjectId, "ScrollTo", PointX: 0, PointY: 0, TargetSurfaceId: sid));
        Assert.Equal(0d, PartBox(DisclosureLayout(preview), "HourColumn").ScrollState!.Y);
        preview = Interact(preview, new(hour.ObjectId, "ScrollBy", PointX: 0, PointY: 50));
        Assert.Equal(50d, PartBox(DisclosureLayout(preview), "HourColumn").ScrollState!.Y);
        Assert.Equal(minute.ScrollState!.Y, PartBox(DisclosureLayout(preview), "MinuteColumn").ScrollState!.Y);
        preview = Interact(preview, new(selectedHour.Id, "ScrollIntoView", TargetSurfaceId: sid));
        Assert.True(PartBox(DisclosureLayout(preview), "HourColumn").ScrollState!.Y > 50);
        preview = Interact(preview, new(Guid.Empty, "Escape"));
        Assert.Throws<PreviewInteractionException>(() => Interact(preview,
            new(hour.ObjectId, "ScrollTo", PointX: 0, PointY: 0, TargetSurfaceId: sid)));
        preview = Interact(preview, new(owner, "Click", Role: "InputEditor"));
        Assert.NotEqual(sid, DisclosureSurface(preview).InstanceId);
        Assert.Equal(hour.ScrollState.Y, PartBox(DisclosureLayout(preview), "HourColumn").ScrollState!.Y);
        Assert.Equal(original, JsonSerializer.Serialize(document));
        Assert.Equal(7, preview.Revision);
    }

    [Fact]
    public async Task SelectKeyboardNavigatesAndCommitsWithinTheSamePopup()
    {
        var (preview, document, owner) = await DisclosureFixture("Select", "a=Alpha\nb=Beta\nc=Gamma");
        var original = JsonSerializer.Serialize(document);
        preview = Interact(preview, new(owner, "KeyDown", "ArrowDown", "Trigger"));
        var initial = DisclosureSurface(preview).InstanceId;
        preview = Interact(preview, new(owner, "KeyDown", "End", "Trigger"));
        Assert.Equal(initial, DisclosureSurface(preview).InstanceId);
        Assert.Equal("c", preview.Session.DisclosureState(owner).ActiveKey);
        preview = Interact(preview, new(owner, "KeyDown", "Enter", "Trigger"));
        Assert.Equal("c", preview.Session.Values[owner]);
        Assert.Empty(preview.Session.OverlayInstances);
        Assert.Equal(original, JsonSerializer.Serialize(document));
    }

    [Fact]
    public async Task DatePickerKeyboardCrossesLeapDayWithoutPrematureCommit()
    {
        var (preview, document, owner) = await DisclosureFixture("DatePicker", "2024-02-28");
        var original = JsonSerializer.Serialize(document);
        preview = Interact(preview, new(owner, "KeyDown", "ArrowDown", "InputEditor"));
        preview = Interact(preview, new(owner, "KeyDown", "ArrowRight", "InputEditor"));
        Assert.Equal("2024-02-29", preview.Session.DisclosureState(owner).ActiveKey);
        Assert.False(preview.Session.Values.ContainsKey(owner));
        preview = Interact(preview, new(owner, "KeyDown", "ArrowRight", "InputEditor"));
        Assert.Equal("2024-03-01", preview.Session.DisclosureState(owner).ActiveKey);
        Assert.False(preview.Session.Values.ContainsKey(owner));
        preview = Interact(preview, new(owner, "KeyDown", "Enter", "InputEditor"));
        Assert.Equal("2024-03-01", preview.Session.Values[owner]);
        Assert.Empty(preview.Session.OverlayInstances);
        Assert.Equal(original, JsonSerializer.Serialize(document));
    }

    [Theory]
    [InlineData(false, TokenTheme.Light)]
    [InlineData(true, TokenTheme.Dark)]
    public async Task DatePickerFormattedInputAndOptionalTriggerPreserveIsoState(bool editableTemplate, TokenTheme theme)
    {
        var screen = Guid.NewGuid(); var owner = Guid.NewGuid(); var page = Guid.NewGuid();
        var profile = new VisualNodeProfile();
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])],
            [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, owner, "DatePicker");
        document = document with { Nodes = document.Nodes.Select(n => n.Id != owner ? n : n with
        {
            Properties = n.Properties.SetItem("value", new NodeStringValue("2024-02-28"))
                .SetItem("dateFormat", new NodeEnumValue("dd MMM yyyy"))
                .SetItem("minimumDate", new NodeStringValue("2024-02-01"))
                .SetItem("maximumDate", new NodeStringValue("2024-03-31"))
                .SetItem("width", new NodeNumberValue(260))
        }).ToArray() };
        if (editableTemplate)
            document = DefaultDisclosureTemplate.CreateEditableCopy(document, owner, Guid.NewGuid(), profile);
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));
        var original = JsonSerializer.Serialize(document);
        var created = await new DocumentPreviewFactory(new Authorization(), new Reader(document), profile, new NoRemoteReader())
            .CreateAsync(document.Id, 7, new(screen, null, null, theme, new(800, 600)), new("viewer"));
        Assert.Equal("OK", created.Code);
        var preview = created.Preview!;
        string Display()
        {
            var layout = preview.Data.ReadSessionLayout(preview.Session, 7, screen, null, 0, 100);
            Assert.Equal("OK", layout.Code);
            Assert.Empty(layout.Response!.Diagnostics);
            var editor = Assert.Single(layout.Response.RenderNodes!, n => n.DisclosurePart is { Role: "InputEditor" });
            Assert.Equal(editableTemplate, layout.Response.RenderNodes!.Any(n => n.DisclosurePart is { Role: "Trigger" }));
            return editor.DisclosureOwner!.DisplayValue;
        }
        Assert.Equal("28 Feb 2024", Display());
        if (editableTemplate)
        {
            preview = Interact(preview, new(owner, "KeyDown", "Space", "Trigger"));
            Assert.Single(preview.Session.OverlayInstances);
            preview = Interact(preview, new(owner, "KeyDown", "Enter", "Trigger"));
            Assert.Empty(preview.Session.OverlayInstances);
            Assert.False(preview.Session.Values.ContainsKey(owner));
        }
        // Trigger is a real separate button in an editable template and a
        // backwards-compatible alias for InputEditor in a legacy document.
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        Assert.Single(preview.Session.OverlayInstances);
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        Assert.Empty(preview.Session.OverlayInstances);
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        preview = Interact(preview, new(owner, "Click", Role: "CalendarDay", PartKey: "2024-02-29"));
        Assert.Equal("2024-02-29", preview.Session.Values[owner]);
        Assert.Equal("29 Feb 2024", Display());

        preview = Interact(preview, new(owner, "Change", "02 Mar 2024", "InputEditor"));
        Assert.Equal("2024-02-29", preview.Session.Values[owner]);
        Assert.Equal("02 Mar 2024", Display());
        preview = Interact(preview, new(owner, "Submit", Role: "InputEditor"));
        Assert.Equal("2024-03-02", preview.Session.Values[owner]);
        Assert.Equal("02 Mar 2024", Display());
        Assert.Equal("INVALID_DATE", Assert.Throws<PreviewInteractionException>(() =>
            Interact(preview, new(owner, "Submit", "01 Apr 2024", "InputEditor"))).Code);
        Assert.Equal("INVALID_DATE", Assert.Throws<PreviewInteractionException>(() =>
            Interact(preview, new(owner, "Change", "03 Mar 2024"))).Code);
        preview = Interact(preview, new(owner, "Change", "2024-03-03"));
        Assert.Equal("2024-03-03", preview.Session.Values[owner]);
        Assert.Equal("03 Mar 2024", Display());
        preview = Interact(preview, new(owner, "Click", Role: "ClearButton"));
        Assert.Equal("", preview.Session.Values[owner]);
        Assert.Equal("", Display());
        Assert.Equal(original, JsonSerializer.Serialize(document));
    }

    [Theory]
    [InlineData(7, 56, 9)]
    [InlineData(17, 51, 4)]
    [InlineData(60, 0, 1)]
    public async Task TimePickerStepDefinesTheSameChoicesForOpeningAndSelection(int step, int lastMinute, int count)
    {
        var (preview, document, owner) = await DisclosureFixture("TimePicker", "18:00", minuteStep: step);
        var original = JsonSerializer.Serialize(document);
        preview = Interact(preview, new(owner, "Click", Role: "InputEditor"));
        var popup = Assert.Single(preview.Session.OverlayInstances).ControlPopup!;
        var minutes = popup.SecondaryDynamicParts!;
        Assert.Equal(count, minutes.Count);
        Assert.Equal(Enumerable.Range(0, count).Select(i => (i * step).ToString("00", System.Globalization.CultureInfo.InvariantCulture)),
            minutes.Select(part => part.Key));
        Assert.All(minutes, part => Assert.True(part.Enabled));
        Assert.True(minutes[0].Selected);
        var target = minutes[^1];
        preview = Interact(preview, new(owner, "Click", Role: "HourOption", PartKey: "19"));
        Assert.False(preview.Session.Values.ContainsKey(owner));
        preview = Interact(preview, new(owner, "Click", Role: "MinuteOption", PartKey: target.Key));
        Assert.Equal($"19:{lastMinute:00}", preview.Session.Values[owner]);
        Assert.Empty(preview.Session.OverlayInstances);
        preview = Interact(preview, new(owner, "Click", Role: "InputEditor"));
        var reopened = Assert.Single(preview.Session.OverlayInstances).ControlPopup!.SecondaryDynamicParts!;
        Assert.Equal(target.Id, Assert.Single(reopened, p => p.Selected).Id);
        Assert.Equal(original, JsonSerializer.Serialize(document));
    }

    [Theory]
    [InlineData(TokenTheme.Light)]
    [InlineData(TokenTheme.Dark)]
    public async Task ColorPopupSwatchesFitAndActionsRemainAccessible(TokenTheme theme)
    {
        var (preview, _, owner) = await DisclosureFixture("ColorPicker", "#2F57BFFF", viewportHeight: 360, theme: theme, swatchCount: 64);
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        var layout = DisclosureLayout(preview);
        Assert.Empty(layout.Layout.Diagnostics);
        var swatches = layout.Nodes.Where(n => n.DisclosurePart?.Role == "PresetSwatch")
            .Select(n => layout.Layout.Boxes.Single(b => b.ObjectId == n.Id).Bounds).ToArray();
        Assert.Equal(64, swatches.Length);
        for (var i = 0; i < swatches.Length; i++)
            for (var j = i + 1; j < swatches.Length; j++)
            {
                var a = swatches[i]; var b = swatches[j];
                Assert.True(a.X + a.Width <= b.X + 0.01 || b.X + b.Width <= a.X + 0.01 ||
                    a.Y + a.Height <= b.Y + 0.01 || b.Y + b.Height <= a.Y + 0.01);
            }
        var popup = PartBox(layout, "Popup").Bounds;
        foreach (var role in new[] { "Apply", "Cancel" })
        {
            var action = PartBox(layout, role).Bounds;
            Assert.InRange(action.Y, popup.Y, popup.Y + popup.Height - action.Height + 0.01);
        }
        var content = layout.Layout.Boxes.Single(b => b.ObjectId == layout.Nodes.Single(n => n.Name == "ColorContent").Id);
        Assert.True(content.ScrollState!.MaximumY > 0);
        var first = layout.Layout.Boxes.Single(b => b.ObjectId == layout.Nodes.First(n => n.DisclosurePart?.Role == "PresetSwatch").Id);
        preview = Interact(preview, new(content.ObjectId, "ScrollBy", PointX: 0, PointY: 40, TargetSurfaceId: layout.SurfaceId));
        var after = DisclosureLayout(preview);
        Assert.Equal(40d, after.Layout.Boxes.Single(b => b.ObjectId == content.ObjectId).ScrollState!.Y);
        Assert.Equal(first.ViewportBounds!.Value.Y - 40, after.Layout.Boxes.Single(b => b.ObjectId == first.ObjectId).ViewportBounds!.Value.Y);
        Assert.Equal(PartBox(layout, "Apply").ViewportBounds, PartBox(after, "Apply").ViewportBounds);
        preview = Interact(preview, new(owner, "Change", "#FF0000FF", "HexEditor"));
        preview = Interact(preview, new(owner, "Click", Role: "Cancel"));
        Assert.Empty(preview.Session.OverlayInstances);
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        preview = Interact(preview, new(owner, "Change", "#FF0000FF", "HexEditor"));
        preview = Interact(preview, new(owner, "Click", Role: "Apply"));
        Assert.Empty(preview.Session.OverlayInstances);
        Assert.Equal("#FF0000FF", preview.Session.Values[owner]);
    }

    [Fact]
    public async Task CompactPopupFitsBelowAnchorAndRemeasuresAfterViewportChange()
    {
        var (preview, _, owner) = await DisclosureFixture("Select", "a=Alpha", y: 420);
        preview = Interact(preview, new(owner, "Click", Role: "Trigger"));
        Assert.Equal(OverlayPlacement.BottomStart, DisclosureSurface(preview).ActualPlacement);
        Assert.True(DisclosureSurface(preview).Bounds.Height < 140);
        preview = preview with { Session = preview.Session.WithPresentation(TokenTheme.Light, new(800, 470)) };
        Assert.Equal(OverlayPlacement.TopStart, DisclosureSurface(preview).ActualPlacement);
        Assert.True(DisclosureSurface(preview).Bounds.Y >= 0);
    }

    [Fact]
    public async Task ScrollableDisclosureInModalUsesItsOwnSurface()
    {
        var main = Guid.NewGuid(); var modal = Guid.NewGuid(); var trigger = Guid.NewGuid(); var select = Guid.NewGuid();
        var doc = new DocumentStructure(Guid.NewGuid(), [], [new(main, [], new(800, 600)), new(modal, [], new(420, 300))], []);
        doc = DocumentStructureEditor.AddNode(doc, main, trigger, "Button");
        doc = DocumentStructureEditor.AddNode(doc, modal, select, "Select");
        doc = doc with
        {
            Nodes = doc.Nodes.Select(n => n.Id != select ? n : n with
            {
                Properties = n.Properties.SetItem("x", new NodeNumberValue(20)).SetItem("y", new NodeNumberValue(20))
                    .SetItem("options", new NodeStringValue(string.Join("\n", Enumerable.Range(0, 40).Select(i => $"item{i}=Option {i}"))))
            }).ToArray(),
            Scenarios = [new(Guid.NewGuid(), main, trigger, PreviewEvent.Click,
                [new OpenOverlay(modal) { Configuration = new() { Modal = true, PlacementMode = OverlayPlacementMode.Center, Width = 420, Height = 300 } }])]
        };
        var created = await new DocumentPreviewFactory(new Authorization(), new Reader(doc), new VisualNodeProfile(), new NoRemoteReader())
            .CreateAsync(doc.Id, 7, new(main, null, null, TokenTheme.Light, new(800, 600)), new("viewer"));
        Assert.Equal("OK", created.Code);
        var preview = Interact(created.Preview!, new(trigger, "Click"));
        var modalId = preview.OverlaySurfaces.Single(s => s.Modal).InstanceId!.Value;
        preview = Interact(preview, new(select, "Click", Role: "Trigger", TargetSurfaceId: modalId));
        var layout = DisclosureLayout(preview);
        var host = PartBox(layout, "Popup");
        Assert.True(host.ScrollState!.MaximumY > 0);
        preview = Interact(preview, new(host.ObjectId, "ScrollTo", PointX: 0, PointY: 80, TargetSurfaceId: layout.SurfaceId));
        Assert.Equal(80d, PartBox(DisclosureLayout(preview), "Popup").ScrollState!.Y);
        foreach (var theme in new[] { TokenTheme.Dark, TokenTheme.Light })
        {
            preview = preview with { Session = preview.Session.WithPresentation(theme, preview.Session.Selection.Viewport) };
            Assert.Equal(theme, preview.Session.Selection.Theme);
            Assert.Equal(modalId, preview.OverlaySurfaces.Single(surface => surface.Modal).InstanceId);
            Assert.Equal(layout.SurfaceId, DisclosureLayout(preview).SurfaceId);
            Assert.Equal(80d, PartBox(DisclosureLayout(preview), "Popup").ScrollState!.Y);
        }
        Assert.Throws<PreviewInteractionException>(() => Interact(preview,
            new(host.ObjectId, "ScrollTo", PointX: 0, PointY: 0, TargetSurfaceId: modalId)));
        Assert.False(preview.OverlaySurfaces[0].Interactive);
    }

    [Fact]
    public async Task RepeaterDisclosureOccurrencesHaveIndependentPopupScroll()
    {
        var main = Guid.NewGuid(); var repeater = Guid.NewGuid(); var row = Guid.NewGuid();
        var select = Guid.NewGuid(); var empty = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var doc = new DocumentStructure(Guid.NewGuid(), [], [new(main, [], new(800, 600))], []);
        doc = DocumentStructureEditor.AddNode(doc, main, repeater, "Frame");
        doc = DocumentStructureEditor.AddNode(doc, repeater, row, "Frame");
        doc = DocumentStructureEditor.AddNode(doc, repeater, empty, "Text");
        doc = DocumentStructureEditor.AddNode(doc, row, select, "Select");
        var config = new NodeRepeater(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), row, empty, [])
            { ItemKey = "id", View = new() };
        doc = doc with
        {
            Datasets = [new(dataset, "Rows", """{"rows":[{"id":"a"},{"id":"b"}]}""")],
            Nodes = doc.Nodes.Select(n => n.Id == repeater ? n with
            {
                Repeater = config, Properties = n.Properties.SetItem("layout", new NodeEnumValue("Vertical"))
                    .SetItem("width", new NodeNumberValue(500)).SetItem("height", new NodeNumberValue(300))
            } : n.Id == row ? n with
            {
                Properties = n.Properties.SetItem("width", new NodeNumberValue(400)).SetItem("height", new NodeNumberValue(70))
            } : n.Id == select ? n with
            {
                Properties = n.Properties.SetItem("options", new NodeStringValue(string.Join("\n", Enumerable.Range(0, 40).Select(i => $"item{i}=Option {i}"))))
            } : n).ToArray()
        };
        var created = await new DocumentPreviewFactory(new Authorization(), new Reader(doc), new VisualNodeProfile(), new NoRemoteReader())
            .CreateAsync(doc.Id, 7, new(main, null, null, TokenTheme.Light, new(800, 600)), new("viewer"));
        Assert.Equal("OK", created.Code);
        var preview = created.Preview!;
        var a = preview.Session.ResolveCollectionNode(new(repeater, "s:a", select), Guid.Empty);
        var b = preview.Session.ResolveCollectionNode(new(repeater, "s:b", select), Guid.Empty);
        Assert.NotEqual(a, b);
        preview = Interact(preview, new(a, "Click", Role: "Trigger"));
        var layoutA = DisclosureLayout(preview);
        var rootA = PartBox(layoutA, "Popup");
        preview = Interact(preview, new(rootA.ObjectId, "ScrollTo", PointX: 0, PointY: 80, TargetSurfaceId: layoutA.SurfaceId));
        Assert.Equal(80d, PartBox(DisclosureLayout(preview), "Popup").ScrollState!.Y);
        foreach (var theme in new[] { TokenTheme.Dark, TokenTheme.Light })
        {
            preview = preview with { Session = preview.Session.WithPresentation(theme, preview.Session.Selection.Viewport) };
            Assert.Equal(layoutA.SurfaceId, DisclosureLayout(preview).SurfaceId);
            Assert.Equal(a, preview.Session.ResolveCollectionNode(new(repeater, "s:a", select), Guid.Empty));
            Assert.Equal(b, preview.Session.ResolveCollectionNode(new(repeater, "s:b", select), Guid.Empty));
            Assert.Equal(80d, PartBox(DisclosureLayout(preview), "Popup").ScrollState!.Y);
        }
        preview = Interact(preview, new(Guid.Empty, "Escape"));
        preview = Interact(preview, new(b, "Click", Role: "Trigger"));
        var layoutB = DisclosureLayout(preview);
        var rootB = PartBox(layoutB, "Popup");
        Assert.NotEqual(layoutA.SurfaceId, layoutB.SurfaceId);
        Assert.NotEqual(rootA.ObjectId, rootB.ObjectId);
        Assert.Equal(0d, rootB.ScrollState!.Y);
        Assert.Throws<PreviewInteractionException>(() => Interact(preview,
            new(rootA.ObjectId, "ScrollBy", PointX: 0, PointY: 20, TargetSurfaceId: layoutA.SurfaceId)));
    }

    [Fact]
    public async Task KeyedCollectionInteractionRetainsPerRecordInputsAcrossPagesAndUsesCurrentItem()
    {
        var main = Guid.NewGuid(); var owner = Guid.NewGuid(); var row = Guid.NewGuid();
        var input = Guid.NewGuid(); var edit = Guid.NewGuid(); var empty = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var selected = Guid.NewGuid(); var local = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(main, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, main, owner, "Frame");
        document = DocumentStructureEditor.AddNode(document, owner, row, "Frame");
        document = DocumentStructureEditor.AddNode(document, owner, empty, "Text");
        document = DocumentStructureEditor.AddNode(document, row, input, "TextInput");
        document = DocumentStructureEditor.AddNode(document, row, edit, "Button");
        var name = new DataBinding([new DataProperty("name")], ExpectedType: DataExpectedType.String);
        var config = new NodeRepeater(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), row, empty,
            [new(edit, "text", name)]) { ItemKey = "id", View = new() { Selection = CollectionSelectionMode.Multiple } };
        document = document with
        {
            Datasets = [new(dataset, "Users", """{"rows":[{"id":"a","name":"Alice"},{"id":"b","name":"Bob"}]}""")],
            PrototypeVariables = [new(selected, "selected", PrototypeValueType.String, PrototypeValue.From("")),
                new(local, "local", PrototypeValueType.String, PrototypeValue.From("unset")) { Scope = PrototypeVariableScope.Item }],
            Nodes = document.Nodes.Select(n => n.Id == owner ? n with
            {
                Repeater = config, Properties = n.Properties.SetItem("layout", new NodeEnumValue("Vertical"))
                    .SetItem("width", new NodeNumberValue(600)).SetItem("height", new NodeNumberValue(500))
            } : n).ToArray(),
            Scenarios = [new(Guid.NewGuid(), main, edit, PreviewEvent.Click,
                [new SetVariable(selected, new BehaviorItemReference(new([new DataProperty("name")], ExpectedType: DataExpectedType.String))),
                 new SetVariable(local, new BehaviorVariableReference(selected))])]
        };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var created = await factory.CreateAsync(document.Id, 7, new(main, null, null, TokenTheme.Light, new(800, 600)), new("viewer"));
        Assert.True(created.Preview is not null, created.Code + ": " + JsonSerializer.Serialize(created.PreviewDiagnostics ?? []));
        var preview = created.Preview!;
        var a = new PreviewCollectionAddress(owner, "s:a", input);
        var b = new PreviewCollectionAddress(owner, "s:b", input);
        var aId = preview.Session.ResolveCollectionNode(a, Guid.Empty);
        var bId = preview.Session.ResolveCollectionNode(b, Guid.Empty);
        Assert.NotEqual(aId, bId);
        void Interact(ControlInteraction action) => preview = preview with { Session = ControlInteractionEngine.Execute(preview, action).Session };
        Interact(new(Guid.Empty, "Change", "Alice draft") { CollectionAddress = a });
        Interact(new(Guid.Empty, "Change", "Bob draft") { CollectionAddress = b });
        Interact(new(Guid.Empty, "Click") { CollectionAddress = new(owner, "s:b", edit) });
        Assert.Equal(PrototypeValue.From("Bob"), preview.Session.VariableValues[selected]);
        Assert.Equal(PrototypeValue.From("Bob"), preview.Session.CollectionVariableValues(Guid.Empty, owner, "s:b")[local]);
        Assert.Equal(PrototypeValue.From("unset"), preview.Session.CollectionVariableValues(Guid.Empty, owner, "s:a")[local]);
        Interact(new(owner, "SelectCollectionItem", "s:b"));
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Interact(new(owner, "SetCollectionView", JsonSerializer.Serialize(config.View! with { PageSize = 1 }, json)));
        Assert.Throws<InvalidOperationException>(() => preview.Session.ResolveCollectionNode(b, Guid.Empty));
        var info = Assert.IsType<RepeaterCollectionInfo>(preview.Session.CollectionInfo(Guid.Empty, owner));
        Assert.Equal(2, info.SourceCount);
        Assert.Equal(2, info.FilteredCount);
        Assert.Equal(1, info.VisibleCount);
        Interact(new(owner, "SelectAllCollectionItems"));
        Assert.Equal(2, preview.Session.SelectedCollectionKeys(Guid.Empty, owner).Count);
        Assert.Equal(aId, preview.Session.ResolveCollectionNode(a, Guid.Empty));
        Interact(new(owner, "SetCollectionView", JsonSerializer.Serialize(config.View! with { PageSize = 1, PageIndex = 1 }, json)));
        Assert.Equal(bId, preview.Session.ResolveCollectionNode(b, Guid.Empty));
        Assert.Equal("Bob draft", preview.Session.PublicValues[bId]);
        Assert.Equal(PrototypeValue.From("Bob"), preview.Session.CollectionVariableValues(Guid.Empty, owner, "s:b")[local]);
        Assert.Contains("s:b", preview.Session.SelectedCollectionKeys(Guid.Empty, owner));
        Interact(new(owner, "SetCollectionView", JsonSerializer.Serialize(config.View! with { Sort = [new(name) { Descending = true }] }, json)));
        Assert.Equal(new[] { "s:b", "s:a" }, preview.Session.CollectionOccurrences(Guid.Empty, owner).Select(o => o.ItemKey).Distinct());
        Assert.Equal("Alice draft", preview.Session.PublicValues[aId]);
        Assert.Equal("Bob draft", preview.Session.PublicValues[bId]);
        foreach (var theme in new[] { TokenTheme.Dark, TokenTheme.Light })
        {
            preview = preview with { Session = preview.Session.WithPresentation(theme, preview.Session.Selection.Viewport) };
            Assert.Equal("Alice draft", preview.Session.PublicValues[aId]);
            Assert.Equal("Bob draft", preview.Session.PublicValues[bId]);
            Assert.Equal(new[] { "s:b", "s:a" }, preview.Session.CollectionOccurrences(Guid.Empty, owner).Select(o => o.ItemKey).Distinct());
        }
        Assert.Equal(7, preview.Revision);
        Assert.Equal(5, document.Nodes.Count);
        var revisedDocument = document with { Datasets = [new(dataset, "Users", """{"rows":[{"id":"a","name":"Alice"}]}""")] };
        var revisedFactory = new DocumentPreviewFactory(new Authorization(), new Reader(revisedDocument), new VisualNodeProfile(), new NoRemoteReader());
        var revised = (await revisedFactory.CreateAsync(document.Id, 7, new(main, null, null, TokenTheme.Light, new(800, 600)), new("viewer"))).Preview!;
        var refreshed = preview.Session.WithRevisionDefinition(revised.Session);
        Assert.False(refreshed.PublicValues.ContainsKey(bId));
        Assert.Equal("Alice draft", refreshed.PublicValues[aId]);
        Assert.DoesNotContain("s:b", refreshed.SelectedCollectionKeys(Guid.Empty, owner));
        Assert.Empty(refreshed.CollectionVariableValues(Guid.Empty, owner, "s:b"));
    }

    [Fact]
    public async Task DeclarativeCollectionActionsSharePreviewStateAndDoNotModifyDocument()
    {
        var main = Guid.NewGuid(); var owner = Guid.NewGuid(); var row = Guid.NewGuid();
        var checkbox = Guid.NewGuid(); var empty = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var search = Guid.NewGuid(); var next = Guid.NewGuid(); var selectAll = Guid.NewGuid();
        var searchAndSelect = Guid.NewGuid(); var pageSelect = Guid.NewGuid(); var sourceSelect = Guid.NewGuid(); var clear = Guid.NewGuid(); var reset = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(main, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, main, owner, "Frame");
        document = DocumentStructureEditor.AddNode(document, owner, row, "Frame");
        document = DocumentStructureEditor.AddNode(document, owner, empty, "Text");
        document = DocumentStructureEditor.AddNode(document, row, checkbox, "Checkbox");
        document = DocumentStructureEditor.AddNode(document, main, search, "TextInput");
        document = DocumentStructureEditor.AddNode(document, main, next, "Button");
        document = DocumentStructureEditor.AddNode(document, main, selectAll, "Button");
        document = DocumentStructureEditor.AddNode(document, main, searchAndSelect, "TextInput");
        document = DocumentStructureEditor.AddNode(document, main, pageSelect, "Button");
        document = DocumentStructureEditor.AddNode(document, main, sourceSelect, "Button");
        document = DocumentStructureEditor.AddNode(document, main, clear, "Button");
        document = DocumentStructureEditor.AddNode(document, main, reset, "Button");
        var name = new DataBinding([new DataProperty("name")], ExpectedType: DataExpectedType.String);
        var config = new NodeRepeater(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), row, empty, [])
        { ItemKey = "id", View = new() { SearchFields = [name], PageSize = 1, Selection = CollectionSelectionMode.Multiple } };
        document = document with
        {
            Datasets = [new(dataset, "Users", """{"rows":[{"id":"a","name":"Acaia\u00a0  Lu\u0301nar"},{"id":"b","name":"Bob"}]}""")],
            Nodes = document.Nodes.Select(n => n.Id == owner ? n with
            { Repeater = config, Properties = n.Properties.SetItem("layout", new NodeEnumValue("Vertical")) }
                : n.Id == checkbox ? n with { PrototypeBindings = n.PrototypeBindings.SetItem("checked",
                    new BehaviorCollectionReference(owner, CollectionStateField.IsItemSelected)) }
                : n).ToArray(),
            Scenarios = [
                new(Guid.NewGuid(), main, search, PreviewEvent.Change, [new CollectionAction(owner, CollectionActionOperation.SetSearch) { Expression = new BehaviorEventReference() }]),
                new(Guid.NewGuid(), main, next, PreviewEvent.Click, [new CollectionAction(owner, CollectionActionOperation.NextPage)]),
                new(Guid.NewGuid(), main, selectAll, PreviewEvent.Click, [new CollectionAction(owner, CollectionActionOperation.SelectAll) { Scope = CollectionSelectionScope.Filtered }]),
                new(Guid.NewGuid(), main, checkbox, PreviewEvent.Change, [new CollectionAction(owner, CollectionActionOperation.ToggleItem)]),
                new(Guid.NewGuid(), main, searchAndSelect, PreviewEvent.Change, [
                    new CollectionAction(owner, CollectionActionOperation.SetSearch) { Expression = new BehaviorEventReference() },
                    new CollectionAction(owner, CollectionActionOperation.SelectAll) { Scope = CollectionSelectionScope.Filtered }]),
                new(Guid.NewGuid(), main, pageSelect, PreviewEvent.Click, [new CollectionAction(owner, CollectionActionOperation.SelectAll) { Scope = CollectionSelectionScope.VisiblePage }]),
                new(Guid.NewGuid(), main, sourceSelect, PreviewEvent.Click, [new CollectionAction(owner, CollectionActionOperation.SelectAll) { Scope = CollectionSelectionScope.All }]),
                new(Guid.NewGuid(), main, clear, PreviewEvent.Click, [new CollectionAction(owner, CollectionActionOperation.ClearSelection)]),
                new(Guid.NewGuid(), main, reset, PreviewEvent.Click, [new ResetPreview()])
            ]
        };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var created = await factory.CreateAsync(document.Id, 7, new(main, null, null, TokenTheme.Light, new(800, 600)), new("viewer"));
        Assert.True(created.Preview is not null, created.Code + ": " + JsonSerializer.Serialize(created.PreviewDiagnostics ?? []));
        var preview = created.Preview!;
        void Interact(ControlInteraction action) => preview = preview with { Session = ControlInteractionEngine.Execute(preview, action).Session };
        Interact(new(selectAll, "Click"));
        Assert.Equal(2, preview.Session.SelectedCollectionKeys(Guid.Empty, owner).Count);
        Interact(new(next, "Click"));
        Assert.Equal(1, preview.Session.CollectionInfo(Guid.Empty, owner)!.PageIndex);
        Interact(new(Guid.Empty, "Click") { CollectionAddress = new(owner, "s:b", checkbox) });
        Assert.DoesNotContain("s:b", preview.Session.SelectedCollectionKeys(Guid.Empty, owner));
        foreach (var query in new[] { "Acaia Lunar", "  aCaIa   LÚNAR  ", "Acaia\tLunar" })
        {
            Interact(new(search, "Change", query));
            Assert.Equal("s:a", Assert.Single(preview.Session.CollectionInfo(Guid.Empty, owner)!.FilteredKeys));
            Assert.Equal(query, preview.Session.PublicValues[search]);
            Assert.Equal(query, preview.Session.ResolveCollectionView(Guid.Empty, owner, config.View)!.SearchText);
        }
        Interact(new(search, "Change", "Lunar Acaia"));
        Assert.Equal(0, preview.Session.CollectionInfo(Guid.Empty, owner)!.FilteredCount);
        Interact(new(search, "Change", " \t "));
        Assert.Equal(2, preview.Session.CollectionInfo(Guid.Empty, owner)!.FilteredCount);
        Interact(new(search, "Change", "Acaia Lunar"));
        Assert.Equal(0, preview.Session.CollectionInfo(Guid.Empty, owner)!.PageIndex);
        Assert.Equal(1, preview.Session.CollectionInfo(Guid.Empty, owner)!.FilteredCount);
        Assert.Contains("s:a", preview.Session.SelectedCollectionKeys(Guid.Empty, owner));
        Interact(new(clear, "Click"));
        Assert.Empty(preview.Session.SelectedCollectionKeys(Guid.Empty, owner));
        // Scope is evaluated after SetSearch, not from the projection at the start of the event.
        Interact(new(searchAndSelect, "Change", "Bob"));
        Assert.Equal("s:b", Assert.Single(preview.Session.SelectedCollectionKeys(Guid.Empty, owner)));
        Interact(new(clear, "Click"));
        Interact(new(pageSelect, "Click"));
        Assert.Equal("s:b", Assert.Single(preview.Session.SelectedCollectionKeys(Guid.Empty, owner)));
        Interact(new(sourceSelect, "Click"));
        Assert.Equal(2, preview.Session.SelectedCollectionKeys(Guid.Empty, owner).Count);
        Interact(new(reset, "Click"));
        Assert.Empty(preview.Session.SelectedCollectionKeys(Guid.Empty, owner));
        Assert.Equal(2, preview.Session.CollectionInfo(Guid.Empty, owner)!.FilteredCount);
        Assert.Equal(7, preview.Revision);
        Assert.Equal(config.View, document.Nodes.Single(n => n.Id == owner).Repeater!.View);
    }

    [Theory]
    [InlineData(OverlayOutsideClickPolicy.DismissAndConsume, false)]
    [InlineData(OverlayOutsideClickPolicy.DismissAndPassThrough, true)]
    public async Task ConfiguredOverlayUsesReferenceGeometryAndOutsideClickPolicy(
        OverlayOutsideClickPolicy policy, bool passesClick)
    {
        var main = Guid.NewGuid(); var popup = Guid.NewGuid();
        var trigger = Guid.NewGuid(); var other = Guid.NewGuid(); var input = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(main, [], new(300, 200)), new(popup, [], new(100, 80))], []);
        document = DocumentStructureEditor.AddNode(document, main, trigger, "Button");
        document = DocumentStructureEditor.AddNode(document, main, other, "Button");
        document = DocumentStructureEditor.AddNode(document, main, input, "TextInput");
        document = document with
        {
            Nodes = document.Nodes.Select(n => n.Id == trigger ? n with
            {
                Properties = n.Properties.SetItem("x", new NodeNumberValue(270)).SetItem("y", new NodeNumberValue(160))
                    .SetItem("width", new NodeNumberValue(20)).SetItem("height", new NodeNumberValue(20))
                    .SetItem("widthMode", new NodeEnumValue("Fixed")).SetItem("heightMode", new NodeEnumValue("Fixed"))
            } : n).ToArray(),
            Scenarios = [
                new(Guid.NewGuid(), main, trigger, PreviewEvent.Click,
                    [new OpenOverlay(popup) { Configuration = new() {
                        Modal = false, PlacementMode = OverlayPlacementMode.Anchor, Placement = OverlayPlacement.BottomStart,
                        OutsideClickPolicy = policy, Width = 100, Height = 80
                    }}]),
                new(Guid.NewGuid(), main, other, PreviewEvent.Click, [new SetDemoValue(input, "passed")])
            ]
        };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var preview = (await factory.CreateAsync(document.Id, 7,
            new(main, null, null, TokenTheme.Light, new(300, 200)), new("viewer"))).Preview!;
        preview = preview with { Session = ControlInteractionEngine.Execute(preview, new(trigger, "Click")).Session };
        Assert.Equal(2, preview.OverlaySurfaces.Count);
        Assert.True(preview.OverlaySurfaces[0].Interactive);
        var overlay = preview.OverlaySurfaces[1];
        Assert.Equal(OverlayPlacement.TopStart, overlay.ActualPlacement);
        Assert.Equal(new LayoutRect(200, 80, 100, 80), overlay.Bounds);
        var dismissed = ControlInteractionEngine.Execute(preview, new(other, "Click"));
        Assert.Empty(dismissed.Session.OverlayInstances);
        Assert.Equal(passesClick, dismissed.Session.Values.ContainsKey(input));
        if (passesClick) Assert.Equal("passed", dismissed.Session.Values[input]);
        var escaped = ControlInteractionEngine.Execute(preview, new(Guid.Empty, "Escape"));
        Assert.Empty(escaped.Session.OverlayInstances);
    }

    [Fact]
    public async Task ContextMenuUsesEventCoordinatesAndResolvesBackdropByTheme()
    {
        var main = Guid.NewGuid(); var popup = Guid.NewGuid();
        var trigger = Guid.NewGuid(); var token = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(main, [], new(300, 200)), new(popup, [], new(100, 80))], []);
        document = DocumentStructureEditor.AddNode(document, main, trigger, "Button");
        document = document with
        {
            Tokens = [new DesignToken(token, "Backdrop", TokenType.Color, new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = new LiteralTokenValue(new ColorValue(10, 20, 30, 128)),
                [TokenTheme.Dark] = new LiteralTokenValue(new ColorValue(20, 30, 40, 192))
            })],
            Scenarios = [
                new(Guid.NewGuid(), main, trigger, PreviewEvent.ContextMenu,
                    [new OpenOverlay(popup) { Configuration = new() {
                        Modal = false, PlacementMode = OverlayPlacementMode.Point,
                        Placement = OverlayPlacement.BottomStart, UseEventPoint = true, BackdropTokenId = token
                    }}])
            ]
        };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var preview = (await factory.CreateAsync(document.Id, 7,
            new(main, null, null, TokenTheme.Light, new(300, 200)), new("viewer"))).Preview!;
        Assert.Throws<InvalidOperationException>(() => ControlInteractionEngine.Execute(preview, new(trigger, "ContextMenu")));
        var visual = ControlInteractionEngine.Execute(preview, new(trigger, "Hover"));
        Assert.Empty(visual.Session.OverlayInstances);
        var opened = ControlInteractionEngine.Execute(preview, new(trigger, "ContextMenu", PointX: 75, PointY: 40));
        preview = preview with { Session = opened.Session };
        Assert.Equal(new LayoutRect(75, 40, 100, 80), preview.OverlaySurfaces[1].Bounds);
        Assert.Equal("#0A141E80", preview.OverlaySurfaces[1].BackdropColor);
        var dark = preview with { Session = preview.Session.WithPresentation(TokenTheme.Dark, new(300, 200)) };
        Assert.Equal("#141E28C0", dark.OverlaySurfaces[1].BackdropColor);
        Assert.Contains(new DesignResourceDependencies(document).Usages("token", token), usage => usage.Kind == "overlayBackdrop");
        var replay = await factory.ReplayAsync(document.Id, 7, preview.Session.Selection,
            [new(trigger, PreviewEvent.ContextMenu, PointX: 75, PointY: 40, TargetSurfaceId: Guid.Empty)], new("viewer"));
        Assert.Equal(preview.OverlaySurfaces[1].Bounds, replay.Preview!.OverlaySurfaces[1].Bounds);
    }

    [Fact]
    public async Task ResponsiveBreakpointsFollowOverlayViewportAndPreserveSharedControlState()
    {
        var main = Guid.NewGuid(); var overlay = Guid.NewGuid(); var trigger = Guid.NewGuid();
        var input = Guid.NewGuid(); var button = Guid.NewGuid(); var select = Guid.NewGuid();
        var desktop = Guid.NewGuid(); var mobile = Guid.NewGuid(); var overlayRange = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(main, [], new(800, 600)), new(overlay, [], new(300, 240))], []);
        document = DocumentStructureEditor.AddNode(document, main, trigger, "Button");
        document = DocumentStructureEditor.AddNode(document, main, input, "TextInput");
        document = DocumentStructureEditor.AddNode(document, overlay, button, "Button");
        document = DocumentStructureEditor.AddNode(document, overlay, select, "Select");
        document = document with
        {
            Screens = document.Screens.Select(s => s.Id == main ? s with
            {
                Variants =
                [
                    new(desktop, "Manual", [new(input, "width", new NodeNumberValue(240))]),
                    new(mobile, "Mobile", [new(input, "width", new NodeNumberValue(120))]) { WidthRange = new(null, 600) }
                ]
            } : s with
            {
                Variants = [new(overlayRange, "Compact overlay", [new(button, "enabled", new NodeBooleanValue(false)),
                    new(select, "width", new NodeNumberValue(150))]) { WidthRange = new(null, 400) }]
            }).ToArray(),
            Scenarios = [new(Guid.NewGuid(), main, trigger, PreviewEvent.Click,
                [new OpenOverlay(overlay) { Configuration = new() { Width = 300, Height = 240, Modal = false } }])]
        };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var preview = (await factory.CreateAsync(document.Id, 7,
            new(main, desktop, null, TokenTheme.Light, new(800, 600)), new("viewer"))).Preview!;
        preview = preview with { Session = preview.Session.WithInput(input, "Preserved") };
        var compact = preview with { Session = preview.Session.WithPresentation(TokenTheme.Dark, new(390, 600)) };
        Assert.Equal(desktop, compact.Session.Selection.VariantId);
        Assert.Equal("Preserved", compact.Session.Values[input]);
        var layout = compact.Data.ReadSessionLayout(compact.Session, 7, main, null, 0, 100).Response!;
        Assert.Equal(mobile, layout.ActiveBreakpointId);
        Assert.Equal(120, layout.Boxes.Single(b => b.ObjectId == input).Bounds.Width);
        var opened = ControlInteractionEngine.Execute(preview, new(trigger, "Click"));
        preview = preview with { Session = opened.Session };
        var surface = preview.OverlaySurfaces.Single(s => s.ScreenId == overlay);
        Assert.Equal(300, surface.Bounds.Width);
        var overlayLayout = preview.Data.ReadSessionLayout(preview.Session, 7, overlay, surface.InstanceId, 0, 100).Response!;
        Assert.Equal(overlayRange, overlayLayout.ActiveBreakpointId);
        Assert.Equal(150, overlayLayout.Boxes.Single(b => b.ObjectId == select).Bounds.Width);
        Assert.Equal("PREVIEW_CONTROL_DISABLED", Assert.Throws<PreviewInteractionException>(() =>
            ControlInteractionEngine.Execute(preview, new(button, "Click", TargetSurfaceId: surface.InstanceId))).Code);
        // The dynamic popup's sizing must not recurse into the responsive overlay projection.
        var popupOpened = ControlInteractionEngine.Execute(preview, new(select, "Click", Role: "Trigger", TargetSurfaceId: surface.InstanceId));
        preview = preview with { Session = popupOpened.Session };
        var popupSurface = preview.OverlaySurfaces.Single(s => s.ContentSource == "ControlTemplatePart");
        Assert.NotEmpty(preview.Data.ReadSessionLayout(preview.Session, 7, overlay, popupSurface.InstanceId, 0, 100).Response!.Boxes);
    }

    [Fact]
    public async Task InteractionEnginePreservesReplayAndSeparatesVisualStateFromScenarios()
    {
        var screen = Guid.NewGuid();
        var popup = Guid.NewGuid();
        var button = Guid.NewGuid();
        var input = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [],
            [new(screen, [], new(800, 600)), new(popup, [], new(200, 120))], []);
        document = DocumentStructureEditor.AddNode(document, screen, button, "Button");
        document = DocumentStructureEditor.AddNode(document, screen, input, "TextInput");
        document = document with { Scenarios = [
            new(Guid.NewGuid(), screen, button, PreviewEvent.Click, [new SetDemoValue(input, "clicked")]),
            new(Guid.NewGuid(), screen, button, PreviewEvent.Focus,
                [new OpenOverlay(popup) { Configuration = new() { Modal = false } }])
        ] };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var selection = new PreviewSelection(screen, null, null, TokenTheme.Light, new(800, 600));
        var preview = (await factory.CreateAsync(document.Id, 7, selection, new("viewer"))).Preview!;
        var visual = ControlInteractionEngine.Execute(preview, new(button, "Hover"));
        Assert.Empty(visual.Scenarios);
        Assert.Empty(visual.Session.Values);
        Assert.Equal("ClickSurface", Assert.Single(visual.PartStates).Role);
        var focusedVisual = ControlInteractionEngine.Execute(preview, new(button, "Focused"));
        Assert.Empty(focusedVisual.Session.OverlayInstances);
        var focusScenario = ControlInteractionEngine.Execute(preview, new(button, "Focus"));
        Assert.Single(focusScenario.Session.OverlayInstances);
        var clicked = ControlInteractionEngine.Execute(preview, new(button, "Click", Role: "ClickSurface"), visual.PartStates);
        Assert.Single(clicked.Scenarios);
        Assert.Equal("clicked", clicked.Session.Values[input]);
        var replay = await factory.ReplayAsync(document.Id, 7, selection, [new(button, PreviewEvent.Click)], new("viewer"));
        Assert.Equal(clicked.Session.Values[input], replay.Preview!.Session.Values[input]);
        var f = new Fixture();
        var legacy = (await f.Create(f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Hover, new SetDemoValue(f.Child, "hovered"))
        ] })).Preview!;
        var hoverReplay = ControlInteractionEngine.ExecuteReplay(legacy, new(f.Node, PreviewEvent.Hover));
        Assert.Equal("hovered", hoverReplay.Session.Values[f.Child]);
        Assert.Throws<PreviewInteractionException>(() => ControlInteractionEngine.Execute(preview,
            new(button, "SetState", "Disabled"), visual.PartStates));
        Assert.Single(visual.PartStates);
        Assert.Empty(preview.Session.Values);
    }

    [Theory]
    [InlineData(0, "Decrement")]
    [InlineData(100, "Increment")]
    public async Task HoverAtNumericBoundaryDoesNotActOrChangeVisualState(int boundary, string role)
    {
        var screen = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, owner, "NumericInput");
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var selection = new PreviewSelection(screen, null, null, TokenTheme.Light, new(800, 600));
        var preview = (await factory.CreateAsync(document.Id, 7, selection, new("viewer"))).Preview!;
        preview = preview with { Session = preview.Session.WithNumericInput(owner, boundary) };

        var result = ControlInteractionEngine.Execute(preview, new(owner, "Hover", Role: role));

        Assert.Same(preview.Session, result.Session);
        Assert.Empty(result.PartStates);
        Assert.Empty(result.Scenarios);
        Assert.Equal(role, result.Role);
        var click = Assert.Throws<PreviewInteractionException>(() =>
            ControlInteractionEngine.Execute(preview, new(owner, "Click", Role: role)));
        Assert.Equal("NUMERIC_RANGE_LIMIT", click.Code);
    }

    [Fact]
    public async Task ToggleActionsUseOneTransitionAndDispatchChangeOnlyWhenValueChanges()
    {
        var screen = Guid.NewGuid(); var checkbox = Guid.NewGuid(); var radioA = Guid.NewGuid();
        var radioB = Guid.NewGuid(); var toggle = Guid.NewGuid(); var disabled = Guid.NewGuid();
        var observer = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, checkbox, "Checkbox");
        document = DocumentStructureEditor.AddNode(document, screen, radioA, "RadioButton");
        document = DocumentStructureEditor.AddNode(document, screen, radioB, "RadioButton");
        document = DocumentStructureEditor.AddNode(document, screen, toggle, "Switch");
        document = DocumentStructureEditor.AddNode(document, screen, disabled, "Switch");
        document = DocumentStructureEditor.AddNode(document, screen, observer, "TextInput");
        document = document with
        {
            Nodes = document.Nodes.Select(n => n.Id == checkbox
                ? n with { Properties = n.Properties.SetItem("allowIndeterminate", new NodeBooleanValue(true)) }
                : n.Id == radioA
                    ? n with { Properties = n.Properties.SetItem("checked", new NodeBooleanValue(true)) }
                    : n.Id == disabled
                        ? n with { Properties = n.Properties.SetItem("enabled", new NodeBooleanValue(false)) } : n).ToArray(),
            Scenarios = [
                new(Guid.NewGuid(), screen, checkbox, PreviewEvent.Change, [new SetDemoValue(observer, "checkbox")]),
                new(Guid.NewGuid(), screen, radioA, PreviewEvent.Change, [new SetDemoValue(observer, "radioA")]),
                new(Guid.NewGuid(), screen, radioB, PreviewEvent.Change, [new SetDemoValue(observer, "radioB")]),
                new(Guid.NewGuid(), screen, toggle, PreviewEvent.Change, [new SetDemoValue(observer, "switch")])
            ]
        };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var selection = new PreviewSelection(screen, null, null, TokenTheme.Light, new(800, 600));
        var preview = (await factory.CreateAsync(document.Id, 7, selection, new("viewer"))).Preview!;
        ControlInteractionResult Execute(ControlInteraction interaction)
        {
            var result = ControlInteractionEngine.Execute(preview, interaction);
            preview = preview with { Session = result.Session };
            return result;
        }

        foreach (var value in new[] { "true", "indeterminate", "false" })
        {
            var changed = Execute(new(checkbox, "Click", Role: "ClickSurface"));
            Assert.Single(changed.Scenarios);
            Assert.Equal(value, changed.Session.Values[checkbox]);
        }
        Assert.Empty(Execute(new(checkbox, "Change", "false")).Scenarios);
        Assert.Empty(Execute(new(radioA, "Click")).Scenarios);
        var selected = Execute(new(radioB, "Click", Role: "ClickSurface"));
        Assert.Single(selected.Scenarios);
        Assert.Equal("true", selected.Session.Values[radioB]);
        Assert.Equal("false", selected.Session.Values[radioA]);
        Assert.Equal("radioB", selected.Session.Values[observer]);
        Assert.Empty(Execute(new(radioB, "Click")).Scenarios);
        Assert.Single(Execute(new(toggle, "Click")).Scenarios);
        Assert.Equal("true", preview.Session.Values[toggle]);
        Assert.Empty(Execute(new(toggle, "Change", "true", "ClickSurface")).Scenarios);
        Assert.Single(Execute(new(toggle, "Change", "false")).Scenarios);
        Assert.Throws<PreviewInteractionException>(() => Execute(new(disabled, "Click")));
        Assert.Throws<InvalidOperationException>(() => Execute(new(toggle, "Change", "indeterminate")));
        Assert.Equal("false", preview.Session.Values[toggle]);
        Assert.False(preview.Session.Values.ContainsKey(disabled));
    }

    [Fact]
    public async Task TextInputPatternChecksWholeValueWithoutRejectingInputOrBlockingNavigation()
    {
        var screen = Guid.NewGuid(); var next = Guid.NewGuid(); var input = Guid.NewGuid();
        var plain = Guid.NewGuid(); var forced = Guid.NewGuid(); var button = Guid.NewGuid();
        var doc = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [], new(800, 600)), new(next, [], new(800, 600))], []);
        foreach (var id in new[] { input, plain, forced })
            doc = DocumentStructureEditor.AddNode(doc, screen, id, "TextInput");
        doc = DocumentStructureEditor.SetNodeProperty(doc, input, "validationPattern", new NodeStringValue("[0-9]{5}"));
        doc = DocumentStructureEditor.SetNodeProperty(doc, forced, "validationPattern", new NodeStringValue("[0-9]{5}"));
        doc = DocumentStructureEditor.SetNodeProperty(doc, forced, "invalid", new NodeBooleanValue(true));
        doc = DocumentStructureEditor.AddNode(doc, screen, button, "Button");
        doc = doc with { Scenarios = [new(Guid.NewGuid(), screen, button, PreviewEvent.Click, [new Navigate(next)])] };
        var profile = new VisualNodeProfile();
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(doc), profile, new NoRemoteReader());
        var selection = new PreviewSelection(screen, null, null, TokenTheme.Light, new(800, 600));
        var preview = (await factory.CreateAsync(doc.Id, 7, selection, new("viewer"))).Preview!;
        TextInputPartOccurrence Part(Guid id) => PreviewRuntimeProjection.Create(doc, profile, preview.Session)
            .Nodes.Single(n => n.TextInputPart?.ControlId == id && n.TextInputPart.Role == "InputEditor").TextInputPart!;

        void Change(Guid id, string value)
        {
            preview = preview with { Session = ControlInteractionEngine.Execute(preview, new(id, "Change", value, "InputEditor")).Session };
            Assert.Equal(value, preview.Session.Values[id]);
        }

        Assert.False(Part(input).Invalid);
        Change(plain, "ABCDE");
        Assert.False(Part(plain).Invalid);
        Change(forced, "01234");
        Assert.True(Part(forced).Invalid);
        foreach (var value in new[] { "ABCDE", "A01234", "012345", "01234\n", "   " })
        {
            Change(input, value);
            var part = Part(input);
            Assert.Equal(value, part.Value);
            Assert.True(part.Invalid);
            Assert.True(part.State.HasFlag(ControlVisualState.Invalid));
        }
        Change(input, "01234");
        Assert.False(Part(input).Invalid);
        Change(input, "");
        Assert.True(Part(input).Invalid);
        var navigated = ControlInteractionEngine.Execute(preview, new(button, "Click"));
        Assert.Equal(next, navigated.Session.Selection.ScreenId);
    }

    [Fact]
    public async Task PasswordValuesAreInternalEvenAfterVariantChangeAndReplaySerialization()
    {
        var screen = Guid.NewGuid(); var input = Guid.NewGuid(); var variant = Guid.NewGuid();
        var plain = Guid.NewGuid(); var trigger = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, input, "TextInput");
        document = DocumentStructureEditor.AddNode(document, screen, plain, "TextInput");
        document = DocumentStructureEditor.AddNode(document, screen, trigger, "Button");
        const string secret = "Distinct-preview-secret-61209";
        document = document with
        {
            Screens = document.Screens.Select(s => s with
            {
                Variants = [new(variant, "Password", [new(input, "inputType", new NodeEnumValue("Password"))])]
            }).ToArray(),
            Scenarios = [new(Guid.NewGuid(), screen, trigger, PreviewEvent.Click, [new SetDemoValue(input, secret)])]
        };
        var selection = new PreviewSelection(screen, variant, null, TokenTheme.Light, new(800, 600));
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), new VisualNodeProfile(), new NoRemoteReader());
        var preview = (await factory.CreateAsync(document.Id, 7, selection, new("viewer"))).Preview!;
        var session = preview.Session.WithInput(input, secret).WithInput(plain, "public");
        Assert.Equal(secret, session.Values[input]);
        Assert.Equal(new string('•', secret.Length), session.PublicValues[input]);
        Assert.Equal("public", session.PublicValues[plain]);
        Assert.Contains(input, session.RedactedValueIds);
        var switched = session.Select(selection with { VariantId = null });
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(switched));
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(preview with { Session = switched }));
        var replay = await factory.ReplayAsync(document.Id, 7, selection, [new(trigger, PreviewEvent.Click)], new("viewer"));
        Assert.Equal(secret, replay.Preview!.Session.Values[input]);
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(replay.Preview));
    }

    [Fact]
    public async Task TemplateTextInputAndSliderKeepValuesOnTheOwnerAndRejectProgressInteraction()
    {
        var screen = Guid.NewGuid(); var library = Guid.NewGuid(); var input = Guid.NewGuid(); var plain = Guid.NewGuid();
        var root = Guid.NewGuid(); var editor = Guid.NewGuid(); var clear = Guid.NewGuid();
        var slider = Guid.NewGuid(); var progress = Guid.NewGuid(); var definition = Guid.NewGuid();
        var doc = new DocumentStructure(Guid.NewGuid(), [], [new(screen, [], new(800, 600)), new(library, [], new(400, 200))], []);
        foreach (var (id, kind) in new[] { (input, "TextInput"), (plain, "TextInput"), (slider, "Slider"), (progress, "ProgressBar") })
            doc = DocumentStructureEditor.AddNode(doc, screen, id, kind);
        doc = DocumentStructureEditor.AddNode(doc, library, root, "Frame");
        doc = DocumentStructureEditor.AddNode(doc, root, editor, "TextInput");
        doc = DocumentStructureEditor.AddNode(doc, root, clear, "Ellipse");
        var template = new ComponentDefinition(definition, "Input", "", root, [], [], [])
        {
            ControlTemplate = new("TextInput", new Dictionary<Guid, string> { [editor] = "InputEditor", [clear] = "ClearButton" })
        };
        doc = doc with
        {
            ComponentDefinitions = [template],
            Nodes = doc.Nodes.Select(n => n.Id == input ? n with
            {
                Properties = n.Properties.SetItem("inputType", new NodeEnumValue("Password")),
                ControlTemplate = new(new(new(definition, new Dictionary<Guid, string>(), []), new Dictionary<Guid, ComponentValue>()),
                    new Dictionary<string, ControlTemplateUse>())
            } : n).ToArray(),
            Scenarios = [
                new(Guid.NewGuid(), screen, input, PreviewEvent.Change, [new SetDemoValue(plain, "changed")]),
                new(Guid.NewGuid(), screen, slider, PreviewEvent.Change, [new SetDemoValue(progress, "75")])
            ]
        };
        var profile = new VisualNodeProfile();
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(doc), profile, new NoRemoteReader());
        var selection = new PreviewSelection(screen, null, null, TokenTheme.Light, new(800, 600));
        var created = await factory.CreateAsync(doc.Id, 7, selection, new("viewer"));
        Assert.Equal("OK", created.Code);
        var preview = created.Preview!;
        ControlInteractionResult Execute(ControlInteraction interaction)
        {
            var result = ControlInteractionEngine.Execute(preview, interaction);
            preview = preview with { Session = result.Session };
            return result;
        }
        const string secret = "typed-private-123";
        var typed = Execute(new(input, "Change", secret, "InputEditor"));
        Assert.Single(typed.Scenarios);
        Assert.Equal(secret, typed.Session.Values[input]);
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(typed.Session));
        var projected = PreviewRuntimeProjection.Create(doc, profile, typed.Session);
        var part = projected.Nodes.Single(n => n.TextInputPart?.ControlId == input && n.TextInputPart.Role == "InputEditor");
        Assert.Equal(new string('•', secret.Length), part.TextInputPart!.Value);
        Assert.Empty(Execute(new(input, "Change", secret)).Scenarios);
        Assert.Single(Execute(new(input, "Click", Role: "ClearButton")).Scenarios);
        Assert.Equal("", preview.Session.Values[input]);
        Assert.Empty(Execute(new(input, "Click", Role: "ClearButton")).Scenarios);
        Assert.Single(Execute(new(slider, "Change", "70", "SliderSurface")).Scenarios);
        Assert.Equal("75", preview.Session.Values[progress]);
        Assert.Empty(Execute(new(slider, "Change", "70")).Scenarios);
        Assert.Throws<PreviewInteractionException>(() => Execute(new(progress, "Change", "30")));
        Assert.Equal("75", preview.Session.Values[progress]);
    }

    [Fact]
    public async Task RepeatedComponentPublicInteractionSelectsItsOwnRecord()
    {
        var page = Guid.NewGuid(); var library = Guid.NewGuid(); var screen = Guid.NewGuid();
        var root = Guid.NewGuid(); var button = Guid.NewGuid(); var owner = Guid.NewGuid();
        var row = Guid.NewGuid(); var empty = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var point = Guid.NewGuid(); var componentId = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [library, screen])],
            [new(library, [], new(800, 600)), new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, library, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, root, button, "Button");
        source = DocumentStructureEditor.AddNode(source, screen, owner, "Frame");
        source = DocumentStructureEditor.AddNode(source, owner, empty, "Text");
        var component = new ComponentDefinition(componentId, "Card", "", root, [], [], [])
        {
            InteractionPoints = [new(point, "Select", button, PreviewEvent.Click)]
        };
        source = source with { ComponentDefinitions = [component] };
        source = DocumentStructureEditor.InsertComponentInstance(source, owner, 0,
            new NodeStructure(row, "Frame", []),
            new ComponentInstance(row, componentId, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()));
        var fixture = """{"rows":[{"id":"a","title":"Alpha"},{"id":"b","title":"Beta"}]}""";
        source = source with
        {
            Datasets = [new(dataset, "News", fixture)],
            Nodes = source.Nodes.Select(n => n.Id == owner ? n with
            {
                Repeater = new NodeRepeater(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), row, empty, [])
                { ItemKey = "id", View = new() { Selection = CollectionSelectionMode.Single } },
                Properties = n.Properties.SetItem("layout", new NodeEnumValue("Vertical"))
            } : n).ToArray(),
            Scenarios = [
                new PreviewScenario(Guid.NewGuid(), screen, row, PreviewEvent.Click,
                    [new CollectionAction(owner, CollectionActionOperation.SelectItem)]) { InteractionPointId = point }
            ]
        };
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(source, profile));
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), profile, new NoRemoteReader());
        var started = await factory.CreateAsync(source.Id, 7, new(screen, null, null, TokenTheme.Light, new(800, 600)), new("viewer"));
        Assert.Equal("OK", started.Code);
        var preview = started.Preview!;
        var firstButton = preview.Session.ResolveCollectionNode(new(owner, "s:a", button), Guid.Empty);
        var secondButton = preview.Session.ResolveCollectionNode(new(owner, "s:b", button), Guid.Empty);
        Assert.NotEqual(firstButton, secondButton);
        var first = ControlInteractionEngine.Execute(preview, new(firstButton, "Click")).Session;
        Assert.Equal("s:a", Assert.Single(first.SelectedCollectionKeys(Guid.Empty, owner)));
        var second = ControlInteractionEngine.Execute(preview with { Session = first }, new(secondButton, "Click")).Session;
        Assert.Equal("s:b", Assert.Single(second.SelectedCollectionKeys(Guid.Empty, owner)));
        Assert.Equal("s:a", Assert.Single(first.SelectedCollectionKeys(Guid.Empty, owner)));
        Assert.Equal(point, Assert.Single(second.ActionTrace, a => a.Type == "interactionPoint").InteractionPointId);
    }

    [Fact]
    public async Task PublicInteractionPointRoutesToConsumerAndPreservesStableIdentity()
    {
        var page = Guid.NewGuid(); var library = Guid.NewGuid(); var screen = Guid.NewGuid();
        var root = Guid.NewGuid(); var button = Guid.NewGuid(); var first = Guid.NewGuid();
        var second = Guid.NewGuid(); var input = Guid.NewGuid(); var point = Guid.NewGuid();
        var scenario = Guid.NewGuid(); var componentId = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [library, screen])],
            [new(library, [], new(800, 600)), new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, library, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, root, button, "Button");
        source = DocumentStructureEditor.AddNode(source, screen, input, "TextInput");
        var component = new ComponentDefinition(componentId, "Card", "", root, [], [], [])
        {
            InteractionPoints = [new(point, "Open", button, PreviewEvent.Click)]
        };
        source = source with { ComponentDefinitions = [component] };
        foreach (var id in new[] { first, second })
            source = DocumentStructureEditor.InsertComponentInstance(source, screen,
                source.Screens.Single(s => s.Id == screen).ChildIds.Count,
                new NodeStructure(id, "Frame", []),
                new ComponentInstance(id, componentId, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()));
        source = source with
        {
            Scenarios = [
                new PreviewScenario(scenario, screen, first, PreviewEvent.Click, [new SetDemoValue(input, "first")]) { InteractionPointId = point },
                new PreviewScenario(Guid.NewGuid(), screen, second, PreviewEvent.Click, [new SetDemoValue(input, "second")]) { InteractionPointId = point }
            ]
        };
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(source, profile));
        var renamed = source with { ComponentDefinitions = [component with { InteractionPoints = [component.InteractionPoints![0] with { Name = "Renamed" }] }] };
        Assert.Empty(DocumentStructureValidator.Validate(renamed, profile));
        Assert.NotEmpty(DocumentStructureValidator.Validate(source with { ComponentDefinitions = [component with { InteractionPoints = [] }] }, profile));
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(renamed), profile, new NoRemoteReader());
        var result = await factory.CreateAsync(source.Id, 7, new(screen, null, null, TokenTheme.Light, new(800, 600)), new("viewer"));
        Assert.Equal("OK", result.Code);
        var preview = result.Preview!;
        var projection = PreviewTreeProjection.Expand(renamed, screen, profile, null, TokenTheme.Light, new List<LayoutDiagnostic>());
        var firstButton = Assert.Single(projection.Nodes.Single(n => n.Id == first).ChildIds);
        var secondButton = Assert.Single(projection.Nodes.Single(n => n.Id == second).ChildIds);
        var changed = ControlInteractionEngine.Execute(preview, new(firstButton, "Click")).Session;
        Assert.Equal("first", changed.Values[input]);
        var trace = Assert.Single(changed.ActionTrace, a => a.Type == "interactionPoint");
        Assert.Equal(point, trace.InteractionPointId);
        Assert.Equal(first, trace.ConsumerNodeId);
        Assert.Equal(scenario, trace.ScenarioId);
        Assert.Equal(firstButton, trace.SourceNodeId);
        Assert.Equal("second", ControlInteractionEngine.Execute(preview, new(secondButton, "Click")).Session.Values[input]);
        Assert.Empty(preview.Session.Values);
    }

    [Fact]
    public async Task ComponentPlaygroundRemapsLocalScenariosAndBlocksExternalNavigation()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var destination = Guid.NewGuid();
        var root = Guid.NewGuid(); var button = Guid.NewGuid(); var input = Guid.NewGuid();
        var externalButton = Guid.NewGuid(); var overlayButton = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen, destination])],
            [new(screen, [], new(800, 600)), new(destination, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, root, button, "Button");
        source = DocumentStructureEditor.AddNode(source, root, externalButton, "Button");
        source = DocumentStructureEditor.AddNode(source, root, overlayButton, "Button");
        source = DocumentStructureEditor.AddNode(source, root, input, "TextInput");
        source = source with
        {
            ComponentDefinitions = [new(component, "Behavior sample", "", root, [], [], [])],
            Scenarios = [
                new(Guid.NewGuid(), screen, button, PreviewEvent.Click, [new SetDemoValue(input, "local")]),
                new(Guid.NewGuid(), screen, externalButton, PreviewEvent.Click,
                    [new SetDemoValue(input, "must not commit"), new Navigate(destination)]),
                new(Guid.NewGuid(), screen, overlayButton, PreviewEvent.Click,
                    [new SetDemoValue(input, "must not commit"), new OpenOverlay(destination)])]
        };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var opened = await factory.CreateComponentAsync(source.Id, 7,
            new(component, null, TokenTheme.Light, new(400, 200)), new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = opened.Preview!;
        var events = preview.PlaygroundScenarioEvents!;
        var local = Assert.Single(events, e => e.Diagnostic is null);
        var external = events.Where(e => e.Diagnostic == "PLAYGROUND_EXTERNAL_ACTION").ToArray();
        Assert.Equal(2, external.Length);
        Assert.NotEqual(button, local.NodeId);
        var changed = ControlInteractionEngine.Execute(preview, new(local.NodeId, "Click"));
        Assert.Contains("local", changed.Session.Values.Values);
        foreach (var blocked in external)
            Assert.Equal("PLAYGROUND_EXTERNAL_ACTION", Assert.Throws<BehaviorEvaluationException>(() =>
                ControlInteractionEngine.Execute(preview, new(blocked.NodeId, "Click"))).Code);
        Assert.Empty(preview.Session.OverlayInstances);
        Assert.DoesNotContain("must not commit", preview.Session.Values.Values);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task BindingConsistencyComponentPlaygroundResetTargetsItsOwnOccurrence()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid();
        var button = Guid.NewGuid(); var input = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, root, button, "Button");
        source = DocumentStructureEditor.AddNode(source, root, input, "TextInput");
        source = source with
        {
            ComponentDefinitions = [new(component, "Reset sample", "", root, [], [], [])],
            Scenarios = [new(Guid.NewGuid(), screen, button, PreviewEvent.Click,
                [new SetDemoValue(input, "local"), new ResetControlValue(input)])]
        };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var opened = await factory.CreateComponentAsync(source.Id, 7,
            new(component, null, TokenTheme.Light, new(400, 200)), new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = opened.Preview!;
        var action = Assert.Single(preview.PlaygroundScenarioEvents!);
        Assert.Null(action.Diagnostic);
        var changed = ControlInteractionEngine.Execute(preview, new(action.NodeId, "Click"));
        Assert.Empty(changed.Session.Values);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundRuntimeVariableIsVersionedAndResetIndependently()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid();
        var component = Guid.NewGuid(); var variable = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = source with
        {
            ComponentDefinitions = [new(component, "Experiment", "", root, [], [], [])],
            PrototypeVariables = [new(variable, "Count", PrototypeValueType.Number, PrototypeValue.From(1.0))]
        };
        var before = JsonSerializer.Serialize(source);
        var authorization = new Authorization(); var reader = new Reader(source);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var settings = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(400, 200),
            InitialVariables: new Dictionary<Guid, PrototypeValue> { [variable] = PrototypeValue.From(12.0) });
        var opened = await store.StartComponentAsync(source.Id, 7, settings, owner);
        var independent = await store.StartComponentAsync(source.Id, 7, settings, owner);
        Assert.Equal("OK", opened.Code);
        Assert.Equal("OK", independent.Code);
        var id = opened.State!.SessionId;
        var command = new PreviewSessionCommand(Guid.NewGuid(), 0, PreviewSessionOperation.SetPlaygroundVariable,
            VariableId: variable, VariableValue: PrototypeValue.From(42.0));
        var changed = await store.ExecuteAsync(source.Id, id, owner, command);
        Assert.Equal("OK", changed.Code);
        Assert.Equal(1, changed.State!.Version);
        Assert.Equal(PrototypeValue.From(42.0), changed.State.Preview.Session.VariableValues[variable]);
        Assert.Equal(PrototypeValue.From(12.0), changed.State.Preview.Session.InitialVariables[variable]);
        Assert.Same(changed, await store.ExecuteAsync(source.Id, id, owner, command));
        Assert.Equal("PREVIEW_OPERATION_CONFLICT", (await store.ExecuteAsync(source.Id, id, owner,
            command with { VariableValue = PrototypeValue.From(43.0) })).Code);
        var invalid = await store.ExecuteAsync(source.Id, id, owner, command with
            { OperationId = Guid.NewGuid(), ExpectedVersion = 1, VariableValue = PrototypeValue.From("invalid") });
        Assert.NotEqual("OK", invalid.Code);
        Assert.Same(changed.State, invalid.State);
        var reset = await store.ExecuteAsync(source.Id, id, owner, new(Guid.NewGuid(), 1, PreviewSessionOperation.Restart));
        Assert.Equal("OK", reset.Code);
        Assert.Equal(PrototypeValue.From(12.0), reset.State!.Preview.Session.VariableValues[variable]);
        Assert.Equal(PrototypeValue.From(12.0), independent.State!.Preview.Session.VariableValues[variable]);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundCollectionActionsUseLocalOccurrencesAndBlockExternalTargets()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid();
        var owner = Guid.NewGuid(); var row = Guid.NewGuid(); var empty = Guid.NewGuid(); var checkbox = Guid.NewGuid(); var label = Guid.NewGuid();
        var search = Guid.NewGuid(); var selectAll = Guid.NewGuid(); var external = Guid.NewGuid();
        var outside = Guid.NewGuid(); var outsideRow = Guid.NewGuid(); var outsideEmpty = Guid.NewGuid();
        var dataset = Guid.NewGuid(); var component = Guid.NewGuid(); var itemVariable = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, root, owner, "Frame");
        source = DocumentStructureEditor.AddNode(source, owner, row, "Frame");
        source = DocumentStructureEditor.AddNode(source, owner, empty, "Text");
        source = DocumentStructureEditor.AddNode(source, row, label, "Text");
        source = DocumentStructureEditor.AddNode(source, row, checkbox, "Checkbox");
        source = DocumentStructureEditor.AddNode(source, root, search, "TextInput");
        source = DocumentStructureEditor.AddNode(source, root, selectAll, "Button");
        source = DocumentStructureEditor.AddNode(source, root, external, "Button");
        source = DocumentStructureEditor.AddNode(source, screen, outside, "Frame");
        source = DocumentStructureEditor.AddNode(source, outside, outsideRow, "Frame");
        source = DocumentStructureEditor.AddNode(source, outside, outsideEmpty, "Text");
        var config = new NodeRepeater(dataset, new([new DataProperty("rows")], ExpectedType: DataExpectedType.Array), row, empty,
            [new(label, "text", new([new DataProperty("name")], ExpectedType: DataExpectedType.String))])
        {
            ItemKey = "id",
            View = new() { SearchFields = [new([new DataProperty("name")], ExpectedType: DataExpectedType.String)], Selection = CollectionSelectionMode.Multiple }
        };
        source = source with
        {
            ComponentDefinitions = [new(component, "Collection", "", root, [], [], [])],
            PrototypeVariables = [new PrototypeVariable(itemVariable, "Item state", PrototypeValueType.Boolean, PrototypeValue.From(false)) { Scope = PrototypeVariableScope.Item }],
            Datasets = [new(dataset, "Rows", """{"rows":[{"id":"a","name":"Alice"},{"id":"b","name":"Bob"}]}""")],
            Nodes = source.Nodes.Select(n => n.Id == owner || n.Id == outside ? n with
            {
                Repeater = n.Id == owner ? config : config with { TemplateNodeId = outsideRow, EmptyViewNodeId = outsideEmpty, Bindings = [] },
                Properties = n.Properties.SetItem("layout", new NodeEnumValue("Vertical"))
            } : n.Id == checkbox ? n with { PrototypeBindings = n.PrototypeBindings.SetItem("checked",
                new BehaviorCollectionReference(owner, CollectionStateField.IsItemSelected)) } : n).ToArray(),
            Scenarios = [
                new(Guid.NewGuid(), screen, search, PreviewEvent.Change, [new CollectionAction(owner, CollectionActionOperation.SetSearch) { Expression = new BehaviorEventReference() }]),
                new(Guid.NewGuid(), screen, selectAll, PreviewEvent.Click, [new CollectionAction(owner, CollectionActionOperation.SelectAll) { Scope = CollectionSelectionScope.Filtered }]),
                new(Guid.NewGuid(), screen, checkbox, PreviewEvent.Change, [new CollectionAction(owner, CollectionActionOperation.ToggleItem)]),
                new(Guid.NewGuid(), screen, external, PreviewEvent.Click, [new CollectionAction(outside, CollectionActionOperation.SelectAll) { Scope = CollectionSelectionScope.Filtered }])
            ]
        };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var opened = await factory.CreateComponentAsync(source.Id, 7, new(component, null, TokenTheme.Light, new(400, 200)), new("viewer"));
        Assert.True(opened.Preview is not null, opened.Code + ": " + JsonSerializer.Serialize(opened.PreviewDiagnostics ?? []));
        var preview = opened.Preview!;
        var repeater = Assert.Single(preview.Session.CollectionIds(Guid.Empty));
        Assert.NotEqual(owner, repeater);
        var collection = Assert.IsType<RepeaterCollectionInfo>(preview.Session.CollectionInfo(Guid.Empty, repeater));
        Assert.True(collection.Diagnostic is null, JsonSerializer.Serialize(collection.Diagnostic));
        Assert.Equal(2, collection.SourceCount);
        Assert.Equal("PREVIEW_SURFACE_NOT_FOUND", preview.Data.ReadSessionLayout(preview.Session, 7, screen, null, 0, 100).Code);
        Assert.Throws<InvalidOperationException>(() => preview.Session.Select(preview.Session.Selection with { ScreenId = screen }));
        Guid Target(Guid authored) => preview.PlaygroundScenarioEvents!.Single(e => preview.Session.SourceNodeId(e.NodeId) == authored).NodeId;
        void Interact(ControlInteraction action) => preview = preview with { Session = ControlInteractionEngine.Execute(preview, action).Session };
        var occurrence = preview.Session.ResolveCollectionNode(new(repeater, "s:a", checkbox), Guid.Empty);
        var labelOccurrence = preview.Session.ResolveCollectionNode(new(repeater, "s:a", label), Guid.Empty);
        var inspectedLabel = preview.Data.InspectEffectiveNode(preview.Session, Guid.Empty, labelOccurrence)!;
        var effectiveLabel = Assert.IsAssignableFrom<IDictionary<string, object?>>(inspectedLabel["effectiveProperties"]);
        Assert.Equal(new NodeStringValue("Alice"), effectiveLabel["text"]);
        var labelProvenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(inspectedLabel["propertyProvenance"]);
        var textProvenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(labelProvenance["text"]);
        var textSources = Assert.IsType<PreviewPropertyOrigin[]>(textProvenance["sources"]);
        Assert.Contains(textSources, origin => origin.Kind == "collectionItemBinding" && origin.SourceId == owner &&
            origin.Detail!.Contains("path=name", StringComparison.Ordinal) && origin.Detail.Contains("itemKey=s:a", StringComparison.Ordinal));
        var address = new PreviewCollectionAddress(repeater, "s:a", occurrence);
        var edited = preview.Session.WithItemVariable(itemVariable, PrototypeValue.From(true), address, Guid.Empty);
        Assert.Equal(PrototypeValue.From(true), edited.CollectionVariableValues(Guid.Empty, repeater, "s:a")[itemVariable]);
        Assert.Equal(PrototypeValue.From(false), edited.CollectionVariableValues(Guid.Empty, repeater, "s:b")[itemVariable]);
        Assert.Equal(PrototypeValue.From(false), preview.Session.CollectionVariableValues(Guid.Empty, repeater, "s:a")[itemVariable]);
        Assert.Equal(preview.Session.HistoryDepth(), edited.HistoryDepth());
        Assert.Equal(PrototypeValue.From(false), edited.Reset().CollectionVariableValues(Guid.Empty, repeater, "s:a")[itemVariable]);
        Assert.Throws<InvalidOperationException>(() => edited.WithItemVariable(itemVariable, PrototypeValue.From(true), address with { ItemKey = "s:unknown" }, Guid.Empty));
        Interact(new(Target(selectAll), "Click"));
        Assert.Equal(2, preview.Session.SelectedCollectionKeys(Guid.Empty, repeater).Count);
        Interact(new(Guid.Empty, "Click") { CollectionAddress = new(repeater, "s:b", checkbox) });
        Assert.Equal("s:a", Assert.Single(preview.Session.SelectedCollectionKeys(Guid.Empty, repeater)));
        Interact(new(Target(search), "Change", "Alice"));
        Assert.Equal(1, preview.Session.CollectionInfo(Guid.Empty, repeater)!.FilteredCount);
        Assert.Equal("PLAYGROUND_EXTERNAL_ACTION", Assert.Throws<BehaviorEvaluationException>(() =>
            ControlInteractionEngine.Execute(preview, new(Target(external), "Click"))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundInspectorReportsPrototypeVariableProvenance()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid();
        var component = Guid.NewGuid(); var label = Guid.NewGuid(); var variable = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, root, label, "Text");
        source = source with
        {
            ComponentDefinitions = [new(component, "Bound label", "", root, [], [], [])],
            PrototypeVariables = [new(variable, "Label", PrototypeValueType.String, PrototypeValue.From("authored"))],
            Nodes = source.Nodes.Select(node => node.Id == label ? node with
            { PrototypeBindings = node.PrototypeBindings.SetItem("text", new BehaviorVariableReference(variable)) } : node).ToArray()
        };
        var before = JsonSerializer.Serialize(source);
        var authorization = new Authorization(); var reader = new Reader(source);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var settings = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(400, 200),
            InitialVariables: new Dictionary<Guid, PrototypeValue> { [variable] = PrototypeValue.From("Initial label") });
        var opened = await store.StartComponentAsync(source.Id, 7, settings, owner);
        Assert.Equal("OK", opened.Code);
        async Task AssertInspection(PreviewSessionSnapshot state, string expected)
        {
            var screenId = state.Preview.Session.Selection.ScreenId;
            var layout = state.Preview.Data.ReadSessionLayout(state.Preview.Session, 7, screenId, null, 0, 100);
            Assert.Equal("OK", layout.Code);
            var textNode = Assert.Single(layout.Response!.RenderNodes!, node => node.Kind == "Text" &&
                node.Properties!.GetValueOrDefault("text") == new NodeStringValue(expected));
            var inspection = state.Preview.Data.InspectEffectiveNode(state.Preview.Session, Guid.Empty, textNode.Id)!;
            var effective = Assert.IsAssignableFrom<IDictionary<string, object?>>(inspection["effectiveProperties"]);
            Assert.Equal(new NodeStringValue(expected), effective["text"]);
            var provenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(inspection["propertyProvenance"]);
            var text = Assert.IsAssignableFrom<IDictionary<string, object?>>(provenance["text"]);
            var sources = Assert.IsType<PreviewPropertyOrigin[]>(text["sources"]);
            Assert.Contains(sources, origin => origin.Kind == "prototypeBinding" && origin.SourceId == label &&
                origin.RelatedIds!.Contains(variable) && origin.Detail!.Contains($"runtimeVariableIds={variable}", StringComparison.Ordinal));
        }
        await AssertInspection(opened.State!, "Initial label");
        var changed = await store.ExecuteAsync(source.Id, opened.State!.SessionId, owner,
            new(Guid.NewGuid(), 0, PreviewSessionOperation.SetPlaygroundVariable,
                VariableId: variable, VariableValue: PrototypeValue.From("Updated label")));
        Assert.Equal("OK", changed.Code);
        await AssertInspection(changed.State!, "Updated label");
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundFixtureAndInitialVariablesAreTemporaryAndTyped()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid();
        var dataset = Guid.NewGuid(); var variable = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = source with
        {
            ComponentDefinitions = [new(component, "Experiment", "", root, [], [], [])],
            Datasets = [new(dataset, "Rows", "{\"rows\":[1]}")],
            PrototypeVariables = [new(variable, "Count", PrototypeValueType.Number, PrototypeValue.From(1.0))]
        };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var settings = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(400, 200),
            DatasetId: dataset, DatasetFixtureJson: "{\"rows\":[]}",
            InitialVariables: new Dictionary<Guid, PrototypeValue> { [variable] = PrototypeValue.From(12.0) });
        var opened = await factory.CreateComponentAsync(source.Id, 7, settings, new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = opened.Preview!;
        Assert.Equal("{\"rows\":[]}", preview.Data.RuntimeDocument.Datasets.Single().FixtureJson);
        Assert.Equal(PrototypeValue.From(12.0), preview.Session.InitialVariables[variable]);
        Assert.Equal("INVALID_PLAYGROUND_FIXTURE", (await factory.ReconfigureComponentAsync(preview,
            settings with { DatasetFixtureJson = "{\"rows\":[],\"rows\":[]}" }, new("viewer"))).Code);
        Assert.Equal("INVALID_PLAYGROUND_VARIABLE", (await factory.ReconfigureComponentAsync(preview,
            settings with { InitialVariables = new Dictionary<Guid, PrototypeValue> { [variable] = PrototypeValue.From("bad") } }, new("viewer"))).Code);
        var restored = await factory.ReconfigureComponentAsync(preview, settings with
            { DatasetFixtureJson = null, InitialVariables = null }, new("viewer"));
        Assert.Equal("OK", restored.Code);
        Assert.Equal("{\"rows\":[1]}", restored.Preview!.Data.RuntimeDocument.Datasets.Single().FixtureJson);
        Assert.Equal(PrototypeValue.From(1.0), restored.Preview.Session.InitialVariables[variable]);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundControlContextUsesActualNumericConstraints()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var part = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Ellipse");
        source = source with { ComponentDefinitions = [new(part, "Increment", "", root, [], [], [])
            { ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [root] = "Increment" }) }] };
        var settings = new ComponentPlaygroundStart(part, null, TokenTheme.Light, new(400, 200), TemplateRole: "Increment",
            ControlContext: new Dictionary<string, NodePropertyValue> { ["minimum"] = new NodeNumberValue(0),
                ["maximum"] = new NodeNumberValue(20), ["value"] = new NodeNumberValue(12), ["step"] = new NodeNumberValue(3) });
        var contextParameter = Guid.NewGuid();
        source = source with { ComponentDefinitions = [source.ComponentDefinitions.Single() with
        {
            Parameters = [new(contextParameter, "Enabled", ComponentParameterType.Bool, new ComponentBool(false))],
            Bindings = [new(contextParameter, root, "visible")]
        }] };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var opened = await factory.CreateComponentAsync(source.Id, 7, settings, new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = opened.Preview!; var anchor = preview.PlaygroundAnchorId!.Value;
        Assert.Equal("NumericInput", preview.PlaygroundContext!.Kind);
        var inspected = preview.Data.InspectEffectiveNode(preview.Session, Guid.Empty, anchor);
        Assert.NotNull(inspected);
        Assert.Equal(anchor, inspected!["occurrenceId"]);
        Assert.Equal("NumericInput", inspected["kind"]);
        Assert.Null(preview.Data.InspectEffectiveNode(preview.Session, Guid.Empty, Guid.NewGuid()));
        Assert.Equal(new NodeNumberValue(3), preview.PlaygroundContext.Fields.Single(f => f.Name == "step").Value);
        var increment = preview.Data.InspectEffectiveNode(preview.Session, Guid.Empty, anchor, role: "Increment")!;
        var effective = Assert.IsAssignableFrom<IDictionary<string, object?>>(increment["effectiveProperties"]);
        Assert.True(effective.TryGetValue("visible", out var visibleValue));
        Assert.Equal(new NodeBooleanValue(true), visibleValue);
        var provenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(increment["propertyProvenance"]);
        var visible = Assert.IsAssignableFrom<IDictionary<string, object?>>(provenance["visible"]);
        var sources = Assert.IsType<PreviewPropertyOrigin[]>(visible["sources"]);
        Assert.Contains(sources, origin => origin.Kind == "controlContext" && origin.ParameterId == contextParameter &&
            origin.Name == "Enabled" && origin.Detail!.Contains("field=Enabled", StringComparison.Ordinal));
        Assert.Equal("15", ControlInteractionEngine.Execute(preview, new(anchor, "Click", Role: "Increment")).Session.Values[anchor]);
        var forbidden = await factory.ReconfigureComponentAsync(preview, settings with
        { ControlContext = new Dictionary<string, NodePropertyValue> { ["backgroundColor"] = new NodeStringValue("bad") } }, new("viewer"));
        Assert.Equal("INVALID_PLAYGROUND_CONTEXT", forbidden.Code);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundDemoTabCountPreservesRetainedIdentitiesAndSource()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var control = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, control, "TabControl");
        var component = source.Nodes.Single(n => n.Id == control).TabControl!.HeaderTemplate.DefinitionId;
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var settings = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(640, 480), TemplateRole: "Header");
        var opened = await factory.CreateComponentAsync(source.Id, 7, settings, new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = opened.Preview!; var anchor = preview.PlaygroundAnchorId!.Value;
        TabControlDefinition Tabs(DocumentPreview p) => p.Data.RuntimeDocument.Nodes.Single(n => n.Id == anchor).TabControl!;
        var initial = Tabs(preview).Tabs.Select(t => t.ContentNodeId).ToArray();
        var five = new PlaygroundTabSettings(Enumerable.Range(1, 5).Select(i => new PlaygroundTabItem($"Tab {i}", true)).ToArray(), TabHeaderPlacement.Bottom, 4);
        var expanded = await factory.ReconfigureComponentAsync(preview, settings with { Tabs = five }, new("viewer"));
        Assert.Equal("OK", expanded.Code);
        var expandedTabs = Tabs(expanded.Preview!);
        Assert.Equal(5, expandedTabs.Tabs.Count);
        Assert.Equal(initial, expandedTabs.Tabs.Take(3).Select(t => t.ContentNodeId));
        Assert.Equal(expandedTabs.Tabs[4].ContentNodeId, expandedTabs.DefaultTabId);
        var shrunk = await factory.ReconfigureComponentAsync(expanded.Preview!, settings with
        { Tabs = five with { Items = five.Items.Take(2).ToArray(), SelectedIndex = 0 } }, new("viewer"));
        Assert.Equal("OK", shrunk.Code);
        Assert.Equal(initial.Take(2), Tabs(shrunk.Preview!).Tabs.Select(t => t.ContentNodeId));
        var repeated = await factory.ReconfigureComponentAsync(shrunk.Preview!, settings with { Tabs = five }, new("viewer"));
        Assert.Equal("OK", repeated.Code);
        Assert.Equal(expandedTabs.Tabs.Select(t => t.ContentNodeId), Tabs(repeated.Preview!).Tabs.Select(t => t.ContentNodeId));
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundRadioGroupUsesRealExclusiveSelectionAndReportsContextBindings()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var radio = Guid.NewGuid(); var component = Guid.NewGuid();
        var profile = new VisualNodeProfile();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, radio, "RadioButton");
        source = DefaultToggleTemplate.CreateEditableCopy(source, radio, component, profile);
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), profile, new NoRemoteReader());
        var opened = await factory.CreateComponentAsync(source.Id, 7,
            new(component, null, TokenTheme.Light, new(640, 480), TemplateRole: "Full"), new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = opened.Preview!; var anchor = preview.PlaygroundAnchorId!.Value;
        var peer = preview.Data.RuntimeDocument.Screens.Single(s => s.Id == preview.Session.Selection.ScreenId).ChildIds.Single(id => id != anchor);
        Assert.Equal("Full", preview.PlaygroundTemplateRole);
        Assert.Equal("RadioButton", preview.PlaygroundTemplateContract!.ControlKind);
        Assert.Contains("Checked", preview.PlaygroundContextBindings!.Values);
        var first = ControlInteractionEngine.Execute(preview, new(anchor, "Click")).Session;
        Assert.Equal(true, preview.Data.InspectEffectiveNode(first, Guid.Empty, anchor)!["selected"]);
        var second = ControlInteractionEngine.Execute(preview with { Session = first }, new(peer, "Click")).Session;
        Assert.Equal(false, preview.Data.InspectEffectiveNode(second, Guid.Empty, anchor)!["selected"]);
        Assert.Equal(true, preview.Data.InspectEffectiveNode(second, Guid.Empty, peer)!["selected"]);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundRootSizeIsIndependentOfViewportAndProtectsPublicBindings()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid(); var parameter = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = source with { ComponentDefinitions = [new(component, "Sized frame", "", root,
            [new(parameter, "Width", ComponentParameterType.Number, new ComponentNumber(200))], [], [])
            { Bindings = [new(parameter, root, "width")] }] };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var settings = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(640, 480), RootSize:
            new Dictionary<string, NodePropertyValue> { ["heightMode"] = new NodeEnumValue("Fixed"), ["height"] = new NodeNumberValue(123) });
        var result = await factory.CreateComponentAsync(source.Id, 7, settings, new("viewer"));
        Assert.Equal("OK", result.Code);
        var preview = result.Preview!;
        Assert.True(preview.PlaygroundSizeFields!.Single(f => f.Name == "width").ReadOnly);
        var anchor = preview.PlaygroundAnchorId!.Value;
        var layout = preview.Data.ReadSessionLayout(preview.Session, 7, preview.Session.Selection.ScreenId, null, 0, 100);
        Assert.Equal("OK", layout.Code);
        Assert.Equal(new NodeNumberValue(123), layout.Response!.RenderNodes!.Single(n => n.Id == anchor).Properties!["height"]);
        Assert.Equal(123.0, preview.Data.InspectEffectiveNode(preview.Session, Guid.Empty, anchor)!["layout.height"]);
        Assert.Equal(640, preview.Session.Selection.Viewport.Width);
        var invalid = await factory.CreateComponentAsync(source.Id, 7, settings with
        { RootSize = new Dictionary<string, NodePropertyValue> { ["width"] = new NodeNumberValue(300) } }, new("viewer"));
        Assert.Equal("INVALID_PLAYGROUND_SIZE", invalid.Code);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundDerivedInspectionDoesNotDispatchEventsAndRestoresInteractiveValues()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid();
        var checkbox = Guid.NewGuid(); var select = Guid.NewGuid(); var variable = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, root, checkbox, "Checkbox");
        source = DocumentStructureEditor.AddNode(source, root, select, "Select");
        source = source with
        {
            ComponentDefinitions = [new(component, "Inspection", "", root, [], [], [])],
            PrototypeVariables = [new(variable, "Changed", PrototypeValueType.Boolean, PrototypeValue.From(false))],
            Nodes = source.Nodes.Select(n => n.Id == select ? n with
            { Properties = n.Properties.SetItem("options", new NodeStringValue("a=Alpha\nb=Beta")).SetItem("y", new NodeNumberValue(50)) } : n).ToArray(),
            Scenarios = [
                new(Guid.NewGuid(), screen, checkbox, PreviewEvent.Change, [new SetVariable(variable, new BehaviorLiteral(PrototypeValue.From(true)))]),
                new(Guid.NewGuid(), screen, select, PreviewEvent.Change, [new SetVariable(variable, new BehaviorLiteral(PrototypeValue.From(true)))])
            ]
        };
        var before = JsonSerializer.Serialize(source);
        var authorization = new Authorization(); var reader = new Reader(source);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var opened = await store.StartComponentAsync(source.Id, 7, new(component, null, TokenTheme.Light, new(640, 480)), owner);
        Assert.Equal("OK", opened.Code);
        var original = opened.State!;
        var snapshot = original;
        Guid Target(Guid authored) => original.Preview.PlaygroundScenarioEvents!.Single(e => original.Preview.Session.SourceNodeId(e.NodeId) == authored).NodeId;
        async Task Inspect(Guid node, string role, string state)
        {
            var result = await store.ExecuteAsync(source.Id, snapshot.SessionId, owner,
                new(Guid.NewGuid(), snapshot.Version, PreviewSessionOperation.InspectState, InspectStates: [], InspectControl: new(node, role, state)));
            Assert.Equal("OK", result.Code);
            snapshot = result.State!;
            Assert.True(snapshot.PlaygroundInspecting);
            Assert.Equal(PrototypeValue.From(false), snapshot.Preview.Session.VariableValues[variable]);
        }
        var toggle = Target(checkbox);
        await Inspect(toggle, "ClickSurface", "Checked");
        Assert.Equal(true, snapshot.Preview.Data.InspectEffectiveNode(snapshot.Preview.Session, Guid.Empty, toggle)!["selected"]);
        await Inspect(toggle, "ClickSurface", "Unchecked");
        Assert.Equal(false, snapshot.Preview.Data.InspectEffectiveNode(snapshot.Preview.Session, Guid.Empty, toggle)!["selected"]);
        await Inspect(toggle, "ClickSurface", "Disabled");
        Assert.Equal(false, snapshot.Preview.Data.InspectEffectiveNode(snapshot.Preview.Session, Guid.Empty, toggle)!["enabled"]);
        var disclosure = Target(select);
        await Inspect(disclosure, "Trigger", "Open");
        var option = DisclosureLayout(snapshot.Preview).Nodes.Single(n => n.DisclosurePart is { Role: "OptionItem", Key: "a" });
        var popupSurface = DisclosureSurface(snapshot.Preview).InstanceId!.Value;
        var optionInspection = snapshot.Preview.Data.InspectEffectiveNode(snapshot.Preview.Session, popupSurface,
            disclosure, role: "OptionItem", partKey: "a")!;
        var selectedPart = Assert.IsAssignableFrom<IDictionary<string, object?>>(optionInspection["selectedRuntimePart"]);
        Assert.Equal(option.Id, selectedPart["visualOccurrenceId"]);
        Assert.Equal("a", selectedPart["partKey"]);
        var optionProperties = Assert.IsAssignableFrom<IDictionary<string, object?>>(optionInspection["effectiveProperties"]);
        Assert.Equal(new NodeStringValue("Alpha"), optionProperties["text"]);
        var optionProvenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(optionInspection["propertyProvenance"]);
        var optionText = Assert.IsAssignableFrom<IDictionary<string, object?>>(optionProvenance["text"]);
        var optionSources = Assert.IsType<PreviewPropertyOrigin[]>(optionText["sources"]);
        Assert.Contains(optionSources, origin => origin.Kind == "runtimeControl" &&
            origin.Detail!.Contains("role=OptionItem", StringComparison.Ordinal) &&
            origin.Detail.Contains("partKey=a", StringComparison.Ordinal));
        await Inspect(disclosure, "Trigger", "Closed");
        Assert.Empty(snapshot.Preview.Session.OverlayInstances);
        var exit = await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, new(Guid.NewGuid(), snapshot.Version, PreviewSessionOperation.InspectState));
        Assert.Equal("OK", exit.Code);
        Assert.Same(original.Preview.Session, exit.State!.Preview.Session);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundInspectStateUsesVisualFlagsWithoutExecutingRuntimeEvents()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Button");
        source = source with { ComponentDefinitions = [new(component, "Button sample", "", root, [], [], [])] };
        var authorization = new Authorization(); var reader = new Reader(source);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var opened = await store.StartComponentAsync(source.Id, 7, new(component, null, TokenTheme.Light, new(320, 200)), owner);
        Assert.Equal("OK", opened.Code);
        var snapshot = opened.State!; var anchor = snapshot.Preview.PlaygroundAnchorId!.Value;
        var command = new PreviewSessionCommand(Guid.NewGuid(), 0, PreviewSessionOperation.InspectState,
            InspectStates: [new(anchor, "ClickSurface", "Hover, Pressed")]);
        var inspected = await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, command);
        Assert.Equal("OK", inspected.Code);
        var state = inspected.State!;
        Assert.True(state.PlaygroundInspecting);
        Assert.Same(snapshot.Preview.Session, state.Preview.Session);
        Assert.Equal(ControlVisualState.Hover | ControlVisualState.Pressed, Assert.Single(state.PartStates).Flags);
        Assert.Same(inspected, await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, command));
        var rejected = await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, new(Guid.NewGuid(), 1, PreviewSessionOperation.Interact,
            [new(anchor, "Click")]));
        Assert.Equal("PLAYGROUND_INSPECT_ONLY", rejected.Code);
        Assert.Same(state, rejected.State);
        var exited = await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, new(Guid.NewGuid(), 1, PreviewSessionOperation.InspectState));
        Assert.Equal("OK", exited.Code);
        Assert.False(exited.State!.PlaygroundInspecting);
        Assert.Empty(exited.State.PartStates);
        Assert.Same(state.Preview.Session, exited.State.Preview.Session);
    }

    [Fact]
    public async Task ComponentPlaygroundManualVariantDoesNotReplaceInteractiveTemplateMappings()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var control = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, control, "Button");
        var profile = new VisualNodeProfile();
        source = DefaultButtonTemplate.CreateEditableCopy(source, control, component, profile);
        var definition = source.ComponentDefinitions.Single(d => d.Id == component);
        var hover = definition.Variants.Single(v => v.Name == "Hover").Id;
        var before = JsonSerializer.Serialize(source);
        var authorization = new Authorization(); var reader = new Reader(source);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, profile, new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var opened = await store.StartComponentAsync(source.Id, 7, new(component, null, TokenTheme.Light, new(320, 200),
            TemplateRole: "Full", SourceControlId: control), owner);
        Assert.Equal("OK", opened.Code);
        var original = opened.State!; var anchor = original.Preview.PlaygroundAnchorId!.Value;
        NodePropertyValue VisualState(PreviewSessionSnapshot state)
        {
            var layout = state.Preview.Data.ReadSessionLayout(state.Preview.Session, 7, state.Preview.Session.Selection.ScreenId, null, 0, 100);
            Assert.Equal("OK", layout.Code);
            return layout.Response!.RenderNodes!.Single(n => n.Id == anchor).Properties!["designState"];
        }
        Assert.Equal(new NodeEnumValue("Default"), VisualState(original));
        var manual = await store.ExecuteAsync(source.Id, original.SessionId, owner,
            new(Guid.NewGuid(), original.Version, PreviewSessionOperation.InspectState, InspectStates: [], InspectVariant: hover.ToString("D")));
        Assert.Equal("OK", manual.Code);
        Assert.Equal(new NodeEnumValue("Hover"), VisualState(manual.State!));
        var exit = await store.ExecuteAsync(source.Id, original.SessionId, owner,
            new(Guid.NewGuid(), manual.State!.Version, PreviewSessionOperation.InspectState));
        Assert.Equal("OK", exit.Code);
        Assert.Same(original.Preview.Session, exit.State!.Preview.Session);
        Assert.Equal(new NodeEnumValue("Default"), VisualState(exit.State));
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundExistingNumericControlPreservesActualContextAndPartAssignment()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var control = Guid.NewGuid();
        var part = Guid.NewGuid(); var partRoot = Guid.NewGuid(); var full = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, control, "NumericInput",
            System.Collections.Immutable.ImmutableSortedDictionary<string, NodePropertyValue>.Empty
                .Add("value", new NodeNumberValue(12)).Add("step", new NodeNumberValue(3)));
        var profile = new VisualNodeProfile();
        source = DefaultNumericTemplate.CreateEditableCopy(source, control, full, profile);
        source = DocumentStructureEditor.AddNode(source, screen, partRoot, "Ellipse");
        var definition = new ComponentDefinition(part, "Custom increment", "", partRoot, [], [], [])
        { ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [partRoot] = "Increment" }) };
        source = source with { ComponentDefinitions = [.. source.ComponentDefinitions, definition],
            Nodes = source.Nodes.Select(n => n.Id == control ? n with
            {
                ControlTemplate = n.ControlTemplate! with { PartTemplates = new Dictionary<string, ControlTemplateUse>
                {
                    ["Increment"] = new(new(part, new Dictionary<Guid, string>(), []), new Dictionary<Guid, ComponentValue>())
                } }
            } : n).ToArray() };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), profile, new NoRemoteReader());
        var settings = new ComponentPlaygroundStart(part, null, TokenTheme.Light, new(400, 200),
            TemplateRole: "Increment", SourceControlId: control);
        var opened = await factory.CreateComponentAsync(source.Id, 7, settings, new("viewer"));
        Assert.Equal("OK", opened.Code);
        var preview = opened.Preview!; var anchor = preview.PlaygroundAnchorId!.Value;
        var copy = preview.Data.RuntimeDocument.Nodes.Single(n => n.Id == anchor);
        Assert.Equal(full, copy.ControlTemplate!.Full.Assignment.DefinitionId);
        Assert.Equal(part, copy.ControlTemplate.PartTemplates["Increment"].Assignment.DefinitionId);
        Assert.Equal("15", ControlInteractionEngine.Execute(preview, new(anchor, "Click", Role: "Increment")).Session.Values[anchor]);
        Assert.Equal("INVALID_PLAYGROUND_SOURCE", (await factory.CreateComponentAsync(source.Id, 7,
            settings with { TemplateRole = "Decrement" }, new("viewer"))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundJournalIsBoundedRedactedAndClearedWithoutChangingRuntime()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "TextInput",
            System.Collections.Immutable.ImmutableSortedDictionary<string, NodePropertyValue>.Empty.Add("inputType", new NodeEnumValue("Password")));
        source = source with { ComponentDefinitions = [new(component, "Password input", "", root, [], [], [])] };
        var authorization = new Authorization(); var reader = new Reader(source);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var opened = await store.StartComponentAsync(source.Id, 7, new(component, null, TokenTheme.Light, new(320, 200)), owner);
        Assert.Equal("OK", opened.Code);
        var snapshot = opened.State!; var anchor = snapshot.Preview.PlaygroundAnchorId!.Value;
        var interactions = Enumerable.Range(0, 101).Select(i => new ControlInteraction(anchor, "Change", "private-" + i, HasValue: true)).ToArray();
        var command = new PreviewSessionCommand(Guid.NewGuid(), 0, PreviewSessionOperation.Interact, interactions);
        var changed = await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, command);
        Assert.Equal("OK", changed.Code);
        var state = changed.State!;
        Assert.Equal(100, state.PlaygroundEvents!.Count);
        Assert.All(state.PlaygroundEvents, item => { Assert.Equal("Change", item.Event); Assert.Equal("Completed", item.Result); });
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(state.PlaygroundEvents));
        Assert.Same(changed, await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, command));
        var cleared = await store.ExecuteAsync(source.Id, snapshot.SessionId, owner, new(Guid.NewGuid(), state.Version, PreviewSessionOperation.ClearJournal));
        Assert.Equal("OK", cleared.Code);
        Assert.Empty(cleared.State!.PlaygroundEvents!);
        Assert.Same(state.Preview.Session, cleared.State.Preview.Session);
        Assert.Equal(state.Version + 1, cleared.State.Version);
    }

    [Fact]
    public async Task ComponentPlaygroundSlotsCanBeEditedReorderedAndRestoredWithoutPersistingNodes()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var other = Guid.NewGuid();
        var slot = Guid.NewGuid(); var component = Guid.NewGuid(); var nested = Guid.NewGuid(); var assetId = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, screen, other, "Text");
        source = source with
        {
            Assets = [new(assetId, "image/png", new string('a', 64), 100, 40, 40)],
            ComponentDefinitions = [
                new(component, "Slot card", "", root, [], [new(slot, "Content", root)], []),
                new(nested, "Nested text", "", other, [], [], [])]
        };
        var before = JsonSerializer.Serialize(source);
        var text = new ComponentPlaygroundSlotItem(Guid.NewGuid(), "Text", Text: "Temporary");
        var frame = new ComponentPlaygroundSlotItem(Guid.NewGuid(), "Frame", Width: 50, Height: 20);
        var child = new ComponentPlaygroundSlotItem(Guid.NewGuid(), "Component", DefinitionId: nested);
        var image = new ComponentPlaygroundSlotItem(Guid.NewGuid(), "Image", AssetId: assetId);
        var initial = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(640, 480),
            Slots: new Dictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>> { [slot] = [text, frame, child, image] });
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var result = await factory.CreateComponentAsync(source.Id, 7, initial, new("viewer"));
        Assert.Equal("OK", result.Code);
        var preview = result.Preview!;
        var anchor = preview.PlaygroundAnchorId!.Value;
        var ids = preview.Data.RuntimeDocument.ComponentInstances.Single(i => i.NodeId == anchor).SlotContent[slot];
        Assert.Equal(4, ids.Count);
        Assert.Contains(preview.Data.RuntimeDocument.ComponentInstances, i => i.NodeId == ids[2] && i.DefinitionId == nested);
        Assert.Equal(new NodeAssetValue(assetId), preview.Data.RuntimeDocument.Nodes.Single(n => n.Id == ids[3]).Properties["asset"]);
        var reordered = await factory.ReconfigureComponentAsync(preview, initial with
        { Slots = new Dictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>> { [slot] = [child, text with { Text = "Edited" }, image, frame] } }, new("viewer"));
        Assert.Equal("OK", reordered.Code);
        var next = reordered.Preview!.Data.RuntimeDocument.ComponentInstances.Single(i => i.NodeId == anchor);
        Assert.Equal(new[] { ids[2], ids[0], ids[3], ids[1] }, next.SlotContent[slot]);
        Assert.Equal("Edited", ((NodeStringValue)reordered.Preview.Data.RuntimeDocument.Nodes.Single(n => n.Id == ids[0]).Properties["text"]).Value);
        var duplicate = await factory.ReconfigureComponentAsync(preview, initial with
        { Slots = new Dictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>> { [slot] = [text, text] } }, new("viewer"));
        Assert.Equal("INVALID_PLAYGROUND_SLOT", duplicate.Code);
        var foreignAsset = await factory.ReconfigureComponentAsync(preview, initial with
        { Slots = new Dictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>> { [slot] = [image with { AssetId = Guid.NewGuid() }] } }, new("viewer"));
        Assert.Equal("INVALID_PLAYGROUND_SLOT", foreignAsset.Code);
        var recursive = await factory.ReconfigureComponentAsync(preview, initial with
        { Slots = new Dictionary<Guid, IReadOnlyList<ComponentPlaygroundSlotItem>> { [slot] = [child with { DefinitionId = component }] } }, new("viewer"));
        Assert.Equal("INVALID_PLAYGROUND_SLOT", recursive.Code);
        var cleared = await factory.ReconfigureComponentAsync(preview, initial with { Slots = null }, new("viewer"));
        Assert.Equal("OK", cleared.Code);
        Assert.Empty(cleared.Preview!.Data.RuntimeDocument.ComponentInstances.Single(i => i.NodeId == anchor).SlotContent);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundCopiesSavedInstanceAndSlotContentWithStableTemporaryIds()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid();
        var component = Guid.NewGuid(); var parameter = Guid.NewGuid(); var variant = Guid.NewGuid();
        var slot = Guid.NewGuid(); var instance = Guid.NewGuid(); var content = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = DocumentStructureEditor.AddNode(source, screen, instance, "Frame");
        source = DocumentStructureEditor.AddNode(source, instance, content, "Text",
            System.Collections.Immutable.ImmutableSortedDictionary<string, NodePropertyValue>.Empty.Add("text", new NodeStringValue("Saved content")));
        source = source with
        {
            ComponentDefinitions = [new(component, "Card", "", root,
                [new(parameter, "Width", ComponentParameterType.Number, new ComponentNumber(200))],
                [new(slot, "Content", root)], [new(variant, "Wide", ComponentVariantKind.Custom, null,
                    new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentNumber(300) })])
                { Bindings = [new(parameter, root, "width")] }],
            ComponentInstances = [new(instance, component, variant,
                new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentNumber(400) },
                new Dictionary<Guid, IReadOnlyList<Guid>> { [slot] = [content] })]
        };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var settings = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(640, 480), SourceInstanceId: instance);
        var result = await factory.CreateComponentAsync(source.Id, 7, settings, new("viewer"));
        Assert.Equal("OK", result.Code);
        var preview = result.Preview!;
        var anchor = preview.PlaygroundAnchorId!.Value;
        Assert.NotEqual(instance, anchor);
        var copy = preview.Data.RuntimeDocument.ComponentInstances.Single(i => i.NodeId == anchor);
        var copiedContent = Assert.Single(copy.SlotContent[slot]);
        Assert.NotEqual(content, copiedContent);
        Assert.Equal(variant, copy.VariantId);
        Assert.Equal(new ComponentNumber(400), copy.ParameterOverrides[parameter]);
        Assert.Equal("Saved content", ((NodeStringValue)preview.Data.RuntimeDocument.Nodes.Single(n => n.Id == copiedContent).Properties["text"]).Value);
        var savedInspection = preview.Data.InspectEffectiveNode(preview.Session, Guid.Empty, anchor)!;
        var savedProperties = Assert.IsAssignableFrom<IDictionary<string, object?>>(savedInspection["effectiveProperties"]);
        Assert.Equal(new NodeNumberValue(400), savedProperties["width"]);
        var savedProvenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(savedInspection["propertyProvenance"]);
        var savedWidth = Assert.IsAssignableFrom<IDictionary<string, object?>>(savedProvenance["width"]);
        var savedSources = Assert.IsType<PreviewPropertyOrigin[]>(savedWidth["sources"]);
        Assert.Contains(savedSources, origin => origin.Kind == "componentParameter" &&
            origin.ParameterId == parameter && origin.Detail!.Contains("override=saved", StringComparison.Ordinal) &&
            origin.Detail.Contains(variant.ToString(), StringComparison.Ordinal));
        var changed = await factory.ReconfigureComponentAsync(preview, settings with
        {
            VariantId = null, UseSourceVariant = false, IgnoreSourceOverrides = true,
            Overrides = new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentNumber(250) }
        }, new("viewer"));
        Assert.Equal("OK", changed.Code);
        var next = changed.Preview!.Data.RuntimeDocument.ComponentInstances.Single(i => i.NodeId == anchor);
        Assert.Null(next.VariantId);
        Assert.Equal(copiedContent, Assert.Single(next.SlotContent[slot]));
        Assert.Equal(new ComponentNumber(250), next.ParameterOverrides[parameter]);
        var temporaryInspection = changed.Preview!.Data.InspectEffectiveNode(changed.Preview.Session, Guid.Empty, anchor)!;
        var temporaryProvenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(temporaryInspection["propertyProvenance"]);
        var temporaryWidth = Assert.IsAssignableFrom<IDictionary<string, object?>>(temporaryProvenance["width"]);
        var temporarySources = Assert.IsType<PreviewPropertyOrigin[]>(temporaryWidth["sources"]);
        Assert.Contains(temporarySources, origin => origin.Kind == "componentParameter" &&
            origin.ParameterId == parameter && origin.Detail!.Contains("override=temporary", StringComparison.Ordinal));
        Assert.Equal("INVALID_PLAYGROUND_SOURCE", (await factory.CreateComponentAsync(source.Id, 7,
            settings with { SourceInstanceId = Guid.NewGuid() }, new("viewer"))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundConfigurationIsVersionedAndRestoreKeepsOwnerIdentity()
    {
        var screen = Guid.NewGuid(); var page = Guid.NewGuid(); var root = Guid.NewGuid();
        var definitionId = Guid.NewGuid(); var parameter = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Checkbox");
        source = source with { ComponentDefinitions = [new(definitionId, "Checkbox sample", "", root,
            [new(parameter, "Checked", ComponentParameterType.Bool, new ComponentBool(false))], [], [])
            { Bindings = [new(parameter, root, "checked")] }] };
        var authorization = new Authorization();
        var reader = new Reader(source);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var initial = new ComponentPlaygroundStart(definitionId, null, TokenTheme.Light, new(320, 200));
        var state = (await store.StartComponentAsync(source.Id, 7, initial, owner)).State!;
        var anchor = state.Preview.PlaygroundAnchorId!.Value;
        var runtimeScreen = state.Preview.Session.Selection.ScreenId;
        var settings = initial with { Overrides = new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentBool(true) } };
        var command = new PreviewSessionCommand(Guid.NewGuid(), 0, PreviewSessionOperation.ConfigureComponent, Component: settings);
        var configured = await store.ExecuteAsync(source.Id, state.SessionId, owner, command);
        Assert.Equal("OK", configured.Code);
        Assert.Equal(1, configured.State!.Version);
        Assert.Equal(anchor, configured.State.Preview.PlaygroundAnchorId);
        Assert.Equal(runtimeScreen, configured.State.Preview.Session.Selection.ScreenId);
        var layout = configured.State.Preview.Data.ReadSessionLayout(configured.State.Preview.Session, 7, runtimeScreen, null, 0, 100);
        Assert.Equal("OK", layout.Code);
        Assert.Equal(new NodeBooleanValue(true), layout.Response!.RenderNodes!.Single(n => n.Id == anchor).Properties!["checked"]);
        var inspection = configured.State.Preview.Data.InspectEffectiveNode(configured.State.Preview.Session, Guid.Empty, anchor);
        Assert.NotNull(inspection);
        var effective = Assert.IsAssignableFrom<IDictionary<string, object?>>(inspection!["effectiveProperties"]);
        Assert.Equal(new NodeBooleanValue(true), effective["checked"]);
        var provenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(inspection["propertyProvenance"]);
        var checkedProvenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(provenance["checked"]);
        var checkedSources = Assert.IsType<PreviewPropertyOrigin[]>(checkedProvenance["sources"]);
        Assert.Contains(checkedSources, origin => origin.Kind == "componentParameter" &&
            origin.ParameterId == parameter && origin.Detail!.Contains("override=temporary", StringComparison.Ordinal));
        var roleInspection = configured.State.Preview.Data.InspectEffectiveNode(configured.State.Preview.Session,
            Guid.Empty, anchor, role: "ClickSurface");
        Assert.Equal("ClickSurface", Assert.IsAssignableFrom<IDictionary<string, object?>>(roleInspection!["selectedRuntimePart"])["role"]);
        var address = Assert.IsAssignableFrom<IDictionary<string, object?>>(inspection["runtimeAddress"]);
        Assert.Equal(definitionId, address["componentDefinitionId"]);
        Assert.Equal(anchor, address["componentInstanceId"]);
        Assert.Same(configured, await store.ExecuteAsync(source.Id, state.SessionId, owner, command with
            { Component = settings with { Overrides = new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentBool(true) } } }));
        Assert.Equal("PREVIEW_OPERATION_CONFLICT", (await store.ExecuteAsync(source.Id, state.SessionId, owner,
            command with { Component = initial })).Code);
        Assert.Equal("PREVIEW_VERSION_CONFLICT", (await store.ExecuteAsync(source.Id, state.SessionId, owner,
            command with { OperationId = Guid.NewGuid() })).Code);
        var invalid = await store.ExecuteAsync(source.Id, state.SessionId, owner, new(Guid.NewGuid(), 1, PreviewSessionOperation.ConfigureComponent,
            Component: settings with { Overrides = new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentText("wrong") } }));
        Assert.Equal("INVALID_PLAYGROUND_CONFIGURATION", invalid.Code);
        Assert.Same(configured.State, (await store.GetAsync(source.Id, state.SessionId, owner)).State);
        var interacted = await store.ExecuteAsync(source.Id, state.SessionId, owner, new(Guid.NewGuid(), 1, PreviewSessionOperation.Interact,
            [new(anchor, "Change", "false", HasValue: true)]));
        Assert.Equal("OK", interacted.Code);
        Assert.Equal("false", interacted.State!.Preview.Session.Values[anchor]);
        var interactedInspection = interacted.State.Preview.Data.InspectEffectiveNode(interacted.State.Preview.Session,
            Guid.Empty, anchor, role: "ClickSurface")!;
        var interactedProperties = Assert.IsAssignableFrom<IDictionary<string, object?>>(interactedInspection["effectiveProperties"]);
        Assert.Equal(new NodeBooleanValue(false), interactedProperties["checked"]);
        var interactedProvenance = Assert.IsAssignableFrom<IDictionary<string, object?>>(interactedInspection["propertyProvenance"]);
        var interactedChecked = Assert.IsAssignableFrom<IDictionary<string, object?>>(interactedProvenance["checked"]);
        Assert.Equal("runtimeControl", Assert.IsType<PreviewPropertyOrigin>(interactedChecked["effectiveSource"]).Kind);
        var presentation = await store.ExecuteAsync(source.Id, state.SessionId, owner, new(Guid.NewGuid(), 2, PreviewSessionOperation.Presentation,
            Presentation: new(TokenTheme.Dark, new(480, 300))));
        Assert.Equal("OK", presentation.Code);
        Assert.Equal("false", presentation.State!.Preview.Session.Values[anchor]);
        var restored = await store.ExecuteAsync(source.Id, state.SessionId, owner, new(Guid.NewGuid(), 3, PreviewSessionOperation.RestoreComponent));
        Assert.Equal("OK", restored.Code);
        Assert.Equal(4, restored.State!.Version);
        Assert.Equal(anchor, restored.State.Preview.PlaygroundAnchorId);
        Assert.Equal(initial.Viewport, restored.State.Preview.Session.Selection.Viewport);
        Assert.Equal(TokenTheme.Light, restored.State.Preview.Session.Selection.Theme);
        Assert.False(restored.State.Preview.Session.Values.ContainsKey(anchor));
        var restoredLayout = restored.State.Preview.Data.ReadSessionLayout(restored.State.Preview.Session, 7, runtimeScreen, null, 0, 100);
        Assert.Equal("OK", restoredLayout.Code);
        Assert.Equal(new NodeBooleanValue(false), restoredLayout.Response!.RenderNodes!.Single(n => n.Id == anchor).Properties!["checked"]);
    }

    [Fact]
    public async Task ComponentPlaygroundNumericPartUsesRealIncrementAndLeavesDocumentUnchanged()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Ellipse");
        source = source with { ComponentDefinitions = [new(component, "Round increment", "", root, [], [], [])
            { ControlTemplate = new("NumericInput", new Dictionary<Guid, string> { [root] = "Increment" }) }] };
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var result = await factory.CreateComponentAsync(source.Id, 7,
            new(component, null, TokenTheme.Light, new(400, 200), TemplateRole: "Increment"), new("viewer"));
        Assert.Equal("OK", result.Code);
        var preview = result.Preview!;
        var anchor = preview.PlaygroundAnchorId!.Value;
        var changed = ControlInteractionEngine.Execute(preview, new(anchor, "Click", Role: "Increment"));
        Assert.Equal("43", changed.Session.Values[anchor]);
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task ComponentPlaygroundIncompleteFullTemplateIsNotSubstitutedByNativeControl()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = source with { ComponentDefinitions = [new(component, "Incomplete", "", root, [], [], [])
            { ControlTemplate = new("NumericInput", new Dictionary<Guid, string>()) }] };
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var result = await factory.CreateComponentAsync(source.Id, 7,
            new(component, null, TokenTheme.Light, new(400, 200), TemplateRole: "Full"), new("viewer"));
        Assert.Equal("OK", result.Code);
        var preview = Assert.IsType<DocumentPreview>(result.Preview);
        Assert.Contains(preview.PlaygroundDiagnostics!, e => e.Code == "INVALID_CONTROL_PART_COUNT" && e.Message.Contains("ValueEditor"));
        Assert.Null(preview.PlaygroundContext);
        Assert.Equal("Frame", preview.Data.RuntimeDocument.Nodes.Single(n => n.Id == preview.PlaygroundAnchorId).Kind);
        Assert.Equal("PLAYGROUND_VISUAL_ONLY", Assert.Throws<PreviewInteractionException>(() =>
            ControlInteractionEngine.Execute(preview, new(preview.PlaygroundAnchorId!.Value, "Click"))).Code);
        var layout = preview.Data.ReadSessionLayout(preview.Session, 7, preview.Session.Selection.ScreenId, Guid.Empty, 0, 100);
        Assert.Equal("OK", layout.Code);
        Assert.Contains(layout.Response!.Boxes, b => b.ObjectId == preview.PlaygroundAnchorId);
    }

    [Fact]
    public async Task ComponentPlaygroundUsesPinnedIndependentPreviewSessionsWithoutChangingSource()
    {
        var screen = Guid.NewGuid(); var page = Guid.NewGuid(); var root = Guid.NewGuid();
        var definitionId = Guid.NewGuid(); var parameter = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Checkbox");
        source = source with
        {
            ComponentDefinitions = [new(definitionId, "Checkbox sample", "", root,
                [new(parameter, "Checked", ComponentParameterType.Bool, new ComponentBool(false))], [], [])
                { Bindings = [new(parameter, root, "checked")] }]
        };
        var serialized = JsonSerializer.Serialize(source);
        var authorization = new Authorization();
        var reader = new Reader(source);
        var factory = new CountingFactory(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()));
        using var store = new PreviewSessionStore(factory, authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"), Guid.NewGuid());
        var configuration = new ComponentPlaygroundStart(definitionId, null, TokenTheme.Light, new(320, 200));
        var a = await store.StartComponentAsync(source.Id, 7, configuration, owner);
        Assert.Equal("OK", a.Code);
        var first = a.State!;
        var b = await store.StartComponentAsync(source.Id, 7, configuration with { Theme = TokenTheme.Dark }, owner);
        Assert.Equal("OK", b.Code);
        var second = b.State!;
        var anchor = first.Preview.PlaygroundAnchorId!.Value;
        Assert.NotEqual(root, anchor);
        Assert.NotEqual(anchor, second.Preview.PlaygroundAnchorId!.Value);
        Assert.NotEqual(screen, first.Preview.Session.Selection.ScreenId);
        Assert.Equal(7, first.Preview.Revision);
        Assert.True(first.Preview.Session.IsInteractiveNode(anchor));
        Assert.False(first.Preview.Session.IsInteractiveNode(root));
        var visual = first.Preview.Data.ReadSessionLayout(first.Preview.Session, first.Preview.Revision,
            first.Preview.Session.Selection.ScreenId, null, 0, 100);
        Assert.Equal("OK", visual.Code);
        Assert.Contains(visual.Response!.RenderNodes!, n => n.Id == anchor);
        Assert.Equal("PREVIEW_SURFACE_NOT_FOUND", first.Preview.Data.ReadSessionLayout(first.Preview.Session,
            first.Preview.Revision, screen, null, 0, 100).Code);
        var click = new PreviewSessionCommand(Guid.NewGuid(), 0, PreviewSessionOperation.Interact, [new(anchor, "Change", "true", HasValue: true)]);
        var changed = await store.ExecuteAsync(source.Id, first.SessionId, owner, click);
        Assert.Equal("OK", changed.Code);
        Assert.Equal("true", changed.State!.Preview.Session.Values[anchor]);
        Assert.Same(changed, await store.ExecuteAsync(source.Id, first.SessionId, owner, click));
        Assert.Same(second, (await store.GetAsync(source.Id, second.SessionId, owner)).State);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(source.Id, first.SessionId, owner with { Scope = Guid.NewGuid() })).Code);
        var advance = await store.ExecuteAsync(source.Id, first.SessionId, owner,
            new(Guid.NewGuid(), 1, PreviewSessionOperation.AdvanceRevision, Revision: 8));
        Assert.Equal("PREVIEW_REVISION_CONFLICT", advance.Code);
        Assert.Equal(7, (await store.GetAsync(source.Id, first.SessionId, owner)).State!.Preview.Revision);
        var invalid = await store.StartComponentAsync(source.Id, 7, configuration with
        { Overrides = new Dictionary<Guid, ComponentValue> { [parameter] = new ComponentText("wrong type") } }, owner);
        Assert.Equal("INVALID_PLAYGROUND_CONFIGURATION", invalid.Code);
        Assert.Equal("FORBIDDEN", (await store.StartComponentAsync(source.Id, 7, configuration, new(new("outsider")))).Code);
        Assert.Equal("OK", (await store.StartComponentAsync(source.Id, 7, configuration, owner)).Code);
        Assert.Equal("OK", (await store.StartComponentAsync(source.Id, 7, configuration, owner)).Code);
        var readsAtCapacity = reader.Reads;
        var startsAtCapacity = factory.Starts;
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            store.StartComponentAsync(source.Id, 7, configuration, owner))),
            result => Assert.Equal("PREVIEW_SESSION_LIMIT", result.Code));
        Assert.Equal(readsAtCapacity, reader.Reads);
        Assert.Equal(startsAtCapacity, factory.Starts);
        Assert.Equal("OK", (await store.CloseAsync(source.Id, first.SessionId, owner)).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(source.Id, first.SessionId, owner)).Code);
        var reopened = await store.StartComponentAsync(source.Id, 7, configuration, owner);
        Assert.Equal("OK", reopened.Code);
        store.ReleaseScope(owner.Scope!.Value);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(source.Id, reopened.State!.SessionId, owner)).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(source.Id, second.SessionId, owner)).Code);
        Assert.Equal("OK", (await store.StartComponentAsync(source.Id, 7, configuration, owner with { Scope = Guid.NewGuid() })).Code);
        Assert.Equal(serialized, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task StartAdmissionIsBoundedAcrossActorsAndRollsBackOnFailureOrCancellation()
    {
        var fixture = new Fixture();
        var authorization = new Authorization(allowSecond: true);
        var reader = new Reader(fixture.Document);
        var factory = new CountingFactory(new DocumentPreviewFactory(authorization, reader, new Profile(), new NoRemoteReader()));
        using var store = new PreviewSessionStore(factory, authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var second = new PreviewSessionOwner(new("second"));
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        factory.BeforeStart = async ct =>
        {
            if (Interlocked.Increment(ref count) == 2) both.TrySetResult();
            await release.Task.WaitAsync(ct);
        };
        using var cancellation = new CancellationTokenSource();
        var one = store.StartAsync(fixture.Document.Id, 7, fixture.Selection, owner, cancellation.Token);
        var two = store.StartAsync(fixture.Document.Id, 7, fixture.Selection, second);
        await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("PREVIEW_SESSION_LIMIT", (await store.StartAsync(fixture.Document.Id, 7, fixture.Selection, owner)).Code);
        Assert.Equal(2, factory.Starts);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        release.SetResult();
        Assert.Equal("OK", (await two).Code);
        factory.BeforeStart = _ => Task.FromException(new InvalidOperationException("test failure"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StartAsync(fixture.Document.Id, 7, fixture.Selection, owner));
        factory.BeforeStart = null;
        Assert.Equal("OK", (await store.StartAsync(fixture.Document.Id, 7, fixture.Selection, owner)).Code);
    }

    [Fact]
    public async Task ComponentPlaygroundStartCorrelationClosesBeforeDuringAndAfterRegistration()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var root = Guid.NewGuid(); var component = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, root, "Frame");
        source = source with { ComponentDefinitions = [new(component, "Experiment", "", root, [], [], [])] };
        var authorization = new Authorization(allowSecond: true);
        var reader = new Reader(source);
        var factory = new CountingFactory(new DocumentPreviewFactory(authorization, reader, new VisualNodeProfile(), new NoRemoteReader()));
        using var store = new PreviewSessionStore(factory, authorization, reader);
        var browser = new PreviewSessionOwner(new("viewer"));
        var direct = browser with { Scope = Guid.NewGuid() };
        var tunnel = browser with { Scope = Guid.NewGuid() };
        var foreign = new PreviewSessionOwner(new("second"));
        var settings = new ComponentPlaygroundStart(component, null, TokenTheme.Light, new(320, 200));
        // A DELETE that overtakes the POST must not create a session later.
        var early = Guid.NewGuid();
        Assert.Equal("OK", (await store.CancelStartAsync(source.Id, early, browser)).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.StartComponentAsync(source.Id, 7, settings, browser, startId: early)).Code);
        Assert.Equal(0, factory.Starts);

        // Independent actors and grants may use the same correlation ID.
        var other = (await store.StartComponentAsync(source.Id, 7, settings, foreign, startId: early)).State!;
        var scoped = (await store.StartComponentAsync(source.Id, 7, settings, direct)).State!;
        var neighbor = (await store.StartComponentAsync(source.Id, 7, settings, tunnel)).State!;

        // Cancel while the factory is executing, with a deterministic barrier.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.BeforeStart = ct => { started.TrySetResult(); return release.Task.WaitAsync(ct); };
        var inFlightId = Guid.NewGuid();
        var opening = store.StartComponentAsync(source.Id, 7, settings, browser, startId: inFlightId);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var cancel = store.CancelStartAsync(source.Id, inFlightId, browser);
        Assert.False(cancel.IsCompleted);
        release.SetResult();
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await opening).Code);
        Assert.Equal("OK", (await cancel).Code);
        factory.BeforeStart = null;

        // Treat every response as lost: the caller knows the correlation only.
        // More cycles than the per-actor quota must all succeed.
        for (var index = 0; index < 6; index++)
        {
            var correlation = Guid.NewGuid();
            var registered = await store.StartComponentAsync(source.Id, 7, settings, browser, startId: correlation);
            Assert.Equal("OK", registered.Code);
            var id = registered.State!.SessionId;
            Assert.Equal("OK", (await store.CancelStartAsync(source.Id, correlation, direct)).Code);
            Assert.Equal("OK", (await store.GetAsync(source.Id, id, browser)).Code);
            Assert.Equal("OK", (await store.CancelStartAsync(source.Id, correlation, browser)).Code);
            Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(source.Id, id, browser)).Code);
        }
        store.ReleaseScope(direct.Scope!.Value);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(source.Id, scoped.SessionId, direct)).Code);
        Assert.Equal("OK", (await store.GetAsync(source.Id, neighbor.SessionId, tunnel)).Code);
        Assert.Equal("OK", (await store.GetAsync(source.Id, other.SessionId, foreign)).Code);
        Assert.Equal("OK", (await store.StartComponentAsync(source.Id, 7, settings, browser)).Code);
    }

    [Fact]
    public async Task ComponentPlaygroundIndividualHeaderUsesTheExactAuthoredTabAssignment()
    {
        var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var control = Guid.NewGuid();
        var source = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        source = DocumentStructureEditor.AddNode(source, screen, control, "TabControl");
        var original = source.Nodes.Single(n => n.Id == control).TabControl!;
        var definition = source.ComponentDefinitions.Single(d => d.Id == original.HeaderTemplate.DefinitionId);
        var title = definition.Parameters.Single(p => p.Name == "Title").Id;
        var width = definition.Parameters.Single(p => p.Name == "Border width").Id;
        var first = original.Tabs[0] with
        {
            HeaderTemplate = original.HeaderTemplate,
            HeaderParameters = new Dictionary<Guid, ComponentValue> { [width] = new ComponentNumber(1) }
        };
        var second = original.Tabs[1] with
        {
            HeaderTemplate = original.HeaderTemplate with { ContextBindings = new Dictionary<Guid, string>() },
            HeaderParameters = new Dictionary<Guid, ComponentValue> { [title] = new ComponentText("Second custom"), [width] = new ComponentNumber(2) }
        };
        source = TabControlDocument.SetDefinition(source, control, original with { Tabs = [first, second, .. original.Tabs.Skip(2)] });
        Assert.Empty(DocumentStructureValidator.Validate(source, new VisualNodeProfile()));
        var before = JsonSerializer.Serialize(source);
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(source), new VisualNodeProfile(), new NoRemoteReader());
        var settings = new ComponentPlaygroundStart(definition.Id, null, TokenTheme.Light, new(640, 480),
            TemplateRole: "IndividualHeader", SourceControlId: control, SourceTabId: first.ContentNodeId);
        var a = await factory.CreateComponentAsync(source.Id, 7, settings, new("viewer"));
        var b = await factory.CreateComponentAsync(source.Id, 7, settings with { SourceTabId = second.ContentNodeId }, new("viewer"));
        Assert.Equal("OK", a.Code);
        Assert.Equal("OK", b.Code);
        Assert.Equal("Title", a.Preview!.PlaygroundContextBindings![title]);
        Assert.Empty(b.Preview!.PlaygroundContextBindings!);
        var copied = b.Preview.Data.RuntimeDocument.Nodes.Single(n => n.Id == b.Preview.PlaygroundAnchorId).TabControl!;
        Assert.Equal(new ComponentNumber(1), copied.Tabs[0].HeaderParameters![width]);
        Assert.Equal(new ComponentNumber(2), copied.Tabs[1].HeaderParameters![width]);
        Assert.Equal(new ComponentText("Second custom"), copied.Tabs[1].HeaderParameters![title]);
        var edit = new Dictionary<Guid, ComponentValue> { [title] = new ComponentText("Temporary") };
        Assert.Equal("PLAYGROUND_CONTEXT_PARAMETER_READ_ONLY", (await factory.ReconfigureComponentAsync(a.Preview,
            settings with { Overrides = edit }, new("viewer"))).Code);
        var changed = await factory.ReconfigureComponentAsync(b.Preview,
            settings with { SourceTabId = second.ContentNodeId, Overrides = edit }, new("viewer"));
        Assert.Equal("OK", changed.Code);
        var updated = changed.Preview!.Data.RuntimeDocument.Nodes.Single(n => n.Id == changed.Preview.PlaygroundAnchorId).TabControl!;
        Assert.Equal(new ComponentText("Temporary"), updated.Tabs[1].HeaderParameters![title]);
        Assert.Equal(copied.Tabs.Select(t => t.ContentNodeId), updated.Tabs.Select(t => t.ContentNodeId));
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public async Task IncrementalStoreRejectsStaleAndForeignOperationsAndReplaysConfirmedRetry()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new SetDemoValue(f.Child, "clicked"), new Navigate(f.Other))
        ] };
        var authorization = new Authorization();
        var reader = new Reader(document);
        var factory = new DocumentPreviewFactory(authorization, reader, new Profile(), new NoRemoteReader());
        using var store = new PreviewSessionStore(factory, authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"), Guid.NewGuid());
        var started = await store.StartAsync(document.Id, 7, f.Selection, owner);
        Assert.Equal("OK", started.Code);
        var id = started.State!.SessionId;
        var command = new PreviewSessionCommand(Guid.NewGuid(), 0, PreviewSessionOperation.Interact,
            [new(f.Node, "Click")]);
        var first = await store.ExecuteAsync(document.Id, id, owner, command);
        Assert.Equal("OK", first.Code);
        Assert.Equal(1, first.State!.Version);
        Assert.Equal(f.Other, first.State.Preview.Session.Selection.ScreenId);
        Assert.Single(first.Steps!);
        var retried = await store.ExecuteAsync(document.Id, id, owner, command);
        Assert.Same(first, retried);
        Assert.Equal("PREVIEW_OPERATION_CONFLICT", (await store.ExecuteAsync(document.Id, id, owner,
            command with { Operation = PreviewSessionOperation.Reset, Interactions = null })).Code);
        Assert.Equal("PREVIEW_VERSION_CONFLICT", (await store.ExecuteAsync(document.Id, id, owner,
            command with { OperationId = Guid.NewGuid() })).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(document.Id, id,
            owner with { Scope = Guid.NewGuid() })).Code);
        Assert.Equal("FORBIDDEN", (await store.GetAsync(document.Id, id, new(new("outsider")))).Code);
        var back = await store.ExecuteAsync(document.Id, id, owner, new(Guid.NewGuid(), 1, PreviewSessionOperation.Back));
        Assert.Equal(f.Selection, back.State!.Preview.Session.Selection);
        Assert.Empty(back.State.Preview.Session.Values);
        Assert.Equal(1, reader.Reads);
        Assert.Equal("OK", (await store.CloseAsync(document.Id, id, owner)).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(document.Id, id, owner)).Code);
    }

    [Fact]
    public async Task IndependentRevisionPreservesNavigationAndValuesAndSerializesConcurrentInteraction()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new SetDemoValue(f.Child, "retained"),
                new Navigate(f.Other), new OpenOverlay(f.Overlay)),
            f.Scenario(f.Overlay, f.OverlayNode, PreviewEvent.Click, new CloseOverlay())
        ] };
        var authorization = new Authorization();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var journal = new TaskCompletionSource<DocumentReconnectResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader(document)
        {
            NextDocument = document with { Name = "Updated" },
            Reconnect = ct => { entered.SetResult(); return journal.Task.WaitAsync(ct); }
        };
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new Profile(), new NoRemoteReader()),
            authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"), Guid.NewGuid());
        var id = (await store.StartAsync(document.Id, 7, f.Selection, owner)).State!.SessionId;
        Assert.Equal("OK", (await store.ExecuteAsync(document.Id, id, owner,
            new(Guid.NewGuid(), 0, PreviewSessionOperation.Interact, [new(f.Node, "Click")]))).Code);
        var advance = new PreviewSessionCommand(Guid.NewGuid(), 1, PreviewSessionOperation.AdvanceRevision, Revision: 8);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.ExecuteAsync(document.Id, id,
            owner with { Scope = Guid.NewGuid() }, advance)).Code);
        var advancing = store.ExecuteAsync(document.Id, id, owner, advance);
        await entered.Task;
        var action = new PreviewSessionCommand(Guid.NewGuid(), 1, PreviewSessionOperation.Interact, [new(f.OverlayNode, "Click")]);
        var concurrent = store.ExecuteAsync(document.Id, id, owner, action);
        Assert.False(concurrent.IsCompleted);
        journal.SetResult(new("EVENTS", 8, [new(document.Id, 8, Guid.NewGuid(), "editor", "rename-document", new DocumentRenamed("Updated"))]));

        var advanced = await advancing;
        var state = advanced.State!;
        Assert.Equal("OK", advanced.Code);
        Assert.Equal(2, state.Version);
        Assert.Equal(id, state.SessionId);
        Assert.Equal(8, state.Preview.Revision);
        Assert.Equal(f.Other, state.Preview.Session.Selection.ScreenId);
        Assert.Equal(f.Dataset, state.Preview.Session.Selection.DatasetId);
        Assert.Equal(f.Overlay, Assert.Single(state.Preview.Session.Overlays));
        Assert.Equal("retained", state.Preview.Session.Values[f.Child]);
        Assert.True(state.Preview.Session.CanGoBack);
        Assert.Equal("PREVIEW_VERSION_CONFLICT", (await concurrent).Code);
        Assert.Same(advanced, await store.ExecuteAsync(document.Id, id, owner, advance));
        Assert.Equal("PREVIEW_OPERATION_CONFLICT", (await store.ExecuteAsync(document.Id, id, owner, advance with { Revision = 9 })).Code);

        var interacted = await store.ExecuteAsync(document.Id, id, owner, action with { ExpectedVersion = 2 });
        Assert.Equal("OK", interacted.Code);
        Assert.Empty(interacted.State!.Preview.Session.Overlays);
        Assert.Equal(8, interacted.State.Preview.Revision);
        var restored = await store.ExecuteAsync(document.Id, id, owner, new(Guid.NewGuid(), 3, PreviewSessionOperation.Back));
        Assert.Equal(f.Overlay, Assert.Single(restored.State!.Preview.Session.Overlays));
        restored = await store.ExecuteAsync(document.Id, id, owner, new(Guid.NewGuid(), 4, PreviewSessionOperation.Back));
        Assert.Equal(f.Selection, restored.State!.Preview.Session.Selection);
        Assert.Equal(2, reader.Reads);
    }

    [Fact]
    public async Task CancellingRevisionProofLeavesThePreviousSessionAvailable()
    {
        var f = new Fixture();
        var authorization = new Authorization();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource<DocumentReconnectResult>();
        var reader = new Reader(f.Document)
        {
            NextDocument = f.Document with { Name = "Updated" },
            Reconnect = ct => { entered.SetResult(); return waiting.Task.WaitAsync(ct); }
        };
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new Profile(), new NoRemoteReader()),
            authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var original = (await store.StartAsync(f.Document.Id, 7, f.Selection, owner)).State!;
        var advance = new PreviewSessionCommand(Guid.NewGuid(), original.Version, PreviewSessionOperation.AdvanceRevision, Revision: 8);
        using var cancellation = new CancellationTokenSource();
        var advancing = store.ExecuteAsync(f.Document.Id, original.SessionId, owner, advance, cancellation.Token);
        await entered.Task;
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => advancing);
        Assert.Same(original, (await store.GetAsync(f.Document.Id, original.SessionId, owner)).State);

        reader.Reconnect = _ => Task.FromResult(new DocumentReconnectResult("EVENTS", 8,
            [new(f.Document.Id, 8, Guid.NewGuid(), "editor", "rename-document", new DocumentRenamed("Updated"))]));
        var retried = await store.ExecuteAsync(f.Document.Id, original.SessionId, owner, advance);
        Assert.Equal(8, retried.State!.Preview.Revision);
        Assert.Equal(1, retried.State.Version);
    }

    [Theory]
    [InlineData("history-gap")]
    [InlineData("historical-screen")]
    [InlineData("dataset")]
    [InlineData("component")]
    public async Task RevisionWithoutProofClosesTheSession(string conflict)
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new Navigate(f.Other))
        ] };
        var change = new CommittedDocumentEvent(document.Id, 8, Guid.NewGuid(), "editor", conflict,
            conflict switch
            {
                "dataset" => new DatasetFixtureReplaced(f.Dataset, "[1]"),
                "component" => new NodeNameSet(Guid.NewGuid(), "Component source"),
                _ => new NodeDeleted(f.Child)
            });
        if (conflict is "historical-screen" or "component") change = change with { AffectedScreenIds = [f.Screen] };
        var authorization = new Authorization();
        var reader = new Reader(document)
        {
            Reconnect = _ => Task.FromResult(new DocumentReconnectResult("EVENTS", 8, conflict == "history-gap" ? [] : [change]))
        };
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new Profile(), new NoRemoteReader()),
            authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var id = (await store.StartAsync(document.Id, 7, f.Selection, owner)).State!.SessionId;
        Assert.Equal("OK", (await store.ExecuteAsync(document.Id, id, owner,
            new(Guid.NewGuid(), 0, PreviewSessionOperation.Interact, [new(f.Node, "Click")]))).Code);
        Assert.Equal("PREVIEW_REVISION_CONFLICT", (await store.ExecuteAsync(document.Id, id, owner,
            new(Guid.NewGuid(), 1, PreviewSessionOperation.AdvanceRevision, Revision: 8))).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(document.Id, id, owner)).Code);
        Assert.Equal(1, reader.Reads);
    }

    private sealed class ManualPreviewClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan delta) => now += delta;
    }

    [Fact]
    public async Task IdleSessionsExpireAndCapacityEvictionDoesNotTouchTheDocument()
    {
        var f = new Fixture();
        var authorization = new Authorization();
        var reader = new Reader(f.Document);
        var clock = new ManualPreviewClock();
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new Profile(), new NoRemoteReader()),
            authorization, reader, clock, TimeSpan.FromMinutes(5));
        var owner = new PreviewSessionOwner(new("viewer"));
        var ids = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            var started = await store.StartAsync(f.Document.Id, 7, f.Selection, owner);
            Assert.Equal("OK", started.Code);
            ids.Add(started.State!.SessionId);
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(f.Document.Id, ids[0], owner)).Code);
        Assert.Equal("OK", (await store.GetAsync(f.Document.Id, ids[^1], owner)).Code);
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(f.Document.Id, ids[^1], owner)).Code);
        Assert.Equal(5, reader.Reads);
    }

    [Fact]
    public async Task StoreExecutesTenThousandNewActionsWithoutReplayingHistory()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new SetDemoValue(f.Child, "clicked"))
        ] };
        var authorization = new Authorization();
        var reader = new Reader(document);
        using var store = new PreviewSessionStore(new DocumentPreviewFactory(authorization, reader, new Profile(), new NoRemoteReader()), authorization, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var started = await store.StartAsync(document.Id, 7, f.Selection, owner);
        Assert.Equal("OK", started.Code);
        var state = started.State!;
        var action = new ControlInteraction(f.Node, "Click");
        for (var index = 0; index < 10_000; index++)
        {
            var result = await store.ExecuteAsync(document.Id, state.SessionId, owner,
                new(Guid.NewGuid(), state.Version, PreviewSessionOperation.Interact, [action]));
            Assert.Equal("OK", result.Code);
            Assert.Single(result.Steps!);
            state = result.State!;
        }
        Assert.Equal(10_000, state.Version);
        Assert.Equal(1, reader.Reads);
        Assert.Equal("clicked", state.Preview.Session.Values[f.Child]);
        Assert.Equal("OK", (await store.CloseAsync(document.Id, state.SessionId, owner)).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(document.Id, state.SessionId, owner)).Code);
    }

    [Fact]
    public async Task PresentationChangeRetainsNavigationValuesAndResetUsesNewTheme()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new SetDemoValue(f.Child, "clicked"), new Navigate(f.Other))
        ] };
        var session = (await f.Create(document)).Preview!.Session.Trigger(f.Node, PreviewEvent.Click);
        var viewport = new PreviewViewport(420, 300);
        var changed = session.WithPresentation(TokenTheme.Light, viewport);
        Assert.Equal(f.Other, changed.Selection.ScreenId);
        Assert.Equal("clicked", changed.Values[f.Child]);
        Assert.Equal(viewport, changed.Selection.Viewport);
        Assert.Equal(TokenTheme.Light, changed.Back().Selection.Theme);
        Assert.Equal(f.Screen, changed.Back().Selection.ScreenId);
        Assert.Equal(viewport, changed.Reset().Selection.Viewport);
        Assert.Empty(changed.Reset().Values);
    }

    [Fact]
    public async Task BackHistoryIsBoundedWithoutLimitingInteractions()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new SetDemoValue(f.Child, "clicked"))
        ] };
        var start = (await f.Create(document)).Preview!.Session;
        var current = start;
        for (var index = 0; index < 10_000; index++)
            current = current.Trigger(f.Node, PreviewEvent.Click);
        Assert.Equal("clicked", current.Values[f.Child]);
        var count = 0;
        while (current.CanGoBack)
        {
            current = current.Back();
            count++;
        }
        Assert.Equal(256, count);
        Assert.Empty(current.Reset().Values);
        Assert.False(current.RestartFlow().CanGoBack);
        Assert.Empty(start.Values);
    }

    [Fact]
    public async Task TabInstancesReplayLocalScenariosAndDoNotShareSelection()
    {
        var library = Guid.NewGuid(); var screen = Guid.NewGuid(); var page = Guid.NewGuid();
        var source = Guid.NewGuid(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [library, screen])],
            [new(library, [], new(800, 600)), new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, library, source, "TabControl");
        var config = document.Nodes.Single(n => n.Id == source).TabControl!;
        var button = Guid.NewGuid(); var input = Guid.NewGuid();
        document = DocumentStructureEditor.AddNode(document, config.Tabs[0].ContentNodeId, button, "Button");
        document = DocumentStructureEditor.AddNode(document, config.Tabs[1].ContentNodeId, input, "TextInput");
        var component = new ComponentDefinition(Guid.NewGuid(), "Reusable Tabs", "", source, [], [], []);
        document = document with
        {
            ComponentDefinitions = [.. document.ComponentDefinitions, component],
            Scenarios = [
                new(Guid.NewGuid(), library, source, PreviewEvent.Change, [new SetDemoValue(input, "Selected")]),
                new(Guid.NewGuid(), library, button, PreviewEvent.Click, [new SetDemoValue(source, config.Tabs[1].ContentNodeId.ToString("D"))])
            ]
        };
        foreach (var id in new[] { first, second })
            document = DocumentStructureEditor.InsertComponentInstance(document, screen,
                document.Screens.Single(s => s.Id == screen).ChildIds.Count,
                new NodeStructure(id, "TabControl", []),
                new ComponentInstance(id, component.Id, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()));
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));
        var selection = new PreviewSelection(screen, null, null, TokenTheme.Light, new(800, 600));
        var factory = new DocumentPreviewFactory(new Authorization(), new Reader(document), profile, new NoRemoteReader());
        var started = await factory.CreateAsync(document.Id, 7, selection, new("viewer"));
        Assert.Equal("OK", started.Code);
        var session = started.Preview!.Session;
        var diagnostics = new List<LayoutDiagnostic>();
        var projected = PreviewTreeProjection.Expand(document, screen, profile, null, TokenTheme.Light, diagnostics);
        Assert.Empty(diagnostics);
        var a = projected.Nodes.Single(n => n.Id == first).TabControl!;
        var b = projected.Nodes.Single(n => n.Id == second).TabControl!;
        Assert.NotEqual(a.Tabs[1].ContentNodeId, b.Tabs[1].ContentNodeId);
        Assert.Same(session, session.SelectTab(first, a.DefaultTabId!.Value));
        var changed = session.SelectTab(first, a.Tabs[1].ContentNodeId);
        Assert.Equal(a.Tabs[1].ContentNodeId, changed.TabSelections()[first]);
        Assert.DoesNotContain(second, changed.TabSelections().Keys);
        Assert.Single(changed.Values, v => v.Value == "Selected");
        Assert.Same(changed, changed.SelectTab(first, a.Tabs[1].ContentNodeId));
        var firstContent = projected.Nodes.Single(n => n.Id == a.Tabs[0].ContentNodeId);
        var firstButton = Assert.Single(projected.Nodes, n => firstContent.ChildIds.Contains(n.Id) && n.Kind == "Button").Id;
        // The original button is only interactive in the active content of its occurrence.
        Assert.Throws<InvalidOperationException>(() => changed.Trigger(firstButton, PreviewEvent.Click));
        var programmatic = session.Trigger(firstButton, PreviewEvent.Click);
        Assert.Equal(a.Tabs[1].ContentNodeId, programmatic.TabSelections()[first]);
        Assert.DoesNotContain(programmatic.Values, v => v.Value == "Selected");
        Assert.Empty(changed.Reset().Values);
    }

    [Fact]
    public void TabProjectionDoesNotRescanDocumentNodesForEachHeader()
    {
        var firstScreen = Guid.NewGuid();
        var secondScreen = Guid.NewGuid();
        var firstTabControl = Guid.NewGuid();
        var otherTabControls = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        var numericInput = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [],
            [new(firstScreen, [], new(800, 600)), new(secondScreen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, firstScreen, firstTabControl, "TabControl");
        foreach (var id in otherTabControls)
            document = DocumentStructureEditor.AddNode(document, secondScreen, id, "TabControl");
        document = DocumentStructureEditor.AddNode(document, secondScreen, numericInput, "NumericInput");

        var first = Expand(firstScreen, [firstTabControl]);
        var second = Expand(secondScreen, otherTabControls);
        Assert.Equal(first.NodePasses, second.NodePasses);
        Assert.Contains(second.Projection.Nodes, node =>
            node.NumericPart is { Role: "ValueEditor" } part && part.ControlId == numericInput);

        (DocumentStructure Projection, int NodePasses) Expand(Guid screen, Guid[] tabControls)
        {
            var nodes = new EnumeratedNodes(document.Nodes);
            var diagnostics = new List<LayoutDiagnostic>();
            var projected = PreviewTreeProjection.Expand(document with { Nodes = nodes }, screen,
                new VisualNodeProfile(), null, TokenTheme.Light, diagnostics, new PreviewProjectionOptions {
            ExpandComponents = false
        });
            Assert.Empty(diagnostics);
            foreach (var control in tabControls)
                Assert.Single(projected.Nodes, node => node.TabHeader is { Selected: true } header && header.ControlId == control);
            return (projected, nodes.Passes);
        }
    }

    private sealed class EnumeratedNodes(IReadOnlyList<NodeStructure> nodes) : IReadOnlyList<NodeStructure>
    {
        public int Passes { get; private set; }
        public int Count => nodes.Count;
        public NodeStructure this[int index] => nodes[index];

        public IEnumerator<NodeStructure> GetEnumerator()
        {
            Passes++;
            return nodes.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task SessionUsesOneAuthorizedRevisionAndNeverMutatesTheDocument()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [f.Scenario(f.Screen, f.Child, PreviewEvent.Change, new SetDemoValue(f.Child, "local"), new SelectDataset(null))] };
        var before = JsonSerializer.Serialize(document);
        var reader = new Reader(document);
        var factory = new DocumentPreviewFactory(new Authorization(), reader, new Profile(), new NoRemoteReader());
        Assert.Equal("FORBIDDEN", (await factory.CreateAsync(document.Id, 7, f.Selection, new("outsider"))).Code);
        Assert.Equal(0, reader.Reads);
        var result = await factory.CreateAsync(document.Id, 7, f.Selection, new("viewer"));
        Assert.Equal("OK", result.Code);
        Assert.Equal(1, reader.Reads);
        Assert.Equal(document.Id, result.Preview!.DocumentId);
        Assert.Equal(7, result.Preview.Revision);
        var start = result.Preview.Session;
        Assert.Equal(f.Selection, start.Selection);
        var changed = start.Trigger(f.Child, PreviewEvent.Change);
        Assert.Equal("local", changed.Values[f.Child]);
        Assert.Null(changed.Selection.DatasetId);
        Assert.Equal(f.Variant, changed.Selection.VariantId);
        Assert.Empty(start.Values);
        Assert.Equal(before, JsonSerializer.Serialize(document));
        Assert.Equal("REVISION_NOT_FOUND", (await factory.CreateAsync(document.Id, 6, f.Selection, new("viewer"))).Code);
        Assert.Equal("INVALID_DOCUMENT", (await new DocumentPreviewFactory(new Authorization(), reader, new EmptyNodeProfile(), new NoRemoteReader()).CreateAsync(document.Id, 7, f.Selection, new("viewer"))).Code);
    }

    [Fact]
    public async Task ActionsNavigateWithOwnedVariantsAndIndependentDatasetAndBackRestoresAllAxes()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [f.Scenario(f.Screen, f.Child, PreviewEvent.Click,
            new SetDemoValue(f.Child, "first"), new Navigate(f.Other), new ShowVariant(f.OtherVariant), new SelectDataset(null), new SetDemoValue(f.OtherNode, "second"))] };
        var start = (await f.Create(document)).Preview!.Session;
        var next = start.Trigger(f.Child, PreviewEvent.Click);
        Assert.Equal(f.Other, next.Selection.ScreenId);
        Assert.Equal(f.OtherVariant, next.Selection.VariantId);
        Assert.Null(next.Selection.DatasetId);
        Assert.Equal(2, next.Values.Count);
        Assert.Equal(start.Selection, next.Back().Selection);
        Assert.Empty(next.Back().Values);
        var selected = next.Select(next.Selection with { DatasetId = f.Dataset, Theme = TokenTheme.Light, Viewport = new(320, 600) });
        Assert.Equal(f.OtherVariant, selected.Selection.VariantId);
        Assert.Equal(next.Selection, selected.Back().Selection);
        Assert.Throws<InvalidOperationException>(() => next.Select(next.Selection with { VariantId = f.Variant }));
        Assert.Throws<InvalidOperationException>(() => next.Select(next.Selection with { Theme = (TokenTheme)42 }));
        Assert.Throws<InvalidOperationException>(() => next.Trigger(f.Child, PreviewEvent.Click));
    }

    [Fact]
    public async Task NestedOverlaysUseActiveNodesAndHistoryAndManualScreenChangesDismissThem()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new OpenOverlay(f.Overlay)),
            f.Scenario(f.Overlay, f.OverlayNode, PreviewEvent.Click, new SetDemoValue(f.OverlayNode, "overlay"), new OpenOverlay(f.Other)),
            f.Scenario(f.Other, f.OtherNode, PreviewEvent.Leave, new CloseOverlay()),
            f.Scenario(f.Overlay, f.OverlayNode, PreviewEvent.Leave, new CloseOverlay(), new SetDemoValue(f.Node, "underlying"), new ShowVariant(f.Variant))] };
        var start = (await f.Create(document)).Preview!.Session;
        var first = start.Trigger(f.Node, PreviewEvent.Click);
        Assert.Throws<InvalidOperationException>(() => first.Trigger(f.Node, PreviewEvent.Click));
        var second = first.Trigger(f.OverlayNode, PreviewEvent.Click);
        Assert.Equal(new[] { f.Overlay, f.Other }, second.Overlays);
        Assert.Equal(f.Selection, second.Selection);
        var closed = second.Trigger(f.OtherNode, PreviewEvent.Leave).Trigger(f.OverlayNode, PreviewEvent.Leave);
        Assert.Empty(closed.Overlays);
        Assert.Equal("underlying", closed.Values[f.Node]);
        Assert.Single(closed.Back().Overlays);
        Assert.Equal(2, closed.Back().Back().Overlays.Count);
        Assert.Empty(second.Select(second.Selection with { ScreenId = f.Other, VariantId = null }).Overlays);
        Assert.Equal(f.Selection, second.Reset().Selection);
        Assert.Empty(second.Reset().Values);
        Assert.Empty(second.Reset().Overlays);
        Assert.False(second.RestartFlow().CanGoBack);
    }

    [Fact]
    public async Task ContextualActionsValidateAfterResetAndAcrossMultipleScenarioHandlersAtomically()
    {
        var f = new Fixture();
        var document = f.Document with { Scenarios = [
            f.Scenario(f.Other, f.OtherNode, PreviewEvent.Click, new ResetPreview(), new ShowVariant(f.OtherVariant)),
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new Navigate(f.Other)),
            f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new SetDemoValue(f.Node, "wrong screen"))] };
        var start = (await f.Create(document)).Preview!.Session;
        Assert.Throws<InvalidOperationException>(() => start.Trigger(f.Node, PreviewEvent.Click));
        Assert.Equal(f.Selection, start.Selection);
        Assert.Empty(start.Values);
        Assert.False(start.CanGoBack);
        var other = start.Select(start.Selection with { ScreenId = f.Other, VariantId = null });
        Assert.Throws<InvalidOperationException>(() => other.Trigger(f.OtherNode, PreviewEvent.Click));
        Assert.Equal(f.Other, other.Selection.ScreenId);
    }

    [Fact]
    public async Task InvalidReferencesAndActionSequencesAndSelectionsAreRejected()
    {
        var f = new Fixture();
        foreach (var actions in new PreviewAction[][] { [new Navigate(f.Other), new ShowVariant(f.Variant)],
            [new OpenOverlay(f.Other), new SetDemoValue(f.Node, "wrong")], [new SelectDataset(f.Node)], [new Navigate(Guid.NewGuid())] })
            Assert.Equal("INVALID_DOCUMENT", (await f.Create(f.Document with { Scenarios = [f.Scenario(f.Screen, f.Node, PreviewEvent.Click, actions)] })).Code);
        foreach (var selection in new[] { f.Selection with { VariantId = f.OtherVariant }, f.Selection with { DatasetId = f.Node },
            f.Selection with { ScreenId = f.Node }, f.Selection with { Viewport = new(double.NaN, 0) } })
            Assert.Equal("INVALID_PREVIEW", (await f.Create(selection: selection)).Code);
    }

    [Fact]
    public async Task SessionDetachesMutableScenarioListsAndEachSessionHasItsOwnHistory()
    {
        var f = new Fixture(); var actions = new PreviewAction[] { new SetDemoValue(f.Node, "original") };
        var document = f.Document with { Scenarios = [f.Scenario(f.Screen, f.Node, PreviewEvent.Click, actions)] };
        var first = (await f.Create(document)).Preview!.Session;
        var second = (await f.Create(document)).Preview!.Session;
        actions[0] = new SetDemoValue(f.Node, "mutated");
        Assert.Equal("original", first.Trigger(f.Node, PreviewEvent.Click).Values[f.Node]);
        Assert.Empty(second.Values);
        Assert.False(second.CanGoBack);
    }

    [Fact]
    public async Task HistoricalDocumentReadIsUsedInsteadOfLatestDraft()
    {
        var f = new Fixture(); var directory = Path.Combine(Path.GetTempPath(), "figvam-preview-" + Guid.NewGuid());
        try
        {
            var journal = new SqliteDocumentJournal(directory, new Profile());
            await journal.InitializeAsync(f.Document);
            var handler = new DocumentCommandHandler(new EditAuthorization(), journal, new Profile());
            Assert.True((await handler.HandleAsync(new CreateScenarioCommand(f.Document.Id, Guid.NewGuid(),
                f.Scenario(f.Screen, f.Node, PreviewEvent.Click, new SetDemoValue(f.Node, "new revision"))), new("editor"))).Accepted);
            var factory = new DocumentPreviewFactory(new Authorization(), journal, new Profile(), new NoRemoteReader());
            var result = await factory.CreateAsync(f.Document.Id, 0, f.Selection, new("viewer"));
            Assert.Equal("OK", result.Code);
            Assert.Equal(0, result.Preview!.Revision);
            Assert.Empty(result.Preview.Session.Trigger(f.Node, PreviewEvent.Click).Values);
            var latest = (await factory.CreateAsync(f.Document.Id, null, f.Selection, new("viewer"))).Preview!;
            Assert.Equal(1, latest.Revision);
            Assert.Equal("new revision", latest.Session.Trigger(f.Node, PreviewEvent.Click).Values[f.Node]);
            result.Preview.Session.Select(f.Selection with { DatasetId = null }).Reset();
            Assert.Equal(1, (await journal.ReadAsync(f.Document.Id))!.Revision);
            Assert.Equal(JsonSerializer.Serialize(f.Document), JsonSerializer.Serialize((await ((IDocumentStateReader)journal).ReadAsync(f.Document.Id, 0)).State!.Document));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private sealed class EditAuthorization : IDocumentAuthorization
    {
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken token) => ValueTask.FromResult(false);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
    }
}
