using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

internal sealed class FixtureBuilder(FixtureShape shape)
{
    private static readonly string[] ScreenTypes = ["Dashboard", "Catalog", "Edit record", "Settings", "Data table", "Media library"];
    private static readonly string[][] SectionLabels =
    [
        ["Activity", "Revenue", "Conversion", "Service health"],
        ["Office", "Travel", "Home", "Accessories"],
        ["Contact", "Address", "Preferences", "Review"],
        ["Workspace", "Security", "Notifications", "Billing"],
        ["Open orders", "Processing", "Completed", "Returns"],
        ["Campaigns", "Banners", "Photography", "Archive"]
    ];
    private static readonly NodeColorValue[] Accents =
    [
        new(44, 104, 170), new(30, 122, 102), new(124, 77, 161),
        new(54, 95, 116), new(138, 82, 23), new(160, 56, 95)
    ];
    private static readonly string[] Icons = ["activity", "package", "pencil", "settings", "table", "image"];

    private readonly List<NodeStructure> definitionNodes = [];
    private readonly List<ComponentDefinition> definitions = [];
    private readonly List<ComponentInstance> instances = [];
    private readonly List<DocumentAssetContent> assets = [];
    private readonly List<PreviewScenario> scenarios = [];
    private readonly List<DocumentDataset> datasets = [];
    private readonly List<ScreenStructure> screens = [];
    private readonly List<PageStructure> pages = [];
    private readonly List<NodeStructure> screenNodes = [];
    private Guid TextStyle => Id("style/label");
    private Guid AccentToken => Id("token/accent");
    private Guid BadgeColorToken => Id("token/badge-color");
    private Guid BadgeAliasToken => Id("token/badge-alias");
    public IReadOnlyList<DocumentAssetContent> Assets => assets;

    public IEnumerable<(string Type, Guid Id, Guid TitleId)> ScreenTargets =>
        screens.Select((screen, index) => (ScreenTypes[index % ScreenTypes.Length], screen.Id, Id($"screen/{index}/title")));

    public Guid Id(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{(shape.Synchronization ? "figvam-synchronization-v1" : "figvam-navigation-v1")}/{shape.Name}/{shape.Pages}/{shape.ScreensPerPage}/{shape.NodesPerScreen}/{shape.Depth}/{key}")).AsSpan(0, 16));

    public DocumentStructure Build()
    {
        var sharedAsset = AddArtwork("shared", 0);
        var badge = AddBadge("shared", "In review", Accents[0]);
        if (shape.Synchronization)
            badge = AddBadgeContainer(badge);
        var numeric = AddNumericTemplate();
        var header = AddTabTemplate();
        for (var pageIndex = 0; pageIndex < shape.Pages; pageIndex++)
        {
            var screenIds = new List<Guid>();
            for (var localIndex = 0; localIndex < shape.ScreensPerPage; localIndex++)
            {
                var index = pageIndex * shape.ScreensPerPage + localIndex;
                screenIds.Add(AddScreen(index, sharedAsset, badge, numeric, header));
            }
            pages.Add(new(Id($"page/{pageIndex}"), screenIds) { Name = $"Workspace {pageIndex + 1:00}" });
        }

        var tokens = new List<DesignToken>
        {
            new(AccentToken, "navigation.accent", TokenType.Color, new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = new LiteralTokenValue(new ColorValue(43, 82, 135)),
                [TokenTheme.Dark] = new LiteralTokenValue(new ColorValue(147, 191, 249))
            })
        };
        if (shape.Synchronization)
        {
            tokens.Add(new(BadgeColorToken, "synchronization.badge.color", TokenType.Color, new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = new LiteralTokenValue(new ColorValue(44, 104, 170)),
                [TokenTheme.Dark] = new LiteralTokenValue(new ColorValue(18, 60, 72))
            }));
            tokens.Add(new(BadgeAliasToken, "synchronization.badge.background", TokenType.Color, new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = new TokenAlias(BadgeColorToken),
                [TokenTheme.Dark] = new TokenAlias(BadgeColorToken)
            }));
        }

        return new(Id("document"), pages, screens, screenNodes)
        {
            Name = $"Navigation fixture {shape.Name}",
            Assets = assets.Select(asset => asset.Asset).ToArray(),
            ComponentDefinitions = definitions,
            ComponentInstances = instances,
            Datasets = datasets,
            Scenarios = scenarios,
            Tokens = tokens,
            Styles =
            [
                new(TextStyle, "Workspace label", DesignStyleType.TextStyle,
                    Props(("textColor", new NodeTokenValue(AccentToken))))
            ]
        };
    }

    private Guid AddScreen(int index, Guid sharedAsset, Guid sharedBadge,
        ControlTemplateConfiguration numeric, ControlTemplateAssignment header)
    {
        var family = index % ScreenTypes.Length;
        var screenName = $"{ScreenTypes[family]} {index + 1:00}";
        var scope = $"screen/{index}";
        var screenId = Id(scope);
        var accent = Accents[family];
        var sections = SectionLabels[family];
        var uniqueAsset = AddArtwork(scope, index + 1);
        var uniqueBadge = AddBadge(scope, sections[0], accent);
        var dataset = Id($"{scope}/dataset");
        datasets.Add(new(dataset, $"{screenName} data", JsonSerializer.Serialize(new
        {
            summary = $"{sections[0]} · {36 + index} records"
        })));
        var tree = new ScreenTree();
        Guid Add(Guid? parent, string key, string kind, string name, params (string, NodePropertyValue)[] properties) =>
            tree.Add(parent, new(Id($"{scope}/{key}"), kind, []) { Name = name, Properties = Props(properties) });

        var title = Add(null, "title", "Text", "Screen title", ("x", N(62)), ("y", N(24)), ("width", N(450)),
            ("fontSize", N(26)), ("fontWeight", N(700)), ("text", S(screenName)), ("textStyle", new NodeStyleValue(TextStyle)));
        Add(null, "category-icon", "Icon", "Workspace icon", ("x", N(24)), ("y", N(29)), ("iconName", S(Icons[family])),
            ("strokeColor", accent));
        var action = Add(null, "action", "Button", "Primary action", ("x", N(1060)), ("y", N(24)), ("width", N(190)),
            ("backgroundColor", accent), ("text", S(family == 2 ? "Save draft" : "Next workspace")));
        var stats = Add(null, "summary", "Text", "Data summary", ("x", N(24)), ("y", N(71)), ("width", N(350)),
            ("text", S(sections[0])), ("textStyle", new NodeStyleValue(TextStyle)));
        tree.Update(stats, node => node with
        {
            DataBindings = node.DataBindings.Add("text", new(dataset, new([new DataProperty("summary")], ExpectedType: DataExpectedType.String)))
        });

        var toolbar = Add(null, "toolbar", "Frame", "Filter bar", ("x", N(24)), ("y", N(112)), ("width", N(1226)),
            ("height", N(48)), ("layout", E("Horizontal")), ("gap", N(12)));
        Add(toolbar, "search", "TextInput", "Search", ("width", N(240)), ("placeholder", S($"Search {sections[0].ToLowerInvariant()}")));
        var stepper = Add(toolbar, "quantity", "NumericInput", "Items per batch", ("width", N(220)), ("value", N(12)));
        tree.Update(stepper, node => node with { ControlTemplate = numeric });
        foreach (var (key, definition) in new[] { ("shared", sharedBadge), ("unique", uniqueBadge) })
        {
            if (shape.Synchronization && key == "shared" && index % shape.ScreensPerPage != 0)
                continue;
            var badge = Add(toolbar, $"badge/{key}", "Frame", $"{key} status badge", ("width", N(158)), ("height", N(38)));
            instances.Add(new(badge, definition, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()));
        }

        var split = Add(null, "split", "Frame", "Details split view", ("layout", E("Split")), ("splitRatio", N(0.60)),
            ("x", N(24)), ("y", N(184)), ("width", N(1226)), ("height", N(172)));
        var left = Add(split, "split-left", "Frame", "Summary panel", ("backgroundColor", new NodeColorValue(231, 238, 249)));
        var right = Add(split, "split-right", "Frame", "Illustration panel", ("backgroundColor", new NodeColorValue(240, 244, 249)));
        Add(left, "split-note", "Text", "Section summary", ("x", N(14)), ("y", N(12)), ("width", N(340)), ("text", S(sections[1])));
        Add(left, "shared-thumbnail", "Image", "Shared chart thumbnail", ("x", N(430)), ("y", N(20)), ("width", N(250)),
            ("height", N(128)), ("asset", new NodeAssetValue(sharedAsset)), ("altText", S("Quarterly activity chart")));
        Add(right, "cover", "Image", "Workspace illustration", ("x", N(12)), ("y", N(12)), ("width", N(258)), ("height", N(142)),
            ("asset", new NodeAssetValue(uniqueAsset)), ("fit", E("Cover")), ("altText", S($"{sections[1]} illustration")));
        var tabs = Add(null, "tabs", "TabControl", "Workspace tabs", ("x", N(24)), ("y", N(365)), ("width", N(1226)),
            ("height", N(105)), ("headerGap", N(8)));
        var tabItems = sections.Take(2).Select((label, tabIndex) =>
        {
            var tab = Add(tabs, $"tab/{tabIndex}", "Frame", label);
            Add(tab, $"tab/{tabIndex}/note", "Text", $"{label} notes", ("x", N(12)), ("y", N(6)), ("width", N(340)),
                ("text", S($"Recent changes in {label.ToLowerInvariant()}")));
            return new TabItem(tab, label);
        }).ToArray();
        tree.Update(tabs, node => node with { TabControl = new(tabItems, tabItems[0].ContentNodeId, TabHeaderPlacement.Top, header) });

        var flow = family switch { 0 or 1 or 5 => "Grid", 2 or 3 => "Vertical", _ => "Horizontal" };
        var body = Add(null, "content", "Frame", "Scrollable content", ("x", N(24)), ("y", N(491)), ("width", N(1226)),
            ("height", N(380)), ("layout", E("Vertical")), ("overflow", E("ScrollVertical")), ("gap", N(12)));
        var nesting = left;
        for (var level = 3; level <= shape.Depth - 1; level++)
        {
            nesting = Add(nesting, $"nest/{level}", level % 2 == 1 ? "Group" : "Frame", $"Summary group {level}",
                ("x", N(6)), ("y", N(level == 3 ? 46 : 2)));
        }
        Add(nesting, "nested-caption", "Text", "Nested annotation", ("width", N(200)), ("text", S("Updated today")));

        // Definitions must have a structural parent. Keep the editable sources in the screen tree
        // under a hidden frame so the fixture uses exactly the requested pages and screens.
        var library = Add(null, "library", "Frame", "Component source library", ("visible", new NodeBooleanValue(false)));
        var libraryNodes = definitionNodes.ToDictionary(node => node.Id);
        foreach (var root in definitions.Select(definition => definition.RootNodeId).Where(libraryNodes.ContainsKey))
            AddDefinition(library, root);
        definitionNodes.Clear();

        for (var block = 0; tree.Count < shape.NodesPerScreen; block++)
        {
            var section = sections[block % sections.Length];
            var blockPath = $"section/{block}";
            var grid = flow == "Grid";
            var itemsPerBlock = family is 1 or 5 ? 12 : 16;
            var card = Add(body, blockPath, "Frame", $"{section} {block + 1}", ("layout", E(flow)),
                ("width", N(1198)), ("height", N(family is 1 or 5 ? 212 : family is 2 or 3 ? 510 : 94)),
                ("gap", N(8)), ("paddingLeft", N(8)), ("paddingTop", N(8)), ("backgroundColor", new NodeColorValue(243, 246, 251)));
            if (grid)
            {
                tree.Update(card, node => node with { Properties = node.Properties
                    .Add("gridColumns", S(family is 1 or 5 ? "Fill:1, Fill:1, Fill:1, Fill:1, Fill:1, Fill:1" :
                        "Fill:1, Fill:1, Fill:1, Fill:1, Fill:1, Fill:1, Fill:1, Fill:1"))
                    .Add("gridRows", S(family is 1 or 5 ? "Fixed:96, Fixed:96" : "Fixed:36, Fixed:36"))
                    .Add("gridRowGap", N(8)).Add("gridColumnGap", N(8)) });
            }
            for (var item = 0; item < itemsPerBlock && tree.Count < shape.NodesPerScreen; item++)
            {
                var key = $"{blockPath}/{item}";
                var rowLabel = $"{section} {1 + block * itemsPerBlock + item:000}";
                var image = family is 1 or 5 && item % 3 != 2;
                if (image)
                {
                    var asset = (block + item / 3) % 2 == 0 ? sharedAsset : uniqueAsset;
                    Add(card, key, "Image", rowLabel, ("asset", new NodeAssetValue(asset)), ("altText", S(rowLabel)),
                        ("width", N(184)), ("height", N(88)), ("widthMode", E("Fill")), ("fit", E("Cover")));
                }
                else if (family is 2 or 3 && item % 3 == 1)
                    Add(card, key, "TextInput", rowLabel, ("width", N(340)), ("height", N(28)), ("placeholder", S(rowLabel)));
                else
                {
                    var text = family switch
                    {
                        0 => item % 2 == 0 ? rowLabel : $"{18 + index + block * 3 + item}%",
                        4 => item % 2 == 0 ? $"#{4000 + block * 20 + item}" : section,
                        _ => rowLabel
                    };
                    Add(card, key, "Text", rowLabel, ("width", N(family == 4 ? 65 : 144)), ("height", N(23)),
                        ("text", S(text)), ("textStyle", new NodeStyleValue(TextStyle)));
                }
            }
        }

        var variant = Id($"{scope}/variant");
        var screenCount = shape.Pages * shape.ScreensPerPage;
        scenarios.Add(new(Id($"{scope}/scenario"), screenId, action, PreviewEvent.Click,
            family == 2 || screenCount == 1
                ? [new ShowVariant(variant), new SelectDataset(dataset)]
                : [new Navigate(Id($"screen/{(index + 1) % screenCount}"))]));
        var alternateTitle = $"{screenName} · Review";
        screens.Add(new(screenId, tree.Roots, new(1280, 900)) { Name = screenName,
            Variants = [new(variant, "Review", [new(title, "text", S(alternateTitle))])] });
        screenNodes.AddRange(tree.Build());
        return screenId;

        void AddDefinition(Guid parent, Guid id)
        {
            var source = libraryNodes[id];
            tree.Add(parent, source);
            foreach (var child in source.ChildIds) AddDefinition(id, child);
        }
    }

    private Guid AddBadge(string scope, string label, NodeColorValue accent)
    {
        var root = Id($"{scope}/badge/root");
        var text = Id($"{scope}/badge/text");
        var definition = Id($"{scope}/badge/definition");
        NodePropertyValue background = shape.Synchronization && scope == "shared" ? new NodeTokenValue(BadgeAliasToken) : accent;
        definitionNodes.Add(new(root, "Frame", [text]) { Name = "Status badge",
            Properties = Props(("width", N(158)), ("height", N(38)), ("backgroundColor", background), ("cornerRadius", N(8))) });
        definitionNodes.Add(new(text, "Text", []) { Name = label,
            Properties = Props(("x", N(12)), ("y", N(7)), ("width", N(132)), ("text", S(label)),
                ("textColor", new NodeColorValue(255, 255, 255))) });
        definitions.Add(new(definition, scope == "shared" ? "Shared review badge" : $"{label} {scope}", "", root, [], [], []));
        return definition;
    }

    private Guid AddBadgeContainer(Guid badgeDefinition)
    {
        var definition = Id("shared/badge-container/definition");
        var root = Id("shared/badge-container/root");
        var anchor = Id("shared/badge-container/instance");
        definitionNodes.Add(new(root, "Frame", [anchor]) { Name = "Review status",
            Properties = Props(("width", N(158)), ("height", N(38))) });
        definitionNodes.Add(new(anchor, "Frame", []) { Name = "Nested review badge",
            Properties = Props(("width", N(158)), ("height", N(38))) });
        definitions.Add(new(definition, "Shared review status", "", root, [], [], []));
        instances.Add(new(anchor, badgeDefinition, null, new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>()));
        return definition;
    }

    private ControlTemplateConfiguration AddNumericTemplate()
    {
        var root = Id("stepper/root");
        var editor = Id("stepper/editor");
        var decrement = Id("stepper/decrement");
        var increment = Id("stepper/increment");
        var placeholder = Id("stepper/placeholder");
        var definition = Id("stepper/definition");
        definitionNodes.Add(new(root, "Frame", [decrement, editor, increment]) { Name = "Inventory stepper",
            Properties = Props(("width", N(220)), ("height", N(40)), ("layout", E("Horizontal")), ("gap", N(6))) });
        definitionNodes.Add(new(editor, "TextInput", []) { Name = "Amount field", Properties = Props(("width", N(128))) });
        foreach (var (id, label) in new[] { (decrement, "−"), (increment, "+") })
        {
            definitionNodes.Add(new(id, "Button", []) { Name = label, Properties = Props(("width", N(40)),
                ("backgroundColor", new NodeTokenValue(AccentToken)), ("text", S(label))) });
        }
        definitions.Add(new(definition, "Inventory numeric template", "", root,
            [new(placeholder, "Placeholder", ComponentParameterType.Text, new ComponentText("Quantity"))], [], [])
        {
            Bindings = [new(placeholder, editor, "placeholder")],
            ControlTemplate = new("NumericInput", new Dictionary<Guid, string>
            {
                [editor] = "ValueEditor", [decrement] = "Decrement", [increment] = "Increment"
            })
        });
        return new(new(new(definition, new Dictionary<Guid, string> { [placeholder] = "Placeholder" }, []),
            new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>());
    }

    private ControlTemplateAssignment AddTabTemplate()
    {
        var root = Id("tab-header/root");
        var label = Id("tab-header/label");
        var title = Id("tab-header/title");
        var definition = Id("tab-header/definition");
        definitionNodes.Add(new(root, "Frame", [label]) { Name = "Pill tab",
            Properties = Props(("width", N(160)), ("height", N(36)), ("backgroundColor", new NodeColorValue(225, 233, 246)), ("cornerRadius", N(16))) });
        definitionNodes.Add(new(label, "Text", []) { Name = "Tab caption",
            Properties = Props(("x", N(10)), ("y", N(6)), ("width", N(140)), ("textStyle", new NodeStyleValue(TextStyle))) });
        definitions.Add(new(definition, "Workspace pill tabs", "", root,
            [new(title, "Title", ComponentParameterType.Text, new ComponentText("Section"))], [], [])
        {
            Bindings = [new(title, label, "text")],
            ControlTemplate = new("TabControl", new Dictionary<Guid, string> { [root] = "Header" })
        });
        return new(definition, new Dictionary<Guid, string> { [title] = "Title" }, []);
    }

    private Guid AddArtwork(string scope, int index)
    {
        var id = Id($"{scope}/artwork");
        var hue = Accents[(index + 1) % Accents.Length];
        var color = $"#{hue.Red:x2}{hue.Green:x2}{hue.Blue:x2}";
        var bars = string.Concat(Enumerable.Range(0, 12).Select(bar =>
        {
            var height = 15 + (index * 47 + bar * bar * 13 + bar * 11) % 115;
            return $"""<rect x="{42 + 24 * bar}" y="{184 - height}" width="16" height="{height}" rx="4" fill="{color}" opacity="0.76"/>""";
        }));
        var bytes = Encoding.UTF8.GetBytes($"""
            <svg xmlns="http://www.w3.org/2000/svg" width="360" height="216" viewBox="0 0 360 216">
              <rect width="360" height="216" rx="20" fill="#e6edf7"/>
              <rect x="20" y="20" width="320" height="176" rx="12" fill="#ffffff"/>
              <path d="M37 78 H320 M37 114 H320 M37 149 H320 M37 184 H320" fill="none" stroke="#d3ddeb"/>
              <circle cx="49" cy="43" r="7" fill="{color}"/>
              <rect x="67" y="39" width="{85 + index}" height="8" rx="4" fill="#c6d4e8"/>
              {bars}
            </svg>
            """);
        var asset = DocumentAssetContentFormat.Inspect(id, "image/svg+xml", bytes)
            ?? throw new InvalidOperationException($"Artwork validation failed for {scope}.");
        assets.Add(new(asset, bytes));
        return id;
    }

    private static NodeNumberValue N(double value) => new(value);
    private static NodeStringValue S(string value) => new(value);
    private static NodeEnumValue E(string value) => new(value);
    private static ImmutableSortedDictionary<string, NodePropertyValue> Props(params (string Name, NodePropertyValue Value)[] values) =>
        values.ToImmutableSortedDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);

    private sealed class ScreenTree
    {
        private readonly Dictionary<Guid, NodeStructure> nodes = [];
        private readonly Dictionary<Guid, List<Guid>> children = [];
        public List<Guid> Roots { get; } = [];
        public int Count => nodes.Count;

        public Guid Add(Guid? parent, NodeStructure node)
        {
            nodes.Add(node.Id, node);
            children.Add(node.Id, []);
            (parent is Guid id ? children[id] : Roots).Add(node.Id);
            return node.Id;
        }

        public void Update(Guid id, Func<NodeStructure, NodeStructure> update) => nodes[id] = update(nodes[id]);
        public IEnumerable<NodeStructure> Build() => nodes.Values.Select(node => node with { ChildIds = children[node.Id] });
    }
}
