using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

internal static class ComponentPlaygroundExistingControl
{
    internal static ControlTemplateAssignment? Assignment(NodeStructure owner, ComponentPlaygroundStart configuration)
    {
        if (owner.TabControl is { } tabs)
            return configuration.TemplateRole switch
            {
                "Header" when configuration.SourceTabId is null => tabs.HeaderTemplate,
                "IndividualHeader" when configuration.SourceTabId is Guid tabId =>
                    tabs.Tabs.FirstOrDefault(t => t.ContentNodeId == tabId)?.HeaderTemplate,
                _ => null
            };
        if (owner.ControlTemplate is not { } template || configuration.SourceTabId is not null) return null;
        return configuration.TemplateRole switch
        {
            "Full" => template.Full.Assignment,
            string role => template.PartTemplates.GetValueOrDefault(role)?.Assignment,
            _ => null
        };
    }

    internal static ComponentPlaygroundInstance.Result Create(DocumentStructure source, ComponentDefinition definition, NodeStructure original,
        Guid anchorId, PageStructure page, ScreenStructure screen, ComponentPlaygroundStart configuration,
        IReadOnlyDictionary<Guid, ComponentValue> overrides, INodeProfile profile)
    {
        var assignment = Assignment(original, configuration);
        if (assignment is null || assignment.DefinitionId != definition.Id)
            return new("INVALID_PLAYGROUND_SOURCE");
        if (overrides.Keys.Any(assignment.ContextBindings.ContainsKey)) return new("PLAYGROUND_CONTEXT_PARAMETER_READ_ONLY");
        var copy = ComponentPlaygroundInstance.CopyTree(source, original.Id, anchorId);
        if (copy.Tree is not { } tree) return new(copy.Code);
        var owner = ComponentVisualProjection.CreateAnchor(definition, original, profile, anchorId,
            tree.Nodes.Single(n => n.Id == anchorId));

        ControlTemplateAssignment ChangeAssignment(ControlTemplateAssignment old) => old with
        {
            StateVariants = [.. old.StateVariants.Where(v => v.State != ControlVisualState.Default),
                .. (configuration.VariantId is Guid variant ? new[] { new ControlTemplateVariant(ControlVisualState.Default, variant) } : [])]
        };
        IReadOnlyDictionary<Guid, ComponentValue> Merge(IReadOnlyDictionary<Guid, ComponentValue>? saved)
        {
            var merged = configuration.IgnoreSourceOverrides || saved is null
                ? new Dictionary<Guid, ComponentValue>() : saved.ToDictionary(p => p.Key, p => p.Value);
            foreach (var pair in overrides) merged[pair.Key] = pair.Value;
            return merged;
        }
        ControlTemplateUse Update(ControlTemplateUse use) => use with
        { Assignment = ChangeAssignment(use.Assignment), ParameterOverrides = Merge(use.ParameterOverrides) };
        if (owner.TabControl is { } tabs)
        {
            var individual = configuration.SourceTabId is Guid sourceTab ? tree.Ids[sourceTab] : (Guid?)null;
            owner = owner with
            {
                TabControl = tabs with
                {
                    HeaderTemplate = individual is null ? ChangeAssignment(tabs.HeaderTemplate) : tabs.HeaderTemplate,
                    Tabs = tabs.Tabs.Select(t => individual is Guid tab
                        ? t.ContentNodeId == tab ? t with { HeaderTemplate = ChangeAssignment(t.HeaderTemplate!), HeaderParameters = Merge(t.HeaderParameters) } : t
                        : t.HeaderTemplate is null ? t with { HeaderParameters = Merge(t.HeaderParameters) } : t).ToArray()
                }
            };
        }
        else if (owner.ControlTemplate is { } template)
        {
            owner = owner with
            {
                ControlTemplate = configuration.TemplateRole == "Full" ? template with { Full = Update(template.Full) }
                    : template with { PartTemplates = template.PartTemplates.ToDictionary(p => p.Key,
                        p => p.Key == configuration.TemplateRole ? Update(p.Value) : p.Value, StringComparer.Ordinal) }
            };
        }
        else return new("INVALID_PLAYGROUND_SOURCE");

        // Password demonstrations start blank, rather than copying the saved
        // value/bindings from the actual control into a new experiment.
        NodeStructure Protect(NodeStructure node) => node.Kind == "TextInput" &&
            node.Properties.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" }
            ? node with { Properties = node.Properties.SetItem("value", new NodeStringValue("")),
                DataBindings = node.DataBindings.Remove("value"), PrototypeBindings = node.PrototypeBindings.Remove("value") }
            : node;
        return new("OK", source with
        {
            Pages = [.. source.Pages, page], Screens = [.. source.Screens, screen],
            Nodes = [.. source.Nodes, .. tree.Nodes.Select(n => Protect(n.Id == anchorId ? owner : n))],
            ComponentInstances = [.. source.ComponentInstances, .. tree.Instances]
        });
    }
}
