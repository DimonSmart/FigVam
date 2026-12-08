using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

public sealed partial class SqliteDocumentJournal
{
    // These are independent of one another, Portable UI Profile and export formats.
    private const int SqliteSchemaVersion = 1;
    private const int StorageSchemaVersion = 3; // Typed durable batch results replace the former wire JSON payload.
    private const int EventSchemaVersion = 1;

    private static long ReadSqliteSchemaVersion(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        return (long)command.ExecuteScalar()!;
    }

    private static void RequireSqliteSchemaVersion(long version)
    {
        if (version != SqliteSchemaVersion)
            throw new DocumentPersistenceVersionException("UNSUPPORTED_SQLITE_SCHEMA", version, SqliteSchemaVersion);
    }

    private static void RequireStorageSchemaVersion(long version)
    {
        if (version != StorageSchemaVersion)
            throw new DocumentPersistenceVersionException("UNSUPPORTED_STORAGE_SCHEMA", version, StorageSchemaVersion);
    }

    private static void RequireEventSchemaVersion(long version)
    {
        if (version != EventSchemaVersion)
            throw new DocumentPersistenceVersionException("UNSUPPORTED_EVENT_SCHEMA", version, EventSchemaVersion);
    }

    private static void RequireDocumentStorage(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // A newly initialized, empty database has no document yet.
        command.CommandText = """
            SELECT COALESCE((SELECT schema_version FROM document_metadata WHERE singleton=1),
                CASE WHEN EXISTS(SELECT 1 FROM snapshots) THEN 0 END)
            """;
        if (command.ExecuteScalar() is long version) RequireStorageSchemaVersion(version);
    }
}
