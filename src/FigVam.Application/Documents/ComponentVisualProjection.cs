using System.Collections.Immutable;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Application.Documents;

// The synthetic screen and anchor exist only in this read operation. The same
// projection/layout used by Preview resolves component occurrences and styles.
internal static class ComponentVisualProjection
{
    internal static ComponentQueryResult<ComponentVisualResponse> Calculate(DocumentStructure document,
        ComponentDefinition definition, long revision, Guid? variantId, TokenTheme theme,
        INodeProfile installedProfile, CancellationToken ct)
    {
        if (PortableUiProfileResolver.Resolve(document.Profile, installedProfile, out var resolved) is { } invalid)
            return new(invalid.Code);
        var profile = resolved!;
        var root = document.Nodes.FirstOrDefault(n => n.Id == definition.RootNodeId);
        if (root is null) return new("COMPONENT_NOT_FOUND");

        var screenId = Guid.NewGuid();
        var anchorId = Guid.NewGuid();
        // A deterministic available size for Fill and Content. Fixed dimensions
        // continue to come from the component, including variant bindings.
        var viewport = new ScreenDimensions(640, 480);
        var anchor = new NodeStructure(anchorId, root.Kind, [])
        {
            Name = definition.Name,
            Properties = ImmutableSortedDictionary<string, NodePropertyValue>.Empty
        };
        foreach (var axis in new[] { "x", "y" })
            if (profile.GetProperty(root.Kind, axis) is not null)
                anchor = anchor with { Properties = anchor.Properties.SetItem(axis, new NodeNumberValue(0)) };
        var instance = new ComponentInstance(anchorId, definition.Id, variantId,
            new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var temporary = document with
        {
            Screens = [new ScreenStructure(screenId, [anchorId], viewport)],
            Nodes = [.. document.Nodes, anchor],
            ComponentInstances = [.. document.ComponentInstances, instance]
        };

        // For full control templates, run the actual control context/projection,
        // rather than painting the design tree as if it were an ordinary instance.
        // Partial templates remain inspectable as ordinary component definitions.
        if (definition.ControlTemplate is { } metadata && metadata.ControlKind != "TabControl" &&
            ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == metadata.ControlKind) is { } contract &&
            contract.Parts.All(part =>
            {
                var count = metadata.Roles.Values.Count(role => role == part.Name);
                return count >= part.MinimumCount && count <= part.MaximumCount;
            }))
        {
            var assignment = new ControlTemplateAssignment(definition.Id,
                definition.Parameters.Where(p => contract.Context.TryGetValue(p.Name, out var type) && type == p.Type)
                    .ToDictionary(p => p.Id, p => p.Name),
                variantId is Guid variant ? [new(ControlVisualState.Default, variant)] : []);
            var properties = anchor.Properties;
            foreach (var key in new[] { "width", "height", "widthMode", "heightMode" })
                if (profile.GetProperty(metadata.ControlKind, key) is not null && root.Properties.TryGetValue(key, out var value))
                    properties = properties.SetItem(key, value);
            var control = anchor with { Kind = metadata.ControlKind, Properties = properties,
                ControlTemplate = new(new(assignment, new Dictionary<Guid, ComponentValue>()), new Dictionary<string, ControlTemplateUse>()) };
            temporary = temporary with { Nodes = [.. document.Nodes, control], ComponentInstances = document.ComponentInstances };
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var query = new ScreenLayoutQuery(screenId, revision, Viewport: viewport, Theme: theme);
            var calculated = DocumentStructureQueries.CalculateScreenLayout(temporary, temporary.Screens[0], query, installedProfile);
            if (calculated.Layout is not { } layout) return new(calculated.Code);
            if (layout.Rows.Count <= 1 || layout.Rows.Any(r => r.Box.ObjectId != screenId && r.RenderNode is null))
                return new("COMPONENT_VISUAL_UNAVAILABLE");
            // Do not return incomplete drawings: the browser needs the whole
            // projected tree and its layout in parent-first order.
            var response = layout.Page(document.Id, revision, query with { Limit = layout.Rows.Count });
            var slotNames = definition.Slots.ToDictionary(s => s.Id,
                s => document.Nodes.FirstOrDefault(n => n.Id == s.ContainerNodeId)?.Name ?? "");
            var parameters = ComponentOperations.ResolveParameterSources(definition, variantId,
                new Dictionary<Guid, ComponentValue>());
            ct.ThrowIfCancellationRequested();
            return new("OK", new(response, parameters, slotNames));
        }
        catch (InvalidOperationException)
        {
            return new("COMPONENT_VISUAL_UNAVAILABLE");
        }
    }
}
