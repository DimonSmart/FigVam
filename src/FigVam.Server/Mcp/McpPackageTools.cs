using System.ComponentModel;
using System.Security.Cryptography;
using FigVam.Application.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpPackageTools(IHttpContextAccessor accessor, ComponentPackageExporter exporter,
    ComponentPackageImporter importer, IDocumentCommandResultReader results)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId) { Source = "MCP" };
    private const int ChunkBytes = 120 * 1024;
    private const int MaxInlineCharacters = 6 * 1024 * 1024;

    [McpServerTool(Name = "analyze_component_package_export", ReadOnly = true),
     Description("Analyze a standard .figvamlib package without modifying the document. Discover included dependencies, diagnostics and the pinned revision.")]
    public async Task<CallToolResult> AnalyzeExport(ComponentPackageMetadata package, long? revision = null, CancellationToken ct = default)
    {
        var result = await exporter.ExportAsync(Grant.DocumentId, revision, package, Actor, true, ct);
        return McpReadTools.Result(result.Analysis.Code, result.Analysis);
    }

    [McpServerTool(Name = "export_component_package", ReadOnly = true),
     Description("Export a standard .figvamlib ZIP as independently base64-encoded byte chunks. Pin revision and repeat identical package metadata; advance offset by byteCount until hasMore=false. Verify sha256 for the complete ZIP.")]
    public async Task<CallToolResult> Export(ComponentPackageMetadata package, long revision, int offset = 0, int limit = ChunkBytes, CancellationToken ct = default)
    {
        if (revision < 0 || offset < 0 || limit is < 1 or > ChunkBytes)
            return McpReadTools.Result("INVALID_QUERY", null);
        var result = await exporter.ExportAsync(Grant.DocumentId, revision, package, Actor, false, ct);
        if (result.Content is not { } content) return McpReadTools.Result(result.Analysis.Code, null, result.Analysis.Diagnostics.FirstOrDefault()?.Message);
        if (offset > content.Length) return McpReadTools.Result("INVALID_QUERY", null);
        var count = Math.Min(limit, content.Length - offset);
        return McpReadTools.Result("OK", new { documentId = Grant.DocumentId, revision, offset,
            byteCount = count, totalBytes = content.Length, hasMore = offset + count < content.Length,
            sha256 = Convert.ToHexStringLower(SHA256.HashData(content)),
            chunkBase64 = Convert.ToBase64String(content, offset, count) });
    }

    [McpServerTool(Name = "analyze_component_package_import", ReadOnly = true),
     Description("Validate and analyze standard .figvamlib ZIP bytes encoded as base64. Reports dependencies, conflicts, asset reuse candidates and target revision. Inline base64 limit: 6 MiB; use the existing file import UI for larger packages.")]
    public async Task<CallToolResult> AnalyzeImport(string packageBase64, Guid[]? selectedRoots = null,
        Dictionary<Guid, Guid>? reuseAssets = null, CancellationToken ct = default)
    {
        using var content = Decode(packageBase64);
        if (content is null) return McpReadTools.Result("INVALID_PACKAGE", null, "Supply valid base64 of a .figvamlib ZIP (at most 6 MiB encoded).");
        var result = await importer.AnalyzeAsync(Grant.DocumentId, content, selectedRoots, reuseAssets, Actor, ct);
        return McpReadTools.Result(result.Code, result);
    }

    [McpServerTool(Name = "import_component_package"),
     Description("Import a standard .figvamlib ZIP using the existing atomic package import operation. Explicit target document and expected revision are required. Reuse commandId for retry; inspect identity mapping using get_component_package_import_result.")]
    public async Task<CallToolResult> Import(Guid documentId, Guid commandId, long expectedRevision, string packageBase64,
        Guid[]? selectedRoots = null, Dictionary<Guid, Guid>? reuseAssets = null, CancellationToken ct = default)
    {
        if (documentId != Grant.DocumentId) return McpReadTools.Result("DOCUMENT_SCOPE_MISMATCH", null);
        using var content = Decode(packageBase64);
        if (content is null) return McpReadTools.Result("INVALID_PACKAGE", null, "Supply valid base64 of a .figvamlib ZIP (at most 6 MiB encoded).");
        var result = await importer.ImportAsync(documentId, commandId, expectedRevision, content, selectedRoots, reuseAssets, Actor, ct);
        return result.Accepted
            ? McpReadTools.Result(result.Code, new { result.Code, result.DocumentId, result.CommandId, result.Revision, result.AffectedIds, identityCount = result.IdentityMap?.Count ?? 0 })
            : McpReadTools.Result(result.Code, null, result.Explanation);
    }

    [McpServerTool(Name = "get_component_package_import_result", ReadOnly = true),
     Description("Read the actual persisted identity mapping of an accepted package import, paginated by source ID. This is the committed mapping, not a speculative import plan.")]
    public async Task<CallToolResult> ImportResult(Guid commandId, int offset = 0, int limit = 100, CancellationToken ct = default)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalid) return invalid;
        var result = await results.ReadResultAsync(Grant.DocumentId, commandId, Actor);
        if (result is not { Accepted: true, IdentityMap: { } map }) return McpReadTools.Result("PACKAGE_IMPORT_RESULT_NOT_FOUND", null);
        return McpReadTools.Result("OK", new { result.DocumentId, result.CommandId, result.Revision, result.AffectedIds,
            total = map.Count, offset, limit, hasMore = (long)offset + limit < map.Count,
            items = map.OrderBy(item => item.Key).Skip(offset).Take(limit).Select(item => new { sourceId = item.Key, targetId = item.Value }).ToArray() });
    }

    private static MemoryStream? Decode(string packageBase64)
    {
        if (string.IsNullOrEmpty(packageBase64) || packageBase64.Length > MaxInlineCharacters) return null;
        try { return new MemoryStream(Convert.FromBase64String(packageBase64), writable: false); }
        catch (FormatException) { return null; }
    }
}
