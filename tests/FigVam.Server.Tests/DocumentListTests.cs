using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;
using FigVam.Server.Documents;
using Json.Schema;
using Microsoft.Data.Sqlite;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class DocumentListTests
{
    [Fact]
    public async Task QueryPaginatesMembershipAndReadsCurrentName()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-list-" + Guid.NewGuid());
        try
        {
            var store = new SqliteDocumentJournal(directory, new EmptyNodeProfile());
            var owner = new DocumentActor("owner"); var viewer = new DocumentActor("viewer");
            var ids = new[] { Guid.Parse("00000000-0000-0000-0000-000000000001"), Guid.Parse("00000000-0000-0000-0000-000000000002"), Guid.Parse("00000000-0000-0000-0000-000000000003") };
            foreach (var id in ids) Assert.True((await store.CreateAsync(new(id, "Initial"), owner)).Accepted);
            await store.SetMemberAsync(ids[0], viewer.Id, DocumentRole.Viewer, owner);
            await store.SetMemberAsync(ids[2], viewer.Id, DocumentRole.Editor, owner);
            var handler = new DocumentCommandHandler(store, store, new EmptyNodeProfile());
            Assert.True((await handler.HandleAsync(new RenameDocumentCommand(ids[0], Guid.NewGuid(), "Current"), owner)).Accepted);
            var first = await store.ListAsync(viewer, 1);
            var firstItem = Assert.Single(first.Items);
            Assert.Equal((ids[0], "Current", "Viewer"), (firstItem.DocumentId, firstItem.Name, firstItem.Role));
            Assert.Equal(1, firstItem.Revision);
            Assert.Null(firstItem.CompatibilityIssue);
            Assert.Equal(PortableUiProfileReference.Current.Version, firstItem.ProfileVersion);
            Assert.NotNull(firstItem.CreatedAt); Assert.NotNull(firstItem.UpdatedAt);
            Assert.Equal(ids[0], first.NextCursor);
            var second = await store.ListAsync(viewer, 1, first.NextCursor);
            var secondItem = Assert.Single(second.Items);
            Assert.Equal((ids[2], "Initial", "Editor"), (secondItem.DocumentId, secondItem.Name, secondItem.Role));
            Assert.Null(second.NextCursor);
            await store.RemoveMemberAsync(ids[2], viewer.Id, owner);
            Assert.Empty((await store.ListAsync(viewer, 1, first.NextCursor)).Items);
            Assert.Empty((await store.ListAsync(new("outsider"))).Items);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListAsync(owner, 101));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task VirtualFoldersRespectMembershipPaginationAndExistingNames()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-folders-" + Guid.NewGuid());
        try
        {
            var profile = new EmptyNodeProfile();
            var store = new SqliteDocumentJournal(directory, profile);
            var owner = new DocumentActor("owner");
            var viewer = new DocumentActor("viewer");
            var names = new[] { "Root", "Second", "Libraries/Fluent", "libraries/UI/Ant", "Private/Hidden", "Legacy//Name", "Root/Sub" };
            var ids = names.Select((_, index) => Guid.Parse($"00000000-0000-0000-0000-{index + 1:D12}")).ToArray();
            for (var i = 0; i < ids.Length; i++)
            {
                Assert.True((await store.CreateAsync(new(ids[i], names[i]), owner)).Accepted);
                if (i != 4) await store.SetMemberAsync(ids[i], viewer.Id, DocumentRole.Viewer, owner);
            }
            var flat = await store.ListAsync(viewer);
            Assert.Null(flat.Folders);
            Assert.Equal(names.Where((_, i) => i != 4), flat.Items.Select(x => x.Name));
            var first = await store.ListAsync(viewer, limit: 1, folder: "/");
            Assert.Equal(new[] { "Libraries", "Root" }, first.Folders);
            Assert.Equal("Root", Assert.Single(first.Items).Name);
            Assert.Equal(ids[0], first.NextCursor);
            var second = await store.ListAsync(viewer, 1, first.NextCursor, folder: "/");
            Assert.Equal("Second", Assert.Single(second.Items).Name);
            var third = await store.ListAsync(viewer, 1, second.NextCursor, folder: "/");
            Assert.Equal("Legacy//Name", Assert.Single(third.Items).Name);
            Assert.Null(third.NextCursor);
            var libraries = await store.ListAsync(viewer, folder: "Libraries");
            Assert.Equal(new[] { "UI" }, libraries.Folders);
            Assert.Equal("Libraries/Fluent", Assert.Single(libraries.Items).Name);
            var match = await store.ListAsync(viewer, folder: "/", search: "ant");
            Assert.Equal(ids[3], Assert.Single(match.Items).DocumentId);
            Assert.Empty((await store.ListAsync(new("outsider"), folder: "/")).Folders!);
            var handler = new DocumentCommandHandler(store, store, profile);
            Assert.False((await handler.HandleAsync(new RenameDocumentCommand(ids[3], Guid.NewGuid(), "Ant"), viewer)).Accepted);
            Assert.True((await handler.HandleAsync(new RenameDocumentCommand(ids[3], Guid.NewGuid(), "Ant"), owner)).Accepted);
            Assert.Empty((await store.ListAsync(viewer, folder: "Libraries")).Folders!);
            var moved = Assert.Single((await store.ListAsync(viewer, folder: "/", search: "Ant")).Items);
            Assert.Equal(ids[3], moved.DocumentId);
            Assert.Equal("Ant", moved.Name);
            Assert.Equal("Viewer", moved.Role);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task StorageSizeReflectsDatabaseFilesAndOwnerTotalAcrossPages()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-storage-" + Guid.NewGuid());
        try
        {
            var profile = new EmptyNodeProfile();
            var store = new SqliteDocumentJournal(directory, profile);
            var owner = new DocumentActor("owner");
            var other = new DocumentActor("other");
            var ids = Enumerable.Range(1, 4)
                .Select(i => Guid.Parse($"00000000-0000-0000-0000-{i:D12}")).ToArray();
            foreach (var id in ids.Take(3)) Assert.True((await store.CreateAsync(new(id, "Owned"), owner)).Accepted);
            Assert.True((await store.CreateAsync(new(ids[3], "Shared"), other)).Accepted);
            Assert.True((await store.SetMemberAsync(ids[3], owner.Id, DocumentRole.Editor, other)).Accepted);
            Assert.True((await store.SetMemberAsync(ids[0], other.Id, DocumentRole.Viewer, owner)).Accepted);
            long Size(Guid id) => new FileInfo(Path.Combine(directory, $"{id:N}.sqlite")).Length;
            var handler = new DocumentCommandHandler(store, store, profile);
            var before = Size(ids[0]);
            for (var i = 0; i < 40; ++i)
                Assert.True((await handler.HandleAsync(new RenameDocumentCommand(ids[0], Guid.NewGuid(), new string('a', 200) + i), owner)).Accepted);
            Assert.True(Size(ids[0]) > before);
            Assert.True((await handler.HandleAsync(new DeleteDocumentCommand(ids[2], Guid.NewGuid(), 0), owner)).Accepted);
            Assert.True(File.Exists(Path.Combine(directory, $"{ids[2]:N}.sqlite")));
            var total = Size(ids[0]) + Size(ids[1]) + Size(ids[2]);
            var first = await store.ListAsync(owner, limit: 1, includeStorageUsage: true);
            Assert.Equal(total, first.OwnedStorageBytes);
            Assert.Equal(Size(ids[0]), Assert.Single(first.Items).StorageBytes);
            Assert.Equal(ids[0], first.NextCursor);
            var second = await store.ListAsync(owner, 1, first.NextCursor, includeStorageUsage: true);
            Assert.Equal(total, second.OwnedStorageBytes);
            Assert.Equal(Size(ids[1]), Assert.Single(second.Items).StorageBytes);
            var third = await store.ListAsync(owner, 1, second.NextCursor, includeStorageUsage: true);
            Assert.Equal(total, third.OwnedStorageBytes);
            Assert.Equal(Size(ids[3]), Assert.Single(third.Items).StorageBytes);
            Assert.Null(third.NextCursor);
            var shared = await store.ListAsync(other, includeStorageUsage: true);
            Assert.Equal(Size(ids[3]), shared.OwnedStorageBytes);
            Assert.Equal(Size(ids[0]), Assert.Single(shared.Items, i => i.DocumentId == ids[0]).StorageBytes);
            var outsider = await store.ListAsync(new("outside"), includeStorageUsage: true);
            Assert.Empty(outsider.Items);
            Assert.Equal(0L, outsider.OwnedStorageBytes);
            Assert.Null((await store.ListAsync(owner)).OwnedStorageBytes);
            var usage = await store.ReadOwnerUsageAsync();
            Assert.Equal(2, usage[owner.Id].DocumentCount);
            Assert.Equal(total, usage[owner.Id].OwnedStorageBytes);
            Assert.Equal(3, usage[owner.Id].Documents.Count);
            Assert.Equal(new OwnerDocumentStorageUsage(new string('a', 200) + 39, Size(ids[0]), false), usage[owner.Id].Documents[0]);
            Assert.Contains(new OwnerDocumentStorageUsage("Owned", Size(ids[1]), false), usage[owner.Id].Documents);
            Assert.Contains(new OwnerDocumentStorageUsage(null, Size(ids[2]), true), usage[owner.Id].Documents);
            Assert.Equal(total, usage[owner.Id].Documents.Sum(document => document.StorageBytes));
            Assert.Equal(1, usage[other.Id].DocumentCount);
            Assert.Equal(Size(ids[3]), usage[other.Id].OwnedStorageBytes);
            Assert.Equal(new OwnerDocumentStorageUsage("Shared", Size(ids[3]), false), Assert.Single(usage[other.Id].Documents));
            Assert.False(usage.ContainsKey("outside"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task CatalogReadsWithoutDocumentParsingAndIsolatesUnreadableFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-catalog-" + Guid.NewGuid());
        try
        {
            var profile = new EmptyNodeProfile();
            var store = new SqliteDocumentJournal(directory, profile);
            var owner = new DocumentActor("owner");
            var normal = Guid.NewGuid(); var legacy = Guid.NewGuid(); var damaged = Guid.NewGuid();
            foreach (var id in new[] { normal, legacy, damaged })
                Assert.True((await store.CreateAsync(new(id, "Initial"), owner)).Accepted);
            var handler = new DocumentCommandHandler(store, store, profile);
            Assert.True((await handler.HandleAsync(new RenameDocumentCommand(legacy, Guid.NewGuid(), "Renamed"), owner)).Accepted);
            Assert.True((await handler.HandleAsync(new UndoDocumentCommand(legacy, Guid.NewGuid()), owner)).Accepted);
            Assert.True((await handler.HandleAsync(new RedoDocumentCommand(legacy, Guid.NewGuid()), owner)).Accepted);
            void Sql(Guid id, string statement)
            {
                using var db = new SqliteConnection($"Data Source={Path.Combine(directory, $"{id:N}.sqlite")};Pooling=False");
                db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = statement; cmd.ExecuteNonQuery();
            }
            Sql(legacy, "PRAGMA user_version=0");
            Sql(normal, "UPDATE snapshots SET document='not JSON'");
            Sql(damaged, "DELETE FROM document_metadata; UPDATE snapshots SET document='not JSON'");
            File.WriteAllText(Path.Combine(directory, $"{Guid.NewGuid():N}.sqlite"), "not a SQLite database");
            var items = (await new SqliteDocumentJournal(directory, profile).ListAsync(owner)).Items;
            Assert.Equal(3, items.Count);
            Assert.Equal("Initial", Assert.Single(items, i => i.DocumentId == normal).Name);
            var unsupported = Assert.Single(items, i => i.DocumentId == legacy);
            Assert.Equal("UNSUPPORTED_SQLITE_SCHEMA", unsupported.CompatibilityIssue);
            var broken = Assert.Single(items, i => i.DocumentId == damaged);
            Assert.Equal("METADATA_UNAVAILABLE", broken.CompatibilityIssue);
            Assert.Equal(0, broken.Revision);
            Assert.Empty((await store.ListAsync(new("outsider"))).Items);
            Assert.True((await handler.HandleAsync(new DeleteDocumentCommand(damaged, Guid.NewGuid(), 0), owner)).Accepted);
            var remaining = (await store.ListAsync(owner)).Items;
            Assert.Equal(2, remaining.Count);
            Assert.Equal("UNSUPPORTED_SQLITE_SCHEMA", Assert.Single(remaining, i => i.DocumentId == legacy).CompatibilityIssue);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task HttpHardQuotaKeepsReadsAndMaintenanceAvailableAfterRestart()
    {
        using var key = RSA.Create(2048);
        var config = Production(key);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-quota-api-" + Guid.NewGuid().ToString("N"));
        config["Storage__Directory"] = directory;
        var id = Guid.NewGuid();
        try
        {
            await using (var first = new ServerProcess(config))
            {
                await first.WaitUntilReadyAsync();
                using var client = first.CreateClient();
                client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
                Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = id, name = "Quota" })).StatusCode);
                for (int i = 0; i < 20; i++)
                    Assert.Equal(200, (int)(await client.PostAsJsonAsync($"/api/v1/documents/{id}/commands/rename-document", new { commandId = Guid.NewGuid(), name = new string('a',200)+i })).StatusCode);
            }
            config["Storage__UserQuotaBytes"] = new FileInfo(Path.Combine(directory, $"{id:N}.sqlite")).Length.ToString();
            await using var server = new ServerProcess(config);
            await server.WaitUntilReadyAsync();
            using var api = server.CreateClient();
            api.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
            var usage = (await api.GetFromJsonAsync<DocumentStorageUsage>($"/api/v1/documents/{id}/storage-usage"))!;
            Assert.True(usage.ReadOnly);
            Assert.True(usage.CanMaintain);
            var blocked = await api.PostAsJsonAsync($"/api/v1/documents/{id}/commands/rename-document",new {commandId=Guid.NewGuid(),name="Blocked"});
            Assert.Equal(409, (int)blocked.StatusCode);
            Assert.Equal("STORAGE_QUOTA_EXCEEDED", (string?)JsonNode.Parse(await blocked.Content.ReadAsStringAsync())!["code"]);
            Assert.Equal(409, (int)(await api.PostAsJsonAsync("/api/v1/documents", new { documentId=Guid.NewGuid(), name="Blocked" })).StatusCode);
            Assert.Equal(200, (int)(await api.GetAsync("/api/v1/documents")).StatusCode);
            var maintenance = await api.PostAsJsonAsync($"/api/v1/documents/{id}/storage-maintenance",new {expectedRevision=20,clearHistory=true,deleteSavedVersions=false});
            Assert.Equal(200, (int)maintenance.StatusCode);
            var cleaned=(await maintenance.Content.ReadFromJsonAsync<DocumentStorageMaintenanceResult>())!;
            Assert.True(cleaned.AfterBytes < cleaned.BeforeBytes);
            Assert.False((await api.GetFromJsonAsync<DocumentStorageUsage>($"/api/v1/documents/{id}/storage-usage"))!.ReadOnly);
            Assert.Equal(200, (int)(await api.PostAsJsonAsync($"/api/v1/documents/{id}/commands/rename-document",new {commandId=Guid.NewGuid(),name="Writable"})).StatusCode);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task HttpListRequiresAuthenticationAndPublishesContract()
    {
        using var key = RSA.Create(2048); var config = Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-list-api", Guid.NewGuid().ToString("N"));
        config["Storage__UserQuotaBytes"] = "10485760";
        await using var server = new ServerProcess(config); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        Assert.Equal(401, (int)(await client.GetAsync("/api/v1/documents")).StatusCode);
        Assert.Equal(401, (int)(await client.GetAsync("/api/v1/documents/storage-usage")).StatusCode);
        void Actor(string actor) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: actor));
        Actor("owner"); var id = Guid.NewGuid();
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = id, name = "Before" })).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync($"/api/v1/documents/{id}/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync($"/api/v1/documents/{id}/commands/rename-document", new { commandId = Guid.NewGuid(), name = "After" })).StatusCode);
        Assert.Equal(400, (int)(await client.GetAsync("/api/v1/documents?limit=101")).StatusCode);
        Actor("viewer");
        var json = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents?limit=1"))!;
        Assert.Equal("After", (string?)json["items"]![0]!["name"]);
        Assert.Equal("Viewer", (string?)json["items"]![0]!["role"]);
        Assert.True((long?)json["items"]![0]!["storageBytes"] > 0);
        Assert.Null(json["ownedStorageBytes"]);
        var usage = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents?includeStorageUsage=true"))!;
        Assert.Equal(0L, (long?)usage["ownedStorageBytes"]);
        Assert.Equal(10485760L, (long?)usage["userQuotaBytes"]);
        var viewerUsage = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents/storage-usage"))!;
        Assert.Equal(0L, (long?)viewerUsage["ownedStorageBytes"]);
        Assert.Equal(10485760L, (long?)viewerUsage["userQuotaBytes"]);
        Actor("owner");
        usage = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents?includeStorageUsage=true"))!;
        Assert.Equal((long?)json["items"]![0]!["storageBytes"], (long?)usage["ownedStorageBytes"]);
        Assert.Equal(10485760L, (long?)usage["userQuotaBytes"]);
        var editorUsage = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents/storage-usage"))!;
        Assert.Equal((long?)usage["ownedStorageBytes"], (long?)editorUsage["ownedStorageBytes"]);
        Assert.True((long?)editorUsage["ownedStorageBytes"] < (long?)editorUsage["userQuotaBytes"]);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync($"/api/v1/documents/{id}/commands/rename-document", new { commandId = Guid.NewGuid(), name = "Still editable" })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync($"/api/v1/documents/{id}/commands/rename-document", new { commandId = Guid.NewGuid(), name = "Libraries/Still editable" })).StatusCode);
        Actor("viewer");
        var root = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents?folder=%2F"))!;
        Assert.Empty(root["items"]!.AsArray());
        Assert.Equal("Libraries", (string?)root["folders"]![0]);
        var nested = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents?folder=Libraries"))!;
        Assert.Equal("Libraries/Still editable", (string?)nested["items"]![0]!["name"]);
        Assert.Equal(400, (int)(await client.GetAsync("/api/v1/documents?folder=Libraries%2F%2FUI")).StatusCode);
        var search = JsonNode.Parse(await client.GetStringAsync("/api/v1/documents?search=editable"))!;
        Assert.Equal("Libraries/Still editable", (string?)search["items"]![0]!["name"]);
        using var schemaDoc = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/v1/schemas/DocumentListResponse.json"));
        Assert.True(JsonSchema.Build(schemaDoc.RootElement.Clone()).EvaluateNode(json).IsValid);
        Actor("outsider"); Assert.Empty(JsonNode.Parse(await client.GetStringAsync("/api/v1/documents"))!["items"]!.AsArray());
        Actor("owner"); await client.DeleteAsync($"/api/v1/documents/{id}/members/viewer");
        Actor("viewer"); Assert.Empty(JsonNode.Parse(await client.GetStringAsync("/api/v1/documents"))!["items"]!.AsArray());
        var api = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        var operation = api["paths"]!["/api/v1/documents"]!["get"]!;
        Assert.NotNull(operation["security"]![0]!["Bearer"]);
        Assert.Contains("DocumentListResponse", operation["responses"]!["200"]!.ToJsonString());
    }
}
