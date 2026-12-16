using System.ComponentModel;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpResourceFolderTools(IHttpContextAccessor accessor, IDocumentAuthorization authorization, IDocumentStateReader reader)
{
    [McpServerTool(Name = "get_resource_folders", ReadOnly = true), Description("Read the virtual folder tree, recursive resource counts and explicit empty paths for tokens or images at a document revision.")]
    public async Task<CallToolResult> GetResourceFolders(string kind, long? revision = null, CancellationToken ct = default)
    {
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var result = await ResourceFolderQueries.ReadAsync(authorization, reader, grant.DocumentId, kind, revision, new DocumentActor(grant.UserId), ct);
        return McpReadTools.Result(result.Code, result.Response);
    }
}
