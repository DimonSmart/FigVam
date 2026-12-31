using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FigVam.Domain.Components;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

public static class TabControlDocument
{
    // AddNode is replayed by the journal. All generated IDs must therefore
    // be deterministic functions of the saved command and prior document.
    private static Guid Derive(Guid scope, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{scope:D}:{key}")).AsSpan(0, 16));

    private static ImmutableSortedDictionary<string, NodePropertyValue> Properties(
        params (string Key, NodePropertyValue Value)[] values) =>
        values.ToImmutableSortedDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    public static DocumentStructure Initialize(DocumentStructure document, Guid nodeId, bool sharedTemplatePage = true)
    {
        document = DefaultHeader(document, out var assignment, sharedTemplatePage: sharedTemplatePage);
        var tabs = new[] { "Overview", "Details", "Settings" }
            .Select((title, index) => new TabItem(Derive(nodeId, $"tab-{index}"), title)).ToArray();
        var content = tabs.SelectMany(tab =>
        {
            var textId = Derive(tab.ContentNodeId, "text");
            return new[]
            {
                new NodeStructure(tab.ContentNodeId, "Frame", [textId]) { Name = tab.Title },
                new NodeStructure(textId, "Text", []) { Name = tab.Title,
                    Properties = Properties(("x", new NodeNumberValue(20)), ("y", new NodeNumberValue(20)),
                        ("text", new NodeStringValue(tab.Title))) }
            };
        });
        return document with
        {
            Nodes = document.Nodes.Select(n => n.Id == nodeId ? n with
            {
                ChildIds = tabs.Select(t => t.ContentNodeId).ToArray(),
                TabControl = new(tabs, tabs[0].ContentNodeId, TabHeaderPlacement.Top, assignment)
            } : n).Concat(content).ToArray()
        };
    }

    internal static DocumentStructure DefaultHeader(DocumentStructure document, out ControlTemplateAssignment assignment, Guid? excludedDefinition = null, bool sharedTemplatePage = true)
    {
        for (var generation = 0; ; generation++)
        {
            var seed = Derive(document.Id, $"tab-header-{generation}");
            Guid Id(string name) => Derive(seed, name);
            var definitionId = Id("component");
            if (definitionId == excludedDefinition) continue;
            var rootId = Id("root");
            var textId = Id("text");
            var title = Id("title");
            var background = Id("background");
            var foreground = Id("foreground");
            var border = Id("border");
            var borderWidth = Id("border-width");
            var variants = new[]
            {
                (ControlVisualState.Default, "Default", ComponentVariantKind.Default),
                (ControlVisualState.Hover, "Hover", ComponentVariantKind.Hover),
                (ControlVisualState.Pressed, "Pressed", ComponentVariantKind.Custom),
                (ControlVisualState.Focused, "Focused", ComponentVariantKind.Custom),
                (ControlVisualState.Selected, "Selected", ComponentVariantKind.Selected),
                (ControlVisualState.Disabled, "Disabled", ComponentVariantKind.Disabled)
            };
            assignment = new(definitionId, new Dictionary<Guid, string> { [title] = "Title" },
                variants.Select(v => new ControlTemplateVariant(v.Item1, Id(v.Item2))).ToArray());
            if (document.ComponentDefinitions.FirstOrDefault(d => d.Id == definitionId) is { } existing &&
                new[] { title, background, foreground, border, borderWidth }.All(id => existing.Parameters.Any(p => p.Id == id)) &&
                variants.All(v => existing.Variants.Any(item => item.Id == Id(v.Item2))))
                return document;

            // An unused definition may have been deleted, leaving its visual
            // source in the document. Never overwrite user-owned remnants.
            var screenId = Id("screen");
            var pageId = Id("page");
            if (document.ComponentDefinitions.Any(d => d.Id == definitionId) ||
                document.Nodes.Any(n => n.Id == rootId || n.Id == textId) ||
                document.Screens.Any(s => s.Id == screenId) || document.Pages.Any(p => p.Id == pageId) || document.Tokens.Any(t => new[] { "Background", "Text", "Hover", "Pressed", "Selected", "SelectedText", "DisabledText" }.Any(key => t.Id == Id("token-" + key))))
                continue;

            DesignToken Token(string key, ColorValue light, ColorValue dark) =>
                new(Id("token-" + key), $"Tabs/{(generation == 0 ? "" : $"{generation + 1}/")}{key}", TokenType.Color, new Dictionary<TokenTheme, TokenExpression>
                {
                    [TokenTheme.Light] = new LiteralTokenValue(light), [TokenTheme.Dark] = new LiteralTokenValue(dark)
                });
            var tokens = new[]
            {
                Token("Background", new(0, 0, 0, 0), new(0, 0, 0, 0)),
                Token("Text", new(37, 46, 61), new(219, 226, 239)),
                Token("Hover", new(225, 233, 246), new(55, 66, 85)),
                Token("Pressed", new(208, 221, 241), new(70, 83, 106)),
                Token("Selected", new(38, 86, 175), new(94, 148, 243)),
                Token("SelectedText", new(255, 255, 255), new(14, 24, 43)),
                Token("DisabledText", new(139, 148, 163), new(119, 130, 148))
            };
            ComponentToken Color(string key) => new(Id("token-" + key));
            Dictionary<Guid, ComponentValue> Changes(params (Guid Id, ComponentValue Value)[] values) =>
                values.ToDictionary(v => v.Id, v => v.Value);
            var definition = new ComponentDefinition(definitionId, "Tab Header", "Editable standard tab header", rootId,
                [
                    new(title, "Title", ComponentParameterType.Text, new ComponentText("Tab")),
                    new(background, "Background", ComponentParameterType.TokenReference, Color("Background"), TokenType.Color),
                    new(foreground, "Text color", ComponentParameterType.TokenReference, Color("Text"), TokenType.Color),
                    new(border, "Border color", ComponentParameterType.TokenReference, Color("Selected"), TokenType.Color),
                    new(borderWidth, "Border width", ComponentParameterType.Number, new ComponentNumber(0))
                ], [], variants.Select(v => new ComponentVariant(Id(v.Item2), v.Item2, v.Item3, null, v.Item1 switch
                {
                    ControlVisualState.Hover => Changes((background, Color("Hover"))),
                    ControlVisualState.Pressed => Changes((background, Color("Pressed"))),
                    ControlVisualState.Focused => Changes((borderWidth, new ComponentNumber(2))),
                    ControlVisualState.Selected => Changes((background, Color("Selected")), (foreground, Color("SelectedText"))),
                    ControlVisualState.Disabled => Changes((foreground, Color("DisabledText"))),
                    _ => Changes()
                })).ToArray())
            {
                ControlTemplate = new("TabControl", new Dictionary<Guid, string> { [rootId] = "Header" }),
                Bindings = [new(title, textId, "text"), new(background, rootId, "backgroundColor"),
                    new(foreground, textId, "textColor"), new(border, rootId, "borderColor"),
                    new(borderWidth, rootId, "borderWidth")]
            };
            var root = new NodeStructure(rootId, "Frame", [textId])
            {
                Name = "Tab Header",
                Properties = Properties(("layout", new NodeEnumValue("Horizontal")),
                    ("widthMode", new NodeEnumValue("Content")), ("heightMode", new NodeEnumValue("Content")),
                    ("paddingLeft", new NodeNumberValue(12)), ("paddingRight", new NodeNumberValue(12)),
                    ("paddingTop", new NodeNumberValue(8)), ("paddingBottom", new NodeNumberValue(8)),
                    ("cornerRadius", new NodeNumberValue(6)), ("backgroundColor", new NodeTokenValue(Id("token-Background"))))
            };
            var label = new NodeStructure(textId, "Text", [])
            {
                Name = "Title",
                Properties = Properties(("text", new NodeStringValue("Tab")),
                    ("widthMode", new NodeEnumValue("Content")), ("heightMode", new NodeEnumValue("Content")),
                    ("fontSize", new NodeNumberValue(14)), ("textColor", new NodeTokenValue(Id("token-Text"))))
            };
            return document with
            {
                Pages = ControlTemplatePages.AddScreen(document, pageId, screenId, sharedTemplatePage),
                Screens = [.. document.Screens, new ScreenStructure(screenId, [rootId], new(400, 200)) { Name = "Tab Header" }],
                Nodes = [.. document.Nodes, root, label],
                Tokens = [.. document.Tokens, .. tokens],
                ComponentDefinitions = [.. document.ComponentDefinitions, definition]
            };
        }
    }

    public static DocumentStructure SetDefinition(DocumentStructure document, Guid nodeId, TabControlDefinition definition)
    {
        var node = document.Nodes.Single(n => n.Id == nodeId);
        if (node.Kind != "TabControl" || node.TabControl is null)
            throw new InvalidOperationException("Node is not a TabControl.");
        // The collection is the ordinary structural children; reordering
        // does not change identities or move content out of the control.
        if (definition.Tabs is null || definition.Tabs.Any(t => t is null) || !definition.Tabs.Select(t => t.ContentNodeId).ToHashSet().SetEquals(node.ChildIds) ||
            definition.Tabs.Count != node.ChildIds.Count)
            throw new InvalidOperationException("Tab items must match the existing content containers.");
        if (definition.DefaultTabId == node.TabControl.DefaultTabId)
            definition = definition with { DefaultTabId = TabControlSelection.Normalize(definition.Tabs, definition.DefaultTabId) };
        return document with
        {
            Nodes = document.Nodes.Select(n => n.Id == nodeId ? n with
            {
                TabControl = definition,
                ChildIds = definition.Tabs.Select(t => t.ContentNodeId).ToArray()
            } : n).ToArray()
        };
    }

    public static DocumentStructure Reconcile(DocumentStructure document)
    {
        if (!document.Nodes.Any(n => n.TabControl is not null)) return document;
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        return document with
        {
            Nodes = document.Nodes.Select(node =>
            {
                if (node.TabControl is not { } config || config.Tabs.Select(t => t.ContentNodeId).SequenceEqual(node.ChildIds))
                    return node;
                var previous = config.Tabs.ToDictionary(t => t.ContentNodeId);
                var tabs = node.ChildIds.Select(id => previous.GetValueOrDefault(id) ??
                    new TabItem(id, nodes.TryGetValue(id, out var content) && !string.IsNullOrWhiteSpace(content.Name) ? content.Name : "Tab")).ToArray();
                var oldIndex = Array.FindIndex(config.Tabs.ToArray(), t => t.ContentNodeId == config.DefaultTabId);
                return node with { TabControl = config with
                {
                    Tabs = tabs,
                    DefaultTabId = TabControlSelection.Normalize(tabs, config.DefaultTabId, Math.Max(0, oldIndex))
                } };
            }).ToArray()
        };
    }

    public static TabControlDefinition? Remap(TabControlDefinition? definition, Func<Guid, Guid> map) =>
        definition is null ? null : definition with
        {
            Tabs = definition.Tabs.Select(t => t with { ContentNodeId = map(t.ContentNodeId) }).ToArray(),
            DefaultTabId = definition.DefaultTabId is Guid id ? map(id) : null
        };

    public static IReadOnlyList<StructureError> ValidateStructure(DocumentStructure document,
        IReadOnlyDictionary<Guid, NodeStructure> nodes)
    {
        var errors = new List<StructureError>();
        foreach (var node in document.Nodes)
        {
            void Error(string message) => errors.Add(new("INVALID_TAB_CONTROL", node.Id, null, message, "tabControl"));
            if (node.TabControl is not { } config)
            {
                // A component instance anchor uses its definition's metadata.
                if (node.Kind == "TabControl" && document.ComponentInstances?.Any(i => i.NodeId == node.Id) != true)
                    Error("TabControl requires its tab configuration.");
                continue;
            }
            if (node.Kind != "TabControl") { Error("Only TabControl can have tab configuration."); continue; }
            if (config.Tabs is null || config.Tabs.Any(t => t is null) || config.HeaderTemplate is null ||
                !Enum.IsDefined(config.Placement))
            { Error("Tab configuration, placement and header template are required."); continue; }
            if (!config.Tabs.Select(t => t.ContentNodeId).SequenceEqual(node.ChildIds) ||
                config.Tabs.Select(t => t.ContentNodeId).Distinct().Count() != config.Tabs.Count ||
                config.Tabs.Any(t => !nodes.TryGetValue(t.ContentNodeId, out var content) || content.Kind != "Frame"))
                Error("Tabs must correspond to distinct direct Frame children in order.");
            if (config.Tabs.Any(t => string.IsNullOrWhiteSpace(t.Title) || !NodeMetadataValidator.IsValidName(t.Title)))
                Error("Tab titles must be nonblank printable names.");
            if (!TabControlSelection.CanSelect(config.Tabs, config.DefaultTabId))
                Error("Default tab must be enabled, or null if none is enabled.");
        }
        return errors;
    }

    public static IEnumerable<Guid> TemplateDependencies(TabControlDefinition? definition)
    {
        if (definition?.HeaderTemplate is { } header) yield return header.DefinitionId;
        if (definition?.Tabs is { } tabs)
            foreach (var tab in tabs)
                if (tab?.HeaderTemplate is { } custom) yield return custom.DefinitionId;
    }

    internal static IReadOnlyList<ComponentDiagnostic> ValidateTemplates(ComponentModel model, INodeProfile profile,
        ComponentNodeIndex sourceNodes)
    {
        var errors = new List<ComponentDiagnostic>();
        foreach (var node in model.Structure.Nodes.Where(n => n.TabControl is not null))
        {
            var config = node.TabControl!;
            void Validate(ControlTemplateAssignment assignment, TabItem item, int index, IReadOnlyDictionary<Guid, ComponentValue> userValues)
            {
                if (assignment.ContextBindings is null || assignment.StateVariants is null || assignment.StateVariants.Any(v => v is null))
                {
                    errors.Add(new("INVALID_TAB_TEMPLATE", node.Id, assignment.DefinitionId, "Template bindings and variants are required."));
                    return;
                }
                var definition = model.Definitions.FirstOrDefault(d => d.Id == assignment.DefinitionId);
                if (definition is not null)
                {
                    var contractErrors = ControlTemplateContracts.ValidateAssignment(ControlTemplateContracts.TabHeader, definition, assignment);
                    if (contractErrors.Count > 0)
                    {
                        errors.AddRange(contractErrors.Select(e => new ComponentDiagnostic("INVALID_TAB_TEMPLATE", node.Id,
                            assignment.DefinitionId, e.Message, "tabControl")));
                        return;
                    }
                }
                try
                {
                    // Focus, hover and press can occur together.
                    foreach (var state in Enumerable.Range(0, 8).Select(i => (ControlVisualState)i))
                    foreach (var selected in new[] { false, true })
                    foreach (var enabled in new[] { false, true })
                    {
                        var flags = state | (selected ? ControlVisualState.Selected : ControlVisualState.Default) |
                            (enabled ? ControlVisualState.Default : ControlVisualState.Disabled);
                        ControlTemplateResolver.Resolve(model, assignment,
                            TabControlSelection.HeaderContext(item with { Enabled = enabled }, index, selected ? item.ContentNodeId : null),
                            userValues, flags, profile, sourceNodes);
                    }
                }
                catch (InvalidOperationException e)
                {
                    errors.Add(new("INVALID_TAB_TEMPLATE", node.Id, assignment.DefinitionId, e.Message, "tabControl"));
                }
            }
            var emptyValues = new Dictionary<Guid, ComponentValue>();
            Validate(config.HeaderTemplate, config.Tabs.FirstOrDefault() ?? new TabItem(Guid.Empty, "Tab"), 0, emptyValues);
            for (var i = 0; i < config.Tabs.Count; i++)
            {
                var tab = config.Tabs[i];
                Validate(tab.HeaderTemplate ?? config.HeaderTemplate, tab, i, tab.HeaderParameters ?? emptyValues);
            }
        }
        return errors;
    }
}
