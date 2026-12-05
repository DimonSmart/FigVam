using System.Collections.Immutable;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Infrastructure.Documents;

internal static class ImmutableDocumentStructure
{
    // The domain records are init-only, but their collection interfaces also admit mutable implementations.
    public static DocumentStructure Copy(DocumentStructure document) => document with
    {
        Pages = document.Pages.Select(page => page with { ScreenIds = page.ScreenIds.ToImmutableList() }).ToImmutableList(),
        Screens = document.Screens.Select(screen => screen with
        {
            ChildIds = screen.ChildIds.ToImmutableList(),
            Guides = screen.Guides.ToImmutableList(),
            Variants = screen.Variants.Select(variant => variant with
            {
                Overrides = variant.Overrides.Select(item => item with { Value = CopyProperty(item.Value) }).ToImmutableList()
            }).ToImmutableList()
        }).ToImmutableList(),
        Nodes = document.Nodes.Select(CopyNode).ToImmutableList(),
        Assets = document.Assets.ToImmutableList(),
        Fonts = document.Fonts.Select(font => font with { Faces = font.Faces.ToImmutableList() }).ToImmutableList(),
        Scenarios = document.Scenarios.Select(scenario => scenario with { Actions = scenario.Actions.ToImmutableList() }).ToImmutableList(),
        Datasets = document.Datasets.ToImmutableList(),
        Tokens = document.Tokens.Select(token => token with { Values = token.Values.ToImmutableSortedDictionary() }).ToImmutableList(),
        Styles = document.Styles.Select(style => style with
        {
            Fields = style.Fields.ToImmutableSortedDictionary(field => field.Key, field => CopyProperty(field.Value), StringComparer.Ordinal)
        }).ToImmutableList(),
        ComponentDefinitions = document.ComponentDefinitions.Select(CopyDefinition).ToImmutableList(),
        ComponentInstances = document.ComponentInstances.Select(instance => instance with
        {
            ParameterOverrides = instance.ParameterOverrides.ToImmutableSortedDictionary(),
            SlotContent = instance.SlotContent.ToImmutableSortedDictionary(slot => slot.Key,
                slot => (IReadOnlyList<Guid>)slot.Value.ToImmutableList())
        }).ToImmutableList()
    };

    private static NodeStructure CopyNode(NodeStructure node) => node with
    {
        ChildIds = node.ChildIds.ToImmutableList(),
        Properties = node.Properties.SetItems(node.Properties
            .Where(item => item.Value is NodeLinearGradientValue)
            .Select(item => new KeyValuePair<string, NodePropertyValue>(item.Key, CopyProperty(item.Value)))),
        DataBindings = node.DataBindings.SetItems(node.DataBindings.Select(item =>
            new KeyValuePair<string, NodeDataBinding>(item.Key, item.Value with { Binding = CopyBinding(item.Value.Binding) }))),
        Repeater = node.Repeater is { } repeater ? repeater with
        {
            Items = CopyBinding(repeater.Items),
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
        property is NodeLinearGradientValue gradient ? gradient with { Stops = gradient.Stops.ToImmutableList() } : property;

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
        Bindings = definition.Bindings.ToImmutableList(),
        Variants = definition.Variants.Select(variant => variant with
        {
            ParameterChanges = variant.ParameterChanges.ToImmutableSortedDictionary()
        }).ToImmutableList(),
        ControlTemplate = definition.ControlTemplate is { } metadata
            ? metadata with { Roles = metadata.Roles.ToImmutableSortedDictionary() }
            : null
    };
}
