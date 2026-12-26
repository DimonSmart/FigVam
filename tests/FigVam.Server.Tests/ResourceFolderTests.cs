using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using FigVam.Infrastructure.Documents;
using FigVam.Server.Documents;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class ResourceFolderTests
{
    private static DesignToken Token(Guid id, string name, TokenExpression? expression = null) =>
        new(id, name, TokenType.Spacing, new Dictionary<TokenTheme, TokenExpression>
        {
            [TokenTheme.Light] = expression ?? new LiteralTokenValue(new SpacingValue(8)),
            [TokenTheme.Dark] = expression ?? new LiteralTokenValue(new SpacingValue(12))
        });

    [Theory]
    [InlineData("tokens")]
    [InlineData("images")]
    public async Task FolderCommandsAreAtomicRevisionedReversibleAndDurable(string kind)
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-folders-" + Guid.NewGuid());
        var id = Guid.NewGuid(); var owner = new DocumentActor("owner"); var editor = new DocumentActor("editor");
        var viewer = new DocumentActor("viewer");
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var third = Guid.NewGuid();
        SqliteDocumentJournal Journal() => new(directory, new EmptyNodeProfile());
        DocumentCommandHandler Handler() { var journal = Journal(); return new(journal, journal, new EmptyNodeProfile()); }
        async Task<DocumentState> Read() => (await Journal().ReadAsync(id))!;
        async Task<CommandResult> Edit(string action, string? source = null, string? destination = null,
            Guid[]? ids = null, bool promote = false, DocumentActor? actor = null, long? revision = null) =>
            await Handler().HandleAsync(new EditResourceFoldersCommand(id, Guid.NewGuid(), revision ?? (await Read()).Revision,
                kind, action, source, destination, ids, promote), actor ?? owner);
        string Name(DocumentStructure doc, Guid resource) => kind == "tokens"
            ? doc.Tokens.Single(t => t.Id == resource).Name
            : ImageAssetNames.EffectiveName(doc.Assets.Single(a => a.Id == resource));
        var sep = kind == "tokens" ? "." : "/";
        try
        {
            await Journal().CreateAsync(new(id), owner);
            await Journal().SetMemberAsync(id, editor.Id, DocumentRole.Editor, owner);
            await Journal().SetMemberAsync(id, viewer.Id, DocumentRole.Viewer, owner);
            var original = await Read();
            Assert.Null(original.Document.ResourceFolders);
            Assert.Equal("FORBIDDEN", (await Edit("create", destination: "Empty", actor: viewer)).Code);
            Assert.True((await Edit("create", destination: "Empty")).Accepted);
            Assert.True((await Edit("create", destination: "Empty/Nested", actor: editor)).Accepted);
            Assert.True((await Edit("create", destination: "Target")).Accepted);
            Assert.Equal("RESOURCE_FOLDER_CONFLICT", (await Edit("create", destination: "target")).Code);
            Assert.Equal("REVISION_CONFLICT", (await Edit("create", destination: "Stale", revision: 0)).Code);
            Assert.Equal(new[] { "Empty", "Empty/Nested", "Target" }, ResourceFolders.Explicit((await Read()).Document, kind));
            Assert.Empty(ResourceFolders.Explicit((await Read()).Document, kind == "tokens" ? "images" : "tokens"));
            var json = DocumentJsonFormat.Serialize(new(1, (await Read()).Revision, null, (await Read()).Document));
            var roundtrip = JsonSerializer.Deserialize<DocumentJsonExport>(json, DocumentJsonFormat.CreateOptions())!;
            Assert.True(DocumentStructuralEquality.Equal(roundtrip.Document, (await Read()).Document));
            if (kind == "tokens")
            {
                Assert.True((await Handler().HandleAsync(new AddTokenCommand(id, Guid.NewGuid(), Token(first, "Primary")), owner)).Accepted);
                Assert.True((await Handler().HandleAsync(new AddTokenCommand(id, Guid.NewGuid(), Token(second, "Secondary", new TokenAlias(first))), owner)).Accepted);
                Assert.True((await Handler().HandleAsync(new AddTokenCommand(id, Guid.NewGuid(), Token(third, "Target.Primary")), owner)).Accepted);
            }
            else
            {
                var png = DocumentAssetTests.Png();
                foreach (var (asset, name) in new[] { (first, "Primary"), (second, "Secondary"), (third, "Target/Primary") })
                    Assert.True((await Handler().HandleAsync(new UploadDocumentAssetCommand(id, Guid.NewGuid(), asset, "image/png", png, Name: name), owner)).Accepted);
            }
            // The same namespace can receive independent changes by different editors.
            Assert.True((await Edit("create", destination: "OwnerFolder")).Accepted);
            Assert.True((await Edit("create", destination: "EditorFolder", actor: editor)).Accepted);
            Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(id, Guid.NewGuid()), owner)).Accepted);
            Assert.DoesNotContain("OwnerFolder", ResourceFolders.Explicit((await Read()).Document, kind));
            Assert.Contains("EditorFolder", ResourceFolders.Explicit((await Read()).Document, kind));
            Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(id, Guid.NewGuid()), owner)).Accepted);
            Assert.Contains("OwnerFolder", ResourceFolders.Explicit((await Read()).Document, kind));
            var before = await Read();
            Assert.Equal("RESOURCE_FOLDER_CONFLICT", (await Edit("move-resources", destination: "Target", ids: [first, second])).Code);
            Assert.Equal(before.Revision, (await Read()).Revision);
            Assert.True(DocumentStructuralEquality.Equal(before.Document, (await Read()).Document));
            Assert.True((await Edit("move-resources", destination: "Empty/Nested", ids: [first, second])).Accepted);
            var moved = await Read();
            Assert.Equal("Empty" + sep + "Nested" + sep + "Primary", Name(moved.Document, first));
            Assert.Equal("Empty" + sep + "Nested" + sep + "Secondary", Name(moved.Document, second));
            Assert.Equal(before.Revision + 1, moved.Revision);
            Assert.Equal(2, ResourceFolders.Tree(moved.Document, kind).Children.Single(n => n.Path == "Empty").ResourceCount);
            Assert.Equal("INVALID_RESOURCE_PATH", (await Edit("move-folder", source: "Empty", destination: "Empty/Nested")).Code);
            Assert.Equal("RESOURCE_FOLDER_NOT_EMPTY", (await Edit("delete", source: "Empty")).Code);
            Assert.True((await Edit("rename", source: "Empty", destination: "Renamed")).Accepted);
            Assert.True((await Edit("move-folder", source: "Renamed", destination: "Target")).Accepted);
            var nested = await Read();
            Assert.Equal("Target" + sep + "Renamed" + sep + "Nested" + sep + "Primary", Name(nested.Document, first));
            Assert.True((await Handler().HandleAsync(new UndoDocumentCommand(id, Guid.NewGuid()), owner)).Accepted);
            Assert.Equal("Renamed" + sep + "Nested" + sep + "Primary", Name((await Read()).Document, first));
            Assert.True((await Handler().HandleAsync(new RedoDocumentCommand(id, Guid.NewGuid()), owner)).Accepted);
            Assert.True(DocumentStructuralEquality.Equal(nested.Document, (await Read()).Document));
            Assert.True((await Edit("move-resources", destination: "", ids: [first, second])).Accepted);
            Assert.Equal("Primary", Name((await Read()).Document, first));
            Assert.Equal("Secondary", Name((await Read()).Document, second));
            Assert.True((await Edit("delete", source: "Target/Renamed/Nested")).Accepted);
            var final = await Read();
            Assert.DoesNotContain("Target/Renamed/Nested", ResourceFolders.Explicit(final.Document, kind));
            if (kind == "tokens")
                Assert.Equal(new TokenAlias(first), final.Document.Tokens.Single(t => t.Id == second).Values[TokenTheme.Light]);
            else
            {
                var assets = new DocumentAssets(Journal(), Journal(), Journal(), Journal(), new EmptyNodeProfile());
                Assert.Equal(DocumentAssetTests.Png(), (await assets.ReadAsync(id, first, owner)).Content!.Content);
            }
            var query = await ResourceFolderQueries.ReadAsync(Journal(), Journal(), id, kind, final.Revision, viewer, default);
            Assert.Equal("OK", query.Code);
            Assert.Equal(3, query.Response!.Root.ResourceCount);
            Assert.Equal("FORBIDDEN", (await ResourceFolderQueries.ReadAsync(Journal(), Journal(), id, kind, null, new("outsider"), default)).Code);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task MalformedTokenPathIsNotReportedAsAnOccupiedFolder()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-token-path-" + Guid.NewGuid());
        var documentId = Guid.NewGuid(); var owner = new DocumentActor("owner");
        try
        {
            var journal = new SqliteDocumentJournal(directory, new EmptyNodeProfile());
            var handler = new DocumentCommandHandler(journal, journal, new EmptyNodeProfile());
            Assert.True((await journal.CreateAsync(new(documentId), owner)).Accepted);
            var before = (await journal.ReadAsync(documentId))!.Revision;
            var bad = await handler.HandleAsync(new AddTokenCommand(documentId, Guid.NewGuid(), Token(Guid.NewGuid(), "Brand / Primary")), owner);
            Assert.Equal("INVALID_RESOURCE_PATH", bad.Code);
            Assert.Equal(before, (await journal.ReadAsync(documentId))!.Revision);
            var id = Guid.NewGuid();
            Assert.True((await handler.HandleAsync(new AddTokenCommand(documentId, Guid.NewGuid(), Token(id, "Brand/Primary")), owner)).Accepted);
            var saved = (await journal.ReadAsync(documentId))!;
            var rename = await handler.HandleAsync(new RenameTokenCommand(documentId, Guid.NewGuid(), id, "Brand / Secondary", saved.Revision), owner);
            Assert.Equal("INVALID_RESOURCE_PATH", rename.Code);
            Assert.Equal(saved.Revision, (await journal.ReadAsync(documentId))!.Revision);
            Assert.Equal("Brand/Primary", (await journal.ReadAsync(documentId))!.Document.Tokens.Single().Name);
            var conflict = await handler.HandleAsync(new AddTokenCommand(documentId, Guid.NewGuid(), Token(Guid.NewGuid(), "Brand")), owner);
            Assert.Equal("RESOURCE_FOLDER_CONFLICT", conflict.Code);
            Assert.Equal(saved.Revision, (await journal.ReadAsync(documentId))!.Revision);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void MixedTokenPathsAndLegacyConflictsRemainReadable()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var doc = new DocumentStructure(Guid.NewGuid(), [], [], [])
        {
            Tokens = [Token(first, "Colors.Brand/Primary"), Token(second, "Colors.Brand/Secondary")]
        };
        var result = ResourceFolders.Edit(doc, "tokens", "rename", "Colors", "Palette");
        Assert.Equal("OK", result.Code);
        Assert.Equal("Palette.Brand/Primary", result.Document!.Tokens[0].Name);
        var legacy = doc with { Tokens = [.. doc.Tokens, Token(Guid.NewGuid(), "Colors")] };
        Assert.Equal(3, ResourceFolders.Tree(legacy, "tokens").ResourceCount);
        Assert.Equal("OK", ResourceFolders.Edit(legacy, "images", "create", null, "Empty").Code);
        Assert.Equal("RESOURCE_FOLDER_CONFLICT", ResourceFolders.Edit(doc, "tokens", "create", null, "Colors/Brand/Primary").Code);
    }

    [Theory]
    [InlineData("tokens")]
    [InlineData("images")]
    public async Task RestContractIsRevisionPinnedAndRejectsViewerMutations(string kind)
    {
        using var key = RSA.Create(2048); var config = Production(key);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-folder-api-" + Guid.NewGuid());
        config["Storage__Directory"] = directory;
        try
        {
            await using var server = new ServerProcess(config);
            await server.WaitUntilReadyAsync(); using var client = server.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
            var id = Guid.NewGuid(); var route = $"/api/v1/documents/{id}";
            Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = id })).StatusCode);
            var edit = new { commandId = Guid.NewGuid(), expectedRevision = 0, kind, action = "create", destination = "Empty" };
            Assert.Equal(200, (int)(await client.PostAsJsonAsync(route + "/commands/edit-resource-folders", edit)).StatusCode);
            var old = await client.GetFromJsonAsync<ResourceFolderTreeResponse>(route + "/resource-folders?kind=" + kind + "&revision=0");
            Assert.Empty(old!.ExplicitPaths);
            var current = await client.GetFromJsonAsync<ResourceFolderTreeResponse>(route + "/resource-folders?kind=" + kind + "&revision=1");
            Assert.Equal("Empty", Assert.Single(current!.ExplicitPaths));
            Assert.Equal(200, (int)(await client.PutAsJsonAsync(route + "/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "viewer"));
            Assert.Equal(200, (int)(await client.GetAsync(route + "/resource-folders?kind=" + kind)).StatusCode);
            Assert.Equal(403, (int)(await client.PostAsJsonAsync(route + "/commands/edit-resource-folders", edit)).StatusCode);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
