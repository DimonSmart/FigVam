using System.Text;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Mcp;

// A bounded read projection; the saved JSON fixture and editor contract remain unchanged.
internal static class McpDatasetFixtureProjection
{
    internal const int InlineBytes = 4096;
    internal const int DefaultLimit = 20;

    internal static CallToolResult Read(DatasetFixtureResponse fixture, string? path, int offset, int? limit, string[]? fields, bool full)
    {
        if (offset < 0 || limit is < 1 or > 100 || path?.Length > 4096 || fields is { Length: > 32 } ||
            fields?.Any(f => string.IsNullOrEmpty(f) || f.Length > 256) == true ||
            full && (path is not null || offset != 0 || limit.HasValue || fields is not null))
            return McpReadTools.Result("INVALID_QUERY", null, "Use a JSON pointer path and paginated rows/fields, or full=true alone.");
        if (full || (path is null && offset == 0 && limit is null && fields is null && Encoding.UTF8.GetByteCount(fixture.FixtureJson) <= InlineBytes))
            return McpReadTools.Result("OK", fixture);

        using var parsed = JsonDocument.Parse(fixture.FixtureJson, new JsonDocumentOptions { MaxDepth = DatasetValidator.MaxFixtureDepth });
        if (!TryResolve(parsed.RootElement, path ?? "", out var value))
            return McpReadTools.Result("DATASET_PATH_NOT_FOUND", null, "Supply a JSON pointer to a saved value, for example /products or /products/0.");
        var take = limit ?? DefaultLimit;
        var effectivePath = path ?? "";
        if (value.ValueKind == JsonValueKind.Array)
        {
            var total = value.GetArrayLength();
            var items = value.EnumerateArray().Skip(offset).Take(take).Select(row => Select(row, fields)).ToArray();
            return McpReadTools.Result("OK", new { fixture.DocumentId, fixture.Revision, fixture.DatasetId, path = effectivePath,
                type = "array", items, total, offset, limit = take, hasMore = (long)offset + take < total },
                requestedLimit: take, availableFilters: ["path", "offset", "limit", "fields"]);
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (fields is not null || path is not null && offset == 0 && limit is null &&
                Encoding.UTF8.GetByteCount(value.GetRawText()) <= InlineBytes)
                return McpReadTools.Result("OK", new { fixture.DocumentId, fixture.Revision, fixture.DatasetId, path = effectivePath, value = Select(value, fields) },
                    availableFilters: ["path", "fields"]);
            var members = value.EnumerateObject().ToArray();
            var properties = members.Skip(offset).Take(take).Select(p => new
            {
                name = p.Name, path = effectivePath + "/" + p.Name.Replace("~", "~0").Replace("/", "~1"),
                type = p.Value.ValueKind.ToString().ToLowerInvariant(),
                count = p.Value.ValueKind == JsonValueKind.Array ? (int?)p.Value.GetArrayLength() :
                    p.Value.ValueKind == JsonValueKind.Object ? p.Value.EnumerateObject().Count() : null
            }).ToArray();
            return McpReadTools.Result("OK", new { fixture.DocumentId, fixture.Revision, fixture.DatasetId, path = effectivePath,
                type = "object", properties, total = members.Length, offset, limit = take, hasMore = (long)offset + take < members.Length },
                requestedLimit: take, availableFilters: ["path", "offset", "limit", "fields"]);
        }
        if (offset != 0 || limit.HasValue || fields is not null)
            return McpReadTools.Result("INVALID_QUERY", null, "Paging and field selection require an array or object.");
        return McpReadTools.Result("OK", new { fixture.DocumentId, fixture.Revision, fixture.DatasetId, path = effectivePath, value });
    }

    private static object Select(JsonElement value, string[]? fields)
    {
        if (fields is null || value.ValueKind != JsonValueKind.Object) return value.Clone();
        var selected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in value.EnumerateObject())
            if (fields.Contains(p.Name, StringComparer.Ordinal)) selected[p.Name] = p.Value.Clone();
        return selected;
    }

    private static bool TryResolve(JsonElement root, string path, out JsonElement value)
    {
        value = root;
        if (path.Length == 0) return true;
        if (!path.StartsWith('/')) return false;
        foreach (var encoded in path[1..].Split('/'))
        {
            for (var i = 0; i < encoded.Length; i++)
                if (encoded[i] == '~' && (++i >= encoded.Length || encoded[i] is not ('0' or '1'))) return false;
            var key = encoded.Replace("~1", "/").Replace("~0", "~");
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var property)) value = property;
            else if (value.ValueKind == JsonValueKind.Array && int.TryParse(key, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var index) && index >= 0 && index < value.GetArrayLength() &&
                (index == 0 ? key == "0" : !key.StartsWith('0'))) value = value[index];
            else return false;
        }
        return true;
    }
}
