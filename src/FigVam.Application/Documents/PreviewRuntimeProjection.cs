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
    private readonly PreviewSession? session;
    private readonly IReadOnlyDictionary<(Guid ControlId, Guid SourceTabId), Guid>? tabAliases;

    private PreviewRuntimeProjection(Dictionary<Guid, NodeStructure> nodes, PreviewSession? session,
        IReadOnlyDictionary<(Guid ControlId, Guid SourceTabId), Guid>? tabAliases,
        Dictionary<Guid, NodeStructure>? templateNodes = null)
        => (this.nodes, this.session, this.tabAliases, this.templateNodes) =
            (nodes, session, tabAliases, templateNodes ?? []);

    public IEnumerable<NodeStructure> Nodes => nodes.Values;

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
        IReadOnlyList<ControlPartStateOverride>? partStates = null, bool includeLayoutProperties = false)
    {
        if (requested.Count == 0) return [];
        var scoped = session.ForSurface(surfaceId);
        var owner = scoped.RuntimeSurfaceId.GetValueOrDefault();
        var screenId = owner == Guid.Empty ? scoped.Selection.ScreenId : scoped.OverlayInstances.Single(o => o.Id == owner).ScreenId;
        var projection = ProjectScreen(document, profile, scoped, screenId, ControlPartStateOverride.ForSurface(partStates, owner));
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
            var sourceId = scoped.SourceNodeId(node.Id);
            var source = sources.GetValueOrDefault(sourceId);
            var kind = source?.Kind ?? node.Kind;
            var properties = new Dictionary<string, object?>
            {
                ["nodeId"] = sourceId, ["occurrenceId"] = node.Id, ["kind"] = kind,
                ["name"] = source?.Name ?? node.Name, ["visible"] = visible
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
            result.Add(properties);
        }
        return result;
    }

    public static PreviewRuntimeProjection Create(DocumentStructure document, INodeProfile profile, PreviewSession session,
        IReadOnlyList<ControlPartStateOverride>? partStates = null)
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
                ControlPartStateOverride.ForSurface(partStates, surfaceId));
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
        PreviewSession session, Guid screenId, IReadOnlyList<ControlPartStateOverride>? partStates)
    {
        var selection = session.Selection;
        var screen = document.Screens.Single(s => s.Id == screenId);
        var variant = session.RuntimeSurfaceId == Guid.Empty ? screen.Variants.FirstOrDefault(v => v.Id == selection.VariantId) : null;
        var diagnostics = new List<LayoutDiagnostic>();
        document = session.EffectiveDocument(document);
        var effective = ScreenLayoutPreview.Project(document, screen, variant, selection.DatasetId, profile, [], diagnostics, selection.Theme);
        var projected = PreviewTreeProjection.Expand(effective, screenId, profile, selection.DatasetId, selection.Theme,
            diagnostics, session.TabSelections(), numericValues: session.NumericValues(), semanticPartStates: partStates,
            toggleValues: session.ToggleValues(), textValues: session.TextInputValues(),
            disclosureStates: session.DisclosureStates, disclosureValues: session.Values, previewToday: session.PreviewToday,
            applyBehavior: session.HasBehaviorBindings ? (node, id) => session.ApplyBehaviorProperties(node, id, profile) : null,
            collectionView: (id, view) => session.ResolveCollectionView(session.RuntimeSurfaceId ?? Guid.Empty, id, view),
            collectionVariable: id => session.VariableValues[id],
            groupExpanded: (id, key) => session.IsGroupExpanded(session.RuntimeSurfaceId ?? Guid.Empty, id, key));
        if (diagnostics.Any(d => d.Code == "PREVIEW_EXPANSION_LIMIT"))
            throw new PreviewInteractionException("PREVIEW_EXPANSION_LIMIT", "The active screen exceeds preview expansion limits.");
        return FromProjected(projected, screenId, session);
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
        var part = RequirePart(address.NodeId, role, address.TabId, requireAvailability && flags != ControlVisualState.Default, address.PartKey);
        return address with { Role = role, State = flags.ToString(), TabId = part.TabHeader?.TabId };
    }

    public NodeStructure RequirePart(Guid id, string role, Guid? tabId = null, bool requireAvailable = true, string? partKey = null)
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
        if (requireAvailable) RequireAvailable(part);
        return part;
    }

    public static void RequireAvailable(NodeStructure part)
    {
        if (part.TogglePart is { Enabled: false } || part.TextInputPart is { Enabled: false } ||
            part.RangePart is { Enabled: false } || part.DisclosurePart is { Enabled: false })
            throw new PreviewInteractionException("PREVIEW_CONTROL_DISABLED", "The control is disabled.");
        if (part.NumericPart is { Enabled: false } p)
        {
            if (!p.ControlEnabled) throw new PreviewInteractionException("PREVIEW_CONTROL_DISABLED", "The control is disabled.");
            if (p.Role is "Increment" or "Decrement")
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
