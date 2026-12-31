using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Json.Schema;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpProtocolTests
{
    [Fact]
    public async Task ExecuteBatchAdvertisesObjectArgumentsAndRejectsEncodedJsonAtomically()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "Batch schema" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        var schema = (await mcp.ListToolsAsync()).Single(t => t.Name == "execute_batch").JsonSchema;
        var operationsSchema = schema.GetProperty("properties").GetProperty("operations");
        var operation = operationsSchema.GetProperty("items");
        var argumentsSchema = operation.GetProperty("properties").GetProperty("arguments");
        Assert.True(argumentsSchema.TryGetProperty("type", out var type), argumentsSchema.GetRawText());
        Assert.Equal("object", type.GetString());
        Assert.Contains("arguments", operation.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(128, operationsSchema.GetProperty("maxItems").GetInt32());
        var validator = JsonSchema.Build(schema, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        var revision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var batch = new { expectedRevision = revision, operations = new object[]
        {
            new { id = "page", command = "create_page", arguments = new { name = "Object arguments" } },
            new { id = "screen", command = "create_screen", arguments = new
                { pageId = new Dictionary<string, string> { ["$ref"] = "page.pageId" }, width = 320, height = 240 } },
            new { id = "tabs", command = "create_node", arguments = new
                { parentId = new Dictionary<string, string> { ["$ref"] = "screen.screenId" }, kind = "TabControl" } },
            new { id = "color", command = "create_token", arguments = new { name = "batch.color", type = "Color", light = "#00000040", dark = "#FFFFFF60" } },
            new { id = "shadow", command = "create_token", arguments = new { name = "batch.shadow", type = "Shadow",
                light = new { offsetX = 0, offsetY = 4, blurRadius = 8, spreadRadius = 0, color = new { tokenId = new Dictionary<string, string> { ["$ref"] = "color.tokenId" } } },
                dark = new { offsetX = 0, offsetY = 4, blurRadius = 8, spreadRadius = 0, color = new { tokenId = new Dictionary<string, string> { ["$ref"] = "color.tokenId" } } } } }
        } };
        Assert.True(validator.EvaluateNode(JsonSerializer.SerializeToNode(batch)!).IsValid);
        var result = await Call("execute_batch", batch);
        Assert.Equal(revision + 1, result.GetProperty("revision").GetInt64());
        Assert.Equal(5, result.GetProperty("results").GetArrayLength());
        var tabId = result.GetProperty("results")[2].GetProperty("nodeId").GetGuid();
        Assert.Equal("TabControl", (await Call("get_node", new { nodeId = tabId })).GetProperty("items")[0].GetProperty("kind").GetString());
        var templatePage = Assert.Single((await Call("list_pages")).GetProperty("items").EnumerateArray(),
            p => p.GetProperty("name").GetString() == "Control Templates");
        Assert.Single((await Call("list_screens", new { pageId = templatePage.GetProperty("id").GetGuid() })).GetProperty("items").EnumerateArray());

        // The envelope must preserve non-object inputs long enough for the batch executor
        // to report a precise, atomic rejection rather than a generic binder error.
        var invalidBatch = new { expectedRevision = revision + 1, operations = new object[]
        {
            new { id = "page", command = "create_page", arguments = new { name = "Should roll back" } },
            new { id = "encoded", command = "create_page", arguments = "{\"name\":\"Encoded JSON\"}" }
        } };
        Assert.False(validator.EvaluateNode(JsonSerializer.SerializeToNode(invalidBatch)!).IsValid);
        var rejection = await Call("execute_batch", invalidBatch, true);
        Assert.Equal("INVALID_BATCH_ARGUMENTS", rejection.GetProperty("code").GetString());
        Assert.Equal("encoded", rejection.GetProperty("failedOperation").GetString());
        Assert.Equal(1, rejection.GetProperty("operationIndex").GetInt32());
        Assert.Equal("arguments", rejection.GetProperty("propertyPath").GetString());
        Assert.Equal("Object", rejection.GetProperty("expected").GetString());
        Assert.Equal("String", rejection.GetProperty("actual").GetString());
        Assert.True(rejection.GetProperty("rolledBack").GetBoolean());
        Assert.Equal(revision + 1, (await Call("get_document")).GetProperty("revision").GetInt64());
        Assert.DoesNotContain((await Call("list_pages")).GetProperty("items").EnumerateArray(), p => p.GetProperty("name").GetString() == "Should roll back");
    }

    [Fact]
    public async Task LayerCollectionsRejectMaskedLegacyWritesWithoutChangingSavedFallback()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(ServerTestIdentity.Production(key));
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "Appearance precedence" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        var pageId = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, width = 800, height = 600 })).GetProperty("screenId").GetGuid();
        var nodeId = (await Call("create_node", new { parentId = screenId, kind = "Frame",
            properties = new { backgroundColor = "#123456", layerBlur = 2 } })).GetProperty("nodeId").GetGuid();
        var layerEdit = await Call("set_node_properties", new { nodeId,
            properties = new { fills = Array.Empty<object>(), effects = Array.Empty<object>() } });
        var revision = layerEdit.GetProperty("revision").GetInt64();
        var rejected = await Call("set_node_properties", new { nodeId, properties = new { backgroundColor = "#FF0000", opacity = .5 } }, true);
        Assert.Equal("INVALID_PROPERTY_VALUE", rejected.GetProperty("code").GetString());
        Assert.Equal("backgroundColor", rejected.GetProperty("property").GetString());
        Assert.Contains("masked by 'fills'", rejected.GetProperty("message").GetString());
        var effect = await Call("set_node_properties", new { nodeId, properties = new { layerBlur = 8 } }, true);
        Assert.Equal("INVALID_PROPERTY_VALUE", effect.GetProperty("code").GetString());
        Assert.Contains("masked by 'effects'", effect.GetProperty("message").GetString());
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());
        var restored = await Call("remove_node_properties", new { nodeId, expectedRevision = revision,
            properties = new[] { "fills", "effects" } });
        Assert.Equal(revision + 1, restored.GetProperty("revision").GetInt64());
        var properties = (await Call("get_node", new { nodeId })).GetProperty("items")[0].GetProperty("properties");
        Assert.Equal(18, properties.GetProperty("backgroundColor").GetProperty("red").GetInt32());
        Assert.Equal(2, properties.GetProperty("layerBlur").GetProperty("value").GetDouble());
        Assert.False(properties.TryGetProperty("fills", out _));
        Assert.False(properties.TryGetProperty("opacity", out _));
        await Call("set_node_properties", new { nodeId, properties = new { backgroundColor = "#FF0000" } });
    }

    [Fact]
    public async Task StandaloneToolRejectsCrossCommandReceiptWithoutPublishingMutation()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "Typed receipts" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        var commandId = Guid.NewGuid();
        var dataset = await Call("create_dataset", new { commandId, name = "Cards", fixtureJson = "[]" });
        var retry = await Call("create_dataset", new { commandId, name = "Cards", fixtureJson = "[]" });
        Assert.Equal(dataset.GetRawText(), retry.GetRawText());
        var conflict = await Call("create_token", new { commandId, name = "Brand/Primary", type = "Color", light = "#000000", dark = "#FFFFFF" }, true);
        Assert.Equal("COMMAND_ID_IN_USE", conflict.GetProperty("code").GetString());
        Assert.False(conflict.TryGetProperty("tokenId", out _));
        Assert.Equal(dataset.GetProperty("revision").GetInt64(), (await Call("get_document")).GetProperty("revision").GetInt64());
        Assert.Empty((await Call("list_tokens")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task OfficialClientEditsOnlyGrantedDocumentAndRevocationSurvivesReconnect()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-mcp-" + Guid.NewGuid().ToString("N"));
        config["Storage__Directory"] = directory;
        config["PLAYWRIGHT_BROWSERS_PATH"] = Path.Combine(directory, "missing-chromium");
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        var foreignId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "MCP test" })).EnsureSuccessStatusCode();
        using var foreignOwner = server.CreateClient();
        foreignOwner.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "other-owner"));
        (await foreignOwner.PostAsJsonAsync("/api/v1/documents", new { documentId = foreignId, name = "Foreign document" })).EnsureSuccessStatusCode();
        var grantPath = McpTestAccess.Path;
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        Assert.True(grant.Headers.CacheControl?.NoStore == true);
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        var token = access.GetProperty("token").GetString()!;
        var endpoint = new Uri(access.GetProperty("endpoint").GetString()!);
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }));
        var tools = await mcp.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "get_document");
        Assert.Contains(tools, t => t.Name == "get_server_info");
        Assert.Contains(tools, t => t.Name == "discover_preview_collections");
        Assert.Contains(tools, t => t.Name == "list_commands");
        Assert.Contains(tools, t => t.Name == "execute_batch");
        Assert.Contains(tools, t => t.Name == "list_guides");
        Assert.Contains(tools, t => t.Name == "create_guide");
        Assert.Contains(tools, t => t.Name == "move_guide");
        Assert.Contains(tools, t => t.Name == "delete_guide");
        Assert.Equal(tools.Count, tools.Select(t => t.Name).Distinct(StringComparer.Ordinal).Count());
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        var doc = await Call("get_document");
        Assert.Equal(documentId, doc.GetProperty("documentId").GetGuid());
        var batchRevision = doc.GetProperty("revision").GetInt64();
        var info = await Call("get_server_info");
        Assert.False(string.IsNullOrWhiteSpace(info.GetProperty("applicationVersion").GetString()));
        Assert.Equal("3", info.GetProperty("mcpContractVersion").GetString());
        Assert.NotEqual(Guid.Empty, info.GetProperty("buildId").GetGuid());
        Assert.True(info.TryGetProperty("gitCommit", out var gitCommit));
        if (gitCommit.ValueKind != JsonValueKind.Null)
            Assert.Matches("^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$", gitCommit.GetString()!);
        if (Environment.GetEnvironmentVariable("GITHUB_SHA") is { Length: 40 } ciCommit)
            Assert.Equal(ciCommit, gitCommit.GetString(), ignoreCase: true);
        Assert.True(info.TryGetProperty("buildTimestamp", out var buildTimestamp));
        if (buildTimestamp.ValueKind != JsonValueKind.Null)
            Assert.True(DateTimeOffset.TryParse(buildTimestamp.GetString(), out _));
        Assert.True(DateTimeOffset.TryParse(info.GetProperty("processStartedAtUtc").GetString(), out _));
        Assert.Equal(info.GetRawText(), (await Call("get_server_info")).GetRawText());
        Assert.Equal(batchRevision, (await Call("get_document")).GetProperty("revision").GetInt64());

        var createScreenSchema = await Call("get_command_schema", new { command = "create_screen", section = "input" });
        var createScreen = tools.Single(t => t.Name == "create_screen");
        foreach (var axis in new[] { "width", "height" })
        {
            Assert.Equal(32, createScreen.JsonSchema.GetProperty("properties").GetProperty(axis).GetProperty("minimum").GetDouble());
            foreach (var section in new[] { "standaloneInputSchema", "batchInputSchema" })
                Assert.Equal(32, createScreenSchema.GetProperty(section).GetProperty("properties").GetProperty(axis).GetProperty("minimum").GetDouble());
        }
        var expectedRoles = FigVam.Domain.Components.ControlTemplateContracts.All
            .SelectMany(c => c.Parts).Where(p => p.IsFunctional).Select(p => p.Name)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var preview = tools.Single(t => t.Name == "simulate_preview").JsonSchema
            .GetProperty("properties").GetProperty("events").GetProperty("items").GetProperty("properties");
        Assert.Equal(expectedRoles, preview.GetProperty("role").GetProperty("anyOf")[0].GetProperty("enum")
            .EnumerateArray().Select(v => v.GetString()).ToArray());
        Assert.Equal(FigVam.Application.Documents.ControlInteractionEngine.SupportedEvents.ToArray(),
            preview.GetProperty("event").GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ToArray());
        Assert.True(preview.TryGetProperty("partKey", out _));
        Assert.True(preview.TryGetProperty("collectionAddress", out _));
        var responseSchema = tools.Single(t => t.Name == "simulate_preview").JsonSchema.GetProperty("properties");
        Assert.Equal("Summary", responseSchema.GetProperty("responseMode").GetProperty("default").GetString());
        Assert.Equal(128, responseSchema.GetProperty("functionalPartLimit").GetProperty("maximum").GetInt32());
        var collectionSchema = tools.Single(t => t.Name == "discover_preview_collections").JsonSchema.GetProperty("properties");
        Assert.Equal(64, collectionSchema.GetProperty("functionalPartLimit").GetProperty("maximum").GetInt32());
        var previewValidator = JsonSchema.Build(tools.Single(t => t.Name == "simulate_preview").JsonSchema,
            new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        var collectionEvent = new
        {
            screenId = Guid.NewGuid(),
            events = new[] { new { nodeId = Guid.Empty, @event = "Click", role = "OptionItem", partKey = "ready",
                collectionAddress = new { repeaterId = Guid.NewGuid(), itemKey = "s:row", nodeId = Guid.NewGuid() } } }
        };
        Assert.True(previewValidator.EvaluateNode(JsonSerializer.SerializeToNode(collectionEvent)!).IsValid);
        Assert.True(previewValidator.EvaluateNode(JsonSerializer.SerializeToNode(new
        {
            sessionId = Guid.NewGuid(), sessionVersion = 2, operationId = Guid.NewGuid(),
            events = new[] { new { nodeId = Guid.NewGuid(), @event = "Click" } }
        })!).IsValid);
        foreach (var name in new[] { "render_screen", "get_screen_layout" })
        {
            var part = tools.Single(t => t.Name == name).JsonSchema.GetProperty("properties")
                .GetProperty("partStates").GetProperty("anyOf")[1].GetProperty("items").GetProperty("properties");
            Assert.Equal(expectedRoles, part.GetProperty("role").GetProperty("anyOf")[0].GetProperty("enum")
                .EnumerateArray().Select(v => v.GetString()).ToArray());
            Assert.True(part.TryGetProperty("partKey", out _));
            Assert.True(part.TryGetProperty("surfaceId", out _));
        }
        var batchId = Guid.NewGuid();
        var operations = new object[]
        {
            new { id = "page", command = "create_page", arguments = new { name = "Atomic" } },
            new { id = "screen", command = "create_screen", arguments = new { pageId = new Dictionary<string,string> { ["$ref"] = "page.pageId" }, width = 320, height = 240 } },
            new { id = "color", command = "create_token", arguments = new { name = "batch.color", type = "Color", light = "#00000040", dark = "#FFFFFF60" } },
            new { id = "shadow", command = "create_token", arguments = new { name = "batch.shadow", type = "Shadow",
                light = new { offsetX = 0, offsetY = 4, blurRadius = 8, spreadRadius = 0, color = new { tokenId = new Dictionary<string,string> { ["$ref"] = "color.tokenId" } } },
                dark = new { offsetX = 0, offsetY = 4, blurRadius = 8, spreadRadius = 0, color = new { tokenId = new Dictionary<string,string> { ["$ref"] = "color.tokenId" } } } } },
            new { id = "button", command = "create_node", arguments = new {
                parentId = new Dictionary<string,string> { ["$ref"] = "screen.screenId" }, kind = "Button",
                properties = new { shadow = new { tokenId = new Dictionary<string,string> { ["$ref"] = "shadow.tokenId" } } } } }
        };
        var batchArgs = new { commandId = batchId, expectedRevision = batchRevision, operations };
        var batch = await Call("execute_batch", batchArgs);
        Assert.Equal(batchRevision + 1, batch.GetProperty("revision").GetInt64());
        Assert.Equal(batch.GetRawText(), (await Call("execute_batch", batchArgs)).GetRawText());
        var batchNode = batch.GetProperty("results")[4].GetProperty("nodeId").GetGuid();
        var shadowColor = (await Call("get_node", new { nodeId = batchNode, includeResolvedProperties = true, theme = "Dark" }))
            .GetProperty("items")[0].GetProperty("resolvedProperties").GetProperty("shadow").GetProperty("color");
        Assert.Equal(96, shadowColor.GetProperty("alpha").GetInt32());
        var failed = await Call("execute_batch", new { expectedRevision = batchRevision + 1, operations = new object[]
        {
            new { id = "temporary", command = "create_page", arguments = new { name = "Not committed" } },
            new { id = "broken", command = "create_screen", arguments = new { pageId = new Dictionary<string,string> { ["$ref"] = "future.pageId" }, width = 320, height = 240 } }
        } }, true);
        Assert.True(failed.GetProperty("rolledBack").GetBoolean());
        Assert.Equal(1, failed.GetProperty("operationIndex").GetInt32());
        Assert.Equal("create_screen", failed.GetProperty("command").GetString());
        Assert.Equal("arguments.pageId", failed.GetProperty("propertyPath").GetString());
        Assert.NotEmpty(failed.GetProperty("expected").GetString()!);
        Assert.NotEmpty(failed.GetProperty("actual").GetString()!);
        Assert.Equal(batchRevision + 1, (await Call("get_document")).GetProperty("revision").GetInt64());
        Assert.DoesNotContain((await Call("list_pages")).GetProperty("items").EnumerateArray(), p => p.GetProperty("name").GetString() == "Not committed");
        async Task<JsonElement> InvalidArguments(string command, object arguments, string path, string expected, string actual, string code = "INVALID_BATCH_ARGUMENTS")
        {
            var retryId = Guid.NewGuid();
            var args = new { commandId = retryId, expectedRevision = batchRevision + 1,
                operations = new[] { new { id = "invalid", command, arguments } } };
            var rejection = await Call("execute_batch", args, true);
            Assert.Equal(code, rejection.GetProperty("code").GetString());
            Assert.Equal(path, rejection.GetProperty("propertyPath").GetString());
            Assert.Equal(expected, rejection.GetProperty("expected").GetString());
            Assert.Equal(actual, rejection.GetProperty("actual").GetString());
            Assert.Equal(rejection.GetRawText(), (await Call("execute_batch", args, true)).GetRawText());
            return rejection;
        }
        await InvalidArguments("create_screen", new { pageId = Guid.NewGuid(), width = "not-a-number", height = 100 },
            "arguments.width", "Number", "String");
        await InvalidArguments("create_screen", new { width = 100, height = 100 },
            "arguments.pageId", "GUID", "Missing");
        await InvalidArguments("create_screen", new { pageId = "not-a-guid", width = 100, height = 100 },
            "arguments.pageId", "GUID", "Invalid GUID format");
        await InvalidArguments("create_page", new { typo = true }, "arguments.typo", "A declared property", "Unknown property");
        await InvalidArguments("set_component_slot_content", new { nodeId = batchNode, slotId = Guid.NewGuid(), contentNodeIds = new[] { "bad" } },
            "arguments.contentNodeIds[0]", "GUID", "Invalid GUID format");
        await InvalidArguments("create_screen", new { pageId = new Dictionary<string, object> { ["$ref"] = 42 }, width = 100, height = 100 },
            "arguments.pageId", "Single-property object with a string $ref", "Number");
        var badField = await Call("execute_batch", new { expectedRevision = batchRevision + 1, operations = new object[]
        {
            new { id = "page", command = "create_page", arguments = new { name = "Temporary" } },
            new { id = "bad", command = "create_screen", arguments = new { pageId = new Dictionary<string, string> { ["$ref"] = "page.nodeId" }, width = 100, height = 100 } }
        } }, true);
        Assert.Equal("pageId", badField.GetProperty("expected").GetString());
        Assert.Equal("Undeclared result field", badField.GetProperty("actual").GetString());
        Assert.Equal(batchRevision + 1, (await Call("get_document")).GetProperty("revision").GetInt64());

        doc = await Call("get_document");
        var commandId = Guid.NewGuid();
        var page = await Call("create_page", new { commandId, name = "Login Prototype" });
        Assert.Equal(doc.GetProperty("revision").GetInt64() + 1, page.GetProperty("revision").GetInt64());
        Assert.Equal(page.GetRawText(), (await Call("create_page", new { commandId })).GetRawText());
        var pageId = page.GetProperty("pageId").GetGuid();
        Assert.Equal("Login Prototype", (await Call("list_pages")).GetProperty("items").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == pageId).GetProperty("name").GetString());
        await Call("rename_page", new { pageId, name = "Login" });
        var screenRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        foreach (var (width, height) in new[] { (0d, 32d), (32d, 31.9d) })
        {
            var rejected = await Call("create_screen", new { pageId, width, height }, true);
            Assert.Equal("SCREEN_DIMENSIONS_TOO_SMALL", rejected.GetProperty("code").GetString());
            Assert.Contains("at least 32", rejected.GetProperty("message").GetString());
        }
        var smallBatch = await Call("execute_batch", new { expectedRevision = screenRevision, operations = new[]
        {
            new { id = "tooSmall", command = "create_screen", arguments = new { pageId, width = 31.9, height = 32 } }
        } }, true);
        Assert.Equal("SCREEN_DIMENSIONS_TOO_SMALL", smallBatch.GetProperty("code").GetString());
        Assert.True(smallBatch.GetProperty("rolledBack").GetBoolean());
        Assert.Equal(screenRevision, (await Call("get_document")).GetProperty("revision").GetInt64());
        var screenResult = await Call("create_screen", new { pageId, width = 800, height = 600, name = "Sign in" });
        Assert.Equal(screenRevision + 1, screenResult.GetProperty("revision").GetInt64());
        var screenId = screenResult.GetProperty("screenId").GetGuid();
        var guideRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var guide = await Call("create_guide", new { screenId, axis = "y", position = 25, expectedRevision = guideRevision });
        var guideId = guide.GetProperty("guideId").GetGuid();
        var listedGuide = (await Call("list_guides", new { screenId })).GetProperty("items")[0].GetProperty("guides")[0];
        Assert.Equal(guideId, listedGuide.GetProperty("id").GetGuid());
        Assert.Equal("y", listedGuide.GetProperty("axis").GetString());
        await Call("move_guide", new { screenId, guideId, position = 50, expectedRevision = guideRevision + 1 });
        Assert.Equal(50, (await Call("list_guides", new { screenId })).GetProperty("items")[0].GetProperty("guides")[0].GetProperty("position").GetDouble());
        await Call("delete_guide", new { screenId, guideId, expectedRevision = guideRevision + 2 });
        Assert.Equal(0, (await Call("list_guides", new { screenId })).GetProperty("items")[0].GetProperty("guides").GetArrayLength());
        Assert.Equal("Sign in", (await Call("get_screen", new { screenId })).GetProperty("items")[0].GetProperty("name").GetString());
        await Call("rename_screen", new { screenId, name = "Login" });
        await Call("resize_screen", new { screenId, width = 810, height = 610 });
        var iconCatalog = await Call("list_icons", new { search = "circle", limit = 100 });
        Assert.Contains(iconCatalog.GetProperty("items").EnumerateArray(), n => n.GetString() == "circle");
        var icon = await Call("create_node", new { parentId = screenId, kind = "Icon", properties = new { iconName = "circle" } });
        var iconRevision = icon.GetProperty("revision").GetInt64();
        var unknownIcon = await Call("set_node_properties", new { nodeId = icon.GetProperty("nodeId").GetGuid(),
            properties = new { iconName = "not-a-real-lucide-icon" } }, true);
        Assert.Equal("ICON_NOT_FOUND", unknownIcon.GetProperty("code").GetString());
        Assert.Equal("iconName", unknownIcon.GetProperty("propertyPath").GetString());
        Assert.Equal(iconRevision, (await Call("get_document")).GetProperty("revision").GetInt64());
        var invalidIconBatch = await Call("execute_batch", new { expectedRevision = iconRevision, operations = new[] {
            new { id = "icon", command = "create_node", arguments = new { parentId = screenId, kind = "Icon", properties = new { iconName = "not-a-real-lucide-icon" } } }
        } }, true);
        Assert.Equal("ICON_NOT_FOUND", invalidIconBatch.GetProperty("code").GetString());
        Assert.True(invalidIconBatch.GetProperty("rolledBack").GetBoolean());
        var commands = await Call("list_commands", new { limit = 100, mutationsOnly = true });
        foreach (var item in commands.GetProperty("items").EnumerateArray().Where(x => x.GetProperty("supportsStandalone").GetBoolean()))
        {
            var name = item.GetProperty("name").GetString()!;
            var schema = (await Call("get_command_schema", new { command = name })).GetProperty("standaloneInputSchema");
            var published = tools.Single(t => t.Name == name).JsonSchema;
            Assert.True(JsonElement.DeepEquals(schema, published), name);
        }
        // Discover the exact MCP input shape, then use it to create and edit a real shadow.
        var numericSchema = await Call("get_node_schema", new { kind = "NumericInput" });
        Assert.Contains(numericSchema.GetProperty("controlTemplate").GetProperty("parts").EnumerateArray(),
            part => part.GetProperty("name").GetString() == "ValueEditor");
        var buttonSchema = (await Call("get_node_schema", new { kind = "Button", detail = "full" })).GetProperty("properties");
        Assert.Equal("Shadow", buttonSchema.GetProperty("shadow").GetProperty("tokenType").GetString());
        var shadowAlternatives = buttonSchema.GetProperty("shadow").GetProperty("inputSchema").GetProperty("anyOf");
        Assert.True(shadowAlternatives[1].GetProperty("properties").TryGetProperty("tokenId", out _));
        var shadowSchema = shadowAlternatives[0];
        Assert.Equal("object", shadowSchema.GetProperty("type").GetString());
        Assert.False(shadowSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "blurRadius", "color", "offsetX", "offsetY", "spreadRadius" },
            shadowSchema.GetProperty("required").EnumerateArray().Select(p => p.GetString()!).Order(StringComparer.Ordinal).ToArray());
        var shadowProperties = shadowSchema.GetProperty("properties");
        Assert.Equal("shadow", shadowProperties.GetProperty("type").GetProperty("const").GetString());
        Assert.Equal("number", shadowProperties.GetProperty("blurRadius").GetProperty("type").GetString());
        Assert.Equal(0, shadowProperties.GetProperty("blurRadius").GetProperty("minimum").GetDouble());
        Assert.Equal(256, shadowProperties.GetProperty("blurRadius").GetProperty("maximum").GetDouble());
        Assert.Equal("string", shadowProperties.GetProperty("color").GetProperty("anyOf")[0].GetProperty("type").GetString());
        Assert.Matches(shadowProperties.GetProperty("color").GetProperty("anyOf")[0].GetProperty("pattern").GetString()!, "#0F172A1C");
        Assert.DoesNotMatch(shadowProperties.GetProperty("color").GetProperty("anyOf")[0].GetProperty("pattern").GetString()!, "#xyz");
        var colorAlternatives = buttonSchema.GetProperty("backgroundColor").GetProperty("inputSchema").GetProperty("anyOf");
        Assert.Equal("string", colorAlternatives[0].GetProperty("type").GetString());
        Assert.True(colorAlternatives.EnumerateArray().Last().GetProperty("properties").TryGetProperty("tokenId", out _));
        Assert.True(buttonSchema.GetProperty("textStyle").GetProperty("inputSchema").GetProperty("properties").TryGetProperty("styleId", out _));
        Assert.True(buttonSchema.GetProperty("typography").GetProperty("inputSchema").GetProperty("properties").TryGetProperty("tokenId", out _));
        var opacitySchema = buttonSchema.GetProperty("opacity").GetProperty("inputSchema").GetProperty("anyOf")[0];
        Assert.Equal(0, opacitySchema.GetProperty("minimum").GetDouble());
        Assert.Equal(1, opacitySchema.GetProperty("maximum").GetDouble());
        var disabledOpacity = buttonSchema.GetProperty("disabledOpacity");
        Assert.Equal("Number", disabledOpacity.GetProperty("tokenType").GetString());
        var disabledOpacitySchema = disabledOpacity.GetProperty("inputSchema").GetProperty("anyOf")[0];
        Assert.Equal(0, disabledOpacitySchema.GetProperty("minimum").GetDouble());
        Assert.Equal(1, disabledOpacitySchema.GetProperty("maximum").GetDouble());
        var focusStyleSchema = buttonSchema.GetProperty("focusBorderStyle").GetProperty("inputSchema");
        Assert.True(focusStyleSchema.GetProperty("properties").TryGetProperty("styleId", out _));
        Assert.False(buttonSchema.TryGetProperty("focusBorderPlacement", out _));
        var inputSchema = (await Call("get_node_schema", new { kind = "TextInput", detail = "full" })).GetProperty("properties")
            .GetProperty("inputType").GetProperty("inputSchema");
        Assert.Equal(new[] { "Text", "Password" }, inputSchema.GetProperty("anyOf")[0].GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ToArray());
        var imageSchema = (await Call("get_node_schema", new { kind = "Image", detail = "full" })).GetProperty("properties");
        Assert.True(imageSchema.GetProperty("asset").GetProperty("inputSchema").GetProperty("properties").TryGetProperty("assetId", out _));
        foreach (var kind in new[] { "Frame", "Text", "TextInput", "Checkbox", "RadioButton", "Switch", "Select",
                     "ComboBox", "Slider", "NumericInput", "ProgressBar", "DatePicker", "TimePicker", "ColorPicker" })
            Assert.All((await Call("get_node_schema", new { kind, detail = "full" })).GetProperty("properties").EnumerateObject(),
                p => Assert.True(p.Value.TryGetProperty("inputSchema", out _), p.Name));

        foreach (var kind in new[] { "Frame", "Text", "Button", "TextInput" })
        {
            var full = await Call("get_node_schema", new { kind, detail = "full" });
            var compact = await Call("get_node_schema", new { kind, detail = "compact" });
            Assert.True(compact.GetRawText().Length * 2 <= full.GetRawText().Length,
                $"{kind}: compact {compact.GetRawText().Length}, full {full.GetRawText().Length}");
            var compactNames = compact.GetProperty("propertyGroups").EnumerateArray()
                .SelectMany(section => section.GetProperty("properties").EnumerateArray())
                .SelectMany(group => group.GetProperty("names").EnumerateArray()).Select(n => n.GetString()).Order();
            Assert.Equal(full.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(), compactNames);
        }
        var discovery = await Call("get_node_schema", new { kinds = new[] { "Frame", "Text", "Button", "TextInput", "Image", "Checkbox" } });
        Assert.Equal("summary", discovery.GetProperty("detail").GetString());
        Assert.Equal(6, discovery.GetProperty("nodes").GetArrayLength());
        Assert.True(discovery.TryGetProperty("propertyGroups", out _));
        var selectedSchema = await Call("get_node_schema", new { kind = "Button", detail = "full", properties = new[] { "linearGradient" } });
        Assert.Single(selectedSchema.GetProperty("properties").EnumerateObject());
        Assert.True(selectedSchema.GetProperty("properties").GetProperty("linearGradient").TryGetProperty("inputSchema", out _));
        var templateOnly = await Call("get_node_schema", new { kind = "NumericInput", fields = new[] { "controlTemplate", "functionalActions" } });
        Assert.True(templateOnly.TryGetProperty("controlTemplate", out _));
        Assert.False(templateOnly.TryGetProperty("propertyGroups", out _));
        var textOnly = await mcp.CallToolAsync("get_node_schema", new Dictionary<string, object?>
        {
            ["kind"] = "Text", ["responseFormat"] = "text"
        });
        Assert.NotEqual(true, textOnly.IsError);
        Assert.Null(textOnly.StructuredContent);
        using var textSchema = JsonDocument.Parse(Assert.Single(textOnly.Content.OfType<TextContentBlock>()).Text);
        Assert.Equal("summary", textSchema.RootElement.GetProperty("detail").GetString());
        var structuredOnly = await mcp.CallToolAsync("get_node_schema", new Dictionary<string, object?>
        {
            ["kind"] = "Text", ["responseFormat"] = "structured"
        });
        Assert.NotEqual(true, structuredOnly.IsError);
        Assert.Empty(structuredOnly.Content);
        Assert.Equal(textSchema.RootElement.GetRawText(), structuredOnly.StructuredContent!.Value.GetRawText());
        Assert.Equal("INVALID_SCHEMA_REQUEST", (await Call("get_node_schema", new { kind = "Text", kinds = new[] { "Text" } }, true)).GetProperty("code").GetString());
        Assert.Equal("UNSUPPORTED_PROPERTY", (await Call("get_node_schema", new { kind = "Text", properties = new[] { "unknownProperty" } }, true)).GetProperty("code").GetString());
        var initialShadow = new { offsetX = 0, offsetY = 8, blurRadius = 24, spreadRadius = 0, color = "#0F172A1C" };
        var nodeId = (await Call("create_node", new { parentId = screenId, kind = "Button", name = "Primary action", properties = new
            { text = "Login", width = 120, height = 40, backgroundColor = "#2563EB", shadow = initialShadow } })).GetProperty("nodeId").GetGuid();
        var createdNode = (await Call("get_node", new { nodeId })).GetProperty("items")[0];
        Assert.Equal("Primary action", createdNode.GetProperty("name").GetString());
        var storedShadow = createdNode.GetProperty("properties").GetProperty("shadow");
        Assert.Equal(28, storedShadow.GetProperty("color").GetProperty("alpha").GetInt32());
        Assert.Equal(15, storedShadow.GetProperty("color").GetProperty("red").GetInt32());
        await Call("set_node_properties", new { nodeId, properties = new
            { shadow = new { offsetX = 0, offsetY = 3, blurRadius = 8, spreadRadius = 0, color = "#2563EB" } } });
        var variantId = Guid.NewGuid();
        var variantRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var variantBatch = await Call("execute_batch", new { expectedRevision = variantRevision, operations = new object[]
        {
            new { id = "variant", command = "create_screen_variant", arguments = new { screenId, variantId, name = "Visual editing" } },
            new { id = "size", command = "set_screen_variant_properties", arguments = new { screenId, variantId = new Dictionary<string,string> { ["$ref"] = "variant.variantId" }, nodeId, properties = new { width = 180, height = 60 } } },
            new { id = "reset", command = "remove_screen_variant_override", arguments = new { screenId, variantId, nodeId, property = "height" } }
        } });
        Assert.Equal(variantRevision + 1, variantBatch.GetProperty("revision").GetInt64());
        using (var response = await user.GetAsync($"/api/v1/documents/{documentId}/screens/{screenId}/variants?variantId={variantId}"))
        {
            response.EnsureSuccessStatusCode();
            var overrides = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0].GetProperty("overrides");
            Assert.Single(overrides.EnumerateArray());
            Assert.Equal("width", overrides[0].GetProperty("property").GetString());
            Assert.Equal(180, overrides[0].GetProperty("value").GetProperty("value").GetDouble());
        }
        await Call("remove_screen_variant_override", new { screenId, variantId, nodeId, property = "width", expectedRevision = variantRevision + 1 });
        var pathRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var invalidTokenPath = await Call("create_token", new { name = "Brand / Primary", type = "Color", light = "#2563EB", dark = "#60A5FA" }, true);
        Assert.Equal("INVALID_RESOURCE_PATH", invalidTokenPath.GetProperty("code").GetString());
        Assert.Contains("segments", invalidTokenPath.GetProperty("message").GetString()!);
        Assert.Equal(pathRevision, (await Call("get_document")).GetProperty("revision").GetInt64());
        var colorTokenId = (await Call("create_token", new { name = "login.primary", type = "Color", light = "#2563EB", dark = "#60A5FA" })).GetProperty("tokenId").GetGuid();
        await Call("set_node_properties", new { nodeId, properties = new { backgroundColor = new { tokenId = colorTokenId } } });
        var useRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var tokenUsages = await Call("get_token_usages", new { tokenId = colorTokenId, revision = useRevision });
        Assert.Contains(tokenUsages.GetProperty("items").EnumerateArray(), u => u.GetProperty("ownerId").GetGuid() == nodeId);
        var refused = await Call("delete_token", new { tokenId = colorTokenId, expectedRevision = useRevision }, true);
        Assert.Equal("TOKEN_IN_USE", refused.GetProperty("code").GetString());
        Assert.True(refused.GetProperty("referenceCount").GetInt32() > 0);
        Assert.Equal(useRevision, (await Call("get_document")).GetProperty("revision").GetInt64());
        Assert.Equal("INVALID_RESOURCE_PATH", (await Call("rename_token", new { tokenId = colorTokenId, name = "Brand / Secondary", expectedRevision = useRevision }, true)).GetProperty("code").GetString());
        Assert.Equal(useRevision, (await Call("get_document")).GetProperty("revision").GetInt64());
        var renamed = await Call("rename_token", new { tokenId = colorTokenId, name = "login.renamed", expectedRevision = useRevision });
        Assert.Equal(colorTokenId, renamed.GetProperty("tokenId").GetGuid());
        var folderRevision = renamed.GetProperty("revision").GetInt64();
        var folderCreated = await Call("edit_resource_folders", new { kind = "tokens", action = "create", destination = "Palette", expectedRevision = folderRevision });
        var folderMoved = await Call("edit_resource_folders", new { kind = "tokens", action = "move-resources", destination = "Palette", resourceIds = new[] { colorTokenId }, expectedRevision = folderCreated.GetProperty("revision").GetInt64() });
        var folderRead = await Call("get_resource_folders", new { kind = "tokens", revision = folderMoved.GetProperty("revision").GetInt64() });
        Assert.Contains(folderRead.GetProperty("explicitPaths").EnumerateArray(), p => p.GetString() == "Palette");
        Assert.Equal("Palette.renamed", (await Call("list_tokens")).GetProperty("items").EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == colorTokenId).GetProperty("name").GetString());
        var storedProperties = (await Call("get_node", new { nodeId })).GetProperty("items")[0].GetProperty("properties");
        Assert.Equal(255, storedProperties.GetProperty("shadow").GetProperty("color").GetProperty("alpha").GetInt32());
        Assert.Equal(colorTokenId, storedProperties.GetProperty("backgroundColor").GetProperty("tokenId").GetGuid());
        var tree = (await Call("get_screen_tree", new { screenId, depth = 10, includeProperties = true })).GetProperty("items");
        Assert.Equal(storedProperties.GetRawText(), tree.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == nodeId).GetProperty("properties").GetRawText());
        var oldTree = (await Call("get_screen_tree", new { screenId })).GetProperty("items")
            .EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == nodeId);
        Assert.False(oldTree.TryGetProperty("properties", out _));
        var resolved = (await Call("get_node", new { nodeId, includeResolvedProperties = true, theme = "Dark" })).GetProperty("items")[0];
        Assert.Equal(colorTokenId, resolved.GetProperty("properties").GetProperty("backgroundColor").GetProperty("tokenId").GetGuid());
        Assert.Equal(96, resolved.GetProperty("resolvedProperties").GetProperty("backgroundColor").GetProperty("red").GetInt32());
        Assert.Equal(6, resolved.GetProperty("resolvedProperties").GetProperty("cornerRadius").GetProperty("value").GetDouble());
        var resolvedTree = (await Call("get_screen_tree", new { screenId, includeResolvedProperties = true, theme = "Dark" })).GetProperty("items")
            .EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == nodeId);
        Assert.False(resolvedTree.TryGetProperty("properties", out _));
        Assert.Equal(resolved.GetProperty("resolvedProperties").GetRawText(), resolvedTree.GetProperty("resolvedProperties").GetRawText());

        var shadowId = (await Call("create_token", new { name = "login.shadow", type = "Shadow", light = initialShadow,
            dark = new { offsetX = 0, offsetY = 8, blurRadius = 36, spreadRadius = -4, color = "#00000060" } })).GetProperty("tokenId").GetGuid();
        await Call("set_node_properties", new { nodeId, properties = new { shadow = new { tokenId = shadowId } } });
        var themedShadow = (await Call("get_node", new { nodeId, includeResolvedProperties = true, theme = "Dark" })).GetProperty("items")[0];
        Assert.Equal(shadowId, themedShadow.GetProperty("properties").GetProperty("shadow").GetProperty("tokenId").GetGuid());
        Assert.Equal(36, themedShadow.GetProperty("resolvedProperties").GetProperty("shadow").GetProperty("blurRadius").GetDouble());
        await Call("set_token_value", new { tokenId = shadowId, theme = "Dark", value = initialShadow });
        Assert.Equal(24, (await Call("get_node", new { nodeId, includeResolvedProperties = true, theme = "Dark" })).GetProperty("items")[0]
            .GetProperty("resolvedProperties").GetProperty("shadow").GetProperty("blurRadius").GetDouble());
        await Call("set_node_properties", new { nodeId, properties = new { shadow = storedProperties.GetProperty("shadow") } });
        await Call("rename_node", new { nodeId, name = "Login button" });
        var updateCommandId = Guid.NewGuid();
        var updated = await Call("set_node_properties", new { nodeId, commandId = updateCommandId, properties = new { text = "Sign in" } });
        var revision = updated.GetProperty("revision").GetInt64();
        await Call("set_node_properties", new { nodeId, expectedRevision = revision - 1, properties = new { text = "stale" } }, true);
        await Call("set_node_properties", new { nodeId, properties = new { text = "invalid", width = "bad" } }, true);
        foreach (var invalidShadow in new[]
        {
            """{"offsetX":0,"offsetY":8,"blur":24,"spreadRadius":0,"color":"#0F172A1C"}""",
            """{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":"#0F172A1C","type":"color"}""",
            """{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":{"red":256,"green":23,"blue":42,"alpha":28}}""",
            """{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":null}""",
            """{"offsetX":0,"offsetY":8,"blurRadius":"24","spreadRadius":0,"color":"#0F172A1C"}""",
            """{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":"#xyz"}""",
            """{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":"#0F172A1C","offsetX":0}"""
        })
        {
            var rejected = await Call("set_node_properties", new { nodeId, properties = new
                { text = "must not be written", shadow = JsonSerializer.Deserialize<JsonElement>(invalidShadow) } }, true);
            Assert.Equal("INVALID_PROPERTY_TYPE", rejected.GetProperty("code").GetString());
        }
        var outOfRange = await Call("set_node_properties", new { nodeId, properties = new
            { shadow = new { offsetX = 0, offsetY = 8, blurRadius = 257, spreadRadius = 0, color = "#0F172A1C" } } }, true);
        Assert.Equal("INVALID_PROPERTY_VALUE", outOfRange.GetProperty("code").GetString());
        var invalidReference = await Call("set_node_properties", new { nodeId, properties = new
            { backgroundColor = new { tokenId = colorTokenId, extra = true } } }, true);
        Assert.Equal("INVALID_PROPERTY_TYPE", invalidReference.GetProperty("code").GetString());
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());
        await Call("remove_node_properties", new { nodeId, properties = new[] { "backgroundColor" }, expectedRevision = revision });
        var tokenId = (await Call("create_token", new { name = "spacing.dialog", type = "Spacing", light = 32, dark = 32 })).GetProperty("tokenId").GetGuid();
        await Call("set_token_value", new { tokenId, theme = "Dark", value = 24 });
        var duplicateRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var invalidPage = await Call("create_page", new { name = " " }, true);
        Assert.Equal("INVALID_PAGE", invalidPage.GetProperty("code").GetString());
        var invalidScreen = await Call("create_screen", new { pageId, width = 800, height = 600, name = "" }, true);
        Assert.Equal("INVALID_SCREEN_NAME", invalidScreen.GetProperty("code").GetString());
        var invalidNode = await Call("create_node", new { parentId = screenId, kind = "Button", name = new string('x', 257), properties = new { text = "Never created" } }, true);
        Assert.Equal("INVALID_NODE_METADATA", invalidNode.GetProperty("code").GetString());
        var invalidDuplicate = await Call("duplicate_screen", new { screenId, expectedRevision = duplicateRevision, name = " " }, true);
        Assert.Equal("INVALID_SCREEN_NAME", invalidDuplicate.GetProperty("code").GetString());
        Assert.Equal(duplicateRevision, (await Call("get_document")).GetProperty("revision").GetInt64());
        var duplicate = await Call("duplicate_screen", new { screenId, expectedRevision = duplicateRevision, name = "Login Error" });
        Assert.Equal(duplicateRevision + 1, duplicate.GetProperty("revision").GetInt64());
        var target = duplicate.GetProperty("screenId").GetGuid();
        Assert.Equal("Login Error", (await Call("get_screen", new { screenId = target })).GetProperty("items")[0].GetProperty("name").GetString());
        var actions = new[] { new { type = "navigate", screenId = target } };
        var scenario = await Call("create_scenario", new { screenId, nodeId, @event = "Click", actions });
        var scenarioId = scenario.GetProperty("scenarioId").GetGuid();
        var capabilities = await Call("get_scenario_capabilities", new { revision = scenario.GetProperty("revision").GetInt64(), nodeId, targetId = target });
        Assert.Contains(capabilities.GetProperty("events").EnumerateArray(), e => e.GetString() == "Click");
        Assert.Contains(capabilities.GetProperty("actions").EnumerateArray(), a => a.GetString() == "navigate");
        var datasets = await Call("list_datasets");
        Assert.Equal(0, datasets.GetProperty("total").GetInt32());
        var updatedScenario = await Call("update_scenario", new { scenarioId, screenId, nodeId, @event = "Click", actions, expectedRevision = scenario.GetProperty("revision").GetInt64() });
        await Call("list_scenarios", new { screenId });
        var previewCheckbox = (await Call("create_node", new { parentId = screenId, kind = "Checkbox",
            properties = new { text = "Remember", @checked = false } })).GetProperty("nodeId").GetGuid();
        var typedSimulation = await Call("simulate_preview", new
        {
            screenId,
            events = new[] { new { nodeId = previewCheckbox, @event = "Change", value = "true" } }
        });
        Assert.Equal("true", typedSimulation.GetProperty("demoValues").GetProperty(previewCheckbox.ToString()).GetString());
        var simulationRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        foreach (var theme in new[] { "Light", "Dark" })
        {
            var simulation = await Call("simulate_preview", new { screenId, theme, events = new[] { new { nodeId, @event = "Click" } } });
            Assert.Equal("Completed", simulation.GetProperty("simulationStatus").GetString());
            Assert.Equal("Completed", simulation.GetProperty("simulationStatus").GetString());
            Assert.Equal("NotRequested", simulation.GetProperty("render").GetProperty("status").GetString());
            Assert.Equal(target, simulation.GetProperty("activeScreenId").GetGuid());
            Assert.Equal(theme, simulation.GetProperty("theme").GetString());
            Assert.Equal("navigate", simulation.GetProperty("steps")[0].GetProperty("executedActions")[0].GetProperty("type").GetString());
            var independent = await Call("simulate_preview", new { screenId, theme, events = Array.Empty<object>() });
            Assert.Equal(screenId, independent.GetProperty("activeScreenId").GetGuid());
        }
        var unavailableStart = await Call("simulate_preview", new { screenId, events = Array.Empty<object>() });
        var unavailableArgs = new { screenId, sessionId = unavailableStart.GetProperty("sessionId").GetGuid(),
            sessionVersion = unavailableStart.GetProperty("sessionVersion").GetInt64(), operationId = Guid.NewGuid(),
            includeImage = true, events = new[] { new { nodeId, @event = "Click" } } };
        var unavailable = await Call("simulate_preview", unavailableArgs);
        Assert.Equal("Completed", unavailable.GetProperty("simulationStatus").GetString());
        Assert.Equal("Completed", unavailable.GetProperty("simulationStatus").GetString());
        Assert.Equal(target, unavailable.GetProperty("activeScreenId").GetGuid());
        Assert.Equal("Failed", unavailable.GetProperty("render").GetProperty("status").GetString());
        Assert.Equal("RENDER_UNAVAILABLE", unavailable.GetProperty("render").GetProperty("code").GetString());
        Assert.Contains(unavailable.GetProperty("inspectionDiagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == "RENDER_UNAVAILABLE");
        Assert.Empty(unavailable.GetProperty("diagnostics").EnumerateArray());
        var unavailableInspect = await Call("manage_preview_session", new { unavailableArgs.sessionId });
        Assert.Equal(unavailableArgs.sessionVersion + 1, unavailable.GetProperty("sessionVersion").GetInt64());
        Assert.Equal(unavailable.GetProperty("sessionVersion").GetInt64(), unavailableInspect.GetProperty("sessionVersion").GetInt64());
        Assert.Equal(target, unavailableInspect.GetProperty("activeScreenId").GetGuid());
        var unavailableRetry = await Call("simulate_preview", unavailableArgs);
        Assert.Equal(unavailable.GetProperty("sessionVersion").GetInt64(), unavailableRetry.GetProperty("sessionVersion").GetInt64());
        Assert.Equal(target, unavailableRetry.GetProperty("activeScreenId").GetGuid());
        Assert.Equal(simulationRevision, (await Call("get_document")).GetProperty("revision").GetInt64());
        var blocked = await Call("delete_screen", new { screenId = target, expectedRevision = simulationRevision }, true);
        Assert.Equal("SCREEN_IN_USE", blocked.GetProperty("code").GetString());
        var removedScenario = await Call("delete_scenario", new { scenarioId, expectedRevision = simulationRevision });
        var deleted = await Call("delete_screen", new { screenId = target, expectedRevision = removedScenario.GetProperty("revision").GetInt64() });
        Assert.Equal(target, deleted.GetProperty("screenId").GetGuid());
        await Call("get_screen", new { screenId = target }, true);
        await Call("list_pages");
        await Call("list_screens", new { pageId });
        await Call("get_screen", new { screenId });
        await Call("get_node", new { nodeId });
        await Call("list_children", new { parentId = screenId });
        await Call("get_screen_tree", new { screenId });
        await Call("list_node_types");
        await Call("get_node_schema", new { kind = "Button" });
        await Call("list_tokens");
        Assert.Equal("Light", (await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId })).GetProperty("theme").GetString());
        Assert.Equal("Dark", (await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId, theme = "Dark" })).GetProperty("theme").GetString());
        await Call("move_node", new { nodeId, expectedParentId = screenId, targetParentId = screenId, position = 0 });
        await Call("delete_node", new { nodeId });
        Assert.Equal(updated.GetRawText(), (await Call("set_node_properties", new { nodeId, commandId = updateCommandId, properties = new { text = "Sign in" } })).GetRawText());
        await Call("save_version", new { name = "MCP milestone" });

        using var foreignGrant = await foreignOwner.GrantDocumentAsync(foreignId);
        foreignGrant.EnsureSuccessStatusCode();
        var foreignToken = (await foreignGrant.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        await using var other = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + foreignToken }
        }));
        async Task<JsonElement> ForeignCall(string name, object? args = null)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await other.CallToolAsync(name, values);
            Assert.False(result.IsError == true);
            return result.StructuredContent!.Value;
        }
        var foreignPage = (await ForeignCall("create_page")).GetProperty("pageId").GetGuid();
        var foreignScreen = (await ForeignCall("create_screen", new { pageId = foreignPage, width = 800, height = 600 })).GetProperty("screenId").GetGuid();
        var foreignNode = (await ForeignCall("create_node", new { parentId = foreignScreen, kind = "Frame" })).GetProperty("nodeId").GetGuid();
        var foreignDesignToken = (await ForeignCall("create_token", new { name = "other.spacing", type = "Spacing", light = 8, dark = 8 })).GetProperty("tokenId").GetGuid();
        await Call("get_screen", new { screenId = foreignScreen }, true);
        await Call("get_node", new { nodeId = foreignNode }, true);
        await Call("delete_node", new { nodeId = foreignNode }, true);
        await Call("create_node", new { parentId = screenId, kind = "Frame", properties = new { paddingRight = new { tokenId = foreignDesignToken } } }, true);
        await Call("set_token_value", new { tokenId = foreignDesignToken, theme = "Light", value = 10 }, true);
        (await foreignOwner.DeleteAsync(grantPath + "/connections/" + access.GetProperty("connection").GetProperty("id").GetGuid())).EnsureSuccessStatusCode();
        Assert.Equal(documentId, (await Call("get_document")).GetProperty("documentId").GetGuid());

        // The real UI transport can edit the same document while the MCP connection is open.
        var root = $"/api/v1/documents/{documentId}";
        (await user.PostAsJsonAsync(root + "/commands/rename-screen", new { commandId = Guid.NewGuid(), screenId, name = "Changed by UI" })).EnsureSuccessStatusCode();
        Assert.Equal("Changed by UI", (await Call("get_screen", new { screenId })).GetProperty("items")[0].GetProperty("name").GetString());
        var history = await user.GetFromJsonAsync<JsonElement>(root + "/reconnect?lastSeenRevision=0");
        var events = history.GetProperty("events").EnumerateArray().ToArray();
        Assert.Contains(events, e => e.GetProperty("source").GetString() == "MCP" && e.GetProperty("actorId").GetString() == "owner");
        Assert.Contains(events, e => e.GetProperty("source").GetString() == "UI" && e.GetProperty("type").GetString() == "RENAME_SCREEN");

        // REST uses the same atomic creation contract, visible immediately through MCP.
        var restPageId = Guid.NewGuid();
        var restScreenId = Guid.NewGuid();
        var restNodeId = Guid.NewGuid();
        var restCopyId = Guid.NewGuid();
        (await user.PostAsJsonAsync(root + "/commands/add-page", new { commandId = Guid.NewGuid(), pageId = restPageId, name = "REST page" })).EnsureSuccessStatusCode();
        (await user.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = restPageId, screenId = restScreenId, dimensions = new { width = 800, height = 600 }, name = "REST screen" })).EnsureSuccessStatusCode();
        (await user.PostAsJsonAsync(root + "/commands/add-node", new { commandId = Guid.NewGuid(), parentId = restScreenId, nodeId = restNodeId, kind = "Frame", name = "REST frame" })).EnsureSuccessStatusCode();
        var restRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        (await user.PostAsJsonAsync(root + "/commands/duplicate-screen", new { commandId = Guid.NewGuid(), screenId = restScreenId, newScreenId = restCopyId, expectedRevision = restRevision, name = "REST copy" })).EnsureSuccessStatusCode();
        Assert.Equal("REST page", (await Call("list_pages")).GetProperty("items").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == restPageId).GetProperty("name").GetString());
        Assert.Equal("REST screen", (await Call("get_screen", new { screenId = restScreenId })).GetProperty("items")[0].GetProperty("name").GetString());
        Assert.Equal("REST frame", (await Call("get_node", new { nodeId = restNodeId })).GetProperty("items")[0].GetProperty("name").GetString());
        Assert.Equal("REST copy", (await Call("get_screen", new { screenId = restCopyId })).GetProperty("items")[0].GetProperty("name").GetString());

        // Compare all three public execution paths on the same mutation and document.
        var httpNode = Guid.NewGuid();
        var httpBatchId = Guid.NewGuid();
        var beforeHttpBatch = (await Call("get_document")).GetProperty("revision").GetInt64();
        var httpArgs = new { commandId = httpBatchId, expectedRevision = beforeHttpBatch, operations = new[]
        {
            new { action = "add", nodeId = httpNode, parentId = restScreenId, kind = "Frame", name = "Equivalent node" }
        } };
        using (var firstHttp = await user.PostAsJsonAsync(root + "/commands/edit-nodes", httpArgs))
        using (var retryHttp = await user.PostAsJsonAsync(root + "/commands/edit-nodes", httpArgs))
        {
            firstHttp.EnsureSuccessStatusCode();
            retryHttp.EnsureSuccessStatusCode();
            Assert.Equal(await firstHttp.Content.ReadAsStringAsync(), await retryHttp.Content.ReadAsStringAsync());
        }
        var standaloneNode = (await Call("create_node", new { parentId = restScreenId, kind = "Frame", name = "Equivalent node" })).GetProperty("nodeId").GetGuid();
        var beforeMcpBatch = (await Call("get_document")).GetProperty("revision").GetInt64();
        var mcpBatchId = Guid.NewGuid();
        var equivalentBatch = await Call("execute_batch", new { commandId = mcpBatchId, expectedRevision = beforeMcpBatch, operations = new[]
        {
            new { id = "equivalent", command = "create_node", arguments = new { parentId = restScreenId, kind = "Frame", name = "Equivalent node" } }
        } });
        var mcpNode = equivalentBatch.GetProperty("results")[0].GetProperty("nodeId").GetGuid();
        var expectedNode = (await Call("get_node", new { nodeId = standaloneNode })).GetProperty("items")[0];
        foreach (var equivalentId in new[] { httpNode, mcpNode })
        {
            var actualNode = (await Call("get_node", new { nodeId = equivalentId })).GetProperty("items")[0];
            foreach (var field in new[] { "kind", "name", "properties" })
                Assert.Equal(expectedNode.GetProperty(field).GetRawText(), actualNode.GetProperty(field).GetRawText());
        }
        var collisionRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        Assert.Equal("COMMAND_ID_IN_USE", (await Call("execute_batch", new { commandId = httpBatchId, expectedRevision = collisionRevision, operations = new[]
        {
            new { id = "collision", command = "create_page", arguments = new { name = "Must not commit" } }
        } }, true)).GetProperty("code").GetString());
        using (var collision = await user.PostAsJsonAsync(root + "/commands/edit-nodes", new { commandId = mcpBatchId, expectedRevision = collisionRevision, operations = httpArgs.operations }))
            Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        Assert.Equal(collisionRevision, (await Call("get_document")).GetProperty("revision").GetInt64());

        var foreignRevision = (await ForeignCall("get_document")).GetProperty("revision").GetInt64();
        (await foreignOwner.PostAsJsonAsync($"/api/v1/documents/{foreignId}/commands/delete-document", new { commandId = Guid.NewGuid(), expectedRevision = foreignRevision })).EnsureSuccessStatusCode();
        using var deletedDocumentAccess = server.CreateClient();
        deletedDocumentAccess.DefaultRequestHeaders.Authorization = new("Bearer", foreignToken);
        Assert.Equal("DOCUMENT_TARGET_REQUIRED", (await other.CallToolAsync("get_document", new Dictionary<string, object?>())).StructuredContent!.Value.GetProperty("code").GetString());
        await Call("list_screens", new { pageId = foreignPage }, true);
        await Call("create_screen", new { pageId = foreignPage, width = 800, height = 600 }, true);
        using var editor = server.CreateClient();
        editor.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "editor"));
        var members = $"/api/v1/documents/{documentId}/members";
        (await user.PutAsJsonAsync(members, new { memberId = "editor", role = "Viewer" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GrantDocumentAsync(documentId)).StatusCode);
        (await user.PutAsJsonAsync(members, new { memberId = "editor", role = "Editor" })).EnsureSuccessStatusCode();
        using var editorGrant = await editor.GrantDocumentAsync(documentId);
        editorGrant.EnsureSuccessStatusCode();
        var editorToken = (await editorGrant.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        (await user.PutAsJsonAsync(members, new { memberId = "editor", role = "Viewer" })).EnsureSuccessStatusCode();
        (await user.PutAsJsonAsync(members, new { memberId = "editor", role = "Editor" })).EnsureSuccessStatusCode();
        using var lostRights = server.CreateClient();
        lostRights.DefaultRequestHeaders.Authorization = new("Bearer", editorToken);
        Assert.Empty((await editor.GetFromJsonAsync<JsonElement>(McpTestAccess.Path)).GetProperty("documentIds").EnumerateArray());

        using var unauthorized = server.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.GetAsync("/mcp")).StatusCode);
        unauthorized.DefaultRequestHeaders.Authorization = new("Bearer", "fvm_invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.GetAsync("/mcp")).StatusCode);
        unauthorized.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.GetAsync(grantPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.PostAsync(grantPath, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.GetAsync("/api/v1/documents")).StatusCode);
        using var wrongOrigin = new HttpRequestMessage(HttpMethod.Get, "/mcp");
        wrongOrigin.Headers.Add("Origin", "https://untrusted.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await unauthorized.SendAsync(wrongOrigin)).StatusCode);
        (await user.PutAsJsonAsync(grantPath, new { enabled = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.GetAsync("/mcp")).StatusCode);
        var disabled = await user.GetFromJsonAsync<JsonElement>(grantPath);
        Assert.False(disabled.GetProperty("enabled").GetBoolean());
        Assert.False(server.LogContains(token), "MCP secret appeared in server logs.");
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            Assert.False((await reader.ReadToEndAsync()).Contains(token, StringComparison.Ordinal), "MCP secret persisted on disk.");
        }
    }

    [Fact]
    public async Task GroupNodesPublishesOptionalNameAndCreatesOneUndoableRevision()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-mcp-groups-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        var root = $"/api/v1/documents/{documentId}";
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString()! }
        }));
        var schema = (await mcp.ListToolsAsync()).Single(t => t.Name == "group_nodes").JsonSchema;
        Assert.True(schema.GetProperty("properties").TryGetProperty("name", out _));
        Assert.DoesNotContain(schema.GetProperty("required").EnumerateArray(), p => p.GetString() == "name");
        var validator = JsonSchema.Build(schema, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        var pageId = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, width = 800, height = 600 })).GetProperty("screenId").GetGuid();
        async Task<Guid> AddNode() => (await Call("create_node", new { parentId = screenId, kind = "Frame" })).GetProperty("nodeId").GetGuid();
        async Task<JsonElement> Tree() => (await Call("get_screen_tree", new { screenId, includeProperties = true })).GetProperty("items");
        async Task History(string operation)
        {
            using var response = await user.PostAsJsonAsync(root + "/commands/" + operation, new { commandId = Guid.NewGuid() });
            response.EnsureSuccessStatusCode();
            Assert.Equal("ACCEPTED", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        }

        foreach (var mode in new[] { "named", "omitted", "null" })
        {
            var a = await AddNode();
            var b = await AddNode();
            var groupId = Guid.NewGuid();
            var before = await Revision();
            var original = (await Tree()).GetRawText();
            var args = new Dictionary<string, object?>
            {
                ["nodeIds"] = new[] { a, b }, ["groupId"] = groupId, ["expectedRevision"] = before,
                ["commandId"] = Guid.NewGuid()
            };
            if (mode == "named")
            {
                foreach (var invalidName in new[] { "bad\nname", new string('x', 257) })
                {
                    var rejected = await Call("group_nodes", new { nodeIds = new[] { a, b }, groupId, expectedRevision = before, name = invalidName }, true);
                    Assert.Equal("INVALID_NODE_METADATA", rejected.GetProperty("code").GetString());
                    Assert.Equal(before, await Revision());
                    Assert.Equal(original, (await Tree()).GetRawText());
                }
                args["name"] = "Login form";
            }
            else if (mode == "null") args["name"] = null;
            Assert.True(validator.EvaluateNode(JsonSerializer.SerializeToNode(args)!).IsValid);

            var result = await Call("group_nodes", args);
            Assert.Equal(groupId, result.GetProperty("nodeId").GetGuid());
            Assert.Equal(before + 1, result.GetProperty("revision").GetInt64());
            Assert.Equal(before + 1, await Revision());
            Assert.Equal(result.GetRawText(), (await Call("group_nodes", args)).GetRawText());
            Assert.Equal(before + 1, await Revision());
            var group = (await Call("get_node", new { nodeId = groupId })).GetProperty("items")[0];
            Assert.Equal(mode == "named" ? "Login form" : "Group", group.GetProperty("name").GetString());
            var grouped = (await Tree()).GetRawText();
            await History("undo");
            Assert.Equal(before + 2, await Revision());
            Assert.Equal(original, (await Tree()).GetRawText());
            await History("redo");
            Assert.Equal(before + 3, await Revision());
            Assert.Equal(grouped, (await Tree()).GetRawText());
        }
    }

    [Fact]
    public async Task PropertyValidationDiagnosticsArePreciseAndAtomicThroughOfficialClient()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-mcp-diagnostics-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "diagnostics-owner"));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "MCP diagnostics" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        var pageId = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, width = 800, height = 600 })).GetProperty("screenId").GetGuid();
        var colorTokenId = (await Call("create_token", new { name = "login.primary", type = "Color", light = "#2563EB", dark = "#60A5FA" })).GetProperty("tokenId").GetGuid();
        var created = await Call("create_node", new { parentId = screenId, kind = "Button", properties = new
            { text = "Sign in", backgroundColor = new { tokenId = colorTokenId } } });
        var nodeId = created.GetProperty("nodeId").GetGuid();
        var revision = created.GetProperty("revision").GetInt64();
        void CheckDiagnostic(JsonElement error, string code, string path, string? actual, string? expectedPart = null)
        {
            Assert.Equal("REJECTED", error.GetProperty("status").GetString());
            Assert.Equal(code, error.GetProperty("code").GetString());
            Assert.Equal(path, error.GetProperty("property").GetString());
            Assert.Contains(path, error.GetProperty("message").GetString()!);
            Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("expected").GetString()));
            if (expectedPart is not null) Assert.Contains(expectedPart, error.GetProperty("expected").GetString()!);
            if (actual is not null) Assert.Equal(actual, error.GetProperty("actual").GetString());
            else Assert.False(error.TryGetProperty("actual", out _));
            Assert.True(error.TryGetProperty("commandId", out _));
        }

        // All failures are checked through the official MCP client, not only the adapter.
        foreach (var (kind, json, code, path, actual, expected) in new (string, string, string, string, string?, string?)[]
        {
            ("Button", """{"fontSize":"large"}""", "INVALID_PROPERTY_TYPE", "fontSize", "String", "Number"),
            ("Button", """{"text":123}""", "INVALID_PROPERTY_TYPE", "text", "Number", "String"),
            ("Button", """{"visible":"true"}""", "INVALID_PROPERTY_TYPE", "visible", "String", "Boolean"),
            ("Button", """{"backgroundColor":"blue"}""", "INVALID_PROPERTY_TYPE", "backgroundColor", "Invalid color format", "#RRGGBB"),
            ("TextInput", """{"inputType":"Email"}""", "INVALID_PROPERTY_VALUE", "inputType", "Unsupported enum value", "Text, Password"),
            ("Button", """{"opacity":1.5}""", "INVALID_PROPERTY_VALUE", "opacity", "1.5", "0 and 1"),
            ("Text", """{"inputType":"Password"}""", "UNSUPPORTED_PROPERTY", "inputType", null, "Text"),
            ("Button", """{"shadow":{"offsetX":0,"offsetY":8,"spreadRadius":0,"color":"#0F172A20"}}""", "INVALID_PROPERTY_TYPE", "shadow.blurRadius", "Missing", "Number"),
            ("Button", """{"shadow":{"offsetX":0,"offsetY":8,"blur":24,"spreadRadius":0,"color":"#0F172A20"}}""", "INVALID_PROPERTY_TYPE", "shadow.blur", "Unknown property", null),
            ("Button", """{"shadow":{"offsetX":"bad","offsetY":8,"blurRadius":24,"spreadRadius":0,"color":"#0F172A20"}}""", "INVALID_PROPERTY_TYPE", "shadow.offsetX", "String", "Number"),
            ("Button", """{"shadow":{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":"bad"}}""", "INVALID_PROPERTY_TYPE", "shadow.color", "Invalid color format", "#RRGGBB"),
            ("Button", """{"shadow":{"offsetX":0,"offsetY":8,"blurRadius":-1,"spreadRadius":0,"color":"#0F172A20"}}""", "INVALID_PROPERTY_VALUE", "shadow.blurRadius", "-1", "0 and 256"),
            ("Button", """{"backgroundColor":{"tokenId":"not-a-guid"}}""", "INVALID_PROPERTY_TYPE", "backgroundColor.tokenId", "Invalid GUID format", "GUID"),
            ("Image", """{"asset":{"assetId":"not-a-guid"}}""", "INVALID_PROPERTY_TYPE", "asset.assetId", "Invalid GUID format", "GUID"),
            ("Button", """{"textStyle":{"styleId":"not-a-guid"}}""", "INVALID_PROPERTY_TYPE", "textStyle.styleId", "Invalid GUID format", "GUID"),
            ("Button", """{"shadow":null}""", "INVALID_PROPERTY_TYPE", "shadow", "Null", "Object"),
            ("Button", """{"backgroundColor":123}""", "INVALID_PROPERTY_TYPE", "backgroundColor", "Number", "tokenId"),
            ("Button", """{"fontWeight":400.5}""", "INVALID_PROPERTY_VALUE", "fontWeight", "400.5", "Integer")
        })
        {
            var properties = JsonSerializer.Deserialize<JsonElement>(json);
            var rejected = await Call("create_node", new { parentId = screenId, kind, properties }, true);
            CheckDiagnostic(rejected, code, path, actual, expected);
        }
        CheckDiagnostic(await Call("set_node_properties", new { nodeId, properties = new { text = "must not be written", opacity = 2 } }, true),
            "INVALID_PROPERTY_VALUE", "opacity", "2", "0 and 1");
        Assert.Equal("Sign in", (await Call("get_node", new { nodeId })).GetProperty("items")[0].GetProperty("properties").GetProperty("text").GetProperty("value").GetString());
        CheckDiagnostic(await Call("create_token", new { name = "bad.color", type = "Color", light = "#FFFFFF", dark = "secret-value" }, true),
            "INVALID_TOKEN", "dark", "Invalid color format", "#RRGGBB");
        var badTypography = new { fontFamily = "Arial", fontSize = "large", fontWeight = 400, lineHeight = 1.2 };
        CheckDiagnostic(await Call("create_token", new { name = "bad.typography", type = "Typography", light = badTypography, dark = badTypography }, true),
            "INVALID_TOKEN", "light.fontSize", "String", "Number");
        CheckDiagnostic(await Call("set_token_value", new { tokenId = colorTokenId, theme = "Light", value = new { tokenId = "bad" } }, true),
            "INVALID_TOKEN", "value.tokenId", "Invalid GUID format", "GUID");
        var integerOverflow = new { fontFamily = "Arial", fontSize = 16, fontWeight = 2147483648L, lineHeight = 1.2 };
        CheckDiagnostic(await Call("create_token", new { name = "bad.typography.integer", type = "Typography",
            light = integerOverflow, dark = integerOverflow }, true),
            "INVALID_TOKEN", "light.fontWeight", "2147483648", "32-bit integer");
        var decimalInteger = JsonSerializer.Deserialize<JsonElement>("400.0");
        CheckDiagnostic(await Call("create_token", new { name = "bad.weight.encoding", type = "FontWeight",
            light = decimalInteger, dark = 400 }, true),
            "INVALID_TOKEN", "light", "Number not encoded as an integer", "32-bit integer");
        var missingId = Guid.NewGuid();
        var failedNodeId = Guid.NewGuid();
        var rejectedCommandId = Guid.NewGuid();
        var missingReferenceArguments = new { parentId = screenId, kind = "Button", nodeId = failedNodeId,
            commandId = rejectedCommandId, properties = new { backgroundColor = new { tokenId = missingId } } };
        var missingReference = await Call("create_node", missingReferenceArguments, true);
        CheckDiagnostic(missingReference, "TOKEN_NOT_FOUND", "backgroundColor.tokenId", "Missing token", "Existing compatible token");
        Assert.Equal(missingReference.GetRawText(), (await Call("create_node", missingReferenceArguments, true)).GetRawText());
        await Call("get_node", new { nodeId = failedNodeId }, true);
        CheckDiagnostic(await Call("set_node_properties", new { nodeId, properties = new { fontSize = new { tokenId = colorTokenId } } }, true),
            "INVALID_PROPERTY_VALUE", "fontSize.tokenId", "Incompatible token", "Existing compatible token");
        var failedTokenId = Guid.NewGuid();
        CheckDiagnostic(await Call("create_token", new { tokenId = failedTokenId, name = "bad.alias", type = "Color",
            light = new { tokenId = missingId }, dark = "#FFFFFF" }, true),
            "INVALID_TOKEN", "light.tokenId", "Missing token", "Existing token");
        Assert.DoesNotContain((await Call("list_tokens")).GetProperty("items").EnumerateArray(),
            token => token.GetProperty("id").GetGuid() == failedTokenId);
        CheckDiagnostic(await Call("set_token_value", new { tokenId = colorTokenId, theme = "Dark", value = new { tokenId = missingId } }, true),
            "INVALID_TOKEN", "value.tokenId", "Missing token", "Existing token");
        var invalidTypography = new { fontFamily = "Arial", fontSize = -1, fontWeight = 400, lineHeight = 1.2 };
        CheckDiagnostic(await Call("create_token", new { name = "bad.typography.range", type = "Typography",
            light = invalidTypography, dark = invalidTypography }, true),
            "INVALID_TOKEN", "light.fontSize", "-1", "greater than 0");
        CheckDiagnostic(await Call("create_token", new { name = "bad.opacity", type = "Number", category = "Opacity",
            light = 0.5, dark = 1.5 }, true),
            "INVALID_TOKEN", "dark", "1.5", "0 and 1");
        var secret = new string('s', 5200);
        var longText = await Call("set_node_properties", new { nodeId, properties = new { text = secret } }, true);
        CheckDiagnostic(longText, "INVALID_PROPERTY_VALUE", "text", "String with length 5200", "4096");
        Assert.DoesNotContain(secret, longText.GetRawText());
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());
        await Call("set_node_properties", new { nodeId, properties = new { fontWeight = 400 } });
        await Call("set_node_properties", new { nodeId, properties = new { fontWeight = "Bold" } });
        var typography = new { fontFamily = "Arial", fontSize = 16, fontWeight = 400, lineHeight = 1.2 };
        var typographyId = (await Call("create_token", new { name = "login.typography", type = "Typography",
            light = typography, dark = typography })).GetProperty("tokenId").GetGuid();
        var beforeInvalidTypography = (await Call("get_document")).GetProperty("revision").GetInt64();
        CheckDiagnostic(await Call("set_token_value", new { tokenId = typographyId, theme = "Dark", value = invalidTypography }, true),
            "INVALID_TOKEN", "value.fontSize", "-1", "greater than 0");
        Assert.Equal(beforeInvalidTypography, (await Call("get_document")).GetProperty("revision").GetInt64());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanonicalValuesRoundTripThroughOfficialMcpClient(bool tokenExpressionsOnly)
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-mcp-roundtrip-" + Guid.NewGuid().ToString("N"));
        // The expanded control catalog requires more than the production request budget.
        // Keep rate-limit enforcement in its dedicated tests; this test verifies protocol round-trips.
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "roundtrip-owner"));
        var documentId = Guid.NewGuid();
        var root = $"/api/v1/documents/{documentId}";
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "Round-trip" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        static void Equivalent(JsonElement expected, JsonElement actual) =>
            Assert.True(JsonElement.DeepEquals(expected, actual), $"Expected {expected}, got {actual}");
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        var pageId = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, width = 800, height = 600 })).GetProperty("screenId").GetGuid();

        async Task<Guid> Create(string kind, object properties) =>
            (await Call("create_node", new { parentId = screenId, kind, properties })).GetProperty("nodeId").GetGuid();
        async Task<JsonElement> Properties(Guid nodeId) =>
            (await Call("get_node", new { nodeId })).GetProperty("items")[0].GetProperty("properties");
        async Task<Guid[]> RoundTrip(string kind, object compact, object? initialForEdit = null)
        {
            var source = await Create(kind, compact);
            var properties = await Properties(source);
            var created = await Create(kind, properties);
            var edited = await Create(kind, initialForEdit ?? new { });
            await Call("set_node_properties", new { nodeId = edited, properties });
            Equivalent(properties, await Properties(created));
            Equivalent(properties, await Properties(edited));
            // Check the advertised schema against the exact read representation.
            var schema = (await Call("get_node_schema", new { kind, detail = "full" })).GetProperty("properties");
            foreach (var property in properties.EnumerateObject())
            {
                var input = schema.GetProperty(property.Name).GetProperty("inputSchema");
                var validator = JsonSchema.Build(input, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
                Assert.True(validator.EvaluateNode(System.Text.Json.Nodes.JsonNode.Parse(property.Value.GetRawText())!).IsValid,
                    $"Schema for {kind}.{property.Name} rejects {property.Value}");
            }
            return [source, created, edited];
        }

        async Task<Guid> Token(string name, string type, object light, object dark, string? category = null) =>
            (await Call("create_token", new { name, type, light, dark, category })).GetProperty("tokenId").GetGuid();
        async Task<JsonElement> ReadToken(Guid id) => (await Call("list_tokens", new { limit = 100 }))
            .GetProperty("items").EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == id);
        async Task<Guid> RoundTripToken(Guid id)
        {
            var token = await ReadToken(id);
            var values = token.GetProperty("values");
            var light = values.GetProperty("Light");
            var dark = values.GetProperty("Dark");
            var type = token.GetProperty("type").GetString()!;
            var category = token.TryGetProperty("category", out var cat) ? cat.GetString() : null;
            var copy = await Token("copy." + token.GetProperty("name").GetString(), type, light, dark, category);
            Equivalent(values, (await ReadToken(copy)).GetProperty("values"));
            await Call("set_token_value", new { tokenId = copy, theme = "Light", value = dark });
            Equivalent(dark, (await ReadToken(copy)).GetProperty("values").GetProperty("Light"));
            await Call("set_token_value", new { tokenId = copy, theme = "Light", value = light });
            Equivalent(values, (await ReadToken(copy)).GetProperty("values"));
            return copy;
        }

        var color = await Token("color.primary", "Color", "#2563EB", "#60A5FA1C");
        var width = await Token("size.button", "Dimension", 120.125, 130.5, "Size");
        var family = await Token("font.family", "FontFamily", "Arial", "Verdana");
        var weight = await Token("font.weight", "FontWeight", 400, 600);
        var opacity = await Token("opacity", "Number", 0.5, 0.75, "Opacity");
        var spacing = await Token("spacing.modern", "Spacing", 8, 12);
        var geometry = await Token("radius.legacy", "Geometry", 4, 6);
        var legacySpacing = await Token("spacing.legacy", "Spacing",
            Json("""{"expression":"literal","value":{"type":"spacing","value":8}}"""),
            Json("""{"expression":"literal","value":{"type":"spacing","value":12}}"""));
        var alias = await Token("color.alias", "Color", new { tokenId = color }, new { tokenId = color });
        var typography = await Token("type.flat", "Typography",
            new { fontFamily = "Arial", fontSize = 16, fontWeight = 400, lineHeight = 1.25, letterSpacing = 0.5 },
            new { fontFamily = "Verdana", fontSize = 18, fontWeight = 600, lineHeight = 1.5 });
        var fields = new
        {
            expression = "literal", value = new
            {
                type = "typographyFields",
                fontFamily = new { expression = "alias", tokenId = family },
                fontSize = new { expression = "literal", value = new { type = "dimension", value = 16.5 } },
                fontWeight = new { expression = "alias", tokenId = weight },
                lineHeight = new { expression = "literal", value = new { type = "number", value = 1.25 } },
                letterSpacing = new { expression = "literal", value = new { type = "dimension", value = 0.5 } }
            }
        };
        var composite = await Token("type.fields", "Typography", fields, fields);
        // Keep token-expression and node-property protocol cases independent.
        if (tokenExpressionsOnly)
        {
            foreach (var id in new[] { color, width, family, weight, opacity, spacing, geometry, legacySpacing, alias, typography, composite })
                await RoundTripToken(id);
            return;
        }

        // Seed resources via REST to verify shared resource references;
        // all node creation, reads and copies below use the public MCP transport.
        var assetId = Guid.NewGuid();
        using (var upload = new ByteArrayContent(DocumentAssetTests.Png()))
        {
            upload.Headers.ContentType = new("image/png");
            (await user.PutAsync(root + $"/assets/{assetId}?commandId={Guid.NewGuid()}", upload)).EnsureSuccessStatusCode();
        }
        var styleId = Guid.NewGuid();
        async Task SetStyle(int red)
        {
            var style = new { id = styleId, name = "button.text", type = 0,
                fields = new { textColor = new { type = "color", red, green = 30, blue = 40, alpha = 255 } } };
            using var response = await user.PostAsJsonAsync(root + "/commands/upsert-style", new
                { commandId = Guid.NewGuid(), expectedRevision = await Revision(), style });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }
        await SetStyle(20);

        var buttons = await RoundTrip("Button", new
        {
            width = new { tokenId = width }, height = 40.125, text = "Sign in", enabled = false, visible = true,
            fontWeight = "Semibold", backgroundColor = new { tokenId = alias }, opacity = new { tokenId = opacity },
            textStyle = new { styleId },
            shadow = new { offsetX = -1.5, offsetY = 8.25, blurRadius = 24.5, spreadRadius = -2.25, color = "#0F172A1C" }
        });
        await RoundTrip("Frame", new { width = 320.125, height = 150, backgroundColor = "#2563EB80",
            layout = "Free", paddingRight = new { tokenId = spacing }, shadow = new
                { type = "shadow", offsetX = 0, offsetY = 8, blurRadius = 24, spreadRadius = 0,
                    color = new { type = "color", red = 15, green = 23, blue = 42, alpha = 28 } } });
        await RoundTrip("Frame", new { layerBlur = 4, backgroundBlur = 12, blendMode = "Multiply",
            innerShadow = new { offsetX = 0, offsetY = 2, blurRadius = 4, spreadRadius = 0, color = "#00000040" } });
        await RoundTrip("Image", new { fit = "Cover", focalX = .75, focalY = .25, layerBlur = 2 });
        foreach (var overflow in new[] { "ScrollVertical", "ScrollHorizontal", "ScrollBoth" })
            foreach (var scrollbarVisibility in new[] { "Auto", "Always", "Hidden" })
                await RoundTrip("Frame", new { overflow, scrollbarVisibility });
        await RoundTrip("Frame", new { widthMode = "Fill", heightMode = "Content", widthWeight = 2.5,
            minWidth = 40, maxWidth = 700, minHeight = 12, maxHeight = 400 });
        await RoundTrip("Text", new { widthMode = "Content", heightMode = "Content", text = "Auto size" });
        await RoundTrip("Button", new { positionMode = "Absolute", horizontalConstraint = "Stretch",
            verticalConstraint = "End", x = 12, y = 8, rightOffset = 14 });
        await RoundTrip("Text", new { text = "", wrap = false, fontWeight = 450, typography = new { tokenId = composite } });
        await RoundTrip("Text", new { text = "السعر 123 ₽", wrap = true, breakLongWords = false,
            textDirection = "Auto", digitWidth = "Tabular", maxLines = 2, textOverflow = "Ellipsis" });
        await RoundTrip("TextInput", new { placeholder = "Password", inputType = "Password", multiline = false });
        await RoundTrip("TextInput", new { placeholder = "Postal code", validationPattern = "[0-9]{5}" });
        await RoundTrip("Checkbox", new { text = "Remember", @checked = true, allowIndeterminate = true, indeterminate = false });
        await RoundTrip("RadioButton", new { text = "Express", group = "shipping", @checked = false });
        await RoundTrip("Switch", new { text = "Notifications", @checked = true });
        await RoundTrip("Select", new { options = "one=One\ntwo=Two", value = "two", placeholder = "Pick one", allowEmpty = true });
        await RoundTrip("ComboBox", new { options = "one=One\ntwo=Two", value = "one", placeholder = "Search", allowCustom = false });
        await RoundTrip("Slider", new { minimum = 0, maximum = 10, step = .5, value = 4.5, orientation = "Vertical" });
        await RoundTrip("NumericInput", new { minimum = -10, maximum = 10, step = .25, value = 2.5 });
        await RoundTrip("ProgressBar", new { minimum = 0, maximum = 100, value = 35, indeterminate = false });
        await RoundTrip("DatePicker", new { value = "2026-11-29" });
        await RoundTrip("TimePicker", new { value = "17:30" });
        await RoundTrip("ColorPicker", new { value = "#33669980", showAlpha = true });
        await RoundTrip("Image", new { asset = new { assetId }, fit = "Cover", altText = "Icon" }, new { asset = new { assetId } });

        // Mixed representations are equivalent to compact forms, including independently
        // tagged/untagged colors nested in shadows and order-independent discriminators.
        var mixed = await Create("Button", Json("""
            {"text":"Mixed","width":{"value":320.125,"type":"number"},"enabled":{"type":"boolean","value":false},
             "fontWeight":{"type":"number","value":450},"backgroundColor":{"type":"color","red":37,"green":99,"blue":235,"alpha":128},
             "shadow":{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":{"red":15,"green":23,"blue":42,"alpha":28}}}
            """));
        var compactMixed = await Create("Button", Json("""
            {"text":"Mixed","width":320.125,"enabled":false,"fontWeight":450,"backgroundColor":"#2563EB80",
             "shadow":{"offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":"#0F172A1C"}}
            """));
        Equivalent(await Properties(compactMixed), await Properties(mixed));

        await Call("set_token_value", new { tokenId = width, theme = "Light", value = 200.25 });
        await Call("set_token_value", new { tokenId = color, theme = "Light", value = "#112233" });
        await SetStyle(99);
        var layout = await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId });
        foreach (var button in buttons)
        {
            var properties = await Properties(button);
            Assert.Equal(width, properties.GetProperty("width").GetProperty("tokenId").GetGuid());
            Assert.Equal(alias, properties.GetProperty("backgroundColor").GetProperty("tokenId").GetGuid());
            Assert.Equal(styleId, properties.GetProperty("textStyle").GetProperty("styleId").GetGuid());
            var box = layout.GetProperty("boxes").EnumerateArray().Single(b => b.GetProperty("objectId").GetGuid() == button);
            Assert.Equal(200.25, box.GetProperty("bounds").GetProperty("width").GetDouble());
            var effective = layout.GetProperty("overrides").EnumerateArray().Single(o => o.GetProperty("nodeId").GetGuid() == button).GetProperty("properties");
            Assert.Equal(99, effective.GetProperty("textColor").GetProperty("red").GetInt32());
            Assert.Equal(17, effective.GetProperty("backgroundColor").GetProperty("red").GetInt32());
        }

        var before = await Revision();
        var original = await Properties(mixed);
        foreach (var invalid in new[]
        {
            """{"width":{"type":"string","value":"320"}}""",
            """{"width":{"type":"number"}}""",
            """{"width":{"type":"number","value":1,"extra":true}}""",
            """{"enabled":{"type":"boolean","value":"false"}}""",
            """{"fontWeight":{"type":"enum","value":"Unsupported"}}""",
            """{"backgroundColor":{"type":"color","red":256,"green":0,"blue":0,"alpha":255}}""",
            """{"shadow":{"type":"shadow","offsetX":0,"offsetY":8,"blurRadius":24,"spreadRadius":0,"color":{"red":0,"green":0,"blue":0,"alpha":-1}}}""",
            """{"shadow":{"type":"shadow","offsetX":0,"offsetY":8,"blurRadius":257,"spreadRadius":0,"color":"#000000"}}"""
        })
        {
            var invalidValues = Json(invalid).EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
            invalidValues["text"] = "must not be written";
            await Call("set_node_properties", new { nodeId = mixed, properties = invalidValues }, true);
        }
        await Call("set_token_value", new { tokenId = color, theme = "Dark",
            value = Json("""{"expression":"literal","value":{"type":"number","value":1}}""") }, true);
        Assert.Equal(before, await Revision());
        Equivalent(original, await Properties(mixed));
    }

    [Fact]
    public async Task PublishedTokenSchemasMatchCreateAndUpdateThroughOfficialClient()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-token-schema-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "Token schema test" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        bool Valid(JsonElement schema, JsonElement value)
        {
            var validator = JsonSchema.Build(schema, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
            return validator.EvaluateNode(System.Text.Json.Nodes.JsonNode.Parse(value.GetRawText())!).IsValid;
        }
        var initial = (await Call("get_document")).GetProperty("revision").GetInt64();
        var names = (await Call("list_token_types")).GetProperty("types").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(Enum.GetNames<FigVam.Domain.Tokens.TokenType>(), names);
        var definitions = new Dictionary<string, JsonElement>();
        foreach (var type in names)
            definitions.Add(type, await Call("get_token_schema", new { type }));
        Assert.Equal("INVALID_ENUM", (await Call("get_token_schema", new { type = "Unknown" }, true)).GetProperty("code").GetString());
        Assert.Equal(initial, (await Call("get_document")).GetProperty("revision").GetInt64());
        var ids = new Dictionary<string, Guid>();
        foreach (var type in names)
        {
            var definition = definitions[type];
            Assert.Equal(type, definition.GetProperty("type").GetString());
            var tokenType = Enum.Parse<FigVam.Domain.Tokens.TokenType>(type);
            var categories = definition.GetProperty("category").GetProperty("allowedValues").EnumerateArray().Select(x => x.GetString()!).ToArray();
            Assert.Equal(Enum.GetValues<FigVam.Domain.Tokens.TokenCategory>()
                .Where(c => FigVam.Domain.Tokens.DesignTokenValidator.ValidCategory(tokenType, c)).Select(c => c.ToString()).ToArray(), categories);
            Assert.Equal(categories.Length > 0, definition.GetProperty("category").GetProperty("required").GetBoolean());
            var example = definition.GetProperty("example");
            Assert.True(Valid(definition.GetProperty("valueSchema"), example), type);
            foreach (var category in categories.Length == 0 ? new string?[] { null } : categories)
            {
                var schema = category is null ? definition.GetProperty("valueSchema") : definition.GetProperty("valueSchemaByCategory").GetProperty(category);
                Assert.True(Valid(schema, example), $"{type}/{category}");
                var tokenId = (await Call("create_token", new { name = type + "." + (category ?? "default"), type, category, light = example, dark = example })).GetProperty("tokenId").GetGuid();
                ids.Add(type + category, tokenId);
                await Call("set_token_value", new { tokenId, theme = "Dark", value = example });
            }
        }
        var stored = (await Call("list_tokens", new { limit = 100 })).GetProperty("items");
        foreach (var token in stored.EnumerateArray())
        {
            var type = token.GetProperty("type").GetString()!;
            var definition = definitions[type];
            var schema = token.TryGetProperty("category", out var category) && category.ValueKind != JsonValueKind.Null
                ? definition.GetProperty("valueSchemaByCategory").GetProperty(category.GetString()!)
                : definition.GetProperty("valueSchema");
            foreach (var value in token.GetProperty("values").EnumerateObject())
                Assert.True(Valid(schema, value.Value), $"{type}: {value.Value}");
        }
        var typography = definitions["Typography"].GetProperty("valueSchema");
        var fields = JsonSerializer.SerializeToElement(new
        {
            expression = "literal", value = new
            {
                type = "typographyFields",
                fontFamily = new { expression = "alias", tokenId = ids["FontFamily"] },
                fontSize = new { expression = "alias", tokenId = ids["DimensionFontSize"] },
                fontWeight = new { expression = "alias", tokenId = ids["FontWeight"] },
                lineHeight = new { expression = "alias", tokenId = ids["NumberLineHeight"] }
            }
        });
        Assert.True(Valid(typography, fields));
        await Call("set_token_value", new { tokenId = ids["Typography"], theme = "Dark", value = fields });
        await Call("create_token", new { name = "typography.fields", type = "Typography", light = fields, dark = fields });
        var reference = JsonSerializer.SerializeToElement(new { tokenId = ids["Color"] });
        Assert.True(Valid(definitions["Color"].GetProperty("valueSchema"), reference));
        await Call("create_token", new { name = "color.alias", type = "Color", light = reference, dark = reference });
        foreach (var (type, category, value) in new (string, string?, object)[]
        {
            ("Color", null, "#xyz"), ("Geometry", null, -1), ("FontFamily", null, " "),
            ("FontWeight", null, 1001), ("Dimension", "FontSize", 0), ("Number", "Opacity", 2),
            ("Typography", null, new { fontFamily = "Arial", fontSize = 16, fontWeight = 400 })
        })
        {
            var definition = definitions[type];
            var schema = category is null ? definition.GetProperty("valueSchema") : definition.GetProperty("valueSchemaByCategory").GetProperty(category);
            var invalid = JsonSerializer.SerializeToElement(value);
            Assert.False(Valid(schema, invalid), type);
            await Call("set_token_value", new { tokenId = ids[type + category], theme = "Light", value = invalid }, true);
            await Call("create_token", new { name = "invalid." + type, type, category, light = invalid, dark = invalid }, true);
        }
        await Call("create_token", new { name = "invalid.category", type = "Color", category = "Opacity", light = "#123456", dark = "#123456" }, true);
    }

    [Fact]
    public async Task ResourcesUploadThroughSharedCommandStreamAndRemainDocumentScoped()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-mcp-assets-" + Guid.NewGuid().ToString("N"));
        config["Storage__Directory"] = directory;
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        foreach (var id in new[] { documentId, otherId })
            (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = id, name = "Resources" })).EnsureSuccessStatusCode();
        var root = $"/api/v1/documents/{documentId}";
        var otherRoot = $"/api/v1/documents/{otherId}";
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        var token = access.GetProperty("token").GetString()!;
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        var tools = await mcp.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "upload_asset");
        Assert.Contains(tools, t => t.Name == "list_assets");
        Assert.Contains(tools, t => t.Name == "get_asset_info");
        var coverContract = tools.Single(t => t.Name == "set_document_cover").JsonSchema;
        var coverSchema = await Call("get_command_schema", new { command = "set_document_cover" });
        Assert.True(JsonElement.DeepEquals(coverContract, coverSchema.GetProperty("standaloneInputSchema")));
        Assert.True(coverSchema.GetProperty("supportsStandalone").GetBoolean());
        var coverValidator = JsonSchema.Build(coverContract, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        Assert.True(coverValidator.EvaluateNode(JsonSerializer.SerializeToNode(new { assetId = (Guid?)null, expectedRevision = 0 })!).IsValid);
        Assert.True(coverValidator.EvaluateNode(JsonSerializer.SerializeToNode(new { assetId = Guid.NewGuid(), expectedRevision = 0 })!).IsValid);
        Assert.False(coverValidator.EvaluateNode(JsonSerializer.SerializeToNode(new { expectedRevision = 0 })!).IsValid);

        var initial = await Call("list_assets");
        Assert.False(initial.TryGetProperty("coverAssetId", out _));
        Assert.Empty(initial.GetProperty("assets").EnumerateArray());
        var supported = initial.GetProperty("supportedContentTypes").EnumerateArray()
            .Select(t => t.GetString()!).Order(StringComparer.Ordinal).ToArray();
        var uploadTool = tools.Single(t => t.Name == "upload_asset");
        var publication = uploadTool.JsonSchema;
        // ChatGPT's connector flattens root unions and drops common fields. Keep
        // a single published object, with the exact source alternatives on demand.
        Assert.False(publication.TryGetProperty("oneOf", out _));
        var publicProperties = publication.GetProperty("properties");
        foreach (var field in new[] { "contentType", "contentBase64", "targetDocumentId", "assetId", "commandId", "name", "url", "svg", "file" })
            Assert.True(publicProperties.TryGetProperty(field, out _), field);
        var meta = JsonSerializer.SerializeToElement(uploadTool.ProtocolTool).GetProperty("_meta");
        Assert.Equal("file", Assert.Single(meta.GetProperty("openai/fileParams").EnumerateArray()).GetString());
        var fileSchema = publicProperties.GetProperty("file");
        Assert.Equal("object", fileSchema.GetProperty("type").GetString());
        Assert.Equal(new[] { "download_url", "file_id" }, fileSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(new[] { "download_url", "file_id", "file_name", "mime_type" }, fileSchema.GetProperty("properties").EnumerateObject().Select(e => e.Name).Order());
        Assert.False(fileSchema.GetProperty("additionalProperties").GetBoolean());
        var compact = await Call("get_command_schema", new { command = "upload_asset" });
        Assert.True(JsonElement.DeepEquals(publication, compact.GetProperty("standaloneInputSchema")));
        var uploadContract = (await Call("get_tool_schema", new { name = "upload_asset", full = true })).GetProperty("inputSchema");
        Assert.True(uploadContract.TryGetProperty("oneOf", out _));
        var validator = JsonSchema.Build(uploadContract, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        bool ValidUpload(string json) => validator.EvaluateNode(System.Text.Json.Nodes.JsonNode.Parse(json)!).IsValid;
        Assert.True(ValidUpload("""{"svg":"<svg/>"}"""));
        Assert.True(ValidUpload("""{"url":"https://example.com/image"}"""));
        Assert.True(ValidUpload("""{"contentType":"image/png","contentBase64":"AAAA"}"""));
        Assert.True(ValidUpload("""{"file":{"download_url":"https://example.com/image.png","file_id":"file_example","mime_type":"image/png","file_name":"cover.png"}}"""));
        Assert.False(ValidUpload("""{"file":{"download_url":"https://example.com/image.png"}}"""));
        Assert.False(ValidUpload("""{"file":{"download_url":"https://example.com/image.png","file_id":"file_example"},"url":"https://example.com/other.png"}"""));
        Assert.False(ValidUpload("""{}"""));
        Assert.False(ValidUpload("""{"svg":"<svg/>","url":"https://example.com/image"}"""));
        Assert.False(ValidUpload("""{"contentBase64":"AAAA"}"""));
        var uploadSchema = uploadContract.GetProperty("properties");
        var schemaTypes = uploadSchema.GetProperty("contentType").GetProperty("enum").EnumerateArray()
            .Select(t => t.GetString()!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(supported, schemaTypes);
        Assert.Equal(FigVam.Application.Documents.DocumentAssetContentFormat.SupportedContentTypes.ToArray(), supported);
        Assert.Equal(supported.Distinct(StringComparer.Ordinal).Count(), supported.Length);
        Assert.Equal(FigVam.Domain.Documents.DocumentAssetValidator.MaxAssetBytes, initial.GetProperty("maxAssetBytes").GetInt32());
        Assert.Equal(((initial.GetProperty("maxAssetBytes").GetInt32() + 2) / 3) * 4,
            initial.GetProperty("maxEncodedAssetLength").GetInt32());
        Assert.Equal(initial.GetProperty("maxEncodedAssetLength").GetInt32(),
            uploadSchema.GetProperty("contentBase64").GetProperty("maxLength").GetInt32());
        Assert.Equal(initial.GetProperty("maxAssetBytes").GetInt32(), uploadSchema.GetProperty("svg").GetProperty("maxLength").GetInt32());
        foreach (var type in supported)
            Assert.True(ValidUpload(JsonSerializer.Serialize(new { contentType = type, contentBase64 = "AAAA" })));
        Assert.False(ValidUpload("""{"contentType":"application/octet-stream","contentBase64":"AAAA"}"""));
        var images = AnimatedImageAssetsTests.Formats().ToArray();
        var fonts = McpAssetFontFixtures.Formats().ToArray();
        Assert.Equal(supported, images.Select(f => (string)f[0]).Concat(fonts.Select(f => f.Type))
            .Order(StringComparer.Ordinal).ToArray());
        var revision = initial.GetProperty("revision").GetInt64();
        // Incompressible RGB pixels force the request above the old 16 KiB MCP limit.
        var raw = new byte[128 * (128 * 3 + 1)];
        for (var y = 0; y < 128; y++)
            RandomNumberGenerator.Fill(raw.AsSpan(y * (128 * 3 + 1) + 1, 128 * 3));
        var png = DocumentAssetTests.Png(width: 128, height: 128, raw: raw);
        Assert.True(png.Length > 16 * 1024);
        var contentBase64 = Convert.ToBase64String(png);
        var assetId = Guid.NewGuid();
        var commandId = Guid.NewGuid();
        var args = new { contentType = "image/png", contentBase64, assetId, commandId };
        var accepted = await Call("upload_asset", args);
        Assert.Equal(assetId, accepted.GetProperty("assetId").GetGuid());
        Assert.Equal(revision + 1, accepted.GetProperty("revision").GetInt64());
        Assert.Equal(accepted.GetRawText(), (await Call("upload_asset", args)).GetRawText());
        Assert.Equal(png, await user.GetByteArrayAsync(root + $"/assets/{assetId}"));
        var manifest = await Call("list_assets");
        Assert.Single(manifest.GetProperty("assets").EnumerateArray());
        Assert.Equal(revision + 1, manifest.GetProperty("revision").GetInt64());
        var info = await Call("get_asset_info", new { assetId });
        Assert.Equal(png.Length, info.GetProperty("asset").GetProperty("byteLength").GetInt32());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(png)), info.GetProperty("asset").GetProperty("sha256").GetString());
        Assert.Empty((await Call("list_assets", new { revision })).GetProperty("assets").EnumerateArray());
        Assert.Equal("ASSET_NOT_FOUND", (await Call("get_asset_info", new { assetId, revision }, true)).GetProperty("code").GetString());

        foreach (var invalid in new[] { "", "!!!!", "AAAA AAA", "data:image/png;base64,AAAA" })
        {
            var rejected = await Call("upload_asset", new { contentType = "image/png", contentBase64 = invalid }, true);
            Assert.Equal("INVALID_ASSET", rejected.GetProperty("code").GetString());
            Assert.Contains("Base64", rejected.GetProperty("message").GetString()!);
        }
        foreach (var (type, bytes) in new[] { ("image/png", new byte[] { 1, 2, 3 }), ("image/jpeg", png) })
        {
            var rejected = await Call("upload_asset", new { contentType = type, contentBase64 = Convert.ToBase64String(bytes) }, true);
            Assert.Equal("INVALID_ASSET", rejected.GetProperty("code").GetString());
            Assert.Contains("declared MIME type", rejected.GetProperty("message").GetString()!);
        }
        Assert.Equal("INVALID_ASSET", (await Call("upload_asset", new { contentType = "font/woff2", contentBase64 }, true)).GetProperty("code").GetString());
        var unsupported = await Call("upload_asset", new { contentType = "application/octet-stream", contentBase64 }, true);
        Assert.Equal("INVALID_ASSET", unsupported.GetProperty("code").GetString());
        Assert.Contains("Unsupported", unsupported.GetProperty("message").GetString()!);
        // 5 MiB + 1 has the same encoded length as 5 MiB, so the decoded bound must be checked too.
        var oversized = Convert.ToBase64String(new byte[FigVam.Domain.Documents.DocumentAssetValidator.MaxAssetBytes + 1]);
        Assert.Equal("ASSET_TOO_LARGE", (await Call("upload_asset", new { contentType = "image/png", contentBase64 = oversized }, true)).GetProperty("code").GetString());
        Assert.Equal(revision + 1, (await Call("list_assets")).GetProperty("revision").GetInt64());

        const string svgSource = "<svg xmlns='http://www.w3.org/2000/svg'><text>Привет</text><animate attributeName='opacity' from='0' to='1' dur='1s'/></svg>";
        var badImageName = await Call("upload_asset", new { svg = svgSource, name = "Illustration / Coast house" }, true);
        Assert.Equal("INVALID_RESOURCE_PATH", badImageName.GetProperty("code").GetString());
        Assert.Contains("segments", badImageName.GetProperty("message").GetString()!);
        Assert.Equal("INVALID_RESOURCE_PATH", (await Call("upload_asset", new { url = "https://127.0.0.1/image", name = "Illustration / Coast house" }, true)).GetProperty("code").GetString());
        Assert.Equal(revision + 1, (await Call("list_assets")).GetProperty("revision").GetInt64());
        var svgUploaded = await Call("upload_asset", new { svg = svgSource, name = "Illustration/Coast house" });
        Assert.Equal("Illustration/Coast house", svgUploaded.GetProperty("asset").GetProperty("name").GetString());
        Assert.Equal("Illustration/Coast house", (await Call("get_asset_info", new { assetId = svgUploaded.GetProperty("assetId").GetGuid() })).GetProperty("asset").GetProperty("name").GetString());
        Assert.Equal("image/svg+xml", svgUploaded.GetProperty("asset").GetProperty("contentType").GetString());
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(svgSource), await user.GetByteArrayAsync(root + $"/assets/{svgUploaded.GetProperty("assetId").GetGuid()}"));
        Assert.Equal("ASSET_SOURCE_REQUIRED", (await Call("upload_asset", new Dictionary<string, object>(), true)).GetProperty("code").GetString());
        Assert.Equal("ASSET_SOURCE_CONFLICT", (await Call("upload_asset", new { svg = svgSource, contentBase64 }, true)).GetProperty("code").GetString());
        Assert.Equal("ASSET_URL_FORBIDDEN", (await Call("upload_asset", new { url = "http://127.0.0.1/image" }, true)).GetProperty("code").GetString());
        Assert.Equal("ASSET_URL_FORBIDDEN", (await Call("upload_asset", new { file = new { download_url = "https://127.0.0.1/image.png", file_id = "file_example" } }, true)).GetProperty("code").GetString());
        Assert.Equal("ASSET_SOURCE_CONFLICT", (await Call("upload_asset", new { url = "https://example.com/image", file = new { download_url = "https://example.com/image.png", file_id = "file_example" } }, true)).GetProperty("code").GetString());
        Assert.Equal(revision + 2, (await Call("list_assets")).GetProperty("revision").GetInt64());

        using (var otherUpload = new ByteArrayContent(png))
        {
            otherUpload.Headers.ContentType = new("image/png");
            var foreignAsset = Guid.NewGuid();
            (await user.PutAsync(otherRoot + $"/assets/{foreignAsset}?commandId={Guid.NewGuid()}", otherUpload)).EnsureSuccessStatusCode();
            Assert.Equal("ASSET_NOT_FOUND", (await Call("get_asset_info", new { assetId = foreignAsset }, true)).GetProperty("code").GetString());
            Assert.Equal("ASSET_NOT_FOUND", (await Call("set_document_cover", new { assetId = foreignAsset, expectedRevision = revision + 2 }, true)).GetProperty("code").GetString());
            Assert.Equal(revision + 2, (await Call("list_assets")).GetProperty("revision").GetInt64());
        }
        using (var absent = await user.GetAsync(otherRoot + $"/assets/{assetId}"))
            Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var pageId = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, width = 128, height = 128 })).GetProperty("screenId").GetGuid();
        var nodeId = (await Call("create_node", new { parentId = screenId, kind = "Image",
            properties = new { asset = new { assetId }, fit = "Contain", altText = "Uploaded" } })).GetProperty("nodeId").GetGuid();
        var node = await Call("get_node", new { nodeId });
        Assert.Equal(assetId, node.GetProperty("items")[0].GetProperty("properties").GetProperty("asset").GetProperty("assetId").GetGuid());
        var imageFolderRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var imageFolder = await Call("edit_resource_folders", new { kind = "images", action = "create", destination = "Gallery", expectedRevision = imageFolderRevision });
        var imageMove = await Call("edit_resource_folders", new { kind = "images", action = "move-resources", destination = "Gallery", resourceIds = new[] { assetId }, expectedRevision = imageFolder.GetProperty("revision").GetInt64() });
        var imageFolders = await Call("get_resource_folders", new { kind = "images", revision = imageMove.GetProperty("revision").GetInt64() });
        Assert.Contains(imageFolders.GetProperty("explicitPaths").EnumerateArray(), p => p.GetString() == "Gallery");
        Assert.StartsWith("Gallery/", (await Call("get_asset_info", new { assetId })).GetProperty("asset").GetProperty("name").GetString());
        Assert.Equal(assetId, (await Call("get_node", new { nodeId })).GetProperty("items")[0].GetProperty("properties").GetProperty("asset").GetProperty("assetId").GetGuid());
        var savedAssets = new Dictionary<Guid, byte[]> { [assetId] = png };
        var staticWebp = Convert.FromBase64String("UklGRhwAAABXRUJQVlA4TA8AAAAvAUAAAAcQ/Y/+ByKi/wEA");
        var imageCases = images.Append(new object[] { "image/webp", ".webp", staticWebp });
        foreach (var fixture in imageCases)
        {
            var type = (string)fixture[0]; var bytes = (byte[])fixture[2];
            Assert.Contains(initial.GetProperty("supportedContentTypes").EnumerateArray(), t => t.GetString() == type);
            var uploaded = await Call("upload_asset", new { contentType = type, contentBase64 = Convert.ToBase64String(bytes) });
            var uploadedId = uploaded.GetProperty("assetId").GetGuid();
            Assert.Equal(type, uploaded.GetProperty("asset").GetProperty("contentType").GetString());
            Assert.Equal(bytes, await user.GetByteArrayAsync(root + $"/assets/{uploadedId}"));
            savedAssets.Add(uploadedId, bytes);
            var newNode = await Call("create_node", new { parentId = screenId, kind = "Image", properties = new { asset = new { assetId = uploadedId } } });
            Assert.NotEqual(Guid.Empty, newNode.GetProperty("nodeId").GetGuid());
        }
        foreach (var (type, bytes) in fonts)
        {
            var familyId = Guid.NewGuid();
            var faceId = Guid.NewGuid();
            var font = new { familyId, familyName = "Probe " + type[5..], faceId, faceName = "Regular",
                weightFrom = 400, weightTo = 400, style = "Normal" };
            var uploaded = await Call("upload_asset", new { contentType = type, contentBase64 = Convert.ToBase64String(bytes), font });
            var uploadedId = uploaded.GetProperty("assetId").GetGuid();
            Assert.Equal(type, uploaded.GetProperty("asset").GetProperty("contentType").GetString());
            Assert.Equal(bytes, await user.GetByteArrayAsync(root + $"/assets/{uploadedId}"));
            savedAssets.Add(uploadedId, bytes);
            var family = (await Call("list_assets")).GetProperty("fonts").EnumerateArray()
                .Single(f => f.GetProperty("id").GetGuid() == familyId);
            Assert.Equal(uploadedId, Assert.Single(family.GetProperty("faces").EnumerateArray()).GetProperty("assetId").GetGuid());
            Assert.Equal("ASSET_NOT_FOUND", (await Call("set_document_cover", new { assetId = uploadedId,
                expectedRevision = uploaded.GetProperty("revision").GetInt64() }, true)).GetProperty("code").GetString());
        }
        var coverBefore = (await Call("list_assets")).GetProperty("revision").GetInt64();
        var coverArgs = new { assetId, expectedRevision = coverBefore, commandId = Guid.NewGuid() };
        var cover = await Call("set_document_cover", coverArgs);
        Assert.Equal(coverBefore + 1, cover.GetProperty("revision").GetInt64());
        Assert.Equal(cover.GetRawText(), (await Call("set_document_cover", coverArgs)).GetRawText());
        Assert.Equal(assetId, (await Call("list_assets")).GetProperty("coverAssetId").GetGuid());
        Assert.False((await Call("list_assets", new { revision = coverBefore })).TryGetProperty("coverAssetId", out _));
        Assert.Equal("REVISION_CONFLICT", (await Call("set_document_cover", new { assetId = (Guid?)null, expectedRevision = coverBefore }, true)).GetProperty("code").GetString());
        var secondCover = svgUploaded.GetProperty("assetId").GetGuid();
        var replacedCover = await Call("set_document_cover", new { assetId = secondCover, expectedRevision = coverBefore + 1 });
        Assert.Equal(secondCover, (await Call("list_assets")).GetProperty("coverAssetId").GetGuid());
        var catalog = await user.GetFromJsonAsync<JsonElement>("/api/v1/documents");
        Assert.Equal(secondCover, catalog.GetProperty("items").EnumerateArray().Single(d => d.GetProperty("documentId").GetGuid() == documentId).GetProperty("coverAssetId").GetGuid());
        var versionId = (await Call("save_version", new { name = "Resource gallery" })).GetProperty("versionId").GetGuid();
        var savedCoverManifest = await Call("list_assets", new { versionId });
        Assert.Equal(secondCover, savedCoverManifest.GetProperty("coverAssetId").GetGuid());
        var savedManifest = savedCoverManifest.GetProperty("assets").EnumerateArray().ToArray();
        var currentCoverRevision = (await Call("list_assets")).GetProperty("revision").GetInt64();
        await Call("set_document_cover", new { assetId = (Guid?)null, expectedRevision = currentCoverRevision });
        Assert.False((await Call("list_assets")).TryGetProperty("coverAssetId", out _));
        Assert.Equal(secondCover, (await Call("list_assets", new { versionId })).GetProperty("coverAssetId").GetGuid());
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(svgSource), await user.GetByteArrayAsync(root + $"/assets/{secondCover}"));
        foreach (var (savedId, bytes) in savedAssets)
        {
            Assert.Contains(savedManifest, asset => asset.GetProperty("id").GetGuid() == savedId);
            Assert.Equal(bytes, await user.GetByteArrayAsync(root + $"/assets/{savedId}?versionId={versionId}"));
        }
        var history = await user.GetFromJsonAsync<JsonElement>(root + "/reconnect?lastSeenRevision=0");
        Assert.Contains(history.GetProperty("events").EnumerateArray(), e =>
            e.GetProperty("type").GetString() == "UPLOAD_ASSET" && e.GetProperty("source").GetString() == "MCP");
        (await user.DeleteAsync(McpTestAccess.Path + "/connections")).EnsureSuccessStatusCode();
        using var revoked = server.CreateClient();
        revoked.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var denied = await revoked.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/call",
            @params = new { name = "upload_asset", arguments = new { contentType = "image/png", contentBase64 = Convert.ToBase64String(DocumentAssetTests.Png()) } } });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task BindingDslUsesSameMcpCommandForDatasetMatchAndBatch()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "Binding DSL" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        Task<JsonElement> Call(string name, object? args = null, bool error = false) => CallAsync(mcp, name, args, error);
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        var pageId = (await Call("create_page", new { name = "Page" })).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var nodeId = (await Call("create_node", new { parentId = screenId, kind = "Image" })).GetProperty("nodeId").GetGuid();
        var assetId = (await Call("upload_asset", new { svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"80\" height=\"40\"><rect width=\"80\" height=\"40\" fill=\"#8FAAC5\"/></svg>" })).GetProperty("assetId").GetGuid();
        var datasetId = Guid.NewGuid();
        await Call("create_dataset", new { name = "Cards", datasetId, fixtureJson = "{\"rank\":\"Q\"}" });
        var expectedRevision = await Revision();
        var dsl = $"dataset.Cards.rank {{ \"Q\": @asset:{assetId}, else: none }}";
        await Call("set_property_binding", new { nodeId, property = "asset", expectedRevision, dsl });
        var current = await Revision();
        Assert.Equal(expectedRevision + 1, current);
        Assert.Contains(datasetId.ToString(), (await Call("get_property_binding", new { nodeId })).GetProperty("dslBindings").GetProperty("asset").GetString());
        var node = (await Call("get_node", new { nodeId, includeResolvedProperties = true })).GetProperty("items")[0];
        Assert.Equal(assetId, node.GetProperty("resolvedProperties").GetProperty("asset").GetProperty("assetId").GetGuid());
        var invalid = await Call("set_property_binding", new { nodeId, property = "asset", expectedRevision = current, dsl = $"dataset.Cards.rank {{ \"Q\": @asset:{Guid.NewGuid()}, else: none }}" }, true);
        Assert.Equal("INVALID_BINDING_DSL", invalid.GetProperty("code").GetString());
        Assert.Equal(current, await Revision());
        var batch = await Call("execute_batch", new { expectedRevision = current, operations = new[]
        {
            new { id = "bind", command = "set_property_binding", arguments = new { nodeId, property = "asset", dsl = $"dataset.Cards.rank {{ \"K\": @asset:{assetId}, else: none }}" } }
        }});
        Assert.Equal(current + 1, batch.GetProperty("revision").GetInt64());
        node = (await Call("get_node", new { nodeId, includeResolvedProperties = true })).GetProperty("items")[0];
        Assert.False(node.GetProperty("resolvedProperties").TryGetProperty("asset", out _));
        await Call("remove_property_binding", new { nodeId, property = "asset", expectedRevision = current + 1 });
        Assert.False((await Call("get_property_binding", new { nodeId })).GetProperty("dslBindings").TryGetProperty("asset", out _));
    }

    private static async Task<JsonElement> CallAsync(McpClient mcp, string name, object? args, bool error)
    {
        var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject()
            .ToDictionary(p => p.Name, p => (object?)p.Value);
        if (name == "simulate_preview") values.TryAdd("responseMode", "Full");
        var result = await mcp.CallToolAsync(name, values);
        Assert.True(error == (result.IsError == true), $"{name}: expected error={error}, received {result.StructuredContent?.GetRawText()}");
        if (error) Assert.Empty(result.Content.OfType<TextContentBlock>());
        return result.StructuredContent!.Value;
    }

}
