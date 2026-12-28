using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FigVam.Server.Mcp;

// Model-facing outline of the exact registered JSON Schema. Validation still uses
// the typed command and SDK contracts. Large/recursive subtrees and top-level
// alternative requirements on shared object properties are simplified for clients.
internal static class McpSchemaProjection
{
    internal const int LargeSchemaBytes = 6000;
    internal const int LargePropertyBytes = 3500;
    internal static int Bytes(JsonNode node) => Encoding.UTF8.GetByteCount(node.ToJsonString());

    internal static JsonObject CompactInput(JsonObject exact, string hint)
    {
        var result = (JsonObject)exact.DeepClone();
        if (exact["properties"] is not JsonObject source) return result;
        // A tool with common object properties must not advertise root oneOf branches:
        // clients can flatten the branches and discard shared properties (including the
        // document target and MIME type). Preserve the full contract on explicit discovery.
        if (result["oneOf"] is JsonArray alternatives && alternatives.All(branch =>
            branch is JsonObject alternative && alternative["properties"] is JsonObject fields &&
            fields.All(field => source.ContainsKey(field.Key))))
            result.Remove("oneOf");
        // responseFormat is the same optional enum/default for every tool. Its
        // explanation remains in full discovery; repeating it in every compact
        // schema wastes catalogue space without changing the usable contract.
        if (result["properties"]?["responseFormat"] is JsonObject responseFormat)
            responseFormat.Remove("description");
        if (Bytes(exact) <= LargeSchemaBytes) return result;
        var properties = result["properties"]!.AsObject();
        foreach (var (name, value) in source)
        {
            if (value is null || Bytes(value) <= LargePropertyBytes && !value.ToJsonString().Contains("\"$ref\"", StringComparison.Ordinal)) continue;
            var schema = Brief(value, exact, 2);
            schema["description"] = string.Join(" ", new[] { value["description"]?.GetValue<string>(), hint }.Where(s => !string.IsNullOrEmpty(s)));
            properties[name] = schema;
        }
        return result;
    }

    internal static JsonObject Outline(JsonObject exact, string hint)
    {
        if (Bytes(exact) <= LargePropertyBytes) return (JsonObject)exact.DeepClone();
        var brief = Brief(exact, exact, 2);
        brief["description"] = hint;
        return brief;
    }

    private static JsonObject Brief(JsonNode node, JsonObject root, int depth)
    {
        if (node is not JsonObject source) return new();
        if (source["$ref"]?.GetValue<string>() is { } reference)
        {
            // Resolve local JSON pointers only, with bounded traversal; never read external schemas.
            if (depth < 0 || !reference.StartsWith("#/", StringComparison.Ordinal)) return new();
            JsonNode? resolved = root;
            foreach (var segment in reference[2..].Split('/'))
            {
                var key = segment.Replace("~1", "/").Replace("~0", "~");
                resolved = resolved is JsonArray array && int.TryParse(key, out var index) && index >= 0 && index < array.Count
                    ? array[index] : resolved is JsonObject obj ? obj[key] : null;
                if (resolved is null) break;
            }
            return resolved is null ? new() : Brief(resolved, root, depth - 1);
        }
        var result = new JsonObject();
        foreach (var name in new[] { "type", "format", "enum", "const", "minimum", "maximum", "minLength", "maxLength", "minItems", "maxItems", "default" })
            if (source.TryGetPropertyValue(name, out var value)) result[name] = value?.DeepClone();

        // Discover the actual common discriminator from generated union branches.
        var alternatives = source["anyOf"] as JsonArray ?? source["oneOf"] as JsonArray;
        if (alternatives is { Count: > 1 })
        {
            var branches = alternatives.OfType<JsonObject>().ToArray();
            if (branches.Length == alternatives.Count && branches[0]["properties"] is JsonObject first)
            {
                foreach (var (name, candidate) in first)
                {
                    if (candidate is not JsonObject { } candidateSchema || candidateSchema["const"] is null) continue;
                    if (!branches.All(branch => branch["properties"] is JsonObject fields && fields[name] is JsonObject f && f["const"] is not null)) continue;
                    result["type"] ??= JsonValue.Create("object");
                    result["properties"] = new JsonObject { [name] = new JsonObject
                    {
                        ["enum"] = new JsonArray(branches.Select(b => b["properties"]![name]!["const"]!.DeepClone()).ToArray())
                    }};
                    result["required"] = new JsonArray(name);
                    return result;
                }
            }
            if (depth > 0) result["anyOf"] = new JsonArray(alternatives.Select(a => a is null ? new JsonObject() : Brief(a, root, depth - 1)).ToArray());
        }
        if (depth >= 0 && source["properties"] is JsonObject fieldsSource && fieldsSource.Count > 0)
        {
            var fields = new JsonObject();
            foreach (var (name, value) in fieldsSource)
                if (value is not null)
                    fields[name] = depth > 0 ? Brief(value, root, depth - 1) :
                        value is JsonObject obj && obj["type"] is { } type ? new JsonObject { ["type"] = type.DeepClone() } : new JsonObject();
            result["properties"] = fields;
            if (source["required"] is { } required) result["required"] = required.DeepClone();
            if (source["additionalProperties"] is JsonValue scalar) result["additionalProperties"] = scalar.DeepClone();
        }
        if (depth >= 0 && source["items"] is { } items) result["items"] = Brief(items, root, depth - 1);
        if (depth > 0 && source["additionalProperties"] is JsonObject values)
            result["additionalProperties"] = Brief(values, root, depth - 1);
        return result;
    }
}
