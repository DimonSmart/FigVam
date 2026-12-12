using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;

namespace FigVam.Application.Documents;

internal static class ComponentCreation
{
    internal static StructuralEditResult Apply(DocumentStructure document, INodeProfile profile, ComponentContractEdit edit)
    {
        StructuralEditResult Reject(string message) => new("INVALID_COMPONENT",
            Diagnostic: new("INVALID_COMPONENT", edit.DefinitionId, edit.NodeId, message));
        if (edit.DefinitionId == Guid.Empty || edit.NodeId is not Guid root || root == Guid.Empty ||
            string.IsNullOrWhiteSpace(edit.Name) || edit.Description is null)
            return Reject("A component name, root and identity are required.");
        if (document.ComponentDefinitions.Any(d => d.Id == edit.DefinitionId))
            return Reject("Component identity already exists.");
        if (edit.Action == "create-empty")
        {
            var width = edit.Width ?? 240;
            var height = edit.Height ?? 160;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 || width > 10000 || height > 10000)
                return Reject("Component dimensions must be positive and no greater than 10000.");
            Guid Stable(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(document.Id.ToString("D") + ":component-source:" + key)).AsSpan(0, 16));
            var page = Stable("page"); var screen = Stable("screen");
            if (!document.Pages.Any(p => p.Id == page))
                document = document with { Pages = [.. document.Pages, new PageStructure(page, []) { Name = "Components" }] };
            if (!document.Screens.Any(s => s.Id == screen))
                document = DocumentStructureEditor.AddScreen(document, page, screen, new(10000, 10000), "Component sources");
            if (!document.Pages.Any(p => p.Id == page && p.ScreenIds.Contains(screen)) ||
                document.Nodes.Any(n => n.Id == root))
                return Reject("Component source storage is unavailable or the root ID already exists.");
            document = DocumentStructureEditor.AddNode(document, screen, root, "Frame",
                ImmutableSortedDictionary<string, NodePropertyValue>.Empty
                    .Add("width", new NodeNumberValue(width)).Add("height", new NodeNumberValue(height)), edit.Name);
        }
        else
        {
            var ids = edit.NodeIds ?? [];
            if (ids.Length == 0 || ids.Distinct().Count() != ids.Length)
                return Reject("Select one or more distinct layers.");
            var nodes = document.Nodes.ToDictionary(n => n.Id);
            if (ids.Any(id => !nodes.ContainsKey(id))) return Reject("A selected layer no longer exists.");
            if (ids.Any(id => document.ComponentDefinitions.Any(d => d.RootNodeId == id) ||
                document.ComponentInstances.Any(i => i.NodeId == id)))
                return Reject("An existing component root or instance cannot become a new source.");
            if (ids.Length == 1)
            {
                if (root != ids[0]) return Reject("A single selected layer retains its identity.");
            }
            else
            {
                var set = ids.ToHashSet();
                var parents = document.Screens.Select(s => (s.Id, s.ChildIds))
                    .Concat(document.Nodes.Select(n => (n.Id, n.ChildIds))).ToArray();
                var owner = parents.FirstOrDefault(p => p.ChildIds.Contains(ids[0]));
                if (owner.ChildIds is null || !ids.All(owner.ChildIds.Contains)) return Reject("Selected layers must be siblings.");
                var ordered = owner.ChildIds.Where(set.Contains).ToArray();
                var first = owner.ChildIds.ToList().IndexOf(ordered[0]);
                if (!owner.ChildIds.Skip(first).Take(ids.Length).SequenceEqual(ordered))
                    return Reject("Select consecutive siblings to preserve paint order.");
                if (document.ComponentDefinitions.Any(d => d.Bindings.Any(b => set.Contains(b.NodeId) &&
                    b.Property is "x" or "y" or "width" or "height" or "positionMode" or "horizontalConstraint" or "verticalConstraint" or "widthMode" or "heightMode")))
                    return Reject("A selected layer has a geometry parameter binding.");
                if (ids.Any(id => nodes[id].DataBindings.Keys.Any(k => k is "x" or "y" or "width" or "height" or "positionMode") ||
                    nodes[id].Properties.Any(p => (p.Key is "x" or "y") && p.Value is NodeTokenValue)))
                    return Reject("A selected layer has dynamic placement.");
                if (nodes.TryGetValue(owner.Id, out var container) && container.Kind != "Group" &&
                    (container.Properties.GetValueOrDefault("layout") ?? profile.GetProperty(container.Kind, "layout")?.DefaultValue)
                        is NodeEnumValue { Value: not "Free" and not "Absolute" })
                    return Reject("Select layers in a free-layout container to preserve their layout.");
                var screenId = owner.Id;
                while (parents.FirstOrDefault(p => p.ChildIds.Contains(screenId)).ChildIds is not null)
                    screenId = parents.First(p => p.ChildIds.Contains(screenId)).Id;
                var screen = document.Screens.FirstOrDefault(s => s.Id == screenId);
                if (screen is null || screen.Variants.Count != 0)
                    return Reject("Grouping in a screen with variants requires explicit layout review.");
                var before = DocumentScreenLayout.Calculate(document, screenId, profile);
                var grouped = DocumentGroupEditing.Apply(document, profile, "group", root, ids, edit.Name);
                if (grouped.Document is not { } changed) return Reject("The selected layout cannot be grouped safely.");
                var after = DocumentScreenLayout.Calculate(changed, screenId, profile);
                if (!before.IsSuccess || !after.IsSuccess) return Reject("Unable to verify visual geometry.");
                var boxes = after.Boxes.ToDictionary(b => b.ObjectId);
                if (before.Boxes.Any(b => !boxes.TryGetValue(b.ObjectId, out var next) || next.Bounds != b.Bounds))
                    return Reject("Grouping would alter visual geometry.");
                document = changed;
            }
        }
        var result = document with { ComponentDefinitions = [.. document.ComponentDefinitions,
            new ComponentDefinition(edit.DefinitionId, edit.Name, edit.Description, root, [], [], [])] };
        if (DocumentStructureValidator.Validate(result, profile).FirstOrDefault() is { } error)
            return new("INVALID_COMPONENT", Diagnostic: error);
        return new("ACCEPTED", result);
    }
}
