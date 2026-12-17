using System.Collections.Immutable;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Tests;

public sealed class ScreenLayoutCacheTests
{
    [Fact]
    public async Task PagesShareCalculationButEachChecksAccessAndReadsACommittedRevision()
    {
        var fixture = new Fixture();
        var first = await fixture.Layout(fixture.Query with { Limit = 1 });
        var calculations = fixture.Profile.Calls;
        var second = await fixture.Layout(fixture.Query with { Revision = 7, Offset = 1 });
        Assert.Equal(fixture.Screen, Assert.Single(first.Boxes).ObjectId);
        Assert.Equal(fixture.Text, Assert.Single(second.Boxes).ObjectId);
        Assert.Equal(first.Total, second.Total);
        Assert.Empty(second.Diagnostics);
        Assert.Equal(calculations, fixture.Profile.Calls);

        fixture.AllowRead = false;
        Assert.Equal("FORBIDDEN", (await fixture.Read(fixture.Query)).Code);
        fixture.AllowRead = true;
        fixture.Revision = 8;
        fixture.Document = fixture.Document with
        {
            Screens = [fixture.Document.Screens[0] with { Dimensions = new(900, 600) }, fixture.Document.Screens[1]]
        };
        var revised = await fixture.Layout(fixture.Query);
        Assert.Equal(8, revised.Revision);
        Assert.Equal(900, revised.Boxes[0].Bounds.Width);
        Assert.True(fixture.Profile.Calls > calculations);
        fixture.Deleted = true;
        Assert.Equal("DOCUMENT_NOT_FOUND", (await fixture.Read(fixture.Query)).Code);
    }

    [Fact]
    public async Task PreviewContextChangesUseTheirOwnGeometryAndOverrides()
    {
        var fixture = new Fixture();
        var design = await fixture.Layout(fixture.Query);
        var preview = fixture.Query with { Viewport = new(350, 240) };
        var first = await fixture.Layout(preview);
        Assert.Equal(800, design.Boxes[0].Bounds.Width);
        Assert.Equal(350, first.Boxes[0].Bounds.Width);
        Assert.Equal(240, first.Boxes[0].Bounds.Height);
        Assert.Equal(100, first.Boxes[1].Bounds.Width);
        Assert.Equal(120, (await fixture.Layout(preview with { Theme = TokenTheme.Dark })).Boxes[1].Bounds.Width);
        Assert.Equal(180, (await fixture.Layout(preview with { VariantId = fixture.Variant })).Boxes[1].Bounds.Width);
        Assert.Equal(60, (await fixture.Layout(preview with { DatasetId = fixture.OtherDataset })).Boxes[1].Bounds.X);
        Assert.Equal(300, (await fixture.Layout(preview with { Viewport = new(350, 300) })).Boxes[0].Bounds.Height);
        Assert.Equal(fixture.OtherScreen, (await fixture.Layout(preview with { ScreenId = fixture.OtherScreen })).Boxes[0].ObjectId);

        var before = fixture.Profile.Calls;
        var tail = await fixture.Layout(preview with { Offset = 1, Limit = 1 });
        Assert.Equal(first.Boxes[1], Assert.Single(tail.Boxes));
        Assert.Equal(new NodeNumberValue(15), Assert.Single(tail.Overrides!).Properties["x"]);
        Assert.Equal(before, fixture.Profile.Calls);
        Assert.IsType<NodeTokenValue>(fixture.Document.Nodes[0].Properties["width"]);
        Assert.DoesNotContain("x", fixture.Document.Nodes[0].Properties.Keys);
    }

    [Fact]
    public async Task HypotheticalGeometryDoesNotChangeDocumentOrEvictAcceptedLayout()
    {
        var fixture = new Fixture();
        var document = fixture.Document;
        var accepted = await fixture.Layout(fixture.Query);
        var query = fixture.Query with
        {
            Revision = fixture.Revision,
            GeometryPreview = new Dictionary<Guid, Dictionary<string, double>>
            {
                [fixture.Text] = new() { ["width"] = 150 }
            }
        };
        var hypothetical = await fixture.Layout(query);
        Assert.Equal(150, hypothetical.Boxes.Single(b => b.ObjectId == fixture.Text).Bounds.Width);
        Assert.Equal(fixture.Revision, hypothetical.Revision);
        Assert.Same(document, fixture.Document);
        var calculations = fixture.Profile.Calls;
        Assert.Equal(accepted.Boxes[1], (await fixture.Layout(fixture.Query)).Boxes[1]);
        Assert.Equal(calculations, fixture.Profile.Calls);
        Assert.Equal("INVALID_QUERY", (await fixture.Read(query with { Revision = null })).Code);
        Assert.Equal("INVALID_QUERY", (await fixture.Read(query with { Viewport = new(350, 240) })).Code);
        Assert.Equal("INVALID_QUERY", (await fixture.Read(query with
        {
            GeometryPreview = new Dictionary<Guid, Dictionary<string, double>>
            {
                [Guid.NewGuid()] = new() { ["width"] = 150 }
            }
        })).Code);
    }

    [Fact]
    public async Task InteractiveInputsParticipateInReuseAcrossPages()
    {
        var fixture = new Fixture();
        var query = fixture.Query with { Viewport = new(350, 240) };
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var button = Guid.NewGuid();
        fixture.Document = DocumentStructureEditor.AddNode(fixture.Document, fixture.Screen, button, "Button");
        ScreenLayoutQuery[] states =
        [
            query with { TabSelections = new Dictionary<Guid, Guid?> { [firstKey] = secondKey } },
            query with { TabHeaderStates = new Dictionary<Guid, ControlVisualState> { [firstKey] = ControlVisualState.Hover } },
            query with { NumericValues = new Dictionary<Guid, double> { [firstKey] = 2, [secondKey] = 3 } },
            query with { ControlPartStates = new Dictionary<Guid, ControlVisualState> { [firstKey] = ControlVisualState.Pressed } },
            query with { SemanticPartStates = [new(button, null, "Hover")] },
            query with { SemanticPartStates = [new(button, "ClickSurface", "Pressed")] }
        ];
        await fixture.Layout(query);
        foreach (var state in states)
        {
            var before = fixture.Profile.Calls;
            await fixture.Layout(state);
            Assert.True(fixture.Profile.Calls > before);
            var calculated = fixture.Profile.Calls;
            await fixture.Layout(state with { Offset = 1, Limit = 1 });
            Assert.Equal(calculated, fixture.Profile.Calls);
        }

        var cached = fixture.Profile.Calls;
        await fixture.Layout(states[2] with
        {
            NumericValues = new Dictionary<Guid, double> { [secondKey] = 3, [firstKey] = 2 }
        });
        Assert.Equal(cached, fixture.Profile.Calls);

        // These node IDs do not identify a split. The base result must not mask transient validation.
        Assert.Equal("INVALID_QUERY", (await fixture.Read(query with
        {
            SplitRatios = new Dictionary<Guid, double> { [fixture.Text] = 0.5 }
        })).Code);
    }

    [Fact]
    public async Task ButtonAliasesAndEffectiveFlagsReuseTheCacheWithoutChangingTheDocument()
    {
        var fixture = new Fixture();
        var button = Guid.NewGuid();
        fixture.Document = DocumentStructureEditor.AddNode(fixture.Document, fixture.Screen, button, "Button");
        var query = fixture.Query with { Viewport = new(800, 600) };
        var baseline = fixture.Document;
        var hover = query with { SemanticPartStates = [new(button, null, "Hover, Focused")] };
        var first = await fixture.Layout(hover);
        var calls = fixture.Profile.Calls;
        var equivalent = await fixture.Layout(query with
        {
            SemanticPartStates = [new(button, "ClickSurface", "Pressed"), new(button, "ClickSurface", "Focused, Hover")]
        });
        Assert.Equal(calls, fixture.Profile.Calls);
        Assert.Equal(first.RenderNodes!.ToArray(), equivalent.RenderNodes!.ToArray());
        Assert.Equal(ControlVisualState.Hover | ControlVisualState.Focused,
            first.RenderNodes!.Single(n => n.Id == button).ButtonState);
        var reset = await fixture.Layout(query with
        {
            ControlPartStates = new Dictionary<Guid, ControlVisualState> { [button] = ControlVisualState.Hover },
            SemanticPartStates = [new(button, "ClickSurface", "Pressed"), new(button, null, "Default")]
        });
        Assert.Equal(ControlVisualState.Default, reset.RenderNodes!.Single(n => n.Id == button).ButtonState);
        Assert.Null((await fixture.Layout(query)).RenderNodes!.Single(n => n.Id == button).ButtonState);
        var invalid = await fixture.Read(query with { SemanticPartStates = [new(fixture.Text, null, "Hover")] });
        Assert.Equal("CONTROL_ROLE_REQUIRED", invalid.Code);
        Assert.Equal(fixture.Text, invalid.StateDiagnostic!.NodeId);
        Assert.Same(baseline, fixture.Document);
    }

    [Fact]
    public async Task PagesKeepTheProjectedTabSelectionAndNumericPartStateForTheirRequest()
    {
        var fixture = new Fixture();
        var tabControl = Guid.NewGuid();
        var numericInput = Guid.NewGuid();
        fixture.Document = DocumentStructureEditor.AddNode(fixture.Document, fixture.Screen, tabControl, "TabControl");
        fixture.Document = DocumentStructureEditor.AddNode(fixture.Document, fixture.Screen, numericInput, "NumericInput");
        var tabs = fixture.Document.Nodes.Single(node => node.Id == tabControl).TabControl!;
        var nextTab = tabs.Tabs[1].ContentNodeId;
        var query = fixture.Query with { Viewport = new(800, 600) };
        var first = await fixture.Layout(query);
        Assert.Empty(first.Diagnostics);
        Assert.Equal(tabs.DefaultTabId, SelectedTab(first));
        var defaultHeader = Header(first, nextTab);
        var editor = Editor(first);
        Assert.Equal(0, editor.NumericPart!.Value);
        Assert.False(editor.NumericPart.Invalid);

        var changed = query with
        {
            TabSelections = new Dictionary<Guid, Guid?> { [tabControl] = nextTab },
            NumericValues = new Dictionary<Guid, double> { [numericInput] = 100 },
            ControlPartStates = new Dictionary<Guid, ControlVisualState> { [editor.NumericPart.StateKey] = ControlVisualState.Invalid }
        };
        var next = await fixture.Layout(changed);
        Assert.Empty(next.Diagnostics);
        Assert.Equal(nextTab, SelectedTab(next));
        Assert.Equal(100, Editor(next).NumericPart!.Value);
        Assert.True(Editor(next).NumericPart!.Invalid);

        var offset = Array.FindIndex(next.Boxes.ToArray(), box => box.ObjectId == editor.Id);
        var computed = fixture.Profile.Calls;
        var page = await fixture.Layout(changed with { Offset = offset, Limit = 1 });
        Assert.Equal(Editor(next), Assert.Single(page.RenderNodes!));
        Assert.Equal(computed, fixture.Profile.Calls);

        var hovered = await fixture.Layout(query with
        {
            TabHeaderStates = new Dictionary<Guid, ControlVisualState> { [defaultHeader.Id] = ControlVisualState.Hover }
        });
        Assert.NotEqual(defaultHeader.Properties!["backgroundColor"], Header(hovered, nextTab).Properties!["backgroundColor"]);
        var semantic = await fixture.Layout(query with
        {
            SemanticPartStates = [new(tabControl, "Header", "Hover", nextTab), new(tabControl, "Header", "Pressed", nextTab)]
        });
        Assert.NotEqual(Header(hovered, nextTab).Properties!["backgroundColor"], Header(semantic, nextTab).Properties!["backgroundColor"]);
        var reverse = await fixture.Layout(query with
        {
            SemanticPartStates = [new(tabControl, "Header", "Pressed", nextTab), new(tabControl, "Header", "Hover", nextTab)]
        });
        Assert.Equal(Header(hovered, nextTab).Properties!["backgroundColor"], Header(reverse, nextTab).Properties!["backgroundColor"]);
        Assert.Equal(tabs.DefaultTabId, fixture.Document.Nodes.Single(node => node.Id == tabControl).TabControl!.DefaultTabId);
        Assert.Equal(0, Editor(await fixture.Layout(query)).NumericPart!.Value);

        static StructureItem Editor(ScreenLayoutResponse layout) =>
            Assert.Single(layout.RenderNodes!, item => item.NumericPart?.Role == "ValueEditor");

        static StructureItem Header(ScreenLayoutResponse layout, Guid tabId) =>
            Assert.Single(layout.RenderNodes!, item => item.TabHeader?.TabId == tabId);

        static Guid SelectedTab(ScreenLayoutResponse layout) =>
            Assert.Single(layout.RenderNodes!, item => item.TabHeader?.Selected == true).TabHeader!.TabId;
    }

    [Fact]
    public async Task ConcurrentReadersShareTheCalculationWhenAnotherWaiterCancels()
    {
        var fixture = new Fixture();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        fixture.Profile.BeforeFirstLookup = () =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
        };
        var first = Task.Run(() => fixture.Layout(fixture.Query with { Limit = 1 }));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var canceled = fixture.Read(fixture.Query with { Offset = 1 }, cancellation.Token);
            var other = fixture.Layout(fixture.Query with { Offset = 1 });
            Assert.False(other.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
            release.Set();
            Assert.Equal(fixture.Text, Assert.Single((await other).Boxes).ObjectId);
            Assert.Equal(fixture.Screen, Assert.Single((await first).Boxes).ObjectId);
            var expected = new Fixture();
            await expected.Layout(expected.Query);
            Assert.Equal(expected.Profile.Calls, fixture.Profile.Calls);
        }
        finally
        {
            release.Set();
            await first;
        }
    }

    [Fact]
    public async Task ManyViewportsEvictOlderResultsButKeepTheRecentlyUsedPage()
    {
        var fixture = new Fixture();
        await fixture.Layout(fixture.Query);
        var recent = fixture.Query with { Viewport = new(400, 600) };
        await fixture.Layout(recent);
        for (var width = 401; width <= 432; width++)
        {
            await fixture.Layout(recent with { Viewport = new(width, 600) });
            await fixture.Layout(recent);
        }
        var before = fixture.Profile.Calls;
        await fixture.Layout(recent with { Offset = 1 });
        Assert.Equal(before, fixture.Profile.Calls);
        Assert.Equal(800, (await fixture.Layout(fixture.Query)).Boxes[0].Bounds.Width);
        Assert.True(fixture.Profile.Calls > before);
    }

    private sealed class Fixture : IDocumentAuthorization, IDocumentStateReader
    {
        private readonly DocumentStructureQueries service;
        public readonly Guid Screen = Guid.NewGuid();
        public readonly Guid OtherScreen = Guid.NewGuid();
        public readonly Guid Text = Guid.NewGuid();
        public readonly Guid Variant = Guid.NewGuid();
        public readonly Guid OtherDataset = Guid.NewGuid();
        public readonly CountingProfile Profile = new();
        public DocumentStructure Document { get; set; }
        public long Revision { get; set; } = 7;
        public bool AllowRead { get; set; } = true;
        public bool Deleted { get; set; }
        public ScreenLayoutQuery Query => new(Screen);

        public Fixture()
        {
            var firstDataset = Guid.NewGuid();
            var width = new DesignToken(Guid.NewGuid(), "Text width", TokenType.Dimension,
                new Dictionary<TokenTheme, TokenExpression>
                {
                    [TokenTheme.Light] = new LiteralTokenValue(new DimensionValue(100)),
                    [TokenTheme.Dark] = new LiteralTokenValue(new DimensionValue(120))
                }) { Category = TokenCategory.Size };
            Document = new(Guid.NewGuid(), [],
                [new(Screen, [Text], new(800, 600))
                {
                    Variants = [new(Variant, "Wide", [new(Text, "width", new NodeNumberValue(180))])]
                }, new(OtherScreen, [], new(400, 300))],
                [new(Text, "Text", [])
                {
                    Properties = ImmutableSortedDictionary<string, NodePropertyValue>.Empty
                        .Add("width", new NodeTokenValue(width.Id)),
                    DataBindings = ImmutableSortedDictionary<string, NodeDataBinding>.Empty
                        .Add("x", new(firstDataset, new([], ExpectedType: DataExpectedType.Number)))
                }])
            {
                Datasets = [new(firstDataset, "First fixture", "15"), new(OtherDataset, "Second fixture", "60")],
                Tokens = [width]
            };
            service = new(this, this, Profile);
        }

        public Task<ScreenLayoutQueryResult> Read(ScreenLayoutQuery query, CancellationToken cancellationToken = default)
            => service.ReadScreenLayoutAsync(Document.Id, query, new("reader"), cancellationToken);

        public async Task<ScreenLayoutResponse> Layout(ScreenLayoutQuery query)
        {
            var result = await Read(query);
            Assert.Equal("OK", result.Code);
            return Assert.IsType<ScreenLayoutResponse>(result.Response);
        }

        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid documentId, CancellationToken ct) => ValueTask.FromResult(AllowRead);
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid documentId, CancellationToken ct) => ValueTask.FromResult(false);
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid documentId, CancellationToken ct) => ValueTask.FromResult(false);
        public Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken cancellationToken = default)
            => Task.FromResult(Deleted ? new DocumentStateReadResult("DOCUMENT_NOT_FOUND") :
                new DocumentStateReadResult("OK", new(Document, Revision)));
    }

    private sealed class CountingProfile : INodeProfile
    {
        private readonly VisualNodeProfile profile = new();
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public Action? BeforeFirstLookup { get; set; }
        public PortableUiProfileReference Identity => profile.Identity;
        public IReadOnlyList<NodeKindDefinition> Kinds => profile.Kinds;
        public IReadOnlyList<string> PreviewActions => profile.PreviewActions;
        public bool SupportsPreviewEvent(string kind, PreviewEvent @event) => profile.SupportsPreviewEvent(kind, @event);
        public bool SupportsPreviewAction(PreviewAction action) => profile.SupportsPreviewAction(action);
        public bool SupportsDemoValue(string kind) => profile.SupportsDemoValue(kind);
        public bool IsKnownKind(string kind) => profile.IsKnownKind(kind);
        public bool CanContainChildren(string kind) => profile.CanContainChildren(kind);

        public NodePropertyDefinition? GetProperty(string kind, string property)
        {
            if (Interlocked.Increment(ref calls) == 1) BeforeFirstLookup?.Invoke();
            return profile.GetProperty(kind, property);
        }
    }
}
