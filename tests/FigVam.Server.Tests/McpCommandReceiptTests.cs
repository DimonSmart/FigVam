using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Infrastructure.Documents;
using FigVam.Server.Mcp;
using Microsoft.Data.Sqlite;

namespace FigVam.Server.Tests;

public sealed class McpCommandReceiptTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "figvam-command-receipts-" + Guid.NewGuid().ToString("N"));
    private readonly Guid documentId = Guid.NewGuid();
    private readonly DocumentActor actor = new("owner") { Source = "MCP" };
    private readonly EmptyNodeProfile profile = new();

    private SqliteDocumentJournal Journal() => new(directory, profile);
    private McpWriteOperations Operations(SqliteDocumentJournal journal, IDocumentCommandResultReader? results = null)
        => new(documentId, actor, new DocumentCommandHandler(journal, journal, profile), journal, profile,
            results ?? journal, new DocumentTokenQueries(journal, journal));
    private Task<McpWriteOutcome> Token(McpWriteOperations operations, Guid commandId) => operations.CreateToken("Brand/Primary",
        "Color", JsonSerializer.SerializeToElement("#000000"), JsonSerializer.SerializeToElement("#FFFFFF"), commandId: commandId);

    [Fact]
    public async Task DifferentTypedCommandCannotFormatOriginalDatasetIdAsTokenEvenAfterReopen()
    {
        var journal = Journal();
        await journal.CreateAsync(new(documentId), actor);
        var commandId = Guid.NewGuid();
        var dataset = await Operations(journal).CreateDataset("Cards", "[]", commandId: commandId);
        Assert.True(dataset.Accepted, dataset.Message);
        var reopened = Journal();
        var operations = Operations(reopened);
        var retry = await operations.CreateDataset("ignored on retry", "[]", commandId: commandId);
        Assert.Equal(dataset.ReferenceIds!["datasetId"], retry.ReferenceIds!["datasetId"]);
        Assert.Equal(dataset.Revision, retry.Revision);
        var conflict = await Token(operations, commandId);
        Assert.Equal("COMMAND_ID_IN_USE", conflict.Code);
        Assert.Null(conflict.ReferenceIds);
        var receipt = await reopened.ReadResultAsync(documentId, commandId, actor);
        Assert.Equal("AddDataset", receipt!.CommandKind);
        var state = (await reopened.ReadAsync(documentId))!;
        Assert.Equal(dataset.Revision, state.Revision);
        Assert.Empty(state.Document.Tokens);
        Assert.Single(state.Document.Datasets);
    }

    [Fact]
    public async Task DurableRejectionIsOnlyReplayedForItsOwnCommandKind()
    {
        var journal = Journal();
        await journal.CreateAsync(new(documentId), actor);
        var operations = Operations(journal);
        var commandId = Guid.NewGuid();
        var denied = await operations.CreateDataset("Cards", "{", commandId: commandId);
        Assert.Equal("INVALID_DATASET_FIXTURE", denied.Code);
        Assert.Equal(denied, await Operations(Journal()).CreateDataset("Cards", "[]", commandId: commandId));
        Assert.Equal("COMMAND_ID_IN_USE", (await Token(Operations(Journal()), commandId)).Code);
        Assert.Equal(0, (await Journal().ReadAsync(documentId))!.Revision);
    }

    [Fact]
    public async Task UnknownLegacyReceiptIsNotReformattedButUnambiguousCreationCanBeRetried()
    {
        var journal = Journal();
        await journal.CreateAsync(new(documentId), actor);
        var operations = Operations(journal);
        var datasetId = Guid.NewGuid();
        var datasetCommand = Guid.NewGuid();
        var coverCommand = Guid.NewGuid();
        Assert.True((await operations.CreateDataset("Cards", "[]", datasetId, datasetCommand)).Accepted);
        Assert.True((await operations.SetDocumentCover(null, 1, coverCommand)).Accepted);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(directory, $"{documentId:N}.sqlite")};Pooling=False"))
        {
            connection.Open();
            using var sql = connection.CreateCommand();
            // The pre-upgrade format had no registered command identity.
            sql.CommandText = "UPDATE results SET result=json_remove(result, '$.CommandKind')";
            Assert.Equal(2, sql.ExecuteNonQuery());
        }
        var reopened = Journal();
        operations = Operations(reopened);
        var legacy = await operations.CreateDataset("Cards", "[]", commandId: datasetCommand);
        Assert.True(legacy.Accepted);
        Assert.Equal(datasetId, legacy.ReferenceIds!["datasetId"]);
        Assert.Equal("COMMAND_ID_IN_USE", (await Token(operations, datasetCommand)).Code);
        // Patch-only legacy receipts cannot prove which command created them.
        Assert.Equal("COMMAND_ID_IN_USE", (await operations.SetDocumentCover(null, 2, coverCommand)).Code);
        Assert.Equal(2, (await reopened.ReadAsync(documentId))!.Revision);
    }

    [Fact]
    public async Task ReceiptReturnedByJournalAfterConcurrentFirstLookupIsValidatedToo()
    {
        var journal = Journal();
        await journal.CreateAsync(new(documentId), actor);
        var id = Guid.NewGuid();
        Assert.True((await Operations(journal).CreateDataset("Cards", "[]", commandId: id)).Accepted);
        var reopened = Journal();
        // Simulates the result becoming committed after the adapter's initial lookup,
        // while the actual transaction's durable deduplication remains authoritative.
        var conflict = await Token(Operations(reopened, new MissFirstLookup(reopened)), id);
        Assert.Equal("COMMAND_ID_IN_USE", conflict.Code);
        Assert.Null(conflict.ReferenceIds);
        Assert.Equal(1, (await reopened.ReadAsync(documentId))!.Revision);
    }

    private sealed class MissFirstLookup(IDocumentCommandResultReader inner) : IDocumentCommandResultReader
    {
        private bool first = true;
        public Task<CommandResult?> ReadResultAsync(Guid document, Guid command, DocumentActor actor, CancellationToken cancellationToken = default)
        {
            if (!first) return inner.ReadResultAsync(document, command, actor, cancellationToken);
            first = false;
            return Task.FromResult<CommandResult?>(null);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
