using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpPreviewResultConsistencyTests
{
    [Fact]
    public async Task CommittedEventsSurviveUnavailableInspectionAndResponseBudget()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-fv712-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "FV-712" })).EnsureSuccessStatusCode();
        using var grant = await user.PostAsync($"/api/v1/documents/{documentId}/mcp-access", null);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));

        async Task<JsonElement> Call(string name, object? args = null, bool error = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            if (name == "simulate_preview") values.TryAdd("responseMode", "Full");
            var result = await mcp.CallToolAsync(name, values);
            Assert.True((result.IsError == true) == error, name + ": " + result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        async Task<Guid> Node(Guid parentId, string kind, object properties) =>
            (await Call("create_node", new { parentId, kind, properties })).GetProperty("nodeId").GetGuid();
        async Task<Guid> Screen(Guid pageId, string name, int width = 800, int height = 600) =>
            (await Call("create_screen", new { pageId, name, width, height })).GetProperty("screenId").GetGuid();
        async Task Scenario(Guid screenId, Guid nodeId, params object[] actions) =>
            _ = await Call("create_scenario", new { screenId, nodeId, @event = "Click", actions });
        static object Binding(string name, string expectedType) =>
            new { path = new[] { new { type = "property", name } }, operation = "Value", expectedType };
        static object Click(Guid nodeId) => new { nodeId, @event = "Click" };
        static Guid Id(JsonElement state) => state.GetProperty("sessionId").GetGuid();
        static long Version(JsonElement state) => state.GetProperty("sessionVersion").GetInt64();
        static void Diagnostic(JsonElement state, string code) => Assert.Contains(
            state.GetProperty("inspectionDiagnostics").EnumerateArray(), diagnostic => diagnostic.GetProperty("code").GetString() == code);

        var pageId = (await Call("create_page", new { name = "FV-712" })).GetProperty("pageId").GetGuid();
        var main = await Screen(pageId, "Source");
        var target = await Screen(pageId, "Destination");
        var overlay = await Screen(pageId, "Overlay", 240, 160);
        var large = await Screen(pageId, "Large");
        var navigate = await Node(main, "Button", new { text = "Navigate" });
        var open = await Node(main, "Button", new { text = "Overlay", y = 40 });
        var reset = await Node(main, "Button", new { text = "Reset", y = 80 });
        var disabled = await Node(main, "Button", new { text = "Disabled", enabled = false, y = 120 });
        var hide = await Node(main, "Button", new { text = "Hide", y = 160 });
        var hidden = await Node(main, "Text", new { text = "Visible", y = 200 });
        var collapse = await Node(main, "Button", new { text = "Collapse", y = 240 });
        var largeButton = await Node(main, "Button", new { text = "Large", y = 280 });
        var overlayText = await Node(overlay, "Text", new { text = "Overlay content" });
        var input = await Node(main, "TextInput", new { value = "Initial draft", x = 20, y = 340 });
        var password = await Node(main, "TextInput", new { value = "do-not-disclose-123", inputType = "Password", x = 20, y = 400 });
        var repeater = await Node(main, "Frame", new { x = 200, width = 400, height = 400, layout = "Vertical" });
        var template = await Node(repeater, "Text", new { text = "Item" });
        var empty = await Node(repeater, "Text", new { text = "Empty" });
        var header = await Node(repeater, "Text", new { text = "Group" });
        var dataset = (await Call("create_dataset", new { name = "Rows",
            fixtureJson = """{"rows":[{"id":"a","title":"Alpha","group":"A","active":false},{"id":"b","title":"Beta","group":"B","active":true}]}""" }))
            .GetProperty("datasetId").GetGuid();
        await Call("set_repeater", new { nodeId = repeater, expectedRevision = await Revision(), repeater = new
        {
            datasetId = dataset, items = Binding("rows", "Array"), templateNodeId = template, emptyViewNodeId = empty,
            groupHeaderTemplateNodeId = header,
            bindings = new[] { new { nodeId = template, property = "text", binding = Binding("title", "String") } },
            itemKey = "id", view = new { groupBy = Binding("group", "String"), pageSize = 1 }
        } });
        var variableId = Guid.NewGuid();
        await Call("create_variable", new { expectedRevision = await Revision(), variable = new { id = variableId, name = "show", type = "Boolean",
            initialValue = new { type = "Boolean", boolean = true } } });
        await Call("set_property_binding", new { expectedRevision = await Revision(), nodeId = hidden, property = "visible", expression = new { type = "variable", variableId } });
        await Scenario(main, navigate, new { type = "navigate", screenId = target });
        await Scenario(main, open, new { type = "openOverlay", screenId = overlay, configuration = new { modal = false, dismissOnEscape = true } });
        await Scenario(main, reset, new { type = "resetPreview" });
        await Scenario(main, hide, new { type = "setVariable", variableId,
            expression = new { type = "literal", value = new { type = "Boolean", boolean = false } } });
        await Scenario(main, collapse, new { type = "collectionAction", repeaterId = repeater, operation = "CollapseGroup",
            expression = new { type = "literal", value = new { type = "String", @string = "s:A" } } });
        await Scenario(main, largeButton, new { type = "navigate", screenId = large });
        // Default MCP JSON escapes non-ASCII text. These 16 valid text properties
        // exceed the actual response budget when explicitly inspected together.
        var largeNodes = new List<Guid>();
        for (var i = 0; i < 16; i++)
            largeNodes.Add(await Node(large, "Text", new { text = new string('\u00e9', 3800), y = i * 20 }));
        var revision = await Revision();

        async Task<JsonElement> Start() => await Call("simulate_preview", new { screenId = main, datasetId = dataset,
            collectionRepeaterId = repeater, collectionItemKey = "s:a", effectiveNodeIds = new[] { hidden }, events = Array.Empty<object>() });

        async Task CheckState(JsonElement result)
        {
            var inspect = await Call("manage_preview_session", new { sessionId = Id(result) });
            Assert.Equal(Version(result), Version(inspect));
            Assert.Equal(result.GetProperty("activeScreenId").GetGuid(), inspect.GetProperty("activeScreenId").GetGuid());
            Assert.Equal(result.GetProperty("historyDepth").GetInt32(), inspect.GetProperty("historyDepth").GetInt32());
            Assert.Equal(result.GetProperty("overlayCount").GetInt32(), inspect.GetProperty("overlayCount").GetInt32());
            Assert.Equal(revision, await Revision());
        }

        Dictionary<string, object?> Args(JsonElement start, object[] events, object? inspection = null)
        {
            var args = new Dictionary<string, object?>
            {
                ["screenId"] = main, ["sessionId"] = Id(start), ["sessionVersion"] = Version(start),
                ["operationId"] = Guid.NewGuid(), ["events"] = events
            };
            if (inspection is not null)
                foreach (var property in JsonSerializer.SerializeToElement(inspection).EnumerateObject())
                    args.Add(property.Name, property.Value);
            return args;
        }

        async Task<JsonElement> Apply(JsonElement start, object[] events, object? inspection = null,
            string status = "Completed", int completed = 1, bool retry = false)
        {
            var args = Args(start, events, inspection);
            var result = await Call("simulate_preview", args);
            Assert.Equal(status, result.GetProperty("simulationStatus").GetString());
            Assert.Equal(completed, result.GetProperty("completedEventCount").GetInt32());
            Assert.Equal(events.Length, result.GetProperty("requestedEventCount").GetInt32());
            Assert.Equal(Version(start) + (completed == 0 ? 0 : 1), Version(result));
            await CheckState(result);
            if (retry)
            {
                var repeated = await Call("simulate_preview", args);
                Assert.Equal(result.GetProperty("simulationStatus").GetString(), repeated.GetProperty("simulationStatus").GetString());
                Assert.Equal(Version(result), Version(repeated));
                Assert.Equal(result.GetProperty("steps").GetRawText(), repeated.GetProperty("steps").GetRawText());
                await CheckState(repeated);
            }
            return result;
        }

        // T01/T02: real collection exists on source; navigation removes it.
        var start = await Start();
        Assert.NotEmpty(start.GetProperty("collection").GetProperty("items").EnumerateArray());
        Assert.Single(start.GetProperty("effectiveProperties").EnumerateArray());
        var navigated = await Apply(start, [Click(navigate)], new { collectionRepeaterId = repeater, effectiveNodeIds = new[] { hidden } }, retry: true);
        Assert.Equal(target, navigated.GetProperty("activeScreenId").GetGuid());
        Diagnostic(navigated, "PREVIEW_COLLECTION_NOT_FOUND");
        Diagnostic(navigated, "PREVIEW_NODE_UNAVAILABLE");
        Assert.Empty(navigated.GetProperty("diagnostics").EnumerateArray());

        // T12: a new operation must still obey optimistic concurrency.
        var stale = await Call("simulate_preview", Args(start, [Click(navigate)]), error: true);
        Assert.Equal("PREVIEW_VERSION_CONFLICT", stale.GetProperty("code").GetString());
        await CheckState(navigated);

        // T03: close the selected runtime surface by explicit close, Escape or Reset.
        foreach (var closeEvent in new[] { "CloseOverlay", "Escape", "Reset" })
        {
            var opened = await Apply(await Start(), [Click(open)]);
            var surface = opened.GetProperty("overlayInstances")[0].GetProperty("id").GetGuid();
            var closing = closeEvent == "Reset" ? Click(reset) :
                new { nodeId = closeEvent == "Escape" ? Guid.Empty : surface, @event = closeEvent };
            var closed = await Apply(opened, [closing], new { previewSurfaceId = surface, effectiveNodeIds = new[] { overlayText } }, retry: true);
            Assert.Equal(0, closed.GetProperty("overlayCount").GetInt32());
            Diagnostic(closed, "INVALID_OVERLAY_INSTANCE");
        }

        // T04/T05: changing search, filter or page removes the requested record.
        foreach (var view in new object[]
        {
            new { searchText = "Beta", searchFields = new[] { Binding("title", "String") }, groupBy = Binding("group", "String"), pageSize = 1 },
            new { filter = new { type = "itemValue", binding = Binding("active", "Boolean") }, groupBy = Binding("group", "String"), pageSize = 1 },
            new { groupBy = Binding("group", "String"), pageSize = 1, pageIndex = 1 }
        })
        {
            var before = await Start();
            var changed = await Apply(before, [new { nodeId = repeater, @event = "SetCollectionView", value = JsonSerializer.Serialize(view) }],
                new { collectionRepeaterId = repeater, collectionItemKey = "s:a" }, retry: true);
            Diagnostic(changed, "PREVIEW_COLLECTION_ITEM_NOT_FOUND");
            Assert.Empty(changed.GetProperty("collection").GetProperty("items").EnumerateArray());
        }

        // T06/T07: group collapse and visibility binding.
        var collapsed = await Apply(await Start(), [Click(collapse)], new { collectionRepeaterId = repeater, collectionItemKey = "s:a" });
        Diagnostic(collapsed, "PREVIEW_COLLECTION_ITEM_NOT_FOUND");
        var hiddenResult = await Apply(await Start(), [Click(hide)], new { effectiveNodeIds = new[] { hidden } });
        Assert.False(Assert.Single(hiddenResult.GetProperty("effectiveProperties").EnumerateArray()).GetProperty("visible").GetBoolean());

        // T08: no partial silent truncation, no repeat of the navigation.
        var oversized = await Apply(await Start(), [Click(largeButton)], new { effectiveNodeIds = largeNodes }, retry: true);
        Assert.Equal(large, oversized.GetProperty("activeScreenId").GetGuid());
        Assert.Equal("Unavailable", oversized.GetProperty("inspectionStatus").GetString());
        Diagnostic(oversized, "RESULT_TOO_LARGE");
        Assert.False(oversized.TryGetProperty("effectiveProperties", out _));
        Assert.Empty(oversized.GetProperty("suggestedArguments").GetProperty("events").EnumerateArray());
        var smaller = await Call("simulate_preview", new { screenId = main, sessionId = Id(oversized),
            sessionVersion = Version(oversized), events = Array.Empty<object>(), effectiveNodeIds = new[] { largeNodes[0] } });
        Assert.Single(smaller.GetProperty("effectiveProperties").EnumerateArray());
        Assert.Equal(Version(oversized), Version(smaller));
        await CheckState(smaller);

        // Default response must not materialize full state, and explicit inspection
        // exposes effective initial values without disclosing passwords.
        var defaultResult = await mcp.CallToolAsync("simulate_preview", new Dictionary<string, object?>
        {
            ["screenId"] = main, ["events"] = Array.Empty<object>()
        });
        Assert.False(defaultResult.IsError == true);
        var compact = defaultResult.StructuredContent!.Value;
        var inspected = await Call("simulate_preview", new { screenId = main, sessionId = Id(compact), sessionVersion = Version(compact),
            events = Array.Empty<object>(), responseMode = "Inspection", effectiveNodeIds = new[] { input, password }, includeFunctionalParts = false });
        var properties = inspected.GetProperty("effectiveProperties").EnumerateArray().ToArray();
        Assert.Equal("Initial draft", properties.Single(p => p.GetProperty("occurrenceId").GetGuid() == input).GetProperty("value").GetString());
        Assert.False(properties.Single(p => p.GetProperty("occurrenceId").GetGuid() == password).TryGetProperty("value", out _));
        Assert.DoesNotContain("do-not-disclose-123", inspected.GetRawText());
        Assert.False(inspected.TryGetProperty("functionalParts", out _));
        Assert.False(inspected.TryGetProperty("variables", out _));
        var restRoute = $"/api/v1/documents/{documentId}/preview/sessions";
        using var restOpened = await user.PostAsJsonAsync(restRoute, new { revision = await Revision(),
            selection = new { screenId = main, theme = 0, viewport = new { width = 800, height = 600 } } });
        restOpened.EnsureSuccessStatusCode();
        var restSnapshot = await restOpened.Content.ReadFromJsonAsync<JsonElement>();
        var restSessionId = restSnapshot.GetProperty("sessionId").GetGuid();
        var restPassword = await user.GetFromJsonAsync<JsonElement>($"{restRoute}/{restSessionId}/behavior?version=0&occurrenceId={password:D}");
        Assert.False(restPassword.GetProperty("effectiveNode").GetProperty("effectiveProperties").TryGetProperty("value", out _));
        Assert.DoesNotContain("do-not-disclose-123", restPassword.GetRawText());
        (await user.DeleteAsync($"{restRoute}/{restSessionId}")).EnsureSuccessStatusCode();
        var recordSession = await Start();
        var record = await Call("discover_preview_collections", new { sessionId = Id(recordSession), sessionVersion = Version(recordSession), repeaterId = repeater, itemKey = "s:a" });
        Assert.Contains(record.GetProperty("inspection").GetProperty("controls").EnumerateArray(),
            control => control.TryGetProperty("text", out var text) && text.GetString() == "Alpha");
        Assert.False(record.GetProperty("inspection").GetProperty("variables").TryGetProperty(variableId.ToString(), out _));
        var invalidPage = await Call("discover_preview_collections", new { sessionId = Id(recordSession), sessionVersion = Version(recordSession), functionalPartLimit = 65 }, error: true);
        Assert.Equal("functionalPartLimit", invalidPage.GetProperty("propertyPath").GetString());
        Assert.Equal(64, invalidPage.GetProperty("expected").GetProperty("maximum").GetInt32());

        // Summary has no expanded state, while Changes is the net difference and retry-safe.
        Assert.False(compact.TryGetProperty("functionalParts", out _));
        Assert.False(compact.TryGetProperty("variables", out _));
        Assert.False(compact.TryGetProperty("overlaySurfaces", out _));
        var changeArgs = Args(compact, [Click(open)], new { responseMode = "Changes" });
        var openedDelta = await Call("simulate_preview", changeArgs);
        Assert.Equal(Version(compact), openedDelta.GetProperty("previousSessionVersion").GetInt64());
        Assert.Contains(openedDelta.GetProperty("changes").EnumerateArray(),
            change => change.GetProperty("kind").GetString() == "OverlayOpened");
        var repeatedDelta = await Call("simulate_preview", changeArgs);
        Assert.Equal(openedDelta.GetProperty("changes").GetRawText(), repeatedDelta.GetProperty("changes").GetRawText());
        Assert.Equal(Version(openedDelta), Version(repeatedDelta));
        await CheckState(openedDelta);
        var noChange = await Call("simulate_preview", new { screenId = main, sessionId = Id(openedDelta),
            sessionVersion = Version(openedDelta), events = Array.Empty<object>(), responseMode = "Changes" });
        Assert.Empty(noChange.GetProperty("changes").EnumerateArray());

        // T10/T11: a rejected first event does not advance; a completed prefix does.
        var rejected = await Apply(await Start(), [Click(disabled)], status: "Rejected", completed: 0, retry: true);
        Assert.NotEmpty(rejected.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal(main, rejected.GetProperty("activeScreenId").GetGuid());
        var partial = await Apply(await Start(), [Click(navigate), Click(disabled)],
            new { collectionRepeaterId = repeater }, status: "Rejected", completed: 1, retry: true);
        Assert.Equal(target, partial.GetProperty("activeScreenId").GetGuid());
        Assert.Equal("Completed", partial.GetProperty("steps")[0].GetProperty("status").GetString());
        Assert.Equal("Rejected", partial.GetProperty("steps")[1].GetProperty("status").GetString());
        Diagnostic(partial, "PREVIEW_COLLECTION_NOT_FOUND");

        // A processed rejection is a simulation receipt, not an HTTP error.
        // Compare both channels using the same ordered interactions; the third
        // event must not execute even when the first event committed.
        var prefixEvents = new[] { Click(open), Click(disabled), Click(navigate) };
        var mcpPrefix = await Apply(await Start(), prefixEvents, status: "Rejected", completed: 1, retry: true);
        Assert.Equal(main, mcpPrefix.GetProperty("activeScreenId").GetGuid());
        Assert.Equal(1, mcpPrefix.GetProperty("overlayCount").GetInt32());
        var route = $"/api/v1/documents/{documentId}/preview/sessions";
        async Task CompareRest(object[] events, JsonElement expected, long expectedVersion)
        {
            using var started = await user.PostAsJsonAsync(route, new { revision,
                selection = new { screenId = main, datasetId = dataset, theme = 0, viewport = new { width = 800, height = 600 } } });
            started.EnsureSuccessStatusCode();
            var initial = await started.Content.ReadFromJsonAsync<JsonElement>();
            var id = initial.GetProperty("sessionId").GetGuid();
            var path = route + "/" + id;
            var operationId = Guid.NewGuid();
            var command = new { operationId, expectedVersion = 0, operation = 0, interactions = events };
            async Task<JsonElement> Execute()
            {
                using var response = await user.PostAsJsonAsync(path + "/interact", command);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            var applied = await Execute();
            var receipt = applied.GetProperty("simulation");
            Assert.Equal(expected.GetProperty("simulationStatus").GetString(), receipt.GetProperty("simulationStatus").GetString());
            Assert.Equal(expected.GetProperty("completedEventCount").GetInt32(), receipt.GetProperty("completedEventCount").GetInt32());
            Assert.Equal(events.Length, receipt.GetProperty("requestedEventCount").GetInt32());
            Assert.Equal(expectedVersion, applied.GetProperty("version").GetInt64());
            Assert.Equal(expected.GetProperty("activeScreenId").GetGuid(), applied.GetProperty("preview").GetProperty("session")
                .GetProperty("selection").GetProperty("screenId").GetGuid());
            Assert.Equal(expected.GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("status").GetString()),
                receipt.GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("status").GetString()));
            Assert.Equal(expected.GetProperty("diagnostics")[0].GetProperty("code").GetString(),
                receipt.GetProperty("diagnostics")[0].GetProperty("code").GetString());
            var retry = await Execute();
            Assert.Equal(receipt.GetRawText(), retry.GetProperty("simulation").GetRawText());
            Assert.Equal(expectedVersion, retry.GetProperty("version").GetInt64());
            Assert.Equal(expectedVersion, (await user.GetFromJsonAsync<JsonElement>(path)).GetProperty("version").GetInt64());
            using var conflict = await user.PostAsJsonAsync(path + "/interact", new { operationId, expectedVersion = 0, operation = 1 });
            Assert.Equal(System.Net.HttpStatusCode.Conflict, conflict.StatusCode);
            (await user.DeleteAsync(path)).EnsureSuccessStatusCode();
        }
        await CompareRest([Click(disabled)], rejected, 0);
        await CompareRest(prefixEvents, mcpPrefix, 1);
    }
}
