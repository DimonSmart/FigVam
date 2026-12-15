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
        if (selected.Length == 0 && edit.Action is "replace-usages" or "detach-usages")
            return Reject("No references selected.");
        var delete = edit.Action is "replace-and-delete" or "detach-and-delete" or "delete-definition";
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
                if (selected.Any(u => u.Kind.EndsWith("Template", StringComparison.Ordinal)) &&
                    source.ControlTemplate is { } sourceTemplate && target.ControlTemplate is { } targetTemplate)
                {
                    if (sourceTemplate.ControlKind != targetTemplate.ControlKind)
                        return Reject("The replacement declares a different control type.");
                    var contract = ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == sourceTemplate.ControlKind);
                    if (contract is not null && selected.Any(u => u.Kind == "ControlFullTemplate"))
                    {
                        foreach (var role in contract.Parts.Where(p => p.IsFunctional))
                            if (sourceTemplate.Roles.Values.Count(r => r == role.Name) >
                                targetTemplate.Roles.Values.Count(r => r == role.Name))
                                return Reject($"Replacement would remove functional role '{role.Name}'.");
                        var owners = selected.Where(u => u.Kind == "ControlFullTemplate").Select(u => u.NodeId).ToHashSet();
                        var suppliedSlots = document.Nodes.Where(n => owners.Contains(n.Id)).SelectMany(n => n.ChildIds).ToHashSet();
                        foreach (var child in document.Nodes.Where(n => suppliedSlots.Contains(n.Id)))
                        {
                            var slotName = (child.Properties.GetValueOrDefault("controlSlot") as NodeStringValue)?.Value ?? "Content";
                            if (source.Slots.Any(s => s.Name == slotName) && !target.Slots.Any(s => s.Name == slotName))
                                return Reject($"Replacement would hide supplied content in semantic slot '{slotName}'.");
                        }
                    }
                }
                var byNode = selected.Where(u => !instanceIds.Contains(u.NodeId) || !u.UsageKey.StartsWith("instance:", StringComparison.Ordinal)).ToLookup(u => u.NodeId);
                NodeStructure ReplaceNode(NodeStructure node)
                {
                    if (instanceIds.Contains(node.Id))
                    {
                        var bindings = node.PrototypeBindings;
                        foreach (var (key, expression) in node.PrototypeBindings)
                            if (ComponentParameterDataBindings.TryParse(key, out var parameterId))
                            {
                                if (!replacement.ParameterIds.TryGetValue(parameterId, out var targetId))
                                    throw new InvalidOperationException("Replacement requires an explicit mapping for every bound parameter.");
                                bindings = bindings.Remove(key).SetItem(ComponentParameterDataBindings.Key(targetId), expression);
                            }
                        node = node with { PrototypeBindings = bindings };
                    }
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
            else if (edit.Action == "reset-template-usages")
            {
                if (selected.Length == 0 || selected.Any(u => u.UsageKey.StartsWith("instance:", StringComparison.Ordinal)))
                    return Reject("Select only specialized template references to reset.");
                foreach (var group in selected.GroupBy(u => u.NodeId))
                {
                    var node = document.Nodes.Single(n => n.Id == group.Key);
                    if (node.TabControl is { } tabs)
                    {
                        if (group.Any(u => u.Kind == "TabHeaderTemplate"))
                        {
                            document = TabControlDocument.DefaultHeader(document, out var standard, source.Id);
                            tabs = tabs with { HeaderTemplate = standard,
                                Tabs = tabs.Tabs.Select(t => t.HeaderTemplate is null ? t with { HeaderParameters = null } : t).ToArray() };
                        }
                        if (group.Any(u => u.Kind == "TabItemTemplate") && tabs.HeaderTemplate.DefinitionId == source.Id)
                            return Reject("Reset the common header too, or assign a different common header first.");
                        tabs = tabs with { Tabs = tabs.Tabs.Select(t => group.Any(u => u.Kind == "TabItemTemplate" && u.TargetKey == t.ContentNodeId.ToString("D"))
                            ? t with { HeaderTemplate = null, HeaderParameters = null } : t).ToArray() };
                        node = node with { TabControl = tabs };
                    }
                    if (node.ControlTemplate is { } config)
                    {
                        if (group.Any(u => u.Kind == "ControlFullTemplate"))
                        {
                            if (config.PartTemplates.Keys.Any(role => !group.Any(u => u.Kind == "ControlPartTemplate" && u.TargetKey == role)))
                                return Reject("Reset the other custom parts first; resetting a full template must not silently discard them.");
                            node = node with { ControlTemplate = null };
                        }
                        else node = node with { ControlTemplate = config with { PartTemplates = config.PartTemplates
                            .Where(p => !group.Any(u => u.Kind == "ControlPartTemplate" && u.TargetKey == p.Key))
                            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) } };
                    }
                    document = document with { Nodes = document.Nodes.Select(n => n.Id == node.Id ? node : n).ToArray() };
                }
            }
            else if (edit.Action is "detach-and-delete" or "detach-usages")
            {
                if (selected.Any(u => !u.UsageKey.StartsWith("instance:", StringComparison.Ordinal)))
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
