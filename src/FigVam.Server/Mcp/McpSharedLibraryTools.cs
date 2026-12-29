using System.ComponentModel;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpSharedLibraryTools(IHttpContextAccessor accessor, SharedLibraries libraries, McpAccessRegistry registry)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId) { Source = "MCP" };
    private bool SourceSelected(Guid source) => source == Grant.DocumentId || registry.Documents(Actor.Id).Contains(source);

    [McpServerTool(Name = "list_shared_libraries", ReadOnly = true),
     Description("List immutable library versions from the account's selected editable source documents. Use sourceDocumentId and version to analyze or install into an explicit target.")]
    public async Task<CallToolResult> List(int limit = 50, Guid? cursor = null, CancellationToken ct = default)
    {
        if (limit is < 1 or > 100 || cursor == Guid.Empty) return McpReadTools.Result("INVALID_QUERY", null);
        var selected = registry.Documents(Actor.Id).Append(Grant.DocumentId).Distinct().ToArray();
        return McpReadTools.Result("OK", await libraries.ListAsync(Actor, limit, cursor, selected, ct));
    }

    [McpServerTool(Name = "list_installed_libraries", ReadOnly = true),
     Description("List the current document's installed snapshots, versions and their owned local IDs. Rendering works without accessing the source.")]
    public async Task<CallToolResult> Installed(CancellationToken ct = default)
    {
        var result = await libraries.InstalledAsync(Grant.DocumentId, Actor, ct);
        return McpReadTools.Result(result is null ? "FORBIDDEN" : "OK", result);
    }

    [McpServerTool(Name = "publish_library_version"),
     Description("Explicitly publish selected root components and dependencies at a pinned source revision as an immutable version. Reusing the version label cannot overwrite earlier content.")]
    public async Task<CallToolResult> Publish(string version, long revision, ComponentPackageMetadata package, CancellationToken ct = default)
    {
        var result = await libraries.PublishAsync(Grant.DocumentId, new(version, revision, package), Actor, ct);
        return McpReadTools.Result(result.Code, result.Release, result.Detail);
    }

    [McpServerTool(Name = "analyze_library_version", ReadOnly = true),
     Description("Analyze installing or updating a library snapshot in the target document. Reports incompatible changes without mutation. The source must also be selected for MCP.")]
    public async Task<CallToolResult> Analyze(Guid sourceDocumentId, string version, CancellationToken ct = default)
    {
        if (!SourceSelected(sourceDocumentId)) return McpReadTools.Result("LIBRARY_VERSION_NOT_FOUND", null);
        var result = await libraries.AnalyzeAsync(Grant.DocumentId, sourceDocumentId, version, Actor, ct);
        return McpReadTools.Result(result.Code, result);
    }

    [McpServerTool(Name = "install_library_version"),
     Description("Atomically install or explicitly update a selected library version in the target document. Keeps existing local IDs and compatible instance overrides. Requires source selected for MCP, expectedRevision, and commandId.")]
    public async Task<CallToolResult> Install(Guid sourceDocumentId, string version, long expectedRevision, Guid commandId, CancellationToken ct = default)
    {
        if (!SourceSelected(sourceDocumentId)) return McpReadTools.Result("LIBRARY_VERSION_NOT_FOUND", null);
        var result = await libraries.InstallAsync(Grant.DocumentId, new(sourceDocumentId, version, commandId, expectedRevision), Actor, ct);
        return McpReadTools.Result(result.Code, result.Accepted ? new { result.DocumentId, result.Revision, result.AffectedIds } : null, result.Explanation);
    }

    [McpServerTool(Name = "detach_shared_library"),
     Description("Convert the installed library snapshot into ordinary editable local resources, preserving every local ID and instance. Does not require source access.")]
    public async Task<CallToolResult> Detach(Guid sourceDocumentId, long expectedRevision, Guid commandId, CancellationToken ct = default)
    {
        var result = await libraries.DetachAsync(Grant.DocumentId, new(sourceDocumentId, commandId, expectedRevision), Actor, ct);
        return McpReadTools.Result(result.Code, result.Accepted ? new { result.DocumentId, result.Revision } : null, result.Explanation);
    }
}
