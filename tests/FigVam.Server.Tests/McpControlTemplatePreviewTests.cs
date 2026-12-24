using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpControlTemplatePreviewTests
{
    [Fact]
    public async Task OrdinaryComponentPlaygroundUsesRealRuntimeAndRendererOverMcpAndRest()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-playground-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "500";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Playground test" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Raw(string name, object? args = null, bool rejected = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, values);
            Assert.True((result.IsError == true) == rejected, result.StructuredContent?.GetRawText());
            return result;
        }
        async Task<JsonElement> Call(string name, object? args = null) => (await Raw(name, args)).StructuredContent!.Value;
        var page = (await Call("create_page", new { name = "Sources" })).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, name = "Sources", width = 800, height = 600 })).GetProperty("screenId").GetGuid();
        var root = (await Call("create_node", new { parentId = screen, kind = "Checkbox", properties = new { @checked = false } })).GetProperty("nodeId").GetGuid();
        var componentId = Guid.NewGuid();
        var beforeCreate = (await Call("get_document")).GetProperty("revision").GetInt64();
        await Call("execute_batch", new { expectedRevision = beforeCreate, operations = new[]
        {
            new { id = "component", command = "create_component",
                arguments = new { componentId, rootNodeId = root, name = "Checkbox sample", description = "" } }
        } });
        var revision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var started = await Call("start_component_playground", new { componentId, revision, width = 320, height = 200 });
        var screenId = started.GetProperty("screenId").GetGuid();
        var anchorId = started.GetProperty("anchorId").GetGuid();
        var sessionId = started.GetProperty("sessionId").GetGuid();
        var version = started.GetProperty("sessionVersion").GetInt64();
        var playgroundLayout = await Call("get_screen_layout", new { screenId, previewSessionId = sessionId,
            previewSessionVersion = version, nodeId = anchorId, includeRenderNodes = false });
        Assert.Equal(1, playgroundLayout.GetProperty("total").GetInt32());
        Assert.Equal(anchorId, playgroundLayout.GetProperty("boxes")[0].GetProperty("objectId").GetGuid());
        Assert.False(playgroundLayout.TryGetProperty("renderNodes", out _));
        var mcpInspector = await Call("simulate_preview", new { screenId, sessionId, sessionVersion = version,
            events = Array.Empty<object>(), responseMode = "Inspection", includeFunctionalParts = false,
            effectiveTargets = new[] { new { occurrenceId = anchorId, role = "ClickSurface" } } });
        var mcpInspectedNode = mcpInspector.GetProperty("effectiveProperties").EnumerateArray().Single();
        Assert.Equal("ClickSurface", mcpInspectedNode.GetProperty("selectedRuntimePart").GetProperty("role").GetString());
        Assert.False(mcpInspectedNode.GetProperty("value").GetBoolean());
        Assert.True(mcpInspectedNode.GetProperty("effectiveProperties").TryGetProperty("checked", out _));
        var result = await Raw("simulate_preview", new { screenId, sessionId, sessionVersion = version,
            operationId = Guid.NewGuid(), events = new[] { new { nodeId = anchorId, @event = "Change", value = "true" } },
            responseMode = "Full", includeImage = true });
        var simulated = result.StructuredContent!.Value;
        Assert.Equal("Completed", simulated.GetProperty("simulationStatus").GetString());
        Assert.Equal("true", simulated.GetProperty("demoValues").GetProperty(anchorId.ToString()).GetString());
        Assert.Contains(result.Content, item => item is ImageContentBlock);
        var rendered = await Raw("render_screen", new { screenId, revision, previewSessionId = sessionId,
            previewSessionVersion = simulated.GetProperty("sessionVersion").GetInt64() });
        Assert.Contains(rendered.Content, item => item is ImageContentBlock);
        Assert.Equal(320, rendered.StructuredContent!.Value.GetProperty("width").GetInt32());
        Assert.Equal(200, rendered.StructuredContent!.Value.GetProperty("height").GetInt32());
        await Call("manage_preview_session", new { sessionId, operation = "Close" });
        await Call("manage_preview_session", new { sessionId, operation = "Close" });

        var route = $"/api/v1/documents/{doc}/preview/sessions";
        using var opened = await user.PostAsJsonAsync(route, new { revision, component = new
            { definitionId = componentId, theme = 0, viewport = new { width = 320, height = 200 } } });
        opened.EnsureSuccessStatusCode();
        var snapshot = await opened.Content.ReadFromJsonAsync<JsonElement>();
        var preview = snapshot.GetProperty("preview");
        var restId = snapshot.GetProperty("sessionId").GetGuid();
        var restAnchor = preview.GetProperty("playgroundAnchorId").GetGuid();
        var restScreen = preview.GetProperty("session").GetProperty("selection").GetProperty("screenId").GetGuid();
        var restInspection = await user.GetFromJsonAsync<JsonElement>($"{route}/{restId}/behavior?version=0&occurrenceId={restAnchor:D}&role=ClickSurface");
        var restInspectedNode = restInspection.GetProperty("effectiveNode");
        Assert.Equal("ClickSurface", restInspectedNode.GetProperty("selectedRuntimePart").GetProperty("role").GetString());
        Assert.Equal(mcpInspectedNode.GetProperty("effectiveProperties").GetProperty("checked").GetRawText(),
            restInspectedNode.GetProperty("effectiveProperties").GetProperty("checked").GetRawText());
        var layout = await user.GetFromJsonAsync<JsonElement>($"/api/v1/documents/{doc}/screens/{restScreen}/layout?revision={revision}&previewWidth=320&previewHeight=200&previewSessionId={restId}&previewSessionVersion=0");
        Assert.Contains(layout.GetProperty("renderNodes").EnumerateArray(), n => n.GetProperty("id").GetGuid() == restAnchor);
        (await user.DeleteAsync(route + "/" + restId)).EnsureSuccessStatusCode();
        (await user.DeleteAsync(route + "/" + restId)).EnsureSuccessStatusCode();
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());

        // The entire configuration is bounded, not just the raw dataset. The
        // old 16 KiB HTTP limit rejected this valid 20+ KiB fixture.
        var datasetId = (await Call("create_dataset", new { name = "Fixture", fixtureJson = "{}" })).GetProperty("datasetId").GetGuid();
        revision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var relaxed = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        string Fixture(int rows, string value) => JsonSerializer.Serialize(new
            { rows = Enumerable.Range(0, rows).Select(i => new { id = i, title = value }).ToArray() }, relaxed);
        var large = Fixture(20, new string('x', 1000) + "\"\\é");
        var tooLarge = Fixture(12, new string('é', 1000));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(large) > 16 * 1024);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(tooLarge) < 64 * 1024);
        object Settings(string fixture) => new { definitionId = componentId, variantId = (Guid?)null, theme = 0,
            viewport = new { width = 320, height = 200 }, datasetId, datasetFixtureJson = fixture };
        using var largeRest = await user.PostAsJsonAsync(route, new { revision, component = Settings(large) });
        largeRest.EnsureSuccessStatusCode();
        var largeId = (await largeRest.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        var largePath = route + "/" + largeId;
        using var configured = await user.PostAsJsonAsync(largePath + "/interact", new { operationId = Guid.NewGuid(),
            expectedVersion = 0, operation = 6, component = Settings(large + " ") });
        configured.EnsureSuccessStatusCode();
        Assert.Equal(1, (await configured.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt64());
        using var refused = await user.PostAsJsonAsync(largePath + "/interact", new { operationId = Guid.NewGuid(),
            expectedVersion = 1, operation = 6, component = Settings(tooLarge) });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("PREVIEW_SESSION_MEMORY_LIMIT", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(1, (await user.GetFromJsonAsync<JsonElement>(largePath)).GetProperty("version").GetInt64());
        using var refusedStart = await user.PostAsJsonAsync(route, new { revision, component = Settings(tooLarge) });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refusedStart.StatusCode);
        Assert.Equal("PREVIEW_SESSION_MEMORY_LIMIT", (await refusedStart.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        (await user.DeleteAsync(largePath)).EnsureSuccessStatusCode();

        var largeMcp = await Call("start_component_playground", new { componentId, revision, datasetId, datasetFixtureJson = large });
        var largeMcpId = largeMcp.GetProperty("sessionId").GetGuid();
        var badMcp = await Raw("start_component_playground", new { componentId, revision, datasetId, datasetFixtureJson = tooLarge }, rejected: true);
        Assert.Equal("PREVIEW_SESSION_MEMORY_LIMIT", badMcp.StructuredContent!.Value.GetProperty("code").GetString());
        var configuredMcp = await Call("manage_preview_session", new { sessionId = largeMcpId, sessionVersion = 0, operationId = Guid.NewGuid(),
            operation = "ConfigureComponent", component = Settings(large + " ") });
        Assert.Equal(1, configuredMcp.GetProperty("sessionVersion").GetInt64());
        var refusedMcp = await Raw("manage_preview_session", new { sessionId = largeMcpId, sessionVersion = 1, operationId = Guid.NewGuid(),
            operation = "ConfigureComponent", component = Settings(tooLarge) }, rejected: true);
        Assert.Equal("PREVIEW_SESSION_MEMORY_LIMIT", refusedMcp.StructuredContent!.Value.GetProperty("code").GetString());
        Assert.Equal(1, (await Call("manage_preview_session", new { sessionId = largeMcpId })).GetProperty("sessionVersion").GetInt64());
        await Call("manage_preview_session", new { sessionId = largeMcpId, operation = "Close" });

        // A correlation-only cleanup is sufficient even when no start response
        // reaches the browser. Confirm the HTTP route and quota across cycles.
        for (var index = 0; index < 6; index++)
        {
            var startId = Guid.NewGuid();
            using var lost = await user.PostAsJsonAsync(route, new { revision, startId, component = Settings("{}") });
            lost.EnsureSuccessStatusCode();
            var lostId = (await lost.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
            (await user.DeleteAsync(route + "/starts/" + startId)).EnsureSuccessStatusCode();
            using var gone = await user.GetAsync(route + "/" + lostId);
            Assert.Equal(System.Net.HttpStatusCode.NotFound, gone.StatusCode);
        }

        // The metadata must describe the requested individual tab, not another
        // tab which happens to use the same component definition.
        var tabControl = (await Call("create_node", new { parentId = screen, kind = "TabControl", properties = new { } })).GetProperty("nodeId").GetGuid();
        var configNode = JsonNode.Parse((await Call("get_node", new { nodeId = tabControl })).GetProperty("items")[0]
            .GetProperty("tabControl").GetRawText())!.AsObject();
        var defaultHeader = configNode["headerTemplate"]!.AsObject();
        var tabComponent = defaultHeader["definitionId"]!.GetValue<Guid>();
        var titleId = Guid.Parse(defaultHeader["contextBindings"]!.AsObject().Single().Key);
        var firstTab = configNode["tabs"]![0]!["contentNodeId"]!.GetValue<Guid>();
        var secondTab = configNode["tabs"]![1]!["contentNodeId"]!.GetValue<Guid>();
        configNode["tabs"]![0]!["headerTemplate"] = defaultHeader.DeepClone();
        var secondHeader = defaultHeader.DeepClone().AsObject();
        secondHeader["contextBindings"] = new JsonObject();
        configNode["tabs"]![1]!["headerTemplate"] = secondHeader;
        configNode["tabs"]![1]!["headerParameters"] = JsonSerializer.SerializeToNode(new Dictionary<Guid, object>
            { [titleId] = new { valueType = "text", value = "Second header" } });
        revision = (await Call("get_document")).GetProperty("revision").GetInt64();
        await Call("execute_batch", new { expectedRevision = revision, operations = new[]
        {
            new { id = "headers", command = "set_tab_control", arguments = new { nodeId = tabControl, tabControl = configNode } }
        } });
        revision = (await Call("get_document")).GetProperty("revision").GetInt64();
        foreach (var tabId in new[] { firstTab, secondTab })
        {
            var mcpTab = await Call("start_component_playground", new { componentId = tabComponent, revision, sourceControlId = tabControl,
                sourceTabId = tabId, templateRole = "IndividualHeader" });
            Assert.Equal(tabId == firstTab, mcpTab.GetProperty("contextBindings").TryGetProperty(titleId.ToString(), out _));
            var mcpTabId = mcpTab.GetProperty("sessionId").GetGuid();
            var edit = new Dictionary<Guid, object> { [titleId] = new { valueType = "text", value = "Temporary" } };
            var mcpEdited = await Raw("start_component_playground", new { componentId = tabComponent, revision, sourceControlId = tabControl,
                sourceTabId = tabId, templateRole = "IndividualHeader", parameterOverrides = edit }, rejected: tabId == firstTab);
            if (tabId == firstTab)
                Assert.Equal("PLAYGROUND_CONTEXT_PARAMETER_READ_ONLY", mcpEdited.StructuredContent!.Value.GetProperty("code").GetString());
            else await Call("manage_preview_session", new { sessionId = mcpEdited.StructuredContent!.Value.GetProperty("sessionId").GetGuid(), operation = "Close" });
            await Call("manage_preview_session", new { sessionId = mcpTabId, operation = "Close" });
            using var restTab = await user.PostAsJsonAsync(route, new { revision, component = new
                { definitionId = tabComponent, theme = 0, viewport = new { width = 640, height = 480 },
                    sourceControlId = tabControl, sourceTabId = tabId, templateRole = "IndividualHeader" } });
            restTab.EnsureSuccessStatusCode();
            var restState = await restTab.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(tabId == firstTab, restState.GetProperty("preview").GetProperty("playgroundContextBindings").TryGetProperty(titleId.ToString(), out _));
            (await user.DeleteAsync(route + "/" + restState.GetProperty("sessionId").GetGuid())).EnsureSuccessStatusCode();
        }
        Assert.Equal(revision, (await Call("get_document")).GetProperty("revision").GetInt64());

        // Revocation drains the scoped sessions, but never browser sessions.
        using var browser = await user.PostAsJsonAsync(route, new { revision, component = Settings("{}") });
        browser.EnsureSuccessStatusCode();
        var browserId = (await browser.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        var revokedIds = new List<Guid>();
        for (var index = 0; index < 3; index++)
            revokedIds.Add((await Call("start_component_playground", new { componentId, revision })).GetProperty("sessionId").GetGuid());
        (await user.DeleteAsync(McpTestAccess.Path + "/connections")).EnsureSuccessStatusCode();
        (await user.GetAsync(route + "/" + browserId)).EnsureSuccessStatusCode();
        using var replacement = await user.PostAsJsonAsync(route, new { revision, component = Settings("{}") });
        replacement.EnsureSuccessStatusCode();
        Assert.Equal(revision, (await user.GetFromJsonAsync<JsonElement>(route + "/" + browserId)).GetProperty("preview").GetProperty("revision").GetInt64());
        using var newGrant = await user.GrantDocumentAsync(doc);
        newGrant.EnsureSuccessStatusCode();
        var newAccess = await newGrant.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(access.GetProperty("token").GetString(), newAccess.GetProperty("token").GetString());
        await using var newMcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(newAccess.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + newAccess.GetProperty("token").GetString() }
        }));
        foreach (var old in revokedIds)
        {
            var inaccessible = await newMcp.CallToolAsync("manage_preview_session", new Dictionary<string, object?> { ["sessionId"] = old });
            Assert.True(inaccessible.IsError == true);
            Assert.Equal("PREVIEW_SESSION_NOT_FOUND", inaccessible.StructuredContent!.Value.GetProperty("code").GetString());
        }
        var fresh = await newMcp.CallToolAsync("start_component_playground", new Dictionary<string, object?>
            { ["componentId"] = componentId, ["revision"] = revision });
        Assert.False(fresh.IsError == true, fresh.StructuredContent?.GetRawText());
    }

    [Fact]
    public async Task NumericBoundaryHoverIsNotAnMcpRejection()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-numeric-hover-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Numeric hover" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));

        async Task<JsonElement> Call(string name, object args)
        {
            var values = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, values);
            Assert.False(result.IsError == true, result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }

        var pageId = (await Call("create_page", new { name = "Page" })).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, name = "Screen", width = 320, height = 120 })).GetProperty("screenId").GetGuid();
        var nodeId = (await Call("create_node", new { parentId = screenId, kind = "NumericInput",
            properties = new { x = 20, y = 20, minimum = 1, maximum = 10, step = 1, value = 5 } })).GetProperty("nodeId").GetGuid();

        foreach (var (value, role) in new[] { ("1", "Decrement"), ("10", "Increment") })
        {
            var hovered = await Call("simulate_preview", new { screenId, responseMode = "Full", events = new object[]
            {
                new { nodeId, role = "ValueEditor", @event = "Change", value },
                new { nodeId, role, @event = "Hover" }
            } });
            Assert.Equal("Completed", hovered.GetProperty("simulationStatus").GetString());
            Assert.Equal(2, hovered.GetProperty("completedEventCount").GetInt32());
            Assert.Empty(hovered.GetProperty("diagnostics").EnumerateArray());
            Assert.Equal(value, hovered.GetProperty("demoValues").GetProperty(nodeId.ToString()).GetString());
            var part = Assert.Single(hovered.GetProperty("functionalParts").EnumerateArray(), p =>
                p.GetProperty("nodeId").GetGuid() == nodeId && p.GetProperty("role").GetString() == role);
            Assert.False(part.GetProperty("enabled").GetBoolean());
            Assert.Equal("Disabled", part.GetProperty("state").GetString());

            var clicked = await Call("simulate_preview", new
            {
                screenId,
                sessionId = hovered.GetProperty("sessionId").GetGuid(),
                sessionVersion = hovered.GetProperty("sessionVersion").GetInt64(),
                operationId = Guid.NewGuid(),
                events = new[] { new { nodeId, role, @event = "Click" } }
            });
            Assert.Equal("Rejected", clicked.GetProperty("simulationStatus").GetString());
            Assert.Equal("NUMERIC_RANGE_LIMIT", Assert.Single(clicked.GetProperty("diagnostics").EnumerateArray()).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task SemanticActionsAreIndependentAndImagesUseTheSameProjection()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-template-mcp-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "500";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Control template preview" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));

        async Task<CallToolResult> Raw(string name, object? args = null)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            if (name == "simulate_preview") values.TryAdd("responseMode", "Full");
            return await mcp.CallToolAsync(name, values);
        }
        async Task<JsonElement> Call(string name, object? args = null, bool rejected = false)
        {
            var result = await Raw(name, args);
            Assert.True((result.IsError == true) == rejected, result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        async Task<Guid> Create(Guid parent, string kind, object properties) =>
            (await Call("create_node", new { parentId = parent, kind, properties })).GetProperty("nodeId").GetGuid();
        async Task<Guid> Screen(Guid pageId, string name, int width = 800, int height = 600) =>
            (await Call("create_screen", new { pageId, name, width, height })).GetProperty("screenId").GetGuid();
        async Task<JsonElement> Sim(Guid screenId, params object[] events) => await Call("simulate_preview", new { screenId, events });
        async Task<JsonElement> Reject(Guid screenId, string code, params object[] events)
        {
            var result = await Call("simulate_preview", new { screenId, events });
            Assert.Equal("Rejected", result.GetProperty("simulationStatus").GetString());
            Assert.Equal(code, result.GetProperty("diagnostics")[0].GetProperty("code").GetString());
            return result;
        }
        static object Role(Guid nodeId, string role, string @event = "Click", string? value = null, Guid? tabId = null) =>
            new { nodeId, role, @event, value, tabId };
        static JsonElement Part(JsonElement response, Guid id, string role, Guid? tabId = null) =>
            response.GetProperty("functionalParts").EnumerateArray().Single(p => p.GetProperty("nodeId").GetGuid() == id &&
                p.GetProperty("role").GetString() == role && (tabId is null || p.GetProperty("tabId").GetGuid() == tabId));
        static string? Value(JsonElement response, Guid id) => response.GetProperty("demoValues").GetProperty(id.ToString()).GetString();
        static object Operation(string id, string command, object arguments) => new { id, command, arguments };
        async Task Batch(params object[] operations) =>
            _ = await Call("execute_batch", new { expectedRevision = await Revision(), operations });

        var page = (await Call("create_page", new { name = "Templates" })).GetProperty("pageId").GetGuid();
        var screen = await Screen(page, "NumericInput");
        var library = await Screen(page, "Sources");
        var standard = await Create(screen, "NumericInput", new { x = 20, y = 20, minimum = -10, maximum = 10, step = 0.5, value = 5 });
        var custom = await Create(screen, "NumericInput", new { x = 20, y = 80, minimum = -10, maximum = 10, step = 0.5, value = 5 });
        var shared = await Create(screen, "NumericInput", new { x = 20, y = 140, minimum = -10, maximum = 10, step = 0.5, value = -2 });
        var disabled = await Create(screen, "NumericInput", new { x = 20, y = 200, value = 5, enabled = false });
        var disabledButton = await Create(screen, "Button", new { x = 20, y = 260, enabled = false });
        var disabledCheck = await Create(screen, "Checkbox", new { x = 20, y = 320, enabled = false });

        var root = await Create(library, "Frame", new { layout = "Horizontal", width = 200, height = 40 });
        var field = await Create(root, "TextInput", new { widthMode = "Fill", heightMode = "Fill" });
        var up = await Create(root, "Ellipse", new { width = 30, height = 30 });
        var down = await Create(root, "Button", new { width = 30, height = 30 });
        var circle = await Create(library, "Ellipse", new { width = 30, height = 30 });
        var fullId = Guid.NewGuid();
        var partId = Guid.NewGuid();
        static object Assignment(Guid definitionId) => new { definitionId, contextBindings = new { }, stateVariants = Array.Empty<object>() };
        static object Use(Guid definitionId) => new { assignment = Assignment(definitionId), parameterOverrides = new { } };
        var template = new { full = Use(fullId), partTemplates = new Dictionary<string, object> { ["Decrement"] = Use(partId) } };
        await Batch(
            Operation("full", "create_component", new { componentId = fullId, rootNodeId = root, name = "Round stepper", description = "" }),
            Operation("roles", "set_control_template_roles", new { componentId = fullId, controlTemplateRoles = new
                { controlKind = "NumericInput", roles = new Dictionary<Guid, string> { [field] = "ValueEditor", [up] = "Increment", [down] = "Decrement" } } }),
            Operation("part", "create_component", new { componentId = partId, rootNodeId = circle, name = "Round decrement", description = "" }),
            Operation("partRoles", "set_control_template_roles", new { componentId = partId, controlTemplateRoles = new
                { controlKind = "NumericInput", roles = new Dictionary<Guid, string> { [circle] = "Decrement" } } }),
            Operation("assign", "set_control_template", new { nodeId = custom, controlTemplate = template }),
            Operation("share", "set_control_template", new { nodeId = shared, controlTemplate = template }));

        var tabsScreen = await Screen(page, "Nested tabs");
        var tabs = await Create(tabsScreen, "TabControl", new { x = 20, y = 20 });
        async Task<JsonObject> TabConfig(Guid nodeId) => JsonNode.Parse((await Call("get_node", new { nodeId }))
            .GetProperty("items")[0].GetProperty("tabControl").GetRawText())!.AsObject();
        static Guid TabId(JsonObject config, int index) => config["tabs"]![index]!["contentNodeId"]!.GetValue<Guid>();
        var tabConfig = await TabConfig(tabs);
        var firstTab = TabId(tabConfig, 0);
        var secondTab = TabId(tabConfig, 1);
        var disabledTab = TabId(tabConfig, 2);
        var inner = await Create(secondTab, "TabControl", new { x = 10, y = 50 });
        var innerConfig = await TabConfig(inner);
        var innerFirst = TabId(innerConfig, 0);
        var innerSecond = TabId(innerConfig, 1);
        var headerRoot = await Create(library, "Frame", new { width = 90, height = 35, backgroundColor = "#BBDDFF" });
        var headerId = Guid.NewGuid();
        tabConfig["tabs"]![1]!["headerTemplate"] = JsonSerializer.SerializeToNode(Assignment(headerId));
        tabConfig["tabs"]![2]!["enabled"] = false;
        await Batch(
            Operation("header", "create_component", new { componentId = headerId, rootNodeId = headerRoot, name = "Custom header", description = "" }),
            Operation("tabs", "set_tab_control", new { nodeId = tabs, tabControl = tabConfig }));

        // An Input Only full template has no Increment or Decrement.
        var only = await Create(screen, "NumericInput", new { x = 250, y = 20, value = 5 });
        var onlyRoot = await Create(library, "TextInput", new { width = 120, height = 35 });
        var onlyId = Guid.NewGuid();
        await Batch(
            Operation("only", "create_component", new { componentId = onlyId, rootNodeId = onlyRoot, name = "Input only", description = "" }),
            Operation("onlyRole", "set_control_template_roles", new { componentId = onlyId, controlTemplateRoles = new
                { controlKind = "NumericInput", roles = new Dictionary<Guid, string> { [onlyRoot] = "ValueEditor" } } }),
            Operation("assignOnly", "set_control_template", new { nodeId = only, controlTemplate = new { full = Use(onlyId), partTemplates = new { } } }));

        var scenarioTarget = await Screen(page, "Change scenario target");
        var customScenario = await Call("create_scenario", new { screenId = screen, nodeId = custom, @event = "Change",
            actions = new[] { new { type = "navigate", screenId = scenarioTarget } } });
        var scenarioSimulation = await Sim(screen, Role(custom, "Increment"));
        Assert.Equal("5.5", Value(scenarioSimulation, custom));
        Assert.Single(scenarioSimulation.GetProperty("steps")[0].GetProperty("executedActions").EnumerateArray());
        await Call("delete_scenario", new { scenarioId = customScenario.GetProperty("scenarioId").GetGuid(), expectedRevision = await Revision() });
        var composite = await Create(screen, "Button", new { x = 250, y = 100, text = "Fallback" });
        var icon = await Create(composite, "Icon", new { iconName = "search" });
        var label = await Create(composite, "Text", new { text = "Search" });
        var buttonTemplate = Guid.NewGuid();
        await Batch(Operation("buttonCopy", "create_default_control_template", new { nodeId = composite, componentId = buttonTemplate }));
        var buttonSchema = await Call("get_node_schema", new { kind = "Button" });
        Assert.Contains(buttonSchema.GetProperty("functionalActions").GetProperty("ClickSurface").EnumerateArray(), v => v.GetString() == "Click");
        Assert.Equal("ClickSurface", buttonSchema.GetProperty("controlTemplate").GetProperty("primaryVisualRole").GetString());
        Assert.True(buttonSchema.GetProperty("controlTemplate").GetProperty("roleOptional").GetBoolean());
        var clickScenario = await Call("create_scenario", new { screenId = screen, nodeId = composite, @event = "Click",
            actions = new[] { new { type = "navigate", screenId = scenarioTarget } } });
        Assert.Single((await Sim(screen, Role(composite, "ClickSurface"))).GetProperty("steps")[0].GetProperty("executedActions").EnumerateArray());
        var buttonStates = await Sim(screen, new { nodeId = composite, @event = "Pressed" });
        Assert.Equal(screen, buttonStates.GetProperty("activeScreenId").GetGuid());
        Assert.Empty(buttonStates.GetProperty("steps")[0].GetProperty("executedActions").EnumerateArray());
        await Call("delete_scenario", new { scenarioId = clickScenario.GetProperty("scenarioId").GetGuid(), expectedRevision = await Revision() });
        Assert.Equal("Pressed", Part(buttonStates, composite, "ClickSurface").GetProperty("state").GetString());
        await Reject(screen, "PREVIEW_CONTROL_DISABLED", Role(disabledButton, "ClickSurface"));
        await Reject(screen, "PREVIEW_CONTROL_DISABLED", new { nodeId = disabledButton, @event = "Hover" });
        Assert.Equal("Disabled", Part(await Sim(screen, new { nodeId = disabledButton, @event = "Default" }), disabledButton, "ClickSurface").GetProperty("state").GetString());
        var roleRequired = await Reject(screen, "CONTROL_ROLE_REQUIRED", new { nodeId = standard, @event = "Hover" });
        Assert.Contains("Increment", roleRequired.GetProperty("diagnostics")[0].GetProperty("message").GetString());
        await Reject(screen, "CONTROL_ROLE_NOT_FOUND", Role(composite, "Increment", "Hover"));
        var buttonLayout = await Call("get_screen_layout", new { includeRenderNodes = true, screenId = screen, limit = 100 });
        var buttonNodes = buttonLayout.GetProperty("renderNodes").EnumerateArray().ToArray();
        Assert.Contains(buttonNodes, n => n.GetProperty("id").GetGuid() == icon);
        Assert.Contains(buttonNodes, n => n.GetProperty("id").GetGuid() == label);
        var pinned = await Revision();
        var schema = await Call("get_node_schema", new { kind = "NumericInput" });
        Assert.Contains(schema.GetProperty("functionalActions").GetProperty("Increment").EnumerateArray(), v => v.GetString() == "Click");
        var initial = await Sim(screen);
        Assert.Equal(5d, Part(initial, custom, "Increment").GetProperty("value").GetDouble());
        Assert.False(Part(initial, disabled, "ValueEditor").GetProperty("enabled").GetBoolean());
        Assert.Equal("5.5", Value(await Sim(screen, Role(standard, "Increment")), standard));
        var continuedStart = await Sim(screen, Role(standard, "Increment"));
        var operation = Guid.NewGuid();
        var continuation = new
        {
            screenId = screen, sessionId = continuedStart.GetProperty("sessionId").GetGuid(),
            sessionVersion = continuedStart.GetProperty("sessionVersion").GetInt64(),
            operationId = operation, events = new[] { Role(standard, "Increment") }
        };
        var continued = await Call("simulate_preview", continuation);
        Assert.Equal("6", Value(continued, standard));
        Assert.Equal(continued.GetProperty("sessionVersion").GetInt64(),
            (await Call("simulate_preview", continuation)).GetProperty("sessionVersion").GetInt64());
        Assert.Equal("6", Value(await Call("simulate_preview", continuation), standard));

        Assert.Equal("-2.5", Value(await Sim(screen, Role(shared, "Decrement")), shared));
        var stepped = await Sim(screen, Role(custom, "Increment"), Role(custom, "Decrement"), Role(custom, "Increment"));
        Assert.Equal("5.5", Value(stepped, custom));
        Assert.Equal(-2d, Part(stepped, shared, "ValueEditor").GetProperty("value").GetDouble());
        Assert.False(stepped.GetProperty("demoValues").TryGetProperty(shared.ToString(), out _));
        Assert.Equal("10", Value(await Reject(screen, "NUMERIC_RANGE_LIMIT", Role(standard, "ValueEditor", "Change", "10"), Role(standard, "Increment")), standard));
        Assert.Equal("-10", Value(await Reject(screen, "NUMERIC_RANGE_LIMIT", Role(standard, "ValueEditor", "Change", "-10"), Role(standard, "Decrement")), standard));
        Assert.False((await Reject(screen, "PREVIEW_CONTROL_DISABLED", new { nodeId = disabled, @event = "Change", value = "6" }))
            .GetProperty("demoValues").TryGetProperty(disabled.ToString(), out _));
        await Reject(screen, "PREVIEW_CONTROL_DISABLED", Role(disabled, "Increment"));
        await Reject(screen, "PREVIEW_CONTROL_DISABLED", new { nodeId = disabledButton, @event = "Click" });
        await Reject(screen, "PREVIEW_CONTROL_DISABLED", new { nodeId = disabledCheck, @event = "Change", value = "true" });
        await Reject(screen, "CONTROL_ROLE_NOT_FOUND", Role(only, "Increment"));
        await Reject(screen, "INVALID_NUMERIC_VALUE", Role(standard, "ValueEditor", "Change", "5.2"));
        await Reject(screen, "UNSUPPORTED_PREVIEW_ACTION", Role(standard, "Increment", "Submit"));
        Assert.Equal("6", Value(await Sim(screen, new { nodeId = standard, @event = "Change", value = "6" }), standard));

        var selected = await Sim(tabsScreen, Role(tabs, "Header", tabId: secondTab), Role(inner, "Header", tabId: innerSecond));
        Assert.Equal(secondTab.ToString(), Value(selected, tabs));
        Assert.Equal(innerSecond.ToString(), Value(selected, inner));
        Assert.True(Part(selected, inner, "Header", innerSecond).GetProperty("selected").GetBoolean());
        Assert.False(Part(selected, inner, "Header", innerFirst).GetProperty("selected").GetBoolean());
        Assert.False(Part(selected, tabs, "Header", firstTab).GetProperty("selected").GetBoolean());
        await Reject(tabsScreen, "PREVIEW_PART_DISABLED", Role(tabs, "Header", tabId: disabledTab));
        await Reject(tabsScreen, "TAB_NOT_FOUND", Role(tabs, "Header", tabId: Guid.NewGuid()));
        await Reject(tabsScreen, "PREVIEW_NODE_UNAVAILABLE", Role(inner, "Header", tabId: innerSecond));
        Assert.Equal(secondTab.ToString(), Value(await Sim(tabsScreen, new { nodeId = tabs, @event = "Change", value = secondTab.ToString() }), tabs));
        var isolated = await Sim(tabsScreen, Role(tabs, "Header", tabId: secondTab), Role(inner, "Header", tabId: innerSecond),
            Role(tabs, "Header", tabId: firstTab), Role(tabs, "Header", tabId: secondTab));
        Assert.True(Part(isolated, inner, "Header", innerSecond).GetProperty("selected").GetBoolean());

        var states = await Sim(screen, Role(standard, "Increment", "Hover"), Role(standard, "ValueEditor", "Focused"));
        Assert.Equal("Hover", Part(states, standard, "Increment").GetProperty("state").GetString());
        Assert.Equal("Default", Part(states, standard, "Decrement").GetProperty("state").GetString());
        Assert.Equal("Focused", Part(states, standard, "ValueEditor").GetProperty("state").GetString());
        var reset = await Sim(screen, Role(standard, "Increment", "Hover"), Role(standard, "Increment", "Default"));
        Assert.Equal("Default", Part(reset, standard, "Increment").GetProperty("state").GetString());

        Assert.Equal(pinned, await Revision());

        // Compare resolved layout and actual PNGs from the two independent paths.
        var imageScreen = await Screen(page, "Render states", 320, 120);
        var imageOwner = await Create(imageScreen, "NumericInput", new { x = 20, y = 20, value = 5 });
        pinned = await Revision();
        static byte[] Png(CallToolResult result)
        {
            Assert.NotEqual(true, result.IsError);
            return Assert.Single(result.Content.OfType<ImageContentBlock>()).DecodedData.ToArray();
        }
        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        await using var pixelBrowser = await playwright.Chromium.LaunchAsync(new() { Headless = true, ChromiumSandbox = true });
        var pixelPage = await pixelBrowser.NewPageAsync();
        async Task<int[]> Pixel(byte[] png, int x, int y) => await pixelPage.EvaluateAsync<int[]>(
            """
            async ({ data, x, y }) => {
                const image = new Image(); image.src = 'data:image/png;base64,' + data; await image.decode();
                const canvas = document.createElement('canvas'); canvas.width = image.width; canvas.height = image.height;
                const ctx = canvas.getContext('2d'); ctx.drawImage(image, 0, 0);
                return Array.from(ctx.getImageData(x, y, 1, 1).data);
            }
            """, new { data = Convert.ToBase64String(png), x, y });
        // Compare decoded pixels, not the PNG compression stream or ancillary chunks.
        async Task AssertSameImage(byte[] expected, byte[] actual)
        {
            if (expected.AsSpan().SequenceEqual(actual)) return;
            var difference = await pixelPage.EvaluateAsync<string?>(
                """
                async ({ expected, actual }) => {
                    async function decode(data) {
                        const image = new Image();
                        image.src = 'data:image/png;base64,' + data;
                        await image.decode();
                        const canvas = document.createElement('canvas');
                        canvas.width = image.width; canvas.height = image.height;
                        const ctx = canvas.getContext('2d');
                        ctx.drawImage(image, 0, 0);
                        return ctx.getImageData(0, 0, image.width, image.height);
                    }
                    const [a, b] = await Promise.all([decode(expected), decode(actual)]);
                    if (a.width !== b.width || a.height !== b.height)
                        return 'Image dimensions differ: ' + a.width + 'x' + a.height + ' vs ' + b.width + 'x' + b.height;
                    for (let i = 0; i < a.data.length; i++) {
                        if (a.data[i] !== b.data[i]) {
                            const pixel = Math.floor(i / 4);
                            return 'Pixel mismatch at (' + pixel % a.width + ', ' + Math.floor(pixel / a.width)
                                + '), RGBA channel ' + i % 4 + ': ' + a.data[i] + ' vs ' + b.data[i];
                        }
                    }
                    return null;
                }
                """, new { expected = Convert.ToBase64String(expected), actual = Convert.ToBase64String(actual) });
            Assert.True(difference is null, difference);
        }
        var normal = Png(await Raw("render_screen", new { screenId = imageScreen, revision = pinned }));
        foreach (var (role, state, property, expected) in new[]
        {
            ("Increment", "Hover", "opacity", 0.85),
            ("Increment", "Pressed", "opacity", 0.7),
            ("ValueEditor", "Focused", "borderWidth", 2d)
        })
        {
            var partStates = new[] { new { nodeId = imageOwner, role, state } };
            var layout = await Call("get_screen_layout", new { includeRenderNodes = true, screenId = imageScreen, revision = pinned, partStates, limit = 100 });
            var projected = layout.GetProperty("renderNodes").EnumerateArray().Single(n =>
                n.TryGetProperty("numericPart", out var p) && p.GetProperty("role").GetString() == role);
            Assert.Equal(expected, projected.GetProperty("properties").GetProperty(property).GetProperty("value").GetDouble());
            var rendered = Png(await Raw("render_screen", new { screenId = imageScreen, revision = pinned, partStates }));
            Assert.False(normal.SequenceEqual(rendered), state + " did not change the rendered image");
            var simulated = Png(await Raw("simulate_preview", new { screenId = imageScreen, revision = pinned, includeImage = true,
                events = new[] { Role(imageOwner, role, state) } }));
            await AssertSameImage(rendered, simulated);
        }
        Assert.Equal(pinned, await Revision());

        var buttonScreen = await Screen(page, "Button capture", 320, 120);
        var composed = await Create(buttonScreen, "Button", new { x = 20, y = 20, width = 180, height = 50, gap = 8, text = "Search" });
        await Create(composed, "Icon", new { iconName = "search", strokeColor = "#FFFFFF" });
        await Create(composed, "Text", new { text = "Search", textColor = "#FFFFFF", width = 80, height = 24 });
        await Batch(Operation("buttonStandardCopy", "create_default_control_template", new { nodeId = composed, componentId = Guid.NewGuid() }));
        pinned = await Revision();
        var normalButton = Png(await Raw("render_screen", new { screenId = buttonScreen, revision = pinned }));
        foreach (var state in new[] { "Hover", "Pressed", "Focused" })
        {
            var partStates = new[] { new { nodeId = composed, role = "ClickSurface", state } };
            var rendered = Png(await Raw("render_screen", new { screenId = buttonScreen, revision = pinned, partStates }));
            Assert.False(normalButton.SequenceEqual(rendered), state + " did not change Button appearance");
            var simulated = Png(await Raw("simulate_preview", new { screenId = buttonScreen, revision = pinned, includeImage = true,
                events = new[] { Role(composed, "ClickSurface", state) } }));
            await AssertSameImage(rendered, simulated);
        }
        Assert.Equal(pinned, await Revision());

        // These buttons never receive create_default_control_template or set_control_template.
        var plainScreen = await Screen(page, "Implicit Button visual states", 440, 220);
        var plain = await Create(plainScreen, "Button", new { x = 20, y = 20, width = 180, height = 50, text = "Native",
            cornerRadius = 0, borderWidth = 0, backgroundColor = "#112233", hoverBackgroundColor = "#44AA66",
            pressedBackgroundColor = "#AA3344", focusBorderColor = "#EECC11", focusBorderWidth = 4 });
        var independent = await Create(plainScreen, "Button", new { x = 230, y = 20, width = 180, height = 50, text = "Independent" });
        var inactive = await Create(plainScreen, "Button", new { x = 20, y = 90, enabled = false });
        var hidden = await Create(plainScreen, "Button", new { x = 230, y = 90, visible = false });
        var stepper = await Create(plainScreen, "NumericInput", new { x = 20, y = 150, value = 5, maximum = 10 });
        await Call("create_scenario", new { screenId = plainScreen, nodeId = plain, @event = "Click",
            actions = new[] { new { type = "navigate", screenId = scenarioTarget } } });
        pinned = await Revision();
        var saved = (await Call("get_node", new { nodeId = plain })).GetRawText();

        static object Visual(Guid nodeId, string @event, string? value = null) => new { nodeId, @event, value };
        var pressed = await Sim(plainScreen, Visual(plain, "Pressed"));
        Assert.Equal(plainScreen, pressed.GetProperty("activeScreenId").GetGuid());
        Assert.Empty(pressed.GetProperty("steps")[0].GetProperty("executedActions").EnumerateArray());
        Assert.Equal("ClickSurface", pressed.GetProperty("steps")[0].GetProperty("role").GetString());

        var plainDefault = Png(await Raw("render_screen", new { screenId = plainScreen, revision = pinned }));
        Assert.Equal(new[] { 17, 34, 51, 255 }, await Pixel(plainDefault, 35, 35));
        foreach (var (state, rgb, focused) in new[]
        {
            ("Hover", new[] { 68, 170, 102, 255 }, false),
            ("Pressed", new[] { 170, 51, 68, 255 }, false),
            ("Focused", new[] { 17, 34, 51, 255 }, true),
            ("Hover, Focused", new[] { 68, 170, 102, 255 }, true),
            ("Pressed, Focused", new[] { 170, 51, 68, 255 }, true),
            ("Hover, Pressed", new[] { 170, 51, 68, 255 }, false),
            ("Hover, Pressed, Focused", new[] { 170, 51, 68, 255 }, true)
        })
        {
            var partStates = new[] { new { nodeId = plain, state } };
            var rendered = Png(await Raw("render_screen", new { screenId = plainScreen, revision = pinned, partStates }));
            Assert.Equal(rgb, await Pixel(rendered, 35, 35));
            Assert.Equal(focused ? new[] { 238, 204, 17, 255 } : rgb, await Pixel(rendered, 70, 21));
            var simulated = Png(await Raw("simulate_preview", new { screenId = plainScreen, revision = pinned, includeImage = true,
                events = new[] { Visual(plain, "SetState", state) } }));
            await AssertSameImage(rendered, simulated);
            var layout = await Call("get_screen_layout", new { includeRenderNodes = true, screenId = plainScreen, revision = pinned, partStates, limit = 100 });
            Assert.Equal(state, layout.GetProperty("renderNodes").EnumerateArray().Single(n => n.GetProperty("id").GetGuid() == plain)
                .GetProperty("buttonState").GetString());
        }

        var explicitHover = Png(await Raw("render_screen", new { screenId = plainScreen,
            partStates = new[] { new { nodeId = plain, role = "ClickSurface", state = "Hover" } } }));
        var implicitHover = Png(await Raw("render_screen", new { screenId = plainScreen,
            partStates = new[] { new { nodeId = plain, state = "Hover" } } }));
        await AssertSameImage(explicitHover, implicitHover);
        foreach (var events in new[]
        {
            new[] { Visual(plain, "Hover"), Role(plain, "ClickSurface", "Default") },
            new[] { Role(plain, "ClickSurface", "Hover"), Visual(plain, "Default") }
        })
            await AssertSameImage(plainDefault, Png(await Raw("simulate_preview", new { screenId = plainScreen, includeImage = true, events })));

        var mixed = await Sim(plainScreen, Visual(plain, "Hover"), Role(plain, "ClickSurface", "Focused"), Visual(independent, "Pressed"));
        Assert.Equal("Focused", Part(mixed, plain, "ClickSurface").GetProperty("state").GetString());
        Assert.Equal("Pressed", Part(mixed, independent, "ClickSurface").GetProperty("state").GetString());
        Assert.Equal(2, mixed.GetProperty("partStates").GetArrayLength());
        var lastWins = Png(await Raw("render_screen", new { screenId = plainScreen, partStates = new object[]
        {
            new { nodeId = plain, state = "Pressed" }, new { nodeId = plain, role = "ClickSurface", state = "Hover" }
        } }));
        await AssertSameImage(implicitHover, lastWins);
        var legacyReset = Png(await Raw("render_screen", new { screenId = plainScreen,
            controlPartStates = new Dictionary<Guid, int> { [plain] = 1 }, partStates = new[] { new { nodeId = plain, state = "Default" } } }));
        await AssertSameImage(plainDefault, legacyReset);

        foreach (var (id, role, code) in new (Guid, string?, string)[]
        {
            (inactive, null, "PREVIEW_CONTROL_DISABLED"), (hidden, null, "PREVIEW_NODE_UNAVAILABLE"),
            (Guid.NewGuid(), null, "PREVIEW_NODE_UNAVAILABLE"), (plain, "Increment", "CONTROL_ROLE_NOT_FOUND"),
            (stepper, null, "CONTROL_ROLE_REQUIRED")
        })
        {
            var result = await Reject(plainScreen, code, new { nodeId = id, role, @event = "Hover" });
            Assert.Equal(id, result.GetProperty("diagnostics")[0].GetProperty("nodeId").GetGuid());
            foreach (var tool in new[] { "get_screen_layout", "render_screen" })
            {
                var response = await Raw(tool, new { screenId = plainScreen, partStates = new[] { new { nodeId = id, role, state = "Hover" } } });
                Assert.True(response.IsError == true, response.StructuredContent?.GetRawText());
                Assert.Equal(code, response.StructuredContent!.Value.GetProperty("code").GetString());
                Assert.Equal(id, response.StructuredContent!.Value.GetProperty("nodeId").GetGuid());
                Assert.Empty(response.Content.OfType<ImageContentBlock>());
            }
        }
        var parallel = await Task.WhenAll(Raw("render_screen", new { screenId = plainScreen, partStates = new[] { new { nodeId = plain, state = "Hover" } } }),
            Raw("render_screen", new { screenId = plainScreen, partStates = new[] { new { nodeId = plain, state = "Pressed" } } }));
        await AssertSameImage(implicitHover, Png(parallel[0]));
        Assert.Equal(new[] { 170, 51, 68, 255 }, await Pixel(Png(parallel[1]), 35, 35));
        await AssertSameImage(plainDefault, Png(await Raw("render_screen", new { screenId = plainScreen })));
        Assert.Equal("Default", Part(await Sim(plainScreen), plain, "ClickSurface").GetProperty("state").GetString());
        Assert.Equal(saved, (await Call("get_node", new { nodeId = plain })).GetRawText());
        Assert.Equal(pinned, await Revision());

        // A custom visual root uses its own variant geometry, not native Button CSS.
        var authoredScreen = await Screen(page, "Authored Button states", 440, 220);
        var authored = await Create(authoredScreen, "Button", new { x = 20, y = 20, width = 300, height = 100 });
        var authoredRoot = await Create(library, "Frame", new { layout = "Horizontal", width = 300, height = 100 });
        var authoredShape = await Create(authoredRoot, "Ellipse", new { width = 30, height = 30, backgroundColor = "#AA3344" });
        var authoredDefinition = Guid.NewGuid(); var widthParameter = Guid.NewGuid();
        var hoverVariant = Guid.NewGuid(); var combinedVariant = Guid.NewGuid();
        object Width(double value) => new { valueType = "number", value };
        object AssignmentArguments(object state, object combined) => new
        {
            nodeId = authored,
            controlTemplate = new
            {
                full = new
                {
                    assignment = new
                    {
                        definitionId = authoredDefinition,
                        contextBindings = new { },
                        stateVariants = new[]
                        {
                            new { state, variantId = hoverVariant },
                            new { state = combined, variantId = combinedVariant }
                        }
                    },
                    parameterOverrides = new { }
                },
                partTemplates = new { }
            }
        };
        var templateSchema = (await Call("get_command_schema", new { command = "set_control_template" }))
            .GetProperty("batchInputSchema");
        var templateValidator = JsonSchema.Build(templateSchema, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        Assert.True(templateValidator.EvaluateNode(JsonSerializer.SerializeToNode(AssignmentArguments(1, 5))!).IsValid);
        Assert.True(templateValidator.EvaluateNode(JsonSerializer.SerializeToNode(AssignmentArguments("Hover", "Hover, Focused"))!).IsValid);

        await Batch(
            Operation("authored", "create_component", new { componentId = authoredDefinition, rootNodeId = authoredRoot, name = "Authored button", description = "" }),
            Operation("width", "add_component_parameter", new { definitionId = authoredDefinition, parameterId = widthParameter, name = "Shape width", type = "Number", defaultValue = Width(30), nodeId = authoredShape, property = "width" }),
            Operation("hoverVariant", "add_component_variant", new { definitionId = authoredDefinition, variantId = hoverVariant, name = "Hover", kind = "Hover", baseVariantId = (Guid?)null, parameterChanges = new Dictionary<Guid, object> { [widthParameter] = Width(50) } }),
            Operation("combinedVariant", "add_component_variant", new { definitionId = authoredDefinition, variantId = combinedVariant, name = "Hover and focus", kind = "Custom", baseVariantId = (Guid?)null, parameterChanges = new Dictionary<Guid, object> { [widthParameter] = Width(70) } }),
            Operation("roles", "set_control_template_roles", new { componentId = authoredDefinition, controlTemplateRoles = new
                { controlKind = "Button", roles = new Dictionary<Guid, string> { [authoredRoot] = "ClickSurface" } } }),
            Operation("assign", "set_control_template", AssignmentArguments(1, 5)));
        // A named combination is the same wire contract as the numeric mask.
        await Batch(Operation("assignNames", "set_control_template", AssignmentArguments("Hover", "Hover, Focused")));
        pinned = await Revision();
        foreach (var (state, width) in new[] { ("Default", 30d), ("Focused", 30d), ("Hover", 50d), ("Hover, Pressed", 50d), ("Hover, Focused", 70d), ("Hover, Pressed, Focused", 70d) })
        {
            var partStates = new[] { new { nodeId = authored, state } };
            var layout = await Call("get_screen_layout", new { includeRenderNodes = true, screenId = authoredScreen, revision = pinned, partStates, limit = 100 });
            var shape = layout.GetProperty("renderNodes").EnumerateArray().Single(n => n.GetProperty("kind").GetString() == "Ellipse").GetProperty("id").GetGuid();
            var box = layout.GetProperty("boxes").EnumerateArray().Single(b => b.GetProperty("objectId").GetGuid() == shape);
            Assert.Equal(width, box.GetProperty("bounds").GetProperty("width").GetDouble());
            var rendered = Png(await Raw("render_screen", new { screenId = authoredScreen, revision = pinned, partStates }));
            await AssertSameImage(rendered, Png(await Raw("simulate_preview", new { screenId = authoredScreen, revision = pinned, includeImage = true, events = new[] { Visual(authored, "SetState", state) } })));
        }
        Assert.Equal(pinned, await Revision());

        // All three toggle kinds use the same ordinary component template mechanism.
        var toggleScreen = await Screen(page, "Basic toggle templates", 440, 300);
        foreach (var (kind, decorative, y) in new[] { ("Checkbox", "CheckMark", 20), ("RadioButton", "SelectionMark", 100), ("Switch", "Thumb", 180) })
        {
            var owner = await Create(toggleScreen, kind, new { x = 20, y, width = 180, height = 60, text = "Toggle" });
            var other = await Create(toggleScreen, kind, new { x = 220, y, width = 180, height = 60, text = "Independent" });
            var toggleRoot = await Create(library, "Frame", new { width = 180, height = 60, layout = "Horizontal", backgroundColor = "#EEEEEE" });
            var mark = await Create(toggleRoot, "Ellipse", new { width = 20, height = 20, backgroundColor = "#2255AA" });
            var partRoot = await Create(library, "Frame", new { width = 20, height = 20, backgroundColor = "#AA5522" });
            var def = Guid.NewGuid(); var replacement = Guid.NewGuid(); var size = Guid.NewGuid(); var selectedVariant = Guid.NewGuid();
            var assigned = new
            {
                full = new { assignment = new { definitionId = def, contextBindings = new { },
                    stateVariants = new[] { new { state = "Selected", variantId = selectedVariant } } }, parameterOverrides = new { } },
                partTemplates = new { }
            };
            await Batch(
                Operation("copy", "create_default_control_template", new { nodeId = other, componentId = Guid.NewGuid() }),
                Operation("full", "create_component", new { componentId = def, rootNodeId = toggleRoot, name = kind + " custom", description = "" }),
                Operation("markSize", "add_component_parameter", new { definitionId = def, parameterId = size, name = "Mark width", type = "Number", defaultValue = Width(20), nodeId = mark, property = "width" }),
                Operation("selectedVariant", "add_component_variant", new { definitionId = def, variantId = selectedVariant, name = "Selected", kind = "Selected", baseVariantId = (Guid?)null, parameterChanges = new Dictionary<Guid, object> { [size] = Width(40) } }),
                Operation("roles", "set_control_template_roles", new { componentId = def, controlTemplateRoles = new
                    { controlKind = kind, roles = new Dictionary<Guid, string> { [toggleRoot] = "ClickSurface", [mark] = decorative } } }),
                Operation("replacement", "create_component", new { componentId = replacement, rootNodeId = partRoot, name = kind + " mark", description = "" }),
                Operation("replacementRoles", "set_control_template_roles", new { componentId = replacement, controlTemplateRoles = new
                    { controlKind = kind, roles = new Dictionary<Guid, string> { [partRoot] = decorative } } }),
                Operation("assign", "set_control_template", new { nodeId = owner, controlTemplate = assigned }));
            pinned = await Revision();
            var defaultImage = Png(await Raw("render_screen", new { screenId = toggleScreen, revision = pinned }));
            var hovered = await Sim(toggleScreen, new { nodeId = owner, @event = "Hover" });
            Assert.Equal("Hover", Part(hovered, owner, "ClickSurface").GetProperty("state").GetString());
            var changed = await Sim(toggleScreen, Role(owner, "ClickSurface"));
            Assert.True(Part(changed, owner, "ClickSurface").GetProperty("checked").GetBoolean());
            Assert.False(Part(changed, other, "ClickSurface").GetProperty("checked").GetBoolean());
            Assert.Equal("true", Value(changed, owner));
            var selectedImage = Png(await Raw("simulate_preview", new { screenId = toggleScreen, revision = pinned,
                includeImage = true, events = new[] { Role(owner, "ClickSurface") } }));
            Assert.False(defaultImage.SequenceEqual(selectedImage));
            await Reject(toggleScreen, "CONTROL_ROLE_NOT_FOUND", Role(owner, decorative, "Hover"));
            Assert.Equal(pinned, await Revision());
            await Batch(Operation("replace", "set_control_template", new { nodeId = owner, controlTemplate = new
            {
                assigned.full,
                partTemplates = new Dictionary<string, object> { [decorative] = Use(replacement) }
            } }));
            var replacementLayout = await Call("get_screen_layout", new { includeRenderNodes = true, screenId = toggleScreen, revision = await Revision(), limit = 100 });
            Assert.Contains(replacementLayout.GetProperty("renderNodes").EnumerateArray(),
                n => n.GetProperty("kind").GetString() == "Frame");
            Assert.True(Part(await Sim(toggleScreen, Role(owner, "ClickSurface")), owner, "ClickSurface").GetProperty("checked").GetBoolean());
        }

        // TextInput keeps the secret on the functional owner. The visual
        // editor is a leaf of an ordinary component; ClearButton is independent.
        var textScreen = await Screen(page, "TextInput templates", 440, 220);
        var passwordOwner = await Create(textScreen, "TextInput", new { x = 20, y = 20, width = 300, height = 50, inputType = "Password" });
        var inputRoot = await Create(library, "Frame", new { width = 300, height = 50, layout = "Horizontal", gap = 4 });
        var inputEditor = await Create(inputRoot, "TextInput", new { widthMode = "Fill", heightMode = "Fill" });
        var clearButton = await Create(inputRoot, "Ellipse", new { width = 40, height = 40 });
        var inputDefinition = Guid.NewGuid();
        await Batch(
            Operation("input", "create_component", new { componentId = inputDefinition, rootNodeId = inputRoot, name = "Custom password editor", description = "" }),
            Operation("inputRoles", "set_control_template_roles", new { componentId = inputDefinition, controlTemplateRoles = new
                { controlKind = "TextInput", roles = new Dictionary<Guid, string> { [inputEditor] = "InputEditor", [clearButton] = "ClearButton" } } }),
            Operation("assignInput", "set_control_template", new { nodeId = passwordOwner, controlTemplate = new { full = Use(inputDefinition), partTemplates = new { } } }));
        const string privateValue = "mcp-temporary-password-721";
        var typedPassword = await Sim(textScreen, Role(passwordOwner, "InputEditor", "Change", privateValue));
        Assert.Equal("Completed", typedPassword.GetProperty("simulationStatus").GetString());
        Assert.True(Part(typedPassword, passwordOwner, "InputEditor").GetProperty("hasValue").GetBoolean());
        Assert.DoesNotContain(privateValue, typedPassword.GetRawText());
        var cleared = await Sim(textScreen, Role(passwordOwner, "InputEditor", "Change", privateValue), Role(passwordOwner, "ClearButton"));
        Assert.False(Part(cleared, passwordOwner, "InputEditor").GetProperty("hasValue").GetBoolean());

        // Issue #105: implicit ComboBox templates, including an authored Change scenario.
        var comboScreen = await Screen(page, "ComboBox clear", 440, 220);
        foreach (var allowCustom in new[] { false, true })
        {
            var combo = await Create(comboScreen, "ComboBox", new
            {
                x = 20, y = allowCustom ? 80 : 20, width = 300, height = 40,
                options = "mal=Málaga\nmad=Madrid", value = "", placeholder = "Search cities", allowCustom
            });
            var emptyCombo = await Sim(comboScreen);
            Assert.False(Part(emptyCombo, combo, "ClearButton").GetProperty("enabled").GetBoolean());
            Assert.DoesNotContain(Part(emptyCombo, combo, "ClearButton").GetProperty("availableActions").EnumerateArray(),
                action => action.GetString() == "Click");
            await Reject(comboScreen, "PREVIEW_CONTROL_DISABLED", Role(combo, "ClearButton"));

            var committed = await Sim(comboScreen, Role(combo, "InputEditor"), new { nodeId = combo, @event = "Click", role = "OptionItem", partKey = "mal" });
            Assert.Equal("mal", Value(committed, combo));
            Assert.True(Part(committed, combo, "ClearButton").GetProperty("enabled").GetBoolean());
            var selectedCleared = await Sim(comboScreen, Role(combo, "InputEditor"),
                new { nodeId = combo, @event = "Click", role = "OptionItem", partKey = "mal" }, Role(combo, "ClearButton"));
            Assert.Equal("Completed", selectedCleared.GetProperty("simulationStatus").GetString());
            Assert.Equal("", Value(selectedCleared, combo));
            Assert.Equal("", Part(selectedCleared, combo, "InputEditor").GetProperty("label").GetString());
            Assert.Empty(selectedCleared.GetProperty("overlayInstances").EnumerateArray());
            Assert.False(Part(selectedCleared, combo, "ClearButton").GetProperty("enabled").GetBoolean());

            var typed = await Sim(comboScreen, Role(combo, "InputEditor", "Change", "M"));
            Assert.Equal("", Value(typed, combo));
            Assert.True(Part(typed, combo, "ClearButton").GetProperty("enabled").GetBoolean());
            Assert.Contains(Part(typed, combo, "ClearButton").GetProperty("availableActions").EnumerateArray(),
                action => action.GetString() == "Click");

            var changeScenario = await Call("create_scenario", new { screenId = comboScreen, nodeId = combo, @event = "Change",
                actions = new[] { new { type = "navigate", screenId = scenarioTarget } } });
            var queryCleared = await Sim(comboScreen, Role(combo, "InputEditor", "Change", "M"), Role(combo, "ClearButton"));
            Assert.Equal("Completed", queryCleared.GetProperty("simulationStatus").GetString());
            Assert.Equal("", Value(queryCleared, combo));
            var editor = Part(queryCleared, combo, "InputEditor");
            Assert.Equal("", editor.GetProperty("value").GetString());
            Assert.Equal("", editor.GetProperty("label").GetString());
            Assert.Empty(queryCleared.GetProperty("overlayInstances").EnumerateArray());
            Assert.False(Part(queryCleared, combo, "ClearButton").GetProperty("enabled").GetBoolean());
            Assert.Empty(queryCleared.GetProperty("steps")[1].GetProperty("executedActions").EnumerateArray());
            Assert.Equal(comboScreen, queryCleared.GetProperty("activeScreenId").GetGuid());
            await Call("delete_scenario", new { scenarioId = changeScenario.GetProperty("scenarioId").GetGuid(), expectedRevision = await Revision() });
            
            var selectedCombo = await Create(comboScreen, "ComboBox", new
            {
                x = 20, y = allowCustom ? 160 : 120, width = 300, height = 40,
                options = "mal=Málaga\nmad=Madrid", value = "mal", allowCustom
            });
            var selectedChange = await Call("create_scenario", new { screenId = comboScreen, nodeId = selectedCombo, @event = "Change",
                actions = new[] { new { type = "navigate", screenId = scenarioTarget } } });
            var changedSelection = await Sim(comboScreen, Role(selectedCombo, "ClearButton"));
            Assert.Equal("Completed", changedSelection.GetProperty("simulationStatus").GetString());
            Assert.Single(changedSelection.GetProperty("steps")[0].GetProperty("executedActions").EnumerateArray());
            Assert.Equal(scenarioTarget, changedSelection.GetProperty("activeScreenId").GetGuid());
            await Call("delete_scenario", new { scenarioId = selectedChange.GetProperty("scenarioId").GetGuid(), expectedRevision = await Revision() });
        }
        var disabledCombo = await Create(comboScreen, "ComboBox", new
        {
            x = 340, y = 20, width = 90, height = 40, options = "mal=Málaga", value = "mal", enabled = false
        });
        var disabledClear = await Reject(comboScreen, "PREVIEW_CONTROL_DISABLED", Role(disabledCombo, "ClearButton"));
        Assert.Equal("mal", Value(disabledClear, disabledCombo));
        Assert.False(Part(disabledClear, disabledCombo, "ClearButton").GetProperty("enabled").GetBoolean());

        var rangeScreen = await Screen(page, "Range templates", 440, 220);
        var sliderOwner = await Create(rangeScreen, "Slider", new { x = 20, y = 20, width = 240, height = 50, minimum = 0, maximum = 10, step = 0.5, value = 0 });
        var progressOwner = await Create(rangeScreen, "ProgressBar", new { x = 20, y = 90, width = 240, height = 16, minimum = 0, maximum = 100, value = 0 });
        var sliderRoot = await Create(library, "Frame", new { width = 240, height = 50, layout = "Free" });
        var rangeTrack = await Create(sliderRoot, "Frame", new { x = 20, y = 20, width = 200, height = 8, backgroundColor = "#B8C2D0" });
        var rangeFill = await Create(sliderRoot, "Frame", new { x = 20, y = 20, width = 10, height = 8, backgroundColor = "#2255AA" });
        var rangeThumb = await Create(sliderRoot, "Ellipse", new { x = 20, y = 14, width = 20, height = 20, backgroundColor = "#2255AA" });
        var sliderDefinition = Guid.NewGuid();
        await Batch(
            Operation("slider", "create_component", new { componentId = sliderDefinition, rootNodeId = sliderRoot, name = "Custom slider", description = "" }),
            Operation("rangeRoles", "set_control_template_roles", new { componentId = sliderDefinition, controlTemplateRoles = new
            {
                controlKind = "Slider", roles = new Dictionary<Guid, string> { [sliderRoot] = "SliderSurface", [rangeTrack] = "Track", [rangeFill] = "FilledTrack", [rangeThumb] = "Thumb" },
                geometryBindings = new[] {
                    new { contextField = "NormalizedValue", targetNodeId = rangeFill, referenceNodeId = rangeTrack, operation = "Fill", axis = "Horizontal" },
                    new { contextField = "NormalizedValue", targetNodeId = rangeThumb, referenceNodeId = rangeTrack, operation = "Position", axis = "Horizontal" }
                }
            } }),
            Operation("rangeAssign", "set_control_template", new { nodeId = sliderOwner, controlTemplate = new { full = Use(sliderDefinition), partTemplates = new { } } }));
        pinned = await Revision();
        var rangeBefore = Png(await Raw("render_screen", new { screenId = rangeScreen, revision = pinned }));
        var rangeChanged = await Sim(rangeScreen, Role(sliderOwner, "SliderSurface", "Change", "7.5"));
        Assert.Equal("7.5", Value(rangeChanged, sliderOwner));
        Assert.Equal(0.75, Part(rangeChanged, sliderOwner, "SliderSurface").GetProperty("normalizedValue").GetDouble(), 6);
        Assert.DoesNotContain(rangeChanged.GetProperty("functionalParts").EnumerateArray(), p => p.GetProperty("nodeId").GetGuid() == progressOwner);
        var rangeAfter = Png(await Raw("simulate_preview", new { screenId = rangeScreen, revision = pinned, includeImage = true,
            events = new[] { Role(sliderOwner, "SliderSurface", "Change", "7.5") } }));
        Assert.False(rangeBefore.SequenceEqual(rangeAfter));
        await Reject(rangeScreen, "UNSUPPORTED_PREVIEW_ACTION", new { nodeId = progressOwner, @event = "Click" });
        Assert.Equal(pinned, await Revision());

        // The MCP catalog has no insert-component-instance operation. Use the existing
        // document command for fixture creation; all occurrence queries and states use MCP.
        var occurrencesScreen = await Screen(page, "Component occurrences", 440, 220);
        var reusableRoot = await Create(library, "Frame", new { width = 180, height = 70 });
        var sourceButton = await Create(reusableRoot, "Button", new { width = 150, height = 40 });
        var sourceInput = await Create(reusableRoot, "TextInput", new { width = 140, height = 30 });
        var reusableDefinition = Guid.NewGuid();
        var clickPoint = Guid.NewGuid();
        var changePoint = Guid.NewGuid();
        await Batch(Operation("reusable", "create_component", new { componentId = reusableDefinition, rootNodeId = reusableRoot, name = "Reusable button container", description = "" }),
            Operation("click", "edit_component_contract", new { definitionId = reusableDefinition, action = "set-interaction-point", targetId = clickPoint, nodeId = sourceButton, name = "Choose", interactionEvent = "Click" }),
            Operation("change", "edit_component_contract", new { definitionId = reusableDefinition, action = "set-interaction-point", targetId = changePoint, nodeId = sourceInput, name = "Edit", interactionEvent = "Change" }));
        for (var position = 0; position < 2; position++)
        {
            using var inserted = await user.PostAsJsonAsync($"/api/v1/documents/{doc}/commands/insert-component-instance",
                new { commandId = Guid.NewGuid(), nodeId = Guid.NewGuid(), definitionId = reusableDefinition, parentId = occurrencesScreen, position });
            Assert.True(inserted.IsSuccessStatusCode, await inserted.Content.ReadAsStringAsync());
        }
        pinned = await Revision();
        var discoveredParts = await Call("simulate_preview", new { screenId = occurrencesScreen, events = Array.Empty<object>(), responseMode = "Inspection", includeFunctionalParts = true });
        var inputs = discoveredParts.GetProperty("functionalParts").EnumerateArray()
            .Where(p => p.GetProperty("role").GetString() == "InputEditor").Select(p => p.GetProperty("nodeId").GetGuid()).ToArray();
        Assert.Equal(2, inputs.Length);
        Assert.DoesNotContain(sourceInput, inputs);
        var occurrences = discoveredParts.GetProperty("functionalParts").EnumerateArray()
            .Where(p => p.GetProperty("role").GetString() == "ClickSurface").Select(p => p.GetProperty("nodeId").GetGuid()).ToArray();
        Assert.Equal(2, occurrences.Length);
        Assert.DoesNotContain(sourceButton, occurrences);
        Assert.NotEqual(occurrences[0], occurrences[1]);
        var occurrenceSessionId = discoveredParts.GetProperty("sessionId").GetGuid();
        var exercised = await Call("simulate_preview", new { screenId = occurrencesScreen,
            sessionId = occurrenceSessionId, sessionVersion = discoveredParts.GetProperty("sessionVersion").GetInt64(),
            operationId = Guid.NewGuid(), effectiveNodeIds = inputs,
            events = new[] { Role(occurrences[0], "ClickSurface"), Role(occurrences[1], "ClickSurface"),
                Role(inputs[0], "InputEditor", "Change", "first"), Role(inputs[1], "InputEditor", "Change", "second") } });
        Assert.Equal("Completed", exercised.GetProperty("simulationStatus").GetString());
        string? EffectiveValue(JsonElement response, Guid id) => response.GetProperty("effectiveProperties").EnumerateArray()
            .Single(item => item.GetProperty("occurrenceId").GetGuid() == id).GetProperty("value").GetString();
        Assert.Equal("first", EffectiveValue(exercised, inputs[0]));
        Assert.Equal("second", EffectiveValue(exercised, inputs[1]));
        // Playground starts intentionally do not evict existing Preview sessions.
        await Call("manage_preview_session", new { sessionId = occurrenceSessionId, operation = "Close" });
        var start = await Call("start_component_playground", new { componentId = reusableDefinition, revision = pinned });
        var playgroundSession = start.GetProperty("sessionId").GetGuid();
        var playgroundScreen = start.GetProperty("screenId").GetGuid();
        var points = start.GetProperty("interactionPoints").EnumerateArray().ToArray();
        Assert.Equal(2, points.Length);
        var click = points.Single(point => point.GetProperty("interactionPointId").GetGuid() == clickPoint);
        var change = points.Single(point => point.GetProperty("interactionPointId").GetGuid() == changePoint);
        Assert.Equal(sourceButton, click.GetProperty("sourceNodeId").GetGuid());
        Assert.Equal(sourceInput, change.GetProperty("sourceNodeId").GetGuid());
        Assert.True(click.GetProperty("available").GetBoolean());
        Assert.True(change.GetProperty("available").GetBoolean());
        Assert.False(click.GetProperty("externalReactions").GetBoolean());
        var playgroundRun = await Call("simulate_preview", new { screenId = playgroundScreen, sessionId = playgroundSession,
            sessionVersion = start.GetProperty("sessionVersion").GetInt64(), operationId = Guid.NewGuid(), includeBehaviorTrace = true,
            effectiveNodeIds = new[] { change.GetProperty("occurrenceId").GetGuid() },
            events = new[] { Role(click.GetProperty("occurrenceId").GetGuid(), "ClickSurface"),
                Role(change.GetProperty("occurrenceId").GetGuid(), "InputEditor", "Change", "isolated") } });
        Assert.Equal("Completed", playgroundRun.GetProperty("simulationStatus").GetString());
        Assert.Equal("isolated", EffectiveValue(playgroundRun, change.GetProperty("occurrenceId").GetGuid()));
        await Call("manage_preview_session", new { sessionId = playgroundSession, operation = "Close" });
        var occurrenceStates = await Sim(occurrencesScreen, Visual(occurrences[0], "Hover"));
        Assert.Equal("Hover", Part(occurrenceStates, occurrences[0], "ClickSurface").GetProperty("state").GetString());
        Assert.Equal("Default", Part(occurrenceStates, occurrences[1], "ClickSurface").GetProperty("state").GetString());
        Assert.Equal("Default", Part(await Sim(occurrencesScreen), occurrences[0], "ClickSurface").GetProperty("state").GetString());
        Assert.Equal(pinned, await Revision());
    }
}
