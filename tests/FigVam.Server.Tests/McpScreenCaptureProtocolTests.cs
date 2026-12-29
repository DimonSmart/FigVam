using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpScreenCaptureProtocolTests
{
    [Fact]
    public async Task DriverStartFailureReturnsRendererUnavailableForBothMcpImageTools()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        // Existing but non-executable: Playwright's driver lookup succeeds, and
        // Process.Start itself fails with an OS error rather than PlaywrightException.
        var driver = Path.Combine(Path.GetTempPath(), $"figvam-invalid-driver-{Guid.NewGuid():N}.exe");
        await File.WriteAllTextAsync(driver, "not an executable");
        config["PLAYWRIGHT_NODEJS_PATH"] = driver;
        try
        {
            await using var server = new ServerProcess(config);
            await server.WaitUntilReadyAsync();
            using var user = server.CreateClient();
            user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
            var doc = Guid.NewGuid();
            (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Capture failure" })).EnsureSuccessStatusCode();
            using var grant = await user.GrantDocumentAsync(doc);
            grant.EnsureSuccessStatusCode();
            var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
            await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
            }));
            async Task<CallToolResult> Call(string name, object args)
                => await mcp.CallToolAsync(name, JsonSerializer.SerializeToElement(args).EnumerateObject()
                    .ToDictionary(p => p.Name, p => (object?)p.Value));
            var page = (await Call("create_page", new { name = "Page" })).StructuredContent!.Value.GetProperty("pageId").GetGuid();
            var screen = (await Call("create_screen", new { pageId = page, name = "Screen", width = 32, height = 32 }))
                .StructuredContent!.Value.GetProperty("screenId").GetGuid();
            var assetId = Guid.NewGuid();
            const string svg = """<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><rect width="32" height="32" fill="red"/></svg>""";
            Assert.NotEqual(true, (await Call("upload_asset", new { assetId, svg })).IsError);
            foreach (var result in new[]
            {
                await Call("render_screen", new { screenId = screen }),
                await Call("get_asset_preview", new { assetId })
            })
            {
                Assert.True(result.IsError);
                Assert.Equal("RENDER_UNAVAILABLE", result.StructuredContent!.Value.GetProperty("code").GetString());
                Assert.Empty(result.Content.OfType<ImageContentBlock>());
            }
        }
        finally { File.Delete(driver); }
    }

    [Fact]
    public async Task ServerRendersWithoutAnEditorAndPreservesRevision()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-capture-" + Guid.NewGuid().ToString("N"));
        config["Storage__Directory"] = directory;
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Capture" })).EnsureSuccessStatusCode();
        var path = $"/api/v1/documents/{doc}";
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Call(string name, object? args = null)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            if (name == "simulate_preview") values.TryAdd("responseMode", "Full");
            return await mcp.CallToolAsync(name, values);
        }
        static string? Code(CallToolResult result) => result.StructuredContent!.Value.GetProperty("code").GetString();
        var page = await Call("create_page", new { name = "Login Prototype" });
        var pageId = page.StructuredContent!.Value.GetProperty("pageId").GetGuid();
        var created = await Call("create_screen", new { pageId, width = 32, height = 32, name = "Login" });
        var screenId = created.StructuredContent!.Value.GetProperty("screenId").GetGuid();
        using var resized = await user.PostAsJsonAsync(path + "/commands/resize-screen",
            new { commandId = Guid.NewGuid(), screenId, dimensions = new { width = 2, height = 1 } });
        resized.EnsureSuccessStatusCode();
        var revision = (await resized.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt64();
        Assert.Equal("SCREEN_NOT_FOUND", Code(await Call("render_screen", new { screenId = Guid.NewGuid() })));
        Assert.Equal("RENDER_REVISION_MISMATCH", Code(await Call("render_screen", new { screenId, revision = revision - 1 })));

        Assert.Equal("INVALID_THEME", Code(await Call("render_screen", new { screenId, theme = "Sepia" })));
        var rendered = await Call("render_screen", new { screenId, revision, theme = "Dark" });
        Assert.NotEqual(true, rendered.IsError);
        var block = Assert.Single(rendered.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/png", block.MimeType);
        Assert.Equal("OK", FigVam.Server.Mcp.ScreenCaptureResult.FromPng(block.DecodedData.ToArray()).Code);
        Assert.Equal(2, rendered.StructuredContent!.Value.GetProperty("width").GetInt32());
        Assert.Equal(0, rendered.StructuredContent!.Value.GetProperty("renderDiagnostics").GetArrayLength());
        Assert.Equal(1, rendered.StructuredContent!.Value.GetProperty("height").GetInt32());
        Assert.Equal("Dark", rendered.StructuredContent!.Value.GetProperty("theme").GetString());
        Assert.Equal(revision, rendered.StructuredContent!.Value.GetProperty("revision").GetInt64());
        Assert.Equal(revision, (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64());

        var light = await Call("render_screen", new { screenId });
        Assert.NotEqual(true, light.IsError);
        Assert.Equal("Light", light.StructuredContent!.Value.GetProperty("theme").GetString());
        Assert.NotEqual(true, (await Call("get_document")).IsError);

        var opened = await Call("simulate_preview", new { screenId, revision, events = Array.Empty<object>() });
        Assert.NotEqual(true, opened.IsError);
        var runtime = opened.StructuredContent!.Value;
        var runtimeCapture = await Call("render_screen", new { screenId, revision,
            previewSessionId = runtime.GetProperty("sessionId").GetGuid(),
            previewSessionVersion = runtime.GetProperty("sessionVersion").GetInt64() });
        Assert.NotEqual(true, runtimeCapture.IsError);
        Assert.Single(runtimeCapture.Content.OfType<ImageContentBlock>());

        var responsiveScreen = (await Call("create_screen", new { pageId, width = 1440, height = 900, name = "Viewport capture" }))
            .StructuredContent!.Value.GetProperty("screenId").GetGuid();
        var responsiveRevision = (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64();
        var responsiveSession = (await Call("simulate_preview", new { screenId = responsiveScreen, revision = responsiveRevision, events = Array.Empty<object>() }))
            .StructuredContent!.Value;
        var responsiveSessionId = responsiveSession.GetProperty("sessionId").GetGuid();
        var responsiveVersion = responsiveSession.GetProperty("sessionVersion").GetInt64();
        foreach (var (w, h) in new[] { (800, 600), (1280, 800), (1440, 900), (1920, 1080) })
        {
            var changed = await Call("manage_preview_session", new { sessionId = responsiveSessionId, sessionVersion = responsiveVersion,
                operationId = Guid.NewGuid(), operation = "SetPresentation", theme = "Light", width = w, height = h });
            Assert.NotEqual(true, changed.IsError);
            responsiveVersion = changed.StructuredContent!.Value.GetProperty("sessionVersion").GetInt64();
            var captured = await Call("render_screen", new { screenId = responsiveScreen, revision = responsiveRevision,
                previewSessionId = responsiveSessionId, previewSessionVersion = responsiveVersion });
            Assert.NotEqual(true, captured.IsError);
            var decoded = FigVam.Server.Mcp.ScreenCaptureResult.FromPng(Assert.Single(captured.Content.OfType<ImageContentBlock>()).DecodedData.ToArray());
            Assert.Equal("OK", decoded.Code);
            Assert.Equal(w, decoded.Width);
            Assert.Equal(h, decoded.Height);
        }
        var tooLarge = await Call("manage_preview_session", new { sessionId = responsiveSessionId, sessionVersion = responsiveVersion,
            operationId = Guid.NewGuid(), operation = "SetPresentation", theme = "Light", width = 4096, height = 4096 });
        Assert.NotEqual(true, tooLarge.IsError);
        responsiveVersion = tooLarge.StructuredContent!.Value.GetProperty("sessionVersion").GetInt64();
        Assert.Equal("IMAGE_TOO_LARGE", Code(await Call("render_screen", new { screenId = responsiveScreen, revision = responsiveRevision,
            previewSessionId = responsiveSessionId, previewSessionVersion = responsiveVersion })));
        await Call("manage_preview_session", new { sessionId = responsiveSessionId, operation = "Close" });

        var imageScreen = (await Call("create_screen", new { pageId, width = 300, height = 100, name = "Animated images" }))
            .StructuredContent!.Value.GetProperty("screenId").GetGuid();
        var imageX = 0;
        foreach (var fixture in AnimatedImageAssetsTests.Formats())
        {
            var uploaded = await Call("upload_asset", new { contentType = (string)fixture[0], contentBase64 = Convert.ToBase64String((byte[])fixture[2]) });
            Assert.NotEqual(true, uploaded.IsError);
            var assetId = uploaded.StructuredContent!.Value.GetProperty("assetId").GetGuid();
            var image = await Call("create_node", new { parentId = imageScreen, kind = "Image", properties = new
                { x = imageX, y = 0, width = 40, height = 40, asset = new { assetId } } });
            Assert.NotEqual(true, image.IsError);
            imageX += 45;
        }
        var imageRevision = (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64();
        foreach (var capture in new[]
        {
            await Call("render_screen", new { screenId = imageScreen, revision = imageRevision }),
            await Call("simulate_preview", new { screenId = imageScreen, revision = imageRevision, events = Array.Empty<object>(), includeImage = true })
        })
        {
            Assert.NotEqual(true, capture.IsError);
            var image = Assert.Single(capture.Content.OfType<ImageContentBlock>());
            Assert.Equal("image/png", image.MimeType);
            Assert.Equal("OK", FigVam.Server.Mcp.ScreenCaptureResult.FromPng(image.DecodedData.ToArray()).Code);
        }
        Assert.Equal(imageRevision, (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64());

        var scrollScreen = (await Call("create_screen", new { pageId, width = 160, height = 120, name = "Scroll" }))
            .StructuredContent!.Value.GetProperty("screenId").GetGuid();
        var frame = (await Call("create_node", new { parentId = scrollScreen, kind = "Frame", properties = new
            { width = 100, height = 80, overflow = "ScrollBoth", scrollbarVisibility = "Hidden" } }))
            .StructuredContent!.Value.GetProperty("nodeId").GetGuid();
        var child = await Call("create_node", new { parentId = frame, kind = "Button", properties = new { x = 160, y = 140, text = "Outside" } });
        Assert.NotEqual(true, child.IsError);
        var auto = await Call("create_node", new { parentId = frame, kind = "Text", properties = new
            { widthMode = "Fill", heightMode = "Content", text = "Auto", maxWidth = 90 } });
        Assert.NotEqual(true, auto.IsError);
        var autoId = auto.StructuredContent!.Value.GetProperty("nodeId").GetGuid();
        var scrollRevision = auto.StructuredContent!.Value.GetProperty("revision").GetInt64();
        var layout = await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId = scrollScreen, revision = scrollRevision });
        Assert.NotEqual(true, layout.IsError);
        var bounds = layout.StructuredContent!.Value.GetProperty("boxes").EnumerateArray()
            .Single(box => box.GetProperty("objectId").GetGuid() == autoId).GetProperty("bounds");
        Assert.Equal(90, bounds.GetProperty("width").GetDouble());
        Assert.Equal(20, bounds.GetProperty("height").GetDouble());
        var scrollCapture = await Call("render_screen", new { screenId = scrollScreen, revision = scrollRevision });
        Assert.NotEqual(true, scrollCapture.IsError);
        Assert.Single(scrollCapture.Content.OfType<ImageContentBlock>());
        Assert.Equal(scrollRevision, (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64());

        var distributionScreen = (await Call("create_screen", new { pageId, width = 220, height = 220, name = "Distribution" }))
            .StructuredContent!.Value.GetProperty("screenId").GetGuid();
        var stack = (await Call("create_node", new { parentId = distributionScreen, kind = "Frame", properties = new
            { width = 220, height = 220, layout = "Horizontal", paddingLeft = 10, paddingRight = 10,
                paddingTop = 10, paddingBottom = 10, gap = 10 } })).StructuredContent!.Value.GetProperty("nodeId").GetGuid();
        var children = new List<Guid>();
        foreach (var color in new[] { "#FF0000", "#00FF00", "#0000FF" })
        {
            var createdChild = await Call("create_node", new { parentId = stack, kind = "Frame",
                properties = new { width = 20, height = 20, backgroundColor = color } });
            Assert.NotEqual(true, createdChild.IsError);
            children.Add(createdChild.StructuredContent!.Value.GetProperty("nodeId").GetGuid());
        }
        var schema = (await Call("get_node_schema", new { kind = "Frame", detail = "full" })).StructuredContent!.Value.GetProperty("properties");
        Assert.Equal(new[] { "Start", "Center", "End", "SpaceBetween", "SpaceAround", "SpaceEvenly" },
            schema.GetProperty("mainAlignment").GetProperty("enumValues").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(new[] { "Start", "Center", "End" },
            schema.GetProperty("crossAlignment").GetProperty("enumValues").EnumerateArray().Select(v => v.GetString()));
        var rejected = await Call("set_node_properties", new { nodeId = stack, properties = new { crossAlignment = "SpaceBetween" } });
        Assert.True(rejected.IsError == true);
        Assert.True(schema.TryGetProperty("layoutWrap", out _));
        Assert.True(schema.TryGetProperty("lineGap", out _));
        byte[]? previous = null;
        foreach (var (mode, offsets) in new[]
        {
            ("SpaceBetween", new[] { 10d, 100d, 190d }),
            ("SpaceAround", new[] { 30d, 100d, 170d }),
            ("SpaceEvenly", new[] { 40d, 100d, 160d })
        })
        {
            var changed = await Call("set_node_properties", new { nodeId = stack, properties = new { mainAlignment = mode } });
            Assert.NotEqual(true, changed.IsError);
            var currentRevision = changed.StructuredContent!.Value.GetProperty("revision").GetInt64();
            var distributed = await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId = distributionScreen, revision = currentRevision });
            Assert.NotEqual(true, distributed.IsError);
            var boxes = distributed.StructuredContent!.Value.GetProperty("boxes").EnumerateArray().ToArray();
            Assert.Equal(offsets, children.Select(id => boxes.Single(box => box.GetProperty("objectId").GetGuid() == id)
                .GetProperty("bounds").GetProperty("x").GetDouble()));
            var capture = await Call("render_screen", new { screenId = distributionScreen, revision = currentRevision });
            Assert.NotEqual(true, capture.IsError);
            var png = Assert.Single(capture.Content.OfType<ImageContentBlock>()).DecodedData.ToArray();
            Assert.Equal("OK", FigVam.Server.Mcp.ScreenCaptureResult.FromPng(png).Code);
            if (previous is not null) Assert.False(previous.SequenceEqual(png));
            previous = png;
            Assert.Equal(currentRevision, (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64());
        }
        var wrapped = await Call("set_node_properties", new { nodeId = stack, properties = new
            { width = 70, layoutWrap = true, lineGap = 7, mainAlignment = "Start" } });
        Assert.NotEqual(true, wrapped.IsError);
        var wrapRevision = wrapped.StructuredContent!.Value.GetProperty("revision").GetInt64();
        var savedWrap = (await Call("get_node", new { nodeId = stack })).StructuredContent!.Value
            .GetProperty("items")[0].GetProperty("properties");
        Assert.True(savedWrap.GetProperty("layoutWrap").GetProperty("value").GetBoolean());
        Assert.Equal(7, savedWrap.GetProperty("lineGap").GetProperty("value").GetDouble());
        var wrapLayout = await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId = distributionScreen, revision = wrapRevision });
        Assert.NotEqual(true, wrapLayout.IsError);
        var wrapBoxes = wrapLayout.StructuredContent!.Value.GetProperty("boxes").EnumerateArray().ToArray();
        Assert.Equal(new[] { 10d, 10d, 37d }, children.Select(id => wrapBoxes.Single(box => box.GetProperty("objectId").GetGuid() == id)
            .GetProperty("bounds").GetProperty("y").GetDouble()));
        var wrapCapture = await Call("render_screen", new { screenId = distributionScreen, revision = wrapRevision });
        Assert.NotEqual(true, wrapCapture.IsError);
        Assert.Single(wrapCapture.Content.OfType<ImageContentBlock>());
        Assert.Equal(wrapRevision, (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64());

        Assert.Contains("Grid", schema.GetProperty("layout").GetProperty("enumValues").EnumerateArray().Select(v => v.GetString()));
        Assert.True(schema.TryGetProperty("gridColumns", out _));
        Assert.True(schema.TryGetProperty("gridRows", out _));
        Assert.True(schema.TryGetProperty("gridRowSpan", out _));
        Assert.True(schema.TryGetProperty("gridColumnSpan", out _));
        var invalidGrid = await Call("set_node_properties", new { nodeId = stack, properties = new { gridColumns = "Fill:0" } });
        Assert.True(invalidGrid.IsError == true);
        var configuredGrid = await Call("set_node_properties", new { nodeId = stack, properties = new
            { layout = "Grid", width = 220, gridColumns = "Fixed:50, Fill:1", gridRows = "Fixed:30", gridColumnGap = 10, gridRowGap = 5 } });
        Assert.NotEqual(true, configuredGrid.IsError);
        var explicitCell = await Call("set_node_properties", new { nodeId = children[1], properties = new { gridRow = 1, gridColumn = 1 } });
        Assert.NotEqual(true, explicitCell.IsError);
        var gridRevision = explicitCell.StructuredContent!.Value.GetProperty("revision").GetInt64();
        var gridLayout = await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId = distributionScreen, revision = gridRevision });
        Assert.NotEqual(true, gridLayout.IsError);
        var gridBoxes = gridLayout.StructuredContent!.Value.GetProperty("boxes").EnumerateArray().ToArray();
        Assert.Equal(new[] { 70d, 10d, 10d }, children.Select(id => gridBoxes.Single(box => box.GetProperty("objectId").GetGuid() == id)
            .GetProperty("bounds").GetProperty("x").GetDouble()));
        Assert.Equal(new[] { 10d, 10d, 45d }, children.Select(id => gridBoxes.Single(box => box.GetProperty("objectId").GetGuid() == id)
            .GetProperty("bounds").GetProperty("y").GetDouble()));
        var gridCapture = await Call("render_screen", new { screenId = distributionScreen, revision = gridRevision });
        Assert.NotEqual(true, gridCapture.IsError);
        Assert.Single(gridCapture.Content.OfType<ImageContentBlock>());
        Assert.Equal(gridRevision, (await Call("get_document")).StructuredContent!.Value.GetProperty("revision").GetInt64());
        Assert.True((await Call("set_node_properties", new { nodeId = children[1], properties = new { gridColumnSpan = 1.5 } })).IsError == true);
        var span = await Call("set_node_properties", new { nodeId = children[1], properties = new { gridColumnSpan = 2, gridRowSpan = 2 } });
        Assert.NotEqual(true, span.IsError);
        var spanRevision = span.StructuredContent!.Value.GetProperty("revision").GetInt64();
        var spanLayout = await Call("get_screen_layout", new { includeRenderNodes = true, limit = 50, screenId = distributionScreen, revision = spanRevision });
        Assert.NotEqual(true, spanLayout.IsError);
        var spanBoxes = spanLayout.StructuredContent!.Value.GetProperty("boxes").EnumerateArray().ToArray();
        Assert.Equal(1, spanBoxes.Single(box => box.GetProperty("objectId").GetGuid() == children[1]).GetProperty("gridColumn").GetInt32());
        Assert.Equal(50d, spanBoxes.Single(box => box.GetProperty("objectId").GetGuid() == children[0]).GetProperty("bounds").GetProperty("y").GetDouble());
        var spanCapture = await Call("render_screen", new { screenId = distributionScreen, revision = spanRevision });
        Assert.NotEqual(true, spanCapture.IsError);
        Assert.Single(spanCapture.Content.OfType<ImageContentBlock>());
    }
}
