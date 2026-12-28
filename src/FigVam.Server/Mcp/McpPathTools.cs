using System.ComponentModel;
using System.Text.Json;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpPathTools(IHttpContextAccessor accessor, DocumentBatchExecutor executor)
{
    public const string DescriptionText = "Convert an Ellipse, a Line without arrowheads, or an empty rectangular Frame to an editable Path, preserving its node ID, position, dimensions, and compatible appearance. Rejects conversions that would lose data or semantics.";

    [McpServerTool(Name = "convert_shape_to_path"), Description(DescriptionText)]
    public async Task<CallToolResult> ConvertShapeToPath(Guid nodeId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
    {
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var id = commandId ?? Guid.NewGuid();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var actor = new DocumentActor(grant.UserId) { Source = "MCP" };
        var result = await executor.ExecuteAsync(grant.DocumentId, id, expectedRevision, actor, async scope =>
        {
            var step = await scope.Handler.HandleAsync(new ConvertShapeToPathCommand(grant.DocumentId, Guid.NewGuid(), nodeId), actor, linked.Token);
            return new BatchExecution(step.Code, new(BatchResultKind.PathConversion, Message: step.Explanation, NodeId: nodeId));
        }, linked.Token, DocumentCommandChannel.McpBatch);
        var correct = result.Batch is { Kind: BatchResultKind.PathConversion };
        var payload = correct
            ? JsonSerializer.SerializeToElement(new { status = result.Accepted ? "ACCEPTED" : "REJECTED", code = result.Code,
                commandId = result.CommandId, nodeId = result.Batch!.NodeId, revision = result.Revision, message = result.Batch.Message })
            : JsonSerializer.SerializeToElement(new { status = "REJECTED", code = result.Accepted ? "COMMAND_ID_IN_USE" : result.Code, commandId = id, revision = result.Revision });
        return new CallToolResult { IsError = !result.Accepted || !correct, StructuredContent = payload, Content = [] };
    }
}
