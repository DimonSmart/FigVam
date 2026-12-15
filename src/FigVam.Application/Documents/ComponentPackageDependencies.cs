using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

public sealed record ComponentPackageProjection(DocumentStructure? Document, IReadOnlyList<Guid> Roots,
    IReadOnlyList<DocumentReadDiagnostic> Diagnostics);

// Projects a revision-local dependency closure onto the existing portable document model.
// A package never contains neighboring screen content merely because it owns a definition.
public static class ComponentPackageDependencies
{
    public static ComponentPackageProjection Project(DocumentStructure source, IReadOnlyList<Guid> rootIds, INodeProfile profile)
    {
        var roots = rootIds.Distinct().Order().ToArray();
        var diagnostics = new List<DocumentReadDiagnostic>();
        void Error(string code, Guid owner, Guid? reference, string message) =>
            diagnostics.Add(new(code, "/document", message, owner, reference));
        if (roots.Length == 0)
            Error("PACKAGE_EMPTY_SELECTION", source.Id, null, "Select at least one component.");
        foreach (var e in DocumentStructureValidator.Validate(source, profile))
            Error(e.Code, e.ObjectId, e.ReferenceId, e.Message);
        if (diagnostics.Count != 0) return new(null, roots, diagnostics);

        var nodes = source.Nodes.ToDictionary(n => n.Id);
        var definitions = source.ComponentDefinitions.ToDictionary(d => d.Id);
        var definitionsByRoot = source.ComponentDefinitions.ToLookup(d => d.RootNodeId);
        var instances = source.ComponentInstances.ToDictionary(i => i.NodeId);
        var tokens = source.Tokens.ToDictionary(t => t.Id);
        var styles = source.Styles.ToDictionary(s => s.Id);
        var datasets = source.Datasets.ToDictionary(d => d.Id);
        var assetIds = source.Assets.Select(a => a.Id).ToHashSet();
        var scenarios = source.Scenarios.ToLookup(s => s.NodeId);
        var selectedNodes = new HashSet<Guid>();
        var selectedDefinitions = new HashSet<Guid>();
        var selectedTokens = new HashSet<Guid>();
        var selectedStyles = new HashSet<Guid>();
        var selectedAssets = new HashSet<Guid>();
        var selectedFonts = new HashSet<Guid>();
        var selectedDatasets = new HashSet<Guid>();
        var selectedVariables = new HashSet<Guid>();
        var selectedScenarios = new HashSet<Guid>();
        var nodeReferences = new HashSet<(Guid Owner, Guid Target)>();
        var pendingDefinitions = new Queue<Guid>(roots);
        var pendingNodes = new Queue<Guid>();
        var pendingTokens = new Queue<Guid>();
        var pendingStyles = new Queue<Guid>();

        void Asset(Guid id) => selectedAssets.Add(id);
        void Font(string name)
        {
            foreach (var family in source.Fonts.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
                if (selectedFonts.Add(family.Id))
                    foreach (var face in family.Faces) Asset(face.AssetId);
        }
        void Token(Guid id) => pendingTokens.Enqueue(id);
        void Style(Guid id) => pendingStyles.Enqueue(id);
        void Variable(Guid id) => selectedVariables.Add(id);
        void NodeReference(Guid owner, Guid id) => nodeReferences.Add((owner, id));

        void Dataset(Guid id)
        {
            if (!selectedDatasets.Add(id)) return;
            if (!datasets.TryGetValue(id, out var dataset))
            {
                Error("PACKAGE_MISSING_DEPENDENCY", source.Id, id, "Dataset does not exist.");
                return;
            }
            if (dataset.ConnectorId is not null)
                Error("PACKAGE_EXTERNAL_CONNECTOR", id, null, "Remote dataset connectors cannot be packaged.");
            // Object-valued fixture properties can represent portable resource references.
            // Inspect the typed resource-object convention, not UUIDs embedded in arbitrary text.
            using var json = System.Text.Json.JsonDocument.Parse(dataset.FixtureJson);
            void Inspect(System.Text.Json.JsonElement element)
            {
                if (element.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.Value.ValueKind == System.Text.Json.JsonValueKind.String &&
                            property.Value.TryGetGuid(out var reference))
                        {
                            // A business record may also contain fields called assetId,
                            // tokenId or styleId. Only IDs in the matching resource
                            // collection have resource semantics. Unknown record IDs
                            // remain fixture data (as do invalid binding values).
                            if (property.Name == "assetId" && assetIds.Contains(reference)) Asset(reference);
                            if (property.Name == "tokenId" && tokens.ContainsKey(reference)) Token(reference);
                            if (property.Name == "styleId" && styles.ContainsKey(reference)) Style(reference);
                        }
                        Inspect(property.Value);
                    }
                }
                else if (element.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var item in element.EnumerateArray()) Inspect(item);
                else if (element.ValueKind == System.Text.Json.JsonValueKind.String)
                    Font(element.GetString()!);
            }
            Inspect(json.RootElement);
        }

        void TokenValueDependencies(TokenValue value)
        {
            switch (value)
            {
                case FontFamilyValue family: Font(family.Value); break;
                case TypographyValue typography: Font(typography.FontFamily); break;
                case TypographyFieldsValue fields:
                    Expression(fields.FontFamily); Expression(fields.FontSize); Expression(fields.FontWeight);
                    Expression(fields.LineHeight); Expression(fields.LetterSpacing); break;
                case ShadowFieldsValue shadow: Expression(shadow.Color); break;
            }
        }
        void Expression(TokenExpression? expression)
        {
            if (expression is TokenAlias alias) Token(alias.TokenId);
            else if (expression is LiteralTokenValue literal) TokenValueDependencies(literal.Value);
        }
        void Property(string name, NodePropertyValue value)
        {
            switch (value)
            {
                case NodeTokenValue token: Token(token.TokenId); break;
                case NodeStyleValue style: Style(style.StyleId); break;
                case NodeAssetValue asset: Asset(asset.AssetId); break;
                case NodeTypographyValue typography: TokenValueDependencies(typography.Value); break;
                case NodeLinearGradientValue gradient:
                    foreach (var stop in gradient.Stops)
                        if (stop.TokenId is Guid id) Token(id);
                    break;
                case NodeStringValue text when name == "fontFamily": Font(text.Value); break;
            }
        }
        void Value(ComponentValue value)
        {
            switch (value)
            {
                case ComponentAsset asset: Asset(asset.AssetId); break;
                case ComponentToken token: Token(token.TokenId); break;
                case ComponentStyle style: Style(style.StyleId); break;
                case ComponentText text: Font(text.Value); break;
            }
        }
        void Behavior(Guid owner, BehaviorExpression? expression)
        {
            if (expression is null) return;
            foreach (var part in BehaviorExpressions.Descendants(expression))
                switch (part)
                {
                    case BehaviorVariableReference variable: Variable(variable.VariableId); break;
                    case BehaviorDatasetReference dataset: Dataset(dataset.DatasetId); break;
                    case BehaviorControlReference control: NodeReference(owner, control.NodeId); break;
                    case BehaviorCollectionReference collection: NodeReference(owner, collection.RepeaterId); break;
                }
        }
        void Scenario(PreviewScenario scenario)
        {
            selectedScenarios.Add(scenario.Id);
            foreach (var action in PrototypeBehavior.AllActions(scenario.Actions))
            {
                switch (action)
                {
                    case Navigate or OpenOverlay or CloseOverlay or ShowVariant or ResetPreview:
                        Error("PACKAGE_EXTERNAL_BEHAVIOR", scenario.Id, null, "Screen navigation, overlays, screen variants and preview reset are document-owned.");
                        break;
                    case SetDemoValue set:
                        NodeReference(scenario.Id, set.NodeId);
                        if (nodes.TryGetValue(set.NodeId, out var control) && control.TabControl is not null &&
                            set.Expression is not null and not BehaviorLiteral)
                            Error("PACKAGE_DYNAMIC_TAB_SELECTION", scenario.Id, set.NodeId, "A computed tab identity cannot be safely transferred.");
                        Behavior(scenario.Id, set.Expression); break;
                    case SelectDataset { DatasetId: Guid id }: Dataset(id); break;
                    case SelectDataset: break;
                    case SetVariable set:
                        Variable(set.VariableId); Behavior(scenario.Id, set.Expression); break;
                    case ResetVariable reset: Variable(reset.VariableId); break;
                    case ConditionalAction conditional: Behavior(scenario.Id, conditional.Condition); break;
                    case CollectionAction collection:
                        NodeReference(scenario.Id, collection.RepeaterId);
                        if (collection.DestinationRepeaterId is Guid destination) NodeReference(scenario.Id, destination);
                        Behavior(scenario.Id, collection.Expression);
                        Behavior(scenario.Id, collection.View?.Filter);
                        foreach (var expression in collection.MutationExpressions()) Behavior(scenario.Id, expression);
                        break;
                    default:
                        Error("PACKAGE_UNSUPPORTED_ACTION", scenario.Id, null, "Action cannot be transferred safely."); break;
                }
            }
        }

        while (pendingDefinitions.Count > 0 || pendingNodes.Count > 0)
        {
            while (pendingDefinitions.TryDequeue(out var id))
            {
                if (!selectedDefinitions.Add(id)) continue;
                if (!definitions.TryGetValue(id, out var definition))
                {
                    Error("PACKAGE_MISSING_COMPONENT", source.Id, id, "Component does not exist.");
                    continue;
                }
                pendingNodes.Enqueue(definition.RootNodeId);
                foreach (var parameter in definition.Parameters) Value(parameter.DefaultValue);
                foreach (var variant in definition.Variants)
                    foreach (var value in variant.ParameterChanges.Values) Value(value);
            }
            while (pendingNodes.TryDequeue(out var id))
            {
                if (!selectedNodes.Add(id)) continue;
                if (!nodes.TryGetValue(id, out var node))
                {
                    Error("PACKAGE_MISSING_NODE", source.Id, id, "Node does not exist.");
                    continue;
                }
                foreach (var definition in definitionsByRoot[id]) pendingDefinitions.Enqueue(definition.Id);
                foreach (var child in node.ChildIds) pendingNodes.Enqueue(child);
                foreach (var (name, value) in node.Properties) Property(name, value);
                foreach (var binding in node.DataBindings.Values) Dataset(binding.DatasetId);
                foreach (var binding in node.PrototypeBindings.Values) Behavior(id, binding);
                if (node.Repeater is { } repeater)
                {
                    Dataset(repeater.DatasetId);
                    Behavior(id, repeater.View?.Filter);
                }
                if (instances.TryGetValue(id, out var instance))
                {
                    pendingDefinitions.Enqueue(instance.DefinitionId);
                    foreach (var value in instance.ParameterOverrides.Values) Value(value);
                    foreach (var content in instance.SlotContent.Values)
                        foreach (var child in content) NodeReference(id, child);
                }
                foreach (var dependency in TabControlDocument.TemplateDependencies(node.TabControl)
                    .Concat(ControlTemplateDocument.Dependencies(node.ControlTemplate)))
                    pendingDefinitions.Enqueue(dependency);
                foreach (var tab in node.TabControl?.Tabs ?? [])
                    foreach (var value in tab.HeaderParameters?.Values ?? Enumerable.Empty<ComponentValue>()) Value(value);
                if (node.ControlTemplate is { } template)
                    foreach (var use in template.PartTemplates.Values.Prepend(template.Full))
                        foreach (var value in use.ParameterOverrides.Values) Value(value);
                foreach (var scenario in scenarios[id]) Scenario(scenario);
            }
        }

        while (pendingStyles.TryDequeue(out var styleId))
        {
            if (!selectedStyles.Add(styleId)) continue;
            if (!styles.TryGetValue(styleId, out var style))
            {
                Error("PACKAGE_MISSING_STYLE", source.Id, styleId, "Style does not exist.");
                continue;
            }
            if (style.BasedOnStyleId is Guid parent) Style(parent);
            foreach (var (name, value) in style.Fields) Property(name, value);
        }
        while (pendingTokens.TryDequeue(out var tokenId))
        {
            if (!selectedTokens.Add(tokenId)) continue;
            if (!tokens.TryGetValue(tokenId, out var token))
            {
                Error("PACKAGE_MISSING_TOKEN", source.Id, tokenId, "Token does not exist.");
                continue;
            }
            foreach (var expression in token.Values.Values) Expression(expression);
        }
        foreach (var (owner, target) in nodeReferences.OrderBy(p => p.Owner).ThenBy(p => p.Target))
            if (!selectedNodes.Contains(target))
                Error("PACKAGE_EXTERNAL_NODE", owner, target, "Reference points outside the selected component closure.");
        foreach (var id in selectedAssets.Except(source.Assets.Select(a => a.Id)))
            Error("PACKAGE_MISSING_ASSET", source.Id, id, "Asset does not exist.");
        foreach (var id in selectedVariables.Except(source.PrototypeVariables.Select(v => v.Id)))
            Error("PACKAGE_MISSING_VARIABLE", source.Id, id, "Variable does not exist.");
        if (diagnostics.Count != 0) return new(null, roots, diagnostics);

        var includedNodes = source.Nodes.Where(n => selectedNodes.Contains(n.Id)).ToArray();
        var childIds = includedNodes.SelectMany(n => n.ChildIds).ToHashSet();
        var owners = DocumentBehaviorValidator.OwningScreens(source);
        var structuralRoots = includedNodes.Where(n => !childIds.Contains(n.Id)).ToLookup(n => owners[n.Id], n => n.Id);
        var screens = source.Screens.Where(s => structuralRoots.Contains(s.Id))
            .Select(s => new ScreenStructure(s.Id, structuralRoots[s.Id].ToArray(), s.Dimensions) { Name = "Component definitions" }).ToArray();
        var screenIds = screens.Select(s => s.Id).ToHashSet();
        var pages = source.Pages.Where(p => p.ScreenIds.Any(screenIds.Contains))
            .Select(p => new PageStructure(p.Id, p.ScreenIds.Where(screenIds.Contains).ToArray()) { Name = "Component package" }).ToArray();
        var document = new DocumentStructure(source.Id, pages, screens, includedNodes)
        {
            Name = "Component package",
            Profile = source.Profile,
            ComponentDefinitions = source.ComponentDefinitions.Where(d => selectedDefinitions.Contains(d.Id)).ToArray(),
            ComponentInstances = source.ComponentInstances.Where(i => selectedNodes.Contains(i.NodeId)).ToArray(),
            Tokens = source.Tokens.Where(t => selectedTokens.Contains(t.Id)).ToArray(),
            Styles = source.Styles.Where(s => selectedStyles.Contains(s.Id)).ToArray(),
            Assets = source.Assets.Where(a => selectedAssets.Contains(a.Id)).ToArray(),
            Fonts = source.Fonts.Where(f => selectedFonts.Contains(f.Id)).ToArray(),
            Datasets = source.Datasets.Where(d => selectedDatasets.Contains(d.Id)).ToArray(),
            PrototypeVariables = source.PrototypeVariables.Where(v => selectedVariables.Contains(v.Id)).ToArray(),
            Scenarios = source.Scenarios.Where(s => selectedScenarios.Contains(s.Id)).ToArray()
        };
        foreach (var e in DocumentStructureValidator.Validate(document, profile))
            Error(e.Code, e.ObjectId, e.ReferenceId, e.Message);
        return new(diagnostics.Count == 0 ? document : null, roots, diagnostics);
    }
}
