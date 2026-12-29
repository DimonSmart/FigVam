using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

public sealed record ComponentPackageConflict(string Category, Guid SourceId, string SourceName, string TargetName);
public sealed record ComponentPackageImportPlan(DocumentStructure? Document, IReadOnlyDictionary<Guid, Guid> IdentityMap,
    IReadOnlyList<DocumentReadDiagnostic> Diagnostics, IReadOnlyList<ComponentPackageConflict> Conflicts)
{
    public IReadOnlyList<DocumentAssetContent> NewAssets { get; init; } = [];
}

// Every persisted reference is remapped by its owning typed contract, never by
// rewriting UUID text throughout serialized documents.
public static class ComponentPackageImportPlanner
{
    public static ComponentPackageImportPlan Plan(DocumentStructure target, DocumentReadResult read,
        IReadOnlyList<Guid> selectedRoots, IReadOnlyDictionary<Guid, Guid> reuseAssets, INodeProfile profile)
    {
        var ids = new Dictionary<Guid, Guid>();
        var diagnostics = new List<DocumentReadDiagnostic>();
        var conflicts = new List<ComponentPackageConflict>();
        ComponentPackageImportPlan Failure() => new(null, ids, diagnostics, conflicts);
        void Error(string code, Guid? id, string message) => diagnostics.Add(new(code, "/document", message, id));
        if (read.Document is not { } package || read.Package is not { } metadata || read.Diagnostics.Count != 0)
        {
            diagnostics.AddRange(read.Diagnostics);
            Error("INVALID_PACKAGE", null, "A validated component package is required.");
            return Failure();
        }
        if (selectedRoots.Count == 0 || selectedRoots.Any(id => !metadata.RootComponentIds.Contains(id)))
        {
            Error("INVALID_PACKAGE_SELECTION", null, "Only explicitly exported root components may be selected.");
            return Failure();
        }
        if (target.Profile != package.Document.Profile)
        {
            Error("PACKAGE_PROFILE_MISMATCH", null, "Source and target profiles must match.");
            return Failure();
        }
        var projection = ComponentPackageDependencies.Project(package.Document, selectedRoots, profile);
        if (projection.Document is not { } source)
        {
            diagnostics.AddRange(projection.Diagnostics);
            return Failure();
        }

        // All incoming entities receive fresh identity except explicitly reused assets.
        var reserved = ObjectIds(target).Concat(ObjectIds(source)).ToHashSet();
        Guid Allocate()
        {
            Guid id;
            do id = Guid.NewGuid(); while (!reserved.Add(id));
            return id;
        }
        foreach (var id in ObjectIds(source).Where(id => id != source.Id).Distinct()) ids[id] = Allocate();
        foreach (var (from, to) in reuseAssets)
        {
            var a = source.Assets.FirstOrDefault(x => x.Id == from);
            var b = target.Assets.FirstOrDefault(x => x.Id == to);
            if (a is null || b is null || !DocumentAssetContentFormat.SameContent(a, b) || DocumentFontValidator.IsFontContentType(a.ContentType))
                Error("PACKAGE_INCOMPATIBLE_REUSE", from, "Only identical verified non-font assets can be reused.");
            else ids[from] = to;
        }
        var sourceAssetContents = read.Assets.ToDictionary(a => a.Asset.Id);
        foreach (var asset in source.Assets)
            if (!sourceAssetContents.TryGetValue(asset.Id, out var item) || item.Asset != asset ||
                !DocumentAssetContentFormat.Matches(asset, item.Content))
                Error("PACKAGE_MISSING_ASSET", asset.Id, "Verified asset bytes are required.");
        // Font family names participate in actual renderer semantics. Do not silently
        // change them or bind to different font content on a name collision.
        foreach (var font in source.Fonts)
            if (target.Fonts.Any(f => string.Equals(f.Name, font.Name, StringComparison.OrdinalIgnoreCase)))
                Error("PACKAGE_FONT_CONFLICT", font.Id, "A font family with this name already exists; resolve it before importing.");
        if (diagnostics.Count != 0) return Failure();

        Guid Map(Guid id) => ids[id];
        Guid? Optional(Guid? id) => id is Guid value ? Map(value) : null;
        Guid[] MapList(IEnumerable<Guid> list) => list.Select(Map).ToArray();
        Dictionary<Guid, T> MapKeys<T>(IReadOnlyDictionary<Guid, T> values, Func<T, T> transform)
            => values.ToDictionary(p => Map(p.Key), p => transform(p.Value));
        string Name(string category, Guid id, string original, HashSet<string> occupied, int maxLength = 256)
        {
            if (occupied.Add(original)) return original;
            for (var index = 1; ; index++)
            {
                var suffix = index == 1 ? " (Imported)" : $" (Imported {index})";
                var candidate = original[..Math.Min(original.Length, maxLength - suffix.Length)] + suffix;
                if (!occupied.Add(candidate)) continue;
                conflicts.Add(new(category, id, original, candidate));
                return candidate;
            }
        }
        HashSet<string> Names(IEnumerable<string> names) => new(names, StringComparer.OrdinalIgnoreCase);
        var componentNames = Names(target.ComponentDefinitions.Select(d => d.Name));
        var tokenNames = Names(target.Tokens.Select(t => t.Name));
        var styleNames = Names(target.Styles.Select(s => s.Name));
        var datasetNames = Names(target.Datasets.Select(d => d.Name));
        var variableNames = Names(target.PrototypeVariables.Select(v => v.Name));
        var pageNames = Names(target.Pages.Select(p => p.Name));

        TokenExpression Expr(TokenExpression expression) => expression switch
        {
            TokenAlias alias => alias with { TokenId = Map(alias.TokenId) },
            LiteralTokenValue literal => literal with { Value = Token(literal.Value) },
            _ => throw new InvalidDataException("Unknown token expression.")
        };
        FillPaint Paint(FillPaint paint) => paint switch
        {
            SolidPaint solid => solid with { ColorTokenId = Optional(solid.ColorTokenId) },
            LinearPaint linear => linear with { Stops = linear.Stops.Select(stop => stop with { TokenId = Optional(stop.TokenId) }).ToArray() },
            RadialPaint radial => radial with { Stops = radial.Stops.Select(stop => stop with { TokenId = Optional(stop.TokenId) }).ToArray() },
            ImagePaint image => image with { AssetId = Map(image.AssetId) },
            _ => throw new InvalidDataException("Unknown fill paint.")
        };
        AppearanceEffect Effect(AppearanceEffect effect) => effect switch
        {
            ShadowEffect shadow => shadow with { TokenId = Optional(shadow.TokenId) },
            BlurEffect blur => blur with { TokenId = Optional(blur.TokenId) },
            _ => throw new InvalidDataException("Unknown effect.")
        };
        TokenValue Token(TokenValue value) => value switch
        {
            ShadowFieldsValue shadow => shadow with { Color = Expr(shadow.Color) },
            FillValue fill => fill with { Paint = Paint(fill.Paint) },
            TypographyFieldsValue typography => typography with
            {
                FontFamily = Expr(typography.FontFamily), FontSize = Expr(typography.FontSize),
                FontWeight = Expr(typography.FontWeight), LineHeight = Expr(typography.LineHeight),
                LetterSpacing = typography.LetterSpacing is { } spacing ? Expr(spacing) : null
            },
            _ => value
        };
        NodePropertyValue Property(NodePropertyValue value) => value switch
        {
            NodeAssetValue asset => asset with { AssetId = Map(asset.AssetId) },
            NodeTokenValue token => token with { TokenId = Map(token.TokenId) },
            NodeStyleValue style => style with { StyleId = Map(style.StyleId) },
            NodeTypographyValue typography => typography with { Value = Token(typography.Value) },
            NodeFillsValue fills => fills with { Layers = fills.Layers.Select(layer => layer with
                { TokenId = Optional(layer.TokenId), Paint = layer.Paint is { } paint ? Paint(paint) : null }).ToArray() },
            NodeEffectsValue effects => effects with { Layers = effects.Layers.Select(layer => layer with
                { Effect = Effect(layer.Effect) }).ToArray() },
            NodeLinearGradientValue gradient => gradient with
            { Stops = gradient.Stops.Select(stop => stop with { TokenId = Optional(stop.TokenId) }).ToArray() },
            _ => value
        };
        BindingMatch? Match(BindingMatch? match) => match is null ? null : match with
        {
            Cases = match.Cases.Select(c => c with { Value = c.Value is null ? null : Property(c.Value) }).ToImmutableArray(),
            Otherwise = match.Otherwise is null ? null : Property(match.Otherwise)
        };
        ComponentValue Value(ComponentValue value) => value switch
        {
            ComponentAsset asset => asset with { AssetId = Map(asset.AssetId) },
            ComponentToken token => token with { TokenId = Map(token.TokenId) },
            ComponentStyle style => style with { StyleId = Map(style.StyleId) },
            _ => value
        };
        BehaviorExpression Expression(BehaviorExpression expression) => expression switch
        {
            BehaviorVariableReference v => v with { VariableId = Map(v.VariableId) },
            BehaviorControlReference c => c with { NodeId = Map(c.NodeId) },
            BehaviorDatasetReference d => d with { DatasetId = Map(d.DatasetId) },
            BehaviorCollectionReference c => c with { RepeaterId = Map(c.RepeaterId) },
            BehaviorUnary u => u with { Operand = Expression(u.Operand) },
            BehaviorBinary b => b with { Left = Expression(b.Left), Right = Expression(b.Right) },
            BehaviorIf i => i with { Condition = Expression(i.Condition), Then = Expression(i.Then), Else = Expression(i.Else) },
            _ => expression
        };
        BehaviorExpression? MaybeExpression(BehaviorExpression? value) => value is null ? null : Expression(value);
        CollectionView? View(CollectionView? view) => view is null ? null : view with { Filter = MaybeExpression(view.Filter) };
        var sourceNodes = source.Nodes.ToDictionary(n => n.Id);
        PreviewAction Action(PreviewAction action) => action switch
        {
            ResetControlValue reset => reset with { NodeId = Map(reset.NodeId) },
            SetDemoValue set => set with { NodeId = Map(set.NodeId),
                Value = TabControlSelection.RemapDemoValue(sourceNodes[set.NodeId].TabControl, set.Value, Map),
                Expression = set.Expression is BehaviorLiteral { Value.String: string literal } value &&
                    sourceNodes[set.NodeId].TabControl is { } tabControl
                    ? value with { Value = value.Value with { String = TabControlSelection.RemapDemoValue(tabControl,literal,Map) } }
                    : MaybeExpression(set.Expression) },
            SelectDataset select => select with { DatasetId = Optional(select.DatasetId) },
            SetVariable set => set with { VariableId = Map(set.VariableId), Expression = Expression(set.Expression) },
            ResetVariable reset => reset with { VariableId = Map(reset.VariableId) },
            ConditionalAction conditional => conditional with { Condition = Expression(conditional.Condition),
                ThenActions = conditional.ThenActions.Select(Action).ToArray(), ElseActions = conditional.ElseActions.Select(Action).ToArray() },
            CollectionAction collection => collection with { RepeaterId = Map(collection.RepeaterId),
                DestinationRepeaterId = Optional(collection.DestinationRepeaterId), Expression = MaybeExpression(collection.Expression),
                View = View(collection.View), DestinationParentKey = MaybeExpression(collection.DestinationParentKey),
                BeforeKey = MaybeExpression(collection.BeforeKey),
                Changes = collection.Changes?.Select(c => c with { Expression = Expression(c.Expression) }).ToArray() },
            _ => throw new InvalidDataException("Unsupported package action.")
        };
        ControlTemplateAssignment Assignment(ControlTemplateAssignment assignment) => assignment with
        {
            DefinitionId = Map(assignment.DefinitionId),
            ContextBindings = MapKeys(assignment.ContextBindings, x => x),
            StateVariants = assignment.StateVariants.Select(v => v with { VariantId = Map(v.VariantId) }).ToArray()
        };
        ControlTemplateUse Use(ControlTemplateUse use) => use with
        { Assignment = Assignment(use.Assignment), ParameterOverrides = MapKeys(use.ParameterOverrides, Value) };
        ControlTemplateConfiguration? Template(ControlTemplateConfiguration? template) => template is null ? null : template with
        { Full = Use(template.Full), PartTemplates = template.PartTemplates.ToDictionary(p => p.Key, p => Use(p.Value), StringComparer.Ordinal) };
        TabControlDefinition? Tabs(TabControlDefinition? tabs) => tabs is null ? null : tabs with
        {
            DefaultTabId = Optional(tabs.DefaultTabId), HeaderTemplate = Assignment(tabs.HeaderTemplate),
            Tabs = tabs.Tabs.Select(t => t with { ContentNodeId = Map(t.ContentNodeId),
                HeaderParameters = t.HeaderParameters is null ? null : MapKeys(t.HeaderParameters, Value),
                HeaderTemplate = t.HeaderTemplate is null ? null : Assignment(t.HeaderTemplate) }).ToArray()
        };
        ControlTemplateMetadata? Metadata(ControlTemplateMetadata? template) => template is null ? null : template with
        {
            Roles = MapKeys(template.Roles, x => x),
            GeometryBindings = template.GeometryBindings.Select(b => b with { TargetNodeId = Map(b.TargetNodeId), ReferenceNodeId = Map(b.ReferenceNodeId) }).ToArray(),
            TextBindings = template.TextBindings.Select(b => b with { TargetNodeId = Map(b.TargetNodeId) }).ToArray()
        };
        NodeRepeater? Repeater(NodeRepeater? repeater) => repeater is null ? null : repeater with
        {
            DatasetId = Map(repeater.DatasetId), TemplateNodeId = Map(repeater.TemplateNodeId), EmptyViewNodeId = Map(repeater.EmptyViewNodeId),
            GroupHeaderTemplateNodeId = Optional(repeater.GroupHeaderTemplateNodeId), View = View(repeater.View),
            Bindings = repeater.Bindings.Select(b => b with { NodeId = Map(b.NodeId), Match = Match(b.Match) }).ToArray()
        };
        var fixtureScan = ComponentPackageFixtureReferences.Scan(source, source.Nodes.Select(n => n.Id).ToHashSet(),
            source.Datasets.Select(d => d.Id).ToHashSet(), profile);
        foreach (var error in fixtureScan.Diagnostics)
            diagnostics.Add(new(error.Code, "/document/datasets", error.Message, error.OwnerId, error.DatasetId));
        if (diagnostics.Count != 0) return Failure();
        var fixtureReferences = fixtureScan.References.ToLookup(r => r.DatasetId);
        string Fixture(DocumentDataset dataset)
        {
            var references = fixtureReferences[dataset.Id].Where(r => r.Value is NodeAssetValue or NodeTokenValue or NodeStyleValue).ToArray();
            if (references.Length == 0) return dataset.FixtureJson;
            var root = JsonNode.Parse(dataset.FixtureJson);
            foreach (var reference in references)
            {
                var oldId = reference.Value switch
                {
                    NodeAssetValue a => a.AssetId,
                    NodeTokenValue t => t.TokenId,
                    NodeStyleValue s => s.StyleId,
                    _ => throw new InvalidDataException("Unexpected fixture resource.")
                };
                var node = root;
                foreach (var segment in reference.Path.Take(reference.Path.Count - 1))
                    node = segment switch
                    {
                        DataProperty p => node![p.Name],
                        DataIndex i => node![i.Index],
                        _ => throw new InvalidDataException("Unexpected fixture path.")
                    };
                var field = (DataProperty)reference.Path[^1];
                node![field.Name] = Map(oldId).ToString("D");
            }
            return root!.ToJsonString(new JsonSerializerOptions
            { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }

        try
        {
            var imageNames = target.Assets.Where(a => DocumentAssetValidator.IsImageContentType(a.ContentType))
                .Select(ImageAssetNames.EffectiveName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newAssets = source.Assets.Where(a => !reuseAssets.ContainsKey(a.Id)).Select(a =>
            {
                var mapped = a with { Id = Map(a.Id) };
                if (DocumentAssetValidator.IsImageContentType(a.ContentType))
                {
                    var name = ImageAssetNames.Allocate(a.Name, mapped.Id, imageNames);
                    mapped = mapped with { Name = name };
                    imageNames.Add(name);
                }
                return new DocumentAssetContent(mapped, sourceAssetContents[a.Id].Content);
            }).ToArray();
            var next = target with
            {
                Pages = [.. target.Pages, .. source.Pages.Select(p => p with { Id = Map(p.Id), Name = Name("page", p.Id, p.Name, pageNames), ScreenIds = MapList(p.ScreenIds) })],
                Screens = [.. target.Screens, .. source.Screens.Select(s => s with { Id = Map(s.Id), ChildIds = MapList(s.ChildIds) })],
                Nodes = [.. target.Nodes, .. source.Nodes.Select(n => n with
                {
                    Id = Map(n.Id), ChildIds = MapList(n.ChildIds), Repeater = Repeater(n.Repeater), TabControl = Tabs(n.TabControl),
                    ControlTemplate = Template(n.ControlTemplate),
                    Properties = n.Properties.ToImmutableSortedDictionary(p => p.Key, p => Property(p.Value), StringComparer.Ordinal),
                    DataBindings = n.DataBindings.ToImmutableSortedDictionary(p => p.Key, p => p.Value with { DatasetId = Map(p.Value.DatasetId), Match = Match(p.Value.Match) }, StringComparer.Ordinal),
                    PrototypeBindings = n.PrototypeBindings.ToImmutableSortedDictionary(
                        p => FigVam.Domain.Components.ComponentParameterDataBindings.TryParse(p.Key, out var parameterId)
                            ? FigVam.Domain.Components.ComponentParameterDataBindings.Key(Map(parameterId)) : p.Key,
                        p => Expression(p.Value), StringComparer.Ordinal)
                })],
                ComponentDefinitions = [.. target.ComponentDefinitions, .. source.ComponentDefinitions.Select(d => d with
                {
                    Id = Map(d.Id), Name = Name("component", d.Id, d.Name, componentNames), RootNodeId = Map(d.RootNodeId),
                    Parameters = d.Parameters.Select(p => p with { Id = Map(p.Id), DefaultValue = Value(p.DefaultValue) }).ToArray(),
                    Slots = d.Slots.Select(s => s with { Id = Map(s.Id), ContainerNodeId = Map(s.ContainerNodeId) }).ToArray(),
                    Variants = d.Variants.Select(v => v with { Id = Map(v.Id), BaseVariantId = Optional(v.BaseVariantId), ParameterChanges = MapKeys(v.ParameterChanges, Value) }).ToArray(),
                    Bindings = d.Bindings.Select(b => b with { ParameterId = Map(b.ParameterId), NodeId = Map(b.NodeId), Match = Match(b.Match) }).ToArray(),
                    InteractionPoints = d.InteractionPoints?.Select(p => p with { Id = Map(p.Id), NodeId = Map(p.NodeId) }).ToArray(),
                    ControlTemplate = Metadata(d.ControlTemplate)
                })],
                ComponentInstances = [.. target.ComponentInstances, .. source.ComponentInstances.Select(i => i with
                {
                    NodeId = Map(i.NodeId), DefinitionId = Map(i.DefinitionId), VariantId = Optional(i.VariantId),
                    ParameterOverrides = MapKeys(i.ParameterOverrides, Value),
                    SlotContent = MapKeys(i.SlotContent, x => (IReadOnlyList<Guid>)MapList(x))
                })],
                Tokens = [.. target.Tokens, .. source.Tokens.Select(t => t with { Id = Map(t.Id), Name = Name("token", t.Id, t.Name, tokenNames),
                    Values = t.Values.ToDictionary(p => p.Key, p => Expr(p.Value)) })],
                Styles = [.. target.Styles, .. source.Styles.Select(s => s with { Id = Map(s.Id), Name = Name("style", s.Id, s.Name, styleNames),
                    BasedOnStyleId = Optional(s.BasedOnStyleId), Fields = s.Fields.ToDictionary(p => p.Key, p => Property(p.Value), StringComparer.Ordinal) })],
                Assets = [.. target.Assets, .. newAssets.Select(a => a.Asset)],
                Fonts = [.. target.Fonts, .. source.Fonts.Select(f => f with { Id = Map(f.Id), Faces = f.Faces.Select(face => face with { Id = Map(face.Id), AssetId = face.AssetId is Guid assetId ? Map(assetId) : null }).ToArray() })],
                Datasets = [.. target.Datasets, .. source.Datasets.Select(d => d with { Id = Map(d.Id), Name = Name("dataset", d.Id, d.Name, datasetNames), FixtureJson = Fixture(d) })],
                PrototypeVariables = [.. target.PrototypeVariables, .. source.PrototypeVariables.Select(v => v with { Id = Map(v.Id), Name = Name("variable", v.Id, v.Name, variableNames, 128) })],
                Scenarios = [.. target.Scenarios, .. source.Scenarios.Select(s => s with { Id = Map(s.Id), ScreenId = Map(s.ScreenId), NodeId = Map(s.NodeId), InteractionPointId = Optional(s.InteractionPointId), Actions = s.Actions.Select(Action).ToArray() })]
            };
            if (ResourceFolders.IntroducesConflicts(target, next, ResourceFolders.Tokens) ||
                ResourceFolders.IntroducesConflicts(target, next, ResourceFolders.Images))
                diagnostics.Add(new("RESOURCE_FOLDER_CONFLICT", "$", "Imported resource names conflict with existing folders or resources."));
            foreach (var error in DocumentStructureValidator.Validate(next, profile))
                diagnostics.Add(new(error.Code, "/document", error.Message, error.ObjectId, error.ReferenceId, error.Property));
            return diagnostics.Count == 0 ? new(next, ids, diagnostics, conflicts) { NewAssets = newAssets } : Failure();
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidDataException or JsonException or ArgumentException)
        {
            Error("PACKAGE_INVALID_REFERENCE", null, "Package references could not be mapped safely.");
            return Failure();
        }
    }

    private static IEnumerable<Guid> ObjectIds(DocumentStructure d) =>
        new[] { d.Id }.Concat(d.Pages.Select(p => p.Id)).Concat(d.Screens.Select(s => s.Id))
        .Concat(d.Screens.SelectMany(s => s.Variants.Select(v => v.Id)))
        .Concat(d.Nodes.Select(n => n.Id)).Concat(d.Assets.Select(a => a.Id))
        .Concat(d.Fonts.Select(f => f.Id)).Concat(d.Fonts.SelectMany(f => f.Faces.Select(face => face.Id)))
        .Concat(d.Tokens.Select(t => t.Id)).Concat(d.Styles.Select(s => s.Id))
        .Concat(d.Datasets.Select(x => x.Id)).Concat(d.PrototypeVariables.Select(v => v.Id)).Concat(d.Scenarios.Select(s => s.Id))
        .Concat(d.ComponentDefinitions.SelectMany(c => new[] { c.Id }.Concat(c.Parameters.Select(p => p.Id))
            .Concat(c.Slots.Select(s => s.Id)).Concat(c.Variants.Select(v => v.Id)).Concat((c.InteractionPoints ?? []).Select(p => p.Id))));
}
