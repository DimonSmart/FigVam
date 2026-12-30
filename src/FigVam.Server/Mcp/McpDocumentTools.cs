using System.ComponentModel;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpDocumentTools(IHttpContextAccessor accessor, IDocumentListQuery documents,
    IDocumentAccessService access, IDocumentStateReader reader, IDocumentContainerExporter exporter,
    IDocumentFileReader files, IDocumentImportStore importStore, McpAccessRegistry registry)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId) { Source = "MCP" };

    [McpServerTool(Name = "list_documents", ReadOnly = true),
     Description("List selected editable documents, paginated; the account has an administrator-configured selection limit. Default identity/name/role/revision; includeDetails=true adds catalog metadata.")]
    public async Task<CallToolResult> ListDocuments(int limit = 50, Guid? cursor = null, bool includeDetails = false, CancellationToken ct = default)
    {
        if (limit is < 1 or > 100 || cursor == Guid.Empty) return McpReadTools.Result("INVALID_QUERY", null);
        var page = await documents.ListSelectedAsync(Actor, registry.Documents(Actor.Id), limit, cursor, ct);
        var items = page.Items.Where(item => item.Role is "Owner" or "Editor");
        return McpReadTools.Result("OK", new { items = includeDetails ? items.Cast<object>().ToArray() : items
            .Select(item => (object)new { item.DocumentId, item.Name, item.Role, item.Revision, item.CompatibilityIssue }).ToArray(), page.NextCursor });
    }

    [McpServerTool(Name = "create_document"),
     Description("Create an empty independent document and add it to the allowed list. Requires a free slot in the account MCP document limit. Pass the new ID as targetDocumentId.")]
    public async Task<CallToolResult> CreateDocument(Guid newDocumentId, string name, CancellationToken ct = default)
    {
        if (!registry.CanAddDocument(Actor.Id, newDocumentId)) return McpReadTools.Result("MCP_DOCUMENT_LIMIT", null);
        var result = await access.CreateAsync(new CreateDocumentCommand(newDocumentId, name), Actor, ct);
        if (result.Accepted) registry.AddAdmittedDocument(Actor.Id, newDocumentId);
        return result.Accepted ? McpReadTools.Result(result.Code, result) : McpReadTools.Result(result.Code, null);
    }

    [McpServerTool(Name = "open_document", ReadOnly = true),
     Description("Validate an explicit targetDocumentId and read its current revision. Subsequent requests must keep passing the target ID; opening never changes other clients' target.")]
    public async Task<CallToolResult> OpenDocument(CancellationToken ct = default)
    {
        var read = await reader.ReadAsync(Grant.DocumentId, null, ct);
        return read.State is { } state ? McpReadTools.Result("OK", new { documentId = state.Document.Id, state.Document.Name, state.Revision })
            : McpReadTools.Result(read.Code, null);
    }

    [McpServerTool(Name = "duplicate_document"),
     Description("Copy a pinned source targetDocumentId and revision to an explicit newDocumentId, including all resources and behavior. The copy has independent storage, owner and revision zero; source history is not copied. The new document is added to the allowed list and requires a free slot.")]
    public async Task<CallToolResult> DuplicateDocument(Guid newDocumentId, long sourceRevision, CancellationToken ct = default)
    {
        if (newDocumentId == Guid.Empty || newDocumentId == Grant.DocumentId || sourceRevision < 0)
            return McpReadTools.Result("INVALID_DOCUMENT_TARGET", null);
        if (!registry.CanAddDocument(Actor.Id, newDocumentId)) return McpReadTools.Result("MCP_DOCUMENT_LIMIT", null);
        var source = await exporter.ExportAsync(Grant.DocumentId, sourceRevision, null, Actor, ct);
        if (source.Content is not { } content) return McpReadTools.Result(source.Code, null);
        using var stream = new MemoryStream(content, writable: false);
        var read = await files.ReadContainerAsync(stream, ct);
        if (read.Document is not { } snapshot || read.Diagnostics.Count > 0)
            return McpReadTools.Result("INVALID_DOCUMENT_FILE", null, read.Diagnostics.FirstOrDefault()?.Message);
        if (!await McpServiceRegistration.CanEditAsync(accessor.HttpContext!.RequestServices, Grant.DocumentId, Grant.UserId, ct))
            return McpReadTools.Result("FORBIDDEN", null);
        var copy = await importStore.CreateImportedAsync(snapshot.Document with { Id = newDocumentId }, read.Assets, Actor, ct);
        if (copy.Accepted) registry.AddAdmittedDocument(Actor.Id, newDocumentId);
        return copy.Accepted ? McpReadTools.Result(copy.Code, new { documentId = copy.DocumentId, sourceDocumentId = Grant.DocumentId, sourceRevision, revision = 0 })
            : McpReadTools.Result(copy.Code, null);
    }
}
