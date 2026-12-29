using System.Collections.Immutable;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Infrastructure.Documents;

internal static class ImmutableDocumentStructure
{
    // The domain records are init-only, but their collection interfaces also admit mutable implementations.
    public static DocumentStructure Copy(DocumentStructure document, DocumentStructure? previous = null) => document with
    {
        Pages = Freeze(document.Pages, previous?.Pages, page => page with { ScreenIds = page.ScreenIds.ToImmutableList() }),
        Screens = Freeze(document.Screens, previous?.Screens, screen => screen with
        {
            ChildIds = screen.ChildIds.ToImmutableList(),
            Guides = screen.Guides.ToImmutableList(),
            Variants = screen.Variants.Select(variant => variant with
            {
                Overrides = variant.Overrides.Select(item => item with { Value = CopyProperty(item.Value) }).ToImmutableList()
            }).ToImmutableList()
        }),
        Nodes = FreezeNodes(document.Nodes, previous?.Nodes),
        Assets = document.Assets.ToImmutableList(),
        ResourceFolders = document.ResourceFolders is { } folders ? new(folders.Tokens.ToImmutableList(), folders.Images.ToImmutableList()) : null,
        Fonts = Freeze(document.Fonts, previous?.Fonts, font => font with { Faces = font.Faces.ToImmutableList() }),
        Guides = document.Guides.ToImmutableList(),
        Scenarios = Freeze(document.Scenarios, previous?.Scenarios, scenario => scenario with { Actions = PrototypeBehavior.FreezeActions(scenario.Actions) }),
        PrototypeVariables = document.PrototypeVariables.ToImmutableList(),
        Datasets = document.Datasets.ToImmutableList(),
        Tokens = Freeze(document.Tokens, previous?.Tokens, token => token with { Values = token.Values.ToImmutableSortedDictionary(pair => pair.Key, pair => CopyTokenExpression(pair.Value)) }),
        Styles = Freeze(document.Styles, previous?.Styles, style => style with
        {
            Fields = style.Fields.ToImmutableSortedDictionary(field => field.Key, field => CopyProperty(field.Value), StringComparer.Ordinal)
        }),
        InstalledLibraries = document.InstalledLibraries is { } libraries ? libraries.Select(l => l with { IdentityMap = l.IdentityMap.ToImmutableSortedDictionary() }).ToImmutableList() : null,
        ComponentDefinitions = Freeze(document.ComponentDefinitions, previous?.ComponentDefinitions, CopyDefinition),
        ComponentInstances = Freeze(document.ComponentInstances, previous?.ComponentInstances, instance => instance with
        {
            ParameterOverrides = instance.ParameterOverrides.ToImmutableSortedDictionary(),
            SlotContent = instance.SlotContent.ToImmutableSortedDictionary(slot => slot.Key,
                slot => (IReadOnlyList<Guid>)slot.Value.ToImmutableList())
        })
    };

    // Only references from the previous confirmed immutable revision may be reused.
    private static ImmutableList<T> Freeze<T>(IReadOnlyList<T> items, IReadOnlyList<T>? previous, Func<T, T> copy) where T : class
    {
        if (ReferenceEquals(items, previous) && previous is ImmutableList<T> unchanged) return unchanged;
        if (previous is ImmutableList<T> prior && items.Count == prior.Count)
        {
            var result = prior;
            using var old = ((IEnumerable<T>)prior).GetEnumerator();
            var position = 0;
            foreach (var item in items)
            {
                old.MoveNext();
                if (!ReferenceEquals(item, old.Current)) result = result.SetItem(position, copy(item));
                position++;
            }
            return result;
        }
        var frozen = previous is null ? null : new HashSet<T>(previous, ReferenceEqualityComparer.Instance);
        return items.Select(item => frozen?.Contains(item) == true ? item : copy(item)).ToImmutableList();
    }

    private static ImmutableList<NodeStructure> FreezeNodes(IReadOnlyList<NodeStructure> items, IReadOnlyList<NodeStructure>? previous)
    {
        if (ReferenceEquals(items, previous) && previous is ImmutableList<NodeStructure> unchanged) return unchanged;
        if (previous is ImmutableList<NodeStructure> prior && items.Count == prior.Count)
        {
            var result = prior;
            using var old = ((IEnumerable<NodeStructure>)prior).GetEnumerator();
            var position = 0;
            foreach (var item in items)
            {
                old.MoveNext();
                if (!ReferenceEquals(item, old.Current))
                    result = DocumentStructureEditor.ReplaceNodeAt(result, position, CopyNode(item));
                position++;
            }
            return result;
        }
        return Freeze(items, previous, CopyNode);
    }

    private static NodeStructure CopyNode(NodeStructure node) => node with
    {
        ChildIds = node.ChildIds.ToImmutableList(),
        PrototypeBindings = node.PrototypeBindings.SetItems(node.PrototypeBindings.Select(binding =>
            new KeyValuePair<string, BehaviorExpression>(binding.Key, PrototypeBehavior.FreezeExpression(binding.Value)))),
        Properties = node.Properties.SetItems(node.Properties
            .Where(item => item.Value is NodeLinearGradientValue or NodePathValue or NodeFillsValue or NodeEffectsValue or NodeRichTextValue)
            .Select(item => new KeyValuePair<string, NodePropertyValue>(item.Key, CopyProperty(item.Value)))),
        DataBindings = node.DataBindings.SetItems(node.DataBindings.Select(item =>
            new KeyValuePair<string, NodeDataBinding>(item.Key, item.Value with { Binding = CopyBinding(item.Value.Binding) }))),
        Repeater = node.Repeater is { } repeater ? repeater with
        {
            Items = CopyBinding(repeater.Items),
            View = repeater.View is { } view ? view with
            {
                Filter = view.Filter is null ? null : FigVam.Domain.Preview.PrototypeBehavior.FreezeExpression(view.Filter),
                SearchFields = view.SearchFields.Select(CopyBinding).ToImmutableList(),
                Sort = view.Sort.Select(sort => sort with { Binding = CopyBinding(sort.Binding) }).ToImmutableList(),
                GroupBy = view.GroupBy is null ? null : CopyBinding(view.GroupBy)
            } : null,
            Bindings = repeater.Bindings.Select(item => item with { Binding = CopyBinding(item.Binding) }).ToImmutableList()
        } : null,
        TabControl = node.TabControl is { } tabs ? tabs with
        {
            HeaderTemplate = CopyAssignment(tabs.HeaderTemplate),
            Tabs = tabs.Tabs.Select(tab => tab with
            {
                HeaderParameters = tab.HeaderParameters?.ToImmutableSortedDictionary(),
                HeaderTemplate = tab.HeaderTemplate is { } header ? CopyAssignment(header) : null
            }).ToImmutableList()
        } : null,
        ControlTemplate = node.ControlTemplate is { } template ? template with
        {
            Full = CopyTemplateUse(template.Full),
            PartTemplates = template.PartTemplates.ToImmutableSortedDictionary(part => part.Key,
                part => CopyTemplateUse(part.Value), StringComparer.Ordinal)
        } : null
    };

    private static NodePropertyValue CopyProperty(NodePropertyValue property) =>
        property switch
        {
            NodeLinearGradientValue gradient => gradient with { Stops = gradient.Stops.ToImmutableList() },
            NodeFillsValue fills => fills with { Layers = fills.Layers.Select(layer => layer with
                { Paint = CopyPaint(layer.Paint) }).ToImmutableList() },
            NodeRichTextValue rich => rich with { Runs = rich.Runs.ToImmutableList() },
            NodeEffectsValue effects => effects with { Layers = effects.Layers.ToImmutableList() },
            NodePathValue path => path with { Points = path.Points.ToImmutableList() },
            _ => property
        };

    private static FillPaint? CopyPaint(FillPaint? paint) => paint switch
    {
        LinearPaint linear => linear with { Stops = linear.Stops.ToImmutableList() },
        RadialPaint radial => radial with { Stops = radial.Stops.ToImmutableList() },
        _ => paint
    };

    private static TokenExpression CopyTokenExpression(TokenExpression expression) =>
        expression is LiteralTokenValue { Value: FillValue fill }
            ? new LiteralTokenValue(fill with { Paint = CopyPaint(fill.Paint)! }) : expression;

    private static DataBinding CopyBinding(DataBinding binding) => binding with { Path = binding.Path.ToImmutableList() };

    private static ControlTemplateUse CopyTemplateUse(ControlTemplateUse use) => use with
    {
        Assignment = CopyAssignment(use.Assignment),
        ParameterOverrides = use.ParameterOverrides.ToImmutableSortedDictionary()
    };

    private static ControlTemplateAssignment CopyAssignment(ControlTemplateAssignment assignment) => assignment with
    {
        ContextBindings = assignment.ContextBindings.ToImmutableSortedDictionary(),
        StateVariants = assignment.StateVariants.ToImmutableList()
    };

    private static ComponentDefinition CopyDefinition(ComponentDefinition definition) => definition with
    {
        Parameters = definition.Parameters.Select(parameter => parameter with
        {
            EnumValues = parameter.EnumValues?.ToImmutableList()
        }).ToImmutableList(),
        Slots = definition.Slots.ToImmutableList(),
        InteractionPoints = definition.InteractionPoints?.ToImmutableList(),
        Bindings = definition.Bindings.ToImmutableList(),
        Variants = definition.Variants.Select(variant => variant with
        {
            ParameterChanges = variant.ParameterChanges.ToImmutableSortedDictionary()
        }).ToImmutableList(),
        ControlTemplate = definition.ControlTemplate is { } metadata
            ? metadata with { Roles = metadata.Roles.ToImmutableSortedDictionary(), GeometryBindings = metadata.GeometryBindings.ToImmutableList(), TextBindings = metadata.TextBindings.ToImmutableList() }
            : null
    };
}
