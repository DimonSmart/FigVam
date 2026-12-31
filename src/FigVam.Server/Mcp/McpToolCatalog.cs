using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

// Uses the actual registered SDK tools, not a second hand-maintained tool
// catalog. The exact publication projection is shared with tools/list.
public sealed class McpToolCatalog
{
    private readonly Dictionary<string, Tool> exact;
    public McpToolCatalog(IEnumerable<McpServerTool> registered)
    {
        var tools = registered.Select(t => Clone(t.ProtocolTool)).ToArray();
        McpServiceRegistration.PrepareExactSchemas(tools);
        exact = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
    }

    internal static Tool Clone(Tool tool) => JsonSerializer.Deserialize<Tool>(JsonSerializer.SerializeToElement(tool))!;

    internal static JsonObject Compact(string name, JsonObject exact, bool batch = false)
        => McpSchemaProjection.CompactInput(exact, batch
            ? $"Nested values: get_command_schema(command={name}, detail=full)."
            : $"Nested values: get_tool_schema(name={name}, full=true). For actions/expressions use get_behavior_schema with a kind.");

    internal static void ApplyCompact(Tool tool)
    {
        tool.InputSchema = JsonSerializer.SerializeToElement(Compact(tool.Name, JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject()));
        tool.Description = CompactDescription(tool);
    }

    private static string? CompactDescription(Tool tool) =>
        tool.Name switch
        {
            "simulate_preview" => "Start a Preview with screenId and events, or continue with sessionId, sessionVersion, operationId and events (omit screenId). Summary is default; Changes reports changes, Inspection lists addressable controls/collections, Full is diagnostic. Use get_tool_schema(full=true) for runtime address and paging details.",
            "manage_preview_session" => "Inspect or manage an isolated Preview/Playground session. operation selects the action; sessionVersion and operationId guard changes. Use get_tool_schema(full=true) for operation-specific arguments.",
            "start_component_playground" => "Start an isolated component Playground at a document revision with optional variant, theme, viewport and overrides. Use get_tool_schema(full=true) for slots, control context and advanced options.",
            "render_screen" => "Render a screen or exact Preview session state as PNG. Optional viewportWidth selects responsive breakpoints; theme, revision and runtime overrides are also supported. Read-only; full input contract in get_tool_schema.",
            "compare_screen" => "Compare Preview to a same-size screenshot (externalAssetId or transient file/Base64). referenceSide External corrects Preview; Preview corrects screenshot. Returns motion, likely antialiasing and residuals; includeImage adds map. Read-only.",
            "get_screen_layout" => "Read computed bounds and diagnostics. Set viewportWidth for responsive breakpoints, variantId for a manual variant. Filter with nodeId, offset, limit; includeRenderNodes controls renderer details. A Preview session uses previewSessionId and previewSessionVersion; optionally select a surface. Full details: get_tool_schema(full=true).",
            _ => tool.Description
        };

    internal sealed record PublishedTool(string Name, string Description, bool ReadOnly);
    internal PublishedTool[] Describe() => exact.Values.Select(t => new PublishedTool(t.Name,
        CompactDescription(t) ?? "", t.Annotations?.ReadOnlyHint == true)).OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();

    internal Tool[] List() => exact.Values.OrderBy(t => t.Name, StringComparer.Ordinal).Select(Clone).ToArray();

    internal Tool? Get(string name, bool full)
    {
        if (!exact.TryGetValue(name, out var tool)) return null;
        var copy = Clone(tool);
        if (!full) ApplyCompact(copy);
        return copy;
    }
}

[McpServerToolType]
public sealed class McpToolDiscovery(McpToolCatalog catalog)
{
    [McpServerTool(Name = "get_tool_schema", ReadOnly = true), Description("Inspect a tool's compact input contract. full=true returns its exact nested JSON Schema. For behavior actions/expressions use get_behavior_schema by kind.")]
    public CallToolResult GetToolSchema(string name, bool full = false)
    {
        var tool = catalog.Get(name, full);
        return McpReadTools.Result(tool is null ? "TOOL_NOT_FOUND" : "OK", tool is null ? null : new
        {
            tool.Name, tool.Description, tool.InputSchema, tool.Annotations, detail = full ? "full" : "compact"
        });
    }
}
