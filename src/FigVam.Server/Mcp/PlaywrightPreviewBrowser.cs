using FigVam.Domain.Layout;
using System.Text.Json;
using System.ComponentModel;
using Microsoft.Playwright;
using FigVam.Domain.Documents;
using FigVam.Server.Documents;
using FigVam.Application.Documents;
using FigVam.VisualCompare;

namespace FigVam.Server.Mcp;

internal sealed class PreviewBrowserUnavailableException : Exception { }

// No live document endpoints or credentials are exposed to Chromium. The only
// external requests admitted are exact validated font URLs belonging to this snapshot;
// the bounded SSRF-protected downloader supplies ephemeral bytes without redirects.
public sealed class PlaywrightPreviewBrowser(ILogger<PlaywrightPreviewBrowser> logger) : IAsyncDisposable
{
    private const string Origin = "https://figvam-render.invalid/";
    private readonly SemaphoreSlim lifecycle = new(1);
    private IPlaywright? playwright;
    private IBrowser? browser;

    internal async Task<IBrowser> GetBrowserAsync(CancellationToken ct)
    {
        await lifecycle.WaitAsync(ct);
        try
        {
            if (browser is { IsConnected: true }) return browser;
            if (browser is not null)
            {
                try { await browser.CloseAsync(); } catch (PlaywrightException) { }
                browser = null;
            }
            try
            {
                playwright ??= await Playwright.CreateAsync();
                browser = await playwright.Chromium.LaunchAsync(new()
                {
                    Headless = true,
                    // PNG capture must not encode the display's RGB/BGR subpixel order.
                    Args = ["--disable-lcd-text"],
                    Timeout = 15000,
                    ChromiumSandbox = true
                });
                return browser;
            }
            catch (Exception error) when (error is PlaywrightException or IOException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
            {
                // Log only a fixed classification of launch errors, never the
                // capture snapshot, document data, browser arguments or credentials.
                var category = error is Win32Exception { NativeErrorCode: 13 or 5 } or UnauthorizedAccessException ? "PermissionDenied" :
                    error is Win32Exception { NativeErrorCode: 2 } || error.Message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase) ? "ExecutableMissing" :
                    error.Message.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ? "LaunchTimeout" :
                    error.Message.Contains("sandbox", StringComparison.OrdinalIgnoreCase) ? "Sandbox" :
                    error.Message.Contains("Target page, context or browser has been closed", StringComparison.OrdinalIgnoreCase) ? "BrowserClosed" : "Other";
                logger.LogWarning("Server Chromium launch failed ({Category}, {ExceptionType}). Native error: {NativeError}.",
                    category, error.GetType().Name, (error as Win32Exception)?.NativeErrorCode);
                playwright?.Dispose();
                playwright = null;
                throw new PreviewBrowserUnavailableException();
            }
        }
        finally { lifecycle.Release(); }
    }

    public async Task<byte[]> ScreenshotAsync(string snapshot, int width, int height, CancellationToken ct)
        => (await ScreenshotWithFontsAsync(snapshot, width, height, [], ct)).Png;

    internal async Task<(byte[] Png, IReadOnlyList<string> FontDiagnostics, IReadOnlyList<DesignTextMeasurement> TextMeasurements, IReadOnlyList<LayoutDiagnostic> RenderDiagnostics, IReadOnlyList<AntialiasGeometryRegion> Geometry, IReadOnlyList<BrowserGeometryRegion> Regions)> ScreenshotWithFontsAsync(
        string snapshot, int width, int height, IReadOnlyCollection<string> externalFontUrls, CancellationToken ct, bool measureText = false, bool comparisonGeometry = false, int density = 1)
    {
        var allowed = externalFontUrls.Where(ExternalFontSource.IsAllowed).ToHashSet(StringComparer.Ordinal);
        using var fontDownloader = new ExternalImageDownloader();
        var instance = await GetBrowserAsync(ct);
        ct.ThrowIfCancellationRequested();
        await using var context = await instance.NewContextAsync(new()
        {
            ViewportSize = new() { Width = width, Height = height },
            DeviceScaleFactor = density,
            ColorScheme = ColorScheme.Light,
            ReducedMotion = ReducedMotion.Reduce,
            ServiceWorkers = ServiceWorkerPolicy.Block,
            AcceptDownloads = false
        });
        context.SetDefaultTimeout(30000);
        var files = new Dictionary<string, (string Path, string ContentType)>(StringComparer.Ordinal);
        var root = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        foreach (var name in new[] { "document-renderer.css", "headless-preview.js" })
            files.Add(Origin + name, (Path.Combine(root, name), name.EndsWith(".css") ? "text/css" : "text/javascript"));
        foreach (var chunk in FigVam.Server.Editor.FrontendAssets.Chunks())
            files.Add(Origin + Path.GetFileName(chunk), (chunk, "text/javascript"));
        var template = await File.ReadAllTextAsync(Path.Combine(root, "render.html"), ct);
        const string marker = "<!-- FIGVAM_RENDER_SNAPSHOT -->";
        if (!template.Contains(marker, StringComparison.Ordinal)) throw new InvalidOperationException("Missing render snapshot marker.");
        // System.Text.Json's default encoder escapes HTML-sensitive characters.
        var html = template.Replace(marker, snapshot, StringComparison.Ordinal);
        await context.RouteAsync("**/*", async route =>
        {
            if (route.Request.Method == "GET" && route.Request.Url == Origin + "render.html")
                await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = html });
            else if (route.Request.Method == "GET" && files.TryGetValue(route.Request.Url, out var file))
                await route.FulfillAsync(new() { ContentType = file.ContentType, Path = file.Path });
            else if (route.Request.Method == "GET" && allowed.Contains(route.Request.Url) && ExternalFontSource.IsAllowed(route.Request.Url))
            {
                // No original request headers are forwarded. No permissions, cookie,
                // or document access tokens can cross this boundary.
                try
                {
                    var (_, bytes) = await fontDownloader.DownloadFontAsync(route.Request.Url, ct);
                    if (bytes is not null && SafeFontAsset.Inspect(Guid.NewGuid(), "font/woff2", bytes) is not null)
                        await route.FulfillAsync(new() { ContentType = "font/woff2", BodyBytes = bytes,
                            Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*", ["X-Content-Type-Options"] = "nosniff" } });
                    else await route.AbortAsync();
                }
                catch (OperationCanceledException) { await route.AbortAsync(); }
            }
            else await route.AbortAsync();
        }).WaitAsync(ct);
        var page = await context.NewPageAsync().WaitAsync(ct);
        await page.Mouse.MoveAsync(-1, -1).WaitAsync(ct);
        await page.GotoAsync(Origin + "render.html").WaitAsync(ct);
        await page.WaitForFunctionAsync("() => document.documentElement.dataset.renderStatus === 'ready' || document.documentElement.dataset.renderStatus === 'failed'").WaitAsync(ct);
        if (await page.Locator("html").GetAttributeAsync("data-render-status").WaitAsync(ct) != "ready")
        {
            var code = await page.Locator("html").GetAttributeAsync("data-render-error").WaitAsync(ct);
            logger.LogWarning("Render page failed in phase {Phase}.", code is "SNAPSHOT" or "DOM" or "IMAGES" or "FONTS" or "LAYOUT" ? code : "UNKNOWN");
            throw new InvalidOperationException("Render page preparation failed.");
        }
        var diagnostics = await page.EvaluateAsync<string[]>("() => JSON.parse(document.documentElement.dataset.fontDiagnostics || '[]')").WaitAsync(ct);
        var renderJson = await page.EvaluateAsync<string>("() => document.documentElement.dataset.renderDiagnostics || '[]'").WaitAsync(ct);
        var renderDiagnostics = JsonSerializer.Deserialize<LayoutDiagnostic[]>(renderJson, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        if (measureText)
        {
            // Read native scroll metrics of the actual plain Text surface after fonts
            // and layout are ready. Clamp/transform cases are explicitly unsupported.
            // No text content or computed HTML leaves the browser.
            // Keep the Playwright boundary string-valued and deserialize the
            // typed, text-free measurements explicitly on the server.
            var json = await page.EvaluateAsync<string>("""
                () => JSON.stringify(Array.from(document.querySelectorAll('[data-visual-node][data-semantic-role="Text"]')).map(wrapper => {
                  const surface = wrapper.querySelector(':scope > .visual-surface');
                  const id = wrapper.dataset.visualNode;
                  if (!surface || !id || !surface.getClientRects().length) return null;
                  for (let element = surface; element; element = element.parentElement) {
                    const css = getComputedStyle(element);
                    if (css.visibility === 'hidden' || css.display === 'none' || Number(css.opacity) === 0) return null;
                    if (css.transform !== 'none') return {NodeId:id, Status:'NotEvaluated', ExtraWidth:0, ExtraHeight:0, Intentional:false};
                  }
                  const css = getComputedStyle(surface);
                  // Measure the actual native line layout without clipping. The clone is
                  // removed immediately and does not change document state.
                  const probe = surface.cloneNode(true);
                  Object.assign(probe.style,{position:'absolute',inset:'auto',left:'0',top:'0',width:css.whiteSpace==='pre'?'max-content':css.width,height:'auto',maxHeight:'none',minHeight:'0',display:'block',webkitLineClamp:'unset',overflow:'visible',visibility:'hidden'});
                  wrapper.append(probe);
                  const natural = probe.getBoundingClientRect();
                  const contentWidth = Math.max(natural.width, probe.scrollWidth);
                  const contentHeight = natural.height;
                  probe.remove();
                  if (css.webkitLineClamp !== 'none' && css.webkitLineClamp !== '') return {NodeId:id, Status:'NotEvaluated', ExtraWidth:0, ExtraHeight:0, Intentional:true, ContentWidth:contentWidth, ContentHeight:contentHeight};
                  const extraWidth = Math.max(0, surface.scrollWidth - surface.clientWidth);
                  const extraHeight = Math.max(0, surface.scrollHeight - surface.clientHeight);
                  return {NodeId:id, Status:'Measured', ExtraWidth:extraWidth, ExtraHeight:extraHeight,
                    Intentional: surface.dataset.intentionalTextLimit === 'true', ContentWidth:contentWidth, ContentHeight:contentHeight};
                }).filter(Boolean))
                """).WaitAsync(ct);
            DesignTextMeasurement[] measurements;
            try
            {
                measurements = JsonSerializer.Deserialize<DesignTextMeasurement[]>(json)
                    ?? throw new InvalidOperationException("Text measurement is missing.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("Text measurement has an invalid shape.");
            }
            return ([], diagnostics, measurements, renderDiagnostics, [], []);
        }
        var png = await page.ScreenshotAsync(new()
        {
            Type = ScreenshotType.Png, Scale = density == 1 ? ScreenshotScale.Css : ScreenshotScale.Device,
            Animations = ScreenshotAnimations.Disabled, Caret = ScreenshotCaret.Hide
        }).WaitAsync(ct);
        IReadOnlyList<BrowserGeometryRegion> regions = [];
        IReadOnlyList<AntialiasGeometryRegion> geometry = [];
        if (comparisonGeometry || density > 1)
        {
            try
            {
                regions = await MeasureGeometryRegionsAsync(page, width, height, ct);
                int highDensity = ComparisonGeometryCapture.Density(width, height);
                if (comparisonGeometry && density == 1 && highDensity > 1 && regions.Count > 0 && diagnostics.Length == 0 && externalFontUrls.Count == 0)
                {
                    // Optional additional capture, with its own budget. Same authorized
                    // immutable snapshot and CSS viewport. No upload limit is relaxed.
                    using var optional = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    optional.CancelAfter(TimeSpan.FromSeconds(15));
                    var high = await ScreenshotWithFontsAsync(snapshot, width, height, externalFontUrls,
                        optional.Token, density: highDensity);
                    if (high.FontDiagnostics.Count == 0)
                        geometry = ComparisonGeometryCapture.Build(high.Png, width, height, highDensity,
                            regions, high.Regions, optional.Token);
                }
            }
            catch (Exception ex) when (ex is PlaywrightException or IOException or InvalidOperationException or
                ArgumentException or TimeoutException or JsonException or NotSupportedException or OverflowException ||
                ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                // Capture and comparison still succeed with the established 5x5 fallback.
                logger.LogDebug("Optional comparison geometry unavailable ({ExceptionType}).", ex.GetType().Name);
            }
        }
        ct.ThrowIfCancellationRequested();
        return (png, diagnostics, [], renderDiagnostics, geometry, regions);
    }

    private static async Task<IReadOnlyList<BrowserGeometryRegion>> MeasureGeometryRegionsAsync(IPage page, int width, int height, CancellationToken ct)
    {
        var json = await page.EvaluateAsync<string>("""
            ({width,height}) => JSON.stringify(Array.from(document.querySelectorAll(
              '[data-visual-node][data-semantic-role="Text"],[data-visual-node][data-semantic-role="Button"],[data-visual-node][data-semantic-role="Line"]'
            )).slice(0,256).map((wrapper,index) => {
              const surface = wrapper.querySelector(':scope > .visual-surface');
              if (!surface || !surface.getClientRects().length) return null;
              const parse = color => {
                const m = /^rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)$/.exec(color);
                return m ? {rgb:(Number(m[1])<<16)|(Number(m[2])<<8)|Number(m[3]),alpha:m[4]===undefined?1:Number(m[4])} : null;
              };
              let background=null;
              for (let e=surface;e;e=e.parentElement) {
                const css=getComputedStyle(e);
                if (css.visibility!=='visible' || css.display==='none' || Number(css.opacity)!==1 ||
                  css.transform!=='none' || css.filter!=='none' || css.mixBlendMode!=='normal' ||
                  css.backgroundImage!=='none' || css.boxShadow!=='none') return null;
                if (background===null) {
                  const value=parse(css.backgroundColor);
                  if (!value || value.alpha!==0 && value.alpha!==1) return null;
                  if (value.alpha===1) background=value.rgb;
                }
              }
              if (background===null) return null;
              const css=getComputedStyle(surface);
              const role=wrapper.dataset.semanticRole;
              let foreground, bounds, margin=2;
              if (role==='Line') {
                const line=surface.querySelector('svg > line');
                if (!line || line.parentElement.children.length!==1) return null;
                const lineCss=getComputedStyle(line);
                foreground=parse(lineCss.stroke);
                if (Number(lineCss.strokeOpacity)!==1) return null;
                bounds=line.getBoundingClientRect();
                margin+=Math.ceil(Number.parseFloat(lineCss.strokeWidth)/2);
              } else {
                if (surface.children.length!==0 || !surface.textContent?.trim() || css.textShadow!=='none') return null;
                foreground=parse(css.color);
                bounds=surface.getBoundingClientRect();
                // For native buttons ignore surrounding borders and icons.
                if (role==='Button' && (css.borderTopWidth!=='0px' || css.borderLeftWidth!=='0px' ||
                  css.borderBottomWidth!=='0px' || css.borderRightWidth!=='0px')) {
                  const range=document.createRange();range.selectNodeContents(surface);
                  bounds=range.getBoundingClientRect();
                }
              }
              if (!foreground || foreground.alpha!==1 || foreground.rgb===background || !Number.isFinite(margin)) return null;
              const x=Math.max(0,Math.floor(bounds.x)-margin),y=Math.max(0,Math.floor(bounds.y)-margin);
              const right=Math.min(width,Math.ceil(bounds.right)+margin),bottom=Math.min(height,Math.ceil(bounds.bottom)+margin);
              if (right<=x || bottom<=y) return null;
              return { nodeId:wrapper.dataset.visualNode+'@'+index,x,y,width:right-x,height:bottom-y,
                foregroundRgb:foreground.rgb,backgroundRgb:background };
            }).filter(Boolean))
            """, new { width, height }).WaitAsync(ct);
        return JsonSerializer.Deserialize<BrowserGeometryRegion[]>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
    }

    internal async Task<byte[]> ScreenshotAssetAsync(byte[] content, string contentType, int width, int height, CancellationToken ct)
    {
        var instance = await GetBrowserAsync(ct);
        await using var context = await instance.NewContextAsync(new()
        {
            ViewportSize = new() { Width = width, Height = height },
            DeviceScaleFactor = 1, ServiceWorkers = ServiceWorkerPolicy.Block, AcceptDownloads = false
        });
        context.SetDefaultTimeout(15000);
        const string html = """
            <!doctype html><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src 'self'; style-src 'unsafe-inline'">
            <style>html,body{margin:0;width:100%;height:100%;overflow:hidden}img{display:block;width:100%;height:100%;object-fit:contain}</style>
            <img src="/asset">
            """;
        await context.RouteAsync("**/*", async route =>
        {
            if (route.Request.Method == "GET" && route.Request.Url == Origin + "asset-preview")
                await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = html });
            else if (route.Request.Method == "GET" && route.Request.Url == Origin + "asset")
                await route.FulfillAsync(new() { ContentType = contentType, BodyBytes = content, Headers = new Dictionary<string, string> { ["X-Content-Type-Options"] = "nosniff" } });
            else await route.AbortAsync();
        }).WaitAsync(ct);
        var page = await context.NewPageAsync().WaitAsync(ct);
        await page.GotoAsync(Origin + "asset-preview").WaitAsync(ct);
        await page.Locator("img").EvaluateAsync("image => image.decode()").WaitAsync(ct);
        return await page.ScreenshotAsync(new() { Type = ScreenshotType.Png, Scale = ScreenshotScale.Css,
            Animations = ScreenshotAnimations.Disabled, OmitBackground = true }).WaitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync();
        try
        {
            if (browser is not null)
                try { await browser.CloseAsync(); } catch (PlaywrightException) { }
            playwright?.Dispose();
        }
        finally { lifecycle.Release(); lifecycle.Dispose(); }
    }
}
