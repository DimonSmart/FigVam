using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;
using FigVam.Server.Documents;
using Json.Schema;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class CommandApiTests
{
    [Fact]
    public async Task DocumentNameApiValidatesAndAuthorizesRename()
    {
        using var key = RSA.Create(2048); var config = Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-name-api", Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        void Actor(string actor) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: actor));
        Actor("owner"); var id = Guid.NewGuid(); var root = $"/api/v1/documents/{id}";
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = id, name = "Initial" })).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync(root + "/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        var commandId = Guid.NewGuid(); var command = new { commandId, name = "Renamed" };
        Actor("viewer"); Assert.Equal(403, (int)(await client.PostAsJsonAsync(root + "/commands/rename-document", command)).StatusCode);
        Actor("owner");
        Assert.Equal(400, (int)(await client.PostAsJsonAsync(root + "/commands/rename-document", new { commandId = Guid.NewGuid(), name = "bad\nname" })).StatusCode);
        Assert.Equal(1, (await (await client.PostAsJsonAsync(root + "/commands/rename-document", command)).Content.ReadFromJsonAsync<CommandResponse>())!.Revision);
        Assert.Equal(1, (await (await client.PostAsJsonAsync(root + "/commands/rename-document", new { commandId, name = "ignored" })).Content.ReadFromJsonAsync<CommandResponse>())!.Revision);
        var doc = JsonNode.Parse(await client.GetStringAsync(root))!;
        Assert.Equal("Renamed", (string?)doc["items"]![0]!["name"]);
        var schema = JsonSchema.Build(System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/v1/schemas/RenameDocumentRequest.json")).RootElement.Clone());
        Assert.True(schema.EvaluateNode(JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(command))!).IsValid);
    }

    [Fact]
    public async Task ScreenDimensionsAreRequiredAndResizeUsesAuthorizedRevisionAwareApi()
    {
        using var key = RSA.Create(2048);
        var config = Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-dimension-api", Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        void Actor(string actor) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: actor));
        Actor("owner");
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var root = $"/api/v1/documents/{doc}";
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync(root + "/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-page", new { commandId = Guid.NewGuid(), pageId = page })).StatusCode);
        Assert.Equal(400, (int)(await client.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen })).StatusCode);
        Assert.Equal(400, (int)(await client.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen, dimensions = new { width = 100 } })).StatusCode);
        foreach (var small in new[] { new { width = 0d, height = 32d }, new { width = 32d, height = 31.9d } })
        {
            using var rejected = await client.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen, dimensions = small });
            Assert.Equal(400, (int)rejected.StatusCode);
            var error = (await rejected.Content.ReadFromJsonAsync<ApiError>())!;
            Assert.Equal("SCREEN_DIMENSIONS_TOO_SMALL", error.Code);
            Assert.Contains("at least 32", error.Detail);
        }
        using var malformed = await client.PostAsJsonAsync(root + "/commands/add-screen",
            new { commandId = Guid.NewGuid(), pageId = page, screenId = screen, dimensions = new { width = "bad", height = 32 } });
        Assert.Equal(400, (int)malformed.StatusCode);
        var dimensions = new { width = 320.5, height = 480.25 };
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen, dimensions })).StatusCode);
        var resizeId = Guid.NewGuid();
        var resize = new { commandId = resizeId, screenId = screen, dimensions = new { width = 0, height = 900 } };
        Actor("viewer");
        Assert.Equal(403, (int)(await client.PostAsJsonAsync(root + "/commands/resize-screen", resize)).StatusCode);
        Actor("outsider");
        Assert.Equal(403, (int)(await client.GetAsync(root + $"/screens/{screen}?revision=2")).StatusCode);
        Actor("owner");
        using var bad = await client.PostAsJsonAsync(root + "/commands/resize-screen", new { commandId = Guid.NewGuid(), screenId = screen, dimensions = new { width = -1, height = 0 } });
        Assert.Equal(400, (int)bad.StatusCode);
        Assert.Equal("INVALID_SCREEN_DIMENSIONS", (await bad.Content.ReadFromJsonAsync<ApiError>())!.Code);
        using var resized = await client.PostAsJsonAsync(root + "/commands/resize-screen", resize);
        Assert.Equal(200, (int)resized.StatusCode);
        Assert.Equal(3, (await resized.Content.ReadFromJsonAsync<CommandResponse>())!.Revision);
        using var repeated = await client.PostAsJsonAsync(root + "/commands/resize-screen", new { commandId = resizeId, screenId = screen, dimensions });
        Assert.Equal(3, (await repeated.Content.ReadFromJsonAsync<CommandResponse>())!.Revision);
        Actor("viewer");
        var old = JsonNode.Parse(await client.GetStringAsync(root + $"/screens/{screen}?revision=2&fields=dimensions"))!;
        Assert.Equal(320.5, (double)old["items"]![0]!["dimensions"]!["width"]!);
        var current = JsonNode.Parse(await client.GetStringAsync(root + $"/screens/{screen}"))!;
        Assert.Equal(0, (double)current["items"]![0]!["dimensions"]!["width"]!);
        Assert.Equal(900, (double)current["items"]![0]!["dimensions"]!["height"]!);
        using var schemaJson = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/v1/schemas/ResizeScreenRequest.json"));
        var schema = JsonSchema.Build(schemaJson.RootElement.Clone());
        Assert.True(schema.EvaluateNode(JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(resize))!).IsValid);
        Assert.False(schema.EvaluateNode(JsonNode.Parse($"{{\"commandId\":\"{Guid.NewGuid()}\",\"screenId\":\"{screen}\"}}")!).IsValid);
        using var dimensionsSchemaJson = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/v1/schemas/ScreenDimensions.json"));
        var dimensionsSchema = JsonSchema.Build(dimensionsSchemaJson.RootElement.Clone());
        Assert.False(dimensionsSchema.EvaluateNode(JsonNode.Parse("{\"width\":-1,\"height\":0}")!).IsValid);
        Assert.False(dimensionsSchema.EvaluateNode(JsonNode.Parse("{\"width\":1}")!).IsValid);
    }

    [Fact]
    public async Task CommandsRespectAuthorizationIdempotencyAndDocumentBoundaries()
    {
        using var key = RSA.Create(2048);
        var config = Production(key);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-command-api", Guid.NewGuid().ToString("N"));
        config["Storage__Directory"] = directory;
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        void Actor(string actor) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: actor));
        Actor("owner");
        var doc = Guid.NewGuid(); var other = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = other })).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync($"/api/v1/documents/{doc}/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        var root = $"/api/v1/documents/{doc}/commands/";
        var commandId = Guid.NewGuid();
        async Task<CommandResponse> Success(string route, object body, long revision)
        {
            using var response = await client.PostAsJsonAsync(root + route, body);
            Assert.Equal(200, (int)response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<CommandResponse>())!;
            Assert.Equal("ACCEPTED", result.Status); Assert.Equal(revision, result.Revision); return result;
        }
        async Task Refused(string route, object body, int status, string code)
        {
            using var response = await client.PostAsJsonAsync(root + route, body);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<ApiError>())!.Code);
        }
        var first = await Success("add-page", new { commandId, pageId = page }, 1);
        var repeated = await Success("add-page", new { commandId, pageId = Guid.NewGuid() }, 1);
        Assert.Equal(first.PageId, repeated.PageId); Assert.Equal(first.AffectedIds, repeated.AffectedIds);
        await Success("add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen , dimensions = new { width = 800, height = 600 } }, 2);
        await Refused("add-node", new { commandId = Guid.NewGuid(), parentId = screen, nodeId = Guid.NewGuid(), kind = "Html" }, 400, "UNSUPPORTED_NODE_KIND");
        await Refused("delete-node", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid() }, 404, "NODE_NOT_FOUND");
        await Refused("move-node", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), expectedParentId = screen, targetParentId = screen, position = 0 }, 404, "NODE_NOT_FOUND");
        await Refused("set-node-property", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), property = "width", value = new { type = "number", value = 1 } }, 404, "NODE_NOT_FOUND");
        await Refused("set-node-name", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), name = "Button" }, 404, "NODE_NOT_FOUND");
        await Refused("set-node-semantic-key", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), semanticKey = (string?)null }, 404, "NODE_NOT_FOUND");
        await Refused("set-node-tag", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), tag = (string?)null }, 404, "NODE_NOT_FOUND");
        var saved = await Success("save", new { commandId = Guid.NewGuid(), name = "checkpoint" }, 3);
        await Success("restore", new { commandId = Guid.NewGuid(), versionId = saved.VersionId }, 4);
        await Success("undo", new { commandId = Guid.NewGuid() }, 5);
        await Success("redo", new { commandId = Guid.NewGuid() }, 6);
        await Refused("rename-page", new { commandId = Guid.NewGuid(), pageId = Guid.NewGuid(), name = "Home" }, 404, "PAGE_NOT_FOUND");
        Actor("viewer");
        await Refused("rename-page", new { commandId = Guid.NewGuid(), pageId = page, name = "Home" }, 403, "FORBIDDEN");
        await Refused("add-page", new { commandId = Guid.NewGuid(), pageId = Guid.NewGuid() }, 403, "FORBIDDEN");
        await Refused("set-node-name", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), name = "Button" }, 403, "FORBIDDEN");
        await Refused("set-node-semantic-key", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), semanticKey = "submit" }, 403, "FORBIDDEN");
        await Refused("set-node-tag", new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), tag = "submit" }, 403, "FORBIDDEN");
        Actor("owner");
        await Refused("add-screen", new { commandId = Guid.NewGuid(), pageId = Guid.NewGuid(), screenId = Guid.NewGuid() , dimensions = new { width = 800, height = 600 } }, 404, "PAGE_NOT_FOUND");
        using var cross = await client.PostAsJsonAsync($"/api/v1/documents/{other}/commands/restore", new { commandId = Guid.NewGuid(), versionId = saved.VersionId });
        Assert.Equal(404, (int)cross.StatusCode);
        using var invalid = await client.PostAsync(root + "add-page", new StringContent($"{{\"commandId\":\"{Guid.NewGuid()}\",\"pageId\":\"{Guid.NewGuid()}\",\"actorId\":\"spoofed\"}}", Encoding.UTF8, "application/json"));
        Assert.Equal(400, (int)invalid.StatusCode);
        using var oversized = await client.PostAsync(root + "save", new StringContent(new string(' ', 17000) + "{}", Encoding.UTF8, "application/json"));
        Assert.Equal(413, (int)oversized.StatusCode);
        var storage = new SqliteDocumentJournal(directory, new VisualNodeProfile());
        Assert.Equal(6, (await storage.ReadAsync(doc))!.Revision);
        Assert.Equal(0, (await storage.ReadAsync(other))!.Revision);
        var renameId = Guid.NewGuid();
        await Success("rename-page", new { commandId = renameId, pageId = page, name = "Home" }, 7);
        await Success("rename-page", new { commandId = renameId, pageId = page, name = "Ignored" }, 7);
        await Refused("rename-page", new { commandId = Guid.NewGuid(), pageId = page, name = "bad\nname" }, 400, "INVALID_PAGE");
        Assert.Equal("Home", Assert.Single((await storage.ReadAsync(doc))!.Document.Pages).Name);
        Assert.Equal(7, (await storage.ReadAsync(doc))!.Revision);
    }

    [Fact]
    public async Task VisualCommandsAcceptTypedPropertyMapsAndReportTargetedRejections()
    {
        using var key = RSA.Create(2048);
        var config = Production(key);
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        var pageId = Guid.NewGuid();
        var screenId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        var root = $"/api/v1/documents/{documentId}/commands/";
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "add-page", new { commandId = Guid.NewGuid(), pageId })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "add-screen", new
        {
            commandId = Guid.NewGuid(), pageId, screenId, dimensions = new { width = 800, height = 600 }
        })).StatusCode);

        var add = new
        {
            commandId = Guid.NewGuid(), parentId = screenId, nodeId, kind = "Text",
            properties = new { text = new { type = "string", value = "Initial" } }
        };
        using var inserted = await client.PostAsJsonAsync(root + "add-node", add);
        Assert.Equal(200, (int)inserted.StatusCode);
        Assert.Equal(3, (await inserted.Content.ReadFromJsonAsync<CommandResponse>())!.Revision);
        var edit = new
        {
            commandId = Guid.NewGuid(), nodeId, expectedParentId = screenId, expectedRevision = 3,
            properties = new { x = new { type = "number", value = 30 }, width = new { type = "number", value = 160 } }
        };
        using var updated = await client.PostAsJsonAsync(root + "set-node-properties", edit);
        Assert.Equal(200, (int)updated.StatusCode);
        Assert.Equal(4, (await updated.Content.ReadFromJsonAsync<CommandResponse>())!.Revision);

        using var invalid = await client.PostAsJsonAsync(root + "set-node-properties", new
        {
            commandId = Guid.NewGuid(), nodeId,
            properties = new { x = 50 }
        });
        Assert.Equal(400, (int)invalid.StatusCode);
        using var dangling = await client.PostAsJsonAsync(root + "add-node", new
        {
            commandId = Guid.NewGuid(), parentId = screenId, nodeId = Guid.NewGuid(), kind = "Image",
            properties = new { asset = new { type = "asset", assetId = Guid.NewGuid() } }
        });
        Assert.Equal(404, (int)dangling.StatusCode);
        var diagnostic = (await dangling.Content.ReadFromJsonAsync<ApiError>())!;
        Assert.Equal("ASSET_NOT_FOUND", diagnostic.Code);
        Assert.Equal("asset", diagnostic.Property);
        using var schemaJson = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/v1/schemas/SetNodePropertiesRequest.json"));
        var schema = JsonSchema.Build(schemaJson.RootElement.Clone());
        Assert.True(schema.EvaluateNode(System.Text.Json.JsonSerializer.SerializeToNode(edit)!).IsValid);
        Assert.False(schema.EvaluateNode(System.Text.Json.JsonSerializer.SerializeToNode(new
        {
            edit.commandId, edit.nodeId, properties = new { x = 50 }
        })!).IsValid);
    }

    [Fact]
    public async Task CommandSchemasAndOpenApiDescribeRequestsAndResponses()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(Production(key));
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
        var api = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        foreach (var route in new[] { "add-token", "add-page", "add-screen", "resize-screen", "add-node", "delete-node", "move-node", "set-node-property", "set-node-properties", "set-node-name", "set-node-tag", "set-node-semantic-key", "save", "restore", "undo", "redo" })
        {
            var operation = api["paths"]![$"/api/v1/documents/{{documentId}}/commands/{route}"]!["post"]!;
            Assert.NotNull(operation["security"]![0]!["Bearer"]);
            Assert.Contains("CommandResponse", operation["responses"]!["200"]!.ToJsonString());
            Assert.Contains("ApiError", operation["responses"]!["409"]!.ToJsonString());
        }
        foreach (var type in new[] { typeof(AddTokenRequest), typeof(AddPageRequest), typeof(AddScreenRequest), typeof(ResizeScreenRequest), typeof(AddNodeRequest), typeof(DeleteNodeRequest), typeof(MoveNodeRequest), typeof(SetNodePropertyRequest), typeof(SetNodePropertiesRequest), typeof(SetNodeNameRequest), typeof(SetNodeTagRequest), typeof(SetNodeSemanticKeyRequest), typeof(SaveDocumentRequest), typeof(RestoreDocumentRequest), typeof(HistoryCommandRequest), typeof(CommandResponse) })
        {
            var schema = JsonNode.Parse(await client.GetStringAsync($"/api/v1/schemas/{type.Name}.json"))!;
            Assert.Equal(api["components"]!["schemas"]![type.Name]!["properties"]!.AsObject().Select(x => x.Key).Order(), schema["properties"]!.AsObject().Select(x => x.Key).Order());
            Assert.DoesNotContain("actorId", schema.ToJsonString());
        }
        using var document = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/v1/schemas/AddPageRequest.json"));
        var contract = JsonSchema.Build(document.RootElement.Clone());
        Assert.True(contract.EvaluateNode(JsonNode.Parse($"{{\"commandId\":\"{Guid.NewGuid()}\",\"pageId\":\"{Guid.NewGuid()}\"}}")!).IsValid);
        Assert.False(contract.EvaluateNode(JsonNode.Parse("{}")!).IsValid);

        var shadowSchemaJson = JsonNode.Parse(await client.GetStringAsync("/api/v1/schemas/SetNodePropertyRequest.json"))!;
        Assert.Contains("\"shadow\"", shadowSchemaJson.ToJsonString());
        var shadowContract = JsonSchema.Build(System.Text.Json.JsonSerializer.SerializeToElement(shadowSchemaJson));
        var shadowRequest = System.Text.Json.JsonSerializer.SerializeToNode(new
        {
            commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), property = "shadow",
            value = new { type = "shadow", offsetX = -2, offsetY = 12, blurRadius = 32, spreadRadius = -1,
                color = new { red = 15, green = 23, blue = 42, alpha = 41 } }
        })!.AsObject();
        Assert.True(shadowContract.EvaluateNode(shadowRequest).IsValid);
        shadowRequest["value"]!.AsObject().Remove("blurRadius");
        Assert.False(shadowContract.EvaluateNode(shadowRequest).IsValid);
    }
}


