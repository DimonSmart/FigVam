using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace FigVam.Infrastructure.Documents;

// All server instances must use this same local durable directory. SQLite's file locks,
// rather than process-local locks or caches, establish the authoritative document stream.
public sealed partial class SqliteDocumentJournal
    : IDocumentCommandResultReader, IDocumentCommandJournal, IDocumentBatchJournal, IDocumentEventJournal, IDocumentVersionStore, IDocumentCommandHistoryStore, IDocumentStateReader, IDocumentAssetStore, IDocumentAssetUploadResultReader
{
    private static readonly string EventProjection = $"""
        SELECT e.revision,e.type,e.subject_id,s.screen_id,n.node_id,n.kind,m.parent_id,m.position,
            e.command_id,e.actor_id,r.document,c.payload,p.property,p.value,d.payload,
            CASE WHEN e.event_schema_version={EventSchemaVersion}
                THEN COALESCE(json_extract(command_result.result, '$.Source'), 'UI') END, e.event_schema_version
        FROM events e
        LEFT JOIN screen_events s ON s.revision=e.revision
        LEFT JOIN node_events n ON n.revision=e.revision
        LEFT JOIN move_events m ON m.revision=e.revision
        LEFT JOIN restore_events r ON r.revision=e.revision
        LEFT JOIN compensation_events c ON c.revision=e.revision
        LEFT JOIN property_events p ON p.revision=e.revision
        LEFT JOIN payload_events d ON d.revision=e.revision
        LEFT JOIN results command_result ON command_result.command_id=e.command_id
        """;
    private static readonly JsonSerializerOptions SavedVersionReadOptions = new()
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };
    private const int SnapshotInterval = 32;
    private const int MaxReconnectEvents = 100;
    private const int MaxReconnectPayloadBytes = 1024 * 1024;
    private readonly string directory;
    private readonly INodeProfile profile;
    private readonly DocumentEventApplier eventApplier;
    private readonly DocumentStateCache readStates = new();

    public SqliteDocumentJournal(string directory, INodeProfile profile, long? quotaBytes = null)
    {
        this.directory = Path.GetFullPath(directory);
        this.profile = profile;
        this.quotaBytes = quotaBytes;
        eventApplier = new DocumentEventApplier(profile);
        Directory.CreateDirectory(this.directory);
    }

    private SqliteConnection OpenRead(Guid id, bool validateSchema = true)
        => Open(id, SqliteOpenMode.ReadOnly, validateSchema);
    private SqliteConnection OpenWrite(Guid id, long? limit = null, bool validateSchema = true)
        => Open(id, SqliteOpenMode.ReadWriteCreate, validateSchema, limit);
    private SqliteConnection OpenMaintenance(Guid id, bool validateSchema = true)
        => Open(id, SqliteOpenMode.ReadWrite, validateSchema);
    private SqliteConnection Open(Guid id, SqliteOpenMode mode, bool validateSchema, long? limit = null)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, $"{id:N}.sqlite"), Pooling = false,
            DefaultTimeout = 30,
            Mode = mode
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL";
            command.ExecuteNonQuery();
            if (mode != SqliteOpenMode.ReadOnly) ApplyPageLimit(connection, limit);
            if (!validateSchema) return connection;

            var physicalVersion = ReadSqliteSchemaVersion(connection);
            if (physicalVersion == SqliteSchemaVersion) return connection;
            if (mode != SqliteOpenMode.ReadWriteCreate) RequireSqliteSchemaVersion(physicalVersion);
            if (physicalVersion != 0) RequireSqliteSchemaVersion(physicalVersion);

            // Only a genuinely empty database may be initialized. Recheck under the
            // writer lock, so concurrent first opens cannot race schema creation.
            using var transaction = connection.BeginTransaction(deferred: false);
            command.Transaction = transaction;
            physicalVersion = ReadSqliteSchemaVersion(connection, transaction);
            if (physicalVersion == SqliteSchemaVersion)
            {
                transaction.Commit();
                return connection;
            }
            if (physicalVersion != 0) RequireSqliteSchemaVersion(physicalVersion);
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE name NOT LIKE 'sqlite_%')";
            if ((long)command.ExecuteScalar()! != 0) RequireSqliteSchemaVersion(physicalVersion);

            command.CommandText = $"""
                CREATE TABLE IF NOT EXISTS document_deletion(singleton INTEGER PRIMARY KEY CHECK(singleton=1), revision INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS asset_content(sha256 TEXT PRIMARY KEY, content BLOB NOT NULL);
                CREATE TABLE IF NOT EXISTS members(actor_id TEXT PRIMARY KEY, role TEXT NOT NULL CHECK(role IN ('Owner','Editor','Viewer')));
                CREATE TABLE IF NOT EXISTS command_history(command_id TEXT PRIMARY KEY, actor_id TEXT NOT NULL, result TEXT NOT NULL,
                    type TEXT NOT NULL, patch TEXT, status TEXT NOT NULL, history_order INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS command_history_groups(command_id TEXT PRIMARY KEY, group_id TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS compensation_events(revision INTEGER PRIMARY KEY, payload TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS user_versions(version_id TEXT PRIMARY KEY, revision INTEGER NOT NULL UNIQUE, payload TEXT NOT NULL, sha256 BLOB NOT NULL, storage_schema_version INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS snapshots(revision INTEGER PRIMARY KEY, document TEXT NOT NULL, storage_schema_version INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS document_metadata(
                    singleton INTEGER PRIMARY KEY CHECK(singleton=1), schema_version INTEGER NOT NULL,
                    document_id TEXT NOT NULL, name TEXT NOT NULL, profile_id TEXT NOT NULL, profile_version INTEGER NOT NULL,
                    revision INTEGER NOT NULL, created_utc TEXT, updated_utc TEXT);
                CREATE TABLE IF NOT EXISTS results(command_id TEXT PRIMARY KEY, result TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS events(revision INTEGER PRIMARY KEY, command_id TEXT NOT NULL UNIQUE,
                    actor_id TEXT NOT NULL, timestamp TEXT NOT NULL, type TEXT NOT NULL, subject_id TEXT NOT NULL, event_schema_version INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS screen_events(revision INTEGER PRIMARY KEY, screen_id TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS node_events(revision INTEGER PRIMARY KEY, node_id TEXT NOT NULL, kind TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS restore_events(revision INTEGER PRIMARY KEY, document TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS payload_events(revision INTEGER PRIMARY KEY, payload TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS property_events(revision INTEGER PRIMARY KEY, property TEXT NOT NULL, value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS move_events(revision INTEGER PRIMARY KEY, parent_id TEXT NOT NULL, position INTEGER NOT NULL);
                PRAGMA user_version={SqliteSchemaVersion};
                """;
            command.ExecuteNonQuery();
            transaction.Commit();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    // Storage-level seed for validated imports and tests; does not grant application access.
    public Task InitializeAsync(DocumentStructure document, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            Validate(document);
            using var connection = OpenWrite(document.Id);
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO snapshots(revision,document,storage_schema_version) VALUES(0,$document,{StorageSchemaVersion})";
            command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(document));
            command.ExecuteNonQuery();
            var now = DateTimeOffset.UtcNow;
            WriteMetadata(connection, transaction, document, 0, now, now);
            transaction.Commit();
        }, cancellationToken);

    public async Task<DocumentState?> ReadAsync(Guid documentId, CancellationToken cancellationToken = default)
        => (await ReadAsync(documentId, revision: null, cancellationToken)).State;

    public Task<DocumentStateReadResult> ReadAsync(Guid documentId, long? revision, CancellationToken cancellationToken = default)
        => Task.Run(() => ReadCommittedState(documentId, revision, cancellationToken), cancellationToken)
            .WaitAsync(cancellationToken);

    private Task<DocumentStateReadResult> ReadCommittedState(Guid documentId, long? revision, CancellationToken cancellationToken)
    {
        if (revision < 0) return Task.FromResult(new DocumentStateReadResult("INVALID_REVISION"));
        if (!File.Exists(DatabasePath(documentId))) return Task.FromResult(new DocumentStateReadResult("DOCUMENT_NOT_FOUND"));
        using var connection = OpenRead(documentId);
        using var transaction = connection.BeginTransaction(deferred: true);
        if (ReadActiveRevision(connection, transaction, documentId) is not long currentRevision)
            return Task.FromResult(new DocumentStateReadResult("DOCUMENT_NOT_FOUND"));
        if (revision > currentRevision) return Task.FromResult(new DocumentStateReadResult("INVALID_REVISION"));
        cancellationToken.ThrowIfCancellationRequested();
        if (revision is long historicalRevision && !HasHistoricalRecoveryRange(connection, transaction, historicalRevision))
            return Task.FromResult(new DocumentStateReadResult("REVISION_UNAVAILABLE"));

        // The winner recovers synchronously against this exact SQLite snapshot. Waiters
        // can dispose their own transactions and await the revision's immutable result.
        return ReadStateResult(RecoverReadState(connection, transaction, documentId, revision ?? currentRevision),
            historical: revision is not null);
    }

    private long? ReadActiveRevision(SqliteConnection connection, SqliteTransaction transaction, Guid documentId)
    {
        if (IsDeleted(connection, transaction))
        {
            readStates.RemoveDocument(documentId);
            return null;
        }
        RequireDocumentStorage(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT MAX(revision) FROM (
                SELECT MAX(revision) AS revision FROM snapshots
                UNION ALL SELECT MAX(revision) FROM events)
            """;
        return command.ExecuteScalar() is long revision ? revision : null;
    }

    private static bool HasHistoricalRecoveryRange(SqliteConnection connection, SqliteTransaction transaction, long revision,
        long maxReplayEvents = long.MaxValue)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // A revision is immutable, but its recovery snapshot and event range can be pruned.
        // The event primary key guarantees that a full range has no gaps or duplicate revisions.
        command.CommandText = """
            WITH snapshot AS (SELECT MAX(revision) AS revision FROM snapshots WHERE revision <= $target)
            SELECT EXISTS (
                SELECT 1 FROM snapshot
                WHERE revision IS NOT NULL AND $target - revision <= $maxReplayEvents AND $target - revision = (
                    SELECT COUNT(*) FROM events WHERE events.revision > snapshot.revision AND events.revision <= $target
                )
            )
            """;
        command.Parameters.AddWithValue("$target", revision);
        command.Parameters.AddWithValue("$maxReplayEvents", maxReplayEvents);
        return (long)command.ExecuteScalar()! != 0;
    }

    private Task<DocumentStateReadResult?> RecoverReadState(SqliteConnection connection, SqliteTransaction transaction, Guid documentId, long revision)
        => readStates.GetOrRecover(documentId, revision, () => Recover(connection, transaction, documentId, revision));

    private static async Task<DocumentStateReadResult> ReadStateResult(Task<DocumentStateReadResult?> recovery, bool historical)
    {
        try
        {
            return await recovery ?? new(historical ? "REVISION_UNAVAILABLE" : "DOCUMENT_NOT_FOUND");
        }
        catch (Exception error) when (historical && error is InvalidDataException or JsonException)
        {
            return new("REVISION_UNAVAILABLE");
        }
    }

    public Task<DocumentReconnectResult> ReadEventsAsync(Guid documentId, long lastSeenRevision,
        CancellationToken cancellationToken = default)
        => Task.Run(async () =>
        {
            if (documentId == Guid.Empty) return new DocumentReconnectResult("INVALID_ID");
            if (lastSeenRevision < 0) return new DocumentReconnectResult("INVALID_REVISION");
            if (!File.Exists(DatabasePath(documentId))) return new DocumentReconnectResult("DOCUMENT_NOT_FOUND");
            using var connection = OpenRead(documentId);
            // Recovery and event selection share one read transaction, including during concurrent commits.
            using var transaction = connection.BeginTransaction(deferred: true);
            if (ReadActiveRevision(connection, transaction, documentId) is not long currentRevision)
                return new DocumentReconnectResult("DOCUMENT_NOT_FOUND");
            cancellationToken.ThrowIfCancellationRequested();
            var read = await RecoverReadState(connection, transaction, documentId, currentRevision).WaitAsync(cancellationToken);
            var state = read?.State;
            if (state is null) return new DocumentReconnectResult("DOCUMENT_NOT_FOUND");
            if (lastSeenRevision > state.Revision) return new DocumentReconnectResult("INVALID_REVISION");
            if (state.Revision - lastSeenRevision > MaxReconnectEvents)
                return new DocumentReconnectResult("SNAPSHOT", state.Revision, Snapshot: state);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = EventProjection + " WHERE e.revision>$revision AND e.revision<=$current ORDER BY e.revision";
            command.Parameters.AddWithValue("$revision", lastSeenRevision);
            command.Parameters.AddWithValue("$current", state.Revision);
            using var reader = command.ExecuteReader();
            var events = new List<CommittedDocumentEvent>();
            var revision = lastSeenRevision;
            var payloadBytes = 0;
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.GetInt64(0) != revision + 1)
                    return new DocumentReconnectResult("SNAPSHOT", state.Revision, Snapshot: state);
                var payload = ReadEvent(reader);
                payloadBytes += JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType()).Length;
                if (payloadBytes > MaxReconnectPayloadBytes)
                    return new DocumentReconnectResult("SNAPSHOT", state.Revision, Snapshot: state);
                events.Add(new(documentId, ++revision, Guid.Parse(reader.GetString(8)),
                    reader.GetString(9), reader.GetString(1), payload) { Source = reader.GetString(15) });
            }
            reader.Close();
            if (revision != state.Revision)
                return new DocumentReconnectResult("SNAPSHOT", state.Revision, Snapshot: state);
            var annotated = await AnnotateReconnect(connection, transaction, read!, lastSeenRevision, events, cancellationToken);
            return new DocumentReconnectResult("EVENTS", state.Revision, annotated);
        }, cancellationToken).WaitAsync(cancellationToken);

    private async Task<IReadOnlyList<CommittedDocumentEvent>> AnnotateReconnect(SqliteConnection connection,
        SqliteTransaction transaction, DocumentStateReadResult read, long lastSeenRevision,
        IReadOnlyList<CommittedDocumentEvent> events, CancellationToken cancellationToken)
    {
        if (!DocumentChangeImpact.NeedsHistoricalAnalysis(events)) return DocumentChangeImpact.Annotate(events, read);

        var state = read.State!;
        var documentId = state.Document.Id;
        try
        {
            // Multi-event analysis replays at most one snapshot interval to obtain
            // the base, then walks the already bounded response once in memory.
            if (events.Count > 1 && !HasHistoricalRecoveryRange(connection, transaction, lastSeenRevision, SnapshotInterval))
                return WithoutHistoricalImpact("base-revision-unavailable", DocumentChangeImpact.Annotate(events, read));
            var previous = await RecoverReadState(connection, transaction, documentId, lastSeenRevision).WaitAsync(cancellationToken);
            if (previous?.State is not { } baseState)
                return WithoutHistoricalImpact("base-revision-unavailable", DocumentChangeImpact.Annotate(events, read));

            var before = new DocumentChangeImpact.RevisionImpact(previous);
            if (events.Count == 1)
                return [new DocumentChangeImpact.RevisionImpact(read).Annotate(events[0], before)];

            var document = baseState.Document;
            var annotated = new CommittedDocumentEvent[events.Count];
            for (var index = 0; index < events.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var change = events[index];
                // The commit path already validated each revision and proved that
                // this same replay reproduces its state.
                document = eventApplier.Apply(document, change.Payload, documentId, validateIntermediate: false);
                var current = new DocumentStateReadResult("OK", new(document, change.Revision));
                var after = new DocumentChangeImpact.RevisionImpact(current);
                annotated[index] = after.Annotate(change, before);
                before = after;
            }
            return DocumentStructuralEquality.Equal(document, state.Document)
                ? annotated
                : WithoutHistoricalImpact("replay-state-mismatch", events);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or PortableUiProfileException or
            InvalidOperationException or ArgumentOutOfRangeException)
        {
            return WithoutHistoricalImpact("historical-replay-unavailable", events);
        }

        static IReadOnlyList<CommittedDocumentEvent> WithoutHistoricalImpact(string reason, IReadOnlyList<CommittedDocumentEvent> changes)
        {
            Activity.Current?.SetTag("figvam.reconnect.impact_fallback", reason);
            return changes;
        }
    }

    // One registry governs full polymorphic payloads on both write and recovery.
    // The few older normalized encodings below retain their exact on-disk format.
    private static readonly IReadOnlyDictionary<string, Type> PayloadEventTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["EXECUTE_BATCH"] = typeof(BatchApplied),
        ["SET_NODE_PROPERTIES"] = typeof(NodePropertiesSet),
        ["RENAME_DOCUMENT"] = typeof(DocumentRenamed),
        ["UPLOAD_ASSET"] = typeof(AssetAdded),
        ["DELETE_PAGE"] = typeof(PageDeleted),
        ["DELETE_SCREEN"] = typeof(ScreenDeleted),
        ["EDIT_GUIDES"] = typeof(GuidesEdited),
        ["CREATE_SCENARIO"] = typeof(ScenarioChanged),
        ["UPDATE_SCENARIO"] = typeof(ScenarioChanged),
        ["DELETE_SCENARIO"] = typeof(ScenarioChanged),
        ["DUPLICATE_SCREEN"] = typeof(ScreenDuplicated),
        ["ADD_SCREEN_VARIANT"] = typeof(ScreenVariantChanged),
        ["SET_SCREEN_VARIANT_OVERRIDE"] = typeof(ScreenVariantChanged),
        ["REMOVE_SCREEN_VARIANT_OVERRIDE"] = typeof(ScreenVariantChanged),
        ["SET_SCREEN_VARIANT_PROPERTIES"] = typeof(ScreenVariantChanged),
        ["EDIT_SCREEN_BREAKPOINT"] = typeof(ScreenVariantChanged),
        ["DELETE_SCREEN_BREAKPOINT"] = typeof(ScreenVariantChanged),
        ["IMPORT_DESIGN_TOKENS"] = typeof(TokensImported),
        ["SET_NODE_REPEATER"] = typeof(NodeRepeaterSet),
        ["BIND_NODE_DATA"] = typeof(NodeDataBindingSet),
        ["UNBIND_NODE_DATA"] = typeof(NodeDataBindingSet),
        ["SET_DATASET_CONNECTOR"] = typeof(DatasetConnectorSet),
        ["REMOVE_DATASET_CONNECTOR"] = typeof(DatasetConnectorSet),
        ["RENAME_DATASET"] = typeof(DatasetRenamed),
        ["DELETE_DATASET"] = typeof(DatasetDeleted),
        ["ADD_DATASET"] = typeof(DatasetAdded),
        ["REPLACE_DATASET_FIXTURE"] = typeof(DatasetFixtureReplaced),
        ["DELETE_COMPONENT_DEFINITION"] = typeof(ComponentDefinitionDeleted),
        ["SET_COMPONENT_VARIANT_PARAMETER_CHANGE"] = typeof(ComponentVariantParameterChangeSet),
        ["REMOVE_COMPONENT_VARIANT_PARAMETER_CHANGE"] = typeof(ComponentVariantParameterChangeSet),
        ["SET_COMPONENT_PARAMETER_DEFAULT"] = typeof(ComponentParameterDefaultSet),
        ["ADD_COMPONENT_SLOT"] = typeof(ComponentSlotAdded),
        ["SET_COMPONENT_SLOT_CONTENT"] = typeof(ComponentSlotContentSet),
        ["ADD_COMPONENT_VARIANT"] = typeof(ComponentVariantAdded),
        ["SET_COMPONENT_INSTANCE_VARIANT"] = typeof(ComponentInstanceVariantSet),
        ["SET_COMPONENT_PARAMETER_OVERRIDE"] = typeof(ComponentParameterOverrideSet),
        ["ADD_COMPONENT_PARAMETER"] = typeof(ComponentParameterAdded),
        ["DETACH_COMPONENT_INSTANCE"] = typeof(ComponentInstanceDetached),
        ["INSERT_COMPONENT_INSTANCE"] = typeof(ComponentInstanceInserted),
        ["ADD_COMPONENT_DEFINITION"] = typeof(ComponentDefinitionAdded),
        ["ADD_TOKEN"] = typeof(TokenAdded),
        ["DELETE_TOKEN"] = typeof(TokenDeleted),
        ["RENAME_TOKEN"] = typeof(TokenRenamed),
        ["SET_TOKEN_VALUE"] = typeof(TokenValueSet),
        ["UPSERT_STYLE"] = typeof(StyleUpserted),
        ["DELETE_STYLE"] = typeof(StyleDeleted),
        ["REMOVE_NODE_PROPERTIES"] = typeof(NodePropertiesRemoved),
        ["SET_NODE_NAME"] = typeof(NodeNameSet),
        ["SET_NODE_SEMANTIC_KEY"] = typeof(NodeSemanticKeySet),
        ["RENAME_PAGE"] = typeof(PageRenamed),
        ["RENAME_SCREEN"] = typeof(ScreenRenamed),
        ["ADD_SCREEN"] = typeof(ScreenAdded),
        ["RESIZE_SCREEN"] = typeof(ScreenResized)
    };

    private static bool HasPayload(DocumentEvent payload, string eventType)
    {
        if (payload is NodeAdded added) return added.Properties is not null || added.Name is not null;
        if (payload is PageAdded page) return page.Name is not null;
        if (payload is NodePropertySet or NodeMoved or NodeDeleted or VersionRestored or VersionSaved or HistoryCompensated)
            return false;
        // A tombstone is not replayed as part of a live document.
        if (payload is DocumentDeleted) return true;
        if (!PayloadEventTypes.TryGetValue(eventType, out var type) || payload.GetType() != type)
            throw new InvalidOperationException("Unregistered document event payload.");
        return true;
    }

    private static DocumentEvent ReadPayload(SqliteDataReader reader, Type type)
    {
        var payload = JsonSerializer.Deserialize<DocumentEvent>(reader.GetString(14));
        return payload?.GetType() == type
            ? payload : throw new InvalidDataException("Invalid document event payload type.");
    }

    private static DocumentEvent ReadEvent(SqliteDataReader reader)
    {
        RequireEventSchemaVersion(reader.GetInt64(16));
        var subjectId = Guid.Parse(reader.GetString(2));
        return reader.GetString(1) switch
        {
            "EXECUTE_BATCH" when !reader.IsDBNull(14)
                => JsonSerializer.Deserialize<DocumentEvent>(reader.GetString(14)) is BatchApplied batch
                    ? batch : throw new InvalidDataException("Invalid batch payload."),
            "SET_NODE_PROPERTIES" when !reader.IsDBNull(14)
                => JsonSerializer.Deserialize<DocumentEvent>(reader.GetString(14)) is NodePropertiesSet properties &&
                    properties.NodeId == subjectId && properties.Properties is { Count: > 0 }
                    ? properties : throw new InvalidDataException("Invalid node properties event."),
            var type when !reader.IsDBNull(14) && PayloadEventTypes.TryGetValue(type, out var payloadType)
                => ReadPayload(reader, payloadType),
            "SET_NODE_PROPERTY" when !reader.IsDBNull(12) && !reader.IsDBNull(13)
                => new NodePropertySet(subjectId, reader.GetString(12), JsonSerializer.Deserialize<NodePropertyValue>(reader.GetString(13))
                    ?? throw new InvalidDataException("Missing property value.")),
            "UNDO" or "REDO" when !reader.IsDBNull(11)
                => JsonSerializer.Deserialize<HistoryCompensated>(reader.GetString(11))
                    ?? throw new InvalidDataException("Missing compensation payload."),
            "RESTORE_VERSION" when reader.IsDBNull(3) && reader.IsDBNull(4) && reader.IsDBNull(6) && !reader.IsDBNull(10)
                => new VersionRestored(subjectId, JsonSerializer.Deserialize<DocumentStructure>(reader.GetString(10))
                    ?? throw new InvalidDataException("Missing restored document.")),
            "SAVE_VERSION" when reader.IsDBNull(3) && reader.IsDBNull(4) && reader.IsDBNull(6)
                => new VersionSaved(subjectId),
            "ADD_PAGE" when reader.IsDBNull(3) && reader.IsDBNull(4) && reader.IsDBNull(6)
                => reader.IsDBNull(14) ? new PageAdded(subjectId)
                    : JsonSerializer.Deserialize<DocumentEvent>(reader.GetString(14)) is PageAdded page && page.PageId == subjectId
                        ? page : throw new InvalidDataException("Invalid page creation payload."),
            "ADD_NODE" when reader.IsDBNull(3) && !reader.IsDBNull(4) && !reader.IsDBNull(5) && reader.IsDBNull(6)
                => ReadNodeAdded(reader, subjectId),
            "MOVE_NODE" when reader.IsDBNull(3) && reader.IsDBNull(4) && !reader.IsDBNull(6) && !reader.IsDBNull(7)
                => new NodeMoved(subjectId, Guid.Parse(reader.GetString(6)), reader.GetInt32(7)),
            "DELETE_NODE" when reader.IsDBNull(3) && reader.IsDBNull(4) && reader.IsDBNull(6)
                => new NodeDeleted(subjectId),
            _ => throw new InvalidDataException("Invalid document event type or payload.")
        };
    }

    private static NodeAdded ReadNodeAdded(SqliteDataReader reader, Guid parentId)
    {
        var nodeId = Guid.Parse(reader.GetString(4));
        var kind = reader.GetString(5);
        if (reader.IsDBNull(14)) return new(parentId, nodeId, kind);
        var payload = reader.GetString(14);
        using var json = JsonDocument.Parse(payload);
        // Legacy node events stored only their property map. New named events use the
        // same polymorphic event payload as the other metadata-bearing events.
        if (json.RootElement.TryGetProperty("payloadType", out var discriminator) &&
            discriminator.ValueKind == JsonValueKind.String)
            return JsonSerializer.Deserialize<DocumentEvent>(payload) is NodeAdded node &&
                node.ParentId == parentId && node.NodeId == nodeId && node.Kind == kind
                ? node : throw new InvalidDataException("Invalid node creation payload.");
        return new(parentId, nodeId, kind,
            JsonSerializer.Deserialize<ImmutableSortedDictionary<string, NodePropertyValue>>(payload)
                ?? throw new InvalidDataException("Missing initial node properties."));
    }

    public async Task<CommandResult?> ReadResultAsync(Guid documentId, Guid commandId, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        if (!await CanEditAsync(actor, documentId, cancellationToken)) return null;
        using var connection = OpenRead(documentId);
        using var transaction = connection.BeginTransaction(deferred: true);
        RequireDocumentStorage(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT results.result,events.type FROM results LEFT JOIN events ON events.command_id=results.command_id
            WHERE results.command_id=$id
            """;
        command.Parameters.AddWithValue("$id", commandId.ToString());
        using var stored = command.ExecuteReader();
        if (!stored.Read()) return null;
        var result = JsonSerializer.Deserialize<CommandResult>(stored.GetString(0));
        return result is { CommandKind: null } && !stored.IsDBNull(1)
            ? result with { LegacyEventType = stored.GetString(1) }
            : result;
    }

    public async Task<bool> IsAssetUploadResultAsync(CommandResult result, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        if (!result.Accepted || result.ActorId != actor.Id || result.Revision is not { } revision ||
            result.AffectedIds is not { Count: 1 } affected ||
            !await CanEditAsync(actor, result.DocumentId, cancellationToken)) return false;
        using var connection = OpenRead(result.DocumentId);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM events WHERE command_id=$id AND type='UPLOAD_ASSET'
                AND actor_id=$actor AND revision=$revision AND subject_id=$asset)
            """;
        command.Parameters.AddWithValue("$id", result.CommandId.ToString());
        command.Parameters.AddWithValue("$actor", actor.Id);
        command.Parameters.AddWithValue("$revision", revision);
        command.Parameters.AddWithValue("$asset", affected[0].ToString());
        if ((long)command.ExecuteScalar()! != 0) return true;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='asset_upload_receipts')";
        if ((long)command.ExecuteScalar()! == 0) return false;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM asset_upload_receipts WHERE command_id=$id AND actor_id=$actor AND revision=$revision AND subject_id=$asset)";
        return (long)command.ExecuteScalar()! != 0;
    }

    public Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, DocumentChange> apply, CancellationToken cancellationToken = default,
        Func<ValueTask<CommandResult?>>? authorize = null)
        => ExecuteCoreAsync(documentId, commandId, (state, version, history) => Task.FromResult(apply(state, version, history)), cancellationToken, authorize);

    public Task<CommandResult> ExecuteBatchAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Task<DocumentChange>> apply, CancellationToken cancellationToken,
        Func<ValueTask<CommandResult?>> authorize)
        => ExecuteCoreAsync(documentId, commandId, (state, _, _) => apply(state), cancellationToken, authorize);

    private Task<CommandResult> ExecuteCoreAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, Task<DocumentChange>> apply,
        CancellationToken cancellationToken, Func<ValueTask<CommandResult?>>? authorize)
        => Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            CommandResult Full() => new(documentId, commandId, QuotaExceeded, null, "", null, DateTimeOffset.UtcNow);
            if (!File.Exists(DatabasePath(documentId))) return new(documentId, commandId, "DOCUMENT_NOT_FOUND", null, "", null, DateTimeOffset.UtcNow);
            using var lease = EnterWrite(documentId, cancellationToken);
            try
            {
            using var connection = lease.Denied ? OpenRead(documentId) : OpenWrite(documentId, lease.Limit);
            // BEGIN IMMEDIATE takes the cross-process writer lock before recovery or deduplication.
            using var transaction = connection.BeginTransaction(deferred: lease.Denied);
            var transactionStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var committedTransaction = false;
            try
            {
            if (await CheckAuthorization(documentId, connection, transaction, authorize) is { } denial) return denial;
            RequireDocumentStorage(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT result FROM results WHERE command_id=$id";
            command.Parameters.AddWithValue("$id", commandId.ToString());
            if (command.ExecuteScalar() is string original)
                return JsonSerializer.Deserialize<CommandResult>(original)!;
            if (lease.Denied) return Full();
            EnsureStorageOwner(connection, transaction, lease.Owner);

            var previous = ReadActiveRevision(connection, transaction, documentId) is long committedRevision
                ? (await RecoverReadState(connection, transaction, documentId, committedRevision))?.State : null;
            var change = await apply(previous, versionId =>
            {
                try { return ReadVersion(connection, transaction, documentId, versionId); }
                catch (InvalidDataException) { return new("INVALID_VERSION"); }
            }, actorId => ReadHistory(connection, transaction, actorId));
            if (change.Result.DocumentId != documentId || change.Result.CommandId != commandId)
                throw new InvalidOperationException("Command result identity mismatch.");
            if (previous is not null && change.State is { } proposed && !change.IsLibraryMutation &&
                change.Event is not (HistoryCompensated or VersionRestored or DocumentDeleted) &&
                !InstalledLibraries.AllowsOrdinaryEdit(previous.Document, proposed.Document))
                change = new(new(documentId, commandId, "LIBRARY_READ_ONLY", previous.Revision,
                    change.Result.ActorId, null, change.Result.Timestamp,
                    Explanation: "Installed library definitions and resources are read-only. Detach the library to edit them.")
                    { Source = change.Result.Source, CommandKind = change.Result.CommandKind }, null);
            if (change.State is { } next)
            {
                if (!change.Result.Accepted || previous is null || next.Revision != checked(previous.Revision + 1) ||
                    next.Document.Id != documentId || change.Result.Revision != next.Revision)
                    throw new InvalidOperationException("Invalid document transaction.");
                Validate(next.Document);
                if (change.Event is not null and not DocumentDeleted &&
                    !DocumentStructuralEquality.Equal(eventApplier.Apply(previous.Document, change.Event, documentId, validateIntermediate: false), next.Document))
                    throw new InvalidOperationException("Document event does not reproduce the accepted state.");
                var (eventType, subjectId, screenId, nodeId, kind) = change.Event switch
                {
                    BatchApplied
                        => ("EXECUTE_BATCH", documentId, (Guid?)null, (Guid?)null, (string?)null),
                    DocumentDeleted => ("DELETE_DOCUMENT", documentId, (Guid?)null, (Guid?)null, (string?)null),
                    HistoryCompensated compensation when change.Version is null
                        => (compensation.IsRedo ? "REDO" : "UNDO", compensation.TargetCommandId, (Guid?)null, (Guid?)null, (string?)null),
                    VersionRestored restored when change.Version is null && change.Result.VersionId == restored.VersionId
                        => ("RESTORE_VERSION", restored.VersionId, (Guid?)null, (Guid?)null, (string?)null),
                    VersionSaved saved when change.Result.VersionId == saved.VersionId && change.Version is not null
                        => ("SAVE_VERSION", saved.VersionId, (Guid?)null, (Guid?)null, (string?)null),
                    AssetAdded asset => ("UPLOAD_ASSET", asset.Asset.Id, (Guid?)null, (Guid?)null, (string?)null),
                    PageDeleted page when change.Result.PageId == page.PageId
                        => ("DELETE_PAGE", page.PageId, (Guid?)null, (Guid?)null, (string?)null),
                    ScreenDeleted screen when change.Result.ScreenId == screen.ScreenId
                        => ("DELETE_SCREEN", screen.ScreenId, (Guid?)null, (Guid?)null, (string?)null),
                    PageAdded page when change.Version is null && change.Result.PageId == page.PageId && change.Result.ScreenId is null
                        => ("ADD_PAGE", page.PageId, (Guid?)null, (Guid?)null, (string?)null),
                    ScreenAdded screen when change.Result.PageId == screen.PageId && change.Result.ScreenId == screen.ScreenId
                        => ("ADD_SCREEN", screen.PageId, (Guid?)screen.ScreenId, (Guid?)null, (string?)null),
                    ScreenDuplicated screen when change.Result.ScreenId == screen.ScreenId
                        => ("DUPLICATE_SCREEN", screen.ScreenId, (Guid?)null, (Guid?)null, (string?)null),
                    ScreenResized screen => ("RESIZE_SCREEN", screen.ScreenId, (Guid?)null, (Guid?)null, (string?)null),
                    ScreenRenamed screen when change.Result.ScreenId == screen.ScreenId => ("RENAME_SCREEN", screen.ScreenId, (Guid?)null, (Guid?)null, (string?)null),
                    GuidesEdited => ("EDIT_GUIDES", change.Result.DocumentId, (Guid?)null, (Guid?)null, (string?)null),
                    ScenarioChanged scenario => (scenario.Operation, scenario.ScenarioId, (Guid?)null, (Guid?)null, (string?)null),
                    ScreenVariantChanged variant => (variant.Operation, variant.ScreenId, (Guid?)null, (Guid?)null, (string?)null),
                    NodeRepeaterSet repeater => ("SET_NODE_REPEATER", repeater.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    NodeDataBindingSet binding => (binding.Binding is null ? "UNBIND_NODE_DATA" : "BIND_NODE_DATA", binding.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    DatasetConnectorSet dataset => (dataset.ConnectorId is null ? "REMOVE_DATASET_CONNECTOR" : "SET_DATASET_CONNECTOR", dataset.DatasetId, (Guid?)null, (Guid?)null, (string?)null),
                    DatasetRenamed dataset => ("RENAME_DATASET", dataset.DatasetId, (Guid?)null, (Guid?)null, (string?)null),
                    DatasetDeleted dataset => ("DELETE_DATASET", dataset.DatasetId, (Guid?)null, (Guid?)null, (string?)null),
                    DatasetAdded dataset => ("ADD_DATASET", dataset.Dataset.Id, (Guid?)null, (Guid?)null, (string?)null),
                    DatasetFixtureReplaced dataset => ("REPLACE_DATASET_FIXTURE", dataset.DatasetId, (Guid?)null, (Guid?)null, (string?)null),
                    TokenValueSet token => ("SET_TOKEN_VALUE", token.TokenId, (Guid?)null, (Guid?)null, (string?)null),
                    TokenRenamed token => ("RENAME_TOKEN", token.TokenId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentDefinitionDeleted component
                        => ("DELETE_COMPONENT_DEFINITION", component.DefinitionId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentInstanceDetached instance when change.Result.NodeId == instance.NodeId
                        => ("DETACH_COMPONENT_INSTANCE", instance.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentInstanceInserted instance => ("INSERT_COMPONENT_INSTANCE", instance.Instance.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentVariantParameterChangeSet parameter => (parameter.Value is null ? "REMOVE_COMPONENT_VARIANT_PARAMETER_CHANGE" : "SET_COMPONENT_VARIANT_PARAMETER_CHANGE", parameter.DefinitionId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentParameterDefaultSet parameter => ("SET_COMPONENT_PARAMETER_DEFAULT", parameter.DefinitionId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentSlotAdded slot => ("ADD_COMPONENT_SLOT", slot.DefinitionId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentSlotContentSet slot => ("SET_COMPONENT_SLOT_CONTENT", slot.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentVariantAdded variant => ("ADD_COMPONENT_VARIANT", variant.DefinitionId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentInstanceVariantSet variant => ("SET_COMPONENT_INSTANCE_VARIANT", variant.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentParameterOverrideSet parameter => ("SET_COMPONENT_PARAMETER_OVERRIDE", parameter.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentParameterAdded parameter => ("ADD_COMPONENT_PARAMETER", parameter.DefinitionId, (Guid?)null, (Guid?)null, (string?)null),
                    ComponentDefinitionAdded component => ("ADD_COMPONENT_DEFINITION", component.Definition.Id, (Guid?)null, (Guid?)null, (string?)null),
                    TokensImported => ("IMPORT_DESIGN_TOKENS", documentId, (Guid?)null, (Guid?)null, (string?)null),
                    TokenAdded token => ("ADD_TOKEN", token.Token.Id, (Guid?)null, (Guid?)null, (string?)null),
                    TokenDeleted token => ("DELETE_TOKEN", token.TokenId, (Guid?)null, (Guid?)null, (string?)null),
                    StyleUpserted style => ("UPSERT_STYLE", style.Style.Id, (Guid?)null, (Guid?)null, (string?)null),
                    StyleDeleted style => ("DELETE_STYLE", style.StyleId, (Guid?)null, (Guid?)null, (string?)null),
                    NodePropertiesRemoved removed => ("REMOVE_NODE_PROPERTIES", removed.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    DocumentRenamed => ("RENAME_DOCUMENT", documentId, (Guid?)null, (Guid?)null, (string?)null),
                    PageRenamed page when change.Result.PageId == page.PageId
                        => ("RENAME_PAGE", page.PageId, (Guid?)null, (Guid?)null, (string?)null),
                    NodeNameSet name when change.Result.NodeId == name.NodeId
                        => ("SET_NODE_NAME", name.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    NodeSemanticKeySet key when change.Result.NodeId == key.NodeId
                        => ("SET_NODE_SEMANTIC_KEY", key.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    NodePropertySet property when change.Result.NodeId == property.NodeId && change.Result.Property == property.Property
                        => ("SET_NODE_PROPERTY", property.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    NodePropertiesSet properties when change.Result.NodeId == properties.NodeId && properties.Properties is { Count: > 0 }
                        => ("SET_NODE_PROPERTIES", properties.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    NodeMoved node when change.Result.NodeId == node.NodeId && change.Result.PageId is null && change.Result.ScreenId is null
                        => ("MOVE_NODE", node.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    NodeDeleted node when change.Result.NodeId == node.NodeId && change.Result.PageId is null && change.Result.ScreenId is null
                        => ("DELETE_NODE", node.NodeId, (Guid?)null, (Guid?)null, (string?)null),
                    NodeAdded node when change.Result.NodeId == node.NodeId && change.Result.PageId is null && change.Result.ScreenId is null
                        => ("ADD_NODE", node.ParentId, (Guid?)null, (Guid?)node.NodeId, node.Kind),
                    _ => throw new InvalidOperationException("Invalid document event.")
                };
                StoreAssetContent(connection, transaction, change);
                ValidateStoredAssets(connection, transaction, next.Document);
                if (change.Event is VersionSaved savedEvent)
                {
                    var version = change.Version!;
                    if (version.Id != savedEvent.VersionId || version.Timestamp != change.Result.Timestamp ||
                        version.AuthorId != change.Result.ActorId || version.Snapshot.Revision != next.Revision ||
                        !DocumentStructuralEquality.Equal(version.Snapshot.Document, previous.Document) ||
                        !DocumentStructuralEquality.Equal(next.Document, previous.Document))
                        throw new InvalidOperationException("Invalid saved version transaction.");
                    var payload = JsonSerializer.Serialize(version);
                    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
                    VerifyNewVersion(payload, hash, documentId, version.Id);
                    command.CommandText = $"INSERT INTO user_versions(version_id,revision,payload,sha256,storage_schema_version) VALUES($version,$versionRevision,$payload,$hash,{StorageSchemaVersion})";
                    command.Parameters.AddWithValue("$version", version.Id.ToString());
                    command.Parameters.AddWithValue("$versionRevision", version.Snapshot.Revision);
                    command.Parameters.AddWithValue("$payload", payload);
                    command.Parameters.AddWithValue("$hash", hash);
                    command.ExecuteNonQuery();
                    // Verify the stored bytes before the transaction can become visible.
                    command.CommandText = "SELECT payload,sha256,storage_schema_version FROM user_versions WHERE version_id=$version";
                    using var stored = command.ExecuteReader();
                    if (!stored.Read()) throw new InvalidDataException("Saved version was not stored.");
                    RequireStorageSchemaVersion(stored.GetInt64(2));
                    VerifyNewVersion(stored.GetString(0), (byte[])stored[1], documentId, version.Id);
                }
                else if (change.Version is not null || (change.Result.VersionId is not null && change.Event is not VersionRestored))
                    throw new InvalidOperationException("Unexpected saved version payload.");
                command.CommandText = $"""
                    INSERT INTO events(revision,command_id,actor_id,timestamp,type,subject_id,event_schema_version)
                    VALUES($revision,$id,$actor,$time,$type,$page,{EventSchemaVersion})
                    """;
                command.Parameters.AddWithValue("$revision", next.Revision);
                command.Parameters.AddWithValue("$actor", change.Result.ActorId);
                command.Parameters.AddWithValue("$time", change.Result.Timestamp.ToString("O"));
                command.Parameters.AddWithValue("$type", eventType);
                command.Parameters.AddWithValue("$page", subjectId.ToString());
                command.ExecuteNonQuery();
                if (screenId is { } id)
                {
                    command.CommandText = "INSERT INTO screen_events(revision,screen_id) VALUES($revision,$screen)";
                    command.Parameters.AddWithValue("$screen", id.ToString());
                    command.ExecuteNonQuery();
                }
                if (nodeId is { } addedNodeId)
                {
                    command.CommandText = "INSERT INTO node_events(revision,node_id,kind) VALUES($revision,$node,$kind)";
                    command.Parameters.AddWithValue("$node", addedNodeId.ToString());
                    command.Parameters.AddWithValue("$kind", kind!);
                    command.ExecuteNonQuery();
                }
                if (change.Event is { } payloadEvent && HasPayload(payloadEvent, eventType))
                {
                    command.CommandText = "INSERT INTO payload_events(revision,payload) VALUES($revision,$metadata)";
                    command.Parameters.AddWithValue("$metadata", change.Event is NodeAdded { Name: null } added
                        ? JsonSerializer.Serialize(added.Properties)
                        : JsonSerializer.Serialize<DocumentEvent>(change.Event));
                    command.ExecuteNonQuery();
                }
                if (change.Event is NodePropertySet propertyEvent)
                {
                    command.CommandText = "INSERT INTO property_events(revision,property,value) VALUES($revision,$property,$value)";
                    command.Parameters.AddWithValue("$property", propertyEvent.Property);
                    command.Parameters.AddWithValue("$value", JsonSerializer.Serialize<NodePropertyValue>(propertyEvent.Value));
                    command.ExecuteNonQuery();
                }
                if (change.Event is NodeMoved move)
                {
                    command.CommandText = "INSERT INTO move_events(revision,parent_id,position) VALUES($revision,$parent,$position)";
                    command.Parameters.AddWithValue("$parent", move.TargetParentId.ToString());
                    command.Parameters.AddWithValue("$position", move.Position);
                    command.ExecuteNonQuery();
                }
                if (change.Event is VersionRestored restoredEvent)
                {
                    command.CommandText = "INSERT INTO restore_events(revision,document) VALUES($revision,$restoredDocument)";
                    command.Parameters.AddWithValue("$restoredDocument", JsonSerializer.Serialize(restoredEvent.Document));
                    command.ExecuteNonQuery();
                }
                if (change.Event is HistoryCompensated compensationEvent)
                {
                    command.CommandText = "INSERT INTO compensation_events(revision,payload) VALUES($revision,$compensation)";
                    command.Parameters.AddWithValue("$compensation", JsonSerializer.Serialize(compensationEvent));
                    command.ExecuteNonQuery();
                    command.CommandText = "UPDATE command_history SET status=$status,history_order=$revision WHERE command_id=$target AND actor_id=$actor";
                    command.Parameters.AddWithValue("$status", DocumentHistoryPolicy.CompensatedStatus(compensationEvent));
                    command.Parameters.AddWithValue("$target", compensationEvent.TargetCommandId.ToString());
                    if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Compensation history mismatch.");
                }
                else if (DocumentHistoryPolicy.DiscardsOwnRedo(change.Event))
                {
                    command.CommandText = "UPDATE command_history SET status='DISCARDED' WHERE actor_id=$actor AND status='UNDONE'";
                    command.ExecuteNonQuery();
                }
                if (DocumentHistoryPolicy.RevalidatesRedo(change.Event))
                {
                    command.CommandText = "SELECT DISTINCT actor_id FROM command_history WHERE status='UNDONE'";
                    var redoActors = new List<string>();
                    using (var redoReader = command.ExecuteReader())
                        while (redoReader.Read()) redoActors.Add(redoReader.GetString(0));
                    command.Parameters.AddWithValue("$redoActor", "");
                    foreach (var redoActor in redoActors)
                    {
                        var compatible = DocumentHistoryPolicy.CanRedo(next.Document,
                            ReadHistory(connection, transaction, redoActor, undoneOnly: true), profile);
                        if (!compatible)
                        {
                            command.CommandText = "UPDATE command_history SET status='DISCARDED' WHERE actor_id=$redoActor AND status='UNDONE'";
                            command.Parameters["$redoActor"].Value = redoActor;
                            command.ExecuteNonQuery();
                        }
                    }
                }
                var patch = DocumentHistoryPolicy.CreatePatch(change, previous.Document, next.Document);
                // Only adjacent, compatible edits from the same actor and editing session
                // may merge. Preserve every event/result for recovery and idempotency.
                if (patch is not null && change.HistoryGroupId is { } groupId && groupId != Guid.Empty)
                {
                    string? previousCommand = null;
                    DocumentPatch? previousPatch = null;
                    using (var lookup = connection.CreateCommand())
                    {
                        lookup.Transaction = transaction;
                        lookup.CommandText = """
                            SELECT h.command_id,h.patch FROM command_history h
                            JOIN command_history_groups g ON g.command_id=h.command_id
                            JOIN events e ON e.command_id=h.command_id
                            WHERE h.actor_id=$actor AND h.status='ACTIVE' AND h.type=$type
                              AND g.group_id=$group AND h.history_order=$previous AND e.revision=$previous
                              AND e.subject_id=$subject
                            """;
                        lookup.Parameters.AddWithValue("$actor", change.Result.ActorId);
                        lookup.Parameters.AddWithValue("$type", eventType);
                        lookup.Parameters.AddWithValue("$group", groupId.ToString());
                        lookup.Parameters.AddWithValue("$previous", previous.Revision);
                        lookup.Parameters.AddWithValue("$subject", subjectId.ToString());
                        using var reader = lookup.ExecuteReader();
                        if (reader.Read() && !reader.IsDBNull(1))
                        {
                            previousCommand = reader.GetString(0);
                            previousPatch = JsonSerializer.Deserialize<DocumentPatch>(reader.GetString(1));
                        }
                    }
                    if (DocumentHistoryPolicy.TryGroup(previousPatch, previous.Document, next.Document) is { } groupedPatch)
                    {
                        patch = groupedPatch;
                        command.CommandText = "UPDATE command_history SET status='GROUPED' WHERE command_id=$grouped AND status='ACTIVE'";
                        command.Parameters.AddWithValue("$grouped", previousCommand!);
                        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Edit history group mismatch.");
                    }
                    command.CommandText = "INSERT INTO command_history_groups(command_id,group_id) VALUES($id,$groupId)";
                    command.Parameters.AddWithValue("$groupId", groupId.ToString());
                    command.ExecuteNonQuery();
                }
                command.CommandText = "INSERT INTO command_history(command_id,actor_id,result,type,patch,status,history_order) VALUES($id,$actor,$historyResult,$type,$patch,$historyStatus,$revision)";
                command.Parameters.AddWithValue("$historyResult", JsonSerializer.Serialize(change.Result));
                command.Parameters.AddWithValue("$patch", patch is null ? DBNull.Value : JsonSerializer.Serialize(patch));
                command.Parameters.AddWithValue("$historyStatus", DocumentHistoryPolicy.InitialStatus(patch));
                command.ExecuteNonQuery();
                WriteMetadata(connection, transaction, next.Document, next.Revision, null, change.Result.Timestamp);
                if (next.Revision % SnapshotInterval == 0)
                {
                    command.CommandText = $"INSERT INTO snapshots(revision,document,storage_schema_version) VALUES($revision,$document,{StorageSchemaVersion})";
                    command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(next.Document));
                    command.ExecuteNonQuery();
                }
            }
            else if (change.Result.Accepted || change.Event is not null || change.Version is not null)
                throw new InvalidOperationException("Accepted commands must change state.");
            if (change.Event is DocumentDeleted)
            {
                command.CommandText = "INSERT INTO document_deletion(singleton,revision) VALUES(1,$revision)";
                command.ExecuteNonQuery();
            }
            command.CommandText = "INSERT INTO results(command_id,result) VALUES($id,$result)";
            command.Parameters.AddWithValue("$result", JsonSerializer.Serialize(change.Result));
            command.ExecuteNonQuery();
            cancellationToken.ThrowIfCancellationRequested();
            if (change.Event is BatchApplied && await CheckAuthorization(documentId, connection, transaction, authorize) is { } finalDenial) return finalDenial;
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            committedTransaction = true;
            DocumentMutationMetrics.TransactionCompleted(transactionStarted);
            if (change.Event is DocumentDeleted) readStates.RemoveDocument(documentId);
            else if (change.State is { } committed)
                readStates.Publish(committed, previous?.Document);
            return change.Result;
            }
            finally
            {
                // Dispose first on rejection/exception so the measurement includes rollback.
                if (!committedTransaction)
                {
                    transaction.Dispose();
                    DocumentMutationMetrics.TransactionCompleted(transactionStarted);
                }
            }
            }
            catch (Exception error) when (IsQuotaFailure(error, lease)) { return Full(); }
        }, cancellationToken);

    public Task<DocumentCommandHistoryResult> ReadHistoryAsync(Guid documentId, string actorId, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(DatabasePath(documentId))) return new DocumentCommandHistoryResult("DOCUMENT_NOT_FOUND");
            using var connection = OpenRead(documentId);
            using var transaction = connection.BeginTransaction(deferred: true);
            if (Recover(connection, transaction, documentId) is null) return new DocumentCommandHistoryResult("DOCUMENT_NOT_FOUND");
            return new DocumentCommandHistoryResult("HISTORY", ReadHistory(connection, transaction, actorId));
        }, cancellationToken);

    private static IReadOnlyList<DocumentCommandHistoryEntry> ReadHistory(SqliteConnection connection, SqliteTransaction transaction, string actorId, bool undoneOnly = false)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT result,type,patch,status,history_order FROM command_history WHERE actor_id=$actor AND ($undoneOnly=0 OR status='UNDONE') ORDER BY history_order,command_id";
        command.Parameters.AddWithValue("$actor", actorId);
        command.Parameters.AddWithValue("$undoneOnly", undoneOnly ? 1 : 0);
        using var reader = command.ExecuteReader();
        var entries = new List<DocumentCommandHistoryEntry>();
        while (reader.Read()) entries.Add(new(JsonSerializer.Deserialize<CommandResult>(reader.GetString(0))!,
            reader.GetString(1), reader.IsDBNull(2) ? null : JsonSerializer.Deserialize<DocumentPatch>(reader.GetString(2)),
            reader.GetString(3), reader.GetInt64(4)));
        return entries.OrderBy(entry => entry.Result.Revision).ToArray();
    }

    public Task<DocumentVersionListResult> ListVersionsAsync(Guid documentId, int limit, long? beforeRevision,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            if (documentId == Guid.Empty) return new DocumentVersionListResult("INVALID_ID");
            if (limit is < 1 or > 100 || beforeRevision is <= 0) return new DocumentVersionListResult("INVALID_PAGE");
            if (!File.Exists(DatabasePath(documentId))) return new DocumentVersionListResult("VERSIONS", []);
            using var connection = OpenRead(documentId);
            using var transaction = connection.BeginTransaction(deferred: true);
            if (IsDeleted(connection, transaction)) return new DocumentVersionListResult("DOCUMENT_NOT_FOUND");
            RequireDocumentStorage(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT version_id,revision,payload,sha256,storage_schema_version FROM user_versions
                WHERE ($before IS NULL OR revision < $before) ORDER BY revision DESC LIMIT $limit
                """;
            command.Parameters.AddWithValue("$before", (object?)beforeRevision ?? DBNull.Value);
            command.Parameters.AddWithValue("$limit", limit + 1);
            using var reader = command.ExecuteReader();
            var versions = new List<DocumentVersionMetadata>();
            var hasMore = false;
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = Guid.Parse(reader.GetString(0));
                var revision = reader.GetInt64(1);
                RequireStorageSchemaVersion(reader.GetInt64(4));
                var version = VerifyVersion(reader.GetString(2), (byte[])reader[3], documentId, id);
                if (version.Snapshot.Revision != revision) throw new InvalidDataException("Saved version revision mismatch.");
                if (versions.Count == limit) { hasMore = true; break; }
                versions.Add(new(version.Id, version.Name, version.Timestamp, version.AuthorId, revision));
            }
            return new DocumentVersionListResult("VERSIONS", versions, hasMore ? versions[^1].Revision : null);
        }, cancellationToken);

    public Task<DocumentVersionResult> ReadVersionAsync(Guid documentId, Guid versionId,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            if (!File.Exists(DatabasePath(documentId))) return new DocumentVersionResult("VERSION_NOT_FOUND");
            using var connection = OpenRead(documentId);
            using var transaction = connection.BeginTransaction(deferred: true);
            return IsDeleted(connection, transaction) ? new DocumentVersionResult("DOCUMENT_NOT_FOUND") : ReadVersion(connection, transaction, documentId, versionId);
        }, cancellationToken);

    private DocumentVersionResult ReadVersion(SqliteConnection connection, SqliteTransaction? transaction,
        Guid documentId, Guid versionId)
    {
        RequireDocumentStorage(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT payload,sha256,revision,storage_schema_version FROM user_versions WHERE version_id=$id";
        command.Parameters.AddWithValue("$id", versionId.ToString());
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return new("VERSION_NOT_FOUND");
        RequireStorageSchemaVersion(reader.GetInt64(3));
        var version = VerifyVersion(reader.GetString(0), (byte[])reader[1], documentId, versionId);
        if (version.Snapshot.Revision != reader.GetInt64(2)) throw new InvalidDataException("Saved version revision mismatch.");
        ValidateStoredAssets(connection, transaction, version.Snapshot.Document);
        return new("VERSION", version);
    }

    private SavedDocumentVersion VerifyVersion(string payload, byte[] hash, Guid documentId, Guid versionId)
    {
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(payload)), hash))
            throw new InvalidDataException("Saved version integrity check failed.");
        SavedDocumentVersion version;
        try
        {
            version = JsonSerializer.Deserialize<SavedDocumentVersion>(payload, SavedVersionReadOptions)
                ?? throw new InvalidDataException("Saved version is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Saved version serialization is invalid.", error);
        }
        if (version.Id != versionId || version.Snapshot is null || version.Snapshot.Document is null ||
            version.Snapshot.Document.Id != documentId ||
            version.Snapshot.Revision < 1 || string.IsNullOrWhiteSpace(version.AuthorId))
            throw new InvalidDataException("Saved version identity is invalid.");
        Validate(version.Snapshot.Document);
        return version;
    }

    private void VerifyNewVersion(string payload, byte[] hash, Guid documentId, Guid versionId)
    {
        var version = VerifyVersion(payload, hash, documentId, versionId);
        // Only newly written snapshots must round-trip to identical JSON. A valid
        // historical snapshot may omit optional properties added to the model.
        if (JsonSerializer.Serialize(version) != payload)
            throw new InvalidDataException("Saved version serialization is not deterministic.");
    }

    private static bool IsDeleted(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM document_deletion)";
        return (long)command.ExecuteScalar()! != 0;
    }

    private DocumentState? Recover(SqliteConnection connection, SqliteTransaction transaction, Guid documentId, long? targetRevision = null)
    {
        DocumentMutationMetrics.Recovery();
        if (IsDeleted(connection, transaction)) return null;
        RequireDocumentStorage(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT revision,document,storage_schema_version FROM snapshots WHERE revision<=$target ORDER BY revision DESC LIMIT 1";
        command.Parameters.AddWithValue("$target", targetRevision ?? long.MaxValue);
        DocumentState state;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return null;
            RequireStorageSchemaVersion(reader.GetInt64(2));
            state = new(JsonSerializer.Deserialize<DocumentStructure>(reader.GetString(1))!, reader.GetInt64(0));
        }
        if (state.Document.Id != documentId) throw new InvalidDataException("Document identity mismatch.");
        ValidateProfile(state.Document);
        command.CommandText = EventProjection + " WHERE e.revision>$revision AND e.revision<=$target ORDER BY e.revision";
        command.Parameters.AddWithValue("$revision", state.Revision);
        using (var reader = command.ExecuteReader())
        {
            var document = state.Document;
            var revision = state.Revision;
            while (reader.Read())
            {
                if (reader.GetInt64(0) != checked(revision + 1))
                    throw new InvalidDataException("Invalid document journal sequence.");
                document = eventApplier.Apply(document, ReadEvent(reader), documentId, validateIntermediate: true);
                revision++;
            }
            state = new(document, revision);
        }
        Validate(state.Document);
        ValidateStoredAssets(connection, transaction, state.Document);
        if (targetRevision is { } requestedRevision && state.Revision != requestedRevision)
            throw new InvalidDataException("The requested revision is not available in the journal.");
        return state;
    }

    private void Validate(DocumentStructure document) => eventApplier.Validate(document);

    private void ValidateProfile(DocumentStructure document) => eventApplier.ValidateProfile(document);
}
