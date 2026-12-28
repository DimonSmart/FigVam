using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;

namespace FigVam.Server.Mcp;

// A deliberately small textual representation for tool callers. This is not
// SVG markup and is never passed to a DOM or stored as an executable string.
internal static class McpPathData
{
    public const int MaxLength = 32768;
    public const string Hint = "Use one absolute path in coordinates normalized to the node bounding box (x/y/width/height are separate screen placement properties), anchors in [0,1], controls in [-8,9]. M x y = first anchor; L x y = straight to next anchor; C x1 y1 x2 y2 x y = cubic (first two pairs are control points, last pair is next anchor); Z = close to first anchor. Open paths must not use Z. During edit keep all unrequested coordinates and commands unchanged. Example: M 0 1 L 0.3 1 C 0.5 0 0.7 0 1 1. Each segment must include its command. For a curved closing segment, use C ending at the starting point before Z.";
    public const string CreateDescription = "Create one editable Path. Supply pathData as an absolute normalized M/L/C/Z string. x/y/width/height place its bounding box in screen units. M x y = first anchor; L x y = line; C x1 y1 x2 y2 x y = cubic (two control pairs, then next anchor); Z = close. Open paths must not use Z.";
    public const string SetDescription = "Replace the whole geometry of an existing Path, keeping its position and appearance. Read pathData with get_node. Use absolute normalized M/L/C/Z; C has two control pairs then the next anchor. Keep all unrequested coordinates and commands unchanged.";
    private static readonly Regex Token = new(@"[MLCZ]|[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static NodePathValue Parse(JsonElement input, NodePathValue? previous = null)
    {
        McpContractException Invalid(string reason) => new("INVALID_PROPERTY_VALUE", reason + " " + Hint, "pathData");
        if (input.ValueKind != JsonValueKind.String || input.GetString() is not { Length: > 0 and <= MaxLength } text)
            throw Invalid("pathData must be a nonempty string of at most 32768 characters.");
        var tokens = new List<string>();
        var offset = 0;
        foreach (Match match in Token.Matches(text))
        {
            var gap = text.AsSpan(offset, match.Index - offset);
            foreach (var ch in gap) if (!char.IsWhiteSpace(ch) && ch != ',') throw Invalid("Unsupported path syntax.");
            // No implicit multiple numeric tokens joined together; commands can
            // adjoin their coordinates (M0 0), just like SVG path notation.
            if (gap.Length == 0 && tokens.Count > 0 && IsNumber(tokens[^1]) && IsNumber(match.Value))
                throw Invalid("Separate numeric coordinates with whitespace or commas.");
            tokens.Add(match.Value); offset = match.Index + match.Length;
        }
        foreach (var ch in text.AsSpan(offset)) if (!char.IsWhiteSpace(ch)) throw Invalid("Unexpected trailing path text.");
        if (tokens.Count == 0 || tokens[0] != "M") throw Invalid("Path must start with M.");
        var index = 1;
        double Number()
        {
            if (index >= tokens.Count || !double.TryParse(tokens[index++], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                throw Invalid("Expected a finite coordinate.");
            return value == 0 ? 0 : value;
        }
        PathPoint Point() => new(Number(), Number());
        var start = Point();
        var points = new List<PathAnchor> { new(start.X, start.Y) };
        var closed = false;
        while (index < tokens.Count)
        {
            var command = tokens[index++];
            if (command == "Z")
            {
                if (index != tokens.Count) throw Invalid("Z must be the final command.");
                closed = true; break;
            }
            PathPoint? outgoing = null, incoming = null;
            if (command == "C") { outgoing = Point(); incoming = Point(); }
            else if (command != "L") throw Invalid("Only explicit L and C segments may follow M.");
            var end = Point(); var current = points[^1];
            if (outgoing is not null && outgoing != new PathPoint(current.X, current.Y)) points[^1] = current with { Outgoing = outgoing };
            if (incoming == end) incoming = null;
            if (end == start && index < tokens.Count && tokens[index] == "Z")
                points[0] = points[0] with { Incoming = incoming };
            else
                points.Add(new(end.X, end.Y, incoming));
            if (points.Count > NodePathValue.MaxPoints) throw Invalid("Path has too many anchors.");
        }
        var converted = points.Select(p => p with { Smooth = Aligned(p) }).ToArray();
        if (previous?.Points.Count == converted.Length && previous.Closed == closed)
            for (var i = 0; i < converted.Length; i++)
            {
                var old = previous.Points[i];
                var comparable = converted[i] with { Smooth = false,
                    Incoming = !closed && i == 0 ? old.Incoming : converted[i].Incoming,
                    Outgoing = !closed && i == converted.Length - 1 ? old.Outgoing : converted[i].Outgoing };
                if (comparable == old with { Smooth = false }) converted[i] = old;
            }
        var result = new NodePathValue(closed, converted);
        if (!result.IsValid()) throw Invalid("Invalid anchor count or coordinate range.");
        return result;
    }

    private static bool IsNumber(string token) => token is not ("M" or "L" or "C" or "Z");
    private static bool Aligned(PathAnchor p)
    {
        if (p.Incoming is not { } a || p.Outgoing is not { } b) return false;
        var ax = a.X - p.X; var ay = a.Y - p.Y;
        var bx = b.X - p.X; var by = b.Y - p.Y;
        var product = Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
        return product > 1e-12 && Math.Abs(ax * by - ay * bx) <= 1e-7 * product && ax * bx + ay * by < 0;
    }

    internal static string Format(NodePathValue path)
    {
        static string P(double x, double y) => x.ToString("R", CultureInfo.InvariantCulture) + " " + y.ToString("R", CultureInfo.InvariantCulture);
        var points = path.Points;
        var result = new StringBuilder("M ").Append(P(points[0].X, points[0].Y));
        for (var i = 0; i < points.Count - (path.Closed ? 0 : 1); i++)
        {
            var a = points[i]; var b = points[(i + 1) % points.Count];
            if (a.Outgoing is null && b.Incoming is null)
            {
                if (path.Closed && i == points.Count - 1) break;
                result.Append(" L ").Append(P(b.X, b.Y));
            }
            else
            {
                var c = a.Outgoing ?? new(a.X, a.Y); var d = b.Incoming ?? new(b.X, b.Y);
                result.Append(" C ").Append(P(c.X, c.Y)).Append(' ').Append(P(d.X, d.Y)).Append(' ').Append(P(b.X, b.Y));
            }
        }
        if (path.Closed) result.Append(" Z");
        return result.ToString();
    }

    internal static JsonNode? Project(StructureResponse response, JsonSerializerOptions options)
    {
        static bool HasPath(StructureItem item) => item.Properties?.Values.Any(v => v is NodePathValue) == true ||
            item.ResolvedProperties?.Values.Any(v => v is NodePathValue) == true || item.Children?.Any(HasPath) == true;
        if (!response.Items.Any(HasPath)) return null;
        var json = JsonSerializer.SerializeToNode(response, options)!;
        void Visit(StructureItem item, JsonNode target)
        {
            void Replace(IReadOnlyDictionary<string, NodePropertyValue>? properties, string name)
            {
                if (properties is null || target[name] is not JsonObject fields) return;
                foreach (var (key, value) in properties)
                    if (value is NodePathValue path) fields[key] = Format(path);
            }
            Replace(item.Properties, "properties"); Replace(item.ResolvedProperties, "resolvedProperties");
            if (item.Children is { } children && target["children"] is JsonArray array)
                for (var i = 0; i < children.Count; i++) Visit(children[i], array[i]!);
        }
        var items = json["items"]!.AsArray();
        for (var i = 0; i < response.Items.Count; i++) Visit(response.Items[i], items[i]!);
        return json;
    }
}
