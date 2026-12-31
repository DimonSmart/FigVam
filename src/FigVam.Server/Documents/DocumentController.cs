using FigVam.Application.Documents;
using FigVam.Server.Authentication;
using FigVam.Server.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FigVam.Server.Documents;

[ApiController, Authorize, Route("api/v1/documents")]
[Produces("application/json")]
[ProducesResponseType<ApiError>(400), ProducesResponseType<ApiError>(401)]
[ProducesResponseType<ApiError>(403), ProducesResponseType<ApiError>(409)]
[ProducesResponseType<ApiError>(413), ProducesResponseType<ApiError>(415)]
[ProducesResponseType<ApiError>(429), ProducesResponseType<ApiError>(500)]
public sealed class DocumentController(IDocumentAccessService access, IDocumentListQuery documents, IDocumentStorage storage, UserStorageQuota quota) : ControllerBase
{
    /// <summary>List documents accessible to the authenticated actor, ordered by document ID.</summary>
    [HttpGet, ProducesResponseType<DocumentListResponse>(200)]
    [EndpointSummary("List accessible documents")]
    [EndpointDescription("Reads catalog metadata independently of document contents. Incompatible documents remain visible with their stored profile and compatibility issue. Legacy timestamps may be unknown; unreadable metadata is reported when membership can be verified. Only owners can delete documents, including unavailable documents whose revision cannot be determined. Storage size measures the persisted database file. includeStorageUsage also returns the total charged to the stable storage owner, independently of pagination. Pass folder=/ for the root or a slash-separated folder name for direct children; first page includes immediate folder names. Search matches full document names across all folders.")]
    public async Task<ActionResult<DocumentListResponse>> List(
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, 100)] int limit = 50,
        [FromQuery] Guid? cursor = null, [FromQuery] bool includeStorageUsage = false,
        [FromQuery, System.ComponentModel.DataAnnotations.StringLength(256)] string? folder = null,
        [FromQuery, System.ComponentModel.DataAnnotations.StringLength(256)] string? search = null,
        CancellationToken cancellationToken = default)
    {
        if (cursor == Guid.Empty) return BadRequest(ApiErrors.Create(400, "INVALID_CURSOR"));
        if (folder is not null && folder != "/" && folder.Split('/').Any(string.IsNullOrWhiteSpace))
            return BadRequest(ApiErrors.Create(400, "INVALID_FOLDER"));
        var result = await documents.ListAsync(User.GetDocumentActor(), limit, cursor, cancellationToken, includeStorageUsage, folder, search);
        return Ok(includeStorageUsage ? result with { UserQuotaBytes = quota.Bytes } : result);
    }
    [HttpGet("storage-usage"), ProducesResponseType<DocumentStorageUsage>(200)]
    [EndpointSummary("Read current user's storage usage and quota")]
    public async Task<ActionResult<DocumentStorageUsage>> StorageUsage(CancellationToken cancellationToken)
        => Ok(await storage.ReadStorageUsageAsync(User.GetDocumentActor(), ct: cancellationToken));

    [HttpGet("{documentId:guid}/storage-usage"), ProducesResponseType<DocumentStorageUsage>(200)]
    [EndpointSummary("Read effective storage availability of a document")]
    public async Task<ActionResult<DocumentStorageUsage>> DocumentUsage(Guid documentId, CancellationToken ct)
    {
        var result = await storage.ReadStorageUsageAsync(User.GetDocumentActor(), documentId, ct);
        return result.Code == "OK" ? Ok(result) : Forbid();
    }

    [HttpPost("{documentId:guid}/storage-maintenance"), ProducesResponseType<DocumentStorageMaintenanceResult>(200)]
    [EndpointSummary("Compact a document; optionally discard edit history and saved versions")]
    public async Task<ActionResult<DocumentStorageMaintenanceResult>> Maintain(Guid documentId, StorageMaintenanceRequest request, CancellationToken ct)
    {
        var result = await storage.MaintainAsync(documentId, User.GetDocumentActor(), request.ExpectedRevision,
            request.ClearHistory, request.DeleteSavedVersions, ct);
        return result.Code switch
        {
            "OK" => Ok(result),
            "FORBIDDEN" => Forbid(),
            "REVISION_CONFLICT" => Conflict(ApiErrors.Create(409, result.Code)),
            _ => BadRequest(ApiErrors.Create(400, result.Code))
        };
    }

    /// <summary>Create an empty document and grant its authenticated creator Owner access.</summary>
    [HttpPost, ProducesResponseType<DocumentAccessResponse>(201)]
    [EndpointSummary("Create an empty document owned by the authenticated actor")]
    public async Task<IActionResult> Create(CreateDocumentRequest request, CancellationToken cancellationToken)
        => Result(await access.CreateAsync(new(request.DocumentId, request.Name), User.GetDocumentActor(), cancellationToken), 201);

    /// <summary>List persistent document access grants. Only an Owner can read identities of other members.</summary>
    [HttpGet("{documentId}/members"), ProducesResponseType<DocumentMembersResponse>(200)]
    [EndpointSummary("List authorized document members (Owner only)")]
    [EndpointDescription("Returns the persistent access list, regardless of online presence, with identity details only for users in this document's ACL.")]
    public async Task<ActionResult<DocumentMembersResponse>> ListMembers(Guid documentId, CancellationToken ct)
    {
        var actor = User.GetDocumentActor();
        var grants = await access.ReadMembersAsync(documentId, actor, ct);
        if (grants is null) return Forbid();
        var users = HttpContext.RequestServices.GetService<IdentityUserDirectory>();
        var identities = users is null ? [] : await users.ReadMembersAsync(grants.Select(grant => grant.MemberId).ToArray(), ct);
        var byId = identities.ToDictionary(user => user.Id, StringComparer.Ordinal);
        Response.Headers.CacheControl = "no-store";
        return Ok(new DocumentMembersResponse(grants.Select(grant =>
        {
            var identity = byId.GetValueOrDefault(grant.MemberId);
            return new DocumentMemberItem(grant.MemberId, grant.Role.ToString(), identity?.Name, identity?.Email,
                grant.IsStorageOwner, grant.MemberId == actor.Id, identity is { Enabled: false });
        }).ToArray()));
    }

    /// <summary>Grant access to a new member only. Existing grants are not overwritten.</summary>
    [HttpPost("{documentId}/members"), ProducesResponseType<DocumentAccessResponse>(200)]
    [EndpointSummary("Add a new member (Owner only)")]
    public Task<IActionResult> AddMember(Guid documentId, SetDocumentMemberRequest request, CancellationToken ct)
        => ChangeMember(documentId, request, ct, MemberWriteMode.Add);

    /// <summary>Change an existing grant without creating a new one if it was removed concurrently.</summary>
    [HttpPatch("{documentId}/members"), ProducesResponseType<DocumentAccessResponse>(200)]
    [EndpointSummary("Change an existing member role (Owner only)")]
    public Task<IActionResult> UpdateMemberRole(Guid documentId, SetDocumentMemberRequest request, CancellationToken ct)
        => ChangeMember(documentId, request, ct, MemberWriteMode.Update);

    /// <summary>Assign or replace a member role. Only an Owner may perform this operation.</summary>
    [HttpPut("{documentId}/members"), ProducesResponseType<DocumentAccessResponse>(200)]
    [EndpointSummary("Assign a member role (Owner only)")]
    public Task<IActionResult> SetMember(Guid documentId, SetDocumentMemberRequest request, CancellationToken cancellationToken)
        => ChangeMember(documentId, request, cancellationToken, MemberWriteMode.Upsert);

    private enum MemberWriteMode { Upsert, Add, Update }

    private async Task<IActionResult> ChangeMember(Guid documentId, SetDocumentMemberRequest request, CancellationToken cancellationToken, MemberWriteMode mode)
    {
        var actor = User.GetDocumentActor();
        var memberId = request.MemberId;
        if (HttpContext.RequestServices.GetService<IdentityUserDirectory>() is { } users)
        {
            if (await access.ReadMembersAsync(documentId, actor, cancellationToken) is null) return Forbid();
            memberId = await users.ResolveMemberAsync(memberId) ?? "";
            if (memberId.Length == 0) return BadRequest(ApiErrors.Create(400, "INVALID_MEMBER"));
        }
        var role = Enum.Parse<DocumentRole>(request.Role);
        var result = mode switch
        {
            MemberWriteMode.Add => await access.AddMemberAsync(documentId, memberId, role, actor, cancellationToken),
            MemberWriteMode.Update => await access.UpdateMemberRoleAsync(documentId, memberId, role, actor, cancellationToken),
            _ => await access.SetMemberAsync(documentId, memberId, role, actor, cancellationToken)
        };
        if (result.Accepted && role == DocumentRole.Viewer)
            await HttpContext.RequestServices.GetRequiredService<McpAccessRegistry>().RevokeAsync(documentId, memberId, CancellationToken.None);
        return Result(result);
    }

    /// <summary>Remove a member. Only an Owner may perform this operation; the last Owner is retained.</summary>
    [HttpDelete("{documentId}/members/{memberId}"), ProducesResponseType<DocumentAccessResponse>(200)]
    [EndpointSummary("Remove a member (Owner only; the last Owner is retained)")]
    public async Task<IActionResult> RemoveMember(Guid documentId,
        [System.ComponentModel.DataAnnotations.StringLength(256, MinimumLength = 1)] string memberId,
        CancellationToken cancellationToken)
        {
        var users = HttpContext.RequestServices.GetService<IdentityUserDirectory>();
        var actor = User.GetDocumentActor();
        if (users is not null && await access.ReadMembersAsync(documentId, actor, cancellationToken) is null) return Forbid();
        var resolvedMemberId = users is null ? memberId : await users.ResolveMemberAsync(memberId, includeDisabled: true) ?? memberId;
        var result = await access.RemoveMemberAsync(documentId, resolvedMemberId, actor, cancellationToken);
        if (result.Accepted)
            await HttpContext.RequestServices.GetRequiredService<McpAccessRegistry>().RevokeAsync(documentId, resolvedMemberId, CancellationToken.None);
        return Result(result);
    }

    private IActionResult Result(DocumentAccessResult result, int acceptedStatus = 200)
    {
        if (result.Accepted) return StatusCode(acceptedStatus, new DocumentAccessResponse(result.Code, result.DocumentId));
        var status = result.Code switch
        {
            "FORBIDDEN" => 403,
            "DOCUMENT_EXISTS" or "MEMBER_EXISTS" or "MEMBER_NOT_FOUND" or "LAST_OWNER" or "STORAGE_OWNER_REQUIRED" or "STORAGE_QUOTA_EXCEEDED" => 409,
            "INVALID_DOCUMENT_NAME" or "INVALID_ID" or "INVALID_MEMBER" or "INVALID_ROLE" => 400,
            _ => 500
        };
        return StatusCode(status, ApiErrors.Create(status, status == 500 ? "INTERNAL_ERROR" : result.Code));
    }
}


public sealed record UserStorageQuota(long Bytes);
public sealed record StorageMaintenanceRequest(long ExpectedRevision, bool ClearHistory = false, bool DeleteSavedVersions = false);
