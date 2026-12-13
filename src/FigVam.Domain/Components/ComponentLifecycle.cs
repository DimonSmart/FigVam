using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

internal static class ComponentLifecycle
{
    internal static (DocumentStructure? Document, StructureError? Error) Apply(DocumentStructure document,
        INodeProfile profile, ComponentDefinition source, ComponentContractEdit edit)
    {
        (DocumentStructure?, StructureError?) Reject(string message, string code = "INVALID_COMPONENT")
            => (null, new(code, source.Id, edit.Replacement?.DefinitionId, message, null));
        var direct = ComponentUsageIndex.For(document).Direct(source.Id);
        var keys = edit.UsageKeys?.ToHashSet(StringComparer.Ordinal);
        if (keys is not null && (keys.Count == 0 || keys.Count != edit.UsageKeys!.Length ||
            !keys.IsSubsetOf(direct.Select(u => u.UsageKey))))
            return Reject("Selected usages no longer exist or are duplicated.");
        var selected = direct.Where(u => keys is null || keys.Contains(u.UsageKey)).ToArray();
        var delete = edit.Action != "replace-usages";
        if (delete && selected.Length != direct.Count) return Reject("Deletion requires all direct usages.");
        try
        {
            if (edit.Action is "replace-usages" or "replace-and-delete")
            {
                if (edit.Replacement is not { } replacement || replacement.DefinitionId == source.Id ||
                    document.ComponentDefinitions.FirstOrDefault(d => d.Id == replacement.DefinitionId) is not { } target)
                    return Reject("Choose another existing component.");
                var mapping = new ComponentReplacementMapping(source, target, replacement);
                var instanceIds = selected.Where(u => u.UsageKey.StartsWith("instance:", StringComparison.Ordinal)).Select(u => u.NodeId).ToHashSet();
                if (instanceIds.Count != 0 && document.Nodes.Single(n => n.Id == source.RootNodeId).Kind != document.Nodes.Single(n => n.Id == target.RootNodeId).Kind)
                    return Reject("Instance replacement requires compatible root node kinds.");
                var byNode = selected.Where(u => !instanceIds.Contains(u.NodeId) || !u.UsageKey.StartsWith("instance:", StringComparison.Ordinal)).ToLookup(u => u.NodeId);
                NodeStructure ReplaceNode(NodeStructure node)
                {
                    var usages = byNode[node.Id].ToArray();
                    if (usages.Length == 0) return node;
                    if (node.TabControl is { } tabs)
                    {
                        bool common = usages.Any(u => u.Kind == "TabHeaderTemplate");
                        node = node with { TabControl = tabs with
                        {
                            HeaderTemplate = common ? mapping.Assignment(tabs.HeaderTemplate) : tabs.HeaderTemplate,
                            Tabs = tabs.Tabs.Select(t =>
                            {
                                bool own = usages.Any(u => u.Kind == "TabItemTemplate" && u.TargetKey == t.ContentNodeId.ToString("D"));
                                return own || (common && t.HeaderTemplate is null) ? t with
                                {
                                    HeaderTemplate = own ? mapping.Assignment(t.HeaderTemplate!) : t.HeaderTemplate,
                                    HeaderParameters = t.HeaderParameters is null ? null : mapping.Parameters(t.HeaderParameters)
                                } : t;
                            }).ToArray()
                        }};
                    }
                    if (node.ControlTemplate is { } configuration)
                        node = node with { ControlTemplate = configuration with
                        {
                            Full = usages.Any(u => u.Kind == "ControlFullTemplate") ? mapping.Use(configuration.Full) : configuration.Full,
                            PartTemplates = configuration.PartTemplates.ToDictionary(p => p.Key,
                                p => usages.Any(u => u.Kind == "ControlPartTemplate" && u.TargetKey == p.Key) ? mapping.Use(p.Value) : p.Value, StringComparer.Ordinal)
                        }};
                    return node;
                }
                document = document with
                {
                    ComponentInstances = document.ComponentInstances.Select(i => instanceIds.Contains(i.NodeId) ? mapping.Instance(i) : i).ToArray(),
                    Nodes = document.Nodes.Select(ReplaceNode).ToArray()
                };
            }
            else if (edit.Action == "detach-and-delete")
            {
                if (direct.Any(u => !u.UsageKey.StartsWith("instance:", StringComparison.Ordinal)))
                    return Reject("Reassign control templates before detaching and deleting.", "COMPONENT_IN_USE");
                foreach (var usage in selected)
                {
                    if (!document.ComponentInstances.Any(i => i.NodeId == usage.NodeId && i.DefinitionId == source.Id)) continue;
                    var model = new ComponentModel(document, document.ComponentDefinitions, document.ComponentInstances,
                        document.Tokens, document.Assets.Select(a => a.Id).ToArray());
                    var detached = ComponentOperations.Detach(model, usage.NodeId, profile);
                    document = detached.Structure with { ComponentInstances = detached.Instances };
                }
            }
            if (delete)
            {
                if (ComponentUsageIndex.For(document).Direct(source.Id).Count != 0)
                    return Reject("Component still has authored references.", "COMPONENT_IN_USE");
                document = document with { ComponentDefinitions = document.ComponentDefinitions.Where(d => d.Id != source.Id).ToArray() };
            }
            if (DocumentStructureValidator.Validate(document, profile).FirstOrDefault() is { } failure)
                return (null, failure with { Code = "INVALID_COMPONENT" });
            return (document, null);
        }
        catch (InvalidOperationException ex) { return Reject(ex.Message); }
    }
}
