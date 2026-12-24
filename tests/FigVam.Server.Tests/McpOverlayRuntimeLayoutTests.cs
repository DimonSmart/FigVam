using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpOverlayRuntimeLayoutTests
{
    [Fact]
    public async Task ScreenLayoutCanReadEverySurfaceFromTheVersionedPreviewSession()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-overlay-layout-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "Overlay runtime layout" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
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

        var tools = await mcp.ListToolsAsync();
        var previewSchema = tools.Single(t => t.Name == "simulate_preview").JsonSchema.GetProperty("properties")
            .GetProperty("events").GetProperty("items").GetProperty("properties");
        Assert.True(previewSchema.TryGetProperty("pointX", out _));
        Assert.True(previewSchema.TryGetProperty("pointY", out _));
        Assert.True(previewSchema.TryGetProperty("targetSurfaceId", out _));
        var layoutSchema = tools.Single(t => t.Name == "get_screen_layout").JsonSchema.GetProperty("properties");
        Assert.True(layoutSchema.TryGetProperty("previewSessionId", out _));
        Assert.True(layoutSchema.TryGetProperty("previewSessionVersion", out _));
        Assert.True(layoutSchema.TryGetProperty("previewSurfaceId", out _));

        var page = (await Call("create_page", new { name = "Overlay" })).GetProperty("pageId").GetGuid();
        var main = (await Call("create_screen", new { pageId = page, name = "Main", width = 800, height = 600 })).GetProperty("screenId").GetGuid();
        var menu = (await Call("create_screen", new { pageId = page, name = "Context menu", width = 240, height = 160 })).GetProperty("screenId").GetGuid();
        var trigger = (await Call("create_node", new
        {
            parentId = main, kind = "Button",
            properties = new { x = 100, y = 100, width = 120, height = 40, text = "Open menu" }
        })).GetProperty("nodeId").GetGuid();
        var menuItem = (await Call("create_node", new
        {
            parentId = menu, kind = "Text",
            properties = new { x = 12, y = 12, width = 180, height = 28, text = "Inspect" }
        })).GetProperty("nodeId").GetGuid();
        var child = (await Call("create_screen", new { pageId = page, name = "Nested", width = 500, height = 400 })).GetProperty("screenId").GetGuid();
        var menuTrigger = (await Call("create_node", new
        {
            parentId = menu, kind = "Button",
            properties = new { x = 12, y = 60, width = 180, height = 32, text = "Open nested" }
        })).GetProperty("nodeId").GetGuid();
        await Call("create_scenario", new
        {
            screenId = main,
            nodeId = trigger,
            @event = "ContextMenu",
            actions = new[]
            {
                new
                {
                    type = "openOverlay",
                    screenId = menu,
                    configuration = new
                    {
                        placementMode = 3,
                        placement = 4,
                        useEventPoint = true,
                        width = 180,
                        height = 120,
                        modal = false,
                        outsideClickPolicy = 1
                    }
                }
            }
        });

        await Call("create_scenario", new
        {
            screenId = main, nodeId = trigger, @event = "Click",
            actions = new[] { new { type = "openOverlay", screenId = menu, configuration = new
            {
                placementMode = 2, placement = 4, width = 180, height = 120, modal = false
            } } }
        });
        await Call("create_scenario", new
        {
            screenId = menu, nodeId = menuTrigger, @event = "Click",
            actions = new[] { new { type = "openOverlay", screenId = child, configuration = new
            {
                placementMode = 2, placement = 4, widthMode = 2, heightMode = 2, modal = false
            } } }
        });

        var simulation = await Call("simulate_preview", new
        {
            screenId = main,
            events = new[] { new { nodeId = trigger, @event = "ContextMenu", pointX = 220, pointY = 180 } }
        });
        Assert.Equal("Completed", simulation.GetProperty("simulationStatus").GetString());
        var sessionId = simulation.GetProperty("sessionId").GetGuid();
        var sessionVersion = simulation.GetProperty("sessionVersion").GetInt64();
        var overlayId = simulation.GetProperty("overlayInstances")[0].GetProperty("id").GetGuid();
        var surfaces = simulation.GetProperty("overlaySurfaces");
        Assert.Equal(2, surfaces.GetArrayLength());
        Assert.Equal(220d, surfaces[1].GetProperty("bounds").GetProperty("x").GetDouble());
        Assert.Equal(180d, surfaces[1].GetProperty("bounds").GetProperty("y").GetDouble());

        var overlayLayout = await Call("get_screen_layout", new
        { includeRenderNodes = true,
            screenId = menu,
            previewSessionId = sessionId,
            previewSessionVersion = sessionVersion,
            previewSurfaceId = overlayId,
            limit = 100
        });
        Assert.Equal(sessionId, overlayLayout.GetProperty("previewSessionId").GetGuid());
        Assert.Equal(sessionVersion, overlayLayout.GetProperty("previewSessionVersion").GetInt64());
        Assert.Equal(overlayId, overlayLayout.GetProperty("previewSurfaceId").GetGuid());
        Assert.Equal(180d, overlayLayout.GetProperty("previewSurfaceBounds").GetProperty("width").GetDouble());
        Assert.Equal(120d, overlayLayout.GetProperty("previewSurfaceBounds").GetProperty("height").GetDouble());
        Assert.Contains(overlayLayout.GetProperty("renderNodes").EnumerateArray(),
            node => node.GetProperty("id").GetGuid() == menuItem);
        Assert.Equal(2, overlayLayout.GetProperty("overlaySurfaces").GetArrayLength());
        Assert.Equal(overlayId, overlayLayout.GetProperty("overlayInstances")[0].GetProperty("id").GetGuid());

        var inferredLayout = await Call("get_screen_layout", new
        { includeRenderNodes = true,
            previewSessionId = sessionId, previewSessionVersion = sessionVersion, previewSurfaceId = overlayId, limit = 100
        });
        Assert.Equal(overlayLayout.GetProperty("boxes").GetRawText(), inferredLayout.GetProperty("boxes").GetRawText());
        var baseLayout = await Call("get_screen_layout", new
        { includeRenderNodes = true,
            screenId = main,
            previewSessionId = sessionId,
            previewSessionVersion = sessionVersion,
            limit = 100
        });
        Assert.True(baseLayout.TryGetProperty("previewSurfaceId", out var baseSurfaceId));
        Assert.Equal(JsonValueKind.Null, baseSurfaceId.ValueKind);
        Assert.Equal(800d, baseLayout.GetProperty("previewSurfaceBounds").GetProperty("width").GetDouble());
        Assert.Equal(600d, baseLayout.GetProperty("previewSurfaceBounds").GetProperty("height").GetDouble());

        var stale = await Call("get_screen_layout", new
        { includeRenderNodes = true, limit = 50,
            screenId = menu,
            previewSessionId = sessionId,
            previewSessionVersion = sessionVersion - 1,
            previewSurfaceId = overlayId
        }, rejected: true);
        Assert.Equal("PREVIEW_SESSION_VERSION_CONFLICT", stale.GetProperty("code").GetString());
        var missing = await Call("get_screen_layout", new
        { includeRenderNodes = true, limit = 50,
            screenId = menu,
            previewSessionId = sessionId,
            previewSessionVersion = sessionVersion,
            previewSurfaceId = Guid.NewGuid()
        }, rejected: true);
        Assert.Equal("PREVIEW_SURFACE_NOT_FOUND", missing.GetProperty("code").GetString());

        var backdropDismissed = await Call("simulate_preview", new
        {
            screenId = main,
            sessionId,
            sessionVersion,
            operationId = Guid.NewGuid(),
            events = new[] { new { nodeId = Guid.Empty, @event = "BackdropClick" } }
        });
        Assert.Empty(backdropDismissed.GetProperty("overlayInstances").EnumerateArray());

        var nestedFill = await Call("simulate_preview", new
        {
            screenId = main,
            events = new object[]
            {
                new { nodeId = trigger, @event = "Click" },
                new { nodeId = menuTrigger, @event = "Click" }
            }
        });
        var nestedSurfaces = nestedFill.GetProperty("overlaySurfaces");
        Assert.Equal(3, nestedSurfaces.GetArrayLength());
        Assert.Equal(180d, nestedSurfaces[1].GetProperty("bounds").GetProperty("width").GetDouble());
        Assert.Equal(120d, nestedSurfaces[1].GetProperty("bounds").GetProperty("height").GetDouble());
        Assert.Equal(180d, nestedSurfaces[2].GetProperty("bounds").GetProperty("width").GetDouble());
        Assert.Equal(120d, nestedSurfaces[2].GetProperty("bounds").GetProperty("height").GetDouble());
        Assert.Equal(nestedFill.GetProperty("overlayInstances")[0].GetProperty("id").GetGuid(),
            nestedFill.GetProperty("overlayInstances")[1].GetProperty("parentId").GetGuid());

        var nestedSessionId = nestedFill.GetProperty("sessionId").GetGuid();
        var nestedVersion = nestedFill.GetProperty("sessionVersion").GetInt64();
        var dark = await Call("manage_preview_session", new { sessionId = nestedSessionId, sessionVersion = nestedVersion,
            operationId = Guid.NewGuid(), operation = "SetTheme", theme = "Dark" });
        Assert.Equal(2, dark.GetProperty("overlayCount").GetInt32());
        var afterTheme = await Call("simulate_preview", new { screenId = main, sessionId = nestedSessionId, events = Array.Empty<object>() });
        Assert.Equal(nestedFill.GetProperty("overlayInstances").GetRawText(), afterTheme.GetProperty("overlayInstances").GetRawText());
        var restart = await Call("manage_preview_session", new { sessionId = nestedSessionId, sessionVersion = nestedVersion + 1,
            operationId = Guid.NewGuid(), operation = "Restart" });
        Assert.Equal(0, restart.GetProperty("overlayCount").GetInt32());
        Assert.Equal(main, restart.GetProperty("activeScreenId").GetGuid());
        Assert.Equal("Dark", restart.GetProperty("theme").GetString());
        Assert.False(restart.GetProperty("canGoBack").GetBoolean());
    }
}
