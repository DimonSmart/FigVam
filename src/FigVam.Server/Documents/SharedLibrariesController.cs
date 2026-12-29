using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401), ProducesResponseType<ApiError>(403),
 ProducesResponseType<ApiError>(404), ProducesResponseType<ApiError>(409),
 ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class SharedLibrariesController(SharedLibraries libraries) : ControllerBase
{
    [HttpGet("libraries"), ProducesResponseType<LibraryCatalogResponse>(200)]
    [EndpointSummary("List published releases of accessible editable documents")]
    public async Task<IActionResult> List([FromQuery] int limit = 50, [FromQuery] Guid? cursor = null, CancellationToken ct = default)
    {
        if (limit is < 1 or > 100 || cursor == Guid.Empty) return Error("INVALID_QUERY");
        return Ok(await libraries.ListAsync(User.GetDocumentActor(), limit, cursor, ct: ct));
    }

    [HttpGet("documents/{documentId}/libraries"), ProducesResponseType<InstalledLibraryResponse>(200)]
    [EndpointSummary("List versions and resource ownership of libraries installed in the current document")]
    public async Task<IActionResult> Installed(Guid documentId, CancellationToken ct) =>
        await libraries.InstalledAsync(documentId, User.GetDocumentActor(), ct) is { } result ? Ok(result) : Error("FORBIDDEN");

    [HttpPost("documents/{documentId}/libraries/publish"), ProducesResponseType<LibraryPublicationResult>(200)]
    [EndpointSummary("Publish the selected components from a pinned source revision as an immutable version")]
    public async Task<IActionResult> Publish(Guid documentId, LibraryPublicationRequest request, CancellationToken ct)
    {
        var result = await libraries.PublishAsync(documentId, request, User.GetDocumentActor(), ct);
        return result.Code == "OK" ? Ok(result) : Error(result.Code, result.Detail);
    }

    [HttpGet("documents/{documentId}/libraries/analyze"), ProducesResponseType<LibraryUpdateAnalysis>(200)]
    [EndpointSummary("Analyze explicit installation or update of a library version without changing the document")]
    public async Task<IActionResult> Analyze(Guid documentId, [FromQuery] Guid sourceDocumentId, [FromQuery] string version, CancellationToken ct)
    {
        var result = await libraries.AnalyzeAsync(documentId, sourceDocumentId, version, User.GetDocumentActor(), ct);
        return result.Code is "OK" or "LIBRARY_UPDATE_CONFLICT" ? Ok(result) : Error(result.Code);
    }

    [HttpPost("documents/{documentId}/libraries/install"), ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Install or explicitly update a complete local library snapshot at the expected document revision")]
    public async Task<IActionResult> Install(Guid documentId, LibraryInstallRequest request, CancellationToken ct) =>
        Command(await libraries.InstallAsync(documentId, request, User.GetDocumentActor(), ct));

    [HttpPost("documents/{documentId}/libraries/detach"), ProducesResponseType<CommandResponse>(200)]
    [EndpointSummary("Detach an installed library to ordinary editable local resources without changing identities")]
    public async Task<IActionResult> Detach(Guid documentId, LibraryDetachRequest request, CancellationToken ct) =>
        Command(await libraries.DetachAsync(documentId, request, User.GetDocumentActor(), ct));

    private IActionResult Command(CommandResult result) => result.Accepted ?
        Ok(new CommandResponse(result.Code, result.DocumentId, result.CommandId, result.Revision!.Value,
            result.PageId, result.ScreenId, result.NodeId, result.VersionId, result.AffectedIds ?? [])) : Error(result.Code, result.Explanation);

    private IActionResult Error(string code, string? detail = null)
    {
        var status = code switch
        {
            "FORBIDDEN" => 403,
            "DOCUMENT_NOT_FOUND" or "LIBRARY_VERSION_NOT_FOUND" or "LIBRARY_NOT_INSTALLED" or "REVISION_UNAVAILABLE" => 404,
            "STORAGE_QUOTA_EXCEEDED" or "REVISION_CONFLICT" or "LIBRARY_UPDATE_CONFLICT" or "LIBRARY_VERSION_EXISTS" or "LIBRARY_ALREADY_INSTALLED" => 409,
            "EXPORT_TOO_LARGE" => 413,
            _ => 400
        };
        var error = ApiErrors.Create(status, code);
        return StatusCode(status, detail is null ? error : error with { Detail = detail });
    }
}
