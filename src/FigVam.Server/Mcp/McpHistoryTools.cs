using System.ComponentModel;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpHistoryTools(IHttpContextAccessor accessor, IDocumentVersionReader versions,
    IDocumentCommandHandler handler)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId) { Source = "MCP" };

    [McpServerTool(Name = "list_document_versions", ReadOnly = true),
     Description("List persisted versions of the granted document, not transient Preview history. Use save_version to create a named version.")]
    public async Task<CallToolResult> ListVersions(int limit = 50, long? beforeRevision = null, CancellationToken ct = default)
    {
        var result = await versions.ListAsync(Grant.DocumentId, Actor, limit, beforeRevision, ct);
        return result.Code == "VERSIONS" ? McpReadTools.Result(result.Code, result) : McpReadTools.Result(result.Code, null);
    }

    [McpServerTool(Name = "undo_document"),
     Description("Undo using the existing authoring history, not Preview history. Explicitly confirm the granted document ID; reuse commandId for retry.")]
    public async Task<CallToolResult> Undo(Guid documentId, Guid commandId, CancellationToken ct = default)
    {
        if (documentId != Grant.DocumentId) return McpReadTools.Result("DOCUMENT_SCOPE_MISMATCH", null);
        return Format(await handler.HandleAsync(new UndoDocumentCommand(documentId, commandId), Actor, ct));
    }

    [McpServerTool(Name = "redo_document"),
     Description("Redo using the existing authoring history, not Preview history. Explicitly confirm the granted document ID; reuse commandId for retry.")]
    public async Task<CallToolResult> Redo(Guid documentId, Guid commandId, CancellationToken ct = default)
    {
        if (documentId != Grant.DocumentId) return McpReadTools.Result("DOCUMENT_SCOPE_MISMATCH", null);
        return Format(await handler.HandleAsync(new RedoDocumentCommand(documentId, commandId), Actor, ct));
    }

    private static CallToolResult Format(CommandResult result) => result.Accepted
        ? McpReadTools.Result(result.Code, new { result.Code, result.DocumentId, result.CommandId, result.Revision })
        : McpReadTools.Result(result.Code, null, result.Explanation);
}
