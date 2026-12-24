using System.Text.Json;
using FigVam.Application.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

public sealed partial class SqliteDocumentJournal : IDocumentDeletionJournal
{
    // Recovery uses only the catalog's stable membership, deletion and result tables.
    public Task<CommandResult> DeleteAsync(DeleteDocumentCommand request, DocumentActor actor,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            CommandResult Result(string code, long? revision = null) => new(request.DocumentId, request.CommandId,
                code, revision, actor.Id, null, DateTimeOffset.UtcNow,
                AffectedIds: code == "ACCEPTED" ? [request.DocumentId] : null);
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(actor.Id) || !File.Exists(Path.Combine(directory, $"{request.DocumentId:N}.sqlite")))
                return Result("FORBIDDEN");
            if (request.DocumentId == Guid.Empty || request.CommandId == Guid.Empty) return Result("INVALID_ID");
            if (request.ExpectedRevision < 0) return Result("INVALID_REVISION");
            using var lease = EnterWrite(request.DocumentId, cancellationToken);
            try
            {
            using var connection = lease.Denied ? OpenRead(request.DocumentId, validateSchema: false)
                : OpenWrite(request.DocumentId, lease.Limit, validateSchema: request.ExpectedRevision is not null);
            using var transaction = connection.BeginTransaction(deferred: lease.Denied);
            if (ReadRole(connection, transaction, actor.Id) != DocumentRole.Owner) return Result("FORBIDDEN");
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", request.CommandId.ToString());
            command.CommandText = "SELECT result FROM results WHERE command_id=$id";
            if (command.ExecuteScalar() is string original)
                return JsonSerializer.Deserialize<CommandResult>(original)!;
            if (lease.Denied) return Result(QuotaExceeded);
            EnsureStorageOwner(connection, transaction, lease.Owner);

            var deleted = IsDeleted(connection, transaction);
            var recovery = request.ExpectedRevision is null;
            CommandResult result;
            if (deleted)
                result = Result("DOCUMENT_NOT_FOUND");
            else if (recovery)
                result = HasUsableCatalogRevision(connection, transaction, request.DocumentId)
                    ? Result("REVISION_CONFLICT")
                    : Result("ACCEPTED", 0); // Recovery receipt, not a new draft revision.
            else
            {
                var revision = ReadCatalogRevision(connection, transaction);
                result = revision is null ? Result("DOCUMENT_NOT_FOUND") :
                    revision != request.ExpectedRevision ? Result("REVISION_CONFLICT") :
                    Result("ACCEPTED", checked(revision.Value + 1));
            }
            var serialized = JsonSerializer.Serialize(result);
            command.Parameters.AddWithValue("$result", serialized);
            if (result.Accepted && recovery)
            {
                // Do not write events, metadata or snapshots using an unknown storage schema.
                command.CommandText = "INSERT INTO document_deletion(singleton,revision) VALUES(1,0)";
                command.ExecuteNonQuery();
            }
            else if (result.Accepted)
            {
                command.Parameters.AddWithValue("$revision", result.Revision!.Value);
                command.Parameters.AddWithValue("$actor", actor.Id);
                command.Parameters.AddWithValue("$time", result.Timestamp.ToString("O"));
                command.Parameters.AddWithValue("$document", request.DocumentId.ToString());
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize<DocumentEvent>(new DocumentDeleted()));
                command.CommandText = $"""
                    INSERT INTO events(revision,command_id,actor_id,timestamp,type,subject_id,event_schema_version)
                    VALUES($revision,$id,$actor,$time,'DELETE_DOCUMENT',$document,{EventSchemaVersion});
                    INSERT INTO payload_events(revision,payload) VALUES($revision,$payload);
                    INSERT INTO command_history(command_id,actor_id,result,type,patch,status,history_order)
                    VALUES($id,$actor,$result,'DELETE_DOCUMENT',NULL,'RECORDED',$revision);
                    INSERT INTO document_deletion(singleton,revision) VALUES(1,$revision);
                    UPDATE document_metadata SET revision=$revision,updated_utc=$time WHERE singleton=1;
                    """;
                command.ExecuteNonQuery();
            }
            command.CommandText = "INSERT INTO results(command_id,result) VALUES($id,$result)";
            command.ExecuteNonQuery();
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            if (result.Accepted) readStates.RemoveDocument(request.DocumentId);
            return result;
            }
            catch (Exception error) when (IsQuotaFailure(error, lease)) { return Result(QuotaExceeded); }
        }, cancellationToken);

    private static bool HasUsableCatalogRevision(SqliteConnection connection, SqliteTransaction transaction, Guid id)
    {
        if (ReadSqliteSchemaVersion(connection, transaction) != SqliteSchemaVersion) return false;
        // Match the catalog's recovery rules; do not bypass revision checks on a healthy document.
        try
        {
            if (ReadMetadata(connection, transaction) is { } metadata)
            {
                ValidateCatalogIdentity(id, metadata);
                return metadata.Revision <= 9007199254740991L;
            }
        }
        catch (Exception error) when (IsCatalogReadError(error)) { }
        try { return ReadCatalogRevision(connection, transaction) is >= 0 and <= 9007199254740991L; }
        catch (Exception error) when (IsCatalogReadError(error)) { return false; }
    }
}
