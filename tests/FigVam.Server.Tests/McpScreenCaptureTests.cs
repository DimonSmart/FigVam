using FigVam.Server.Mcp;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using Microsoft.Extensions.Configuration;
using Microsoft.Playwright;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;

namespace FigVam.Server.Tests;

public sealed class McpScreenCaptureTests
{
    [Fact]
    public void PngValidationRejectsInvalidAndOversizedPayloads()
    {
        Assert.Equal("IMAGE_TOO_LARGE", ScreenCaptureResult.FromPng(new byte[ScreenCaptureResult.MaxPngBytes + 1]).Code);
        Assert.Equal("CAPTURE_FAILED", ScreenCaptureResult.FromPng([1, 2, 3]).Code);
        foreach (var bytes in DocumentAssetTests.InvalidPngs())
            Assert.Equal("CAPTURE_FAILED", ScreenCaptureResult.FromPng(bytes).Code);
        // Standard sRGB chunk written by browser encoders (rendering intent 0).
        var browserPng = DocumentAssetTests.Png(extra: Convert.FromHexString("000000017352474200AECE1CE9"));
        Assert.Equal("OK", ScreenCaptureResult.FromPng(browserPng).Code);
    }

    [Fact]
    public async Task BrowserReturnsPropertyDiagnosticsWithoutRejectingThePng()
    {
        await using var renderer = new PlaywrightPreviewBrowser(NullLogger<PlaywrightPreviewBrowser>.Instance);
        var screen = Guid.NewGuid();
        var icon = Guid.NewGuid();
        // Deliberately simulate a renderer/catalog mismatch after model projection.
        // The screenshot is still useful, but the missing icon must not be silent.
        var snapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            documentId = Guid.NewGuid(), fonts = Array.Empty<object>(), assets = Array.Empty<object>(), tokens = Array.Empty<object>(),
            assetData = new { }, values = new { },
            kinds = new[] { new { kind = "Icon", semanticRole = "Icon", canContainChildren = false, previewEvents = Array.Empty<int>(),
                properties = new { iconName = new { type = "string" } } } },
            surfaces = new[] { new { screen, theme = "Light",
                nodes = new[] { new { id = icon, parentId = screen, kind = "Icon", properties = new { iconName = new { type = "string", value = "not-a-real-icon" } } } },
                boxes = new[] { new { objectId = screen, bounds = new { x = 0, y = 0, width = 32, height = 32 } },
                    new { objectId = icon, bounds = new { x = 1, y = 1, width = 24, height = 24 } } } } }
        });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var result = await renderer.ScreenshotWithFontsAsync(snapshot, 32, 32, [], cancellation.Token);
        Assert.Equal("OK", ScreenCaptureResult.FromPng(result.Png).Code);
        var diagnostic = Assert.Single(result.RenderDiagnostics);
        Assert.Equal("RENDER_PROPERTY_ISSUE", diagnostic.Code);
        Assert.Equal(icon, diagnostic.ObjectId);
        Assert.Equal("iconName", diagnostic.Property);
        Assert.DoesNotContain("not-a-real-icon", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScreenComparisonCaptureUsesNeutralGrayscaleAntialiasingAndKnownGeometry()
    {
        await using var renderer = new PlaywrightPreviewBrowser(NullLogger<PlaywrightPreviewBrowser>.Instance);
        const int width = 320, height = 96;
        var screen = Guid.NewGuid();
        var text = Guid.NewGuid();
        var line = Guid.NewGuid();
        var snapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            documentId = Guid.NewGuid(), fonts = Array.Empty<object>(), assets = Array.Empty<object>(), tokens = Array.Empty<object>(),
            assetData = new { }, values = new { },
            kinds = new object[] { new { kind = "Text", semanticRole = "Text", canContainChildren = false, previewEvents = Array.Empty<int>(),
                properties = new { text = new { type = "String" }, textColor = new { type = "Color" },
                    fontSize = new { type = "Number" }, backgroundColor = new { type = "Color" } } },
                new { kind = "Line", semanticRole = "Line", canContainChildren = false, previewEvents = Array.Empty<int>(),
                    properties = new { strokeColor = new { type = "Color" }, strokeWidth = new { type = "Number" }, lineDirection = new { type = "String" } } } },
            surfaces = new[] { new { screen, theme = "Light",
                nodes = new object[] { new { id = text, parentId = screen, kind = "Text", properties = new
                {
                    text = new { type = "string", value = "Ant Design — UI Kit" },
                    textColor = new { type = "color", red = 0, green = 0, blue = 0, alpha = 255 },
                    backgroundColor = new { type = "color", red = 255, green = 255, blue = 255, alpha = 255 },
                    fontSize = new { type = "number", value = 24 }
                } }, new { id = line, parentId = screen, kind = "Line", properties = new {
                    strokeColor = new { type = "color", red = 0, green = 0, blue = 0, alpha = 255 },
                    strokeWidth = new { type = "number", value = 1 },
                    lineDirection = new { type = "string", value = "Horizontal" } } } },
                boxes = new[] { new { objectId = screen, bounds = new { x = 0, y = 0, width, height } },
                    new { objectId = text, bounds = new { x = 8, y = 8, width = width - 16, height = 48 } },
                    new { objectId = line, bounds = new { x = 20, y = 70, width = 240, height = 12 } } } } }
        });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var captured = await renderer.ScreenshotWithFontsAsync(snapshot, width, height, [], cancellation.Token, comparisonGeometry: true);
        Assert.Equal(2, captured.Geometry.Count);
        Assert.All(captured.Geometry, region => Assert.Contains(region.Coverage, value => value == 0));
        Assert.Contains(captured.Geometry.SelectMany(region => region.Coverage), value => value > 0 && value < 1);
        var png = captured.Png;
        var image = SafeRasterImage.InspectCapture(png);
        Assert.NotNull(image);
        var rgba = SafeRasterImage.DecodeRgba(image, png, cancellation.Token);
        Assert.NotNull(rgba);

        // A neutral text sample must have only neutral pixels, but retain
        // intermediate coverage levels rather than disabling antialiasing.
        var intermediate = 0;
        for (var i = 0; i < rgba.Length; i += 4)
        {
            Assert.Equal(rgba[i], rgba[i + 1]);
            Assert.Equal(rgba[i], rgba[i + 2]);
            if (rgba[i] is > 0 and < 255) intermediate++;
        }
        Assert.True(intermediate > 0);
    }

    [Fact]
    public async Task BrowserIsReusedAndRecreatedAfterDisconnect()
    {
        await using var renderer = new PlaywrightPreviewBrowser(NullLogger<PlaywrightPreviewBrowser>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var first = await renderer.GetBrowserAsync(cancellation.Token);
        var second = await renderer.GetBrowserAsync(cancellation.Token);
        Assert.Same(first, second);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Disconnected += (_, _) => disconnected.TrySetResult();
        var cdp = await first.NewBrowserCDPSessionAsync();
        try { await cdp.SendAsync("Browser.crash").WaitAsync(cancellation.Token); }
        catch (PlaywrightException) { } // The browser may close before replying.
        await disconnected.Task.WaitAsync(cancellation.Token);
        Assert.False(first.IsConnected);
        var recovered = await renderer.GetBrowserAsync(cancellation.Token);
        Assert.NotSame(first, recovered);
        Assert.True(recovered.IsConnected);
    }

    [Fact]
    public async Task CancelledRequestDoesNotLaunchBrowser()
    {
        await using var renderer = new PlaywrightPreviewBrowser(NullLogger<PlaywrightPreviewBrowser>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.GetBrowserAsync(new CancellationToken(true)));
    }

    [Fact]
    public async Task ActiveCapturesRespectConcurrencyAndRevocationAndReleaseSlots()
    {
        await using var browser = new PlaywrightPreviewBrowser(NullLogger<PlaywrightPreviewBrowser>.Instance);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:RenderConcurrency"] = "2"
        }).Build();
        var assets = new BlockingAssets();
        // Exercise the same interface dispatch used by render_screen.
        IScreenCaptureService service = new HeadlessPreviewCapture(configuration, new TestQueries(), null!, assets, null!, browser, Microsoft.Extensions.Logging.Abstractions.NullLogger<HeadlessPreviewCapture>.Instance);
        var doc = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var firstGrant = new McpDocumentGrant(doc, "one");
        var secondGrant = new McpDocumentGrant(doc, "two");
        var thirdGrant = new McpDocumentGrant(doc, "three");
        var session = PreviewSession.Start(new([new(screen, [])], [], [], [],
            new(screen, null, null, TokenTheme.Light, new(100, 100))));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var secondCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var thirdCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        Task<ScreenCaptureResult> Capture(McpDocumentGrant grant, CancellationToken ct) =>
            service.CaptureAsync(grant, 1, session, session.Values, ct);

        var first = Capture(firstGrant, deadline.Token);
        Assert.Equal("one", await assets.Entered.Reader.ReadAsync(deadline.Token));
        var second = Capture(secondGrant, secondCancellation.Token);
        Assert.Equal("two", await assets.Entered.Reader.ReadAsync(deadline.Token));
        var third = Capture(thirdGrant, thirdCancellation.Token);
        Assert.False(assets.Entered.Reader.TryRead(out _));
        Assert.False(third.IsCompleted);

        firstGrant.CancelCapture();
        Assert.Equal("ACCESS_DENIED", (await first.WaitAsync(deadline.Token)).Code);
        Assert.Equal("three", await assets.Entered.Reader.ReadAsync(deadline.Token));
        secondCancellation.Cancel();
        thirdCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await second);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await third);
    }

    private sealed class BlockingAssets : IDocumentAssets
    {
        public Channel<string> Entered { get; } = Channel.CreateUnbounded<string>();

        public async Task<DocumentAssetsResult> ListAsync(Guid documentId, DocumentActor actor, long? revision = null,
            Guid? versionId = null, CancellationToken cancellationToken = default)
        {
            await Entered.Writer.WriteAsync(actor.Id, cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The capture should have been cancelled.");
        }

        public Task<DocumentAssetUsageResult> FindUsagesAsync(Guid documentId, Guid assetId, DocumentActor actor, CancellationToken cancellationToken = default, long? revision = null)
            => throw new NotSupportedException();

        public Task<DocumentAssetReadResult> ReadAsync(Guid documentId, Guid assetId, DocumentActor actor,
            long? revision = null, Guid? versionId = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class TestQueries : IDocumentStructureQueries
    {
        public Task<StructureQueryResult> QueryAsync(Guid documentId, StructureQuery query, DocumentActor actor,
            CancellationToken cancellationToken = default) => Task.FromResult(new StructureQueryResult("OK",
                new(documentId, 1, [new(query.ObjectId!.Value, "screen", Dimensions: new(100, 100))], 0, 1, 1)));

        public Task<DocumentProfileQueryResult> ReadProfileAsync(Guid documentId, long? revision, DocumentActor actor,
            CancellationToken cancellationToken = default) => Task.FromResult(new DocumentProfileQueryResult("OK",
                new(documentId, 1, PortableUiProfileReference.Current, [], [])));

        public Task<ScreenLayoutQueryResult> ReadScreenLayoutAsync(Guid documentId, ScreenLayoutQuery query,
            DocumentActor actor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
