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

    [McpServerTool(Name = "convert_frame_to_group"), Description("Convert a neutral nonempty Frame to a structural Group in all screen variants. The command rejects conversions that would lose properties or move layers.")]
    public Task<CallToolResult> ConvertFrameToGroup(Guid frameId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Execute("convert-group", frameId, null, expectedRevision, commandId, ct);

    [McpServerTool(Name = "duplicate_group"), Description("Copy a Group and its entire subtree, including variant overrides and interactions, next to the source.")]
    public Task<CallToolResult> DuplicateGroup(Guid groupId, long expectedRevision, Guid? newGroupId = null,
        Guid? commandId = null, CancellationToken ct = default) =>
        Execute("duplicate-group", newGroupId ?? Guid.NewGuid(), [groupId], expectedRevision, commandId, ct);

    private async Task<CallToolResult> Execute(string action, Guid groupId, Guid[]? nodeIds, long revision, Guid? commandId, CancellationToken ct, string? name = null)
    {
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var id = commandId ?? Guid.NewGuid();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var actor = new DocumentActor(grant.UserId) { Source = "MCP" };
        var result = await executor.ExecuteAsync(grant.DocumentId, id, revision,
            actor, async scope =>
            {
                var step = await scope.Handler.ExecuteAsync(new GroupEditCommand(grant.DocumentId, Guid.NewGuid(), action, groupId, nodeIds, name), actor, linked.Token);
                return new BatchExecution(step.Code, new(BatchResultKind.GroupEdit, NodeId: groupId));
            }, linked.Token, DocumentCommandChannel.GroupBatch);
        var correct = result.Batch is { Kind: BatchResultKind.GroupEdit };
        var payload = correct
            ? JsonSerializer.SerializeToElement(new { kind = "group-edit", status = result.Accepted ? "ACCEPTED" : "REJECTED",
                code = result.Code, commandId = result.CommandId, nodeId = result.Batch!.NodeId, revision = result.Revision })
            : JsonSerializer.SerializeToElement(new { status = "REJECTED", code = result.Accepted ? "COMMAND_ID_IN_USE" : result.Code, commandId = id, revision = result.Revision });
        return new CallToolResult { IsError = !result.Accepted || !correct, StructuredContent = payload,
            Content = [new TextContentBlock { Text = payload.GetRawText() }] };
    }
}
