using System.Collections.Immutable;
using System.Security.Cryptography;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Domain.Layout;

// A transient, screen-local tree. Occurrences have deterministic IDs so
// paginated layout, headless capture and live Preview see the same tree.
public static class PreviewTreeProjection
{
    public static DocumentStructure Expand(DocumentStructure document, Guid screenId, INodeProfile profile,
        Guid? datasetId, TokenTheme theme, List<LayoutDiagnostic> diagnostics,
        IReadOnlyDictionary<Guid, Guid?>? tabSelections = null,
        IReadOnlyDictionary<Guid, ControlVisualState>? tabHeaderStates = null, bool expandComponents = true,
        Action<Guid, Guid, Guid>? runtimeOccurrence = null)
    {
        if (!document.Nodes.Any(n => n.TabControl is not null) &&
            (!expandComponents || (document.ComponentInstances.Count == 0 && !document.Nodes.Any(n => n.Repeater is not null))))
            return document;
        var screen = document.Screens.Single(s => s.Id == screenId);
        var original = document.Nodes.ToImmutableDictionary(n => n.Id);
        var instances = document.ComponentInstances.ToDictionary(i => i.NodeId);
        var definitions = document.ComponentDefinitions.ToDictionary(d => d.Id);
        var model = new ComponentModel(document, document.ComponentDefinitions, document.ComponentInstances,
            document.Tokens, document.Assets.Select(a => a.Id).ToArray());
        var resolved = new Dictionary<Guid, ResolvedComponent>();
        var definitionMembers = new Dictionary<Guid, HashSet<Guid>>();
        var evaluated = new Dictionary<Guid, NodeRepeaterResult>();
        var result = new Dictionary<Guid, NodeStructure>();
        var styles = new DesignStyleResolver(document, profile);
        var changed = false;
        var work = 0;

        try
        {
            var roots = screen.ChildIds.Select(id => Visit(id, original, static id => id, 1)).ToArray();
            return changed ? document with
            {
                Screens = [screen with { ChildIds = roots }],
                Nodes = result.Values.ToArray()
            } : document;
        }
        catch (ProjectionLimit)
        {
            diagnostics.Add(new("PREVIEW_EXPANSION_LIMIT", screenId, "childIds", "The expanded preview exceeds the supported tree limits."));
            return document;
        }

        void Check(int depth)
        {
            if (++work > DataBindingEvaluator.MaxRepeaterWork || depth > DocumentStructureLimits.MaxTreeDepth)
                throw new ProjectionLimit();
        }

        Guid Derived(Guid scope, Guid source, int index)
        {
            Span<byte> bytes = stackalloc byte[36];
            scope.TryWriteBytes(bytes);
            source.TryWriteBytes(bytes[16..]);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes[32..], index);
            var id = new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
            if (id == Guid.Empty || id == screenId || original.ContainsKey(id)) throw new ProjectionLimit();
            return id;
        }

        void Add(NodeStructure node)
        {
            if (!result.TryAdd(node.Id, node)) throw new ProjectionLimit();
        }

        NodeStructure Effective(NodeStructure node)
        {
            if (runtimeOccurrence is not null) return node;
            if (node.Properties.ContainsKey("textStyle") || node.Properties.ContainsKey("borderStyle") ||
                node.Properties.ContainsKey("typography"))
            {
                try { node = node with { Properties = node.Properties.SetItems(styles.EffectiveNode(node, theme)) }; }
                catch (DesignStyleException error)
                { diagnostics.Add(new(error.Code, node.Id, error.Field, error.Message)); }
            }
            foreach (var (property, binding) in node.DataBindings)
            {
                var value = NodeDataBindingEvaluator.Evaluate(document, node, property,
                    datasetId is { } selected ? binding with { DatasetId = selected } : binding, profile);
                if (value.Value is { } propertyValue) node = node with { Properties = node.Properties.SetItem(property, propertyValue) };
                if (value.Diagnostic is { } error) diagnostics.Add(new(error.Code, node.Id, property, error.Message));
            }
            return node;
        }

        Guid Visit(Guid sourceId, ImmutableDictionary<Guid, NodeStructure> context, Func<Guid, Guid> map, int depth, bool forceExpand = false, Guid scope = default)
        {
            Check(depth);
            var source = context[sourceId];
            var id = map(sourceId);
            runtimeOccurrence?.Invoke(scope, sourceId, id);
            if ((expandComponents || forceExpand) && instances.TryGetValue(sourceId, out var instance))
            {
                changed = true;
                var definition = definitions[instance.DefinitionId];
                if (!resolved.TryGetValue(sourceId, out var component))
                    resolved[sourceId] = component = ComponentOperations.ResolveValidated(model, sourceId);
                if (!definitionMembers.TryGetValue(definition.Id, out var members))
                    definitionMembers[definition.Id] = members = ComponentValidator.Descendants(original, definition.RootNodeId);
                foreach (var member in component.Nodes)
                    if (members.Contains(member.Id)) context = context.SetItem(member.Id, member);
                var supplied = instance.SlotContent.Values.SelectMany(ids => ids).ToHashSet();
                var root = context[definition.RootNodeId];
                context = context.SetItem(root.Id, root with
                {
                    ChildIds = [.. root.ChildIds, .. source.ChildIds.Where(child => !supplied.Contains(child))],
                    Properties = root.Properties.SetItems(source.Properties.Where(property =>
                        !definition.Bindings.Any(binding => binding.NodeId == root.Id && binding.Property == property.Key)))
                });
                return Visit(root.Id, context, child => child == root.Id ? id :
                    members.Contains(child) ? Derived(id, child, 0) : map(child), depth + 1, forceExpand, id);
            }

            if (source.TabControl is { } tabs)
                return ProjectTabs(source, tabs, id, context, map, depth, forceExpand, scope);

            IReadOnlyList<Guid> children;
            if (runtimeOccurrence is null && (expandComponents || forceExpand) && source.Repeater is { } config)
            {
                changed = true;
                if (!evaluated.TryGetValue(sourceId, out var evaluation))
                    evaluated[sourceId] = evaluation = NodeRepeaterEvaluator.Evaluate(document, original[sourceId],
                        datasetId is { } selected ? config with { DatasetId = selected } : config, profile);
                if (evaluation.Diagnostic is { } diagnostic)
                {
                    diagnostics.Add(new(diagnostic.Code, id, "repeater", diagnostic.Message));
                    children = [];
                }
                else if (evaluation.EmptyViewNodeId is not null)
                    children = [CopyOccurrence(id, 0, evaluation.EmptyViewNodes, [], depth + 1)];
                else
                    children = evaluation.Items!.Select((item, index) =>
                        CopyOccurrence(id, index, evaluation.TemplateNodes, item, depth + 1)).ToArray();
            }
            else children = source.ChildIds.Select(child => Visit(child, context, map, depth + 1, forceExpand, scope)).ToArray();

            var projected = Effective(source with { Id = id, ChildIds = children, Repeater = null });
            Add(projected);
            return id;
        }

        Guid ProjectTabs(NodeStructure source, TabControlDefinition tabs, Guid id,
            ImmutableDictionary<Guid, NodeStructure> context, Func<Guid, Guid> map, int depth, bool forceExpand, Guid scope)
        {
            changed = true;
            if (runtimeOccurrence is not null)
            {
                // Session indexing retains inactive content without expanding visual headers.
                var allChildren = source.ChildIds.Select(child => Visit(child, context, map, depth + 1, forceExpand, scope)).ToArray();
                Add(source with { Id = id, ChildIds = allChildren, TabControl = TabControlDocument.Remap(tabs, map) });
                return id;
            }
            var effective = Effective(source);
            var active = TabControlSelection.Initial(tabs);
            if (tabSelections?.TryGetValue(id, out var proposed) == true)
            {
                var originalTab = tabs.Tabs.FirstOrDefault(t => map(t.ContentNodeId) == proposed);
                if (originalTab is not null && (originalTab.Enabled || !expandComponents)) active = originalTab.ContentNodeId;
                else if (proposed is null && TabControlSelection.CanSelect(tabs.Tabs, null)) active = null;
                else diagnostics.Add(new("INVALID_TAB_SELECTION", id, "tabControl", "The requested tab is unavailable."));
            }
            var horizontal = tabs.Placement is TabHeaderPlacement.Top or TabHeaderPlacement.Bottom;
            var panelId = Derived(id, id, -1);
            var headerIds = new List<Guid>();
            for (var index = 0; index < tabs.Tabs.Count; index++)
            {
                var tab = tabs.Tabs[index];
                var headerId = Derived(id, tab.ContentNodeId, 17);
                var state = (tabHeaderStates?.GetValueOrDefault(headerId) ?? ControlVisualState.Default) &
                    (ControlVisualState.Hover | ControlVisualState.Pressed | ControlVisualState.Focused);
                if (tab.ContentNodeId == active) state |= ControlVisualState.Selected;
                if (!tab.Enabled) state |= ControlVisualState.Disabled;
                var assignment = tab.HeaderTemplate ?? tabs.HeaderTemplate;
                try
                {
                    var template = ControlTemplateResolver.Resolve(model, assignment,
                        TabControlSelection.HeaderContext(tab, index, active),
                        tab.HeaderParameters ?? ImmutableDictionary<Guid, ComponentValue>.Empty, state, profile);
                    var templateRoot = definitions[template.DefinitionId].RootNodeId;
                    var templateContext = context.SetItems(template.Nodes.Select(n => KeyValuePair.Create(n.Id, n)));
                    Visit(templateRoot, templateContext, child => child == templateRoot ? headerId : Derived(headerId, child, 0), depth + 1, true);
                    var pending = new Stack<Guid>();
                    pending.Push(headerId);
                    while (pending.TryPop(out var child))
                    {
                        var visual = result[child];
                        foreach (var descendant in visual.ChildIds) pending.Push(descendant);
                        result[child] = visual with { TemplateVisual = true, TabHeader = null };
                    }
                    var header = result[headerId];
                    result[headerId] = header with
                    {
                        TabHeader = new(id, map(tab.ContentNodeId), tab.Title, tab.Enabled, tab.ContentNodeId == active, tabs.Placement),
                        Properties = header.Properties.SetItem("positionMode", new NodeEnumValue("Auto"))
                    };
                    headerIds.Add(headerId);
                }
                catch (InvalidOperationException error)
                {
                    diagnostics.Add(new("INVALID_TAB_TEMPLATE", id, "tabControl", error.Message));
                }
            }

            var panelProperties = ImmutableSortedDictionary.CreateBuilder<string, NodePropertyValue>(StringComparer.Ordinal);
            panelProperties["layout"] = new NodeEnumValue(horizontal ? "Horizontal" : "Vertical");
            panelProperties["widthMode"] = new NodeEnumValue(horizontal ? "Fill" : "Fixed");
            panelProperties["heightMode"] = new NodeEnumValue(horizontal ? "Fixed" : "Fill");
            panelProperties["overflow"] = new NodeEnumValue(horizontal ? "ScrollHorizontal" : "ScrollVertical");
            panelProperties["crossAlignment"] = new NodeEnumValue("Center");
            void HeaderProperty(string from, string to)
            {
                var value = effective.Properties.GetValueOrDefault(from) ?? profile.GetProperty("TabControl", from)?.DefaultValue;
                if (value is not null) panelProperties[to] = value;
            }
            HeaderProperty("headerSize", horizontal ? "height" : "width");
            HeaderProperty("headerSizeMode", horizontal ? "heightMode" : "widthMode");
            HeaderProperty("headerCrossAlignment", "crossAlignment");
            if (effective.Properties.GetValueOrDefault("headerOverflow") is NodeEnumValue { Value: "Clip" })
                panelProperties["overflow"] = new NodeEnumValue("Clip");
            HeaderProperty("headerGap", "gap");
            foreach (var side in new[] { "Top", "Right", "Bottom", "Left" })
                HeaderProperty("headerPadding" + side, "padding" + side);
            HeaderProperty("headerAlignment", "mainAlignment");
            HeaderProperty("headerBackgroundColor", "backgroundColor");
            HeaderProperty("headerBorderColor", "borderColor");
            HeaderProperty("headerBorderWidth", "borderWidth");
            HeaderProperty("headerScrollbarVisibility", "scrollbarVisibility");
            Add(new(panelId, "Frame", headerIds) { Name = "Tab headers", Properties = panelProperties.ToImmutable(), TemplateVisual = true, TabHeaderPanel = true });
            var children = new List<Guid> { panelId };
            if (active is Guid content)
            {
                var contentId = Visit(content, context, map, depth + 1, forceExpand, scope);
                var node = result[contentId];
                result[contentId] = node with { Properties = node.Properties
                    .SetItem("widthMode", new NodeEnumValue("Fill")).SetItem("heightMode", new NodeEnumValue("Fill"))
                    .SetItem("positionMode", new NodeEnumValue("Auto")) };
                if (tabs.Placement is TabHeaderPlacement.Bottom or TabHeaderPlacement.Right) children.Insert(0, contentId);
                else children.Add(contentId);
            }
            var defaults = profile.Kinds.Single(k => k.Kind == "TabControl").Properties
                .Where(p => profile.GetProperty("Frame", p.Key) is not null && p.Value.DefaultValue is not null)
                .ToImmutableSortedDictionary(p => p.Key, p => p.Value.DefaultValue!, StringComparer.Ordinal);
            var properties = defaults.SetItems(effective.Properties.Where(p => profile.GetProperty("Frame", p.Key) is not null))
                .SetItem("layout", new NodeEnumValue(horizontal ? "Vertical" : "Horizontal"))
                .SetItem("overflow", new NodeEnumValue("Clip"));
            Add(effective with { Id = id, Kind = "Frame", ChildIds = children, Properties = properties,
                TabControl = tabs with { Tabs = tabs.Tabs.Select(t => t with { ContentNodeId = map(t.ContentNodeId) }).ToArray(),
                    DefaultTabId = tabs.DefaultTabId is Guid defaultId ? map(defaultId) : null } });
            return id;
        }

        Guid CopyOccurrence(Guid owner, int index, IReadOnlyList<ExpandedRepeaterNode> nodes,
            IReadOnlyList<RepeaterPropertyValue> bindings, int depth)
        {
            var byId = nodes.ToDictionary(n => n.Id);
            var scope = Derived(owner, owner, index + 1);
            var ids = nodes.ToDictionary(n => n.Id, n => Derived(scope, n.SourceNodeId, n.Id));
            var overrides = new Dictionary<int, List<RepeaterPropertyValue>>();
            foreach (var binding in bindings)
            {
                var target = nodes.FirstOrDefault(n => n.BindingNodeId == binding.NodeId ||
                    n.InstancePath.Count == 0 && n.SourceNodeId == binding.NodeId)
                    ?? nodes.First(n => n.SourceNodeId == binding.NodeId);
                if (!overrides.TryGetValue(target.Id, out var values)) overrides[target.Id] = values = [];
                values.Add(binding);
            }
            Guid Copy(int occurrence, int level)
            {
                Check(level);
                var expanded = byId[occurrence];
                var source = original[expanded.SourceNodeId];
                var children = expanded.ChildIds.Select(child => Copy(child, level + 1)).ToArray();
                var node = Effective(source with
                {
                    Id = ids[occurrence], Kind = expanded.Kind, ChildIds = children, Repeater = null,
                    Properties = expanded.Properties.ToImmutableSortedDictionary(StringComparer.Ordinal)
                });
                if (overrides.TryGetValue(occurrence, out var values))
                    node = node with { Properties = node.Properties.SetItems(values.Select(v =>
                        new KeyValuePair<string, NodePropertyValue>(v.Property, v.Value))) };
                Add(node);
                return node.Id;
            }
            return Copy(nodes[0].Id, depth);
        }
    }

    private sealed class ProjectionLimit : Exception { }
}
