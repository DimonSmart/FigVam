using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FigVam.Server.Mcp;

// Only explains a typed parser rejection. It does not introduce another
// validation gate or disclose raw argument values/serializer exception text.
internal static class McpBatchArgumentDiagnostics
{
    internal static McpContractException Describe(JsonElement input, JsonObject root, string? serializerPath)
    {
        var path = "arguments";
        var value = input;
        var schema = root;
        McpContractException Error(string expected, string actual) => new("INVALID_BATCH_ARGUMENTS",
            "Argument violates its declared contract.", McpPropertyDiagnostics.SafePath(path), expected, actual);

        // STJ paths use dot-separated members and indexed array elements.
        foreach (Match segment in Regex.Matches(serializerPath ?? "$", @"\.([^.\[\]]+)|\[(\d+)\]"))
        {
            schema = Select(root, schema, value);
            if (segment.Groups[1].Success)
            {
                var name = segment.Groups[1].Value;
                path += "." + name;
                var field = (schema["properties"] as JsonObject)?[name] as JsonObject
                    ?? schema["additionalProperties"] as JsonObject;
                if (field is null)
                    return Error("A declared property", "Unknown property");
                schema = field;
                value = value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var next)
                    ? next : default;
            }
            else
            {
                path += segment.Value;
                if (schema["items"] is not JsonObject item) break;
                schema = item;
                value = value.ValueKind == JsonValueKind.Array && int.TryParse(segment.Groups[2].Value, out var index)
                    && index >= 0 && index < value.GetArrayLength() ? value[index] : default;
            }
        }

        schema = Select(root, schema, value);
        if (value.ValueKind == JsonValueKind.Object && schema["required"] is JsonArray required &&
            schema["properties"] is JsonObject fields)
        {
            foreach (var field in required)
            {
                var name = field!.GetValue<string>();
                if (!value.TryGetProperty(name, out _))
                {
                    path += "." + name;
                    return Error(Expected(root, fields[name] as JsonObject ?? new()), "Missing");
                }
            }
        }
        var actual = value.ValueKind switch
        {
            JsonValueKind.Undefined => "Missing",
            JsonValueKind.True or JsonValueKind.False => "Boolean",
            JsonValueKind.String when schema["format"]?.ToString() == "uuid" && !value.TryGetGuid(out _) => "Invalid GUID format",
            JsonValueKind.String when schema["enum"] is JsonArray => "Unsupported enum value",
            _ => value.ValueKind.ToString()
        };
        return Error(Expected(root, schema), actual);
    }

    // Diagnose a standalone SDK binding failure using the same exact schema.
    // This is not a second validation gate: successful calls are never inspected.
    internal static McpContractException? ExplainStandalone(JsonElement arguments, JsonObject root)
    {
        var budget = 512;
        McpContractException? Find(JsonElement value, JsonObject schema, string path, int depth)
        {
            if (--budget < 0 || depth > 12) return null;
            schema = Dereference(root, schema);
            McpContractException Error(string expected, string actual) => new("INVALID_TOOL_ARGUMENTS",
                "Argument violates its declared contract.", McpPropertyDiagnostics.SafePath(path), expected, actual);
            if (value.ValueKind == JsonValueKind.Object && schema["required"] is JsonArray required)
                foreach (var member in required)
                {
                    var name = member!.GetValue<string>();
                    if (!value.TryGetProperty(name, out _))
                        return new("INVALID_TOOL_ARGUMENTS", "Required argument is missing.", McpPropertyDiagnostics.SafePath(path + "." + name),
                            Expected(root, (schema["properties"] as JsonObject)?[name] as JsonObject ?? new()), "Missing");
                }
            var selected = Select(root, schema, value);
            if (!ReferenceEquals(selected, schema)) return Find(value, selected, path, depth + 1);
            var actualType = value.ValueKind switch
            {
                JsonValueKind.Object => "object", JsonValueKind.Array => "array", JsonValueKind.String => "string",
                JsonValueKind.Number => "number", JsonValueKind.True or JsonValueKind.False => "boolean", JsonValueKind.Null => "null", _ => ""
            };
            var types = schema["type"] is JsonArray typeArray ? typeArray.Select(t => t?.ToString()).ToArray() :
                schema["type"] is JsonValue type ? new[] { type.ToString() } : Array.Empty<string?>();
            if (types.Length > 0 && !types.Contains(actualType) &&
                !(actualType == "number" && types.Contains("integer") && value.TryGetInt64(out _)))
                return Error(Expected(root, schema), value.ValueKind.ToString());
            if (value.ValueKind == JsonValueKind.String && schema["format"]?.ToString() == "uuid" && !value.TryGetGuid(out _))
                return Error("GUID", "Invalid GUID format");
            if (schema["enum"] is JsonArray names && !names.Any(n => JsonElement.DeepEquals(JsonSerializer.SerializeToElement(n), value)))
                return Error(Expected(root, schema), "Unsupported enum value");
            if (value.ValueKind == JsonValueKind.Object && schema["properties"] is JsonObject fields)
                foreach (var field in value.EnumerateObject())
                {
                    var name = McpPropertyDiagnostics.SafePath(path + "." + field.Name);
                    if (fields[field.Name] is JsonObject child)
                    {
                        if (Find(field.Value, child, name, depth + 1) is { } nested) return nested;
                    }
                    else if (schema["additionalProperties"] is JsonValue flag && flag.TryGetValue<bool>(out var allow) && !allow)
                        return new("INVALID_TOOL_ARGUMENTS", "Unknown argument.", name, "A declared property", "Unknown property");
                }
            if (value.ValueKind == JsonValueKind.Array && schema["items"] is JsonObject items)
            {
                var index = 0;
                foreach (var entry in value.EnumerateArray())
                {
                    if (budget <= 0) break;
                    if (Find(entry, items, path + "[" + index + "]", depth + 1) is { } nested) return nested;
                    index++;
                }
            }
            return null;
        }
        return Find(arguments, root, "arguments", 0);
    }

    private static JsonObject Dereference(JsonObject root, JsonObject schema)
    {
        if (schema["$ref"] is not JsonValue reference || !reference.TryGetValue<string>(out var pointer) ||
            !pointer.StartsWith("#/", StringComparison.Ordinal)) return schema;
        JsonNode? target = root;
        foreach (var part in pointer[2..].Split('/'))
        {
            var key = part.Replace("~1", "/").Replace("~0", "~");
            target = target switch
            {
                JsonObject obj => obj[key],
                JsonArray array when int.TryParse(key, out var index) && index >= 0 && index < array.Count => array[index],
                _ => null
            };
        }
        return target as JsonObject ?? schema;
    }

    private static JsonObject Select(JsonObject root, JsonObject schema, JsonElement value)
    {
        schema = Dereference(root, schema);
        if ((schema["anyOf"] ?? schema["oneOf"]) is not JsonArray alternatives) return schema;
        var choices = alternatives.OfType<JsonObject>().Select(s => Dereference(root, s)).ToArray();
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var tag in new[] { "type", "valueType", "expression" })
                if (value.TryGetProperty(tag, out var discriminator) && discriminator.ValueKind == JsonValueKind.String)
                {
                    var match = choices.FirstOrDefault(s =>
                        (s["properties"] as JsonObject)?[tag] is JsonObject field &&
                        (field["const"]?.ToString() == discriminator.GetString() ||
                         field["enum"] is JsonArray names && names.Any(n => n?.ToString() == discriminator.GetString())));
                    if (match is not null) return match;
                }
        }
        var type = value.ValueKind switch
        {
            JsonValueKind.Object => "object", JsonValueKind.Array => "array",
            JsonValueKind.String => "string", JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean", JsonValueKind.Null => "null", _ => ""
        };
        var matches = choices.Where(s => s["type"]?.ToString() == type ||
            type == "number" && s["type"]?.ToString() == "integer").ToArray();
        return matches.Length == 1 ? matches[0] : schema;
    }

    private static string Expected(JsonObject root, JsonObject schema, int depth = 0)
    {
        if (depth > 8) return "Declared value";
        schema = Dereference(root, schema);
        if (schema["format"]?.ToString() == "uuid") return "GUID";
        if (schema["enum"] is JsonArray names)
            return string.Join(", ", names.Select(n => n?.ToString() ?? "null"));
        if (schema["const"] is JsonValue constant) return constant.ToString();
        if ((schema["anyOf"] ?? schema["oneOf"]) is JsonArray alternatives)
            return string.Join(" or ", alternatives.OfType<JsonObject>().Select(s => Expected(root, s, depth + 1)).Distinct());
        if (schema["type"] is JsonArray types)
            return string.Join(" or ", types.Select(t => t?.ToString()));
        return schema["type"]?.ToString() switch
        {
            "integer" => "Integer", "number" => "Number", "string" => "String",
            "boolean" => "Boolean", "array" => "Array", "object" => "Object", "null" => "Null",
            _ => "Declared value"
        };
    }
}
