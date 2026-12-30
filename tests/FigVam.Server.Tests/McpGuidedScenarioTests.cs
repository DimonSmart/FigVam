using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Json.Schema;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpGuidedScenarioTests
{
    [Fact]
    public async Task AuthorAndRunDemonstrationsUsingSharedCompilerAndRealPreview()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-guided-mcp-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        var foreignDoc = Guid.NewGuid();
        var docPath = $"/api/v1/documents/{doc}";
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Guided MCP" })).EnsureSuccessStatusCode();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = foreignDoc, name = "Different document" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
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
            var result = await mcp.CallToolAsync(name, values);
            Assert.True((result.IsError == true) == rejected, name + ": " + result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        var tools = await mcp.ListToolsAsync();
        foreach (var name in new[] { "get_guided_scenario_schema", "validate_guided_scenario", "set_node_tag", "set_node_semantic_key", "create_guided_scenario", "update_guided_scenario",
            "delete_guided_scenario", "list_guided_scenarios", "get_guided_scenario", "run_guided_scenario" })
            Assert.Contains(tools, t => t.Name == name);
        var guideSchema = await Call("get_guided_scenario_schema");
        Assert.Equal(50, guideSchema.GetProperty("limits").GetProperty("maxCompiledSteps").GetInt32());
        var schema = await Call("get_command_schema", new { command = "create_guided_scenario" });
        Assert.True(schema.GetProperty("supportsStandalone").GetBoolean());
        Assert.False(schema.GetProperty("supportsBatch").GetBoolean());
        Assert.True(JsonElement.DeepEquals(tools.Single(t => t.Name == "create_guided_scenario").JsonSchema, schema.GetProperty("standaloneInputSchema")));

        var page = (await Call("create_page", new { name = "Page" })).GetProperty("pageId").GetGuid();
        var form = (await Call("create_screen", new { pageId = page, name = "Form", width = 640, height = 480 })).GetProperty("screenId").GetGuid();
        var done = (await Call("create_screen", new { pageId = page, name = "Done", width = 640, height = 480 })).GetProperty("screenId").GetGuid();
        var input = (await Call("create_node", new { parentId = form, kind = "TextInput", properties = new { x = 20, y = 20 } })).GetProperty("nodeId").GetGuid();
        var button = (await Call("create_node", new { parentId = form, kind = "Button", properties = new { text = "Continue", x = 20, y = 90 } })).GetProperty("nodeId").GetGuid();
        var dead = (await Call("create_node", new { parentId = form, kind = "Button", properties = new { text = "Disabled", enabled = false, x = 20, y = 160 } })).GetProperty("nodeId").GetGuid();
        var backButton = (await Call("create_node", new { parentId = done, kind = "Button", properties = new { text = "Back" } })).GetProperty("nodeId").GetGuid();
        await Call("create_scenario", new { screenId = done, nodeId = backButton, @event = "Click",
            actions = new[] { new { type = "navigate", screenId = form } } });
        await Call("set_node_semantic_key", new { nodeId = input, semanticKey = "customer" });
        await Call("execute_batch", new { expectedRevision = await Revision(), operations = new[]
        {
            new { id = "tag", command = "set_node_tag", arguments = new { nodeId = button, tag = "continue" } }
        } });
        var tagged = await Call("get_screen_tree", new { screenId = form, semanticKey = "continue" });
        Assert.Equal(1, tagged.GetProperty("total").GetInt32());
        Assert.Equal(button, tagged.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal("continue", tagged.GetProperty("items")[0].GetProperty("semanticKey").GetString());
        var canonical = await Call("get_screen_tree", new { screenId = form, tag = "continue" });
        Assert.Equal(button, canonical.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal("continue", canonical.GetProperty("items")[0].GetProperty("tag").GetString());
        Assert.Equal("continue", (await Call("get_screen_tree", new { screenId = form, tag = "continue", semanticKey = "continue" })).GetProperty("items")[0].GetProperty("tag").GetString());
        Assert.Equal("INVALID_QUERY", (await Call("get_screen_tree", new { screenId = form, tag = "continue", semanticKey = "customer" }, true)).GetProperty("code").GetString());
        var compact = (await Call("get_node", new { nodeId = button, fields = "tag" })).GetProperty("items")[0];
        Assert.Equal("continue", compact.GetProperty("tag").GetString());
        Assert.False(compact.TryGetProperty("semanticKey", out _));
        var node = await Call("get_node", new { nodeId = input });
        Assert.Equal("customer", node.GetProperty("items")[0].GetProperty("semanticKey").GetString());
        await Call("set_design_intent", new { targetId = dead, userIntent = "Explicit disabled control" });
        await Call("set_node_tag", new { nodeId = dead, tag = "continue" });
        Assert.Equal(2, (await Call("get_screen_tree", new { screenId = form, tag = "continue" })).GetProperty("total").GetInt32());
        var ambiguousRev = await Revision();
        var ambiguous = await Call("validate_guided_scenario", new { startScreenId = form, markdown = "# Test\n## Click\n```figvam\nclick @continue\n```" }, true);
        Assert.Equal("INVALID_GUIDED_MARKDOWN", ambiguous.GetProperty("code").GetString());
        Assert.Contains("continue", ambiguous.GetProperty("message").GetString());
        Assert.Equal(ambiguousRev, await Revision());
        await Call("set_node_tag", new { nodeId = dead, tag = (string?)null });
        var independent = (await Call("get_node", new { nodeId = dead, fields = "tag,semanticKey,intent" })).GetProperty("items")[0];
        Assert.False(independent.TryGetProperty("tag", out _));
        Assert.False(independent.TryGetProperty("semanticKey", out _));
        Assert.Equal("Explicit disabled control", independent.GetProperty("intent").GetProperty("userIntent").GetString());
        var variable = Guid.NewGuid();
        await Call("create_variable", new { expectedRevision = await Revision(), variable = new
        {
            id = variable, name = "customer", type = "String", initialValue = new { type = "String", @string = "initial" }
        } });
        await Call("create_scenario", new { screenId = form, nodeId = button, @event = "Click", actions = new object[]
        {
            new { type = "setVariable", variableId = variable, expression = new { type = "controlValue", nodeId = input } },
            new { type = "navigate", screenId = done }
        } });

        var guideId = Guid.NewGuid();
        var commandId = Guid.NewGuid();
        var markup = $$"""
            # Client
            ## Enter
            Enter the name.
            ```figvam
            banner 1s
            highlight @customer 1s
            fill @customer "Anna"
            ```
            ## Continue
            ```figvam
            click @continue
            expect screen @done
            expect variable {{variable}} "Anna"
            ```
            ## Complete
            ```figvam
            require screen @done
            ```
            """;
        var bindings = new Dictionary<string, object>
        {
            ["customer"] = new { screenId = form, nodeId = input },
            ["continue"] = new { screenId = form, nodeId = button },
            ["done"] = new { screenId = done }
        };
        var before = await Revision();
        var args = new { scenarioId = guideId, commandId, expectedRevision = before, startScreenId = form, markdown = markup, bindings };
        var validator = JsonSchema.Build(tools.Single(t => t.Name == "create_guided_scenario").JsonSchema,
            new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        Assert.True(validator.EvaluateNode(JsonSerializer.SerializeToNode(args)!).IsValid);

        // Both HTTP UI compilation and MCP authoring use the same domain compiler.
        using var compiledHttp = await user.PostAsJsonAsync(docPath + "/guides/compile",
            new { scenarioId = guideId, startScreenId = form, markdown = markup, bindings, revision = before });
        compiledHttp.EnsureSuccessStatusCode();
        var compiled = await compiledHttp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(before, await Revision());

        var validated = await Call("validate_guided_scenario", new { startScreenId = form, markdown = markup,
            bindings = new { done = new { screenId = done } }, revision = before });
        Assert.True(validated.GetProperty("valid").GetBoolean());
        Assert.Equal(before, validated.GetProperty("revision").GetInt64());
        Assert.True(JsonElement.DeepEquals(compiled.GetProperty("definition").GetProperty("markdown").GetProperty("bindings"),
            validated.GetProperty("bindings")));
        foreach (var invalidMarkdown in new[]
        {
            markup.Replace("@customer", "@Missing"),
            markup.Replace("@customer", "@unknown"),
            markup.Replace("click @continue", "click @customer"),
            markup.Replace("highlight @customer 1s", "highlight @customer 1s\nhighlight @customer 1s")
        })
        {
            var invalidDraft = await Call("validate_guided_scenario", new { startScreenId = form, markdown = invalidMarkdown, bindings }, true);
            Assert.Equal("INVALID_GUIDED_MARKDOWN", invalidDraft.GetProperty("code").GetString());
            Assert.Contains("Строка", invalidDraft.GetProperty("message").GetString());
        }
        Assert.Equal(before, await Revision());
        var created = await Call("create_guided_scenario", args);
        Assert.Equal(guideId, created.GetProperty("scenarioId").GetGuid());
        var revision = created.GetProperty("revision").GetInt64();
        Assert.Equal(before + 1, revision);
        Assert.Equal(created.GetRawText(), (await Call("create_guided_scenario", args)).GetRawText());
        var listed = await Call("list_guided_scenarios", new { limit = 1 });
        Assert.Equal(1, listed.GetProperty("total").GetInt32());
        Assert.Equal("Client", listed.GetProperty("items")[0].GetProperty("name").GetString());
        var read = await Call("get_guided_scenario", new { scenarioId = guideId, revision });
        Assert.True(JsonElement.DeepEquals(compiled.GetProperty("definition"), read.GetProperty("definition")));
        var ui = await user.GetFromJsonAsync<JsonElement>(docPath + "/guides?revision=" + revision);
        Assert.True(JsonElement.DeepEquals(read.GetProperty("definition"), ui.GetProperty("items")[0].GetProperty("definition")));
        Assert.Equal("DOCUMENT_SCOPE_MISMATCH", (await Call("get_guided_scenario", new { scenarioId = guideId, targetDocumentId = foreignDoc }, true)).GetProperty("code").GetString());

        var run = await Call("run_guided_scenario", new { scenarioId = guideId, revision });
        Assert.Equal("Completed", run.GetProperty("runStatus").GetString());
        Assert.Equal(done, run.GetProperty("activeScreenId").GetGuid());
        var stepCount = read.GetProperty("definition").GetProperty("steps").GetArrayLength();
        Assert.Equal(stepCount, run.GetProperty("completedStepCount").GetInt32());
        Assert.Equal("INVALID_PREVIEW_REQUEST", (await Call("simulate_preview", new { events = Array.Empty<object>() }, true)).GetProperty("code").GetString());
        var sessionId = run.GetProperty("sessionId").GetGuid();
        var sessionVersion = run.GetProperty("sessionVersion").GetInt64();
        var conflict = await Call("simulate_preview", new { screenId = done, sessionId, events = Array.Empty<object>() }, true);
        Assert.Equal("PREVIEW_SESSION_CONTEXT_CONFLICT", conflict.GetProperty("code").GetString());
        Assert.Contains(form.ToString(), conflict.GetProperty("message").GetString());
        Assert.Contains("Omit screenId", conflict.GetProperty("message").GetString());
        var inspection = await Call("simulate_preview", new { events = Array.Empty<object>(), responseMode = "Full", sessionId, sessionVersion });
        Assert.Equal(form, inspection.GetProperty("initialScreenId").GetGuid());
        Assert.Equal(done, inspection.GetProperty("activeScreenId").GetGuid());
        Assert.Equal("Anna", inspection.GetProperty("variables").GetProperty(variable.ToString()).GetProperty("string").GetString());
        var continuation = new { sessionId, sessionVersion, operationId = Guid.NewGuid(),
            events = new[] { new { nodeId = backButton, @event = "Click" } } };
        var continued = await Call("simulate_preview", continuation);
        Assert.Equal("Completed", continued.GetProperty("simulationStatus").GetString());
        Assert.Equal(form, continued.GetProperty("activeScreenId").GetGuid());
        Assert.Equal(sessionVersion + 1, continued.GetProperty("sessionVersion").GetInt64());
        Assert.Equal(continued.GetRawText(), (await Call("simulate_preview", continuation)).GetRawText());
        Assert.Equal(revision, await Revision());
        await Call("manage_preview_session", new { sessionId, operation = "Close" });

        // Validation of an existing draft preserves the same bindings as an update.
        var validatedEdit = await Call("validate_guided_scenario", new { scenarioId = guideId, revision,
            startScreenId = form, markdown = markup.Replace("Enter the name.", "Enter a demo name.") });
        Assert.True(JsonElement.DeepEquals(validated.GetProperty("bindings"), validatedEdit.GetProperty("bindings")));
        Assert.Equal(revision, await Revision());
        // A textual edit does not need to resubmit pinned aliases.
        var edited = await Call("update_guided_scenario", new { scenarioId = guideId, expectedRevision = revision,
            startScreenId = form, markdown = markup.Replace("Enter the name.", "Enter a demo name.") });
        revision = edited.GetProperty("revision").GetInt64();
        var rebound = (await Call("get_guided_scenario", new { scenarioId = guideId })).GetProperty("definition").GetProperty("markdown").GetProperty("bindings");
        Assert.Equal(input, rebound.GetProperty("customer").GetProperty("nodeId").GetGuid());

        // A later click must not run when a real action failed its expectation.
        var mismatch = markup.Replace("expect screen @done", "expect screen @form");
        bindings["form"] = new { screenId = form };
        var updated = await Call("update_guided_scenario", new { scenarioId = guideId, expectedRevision = revision,
            startScreenId = form, markdown = mismatch, bindings });
        revision = updated.GetProperty("revision").GetInt64();
        var blocked = await Call("run_guided_scenario", new { scenarioId = guideId, revision });
        Assert.Equal("Blocked", blocked.GetProperty("runStatus").GetString());
        Assert.Equal("GUIDED_EXPECTED_SCREEN_NOT_OPEN", blocked.GetProperty("steps").EnumerateArray().Last().GetProperty("code").GetString());
        Assert.Equal(3, blocked.GetProperty("blockedStepIndex").GetInt32());
        await Call("manage_preview_session", new { sessionId = blocked.GetProperty("sessionId").GetGuid(), operation = "Close" });

        // The compiler must not accept a wrong-kind target and the runner must
        // reject a disabled target, using the ordinary Preview rules.
        var invalid = await Call("update_guided_scenario", new { scenarioId = guideId, expectedRevision = revision,
            startScreenId = form, markdown = markup.Replace("click @continue", "click @customer"), bindings }, true);
        Assert.Equal("INVALID_GUIDED_MARKDOWN", invalid.GetProperty("code").GetString());
        Assert.Equal(revision, await Revision());
        var disabled = await Call("update_guided_scenario", new { scenarioId = guideId, expectedRevision = revision, startScreenId = form,
            markdown = "# Disabled\n## Click\n```figvam\nclick @disabled\n```", bindings = new { disabled = new { screenId = form, nodeId = dead } } });
        revision = disabled.GetProperty("revision").GetInt64();
        var denied = await Call("run_guided_scenario", new { scenarioId = guideId });
        Assert.Equal("Blocked", denied.GetProperty("runStatus").GetString());
        Assert.Equal("PREVIEW_CONTROL_DISABLED", denied.GetProperty("steps")[0].GetProperty("code").GetString());
        Assert.Equal(0, denied.GetProperty("completedStepCount").GetInt32());
        Assert.Equal(revision, await Revision());

        // The same MCP Markdown command must toggle a real Checkbox and
        // advance to the following step, rather than only highlight it.
        await Call("manage_preview_session", new { sessionId = denied.GetProperty("sessionId").GetGuid(), operation = "Close" });
        var checkbox = (await Call("create_node", new { parentId = form, kind = "Checkbox",
            properties = new { text = "Алиса", @checked = false, x = 20, y = 230 } })).GetProperty("nodeId").GetGuid();
        var checkboxUpdate = await Call("update_guided_scenario", new { scenarioId = guideId, expectedRevision = await Revision(),
            startScreenId = form, markdown = "# Vote\n## Change vote\n```figvam\nclick @alice-vote\n```\n## Continue\nVote recorded.",
            bindings = new Dictionary<string, object> { ["alice-vote"] = new { screenId = form, nodeId = checkbox } } });
        revision = checkboxUpdate.GetProperty("revision").GetInt64();
        var checkedRun = await Call("run_guided_scenario", new { scenarioId = guideId, revision });
        Assert.Equal("Completed", checkedRun.GetProperty("runStatus").GetString());
        Assert.Equal(2, checkedRun.GetProperty("completedStepCount").GetInt32());
        var checkedState = await Call("simulate_preview", new { screenId = form, events = Array.Empty<object>(), responseMode = "Full",
            sessionId = checkedRun.GetProperty("sessionId").GetGuid(), sessionVersion = checkedRun.GetProperty("sessionVersion").GetInt64() });
        Assert.Equal("true", checkedState.GetProperty("surfaceValues").GetProperty(Guid.Empty.ToString()).GetProperty(checkbox.ToString()).GetString());
        Assert.Equal(revision, await Revision());
        await Call("manage_preview_session", new { sessionId = checkedRun.GetProperty("sessionId").GetGuid(), operation = "Close" });

        // A component instance binds to the same runtime controls as direct Preview.
        var library = (await Call("create_screen", new { pageId = page, name = "Library", width = 640, height = 480 })).GetProperty("screenId").GetGuid();
        var root = (await Call("create_node", new { parentId = library, kind = "Frame" })).GetProperty("nodeId").GetGuid();
        var field = (await Call("create_node", new { parentId = root, kind = "TextInput", properties = new { x = 10, y = 10 } })).GetProperty("nodeId").GetGuid();
        var save = (await Call("create_node", new { parentId = root, kind = "Button", properties = new { text = "Save", x = 10, y = 60 } })).GetProperty("nodeId").GetGuid();
        await Call("create_node", new { parentId = root, kind = "Button", properties = new { text = "Cancel", x = 10, y = 110 } });
        var definitionId = Guid.NewGuid(); var pointId = Guid.NewGuid();
        await Call("execute_batch", new { expectedRevision = await Revision(), operations = new object[]
        {
            new { id = "component", command = "create_component", arguments = new { componentId = definitionId, rootNodeId = root, name = "Form", description = "" } },
            new { id = "point", command = "edit_component_contract", arguments = new { definitionId, action = "set-interaction-point", targetId = pointId, nodeId = save, name = "Save", interactionEvent = "Click" } }
        } });
        var instance = (await Call("create_component_instance", new { componentId = definitionId, parentId = form, position = 4 })).GetProperty("nodeId").GetGuid();
        await Call("set_node_semantic_key", new { nodeId = instance, semanticKey = "form-component" });
        await Call("create_scenario", new { screenId = form, nodeId = instance, @event = "Click", interactionPointId = pointId,
            actions = new[] { new { type = "navigate", screenId = done } } });
        var componentMarkup = "# Form\n## Name\n```figvam\nfill @form-component \"Grace Hopper\"\n```\n## Save\n```figvam\nclick @form-component\nexpect screen @done\n```";
        var componentGuide = await Call("update_guided_scenario", new { scenarioId = guideId, expectedRevision = await Revision(),
            startScreenId = form, markdown = componentMarkup, bindings = new { done = new { screenId = done } } });
        revision = componentGuide.GetProperty("revision").GetInt64();
        var componentSteps = (await Call("get_guided_scenario", new { scenarioId = guideId })).GetProperty("definition").GetProperty("steps");
        Assert.Equal(instance, componentSteps[0].GetProperty("nodeId").GetGuid());
        var runtimeInput = componentSteps[0].GetProperty("actionNodeId").GetGuid();
        Assert.NotEqual(field, runtimeInput);
        Assert.NotEqual(save, componentSteps[1].GetProperty("actionNodeId").GetGuid());
        var componentRun = await Call("run_guided_scenario", new { scenarioId = guideId, revision });
        Assert.Equal("Completed", componentRun.GetProperty("runStatus").GetString());
        Assert.Equal(done, componentRun.GetProperty("activeScreenId").GetGuid());
        await Call("manage_preview_session", new { sessionId = componentRun.GetProperty("sessionId").GetGuid(), operation = "Close" });
        Assert.Equal(revision, await Revision());

        var outdated = await Call("delete_guided_scenario", new { scenarioId = guideId, expectedRevision = revision - 1 }, true);
        Assert.Equal("REVISION_CONFLICT", outdated.GetProperty("code").GetString());
        var deleted = await Call("delete_guided_scenario", new { scenarioId = guideId, expectedRevision = revision });
        Assert.Equal(revision + 1, deleted.GetProperty("revision").GetInt64());
        Assert.Equal(0, (await Call("list_guided_scenarios")).GetProperty("total").GetInt32());
        Assert.Equal("GUIDE_NOT_FOUND", (await Call("get_guided_scenario", new { scenarioId = guideId }, true)).GetProperty("code").GetString());
        // Revision-pinned reading still works after deletion.
        Assert.Equal(guideId, (await Call("get_guided_scenario", new { scenarioId = guideId, revision })).GetProperty("scenarioId").GetGuid());

        // A visual-editor definition from before Markdown was introduced is
        // still executable without being rewritten or upgraded.
        var legacyId = Guid.NewGuid();
        var legacy = new { id = legacyId, name = "Legacy UI guide", startScreenId = form, steps = new[]
        {
            new { action = "note", screenId = form, text = "Start" },
            new { action = "require", screenId = done, text = "" }
        } };
        using var legacySave = await user.PostAsJsonAsync(docPath + "/commands/edit-guides", new
        {
            commandId = Guid.NewGuid(), expectedRevision = revision + 1,
            changes = new[] { new { id = legacyId, definition = legacy, addOnly = false } }
        });
        legacySave.EnsureSuccessStatusCode();
        var legacyRun = await Call("run_guided_scenario", new { scenarioId = legacyId });
        Assert.Equal("Blocked", legacyRun.GetProperty("runStatus").GetString());
        Assert.Equal(1, legacyRun.GetProperty("completedStepCount").GetInt32());
        Assert.Equal("GUIDED_SCREEN_MISMATCH", legacyRun.GetProperty("steps")[1].GetProperty("code").GetString());
        Assert.Equal(form, legacyRun.GetProperty("activeScreenId").GetGuid());
        Assert.Equal(revision + 2, await Revision());

    }
}
