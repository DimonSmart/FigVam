using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record PlaygroundContextField(string Name, NodePropertyValue? Value, NodePropertyDefinition Definition, bool ReadOnly);
public sealed record PlaygroundTabItem(string Title, bool Enabled);
public sealed record PlaygroundTabSettings(IReadOnlyList<PlaygroundTabItem> Items, TabHeaderPlacement Placement, int? SelectedIndex);
public sealed record PlaygroundControlContext(string Kind, IReadOnlyList<PlaygroundContextField> Fields, PlaygroundTabSettings? Tabs);
public sealed record PlaygroundDatasetChoice(Guid Id, string Name);

internal static class ComponentPlaygroundContext
{
    internal sealed record Result(string Code, DocumentStructure? Document = null, PlaygroundControlContext? Context = null);

    // Derived fields (CanIncrement, Selected, Expanded, etc.) are not writable.
    // Expose only actual scalar owner properties from the existing profile.
    private static IReadOnlySet<string> Fields(string kind, ControlTemplateContract contract)
    {
        var names = contract.Context.Keys.Select(name => char.ToLowerInvariant(name[0]) + name[1..]).ToHashSet(StringComparer.Ordinal);
        foreach (var name in new[] { "canIncrement", "canDecrement", "displayValue", "hasValue", "normalizedValue", "expanded", "activeKey", "selected", "index", "id", "title", "isPassword" })
            names.Remove(name);
        names.UnionWith(kind switch
        {
            "TextInput" => new[] { "inputType" },
            "Select" => new[] { "options", "allowEmpty" },
            "ComboBox" => new[] { "options", "allowCustom" },
            "DatePicker" => new[] { "minimumDate", "maximumDate", "weekStartsOn", "dateFormat" },
            "TimePicker" => new[] { "minimumTime", "maximumTime", "minuteStep", "hourCycle" },
            "ColorPicker" => new[] { "showAlpha", "swatches" },
            _ => Array.Empty<string>()
        });
        return names;
    }

    internal static Result Apply(DocumentStructure document, Guid anchorId, ComponentPlaygroundStart configuration, INodeProfile profile)
    {
        var owner = document.Nodes.Single(n => n.Id == anchorId);
        var contract = ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == owner.Kind);
        if (contract is null) return new("INVALID_PLAYGROUND_CONTEXT");
        var names = Fields(owner.Kind, contract);
        var fields = configuration.ControlContext ?? new Dictionary<string, NodePropertyValue>();
        var isPassword = owner.Kind == "TextInput" && (owner.Properties.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" } ||
            fields.GetValueOrDefault("inputType") is NodeEnumValue { Value: "Password" });
        var properties = owner.Properties;
        foreach (var (name, value) in fields)
        {
            var definition = profile.GetProperty(owner.Kind, name);
            if (!names.Contains(name) || definition is null || owner.DataBindings.ContainsKey(name) || owner.PrototypeBindings.ContainsKey(name) ||
                isPassword && name == "value") return new("INVALID_PLAYGROUND_CONTEXT");
            // Do not bypass the ordinary profile's property type and range checks;
            // DocumentStructureValidator validates the resulting complete owner.
            if (definition.Type switch
            {
                NodePropertyType.String => value is not NodeStringValue,
                NodePropertyType.Number => value is not NodeNumberValue,
                NodePropertyType.Boolean => value is not NodeBooleanValue,
                NodePropertyType.Enum => value is not NodeEnumValue,
                _ => true
            }) return new("INVALID_PLAYGROUND_CONTEXT");
            properties = properties.SetItem(name, value);
        }
        owner = owner with { Properties = properties };
        if (isPassword) owner = owner with
        {
            Properties = owner.Properties.SetItem("value", new NodeStringValue("")),
            DataBindings = owner.DataBindings.Remove("value"), PrototypeBindings = owner.PrototypeBindings.Remove("value")
        };

        if (configuration.Tabs is { } settings)
        {
            if (owner.TabControl is not { } authored ||
                configuration.SourceControlId is not null && settings.Items.Count != authored.Tabs.Count ||
                configuration.TemplateRole == "IndividualHeader" && configuration.SourceControlId is null && settings.Items.Count < 2 ||
                settings.SelectedIndex is int index && (index < 0 || index >= settings.Items.Count || !settings.Items[index].Enabled) ||
                settings.SelectedIndex is null && settings.Items.Any(t => t.Enabled))
                return new("INVALID_PLAYGROUND_CONTEXT");
            // A definition-only demonstration owns all generated tab content.
            // Retain original temporary IDs and assignments; additional tabs
            // use deterministic IDs. Existing controls keep their authored count.
            var removed = new HashSet<Guid>();
            var byId = document.Nodes.ToDictionary(n => n.Id);
            void RemoveDemoContent(Guid id)
            {
                if (!removed.Add(id)) return;
                foreach (var child in byId[id].ChildIds) RemoveDemoContent(child);
            }
            foreach (var tab in authored.Tabs.Skip(settings.Items.Count))
                RemoveDemoContent(tab.ContentNodeId);
            var added = new List<NodeStructure>();
            var items = settings.Items.Select((item, i) =>
            {
                if (i < authored.Tabs.Count)
                    return authored.Tabs[i] with { Title = item.Title, Enabled = item.Enabled };
                var id = ComponentPlaygroundInstance.TemporaryId(anchorId, $"demo-tab-{i}");
                added.Add(new NodeStructure(id, "Frame", []) { Name = item.Title });
                return new TabItem(id, item.Title) { Enabled = item.Enabled,
                    HeaderParameters = configuration.TemplateRole == "IndividualHeader" ? null : configuration.Overrides };
            }).ToArray();
            if (removed.Count > 0 || added.Count > 0)
                document = document with { Nodes = document.Nodes.Where(n => !removed.Contains(n.Id)).Concat(added).ToArray() };
            owner = owner with { ChildIds = items.Select(t => t.ContentNodeId).ToArray(), TabControl = authored with
            {
                Tabs = items, Placement = settings.Placement,
                DefaultTabId = settings.SelectedIndex is int selected ? items[selected].ContentNodeId : null
            } };
        }
        var context = new List<PlaygroundContextField>();
        foreach (var name in names.Order(StringComparer.Ordinal))
        {
            var definition = profile.GetProperty(owner.Kind, name);
            if (definition is null || definition.Type is not (NodePropertyType.String or NodePropertyType.Number or NodePropertyType.Boolean or NodePropertyType.Enum))
                continue;
            var value = owner.Properties.GetValueOrDefault(name) ?? definition.DefaultValue;
            var readOnly = owner.DataBindings.ContainsKey(name) || owner.PrototypeBindings.ContainsKey(name) ||
                isPassword && name == "value" || value is not (NodeStringValue or NodeNumberValue or NodeBooleanValue or NodeEnumValue);
            if (isPassword && name == "value") value = null;
            context.Add(new(name, value, definition, readOnly));
        }
        PlaygroundTabSettings? tabs = null;
        if (owner.TabControl is { } tabControl)
        {
            var selected = TabControlSelection.Initial(tabControl);
            tabs = new(tabControl.Tabs.Select(t => new PlaygroundTabItem(t.Title, t.Enabled)).ToArray(),
                tabControl.Placement, selected is Guid id ? Array.FindIndex(tabControl.Tabs.ToArray(), t => t.ContentNodeId == id) : null);
        }
        return new("OK", document with { Nodes = document.Nodes.Select(n => n.Id == anchorId ? owner : n).ToArray() },
            new(owner.Kind, context.ToArray(), tabs));
    }
}
