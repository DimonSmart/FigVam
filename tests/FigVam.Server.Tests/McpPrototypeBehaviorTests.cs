using System.Net.Http.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpPrototypeBehaviorTests
{
    [Fact]
    public async Task DiscoveryAndBatchAuthoringUseTheSameTypedContractsAndPreserveRevision()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-behavior-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "MCP behavior" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<JsonElement> Call(string name, object? args = null, bool rejected = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            if (name == "simulate_preview") values.TryAdd("responseMode", "Full");
            var result = await mcp.CallToolAsync(name, values);
            Assert.True((result.IsError == true) == rejected, name + ": " + result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        static object Op(string id, string command, object arguments) => new { id, command, arguments };
        var discovery = await Call("get_behavior_schema", new { section = "all", detail = "full" });
        Assert.True(discovery.TryGetProperty("expressionSchema", out _));
        Assert.True(discovery.TryGetProperty("actionSchema", out _));
        var collectionSchema = await Call("get_behavior_schema", new { section = "collections" });
        Assert.True(collectionSchema.TryGetProperty("collectionViewSchema", out _));
        Assert.False(collectionSchema.TryGetProperty("actionSchema", out _));
        Assert.Equal(128, discovery.GetProperty("limits").GetProperty("expressionNodes").GetInt32());
        foreach (var command in new[] { "create_variable", "update_variable", "delete_variable", "set_property_binding", "remove_property_binding" })
        {
            var schema = await Call("get_command_schema", new { command });
            Assert.True(schema.GetProperty("supportsBatch").GetBoolean());
            Assert.True(schema.GetProperty("supportsStandalone").GetBoolean());
        }
        var pageId = (await Call("create_page", new { name = "Behavior" })).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, name = "Counter", width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var button = (await Call("create_node", new { parentId = screenId, kind = "Button", properties = new { text = "Increment" } })).GetProperty("nodeId").GetGuid();
        var label = (await Call("create_node", new { parentId = screenId, kind = "Text", properties = new { text = "0", y = 60 } })).GetProperty("nodeId").GetGuid();
        var input = (await Call("create_node", new { parentId = screenId, kind = "TextInput" })).GetProperty("nodeId").GetGuid();
        var secret = (await Call("create_node", new { parentId = screenId, kind = "TextInput", properties = new { inputType = "Password" } })).GetProperty("nodeId").GetGuid();
        var bindingDiscovery = await Call("get_property_binding", new { nodeId = label, includeSources = true });
        Assert.Equal("context", bindingDiscovery.GetProperty("bindingContext").GetProperty("property").GetString());
        Assert.Equal("None", bindingDiscovery.GetProperty("bindingContext").GetProperty("ownership").GetString());
        Assert.False(bindingDiscovery.GetProperty("bindingContext").GetProperty("canSet").GetBoolean());
        var sources = bindingDiscovery.GetProperty("controlSources")
            .EnumerateArray().Select(x => x.GetProperty("nodeId").GetGuid()).ToArray();
        Assert.Contains(input, sources);
        Assert.DoesNotContain(secret, sources);
        var variableId = Guid.NewGuid();
        object Variable(string name) => new { id = variableId, name, type = "Number", initialValue = new { type = "Number", number = 0 } };
        var reference = new { type = "variable", variableId };
        var expression = new { type = "unary", operation = "FormatNumber", operand = reference };
        var other = (await Call("create_screen", new { pageId, name = "Details", width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var navigate = (await Call("create_node", new { parentId = screenId, kind = "Button", properties = new { text = "Details", y = 120 } })).GetProperty("nodeId").GetGuid();
        await Call("create_scenario", new { screenId, nodeId = navigate, @event = "Click", actions = new[] { new { type = "navigate", screenId = other } } });
        var initial = await Revision();
        var created = await Call("execute_batch", new { expectedRevision = initial, operations = new[]
        {
            Op("variable", "create_variable", new { variable = Variable("counter") }),
            Op("binding", "set_property_binding", new { nodeId = label, property = "text", expression }),
            Op("scenario", "create_scenario", new { screenId, nodeId = button, @event = "Click", actions = new[]
            {
                new { type = "setVariable", variableId, expression = new { type = "binary", operation = "Add", left = reference,
                    right = new { type = "literal", value = new { type = "Number", number = 1 } } } }
            } })
        } });
        var revision = created.GetProperty("revision").GetInt64();
        Assert.Equal(initial + 1, revision);
        var scenarioId = created.GetProperty("results")[2].GetProperty("scenarioId").GetGuid();
        Assert.True((await Call("get_variable_usages", new { variableId })).GetProperty("total").GetInt32() >= 2);
        Assert.True((await Call("get_property_binding", new { nodeId = label })).GetProperty("bindings").TryGetProperty("text", out _));
        var result = await Call("simulate_preview", new { screenId, revision, effectiveNodeIds = new[] { label }, includeBehaviorTrace = true,
            events = new[] { new { nodeId = button, @event = "Click" } } });
        Assert.Equal("Completed", result.GetProperty("simulationStatus").GetString());
        Assert.Equal(1d, result.GetProperty("variables").GetProperty(variableId.ToString()).GetProperty("number").GetDouble());
        Assert.Equal("1", result.GetProperty("effectiveProperties")[0].GetProperty("text").GetString());
        Assert.Equal(revision, await Revision());
        var geometry = await Call("get_screen_layout", new { screenId, revision, preview = true, includeRenderNodes = false, nodeId = label });
        Assert.Equal(1, geometry.GetProperty("total").GetInt32());
        Assert.Equal(label, geometry.GetProperty("boxes")[0].GetProperty("objectId").GetGuid());
        Assert.False(geometry.TryGetProperty("renderNodes", out _));
        var node = await Call("get_node", new { nodeId = label, depth = 0, propertyNames = new[] { "text" } });
        Assert.Single(node.GetProperty("items")[0].GetProperty("properties").EnumerateObject());
        var subtree = await Call("get_screen_tree", new { screenId, rootNodeId = label, depth = 1 });
        Assert.Equal(1, subtree.GetProperty("total").GetInt32());
        Assert.Equal(label, subtree.GetProperty("items")[0].GetProperty("id").GetGuid());
        var sessionId = result.GetProperty("sessionId").GetGuid();
        var version = result.GetProperty("sessionVersion").GetInt64();
        var wrongOperation = await Call("manage_preview_session", new { sessionId, action = "Back" }, true);
        Assert.Equal("INVALID_PREVIEW_REQUEST", wrongOperation.GetProperty("code").GetString());
        Assert.Contains("operation", wrongOperation.GetProperty("message").GetString());
        var inspect = await Call("manage_preview_session", new { sessionId });
        Assert.Equal(version, inspect.GetProperty("sessionVersion").GetInt64());
        Assert.True(inspect.GetProperty("canGoBack").GetBoolean());
        var darkArgs = new { sessionId, sessionVersion = version, operationId = Guid.NewGuid(), operation = "SetTheme", theme = "Dark" };
        var dark = await Call("manage_preview_session", darkArgs);
        Assert.Equal("Dark", dark.GetProperty("theme").GetString());
        Assert.Equal(version + 1, dark.GetProperty("sessionVersion").GetInt64());
        Assert.Equal(dark.GetRawText(), (await Call("manage_preview_session", darkArgs)).GetRawText());
        var state = await Call("simulate_preview", new { screenId, sessionId, events = Array.Empty<object>() });
        Assert.Equal("Dark", state.GetProperty("theme").GetString());
        Assert.Equal(1d, state.GetProperty("variables").GetProperty(variableId.ToString()).GetProperty("number").GetDouble());
        var stale = await Call("manage_preview_session", new { sessionId, sessionVersion = version, operationId = Guid.NewGuid(), operation = "Back" }, true);
        Assert.Equal("PREVIEW_VERSION_CONFLICT", stale.GetProperty("code").GetString());
        var light = await Call("manage_preview_session", new { sessionId, sessionVersion = version + 1, operationId = Guid.NewGuid(), operation = "SetTheme", theme = "Light" });
        Assert.Equal("Light", light.GetProperty("theme").GetString());
        var navigated = await Call("simulate_preview", new { screenId, sessionId, sessionVersion = version + 2, operationId = Guid.NewGuid(), events = new[] { new { nodeId = navigate, @event = "Click" } } });
        Assert.Equal(other, navigated.GetProperty("activeScreenId").GetGuid());
        var returned = await Call("manage_preview_session", new { sessionId, sessionVersion = version + 3, operationId = Guid.NewGuid(), operation = "Back" });
        Assert.Equal(screenId, returned.GetProperty("activeScreenId").GetGuid());
        var returnedState = await Call("simulate_preview", new { screenId, sessionId, events = Array.Empty<object>() });
        Assert.Equal(1d, returnedState.GetProperty("variables").GetProperty(variableId.ToString()).GetProperty("number").GetDouble());
        var restarted = await Call("manage_preview_session", new { sessionId, sessionVersion = version + 4, operationId = Guid.NewGuid(), operation = "Restart" });
        Assert.Equal(screenId, restarted.GetProperty("activeScreenId").GetGuid());
        Assert.False(restarted.GetProperty("canGoBack").GetBoolean());
        var back = await Call("manage_preview_session", new { sessionId, sessionVersion = version + 5, operationId = Guid.NewGuid(), operation = "Back" });
        Assert.False(back.GetProperty("canGoBack").GetBoolean());
        var resetState = await Call("simulate_preview", new { screenId, sessionId, events = Array.Empty<object>() });
        Assert.Equal(0d, resetState.GetProperty("variables").GetProperty(variableId.ToString()).GetProperty("number").GetDouble());
        Assert.Equal(revision, await Revision());
        // Browser uses the HTTP session API: run equivalent operations on its independent session.
        var httpPath = $"/api/v1/documents/{documentId}/preview/sessions";
        async Task<JsonElement> HttpPost(string path, object payload)
        {
            using var response = await user.PostAsJsonAsync(path, payload);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var httpStart = await HttpPost(httpPath, new { revision, selection = new PreviewSelection(screenId, null, null, TokenTheme.Light, new(400, 300)) });
        var httpId = httpStart.GetProperty("sessionId").GetGuid();
        var httpVersion = httpStart.GetProperty("version").GetInt64();
        var interactPath = $"{httpPath}/{httpId}/interact";
        var httpClick = await HttpPost(interactPath, new PreviewSessionCommand(Guid.NewGuid(), httpVersion, PreviewSessionOperation.Interact, [new(button, "Click")]));
        JsonElement HttpState(JsonElement snapshot) => snapshot.GetProperty("preview").GetProperty("session");
        double HttpCounter(JsonElement snapshot) => HttpState(snapshot).GetProperty("variableValues").GetProperty(variableId.ToString()).GetProperty("number").GetDouble();
        Assert.Equal(1d, HttpCounter(httpClick));
        var httpThemeCommand = new PreviewSessionCommand(Guid.NewGuid(), httpVersion + 1, PreviewSessionOperation.Presentation,
            Presentation: new(TokenTheme.Dark, new(400, 300)));
        var httpDark = await HttpPost(interactPath, httpThemeCommand);
        Assert.Equal((int)TokenTheme.Dark, HttpState(httpDark).GetProperty("selection").GetProperty("theme").GetInt32());
        Assert.Equal(1d, HttpCounter(httpDark));
        Assert.Equal(httpDark.GetRawText(), (await HttpPost(interactPath, httpThemeCommand)).GetRawText());
        using (var staleHttp = await user.PostAsJsonAsync(interactPath, new PreviewSessionCommand(Guid.NewGuid(), httpVersion, PreviewSessionOperation.Back)))
            Assert.Equal(System.Net.HttpStatusCode.Conflict, staleHttp.StatusCode);
        var httpNavigated = await HttpPost(interactPath, new PreviewSessionCommand(Guid.NewGuid(), httpVersion + 2, PreviewSessionOperation.Interact, [new(navigate, "Click")]));
        Assert.Equal(other, HttpState(httpNavigated).GetProperty("selection").GetProperty("screenId").GetGuid());
        var httpBack = await HttpPost(interactPath, new PreviewSessionCommand(Guid.NewGuid(), httpVersion + 3, PreviewSessionOperation.Back));
        Assert.Equal(screenId, HttpState(httpBack).GetProperty("selection").GetProperty("screenId").GetGuid());
        Assert.Equal(1d, HttpCounter(httpBack));
        var httpRestart = await HttpPost(interactPath, new PreviewSessionCommand(Guid.NewGuid(), httpVersion + 4, PreviewSessionOperation.Restart));
        Assert.Equal(0d, HttpCounter(httpRestart));
        Assert.False(HttpState(httpRestart).GetProperty("canGoBack").GetBoolean());
        Assert.Equal((int)TokenTheme.Dark, HttpState(httpRestart).GetProperty("selection").GetProperty("theme").GetInt32());
        Assert.Equal(revision, await Revision());

        var rejected = await Call("execute_batch", new { expectedRevision = revision, operations = new[]
        {
            Op("rename", "update_variable", new { variable = Variable("renamed") }),
            Op("delete", "delete_variable", new { variableId })
        } }, rejected: true);
        Assert.Equal("BEHAVIOR_VARIABLE_IN_USE", rejected.GetProperty("code").GetString());
        Assert.True(rejected.GetProperty("rolledBack").GetBoolean());
        Assert.Equal(revision, await Revision());
        Assert.Equal("counter", (await Call("get_variable", new { variableId })).GetProperty("variable").GetProperty("name").GetString());
        await Call("execute_batch", new { expectedRevision = revision, operations = new[]
        {
            Op("rename", "update_variable", new { variable = Variable("renamed") }),
            Op("binding", "remove_property_binding", new { nodeId = label, property = "text" }),
            Op("scenario", "delete_scenario", new { scenarioId }),
            Op("delete", "delete_variable", new { variableId })
        } });
        Assert.Empty((await Call("list_variables")).GetProperty("items").EnumerateArray());
        Assert.Equal("counter", (await Call("get_variable", new { variableId, revision })).GetProperty("variable").GetProperty("name").GetString());

        // The large layout exceeds the actual MCP response budget, not only a synthetic unit-test payload.
        var large = (await Call("create_screen", new { pageId, name = "Large layout", width = 800, height = 1800 })).GetProperty("screenId").GetGuid();
        var largeBatch = await Call("execute_batch", new { expectedRevision = await Revision(), operations = Enumerable.Range(0, 80).Select(i =>
            Op("text" + i, "create_node", new { parentId = large, kind = "Text", properties = new { text = new string('x', 3800), y = i * 20, width = 600, height = 20 } })).ToArray() });
        var largeRevision = largeBatch.GetProperty("revision").GetInt64();
        var oversized = await Call("get_screen_layout", new { includeRenderNodes = true, screenId = large, revision = largeRevision, preview = true, limit = 100 }, rejected: true);
        Assert.Equal("RESULT_TOO_LARGE", oversized.GetProperty("code").GetString());
        Assert.Equal(100, oversized.GetProperty("requestedLimit").GetInt32());
        var compact = await Call("get_screen_layout", new { screenId = large, revision = largeRevision, preview = true,
            limit = oversized.GetProperty("suggestedLimit").GetInt32(), includeRenderNodes = false });
        Assert.True(compact.GetProperty("total").GetInt32() >= 80);
        Assert.False(compact.TryGetProperty("renderNodes", out _));
        Assert.Equal(largeRevision, await Revision());
    }
}
