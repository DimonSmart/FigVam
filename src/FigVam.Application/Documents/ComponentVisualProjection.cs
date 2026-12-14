using System.Collections.Immutable;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

// The synthetic screen and anchor exist only in this read operation. The same
// projection/layout used by Preview resolves component occurrences and styles.
internal static class ComponentVisualProjection
{
    // A configured assignment is preferred over the same name/type convention
    // used by the inspector to create a new assignment. Choose deterministically
    // if several uses exist; never copy per-instance parameter overrides.
    internal static ControlTemplateAssignment? DemoAssignment(DocumentStructure document, Guid definitionId)
    {
        foreach (var node in document.Nodes.OrderBy(n => n.Id))
        {
            if (node.TabControl is { } tabs)
            {
                if (tabs.HeaderTemplate.DefinitionId == definitionId) return tabs.HeaderTemplate;
                foreach (var tab in tabs.Tabs.OrderBy(t => t.ContentNodeId))
                    if (tab.HeaderTemplate is { } header && header.DefinitionId == definitionId) return header;
            }
            if (node.ControlTemplate is { } control)
            {
                if (control.Full.Assignment.DefinitionId == definitionId) return control.Full.Assignment;
                foreach (var part in control.PartTemplates.OrderBy(p => p.Key, StringComparer.Ordinal))
                    if (part.Value.Assignment.DefinitionId == definitionId) return part.Value.Assignment;
            }
        }
        return null;
    }

    // Keep construction shared by static component visuals and the isolated
    // interactive Preview context. The caller owns the temporary identifiers.
    internal static NodeStructure CreateAnchor(ComponentDefinition definition, NodeStructure root, INodeProfile profile,
        Guid anchorId, NodeStructure? existing = null)
    {
        var anchor = existing ?? new NodeStructure(anchorId, root.Kind, [])
        {
            Name = definition.Name,
            Properties = ImmutableSortedDictionary<string, NodePropertyValue>.Empty
        };
        foreach (var axis in new[] { "x", "y" })
            if (profile.GetProperty(root.Kind, axis) is not null)
                anchor = anchor with { Properties = anchor.Properties.SetItem(axis, new NodeNumberValue(0)) };
        return anchor;
    }

    internal static DocumentStructure ProjectInstance(DocumentStructure document, NodeStructure anchor,
        ComponentInstance instance, Guid screenId, ScreenDimensions viewport, bool detachExistingAnchor = false) =>
        document with
        {
            Screens = [new ScreenStructure(screenId, [anchor.Id], viewport)],
            Nodes = [.. document.Nodes.Where(n => n.Id != anchor.Id).Select(n => detachExistingAnchor && n.ChildIds.Contains(anchor.Id)
                ? n with { ChildIds = n.ChildIds.Where(id => id != anchor.Id).ToArray() } : n), anchor],
            ComponentInstances = [.. document.ComponentInstances.Where(i => i.NodeId != anchor.Id), instance]
        };

    internal static NodeStructure CreateDemoControl(NodeStructure anchor, NodeStructure root, string kind, INodeProfile profile)
    {
        var properties = anchor.Properties;
        // Fixed sample data; the existing control context derives normalized and
        // dependent values from these authored properties, not guessed parameters.
        var examples = new Dictionary<string, NodePropertyValue>
        {
            ["minimum"] = new NodeNumberValue(0), ["maximum"] = new NodeNumberValue(100),
            ["step"] = new NodeNumberValue(1), ["value"] = new NodeNumberValue(42),
            ["text"] = new NodeStringValue(kind == "Button" ? "Continue" : "Example"),
            ["placeholder"] = new NodeStringValue("Enter value"), ["enabled"] = new NodeBooleanValue(true)
        };
        foreach (var (key, value) in examples)
            if (profile.GetProperty(kind, key)?.DefaultValue is { } fallback && fallback.GetType() == value.GetType())
                properties = properties.SetItem(key, value);
        foreach (var key in new[] { "width", "height", "widthMode", "heightMode" })
            if (profile.GetProperty(kind, key) is not null && root.Properties.TryGetValue(key, out var value))
                properties = properties.SetItem(key, value);
        return anchor with { Kind = kind, Properties = properties };
    }

    internal static ComponentQueryResult<ComponentVisualResponse> Calculate(DocumentStructure document,
        ComponentDefinition definition, string? templateKind, long revision, Guid? variantId, TokenTheme theme,
        INodeProfile installedProfile, CancellationToken ct, ComponentInstance? actualInstance = null)
    {
        if (PortableUiProfileResolver.Resolve(document.Profile, installedProfile, out var resolved) is { } invalid)
            return new(invalid.Code);
        var profile = resolved!;
        var root = document.Nodes.FirstOrDefault(n => n.Id == definition.RootNodeId);
        if (root is null) return new("COMPONENT_NOT_FOUND");

        var screenId = Guid.NewGuid();
        var anchorId = actualInstance?.NodeId ?? Guid.NewGuid();
        // A deterministic available size for Fill and Content. Fixed dimensions
        // continue to come from the component, including variant bindings.
        var viewport = new ScreenDimensions(640, 480);
        var anchor = CreateAnchor(definition, root, profile, anchorId,
            actualInstance is not null ? document.Nodes.Single(n => n.Id == anchorId) : null);
        var contextOverrides = actualInstance?.ParameterOverrides.ToDictionary(p => p.Key, p => p.Value) ?? new Dictionary<Guid, ComponentValue>();
        if (actualInstance is not null) { templateKind = null; variantId = actualInstance.VariantId; }
        var contextBindings = new Dictionary<Guid, string>();
        if (templateKind is not null && ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == templateKind) is { } visualContract)
            contextBindings = DemoAssignment(document, definition.Id)?.ContextBindings.ToDictionary(p => p.Key, p => p.Value)
                ?? definition.Parameters.Where(p => visualContract.Context.TryGetValue(p.Name, out var type) && type == p.Type)
                    .ToDictionary(p => p.Id, p => p.Name);
        if (templateKind == "TabControl")
        {
            // Use the existing tab header context, not a stored tab or guessed label.
            var tab = new TabItem(definition.Id, "Overview");
            var context = TabControlSelection.HeaderContext(tab, 0, tab.ContentNodeId);
            foreach (var (id, field) in contextBindings) contextOverrides[id] = context[field];
        }
        var instance = actualInstance ?? new ComponentInstance(anchorId, definition.Id, variantId,
            contextOverrides, new Dictionary<Guid, IReadOnlyList<Guid>>());
        var temporary = ProjectInstance(document, anchor, instance, screenId, viewport, actualInstance is not null);

        // For full control templates, run the actual control context/projection,
        // rather than painting the design tree as if it were an ordinary instance.
        // Partial templates remain inspectable as ordinary component definitions.
        if (actualInstance is null && definition.ControlTemplate is { } metadata && metadata.ControlKind != "TabControl" &&
            ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == metadata.ControlKind) is { } contract &&
            contract.Parts.All(part =>
            {
                var count = metadata.Roles.Values.Count(role => role == part.Name);
                return count >= part.MinimumCount && count <= part.MaximumCount;
            }))
        {
            var assignment = new ControlTemplateAssignment(definition.Id,
                contextBindings,
                variantId is Guid variant ? [new(ControlVisualState.Default, variant)] : []);
            var control = CreateDemoControl(anchor, root, metadata.ControlKind, profile) with
            { ControlTemplate = new(new(assignment, new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>()) };
            var context = ControlTemplateDocument.Context(control, profile);
            foreach (var (id, field) in contextBindings)
                if (context.TryGetValue(field, out var value)) contextOverrides[id] = value;
            temporary = temporary with { Nodes = [.. document.Nodes, control], ComponentInstances = document.ComponentInstances };
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var query = new ScreenLayoutQuery(screenId, revision, Viewport: viewport, Theme: theme);
            var occurrences = new Dictionary<Guid, HashSet<Guid>>();
            var slotSources = definition.Slots.Select(s => s.ContainerNodeId).ToHashSet();
            var calculated = DocumentStructureQueries.CalculateScreenLayout(temporary, temporary.Screens[0], query, installedProfile,
                (source, visual) =>
                {
                    if (!slotSources.Contains(source)) return;
                    if (!occurrences.TryGetValue(source, out var ids)) occurrences[source] = ids = [];
                    ids.Add(visual);
                });
            if (calculated.Layout is not { } layout) return new(calculated.Code);
            if (layout.Rows.Any(r => r.Box.ObjectId != screenId && r.RenderNode is null))
                return new("COMPONENT_VISUAL_UNAVAILABLE");
            // Do not return incomplete drawings: the browser needs the whole
            // projected tree and its layout in parent-first order.
            var response = layout.Page(document.Id, revision, query with { Limit = layout.Rows.Count });
            // An unfinished template remains inspectable as a component. Distinguish
            // a valid standalone part from a missing required role.
            if (definition.ControlTemplate is { } declared && ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == declared.ControlKind) is { } declaredContract)
            {
                var roles = declared.Roles.Values.ToArray();
                var full = declaredContract.Parts.All(p => roles.Count(r => r == p.Name) >= p.MinimumCount && roles.Count(r => r == p.Name) <= p.MaximumCount);
                var part = roles.Length == 1 && declaredContract.Parts.Any(p => p.Name == roles[0] && p.SupportsPartTemplate && p.MinimumCount == 0);
                if (!full && !part)
                    response = response with { Diagnostics = [.. response.Diagnostics, new("INCOMPLETE_CONTROL_TEMPLATE", anchorId, "controlTemplate", "Template is missing required control roles; showing its authored design.")] };
            }
            var slotNames = definition.Slots.ToDictionary(s => s.Id,
                s => document.Nodes.FirstOrDefault(n => n.Id == s.ContainerNodeId)?.Name ?? "");
            var parameters = ComponentOperations.ResolveParameterSources(definition, variantId,
                contextOverrides).ToDictionary(p => p.Key, p => actualInstance is null && contextOverrides.ContainsKey(p.Key)
                    ? p.Value with { Source = "context" } : p.Value);
            ct.ThrowIfCancellationRequested();
            var rendered = layout.Rows.Where(r => r.RenderNode is not null).Select(r => r.Box.ObjectId).ToHashSet();
            var slotVisualNodes = definition.Slots.ToDictionary(s => s.Id, s => (IReadOnlyList<Guid>)
                (occurrences.TryGetValue(s.ContainerNodeId, out var ids) ? ids.Where(rendered.Contains).Order().ToArray() : []));
            return new("OK", new(response, parameters, slotNames, slotVisualNodes));
        }
        catch (InvalidOperationException)
        {
            return new("COMPONENT_VISUAL_UNAVAILABLE");
        }
    }
}
