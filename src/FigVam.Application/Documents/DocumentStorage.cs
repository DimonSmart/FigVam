namespace FigVam.Application.Documents;

public sealed record DocumentStorageUsage(string Code, long? OwnedStorageBytes, long? UserQuotaBytes, bool ReadOnly, bool CanMaintain, long? DocumentBytes = null, long? FreePageBytes = null, int? SavedVersionCount = null);
public sealed record OwnerDocumentStorageUsage(string? Name, long? StorageBytes, bool? IsDeleted);
public sealed record OwnerStorageUsage(int? DocumentCount, long? OwnedStorageBytes, IReadOnlyList<OwnerDocumentStorageUsage> Documents);
public sealed record DocumentStorageMaintenanceResult(string Code, long BeforeBytes = 0, long AfterBytes = 0, bool Compacted = false);

public interface IDocumentStorage
{
    Task<DocumentStorageUsage> ReadStorageUsageAsync(DocumentActor actor, Guid? documentId = null, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, OwnerStorageUsage>> ReadOwnerUsageAsync(CancellationToken ct = default);
    Task<DocumentStorageMaintenanceResult> MaintainAsync(Guid documentId, DocumentActor actor, long expectedRevision,
        bool clearHistory, bool deleteSavedVersions, CancellationToken ct = default);
}
