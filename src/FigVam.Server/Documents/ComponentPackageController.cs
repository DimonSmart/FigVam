using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents/{documentId}/component-packages")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403),
 ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(409), ProducesResponseType<ApiError>(413),
 ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class ComponentPackageController(ComponentPackageExporter exporter, ComponentPackageImporter importer) : ControllerBase
{
    [HttpPost("analyze-export"), ProducesResponseType<ComponentPackageAnalysis>(200)]
    [EndpointSummary("Analyze component package dependencies at a document revision")]
    public async Task<IActionResult> AnalyzeExport(Guid documentId, [FromQuery] long? revision,
        ComponentPackageMetadata package, CancellationToken ct)
    {
        var result = await exporter.ExportAsync(documentId, revision, package, User.GetDocumentActor(), true, ct);
        return Analysis(result.Analysis);
    }

    [HttpPost("export"), ProducesResponseType(200, Type = typeof(FileContentResult))]
    [EndpointSummary("Export a standalone .figvamlib component package")]
    public async Task<IActionResult> Export(Guid documentId, [FromQuery] long? revision,
        ComponentPackageMetadata package, CancellationToken ct)
    {
        var result = await exporter.ExportAsync(documentId, revision, package, User.GetDocumentActor(), false, ct);
        return result.Content is { } bytes ? File(bytes, "application/zip", "components.figvamlib") :
            StatusCode(Status(result.Analysis.Code), result.Analysis);
    }

    [HttpPost("validate"), Consumes("application/zip"), RequestSizeLimit(DocumentFileReader.MaxContainerBytes)]
    [ProducesResponseType<ComponentPackageImportAnalysis>(200)]
    [EndpointSummary("Validate a component package within an authorized target document")]
    public async Task<IActionResult> Validate(Guid documentId, CancellationToken ct)
    {
        if (Request.ContentLength > DocumentFileReader.MaxContainerBytes) return Error("FILE_TOO_LARGE");
        var result = await importer.ValidateAsync(documentId, Request.Body, User.GetDocumentActor(), ct);
        return result.Code == "FORBIDDEN" ? Error(result.Code) : Ok(result);
    }

    [HttpPost("analyze-import"), Consumes("application/zip"), RequestSizeLimit(DocumentFileReader.MaxContainerBytes)]
    [ProducesResponseType<ComponentPackageImportAnalysis>(200)]
    [EndpointSummary("Analyze importing a package without changing the target document")]
    public async Task<IActionResult> AnalyzeImport(Guid documentId, [FromQuery] Guid[]? selectedRoots,
        [FromQuery] string[]? reuseAsset, CancellationToken ct)
    {
        if (Request.ContentLength > DocumentFileReader.MaxContainerBytes) return Error("FILE_TOO_LARGE");
        if (!TryReuse(reuseAsset, out var reuse)) return Error("INVALID_PACKAGE_REUSE");
        var result = await importer.AnalyzeAsync(documentId, Request.Body, selectedRoots is { Length: > 0 } ? selectedRoots : null,
            reuse, User.GetDocumentActor(), ct);
        return result.Code is "FORBIDDEN" or "DOCUMENT_NOT_FOUND" ? Error(result.Code) : Ok(result);
    }

    [HttpPost("import"), Consumes("application/zip"), RequestSizeLimit(DocumentFileReader.MaxContainerBytes)]
    [ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Atomically import independent component copies into an existing document")]
    public async Task<IActionResult> Import(Guid documentId, [FromQuery] Guid commandId, [FromQuery] long expectedRevision,
        [FromQuery] Guid[]? selectedRoots, [FromQuery] string[]? reuseAsset, CancellationToken ct)
    {
        if (Request.ContentLength > DocumentFileReader.MaxContainerBytes) return Error("FILE_TOO_LARGE");
        if (!Request.Query.ContainsKey("expectedRevision")) return Error("INVALID_REVISION");
        if (!TryReuse(reuseAsset, out var reuse)) return Error("INVALID_PACKAGE_REUSE");
        var result = await importer.ImportAsync(documentId, commandId, expectedRevision, Request.Body,
            selectedRoots is { Length: > 0 } ? selectedRoots : null, reuse, User.GetDocumentActor(), ct);
        if (!result.Accepted)
        {
            var status = Status(result.Code);
            return StatusCode(status, ApiErrors.Create(status, result.Code) with { Detail = result.Explanation ?? ApiErrors.Create(status, result.Code).Detail });
        }
        return Ok(new CommandResponse(result.Code, result.DocumentId, result.CommandId, result.Revision!.Value,
            result.PageId, result.ScreenId, result.NodeId, result.VersionId, result.AffectedIds ?? []));
    }

    private IActionResult Analysis(ComponentPackageAnalysis analysis) =>
        analysis.Code is "FORBIDDEN" or "DOCUMENT_NOT_FOUND" or "REVISION_UNAVAILABLE" ? Error(analysis.Code) : Ok(analysis);
    private IActionResult Error(string code) => StatusCode(Status(code), ApiErrors.Create(Status(code), code));
    private static int Status(string code) => code switch
    {
        "FORBIDDEN" => 403,
        "DOCUMENT_NOT_FOUND" or "REVISION_UNAVAILABLE" => 404,
        "STORAGE_QUOTA_EXCEEDED" or "REVISION_CONFLICT" => 409,
        "FILE_TOO_LARGE" or "EXPORT_TOO_LARGE" => 413,
        _ => 400
    };

    private static bool TryReuse(string[]? values, out Dictionary<Guid, Guid> result)
    {
        result = [];
        foreach (var value in values ?? [])
        {
            var pieces = value.Split(':');
            if (pieces.Length != 2 || !Guid.TryParse(pieces[0], out var source) || !Guid.TryParse(pieces[1], out var target) ||
                source == Guid.Empty || target == Guid.Empty || !result.TryAdd(source, target)) return false;
        }
        return true;
    }
}
