using System.ComponentModel;
using System.Text.Json;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpGroupTools(IHttpContextAccessor accessor, DocumentBatchExecutor executor)
{
    [McpServerTool(Name = "group_nodes"), Description("Atomically group sibling nodes into a structural Group in all screen variants. The new node ID may be supplied or generated. Supply an optional name to name the group in the same operation; omit it or pass null for the default Group name.")]
    public Task<CallToolResult> GroupNodes(Guid[] nodeIds, long expectedRevision, Guid? groupId = null,
        Guid? commandId = null, [Description("Optional display name of the new group. Null or omitted uses Group.")] string? name = null, CancellationToken ct = default) =>
        Execute("group", groupId ?? Guid.NewGuid(), nodeIds, expectedRevision, commandId, ct, name);

    [McpServerTool(Name = "ungroup_nodes"), Description("Atomically remove one Group level and preserve its children's transforms.")]
    public Task<CallToolResult> UngroupNodes(Guid groupId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Execute("ungroup", groupId, null, expectedRevision, commandId, ct);

    [McpServerTool(Name = "convert_legacy_group"), Description("Convert a visually neutral legacy editorGroup Frame to Group without discarding styling or user data.")]
    public Task<CallToolResult> ConvertLegacyGroup(Guid groupId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Execute("convert-group", groupId, null, expectedRevision, commandId, ct);

    [McpServerTool(Name = "duplicate_group"), Description("Copy a Group and its entire subtree, including variant overrides and interactions, next to the source.")]
    public Task<CallToolResult> DuplicateGroup(Guid groupId, long expectedRevision, Guid? newGroupId = null,
        Guid? commandId = null, CancellationToken ct = default) =>
        Execute("duplicate-group", newGroupId ?? Guid.NewGuid(), [groupId], expectedRevision, commandId, ct);

    private async Task<CallToolResult> Execute(string action, Guid groupId, Guid[]? nodeIds, long revision, Guid? commandId, CancellationToken ct, string? name = null)
    {
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var id = commandId ?? Guid.NewGuid();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var result = await executor.ExecuteAsync(grant.DocumentId, id, revision,
            new DocumentActor(grant.UserId) { Source = "MCP" }, scope =>
            {
                var code = scope.ApplyGroupEdit(action, groupId, nodeIds, name);
                return Task.FromResult(new BatchExecution(code, JsonSerializer.Serialize(new
                {
                    kind = "group-edit", status = code == "ACCEPTED" ? "ACCEPTED" : "REJECTED", code, commandId = id,
                    nodeId = groupId, revision = code == "ACCEPTED" ? revision + 1 : revision
                })));
            }, linked.Token);
        var payload = result.BatchResponse is { } response ? JsonSerializer.Deserialize<JsonElement>(response) : default;
        var correct = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("kind", out var kind) && kind.GetString() == "group-edit";
        if (!correct) payload = JsonSerializer.SerializeToElement(new { status = "REJECTED", code = result.Accepted ? "COMMAND_ID_IN_USE" : result.Code, commandId = id, revision = result.Revision });
        return new CallToolResult { IsError = !result.Accepted || !correct, StructuredContent = payload,
            Content = [new TextContentBlock { Text = payload.GetRawText() }] };
    }
}
