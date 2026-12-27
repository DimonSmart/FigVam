using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed class PreviewInteractionException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

// Resolve the same revision-pinned effective tree as Preview layout. Never
// execute scenarios on template visuals; they describe the owning control.
public sealed class PreviewRuntimeProjection
{
    private readonly Dictionary<Guid, NodeStructure> nodes;
    private readonly Dictionary<Guid, NodeStructure> templateNodes;
    private DocumentStructure? projectedDocument;
    private Guid projectedScreen;
    private Dictionary<Guid, PreviewRuntimeProjection>? surfacesByNode;
    private Dictionary<Guid, object>? runtimeAddresses;
    private readonly PreviewSession? session;
    private readonly IReadOnlyDictionary<(Guid ControlId, Guid SourceTabId), Guid>? tabAliases;

    private PreviewRuntimeProjection(Dictionary<Guid, NodeStructure> nodes, PreviewSession? session,
        IReadOnlyDictionary<(Guid ControlId, Guid SourceTabId), Guid>? tabAliases,
        Dictionary<Guid, NodeStructure>? templateNodes = null)
        => (this.nodes, this.session, this.tabAliases, this.templateNodes) =
            (nodes, session, tabAliases, templateNodes ?? []);

    public IEnumerable<NodeStructure> Nodes => nodes.Values;

    public IDictionary<string, object?> RuntimeAddress(Guid occurrenceId)
    {
        if (surfacesByNode is not null && surfacesByNode.TryGetValue(occurrenceId, out var surface))
            return surface.RuntimeAddress(occurrenceId);
        if (runtimeAddresses?.GetValueOrDefault(occurrenceId) is IDictionary<string, object?> address)
            return new Dictionary<string, object?>(address);
        return new Dictionary<string, object?> { ["sourceNodeId"] = session?.SourceNodeId(occurrenceId) ?? occurrenceId,
            ["occurrenceId"] = occurrenceId, ["surfaceId"] = session?.RuntimeSurfaceId ?? Guid.Empty };
    }

    public static IReadOnlyList<PreviewBindingValue> InspectBindings(DocumentStructure document, INodeProfile profile,
        PreviewSession session, Guid surfaceId)
    {
        var scoped = session.ForSurface(surfaceId);
        var owner = scoped.RuntimeSurfaceId.GetValueOrDefault();
        var screenId = owner == Guid.Empty ? scoped.Selection.ScreenId : scoped.OverlayInstances.Single(o => o.Id == owner).ScreenId;
        var projection = ProjectScreen(document, profile, scoped, screenId, null);
        var projected = projection.projectedDocument!;
        var byId = projected.Nodes.ToDictionary(n => n.Id);
        var pending = new Stack<Guid>(projected.Screens.Single(s => s.Id == screenId).ChildIds.Reverse());
        var visited = new HashSet<Guid>();
        var result = new List<PreviewBindingValue>();
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id) || !byId.TryGetValue(id, out var node)) continue;
            if (!node.TemplateVisual)
                foreach (var property in node.PrototypeBindings.Keys.Order(StringComparer.Ordinal))
                    if (node.Properties.TryGetValue(property, out var value))
                        result.Add(new(id, node.Name ?? node.Kind, property, value));
            foreach (var child in node.ChildIds.Reverse()) pending.Push(child);
        }
        return result;
    }

    // Inspect the same effective tree used for layout and interactions, including hidden nodes.
    // A control's visual template can have a different kind and properties from its owner.
    public static IReadOnlyList<Dictionary<string, object?>> InspectEffectiveNodes(DocumentStructure document,
        INodeProfile profile, PreviewSession session, Guid surfaceId, IReadOnlySet<Guid> requested,
        IReadOnlyList<ControlPartStateOverride>? partStates = null, bool includeLayoutProperties = false,
        ComponentPlaygroundStart? playgroundConfiguration = null, Guid? playgroundAnchorId = null,
        IReadOnlyDictionary<Guid, PreviewInspectorAddress>? selectedTargets = null)
    {
        if (requested.Count == 0) return [];
        var scoped = session.ForSurface(surfaceId);
        var owner = scoped.RuntimeSurfaceId.GetValueOrDefault();
        var screenId = owner == Guid.Empty ? scoped.Selection.ScreenId : scoped.OverlayInstances.Single(o => o.Id == owner).ScreenId;
        var propertyOrigins = new Dictionary<Guid, Dictionary<string, List<PreviewPropertyOrigin>>>();
        var runtimeAddresses = new Dictionary<Guid, object>();
        var projection = ProjectScreen(document, profile, scoped, screenId, ControlPartStateOverride.ForSurface(partStates, owner),
            propertyOrigins, runtimeAddresses, playgroundConfiguration, playgroundAnchorId);
        var dynamicProjection = selectedTargets?.Values.Any(target => target.PartKey is not null) == true
            ? Create(document, profile, scoped, partStates)
            : null;
        var selectedParts = new Dictionary<Guid, NodeStructure>();
        if (selectedTargets?.Keys.Any(id => !requested.Contains(id)) == true)
            throw new PreviewInteractionException("INVALID_QUERY", "A selected runtime role must address a requested occurrence.");
        if (selectedTargets is not null)
        {
            foreach (var (occurrenceId, target) in selectedTargets)
            {
                if (target.Role is null)
                {
                    if (target.TabId is not null || target.PartKey is not null)
                        throw new PreviewInteractionException("INVALID_QUERY", "A tab or dynamic part address requires a role.");
                    continue;
                }
                selectedParts[occurrenceId] = (target.PartKey is null ? projection : dynamicProjection!).RequirePart(occurrenceId, target.Role,
                    target.TabId, requireAvailable: false, partKey: target.PartKey);
            }
        }
        var projected = projection.projectedDocument!;
        var nodes = projected.Nodes.ToDictionary(n => n.Id);
        var sources = document.Nodes.ToDictionary(n => n.Id);
        var numericParts = nodes.Values.Where(n => n.NumericPart is not null).Select(n => n.NumericPart!)
            .ToLookup(part => part.ControlId);
        var headers = nodes.Values.Where(n => n.TabHeader is not null).Select(n => n.TabHeader!)
            .ToLookup(header => header.ControlId);
        var result = new List<Dictionary<string, object?>>();
        var pending = new Stack<(Guid Id, bool Visible)>(projected.Screens.Single(s => s.Id == screenId).ChildIds.Reverse().Select(id => (id, true)));
        var visited = new HashSet<Guid>();
        while (pending.TryPop(out var entry))
        {
            if (!visited.Add(entry.Id) || !nodes.TryGetValue(entry.Id, out var node)) continue;
            var visible = entry.Visible && node.Properties.GetValueOrDefault("visible") is not NodeBooleanValue { Value: false };
            foreach (var child in node.ChildIds.Reverse()) pending.Push((child, visible));
            if (node.TemplateVisual || !requested.Contains(node.Id)) continue;
            var ownerNode = node;
            node = selectedParts.GetValueOrDefault(entry.Id) ?? node;
            var sourceId = scoped.SourceNodeId(ownerNode.Id);
            var visualSourceId = scoped.SourceNodeId(node.Id);
            var source = sources.GetValueOrDefault(sourceId);
            var visualSource = sources.GetValueOrDefault(visualSourceId);
            var kind = visualSource?.Kind ?? node.Kind;
            var properties = new Dictionary<string, object?>
            {
                ["nodeId"] = sourceId, ["occurrenceId"] = ownerNode.Id, ["kind"] = kind,
                ["name"] = visualSource?.Name ?? source?.Name ?? node.Name, ["visible"] = visible,
                ["visualNodeId"] = visualSourceId, ["visualOccurrenceId"] = node.Id
            };
            NodePropertyValue? Property(string name) => node.Properties.GetValueOrDefault(name) ?? profile.GetProperty(kind, name)?.DefaultValue;
            void Set(string name, object? value) { if (value is not null) properties[name] = value; }
            object? Scalar(string name) => Property(name) switch
            {
                NodeStringValue value => value.Value, NodeBooleanValue value => value.Value,
                NodeNumberValue value => value.Value, NodeEnumValue value => value.Value,
                NodeAssetValue value => value.AssetId, _ => null
            };
            if (includeLayoutProperties)
            {
                // Inspect resolved scalar layout values, never arbitrary strings from the tree.
                foreach (var name in new[] { "x", "y", "width", "height", "widthMode", "heightMode",
                    "minWidth", "maxWidth", "minHeight", "maxHeight", "layout", "gap", "padding",
                    "paddingLeft", "paddingRight", "paddingTop", "paddingBottom", "opacity",
                    "horizontalAlignment", "verticalAlignment", "rotation", "overflow" })
                {
                    if (Property(name) is NodeNumberValue or NodeEnumValue or NodeBooleanValue)
                        Set("layout." + name, Scalar(name));
                }
            }
            Set("text", Scalar("text"));
            Set("enabled", Scalar("enabled"));
            Set("invalid", Scalar("invalid"));
            Set("imageAssetId", Scalar("asset"));
            if ((node.TextInputOwner ?? node.TextInputPart) is { } input)
            {
                properties["kind"] = "TextInput";
                Set("enabled", input.Enabled); Set("invalid", input.Invalid);
                if (!input.IsPassword && !scoped.IsSensitiveTextInput(node.Id)) Set("value", input.Value);
            }
            else if ((node.ToggleOwner ?? node.TogglePart) is { } toggle)
            {
                properties["kind"] = toggle.Kind;
                Set("text", toggle.Text); Set("enabled", toggle.Enabled); Set("invalid", toggle.Invalid);
                Set("selected", toggle.Checked); Set("indeterminate", toggle.Indeterminate);
                properties["value"] = toggle.Indeterminate ? null : toggle.Checked;
            }
            else if ((node.RangeOwner ?? node.RangePart) is { } range)
            {
                properties["kind"] = range.Kind;
                Set("value", range.Value); Set("invalid", range.Invalid);
                if (range.Kind == "Slider") Set("enabled", range.Enabled);
            }
            else if (node.DisclosureOwner is { } disclosure)
            {
                properties["kind"] = disclosure.Kind;
                Set("value", disclosure.Value); Set("text", disclosure.DisplayValue);
                Set("enabled", disclosure.Enabled); Set("invalid", disclosure.Invalid); Set("expanded", disclosure.Expanded);
            }
            else if (numericParts[node.Id].FirstOrDefault() is { } numeric)
            {
                properties["kind"] = "NumericInput";
                Set("value", numeric.Value); Set("enabled", numeric.ControlEnabled); Set("invalid", numeric.Invalid);
            }
            else if (node.TabControl is not null)
            {
                properties["kind"] = "TabControl";
                Set("activeTabId", headers[node.Id].FirstOrDefault(header => header.Selected)?.TabId);
            }
            else if (!scoped.IsSensitiveTextInput(node.Id) && kind != "TextInput")
                Set("value", Scalar("value"));
            var sensitive = (source?.Kind ?? ownerNode.Kind) == "TextInput" &&
                (scoped.IsSensitiveTextInput(ownerNode.Id) || scoped.IsSensitiveTextInput(node.Id) ||
                 (ownerNode.TextInputOwner ?? ownerNode.TextInputPart ?? node.TextInputOwner ?? node.TextInputPart)?.IsPassword == true);
            var effectiveProperties = new Dictionary<string, object?>(StringComparer.Ordinal);
            var propertyDefinitions = profile.Kinds.FirstOrDefault(item => item.Kind == kind)?.Properties;
            foreach (var name in (propertyDefinitions?.Keys ?? []).Concat(node.Properties.Keys).Distinct(StringComparer.Ordinal))
            {
                if (sensitive && name is ("value" or "text")) continue;
                var value = node.Properties.GetValueOrDefault(name) ?? propertyDefinitions?.GetValueOrDefault(name)?.DefaultValue;
                if (value is not null) effectiveProperties[name] = value;
            }
            var origins = new Dictionary<string, List<PreviewPropertyOrigin>>(StringComparer.Ordinal);
            if (propertyOrigins.TryGetValue(node.Id, out var actualOrigins))
                foreach (var (name, entries) in actualOrigins)
                    origins[name] = entries.Select(origin => origin with
                    {
                        SourceId = origin.SourceId is Guid id && origin.Kind is "authored" or "prototypeBinding" or "runtimeInteraction" or "inspectState" or "runtimeControl"
                            ? scoped.SourceNodeId(id) : origin.SourceId
                    }).ToList();
            void RuntimeOrigin(string name, string detail)
            {
                if (!origins.TryGetValue(name, out var list)) origins[name] = list = [];
                list.Add(new("runtimeControl", sourceId, name, Detail: detail));
            }
            if ((node.TextInputOwner ?? node.TextInputPart) is { } textPart)
            {
                effectiveProperties["enabled"] = new NodeBooleanValue(textPart.Enabled);
                effectiveProperties["invalid"] = new NodeBooleanValue(textPart.Invalid);
                RuntimeOrigin("enabled", $"role={textPart.Role}; surface={surfaceId:D}");
                RuntimeOrigin("invalid", $"role={textPart.Role}; surface={surfaceId:D}");
                if (!sensitive)
                {
                    effectiveProperties["value"] = new NodeStringValue(textPart.Value);
                    RuntimeOrigin("value", $"role={textPart.Role}; surface={surfaceId:D}");
                }
            }
            else if ((node.ToggleOwner ?? node.TogglePart) is { } togglePart)
            {
                effectiveProperties["checked"] = new NodeBooleanValue(togglePart.Checked);
                effectiveProperties["indeterminate"] = new NodeBooleanValue(togglePart.Indeterminate);
                effectiveProperties["enabled"] = new NodeBooleanValue(togglePart.Enabled);
                effectiveProperties["value"] = new NodeBooleanValue(!togglePart.Indeterminate && togglePart.Checked);
                RuntimeOrigin("selected", $"control={togglePart.Kind}; surface={surfaceId:D}");
                RuntimeOrigin("checked", $"control={togglePart.Kind}; surface={surfaceId:D}");
                RuntimeOrigin("indeterminate", $"control={togglePart.Kind}; surface={surfaceId:D}");
                RuntimeOrigin("value", $"control={togglePart.Kind}; surface={surfaceId:D}");
                RuntimeOrigin("enabled", $"control={togglePart.Kind}; surface={surfaceId:D}");
            }
            else if (node.DisclosurePart is { } dynamicPart)
            {
                effectiveProperties["value"] = new NodeStringValue(dynamicPart.Value);
                effectiveProperties["selected"] = new NodeBooleanValue(dynamicPart.Selected);
                effectiveProperties["active"] = new NodeBooleanValue(dynamicPart.Active);
                effectiveProperties["enabled"] = new NodeBooleanValue(dynamicPart.Enabled);
                effectiveProperties["invalid"] = new NodeBooleanValue(dynamicPart.Invalid);
                effectiveProperties["state"] = new NodeStringValue(dynamicPart.State);
                var detail = $"control={dynamicPart.Kind}; role={dynamicPart.Role}; partKey={dynamicPart.Key}; surface={surfaceId:D}";
                RuntimeOrigin("text", detail);
                RuntimeOrigin("value", detail);
                RuntimeOrigin("selected", detail);
                RuntimeOrigin("active", detail);
                RuntimeOrigin("enabled", detail);
                RuntimeOrigin("invalid", detail);
                RuntimeOrigin("state", detail);
            }
            else if ((node.RangeOwner ?? node.RangePart) is { } rangePart)
            {
                effectiveProperties["value"] = new NodeNumberValue(rangePart.Value);
                effectiveProperties["enabled"] = new NodeBooleanValue(rangePart.Enabled);
                effectiveProperties["invalid"] = new NodeBooleanValue(rangePart.Invalid);
                RuntimeOrigin("value", $"control={rangePart.Kind}; surface={surfaceId:D}");
            }
            else if (node.DisclosureOwner is { } disclosurePart)
            {
                effectiveProperties["value"] = new NodeStringValue(disclosurePart.Value);
                effectiveProperties["expanded"] = new NodeBooleanValue(disclosurePart.Expanded);
                effectiveProperties["enabled"] = new NodeBooleanValue(disclosurePart.Enabled);
                effectiveProperties["invalid"] = new NodeBooleanValue(disclosurePart.Invalid);
                RuntimeOrigin("value", $"control={disclosurePart.Kind}; role={node.DisclosurePart?.Role}; partKey={node.DisclosurePart?.Key}; surface={surfaceId:D}");
                RuntimeOrigin("expanded", $"control={disclosurePart.Kind}; surface={surfaceId:D}");
                RuntimeOrigin("enabled", $"control={disclosurePart.Kind}; surface={surfaceId:D}");
                RuntimeOrigin("invalid", $"control={disclosurePart.Kind}; surface={surfaceId:D}");
            }
            else if (numericParts[node.Id].FirstOrDefault() is { } numericPart)
            {
                effectiveProperties["value"] = new NodeNumberValue(numericPart.Value);
                effectiveProperties["enabled"] = new NodeBooleanValue(numericPart.ControlEnabled);
                effectiveProperties["invalid"] = new NodeBooleanValue(numericPart.Invalid);
                RuntimeOrigin("value", $"role={numericPart.Role}; surface={surfaceId:D}");
            }
            else if (node.TabHeader is { } headerPart)
            {
                effectiveProperties["selected"] = new NodeBooleanValue(headerPart.Selected);
                effectiveProperties["enabled"] = new NodeBooleanValue(headerPart.Enabled);
                effectiveProperties["tabId"] = headerPart.TabId;
                RuntimeOrigin("selected", $"role=Header; tabId={headerPart.TabId:D}; surface={surfaceId:D}");
                RuntimeOrigin("enabled", $"role=Header; tabId={headerPart.TabId:D}; surface={surfaceId:D}");
            }
            else if (node.TabControl is not null)
            {
                effectiveProperties["activeTabId"] = headers[node.Id].FirstOrDefault(header => header.Selected)?.TabId;
                RuntimeOrigin("activeTabId", $"surface={surfaceId:D}");
            }
            if (sensitive)
            {
                properties.Remove("text");
                properties.Remove("value");
                effectiveProperties.Remove("text");
                effectiveProperties.Remove("value");
            }
            properties["effectiveProperties"] = effectiveProperties;
            properties["propertyProvenance"] = origins.ToDictionary(pair => pair.Key,
                pair => (object)new Dictionary<string, object?>
                {
                    ["sources"] = pair.Value.ToArray(), ["effectiveSource"] = pair.Value.LastOrDefault()
                }, StringComparer.Ordinal);
            var address = runtimeAddresses.GetValueOrDefault(ownerNode.Id) as IDictionary<string, object?> ?? new Dictionary<string, object?>
            {
                ["sourceNodeId"] = visualSourceId, ["occurrenceId"] = node.Id, ["surfaceId"] = surfaceId
            };
            address["ownerSourceNodeId"] = sourceId;
            address["ownerOccurrenceId"] = ownerNode.Id;
            address["visualNodeId"] = visualSourceId;
            address["visualOccurrenceId"] = node.Id;
            properties["runtimeAddress"] = address;
            var selectedTarget = selectedTargets?.GetValueOrDefault(ownerNode.Id);
            if (selectedTarget is not null)
                properties["selectedRuntimePart"] = new Dictionary<string, object?>
                {
                    ["role"] = selectedTarget.Role, ["tabId"] = selectedTarget.TabId, ["partKey"] = selectedTarget.PartKey,
                    ["surfaceId"] = surfaceId, ["occurrenceId"] = ownerNode.Id, ["visualOccurrenceId"] = node.Id,
                    ["visualNodeId"] = visualSourceId
                };
            result.Add(properties);
        }
        return result;
    }

    public static IReadOnlyList<object> InspectInteractionPoints(DocumentStructure document, INodeProfile profile, PreviewSession session, Guid anchorId,
        IReadOnlyList<ControlPartStateOverride>? partStates = null)
    {
        var instance = document.ComponentInstances.FirstOrDefault(item => item.NodeId == anchorId);
        var definition = instance is null ? null : document.ComponentDefinitions.FirstOrDefault(item => item.Id == instance.DefinitionId);
        if (definition?.InteractionPoints is not { Count: > 0 } points) return [];
        var occurrences = new List<PreviewInteractionOccurrence>();
        var scoped = session.ForSurface(Guid.Empty);
        var projection = ProjectScreen(document, profile, scoped, scoped.Selection.ScreenId,
            ControlPartStateOverride.ForSurface(partStates, Guid.Empty), interactionOccurrences: occurrences);
        return points.Select(point =>
        {
            var occurrence = occurrences.FirstOrDefault(item => item.ConsumerId == anchorId && item.PointId == point.Id);
            var node = occurrence is null ? null : projection.Nodes.FirstOrDefault(item => item.Id == occurrence.TriggerId);
            var available = node is not null && node.Properties.GetValueOrDefault("enabled") is not NodeBooleanValue { Value: false };
            return (object)new { interactionPointId = point.Id, point.Name, point.Event, sourceNodeId = point.NodeId,
                occurrenceId = occurrence?.TriggerId, consumerOccurrenceId = anchorId, surfaceId = Guid.Empty, available,
                externalReactions = false };
        }).ToArray();
    }

    public static PreviewRuntimeProjection Create(DocumentStructure document, INodeProfile profile, PreviewSession session,
        IReadOnlyList<ControlPartStateOverride>? partStates = null, bool captureAddresses = false, double? scopedViewportWidth = null)
    {
        var all = new Dictionary<Guid, NodeStructure>();
        var templates = new Dictionary<Guid, NodeStructure>();
        var owners = new Dictionary<Guid, PreviewRuntimeProjection>();
        var activeSurfaces = session.RuntimeSurfaceId is Guid scoped
            ? new[] { scoped }
            : session.OverlayInstances.Reverse().Where(o => o.ControlPopup is null && session.IsInteractiveSurface(o.Id))
                .Select(o => o.Id).Concat(session.IsInteractiveSurface(Guid.Empty) ? new[] { Guid.Empty } : Array.Empty<Guid>());
        foreach (var surfaceId in activeSurfaces)
        {
            var screenId = surfaceId == Guid.Empty ? session.Selection.ScreenId
                : session.OverlayInstances.Single(o => o.Id == surfaceId).ScreenId;
            var surface = ProjectScreen(document, profile, session.ForSurface(surfaceId), screenId,
                ControlPartStateOverride.ForSurface(partStates, surfaceId), runtimeAddresses: captureAddresses ? new() : null, viewportWidth: session.RuntimeSurfaceId is not null ? scopedViewportWidth : null);
            foreach (var node in surface.Nodes)
                if (all.TryAdd(node.Id, node)) owners.Add(node.Id, surface);
            foreach (var node in surface.templateNodes.Values)
                templates.TryAdd(node.Id, node);
        }
        foreach (var popupInstance in session.OverlayInstances.Where(o => session.RuntimeSurfaceId is null ||
                (o.ParentId ?? Guid.Empty) == session.RuntimeSurfaceId)
            .Where(o => o.ControlPopup is not null))
        {
            var popup = popupInstance.ControlPopup!;
            // A Control Template popup is hidden in the base screen tree. Promote
            // only its own subtree when its Overlay instance is open.
            var pendingTemplate = new Stack<Guid>();
            pendingTemplate.Push(popup.ContentRootNodeId);
            while (pendingTemplate.TryPop(out var templateId))
            {
                if (!templates.Remove(templateId, out var templateNode)) continue;
                all.TryAdd(templateId, templateNode);
                foreach (var child in templateNode.ChildIds) pendingTemplate.Push(child);
            }
            void ExpandRole(string roleName, IReadOnlyList<PreviewDynamicPart> items)
            {
                var template = all.Values.FirstOrDefault(node =>
                    node.DisclosurePart is { } part && part.ControlId == popup.OwnerNodeId && part.Role == roleName ||
                    node.DisclosureVisualPart is { } visual && visual.ControlId == popup.OwnerNodeId && visual.Role == roleName);
                if (template is null) return;
                var functionalRole = template.DisclosurePart;
                var visualRole = template.DisclosureVisualPart;
                var subtree = new Dictionary<Guid, NodeStructure>();
                void Collect(Guid nodeId)
                {
                    if (subtree.ContainsKey(nodeId) || !all.TryGetValue(nodeId, out var node)) return;
                    subtree.Add(nodeId, node);
                    foreach (var child in node.ChildIds) Collect(child);
                }
                Collect(template.Id);
                if ((long)subtree.Count * items.Count + all.Count > DataBindingEvaluator.MaxRepeaterWork)
                    throw new PreviewInteractionException("PREVIEW_EXPANSION_LIMIT", "Dynamic popup template exceeds the preview expansion budget.");

                Guid CloneId(Guid rootId, Guid sourceId) => sourceId == template.Id
                    ? rootId : DisclosureControlPartOccurrence.StablePartId(rootId, "descendant", sourceId.ToString("N"));
                var dynamicIds = new List<Guid>();
                for (var index = 0; index < items.Count; index++)
                {
                    var item = items[index];
                    var properties = template.Properties;
                    if (profile.GetProperty(template.Kind, "text") is not null)
                        properties = properties.SetItem("text", new NodeStringValue(item.Label));
                    if (profile.GetProperty(template.Kind, "value") is not null)
                        properties = properties.SetItem("value", new NodeStringValue(item.Value));
                    if (roleName == "CalendarDay")
                        properties = properties.SetItem("gridRow", new NodeNumberValue(index / 7 + 1))
                            .SetItem("gridColumn", new NodeNumberValue(index % 7 + 1));
                    // Presets use the Grid's ordinary auto-placement (including implicit rows).
                    var state = item.State is not null && Enum.TryParse<ControlVisualState>(item.State, out var parsed)
                        ? parsed : ControlVisualState.Default;
                    if (item.Enabled)
                        state |= partStates?.LastOrDefault(s => s.NodeId == popup.OwnerNodeId && s.Role == roleName && s.PartKey == item.Key &&
                            s.SurfaceId.GetValueOrDefault() == popupInstance.ParentId.GetValueOrDefault())?.Flags ?? ControlVisualState.Default;
                    if (functionalRole?.Invalid == true) state |= ControlVisualState.Invalid;
                    if (item.Selected) state |= ControlVisualState.Selected;
                    if (item.Active) state |= ControlVisualState.Active;
                    if (!item.Enabled) state |= ControlVisualState.Disabled;
                    var dynamicNode = template with
                    {
                        Id = item.Id, Name = item.Label, Properties = properties,
                        ChildIds = template.ChildIds.Select(child => CloneId(item.Id, child)).ToArray()
                    };
                    if (functionalRole is not null)
                    {
                        dynamicNode = dynamicNode with
                        {
                            DisclosurePart = functionalRole with
                            {
                                Key = item.Key, Value = item.Value, Label = item.Label, Enabled = item.Enabled,
                                Selected = item.Selected, Active = item.Active, State = state.ToString(),
                                StateKey = DisclosureControlPartOccurrence.StablePartId(popup.OwnerNodeId, roleName, item.Key)
                            }
                        };
                    }
                    else if (visualRole is not null)
                    {
                        dynamicNode = dynamicNode with
                        {
                            DisclosureVisualPart = visualRole with
                            {
                                StateKey = DisclosureControlPartOccurrence.StablePartId(popup.OwnerNodeId, roleName, item.Key)
                            }
                        };
                    }
                    if (!all.TryAdd(dynamicNode.Id, dynamicNode))
                        throw new PreviewInteractionException("PREVIEW_EXPANSION_LIMIT", "Dynamic popup node identity collision.");
                    dynamicIds.Add(dynamicNode.Id);
                    foreach (var descendant in subtree.Values.Where(node => node.Id != template.Id))
                    {
                        var clone = descendant with
                        {
                            Id = CloneId(item.Id, descendant.Id),
                            ChildIds = descendant.ChildIds.Select(child => CloneId(item.Id, child)).ToArray()
                        };
                        if (!all.TryAdd(clone.Id, clone))
                            throw new PreviewInteractionException("PREVIEW_EXPANSION_LIMIT", "Dynamic popup descendant identity collision.");
                    }
                }
                var parent = all.Values.FirstOrDefault(node => node.ChildIds.Contains(template.Id));
                if (parent is not null)
                    all[parent.Id] = parent with
                    {
                        ChildIds = parent.ChildIds.SelectMany(child => child == template.Id ? (IEnumerable<Guid>)dynamicIds : new[] { child }).ToArray()
                    };
                foreach (var sourceId in subtree.Keys) all.Remove(sourceId);
            }

            ExpandRole(popup.DynamicRole, popup.DynamicParts);
            if (popup.SecondaryDynamicRole is { } secondaryRole)
                ExpandRole(secondaryRole, popup.SecondaryDynamicParts);
        }
        return new(all, session, null, templates) { surfacesByNode = owners };
    }

    private static PreviewRuntimeProjection ProjectScreen(DocumentStructure document, INodeProfile profile,
        PreviewSession session, Guid screenId, IReadOnlyList<ControlPartStateOverride>? partStates,
        Dictionary<Guid, Dictionary<string, List<PreviewPropertyOrigin>>>? propertyOrigins = null,
        Dictionary<Guid, object>? runtimeAddresses = null,
        ComponentPlaygroundStart? playgroundConfiguration = null, Guid? playgroundAnchorId = null,
        List<PreviewInteractionOccurrence>? interactionOccurrences = null, double? viewportWidth = null)
    {
        var selection = session.Selection;
        var screen = document.Screens.Single(s => s.Id == screenId);
        var variant = session.RuntimeSurfaceId == Guid.Empty ? screen.Variants.FirstOrDefault(v => v.Id == selection.VariantId && v.WidthRange is null) : null;
        var width = viewportWidth ?? (session.RuntimeSurfaceId is Guid surface && surface != Guid.Empty && screen.Variants.Any(v => v.WidthRange is not null)
            ? OverlaySurfaceProjection.Calculate(document, profile, session).Surfaces.FirstOrDefault(s => s.InstanceId == surface)?.Bounds.Width ?? screen.Dimensions.Width
            : selection.Viewport.Width);
        var breakpoint = ResponsiveScreen.Select(screen, width);
        var diagnostics = new List<LayoutDiagnostic>();
        document = session.EffectiveDocument(document);
        var sourceOrigins = new Dictionary<(Guid NodeId, string Property), List<PreviewPropertyOrigin>>();
        void AddOrigin(Dictionary<Guid, Dictionary<string, List<PreviewPropertyOrigin>>>? target,
            Guid nodeId, string property, PreviewPropertyOrigin origin)
        {
            if (target is null) return;
            if (!target.TryGetValue(nodeId, out var fields)) target[nodeId] = fields = new(StringComparer.Ordinal);
            if (!fields.TryGetValue(property, out var entries)) fields[property] = entries = [];
            if (!entries.Any(existing => existing.Kind == origin.Kind && existing.SourceId == origin.SourceId &&
                existing.Name == origin.Name && existing.ParameterId == origin.ParameterId &&
                existing.VariantId == origin.VariantId && existing.Detail == origin.Detail &&
                (existing.RelatedIds ?? []).SequenceEqual(origin.RelatedIds ?? [])))
                entries.Add(origin);
        }
        var effective = ScreenLayoutPreview.Project(document, screen, variant, selection.DatasetId, profile, [], diagnostics, selection.Theme,
            (nodeId, property, origin) =>
            {
                if (!sourceOrigins.TryGetValue((nodeId, property), out var entries)) sourceOrigins[(nodeId, property)] = entries = [];
                if (!entries.Any(existing => existing.Kind == origin.Kind && existing.SourceId == origin.SourceId &&
                    existing.Name == origin.Name && existing.ParameterId == origin.ParameterId &&
                    existing.VariantId == origin.VariantId && existing.Detail == origin.Detail &&
                    (existing.RelatedIds ?? []).SequenceEqual(origin.RelatedIds ?? [])))
                    entries.Add(origin);
            }, breakpoint: breakpoint);
        var temporaryParameterOverrides = playgroundConfiguration is not null && playgroundAnchorId is Guid anchor
            ? new Dictionary<Guid, IReadOnlySet<Guid>>
            {
                [anchor] = playgroundConfiguration.Overrides?.Keys.ToHashSet() ?? new HashSet<Guid>()
            }
            : null;
        var componentById = runtimeAddresses is null ? null : document.ComponentInstances.ToDictionary(item => item.NodeId);
        var nodeById = runtimeAddresses is null ? null : document.Nodes.ToDictionary(item => item.Id);
        var projected = PreviewTreeProjection.Expand(effective, screenId, profile, selection.DatasetId, selection.Theme,
            diagnostics, new PreviewProjectionOptions {
            TabSelections = session.TabSelections(),
            NumericValues = session.NumericValues(),
            SemanticPartStates = partStates,
            ToggleValues = session.ToggleValues(),
            TextValues = session.TextInputValues(),
            DisclosureStates = session.DisclosureStates,
            DisclosureValues = session.Values,
            PreviewToday = session.PreviewToday,
            ApplyBehavior = session.HasBehaviorBindings ? (node, id, origin) => session.ApplyBehaviorProperties(node, id, profile, origin) : null,
            CollectionView = (id, view) => session.ResolveCollectionView(session.RuntimeSurfaceId ?? Guid.Empty, id, view),
            CollectionVariable = id => session.VariableValues[id],
            GroupExpanded = (id, key) => session.IsGroupExpanded(session.RuntimeSurfaceId ?? Guid.Empty, id, key),
            PropertyOrigin = (nodeId, property, origin) => AddOrigin(propertyOrigins, nodeId, property, origin),
            SourcePropertyOrigins = sourceOrigins.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<PreviewPropertyOrigin>)pair.Value),
            TemporaryParameterOverrides = temporaryParameterOverrides,
            EvaluateParameter = session.EvaluateComponentParameter,
            RuntimeInteraction = interactionOccurrences is null ? null : interactionOccurrences.Add,
            RuntimeAddress = (nodeId, sourceNodeId, scopeId, repeaterId, itemKey, componentSourceId, componentOccurrenceId) =>
            {
                if (runtimeAddresses is null) return;
                var instance = componentSourceId is Guid anchorId ? componentById!.GetValueOrDefault(anchorId) : null;
                var controlOwnerId = sourceNodeId;
                var controlOwner = nodeById!.GetValueOrDefault(sourceNodeId);
                if (controlOwner?.ControlTemplate is null && nodeById!.GetValueOrDefault(session.SourceNodeId(scopeId)) is { ControlTemplate: not null } scopedOwner)
                {
                    controlOwnerId = scopedOwner.Id;
                    controlOwner = scopedOwner;
                }
                var controlRole = scopeId == playgroundAnchorId ? playgroundConfiguration?.TemplateRole ?? "Full" : "Full";
                ControlTemplateUse? controlUse = controlOwner?.ControlTemplate is { } templates
                    ? controlRole is "Full" ? templates.Full : templates.PartTemplates.GetValueOrDefault(controlRole)
                    : null;
                runtimeAddresses[nodeId] = new Dictionary<string, object?>
                {
                    ["sourceNodeId"] = session.SourceNodeId(sourceNodeId),
                    ["occurrenceId"] = nodeId,
                    ["componentInstanceId"] = componentOccurrenceId,
                    ["sourceComponentInstanceId"] = componentSourceId is Guid componentSource ? session.SourceNodeId(componentSource) : null,
                    ["componentDefinitionId"] = instance?.DefinitionId,
                    ["controlId"] = session.SourceNodeId(controlOwnerId),
                    ["controlTemplateDefinitionId"] = controlUse?.Assignment.DefinitionId,
                    ["controlTemplateRole"] = controlUse is null ? null : controlRole,
                    ["collectionAddress"] = repeaterId is Guid repeater && itemKey is not null
                        ? new Dictionary<string, object?> { ["repeaterId"] = repeater, ["itemKey"] = itemKey,
                            ["nodeId"] = session.SourceNodeId(sourceNodeId) } : null,
                    ["surfaceId"] = session.RuntimeSurfaceId ?? Guid.Empty
                };
            }
        });
        if (diagnostics.Any(d => d.Code == "PREVIEW_EXPANSION_LIMIT"))
            throw new PreviewInteractionException("PREVIEW_EXPANSION_LIMIT", "The active screen exceeds preview expansion limits.");
        var result = FromProjected(projected, screenId, session);
        result.runtimeAddresses = runtimeAddresses;
        return result;
    }

    public static PreviewRuntimeProjection FromProjected(DocumentStructure projected, Guid screenId,
        PreviewSession? session = null, IReadOnlyDictionary<(Guid ControlId, Guid SourceTabId), Guid>? tabAliases = null)
    {
        var byId = projected.Nodes.ToDictionary(n => n.Id);
        var nodes = new Dictionary<Guid, NodeStructure>();
        var templates = new Dictionary<Guid, NodeStructure>();
        var pending = new Stack<(Guid Id, bool Template)>(
            projected.Screens.Single(s => s.Id == screenId).ChildIds.Select(id => (id, false)));
        while (pending.TryPop(out var item))
        {
            if (!byId.TryGetValue(item.Id, out var node)) continue;
            if (item.Template)
            {
                if (!templates.TryAdd(item.Id, node)) continue;
                foreach (var child in node.ChildIds) pending.Push((child, true));
                continue;
            }
            if (node.Properties.GetValueOrDefault("visible") is NodeBooleanValue { Value: false })
            {
                if (node.TemplateVisual)
                {
                    templates.TryAdd(item.Id, node);
                    foreach (var child in node.ChildIds) pending.Push((child, true));
                }
                continue;
            }
            if (!nodes.TryAdd(item.Id, node)) continue;
            foreach (var child in node.ChildIds) pending.Push((child, false));
        }
        return new(nodes, session, tabAliases, templates) { projectedDocument = projected, projectedScreen = screenId };
    }

    public double ResolveSplitRatio(Guid id, double proposed, INodeProfile profile)
    {
        if (surfacesByNode is not null && surfacesByNode.TryGetValue(id, out var surface))
            return surface.ResolveSplitRatio(id, proposed, profile);
        var owner = RequireControl(id);
        if (owner.Kind != "Frame" || owner.Properties.GetValueOrDefault("layout") is not NodeEnumValue { Value: "Split" } ||
            !double.IsFinite(proposed) || proposed is < 0 or > 1 || projectedDocument is null || session is null)
            throw new PreviewInteractionException("INVALID_SPLIT_RATIO", "Split requires an active split Frame and a ratio between zero and one.");
        var variant = session.RuntimeSurfaceId == Guid.Empty ? session.Selection.VariantId : null;
        var ratios = session.SplitRatiosFor(projectedScreen, variant).ToDictionary(p => p.Key, p => p.Value);
        ratios[id] = proposed;
        var document = projectedDocument with
        {
            Nodes = projectedDocument.Nodes.Select(n => nodes.ContainsKey(n.Id) && ratios.TryGetValue(n.Id, out var ratio)
                ? n with { Properties = n.Properties.SetItem("splitRatio", new NodeNumberValue(ratio)) } : n).ToArray()
        };
        var viewport = session.Selection.Viewport;
        var layout = DocumentScreenLayout.Calculate(document, projectedScreen, profile,
            new ScreenDimensions(viewport.Width, viewport.Height), session.Selection.Theme, projectControls: false,
            collapseBehaviorHidden: true);
        var box = layout.Boxes.FirstOrDefault(b => b.ObjectId == id);
        if (box?.SplitActualRatio is null)
            throw new PreviewInteractionException("INVALID_SPLIT_RATIO", "The active split has no valid layout.");
        // The stored ratio is a preference; Reference Layout clamps it to the actual geometry.
        return proposed;
    }

    public NodeStructure RequireControl(Guid id, bool requireEnabled = true)
    {
        if (!nodes.TryGetValue(id, out var node) || node.TemplateVisual)
            throw new PreviewInteractionException("PREVIEW_NODE_UNAVAILABLE", "The control is not on the active screen or tab.");
        if (requireEnabled && (node.ToggleOwner is { Enabled: false } || node.TogglePart is { Enabled: false } ||
            node.TextInputOwner is { Enabled: false } || node.TextInputPart is { Enabled: false } ||
            node.RangeOwner is { Kind: "Slider", Enabled: false } || node.RangePart is { Enabled: false } ||
            node.DisclosureOwner is { Enabled: false } ||
            node.Properties.GetValueOrDefault("enabled") is NodeBooleanValue { Value: false } ||
            nodes.Values.Any(n => n.NumericPart is { } p && p.ControlId == id && !p.ControlEnabled)))
            throw new PreviewInteractionException("PREVIEW_CONTROL_DISABLED", "The control is disabled.");
        return node;
    }

    public NodeStructure RequireVisualPart(Guid id, string role)
    {
        var owner = RequireControl(id, false);
        if (owner.DisclosureOwner is null)
            throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "The owner is not a disclosure control.");
        return nodes.Values.Concat(templateNodes.Values).FirstOrDefault(n => n.DisclosureVisualPart is { } part &&
            part.ControlId == id && part.Role == role)
            ?? throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", $"Visual role '{role}' is not present.");
    }

    public bool HasDisclosurePart(Guid controlId, string role) =>
        nodes.Values.Concat(templateNodes.Values).Any(node => node.DisclosurePart is { } part &&
            part.ControlId == controlId && part.Role == role);

    public ControlPartStateOverride ResolveState(ControlPartStateOverride address, bool requireAvailability = true)
    {
        if (!address.TryFlags(out var flags))
            throw new PreviewInteractionException("INVALID_PART_STATE", "Only Default, Hover, Pressed and Focused are supported.");
        var owner = RequireControl(address.NodeId, false);
        var kind = owner.DisclosureOwner?.Kind ?? owner.RangeOwner?.Kind ?? (owner.TextInputOwner is not null ? "TextInput" : owner.ToggleOwner?.Kind ?? (owner.NumericTemplateOwner ? "NumericInput" : owner.TabControl is not null ? "TabControl" : owner.Kind));
        var contract = ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == kind);
        var role = address.Role ?? contract?.PrimaryVisualRole;
        if (role is null)
        {
            var roles = contract is null ? "none" : string.Join(", ", contract.Parts.Where(p => p.IsFunctional).Select(p => p.Name));
            throw new PreviewInteractionException("CONTROL_ROLE_REQUIRED", $"Specify a functional role. Available roles: {roles}.");
        }
        if (contract?.Parts.Any(p => p.Name == role && p.IsFunctional && (address.PartKey is null || p.IsDynamic)) != true)
            throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", $"The control does not support role '{role}'.");
        // Hover cannot step the value. At a numeric boundary the arrow stays Disabled.
        var ignoreBoundaryHover = flags == ControlVisualState.Hover;
        var part = RequirePart(address.NodeId, role, address.TabId, requireAvailability && flags != ControlVisualState.Default,
            address.PartKey, allowNumericBoundary: ignoreBoundaryHover);
        if (ignoreBoundaryHover && IsNumericBoundary(part)) flags = ControlVisualState.Default;
        return address with { Role = role, State = flags.ToString(), TabId = part.TabHeader?.TabId };
    }

    public NodeStructure RequirePart(Guid id, string role, Guid? tabId = null, bool requireAvailable = true, string? partKey = null)
        => RequirePart(id, role, tabId, requireAvailable, partKey, allowNumericBoundary: false);

    private NodeStructure RequirePart(Guid id, string role, Guid? tabId, bool requireAvailable, string? partKey, bool allowNumericBoundary)
    {
        var owner = RequireControl(id, requireAvailable);
        NodeStructure? part;
        if (role == "ClickSurface")
        {
            if (tabId is not null)
                throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "ClickSurface does not accept tabId.");
            part = owner.Kind == "Button" ? owner :
                nodes.Values.FirstOrDefault(n => n.TogglePart is { } p && p.ControlId == id);
            if (part is null)
                throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "The requested ClickSurface is not present.");
        }
        else if (role == "SliderSurface")
        {
            if (tabId is not null) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Only Header accepts tabId.");
            part = nodes.Values.FirstOrDefault(n => n.RangePart is { } p && p.ControlId == id);
            if (part is null) throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "SliderSurface is not present.");
        }
        else if (owner.DisclosureOwner is null && role is ("InputEditor" or "ClearButton"))
        {
            if (tabId is not null) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Only Header accepts tabId.");
            part = nodes.Values.FirstOrDefault(n => n.TextInputPart is { } p && p.ControlId == id && p.Role == role);
            if (part is null) throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "The requested text input role is not present.");
        }
        else if (owner.DisclosureOwner is not null)
        {
            if (tabId is not null)
                throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Disclosure controls do not accept tabId.");
            part = nodes.Values.FirstOrDefault(n => n.DisclosurePart is { } p && p.ControlId == id &&
                p.Role == role && (partKey is null ? p.Key is null : p.Key == partKey));
            if (part is null)
                throw new PreviewInteractionException(partKey is null ? "CONTROL_ROLE_NOT_FOUND" : "DYNAMIC_PART_NOT_FOUND",
                    partKey is null ? $"The requested functional role '{role}' is not present." : $"The dynamic item '{partKey}' is not present for role '{role}'.");
        }
        else if (role == "Header")
        {
            if (owner.TabControl is null)
                throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "This control has no Header role.");
            if (tabId is not Guid tab) throw new PreviewInteractionException("TAB_ID_REQUIRED", "Header requires a tab ID.");
            var resolved = session?.ResolveTabId(id, tab) ?? tabAliases?.GetValueOrDefault((id, tab)) ?? tab;
            if (resolved == Guid.Empty) resolved = tab;
            part = nodes.Values.FirstOrDefault(n => n.TabHeader is { } h && h.ControlId == id && h.TabId == resolved);
            if (part is null)
                throw new PreviewInteractionException("TAB_NOT_FOUND", "The requested tab header is not present.");
        }
        else
        {
            if (tabId is not null) throw new PreviewInteractionException("UNSUPPORTED_PREVIEW_ACTION", "Only Header accepts tabId.");
            part = nodes.Values.FirstOrDefault(n => n.NumericPart is { } p && p.ControlId == id && p.Role == role);
            if (part is null)
                throw new PreviewInteractionException("CONTROL_ROLE_NOT_FOUND", "The requested functional role is not present.");
        }
        if (requireAvailable && !(allowNumericBoundary && IsNumericBoundary(part))) RequireAvailable(part);
        return part;
    }

    private static bool IsNumericBoundary(NodeStructure part) =>
        part.NumericPart is { Enabled: false, ControlEnabled: true, Role: "Increment" or "Decrement" };

    public static void RequireAvailable(NodeStructure part)
    {
        if (part.TogglePart is { Enabled: false } || part.TextInputPart is { Enabled: false } ||
            part.RangePart is { Enabled: false } || part.DisclosurePart is { Enabled: false })
            throw new PreviewInteractionException("PREVIEW_CONTROL_DISABLED", "The control is disabled.");
        if (part.NumericPart is { Enabled: false } p)
        {
            if (!p.ControlEnabled) throw new PreviewInteractionException("PREVIEW_CONTROL_DISABLED", "The control is disabled.");
            if (IsNumericBoundary(part))
                throw new PreviewInteractionException("NUMERIC_RANGE_LIMIT", "No further valid step is available in this direction.");
            throw new PreviewInteractionException("PREVIEW_PART_DISABLED", "The functional part is disabled.");
        }
        if (part.TabHeader is { Enabled: false })
            throw new PreviewInteractionException("PREVIEW_PART_DISABLED", "The tab is disabled.");
    }

    public void RequireLegacyAction(Guid id, PreviewEvent @event, Guid? tabId = null)
    {
        var node = RequireControl(id);
        if ((node.RangeOwner?.Kind == "Slider" || node.RangePart is not null) && @event == PreviewEvent.Change)
            RequirePart(id, "SliderSurface");
        if ((node.TextInputOwner is not null || node.TextInputPart is not null) && @event is PreviewEvent.Change or PreviewEvent.Submit)
            RequirePart(id, "InputEditor");
        if (node.NumericTemplateOwner && @event is PreviewEvent.Change or PreviewEvent.Submit)
            RequirePart(id, "ValueEditor");
        if (node.TabControl is not null && @event == PreviewEvent.Change)
            RequirePart(id, "Header", tabId);
    }
}
