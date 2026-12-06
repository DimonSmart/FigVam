using System.Text.Json.Serialization;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Tokens;

internal sealed record ScreenEntry(Guid PageId, Guid ScreenId, string Name, string Type, Guid ProbeNodeId,
    Guid NumericInputId, Guid TabControlId, Guid DatasetId, Guid VariantId, int SourceNodes, int TreeDepth, int Images);

internal sealed record SynchronizationTargets(Guid ComponentDefinitionId, Guid NestedDefinitionId, Guid ComponentTextNodeId,
    Guid ColorTokenId, Guid AliasTokenId, IReadOnlyList<Guid> DependentScreens, IReadOnlyList<Guid> IndependentScreens);

internal sealed record FixtureStructure(int SourceNodes, int DefinitionNodes, int Assets, long AssetBytes, int SharedImages,
    int ScreenSpecificImages, int ComponentDefinitions, int ComponentInstances, int SharedComponents,
    int ScreenSpecificComponents, int NumericTemplates, int TabHeaderTemplates, int Datasets, int Scenarios, int Styles,
    int Tokens, IReadOnlyDictionary<string, int> NodeKinds, IReadOnlyDictionary<string, int> FrameLayouts,
    IReadOnlyList<Guid> LayoutVerifiedScreens, IReadOnlyList<ScreenEntry> Screens)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SynchronizationTargets? Synchronization { get; init; }
}

internal static class FixtureVerification
{
    public static FixtureStructure Check(FixtureShape shape, DocumentStructure document, INodeProfile profile, FixtureBuilder fixture)
    {
        Require(document.Pages.Count == shape.Pages && document.Pages.All(page => page.ScreenIds.Count == shape.ScreensPerPage),
            "Page and screen counts differ from the selected shape.");
        var targets = fixture.ScreenTargets.ToDictionary(item => item.Id);
        var nodes = document.Nodes.ToDictionary(node => node.Id);
        var instances = document.ComponentInstances.ToDictionary(instance => instance.NodeId);
        var screens = document.Screens.ToDictionary(screen => screen.Id);
        var scenarios = document.Scenarios.ToLookup(scenario => scenario.ScreenId);
        var definitions = document.ComponentDefinitions.ToDictionary(definition => definition.Id);
        var entries = new List<ScreenEntry>();
        var sourceNodes = new List<NodeStructure>();
        var imageScreens = new Dictionary<Guid, int>();
        var componentScreens = new Dictionary<Guid, int>();
        var layouts = new List<Guid>();
        var layoutTypes = new HashSet<string>();
        var numericTemplates = new HashSet<Guid>();
        var tabTemplates = new HashSet<Guid>();
        foreach (var page in document.Pages)
        {
            foreach (var screenId in page.ScreenIds)
            {
                var screen = screens[screenId];
                var target = targets[screenId];
                var subtree = screen.ChildIds.SelectMany(root => Subtree(root, 1)).ToArray();
                var tree = subtree.Select(item => item.Node).ToArray();
                var depth = subtree.Max(item => item.Depth);
                Require(tree.Length == shape.NodesPerScreen && depth == shape.Depth,
                    $"{screen.Name} has {tree.Length} nodes and depth {depth}, expected {shape.NodesPerScreen} nodes and depth {shape.Depth}.");
                var kinds = tree.Select(node => node.Kind).ToHashSet(StringComparer.Ordinal);
                Require(new[] { "Frame", "Group", "Text", "Button", "TextInput", "Image", "Icon", "NumericInput", "TabControl" }.All(kinds.Contains),
                    $"{screen.Name} lacks a required kind.");
                Require(tree.Any(node => node.Properties.GetValueOrDefault("layout") is NodeEnumValue { Value: "Split" }) &&
                    tree.Any(node => node.Properties.GetValueOrDefault("overflow") is NodeEnumValue { Value: "ScrollVertical" }),
                    $"{screen.Name} lacks a scroll container or split view.");
                var numeric = tree.Single(node => node.Kind == "NumericInput");
                var tab = tree.Single(node => node.Kind == "TabControl");
                var numericDefinition = numeric.ControlTemplate?.Full.Assignment.DefinitionId ?? Guid.Empty;
                var tabDefinition = tab.TabControl?.HeaderTemplate.DefinitionId ?? Guid.Empty;
                Require(definitions.GetValueOrDefault(numericDefinition)?.ControlTemplate?.ControlKind == "NumericInput" &&
                    definitions.GetValueOrDefault(tabDefinition)?.ControlTemplate?.ControlKind == "TabControl",
                    $"{screen.Name} lacks the custom numeric or tab template.");
                numericTemplates.Add(numericDefinition);
                tabTemplates.Add(tabDefinition);
                var dataset = tree.SelectMany(node => node.DataBindings.Values).Select(binding => binding.DatasetId).Distinct().Single();
                Require(document.Datasets.Any(item => item.Id == dataset) && scenarios[screenId].Any() &&
                    tree.Any(node => node.Properties.GetValueOrDefault("textStyle") is NodeStyleValue),
                    $"{screen.Name} lacks data, a prototype scenario or a style.");
                var images = tree.Where(node => node.Kind == "Image").ToArray();
                CountScreens(imageScreens, images.Select(node => ((NodeAssetValue)node.Properties["asset"]).AssetId));
                CountScreens(componentScreens, tree.Where(node => instances.ContainsKey(node.Id)).Select(node => instances[node.Id].DefinitionId));
                if (layoutTypes.Add(target.Type))
                {
                    var layout = DocumentScreenLayout.Calculate(document, screenId, profile);
                    Require(layout.Diagnostics.Count == 0 && layout.Boxes.Any(box => box.ObjectId == target.TitleId),
                        $"Layout failed for {screen.Name}: {string.Join(", ", layout.Diagnostics)}");
                    layouts.Add(screenId);
                }
                sourceNodes.AddRange(tree);
                entries.Add(new(page.Id, screenId, screen.Name!, target.Type, target.TitleId, numeric.Id, tab.Id, dataset,
                    screen.Variants.Single().Id, tree.Length, depth, images.Length));
            }
        }

        var frameLayouts = Counts(sourceNodes.Where(node => node.Kind == "Frame")
            .Select(node => (node.Properties.GetValueOrDefault("layout") as NodeEnumValue)?.Value ?? "Free"));
        if (entries.Count >= 3)
            Require(new[] { "Horizontal", "Vertical", "Grid", "Split" }.All(frameLayouts.ContainsKey), "Required frame layouts are missing.");
        if (entries.Count > 1)
            Require(imageScreens.Values.Any(count => count > 1) && componentScreens.Values.Any(count => count > 1),
                "Images and components must be shared between screens.");
        Require(imageScreens.Count(resource => resource.Value == 1) >= entries.Count &&
            componentScreens.Count(resource => resource.Value == 1) >= entries.Count,
            "Each screen needs dedicated artwork and a dedicated component.");
        Require(document.Styles.Any(style => style.Fields.Values.Any(value => value is NodeTokenValue)) &&
            document.Assets.Select(asset => asset.Sha256).Distinct().Count() == document.Assets.Count,
            "A tokenized style and distinct binary assets are required.");

        var definitionNodes = definitions.Values.SelectMany(definition => Subtree(definition.RootNodeId, 1))
            .Select(item => item.Node.Id).Distinct().Count();
        return new(sourceNodes.Count, definitionNodes, document.Assets.Count,
            document.Assets.Sum(asset => (long)asset.ByteLength), imageScreens.Values.Count(count => count > 1),
            imageScreens.Values.Count(count => count == 1), definitions.Count, instances.Count,
            componentScreens.Values.Count(count => count > 1), componentScreens.Values.Count(count => count == 1),
            numericTemplates.Count, tabTemplates.Count, document.Datasets.Count, document.Scenarios.Count, document.Styles.Count,
            document.Tokens.Count, Counts(sourceNodes.Select(node => node.Kind)), frameLayouts, layouts, entries)
        {
            Synchronization = shape.Synchronization ? CheckSynchronization() : null
        };

        SynchronizationTargets CheckSynchronization()
        {
            var container = definitions[fixture.Id("shared/badge-container/definition")];
            var nested = definitions[fixture.Id("shared/badge/definition")];
            var text = fixture.Id("shared/badge/text");
            var color = fixture.Id("token/badge-color");
            var alias = fixture.Id("token/badge-alias");
            var anchor = nodes[container.RootNodeId].ChildIds.Single();
            Require(instances[anchor].DefinitionId == nested.Id &&
                nodes[nested.RootNodeId].ChildIds.Contains(text) &&
                nodes[nested.RootNodeId].Properties["backgroundColor"] is NodeTokenValue { TokenId: var reference } && reference == alias &&
                document.Tokens.Single(token => token.Id == alias).Values.Values.All(value => value is TokenAlias target && target.TokenId == color),
                "The shared badge must resolve through a nested instance and a color alias.");

            var dependent = new List<Guid>();
            var independent = new List<Guid>();
            foreach (var page in document.Pages)
            {
                foreach (var screenId in page.ScreenIds)
                {
                    var screenInstances = screens[screenId].ChildIds.SelectMany(root => Subtree(root, 1))
                        .Select(item => instances.GetValueOrDefault(item.Node.Id))
                        .Where(instance => instance is not null).ToArray();
                    var consumer = screenId == page.ScreenIds[0];
                    Require(screenInstances.Count(instance => instance!.DefinitionId == container.Id) == (consumer ? 1 : 0) &&
                        screenInstances.Count(instance => instance!.DefinitionId == nested.Id) == (screenId == entries[0].ScreenId ? 1 : 0),
                        $"Unexpected nested badge dependency in {screens[screenId].Name}.");
                    (consumer ? dependent : independent).Add(screenId);
                }
            }
            return new(container.Id, nested.Id, text, color, alias, dependent, independent);
        }

        IEnumerable<(NodeStructure Node, int Depth)> Subtree(Guid id, int depth)
        {
            var node = nodes[id];
            yield return (node, depth);
            foreach (var child in node.ChildIds)
                foreach (var descendant in Subtree(child, depth + 1))
                    yield return descendant;
        }
    }

    private static void CountScreens(Dictionary<Guid, int> counts, IEnumerable<Guid> resourceIds)
    {
        foreach (var resourceId in resourceIds.Distinct())
            counts[resourceId] = counts.GetValueOrDefault(resourceId) + 1;
    }

    private static SortedDictionary<string, int> Counts(IEnumerable<string> values) =>
        new(values.GroupBy(value => value).ToDictionary(group => group.Key, group => group.Count()), StringComparer.Ordinal);

    private static void Require(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }
}
