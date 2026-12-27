using System.ComponentModel;
using System.Text.Json;
using FigVam.Application.Connectors;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpAuthoringTools(IHttpContextAccessor accessor, IDocumentCommandHandler handler,
    DocumentStyleQueries styles, IDocumentScreenVariantQueries variants, IDocumentStorage storage,
    IRemoteJsonConnectorCatalog connectors, HeadlessPreviewCapture capture, IDocumentAuthorization authorization)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId) { Source = "MCP" };

    [McpServerTool(Name = "list_styles", ReadOnly = true), Description("List reusable text and border styles. Filter by styleId or name search; returns explicit fields and base style ID.")]
    public async Task<CallToolResult> ListStyles(Guid? styleId = null, string? search = null, long? revision = null, int offset = 0, int limit = 20, CancellationToken ct = default)
    {
        var result = await styles.ListAsync(Grant.DocumentId, Actor, revision, offset, limit, ct, styleId, search);
        return McpReadTools.Result(result.Code, result.Response, requestedLimit: limit, availableFilters: ["styleId", "search", "offset", "limit"]);
    }

    [McpServerTool(Name = "get_style_usages", ReadOnly = true), Description("List direct and inherited uses of a style before editing or deleting it.")]
    public async Task<CallToolResult> GetStyleUsages(Guid styleId, long? revision = null, int offset = 0, int limit = 20, CancellationToken ct = default)
    {
        var result = await styles.UsagesAsync(Grant.DocumentId, styleId, Actor, revision, offset, limit, ct);
        return McpReadTools.Result(result.Code, result.Response, requestedLimit: limit, availableFilters: ["offset", "limit"]);
    }

    [McpServerTool(Name = "upsert_style"), Description("Create or replace a reusable TextStyle or BorderStyle at an exact revision. Preserve style ID when editing.")]
    public Task<CallToolResult> UpsertStyle(DesignStyle style, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Write(new UpsertStyleCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), style, expectedRevision), ct);

    [McpServerTool(Name = "delete_style"), Description("Delete a style only if it has no direct or inherited references.")]
    public Task<CallToolResult> DeleteStyle(Guid styleId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Write(new DeleteStyleCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), styleId, expectedRevision), ct);

    [McpServerTool(Name = "list_screen_variants", ReadOnly = true), Description("List saved screen variants and responsive breakpoints (widthRange present) with property overrides. Filter by variantId; omitted overrides inherit.")]
    public async Task<CallToolResult> ListScreenVariants(Guid screenId, Guid? variantId = null, long? revision = null, int offset = 0, int limit = 20, CancellationToken ct = default)
    {
        var result = await variants.ReadAsync(Grant.DocumentId, screenId, variantId, revision, offset, limit, Actor, ct);
        return McpReadTools.Result(result.Code, result.Response, requestedLimit: limit, availableFilters: ["variantId", "offset", "limit"]);
    }

    [McpServerTool(Name = "edit_screen_breakpoint"), Description("Update an existing breakpoint name and nonoverlapping widthRange. Null widthRange deletes the breakpoint and its overrides, not the screen.")]
    public Task<CallToolResult> EditScreenBreakpoint(Guid screenId, Guid variantId, string? name, ViewportWidthRange? widthRange, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Write(new EditScreenBreakpointCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), screenId, variantId, name, widthRange, expectedRevision), ct);

    [McpServerTool(Name = "rename_document"), Description("Rename the selected document without changing its ID.")]
    public Task<CallToolResult> RenameDocument(string name, Guid? commandId = null, CancellationToken ct = default)
        => Write(new RenameDocumentCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), name), ct);

    [McpServerTool(Name = "delete_page"), Description("Delete a page and its contents at an exact revision; retained references block deletion.")]
    public Task<CallToolResult> DeletePage(Guid pageId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Write(new DeletePageCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), pageId, expectedRevision), ct);

    [McpServerTool(Name = "restore_version"), Description("Restore a named immutable document version as a new document revision. Discover version IDs with list_document_versions.")]
    public Task<CallToolResult> RestoreVersion(Guid versionId, Guid? commandId = null, CancellationToken ct = default)
        => Write(new RestoreDocumentVersionCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), versionId), ct);

    [McpServerTool(Name = "import_design_tokens"), Description("Atomically import DTCG 2025.10 Light/Dark token JSON strings using the editor's typed dimension and number category mappings.")]
    public Task<CallToolResult> ImportDesignTokens(string lightJson, string darkJson, IReadOnlyDictionary<string, TokenType> dimensionTypes,
        long expectedRevision, IReadOnlyDictionary<string, TokenCategory>? dimensionCategories = null,
        IReadOnlyDictionary<string, TokenCategory>? numberCategories = null, Guid? commandId = null, CancellationToken ct = default)
        => Write(new ImportDesignTokensCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), expectedRevision,
            lightJson, darkJson, dimensionTypes, dimensionCategories, numberCategories), ct);

    [McpServerTool(Name = "list_dataset_connectors", ReadOnly = true), Description("List configured connector IDs only. Does not expose URLs, credentials or fetch data.")]
    public CallToolResult ListDatasetConnectors() => McpReadTools.Result("OK", new { connectorIds = connectors.ListAllowedIds() });

    [McpServerTool(Name = "set_dataset_connector"), Description("Attach an existing configured connector ID to a dataset; preserves the offline fixture and does not fetch remote data.")]
    public Task<CallToolResult> SetDatasetConnector(Guid datasetId, string connectorId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Write(new SetDatasetConnectorCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), datasetId, expectedRevision, connectorId), ct);

    [McpServerTool(Name = "remove_dataset_connector"), Description("Remove a dataset connector link without changing its offline fixture.")]
    public Task<CallToolResult> RemoveDatasetConnector(Guid datasetId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default)
        => Write(new RemoveDatasetConnectorCommand(Grant.DocumentId, commandId ?? Guid.NewGuid(), datasetId, expectedRevision), ct);

    [McpServerTool(Name = "get_storage_usage", ReadOnly = true), Description("Read the current account's occupied storage, quota and read-only state.")]
    public async Task<CallToolResult> GetStorageUsage(CancellationToken ct = default)
    {
        var result = await storage.ReadStorageUsageAsync(Actor, ct: ct);
        return McpReadTools.Result(result.Code, result.Code == "OK" ? result : null);
    }

    [McpServerTool(Name = "get_asset_preview", ReadOnly = true), Description("Return a bounded PNG thumbnail of a saved image (including SVG), without opening or editing a screen. maxSize is 16–512 pixels.")]
    public async Task<CallToolResult> GetAssetPreview(Guid assetId, int maxSize = 256, long? revision = null, Guid? versionId = null, CancellationToken ct = default)
    {
        if (assetId == Guid.Empty || maxSize is < 16 or > 512 || revision is < 0 || (revision.HasValue && versionId.HasValue))
            return McpReadTools.Result("INVALID_QUERY", null);
        var result = await capture.CaptureAssetAsync(Grant, assetId, maxSize, revision, versionId, ct);
        if (result.Capture.Png is not { } png) return McpReadTools.Result(result.Capture.Code, null);
        if (Grant.CaptureRevoked.IsCancellationRequested || !await authorization.CanEditAsync(Actor, Grant.DocumentId, ct))
            return McpReadTools.Result("ACCESS_DENIED", null);
        var metadata = JsonSerializer.SerializeToElement(new { assetId, result.Revision, width = result.Capture.Width, height = result.Capture.Height });
        return new CallToolResult { StructuredContent = metadata, Content = [ImageContentBlock.FromBytes(png, "image/png")] };
    }

    private async Task<CallToolResult> Write<T>(T command, CancellationToken ct) where T : IDocumentCommand
    {
        var result = await handler.HandleAsync(command, Actor, ct);
        var detail = McpReadTools.Result(result.Code, new
        {
            status = result.Accepted ? result.Code : "REJECTED", result.Code, result.CommandId, result.Revision,
            result.DocumentId, result.PageId, result.VersionId, result.AffectedIds,
            message = result.Explanation, result.PropertyPath, result.Expected, result.Actual, result.Diagnostics
        });
        if (!result.Accepted) detail.IsError = true;
        return detail;
    }
}
