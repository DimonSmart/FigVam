using System.Globalization;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

public sealed partial class SqliteDocumentJournal
{
    private sealed record CatalogMetadata(int Schema, Guid DocumentId, string Name, string ProfileId, int ProfileVersion,
        long Revision, DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

    private static void WriteMetadata(SqliteConnection connection, SqliteTransaction transaction,
        DocumentStructure document, long revision, DateTimeOffset? created, DateTimeOffset? updated)
        => WriteMetadata(connection, transaction, new(StorageSchemaVersion, document.Id, document.Name, document.Profile.Id,
            document.Profile.Version, revision, created, updated));

    private static void WriteMetadata(SqliteConnection connection, SqliteTransaction transaction, CatalogMetadata metadata)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO document_metadata(singleton,schema_version,document_id,name,profile_id,profile_version,revision,created_utc,updated_utc)
            VALUES(1,$schema,$documentId,$name,$profile,$version,$revision,$created,$updated)
            ON CONFLICT(singleton) DO UPDATE SET schema_version=excluded.schema_version,document_id=excluded.document_id,name=excluded.name,
                profile_id=excluded.profile_id,profile_version=excluded.profile_version,revision=excluded.revision,
                updated_utc=excluded.updated_utc
            """;
        command.Parameters.AddWithValue("$schema", metadata.Schema);
        command.Parameters.AddWithValue("$documentId", metadata.DocumentId.ToString("D"));
        command.Parameters.AddWithValue("$name", metadata.Name);
        command.Parameters.AddWithValue("$profile", metadata.ProfileId);
        command.Parameters.AddWithValue("$version", metadata.ProfileVersion);
        command.Parameters.AddWithValue("$revision", metadata.Revision);
        command.Parameters.AddWithValue("$created", (object?)metadata.CreatedAt?.ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated", (object?)metadata.UpdatedAt?.ToString("O") ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static DateTimeOffset? ReadDate(SqliteDataReader reader, int column)
        => reader.IsDBNull(column) ? null : DateTimeOffset.Parse(reader.GetString(column), CultureInfo.InvariantCulture);

    private static CatalogMetadata? ReadMetadata(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT schema_version,document_id,name,profile_id,profile_version,revision,created_utc,updated_utc FROM document_metadata WHERE singleton=1";
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetInt32(0), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3),
            reader.GetInt32(4), reader.GetInt64(5), ReadDate(reader, 6), ReadDate(reader, 7)) : null;
    }

    private static void ValidateCatalogIdentity(Guid id, CatalogMetadata metadata)
    {
        if (id != metadata.DocumentId || metadata.Revision < 0)
            throw new InvalidDataException("Document catalog identity or revision is invalid.");
    }

    private DocumentListItem CatalogItem(Guid id, DocumentRole role, CatalogMetadata metadata)
    {
        ValidateCatalogIdentity(id, metadata);
        return new(id, metadata.Name, role.ToString())
        {
            StorageSchemaVersion = metadata.Schema, ProfileId = metadata.ProfileId,
            ProfileVersion = metadata.ProfileVersion, CurrentProfileVersion = profile.Identity.Version,
            Revision = metadata.Revision, CreatedAt = metadata.CreatedAt, UpdatedAt = metadata.UpdatedAt,
            CompatibilityIssue = metadata.Schema != StorageSchemaVersion ? "UNSUPPORTED_STORAGE_SCHEMA" :
                PortableUiProfileResolver.Validate(new(metadata.ProfileId, metadata.ProfileVersion), profile)?.Code
        };
    }

    private static long? ReadCatalogRevision(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT MAX((SELECT MAX(revision) FROM snapshots),COALESCE((SELECT MAX(revision) FROM events),0))
            """;
        return command.ExecuteScalar() is long revision ? revision : null;
    }
}
