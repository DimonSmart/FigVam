using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

public sealed partial class SqliteDocumentJournal : IDocumentAuthorization, IDocumentAccessService, IDocumentImportStore
{
    public Task<DocumentAccessResult> CreateAsync(CreateDocumentCommand request, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!DocumentNameValidator.IsValid(request.Name)) return Task.FromResult(new DocumentAccessResult("INVALID_DOCUMENT_NAME", request.DocumentId));
        return CreateOwnedAsync(new DocumentStructure(request.DocumentId, [], [], []) { Profile = profile.Identity, Name = request.Name }, [], actor, cancellationToken);
    }

    public Task<DocumentAccessResult> CreateImportedAsync(DocumentStructure document, IReadOnlyList<DocumentAssetContent> assets, DocumentActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(assets);
        return CreateOwnedAsync(document, assets, actor, cancellationToken);
    }

    private Task<DocumentAccessResult> CreateOwnedAsync(DocumentStructure document, IReadOnlyList<DocumentAssetContent> assets, DocumentActor actor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        // Freeze content before asynchronous persistence, and verify the entire manifest.
        var importedAssets = assets.Select(a => new DocumentAssetContent(a.Asset, a.Content.ToArray())).ToArray();
        return Task.Run(async () =>
        {
            if (string.IsNullOrWhiteSpace(actor.Id)) return new DocumentAccessResult("FORBIDDEN", Guid.Empty);
            var id = document.Id;
            if (id == Guid.Empty) return new DocumentAccessResult("INVALID_ID", id);
            Validate(document);
            if (importedAssets.Length != document.Assets.Count || importedAssets.Select(a => a.Asset.Id).Distinct().Count() != importedAssets.Length ||
                importedAssets.Any(a => !document.Assets.Contains(a.Asset) || !DocumentAssetContentFormat.Matches(a.Asset, a.Content)))
                return new DocumentAccessResult("INVALID_ASSET", id);
            using var creation = await EnterCreationAsync(cancellationToken);
            bool alreadyExists = File.Exists(DatabasePath(id));
            using var lease = EnterWrite(id, cancellationToken, actor.Id);
            if (lease.Denied) return new DocumentAccessResult(QuotaExceeded, id);
            bool preserveDatabase = alreadyExists;
            try
            {
            using var connection = OpenWrite(id, lease.Limit);
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM snapshots)";
            if ((long)command.ExecuteScalar()! != 0 || IsDeleted(connection, transaction))
            {
                preserveDatabase = true;
                return new DocumentAccessResult("DOCUMENT_EXISTS", id);
            }
            EnsureStorageOwner(connection, transaction, actor.Id);
            foreach (var asset in importedAssets)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO asset_content(sha256,content) VALUES($hash,$content) ON CONFLICT(sha256) DO NOTHING";
                insert.Parameters.AddWithValue("$hash", asset.Asset.Sha256);
                insert.Parameters.AddWithValue("$content", asset.Content);
                insert.ExecuteNonQuery();
            }
            ValidateStoredAssets(connection, transaction, document);
            command.CommandText = $"INSERT INTO snapshots(revision,document,storage_schema_version) VALUES(0,$document,{StorageSchemaVersion}); INSERT INTO members(actor_id,role) VALUES($actor,'Owner');";
            command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(document));
            command.Parameters.AddWithValue("$actor", actor.Id);
            command.ExecuteNonQuery();
            var now = DateTimeOffset.UtcNow;
            WriteMetadata(connection, transaction, document, 0, now, now);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            preserveDatabase = true;
            return new DocumentAccessResult("ACCEPTED", id);
            }
            catch (Exception error) when (IsQuotaFailure(error, lease)) { return new DocumentAccessResult(QuotaExceeded, id); }
            finally
            {
                if (!preserveDatabase && File.Exists(DatabasePath(id))) File.Delete(DatabasePath(id));
            }
        }, cancellationToken);
    }

    public async ValueTask<bool> CanReadAsync(DocumentActor actor, Guid documentId, CancellationToken cancellationToken)
        => await ReadRoleAsync(actor, documentId, cancellationToken) is not null;

    public async ValueTask<bool> CanEditAsync(DocumentActor actor, Guid documentId, CancellationToken cancellationToken)
        => await ReadRoleAsync(actor, documentId, cancellationToken) is DocumentRole.Owner or DocumentRole.Editor;

    public async ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid documentId, CancellationToken cancellationToken)
        => await ReadRoleAsync(actor, documentId, cancellationToken, includeDeleted: true) is DocumentRole.Owner;

    // Reentrant authorization for this document runs in the writer's own SQLite
    // transaction. A second connection can deadlock after a large batch spills pages.
    private readonly AsyncLocal<AuthorizationRead?> authorizationRead = new();

    private sealed class AuthorizationRead(Guid documentId, SqliteConnection connection, SqliteTransaction transaction)
    {
        private readonly object gate = new();
        private bool active = true;

        public bool TryRead(Guid id, string actorId, bool includeDeleted, out DocumentRole? role)
        {
            lock (gate)
            {
                role = null;
                if (!active || id != documentId) return false;
                if (includeDeleted || !IsDeleted(connection, transaction))
                    role = ReadRole(connection, transaction, actorId);
                return true;
            }
        }

        public void Close() { lock (gate) active = false; }
    }

    private async ValueTask<CommandResult?> CheckAuthorization(Guid documentId, SqliteConnection connection,
        SqliteTransaction transaction, Func<ValueTask<CommandResult?>>? authorize)
    {
        if (authorize is null) return null;
        var previous = authorizationRead.Value;
        var scope = new AuthorizationRead(documentId, connection, transaction);
        authorizationRead.Value = scope;
        try { return await authorize(); }
        finally
        {
            scope.Close();
            authorizationRead.Value = previous;
        }
    }

    private Task<DocumentRole?> ReadRoleAsync(DocumentActor actor, Guid documentId, CancellationToken cancellationToken, bool includeDeleted = false)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        if (documentId != Guid.Empty && !string.IsNullOrWhiteSpace(actor.Id) &&
            authorizationRead.Value is { } scope && scope.TryRead(documentId, actor.Id, includeDeleted, out var role))
            return Task.FromResult(role);
        return Task.Run(() =>
        {
            if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(actor.Id) ||
                !File.Exists(Path.Combine(directory, $"{documentId:N}.sqlite"))) return null;
            using var connection = OpenRead(documentId, validateSchema: false);
            using var transaction = connection.BeginTransaction(deferred: true);
            if (!includeDeleted && IsDeleted(connection, transaction)) return null;
            return ReadRole(connection, transaction, actor.Id);
        }, cancellationToken);
    }

    private static DocumentRole? ReadRole(SqliteConnection connection, SqliteTransaction? transaction, string actorId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT role FROM members WHERE actor_id=$actor";
        command.Parameters.AddWithValue("$actor", actorId);
        return command.ExecuteScalar() is string role ? Enum.Parse<DocumentRole>(role) : null;
    }

    // Read the ACL and verify Owner access in the same read-only SQLite snapshot.
    public Task<IReadOnlyList<DocumentMemberGrant>?> ReadMembersAsync(Guid documentId, DocumentActor actor, CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<DocumentMemberGrant>?>(() =>
        {
            if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(actor.Id) || !File.Exists(DatabasePath(documentId))) return null;
            using var connection = OpenRead(documentId, validateSchema: false);
            using var transaction = connection.BeginTransaction(deferred: true);
            if (IsDeleted(connection, transaction) || ReadRole(connection, transaction, actor.Id) != DocumentRole.Owner) return null;
            var storageOwner = ReadStorageOwner(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT actor_id,role FROM members ORDER BY CASE role WHEN 'Owner' THEN 0 WHEN 'Editor' THEN 1 ELSE 2 END,actor_id";
            using var reader = command.ExecuteReader();
            var members = new List<DocumentMemberGrant>();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var memberId = reader.GetString(0);
                members.Add(new(memberId, Enum.Parse<DocumentRole>(reader.GetString(1)), memberId == storageOwner));
            }
            return members;
        }, cancellationToken);

    public Task<DocumentAccessResult> AddMemberAsync(Guid documentId, string memberId, DocumentRole role,
        DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeMemberAsync(documentId, memberId, role, actor, cancellationToken, MemberWriteMode.Add);

    public Task<DocumentAccessResult> UpdateMemberRoleAsync(Guid documentId, string memberId, DocumentRole role,
        DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeMemberAsync(documentId, memberId, role, actor, cancellationToken, MemberWriteMode.Update);

    public Task<DocumentAccessResult> SetMemberAsync(Guid documentId, string memberId, DocumentRole role,
        DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeMemberAsync(documentId, memberId, role, actor, cancellationToken);

    public Task<DocumentAccessResult> RemoveMemberAsync(Guid documentId, string memberId,
        DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeMemberAsync(documentId, memberId, null, actor, cancellationToken);

    private enum MemberWriteMode { Upsert, Add, Update }

    private Task<DocumentAccessResult> ChangeMemberAsync(Guid documentId, string memberId, DocumentRole? role,
        DocumentActor actor, CancellationToken cancellationToken, MemberWriteMode mode = MemberWriteMode.Upsert)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return Task.Run(() =>
        {
            DocumentAccessResult Result(string code) => new(code, documentId);
            if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(actor.Id) ||
                !File.Exists(Path.Combine(directory, $"{documentId:N}.sqlite"))) return Result("FORBIDDEN");
            // Only another existing Owner can explicitly accept storage ownership by
            // removing/demoting the previous storage owner. Serialize transfers, not edits.
            using var transfer = new GateLease(transferLock, cancellationToken);
            using var lease = EnterWrite(documentId, cancellationToken);
            bool transferring = role != DocumentRole.Owner && memberId == lease.Owner && actor.Id != lease.Owner;
            using var successor = transferring ? EnterSuccessorWrite(documentId, actor.Id, cancellationToken) : null;
            var denied = lease.Denied || successor?.Denied == true;
            var limit = successor?.Limit is long nextLimit && lease.Limit is long oldLimit ? Math.Min(nextLimit, oldLimit) : lease.Limit;
            try
            {
            using var connection = denied ? OpenRead(documentId) : OpenWrite(documentId, limit);
            using var transaction = connection.BeginTransaction(deferred: denied);
            if (IsDeleted(connection, transaction) || ReadRole(connection, transaction, actor.Id) != DocumentRole.Owner) return Result("FORBIDDEN");
            if (denied) return Result(QuotaExceeded);
            if (string.IsNullOrWhiteSpace(memberId)) return Result("INVALID_MEMBER");
            EnsureStorageOwner(connection, transaction, lease.Owner);
            if (role is { } value && !Enum.IsDefined(value)) return Result("INVALID_ROLE");
            var existingRole = ReadRole(connection, transaction, memberId);
            if (mode == MemberWriteMode.Add && existingRole is not null) return Result("MEMBER_EXISTS");
            if (mode == MemberWriteMode.Update && existingRole is null) return Result("MEMBER_NOT_FOUND");
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            if (role != DocumentRole.Owner && existingRole == DocumentRole.Owner)
            {
                command.CommandText = "SELECT COUNT(*) FROM members WHERE role='Owner'";
                if ((long)command.ExecuteScalar()! == 1) return Result("LAST_OWNER");
            }
            if (role != DocumentRole.Owner && memberId == lease.Owner)
            {
                if (!transferring) return Result("STORAGE_OWNER_REQUIRED");
                command.CommandText = "UPDATE storage_owner SET actor_id=$successor WHERE singleton=1";
                command.Parameters.AddWithValue("$successor", actor.Id);
                command.ExecuteNonQuery();
            }
            command.CommandText = role is null ? "DELETE FROM members WHERE actor_id=$member"
                : "INSERT INTO members(actor_id,role) VALUES($member,$role) ON CONFLICT(actor_id) DO UPDATE SET role=excluded.role";
            command.Parameters.AddWithValue("$member", memberId);
            if (role is not null) command.Parameters.AddWithValue("$role", role.ToString()!);
            command.ExecuteNonQuery();
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return Result("ACCEPTED");
            }
            catch (Exception error) when (IsQuotaFailure(error, lease)) { return Result(QuotaExceeded); }
        }, cancellationToken);
    }
}
