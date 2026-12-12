using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Mcp;

// A projection of the profile and wire contracts, never a second registry of control capabilities.
internal static class McpNodeSchemaDiscovery
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private const string Conventions = "JSON scalars: string/number/boolean. Enum: declared string; numericFontWeight also integer. Color: #RRGGBB[AA]. Tokens {tokenId:UUID}; styles {styleId:UUID}; assets {assetId:UUID}. compact: complex formats; full: exact input schemas.";

    private static JsonObject Metadata(NodeKindDefinition definition, IReadOnlyList<ControlTemplateContract>? templates,
        bool templateField = true, bool actionField = true, bool behaviorField = false)
    {
        var result = new JsonObject
        {
            ["kind"] = definition.Kind,
            ["semanticRole"] = definition.SemanticRole.ToString(),
            ["canContainChildren"] = definition.CanContainChildren,
            ["previewEvents"] = JsonSerializer.SerializeToNode(definition.PreviewEvents, Options),
            ["supportsDemoValue"] = definition.SupportsDemoValue
        };
        if (behaviorField)
            result["behaviorBindings"] = JsonSerializer.SerializeToNode(definition.Properties
                .Select(p => (p.Key, Type: DocumentBehaviorValidator.PropertyType(definition.Kind, p.Key, p.Value)))
                .Where(p => p.Type is not null).ToDictionary(p => p.Key, p => p.Type!.Value), Options);
        var template = templates?.FirstOrDefault(c => c.ControlKind == definition.Kind);
        if (template is null) return result;
        if (templateField)
        {
            var metadata = JsonSerializer.SerializeToNode(template, Options)!.AsObject();
            metadata["primaryVisualRole"] = template.PrimaryVisualRole;
            metadata["roleOptional"] = template.PrimaryVisualRole is not null;
            metadata["transientStates"] = JsonSerializer.SerializeToNode(template.Parts.Any(p => p.IsFunctional)
                ? new[] { "Default", "Hover", "Pressed", "Focused" } : Array.Empty<string>());
            metadata["actionContracts"] = JsonSerializer.SerializeToNode(template.Parts.Where(p => p.IsFunctional).ToDictionary(
                p => p.Name, p => ControlTemplateContracts.ActionContractsForRole(template, p.Name)), Options);
            if (template.Parts.Any(p => p.Name == "Header")) metadata["headerRequiresTabId"] = true;
            result["controlTemplate"] = metadata;
        }
        if (actionField)
            result["functionalActions"] = JsonSerializer.SerializeToNode(template.Parts.Where(p => p.IsFunctional).ToDictionary(
                part => part.Name, part => ControlTemplateContracts.ActionsForRole(template, part.Name)), Options);
        return result;
    }

    private static bool Complex(NodePropertyDefinition property) =>
        property.Type is NodePropertyType.Color or NodePropertyType.Shadow or NodePropertyType.LinearGradient;

    internal static JsonObject Legacy(NodeKindDefinition definition, IReadOnlyList<ControlTemplateContract>? templates,
        bool compact)
    {
        var result = Metadata(definition, templates);
        var properties = JsonSerializer.SerializeToNode(definition.Properties, Options)!.AsObject();
        result["properties"] = properties;
        var formats = new JsonObject();
        foreach (var (name, property) in definition.Properties)
        {
            properties[name]!.AsObject().Remove("dataBindingExpectedTypes");
            if (!compact)
                properties[name]!.AsObject()["inputSchema"] = McpPropertyContracts.InputSchema(property);
            else if (Complex(property))
            {
                var key = property.Type.ToString();
                if (!formats.ContainsKey(key)) formats[key] = McpPropertyContracts.CompactLiteralSchema(property);
                properties[name]!.AsObject()["format"] = key;
            }
        }
        if (compact)
        {
            result["formats"] = formats;
            result["inputConventions"] = "Use JSON strings, numbers, booleans or declared enum strings; numericFontWeight also accepts an integer. Use {tokenId: UUID} for tokenType, {styleId: UUID} for styleType, {assetId: UUID} for Asset. TokenReference requires a token ID. Complex literal formats are defined in formats. Defaults use canonical typed values.";
        }
        return result;
    }

    internal static JsonObject Describe(IReadOnlyList<NodeKindDefinition> definitions,
        IReadOnlyList<ControlTemplateContract>? templates, string detail, string[]? fields,
        string[]? propertyNames, bool batch)
    {
        bool Include(string field) => fields is null || fields.Contains(field, StringComparer.Ordinal);
        bool Selected(string name) => propertyNames is null || propertyNames.Contains(name, StringComparer.Ordinal);

        var nodes = definitions.Select(d => Metadata(d, templates, Include("controlTemplate"), Include("functionalActions"), fields?.Contains("behaviorBindings", StringComparer.Ordinal) == true)).ToArray();
        var result = batch ? new JsonObject { ["nodes"] = new JsonArray(nodes) } : nodes[0];
        result["detail"] = detail;
        // Opt-in detailed binding discovery does not enlarge default summary responses.
        if (fields?.Contains("dataBindings", StringComparer.Ordinal) == true)
        {
            for (var i = 0; i < definitions.Count; i++)
            {
                nodes[i]["dataBindings"] = JsonSerializer.SerializeToNode(definitions[i].Properties
                    .Where(p => Selected(p.Key) && p.Value.DataBindingExpectedTypes.Count > 0)
                    .ToDictionary(p => p.Key, p => p.Value.DataBindingExpectedTypes), Options);
            }
            result["dataBindingConventions"] = NodeDataBindingEvaluator.ValueConventions;
        }
        if (!Include("properties")) return result;

        if (detail == "full")
        {
            for (var i = 0; i < definitions.Count; i++)
            {
                var properties = new JsonObject();
                foreach (var (name, property) in definitions[i].Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!Selected(name)) continue;
                    var metadata = JsonSerializer.SerializeToNode(property, Options)!.AsObject();
                    metadata.Remove("dataBindingExpectedTypes");
                    metadata["inputSchema"] = McpPropertyContracts.InputSchema(property);
                    if (property.DiscoveryHint is not null) metadata["hint"] = property.DiscoveryHint;
                    properties[name] = metadata;
                }
                nodes[i]["properties"] = properties;
            }
            return result;
        }

        // First combine equal definitions for a property across kinds. Then combine names
        // with equal definitions and identical kind membership. Each (kind, name) occurs once.
        var entries = definitions.SelectMany(d => d.Properties.Where(p => Selected(p.Key))
            .Select(p => new { d.Kind, Name = p.Key, Property = p.Value,
                Contract = Descriptor(p.Value).ToJsonString() })).ToArray();
        var byProperty = entries.GroupBy(e => (e.Name, e.Contract))
            .Select(g => new { g.Key.Name, g.Key.Contract,
                Kinds = string.Join("|", g.Select(e => e.Kind).Order(StringComparer.Ordinal)) });
        // A membership set is written once, even when it contains many different
        // property contracts. This also keeps common all-kind properties together.
        var groups = new JsonArray();
        foreach (var membershipGroup in byProperty.GroupBy(e => e.Kinds).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var descriptors = new JsonArray();
            foreach (var group in membershipGroup.GroupBy(e => e.Contract)
                .OrderBy(g => g.Min(e => e.Name), StringComparer.Ordinal))
            {
                var descriptor = JsonNode.Parse(group.Key)!.AsObject();
                descriptor["names"] = JsonSerializer.SerializeToNode(group.Select(e => e.Name).Order(StringComparer.Ordinal).ToArray());
                descriptors.Add(descriptor);
            }
            var membership = membershipGroup.Key.Split('|');
            var section = new JsonObject();
            if (membership.Length != definitions.Count) section["kinds"] = JsonSerializer.SerializeToNode(membership);
            section["properties"] = descriptors;
            groups.Add(section);
        }
        result["propertyGroups"] = groups;
        result["inputConventions"] = Conventions;
        if (detail == "compact")
        {
            // Different defaults must not split an otherwise identical property contract.
            // Publish defaults separately, with the same exact membership semantics.
            var defaultsByProperty = entries.Where(e => e.Property.DefaultValue is not null)
                .Select(e => new { e.Name, e.Kind, Value = CompactDefault(e.Property.DefaultValue!)!.ToJsonString() })
                .GroupBy(e => (e.Name, e.Value))
                .Select(g => new { g.Key.Name, g.Key.Value,
                    Kinds = string.Join("|", g.Select(e => e.Kind).Order(StringComparer.Ordinal)) });
            var defaultGroups = new JsonArray();
            foreach (var group in defaultsByProperty.GroupBy(e => e.Kinds).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var values = new JsonObject();
                foreach (var item in group.OrderBy(e => e.Name, StringComparer.Ordinal))
                    values[item.Name] = JsonNode.Parse(item.Value);
                var section = new JsonObject();
                var membership = group.Key.Split('|');
                if (membership.Length != definitions.Count) section["kinds"] = JsonSerializer.SerializeToNode(membership);
                section["values"] = values;
                defaultGroups.Add(section);
            }
            if (defaultGroups.Count > 0) result["defaultGroups"] = defaultGroups;
            var formats = new JsonObject();
            foreach (var entry in entries.Where(e => Complex(e.Property)).OrderBy(e => e.Property.Type))
            {
                var key = entry.Property.Type.ToString();
                if (!formats.ContainsKey(key)) formats[key] = McpPropertyContracts.CompactLiteralSchema(entry.Property);
            }
            if (formats.Count > 0) result["formats"] = formats;
        }
        return result;
    }

    private static JsonObject Descriptor(NodePropertyDefinition property)
    {
        var metadata = JsonSerializer.SerializeToNode(property, Options)!.AsObject();
        if (!property.Required) metadata.Remove("required");
        metadata.Remove("defaultValue");
        metadata.Remove("dataBindingExpectedTypes");
        if (property.DiscoveryHint is not null) metadata["hint"] = property.DiscoveryHint;
        return metadata;
    }

    private static JsonNode? CompactDefault(NodePropertyValue value) => value switch
    {
        NodeStringValue s => JsonValue.Create(s.Value),
        NodeNumberValue n => JsonValue.Create(n.Value),
        NodeBooleanValue b => JsonValue.Create(b.Value),
        NodeEnumValue e => JsonValue.Create(e.Value),
        NodeColorValue c => JsonValue.Create(c.Alpha == 255
            ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}"
            : $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}{c.Alpha:X2}"),
        NodeAssetValue a => JsonSerializer.SerializeToNode(new { a.AssetId }, Options),
        NodeTokenValue t => JsonSerializer.SerializeToNode(new { t.TokenId }, Options),
        NodeStyleValue s => JsonSerializer.SerializeToNode(new { s.StyleId }, Options),
        _ => JsonSerializer.SerializeToNode<NodePropertyValue>(value, Options)
    };
}
