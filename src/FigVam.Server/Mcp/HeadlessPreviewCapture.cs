using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Mcp;

// All browser inputs are read through revision-pinned, authorized document queries.
public sealed class HeadlessPreviewCapture(IConfiguration configuration,
    IDocumentStructureQueries queries, IDocumentTokenQueries tokens, IDocumentAssets assets,
    IDocumentPreviewFactory previews, PlaywrightPreviewBrowser browser, ILogger<HeadlessPreviewCapture> logger) : IScreenCaptureService
{
    private readonly SemaphoreSlim slots = new(Math.Clamp(configuration.GetValue("Mcp:RenderConcurrency", 2), 1, 16));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<(ScreenCaptureResult Capture, long? Revision)> CaptureAssetAsync(McpDocumentGrant grant, Guid assetId,
        int maxSize, long? revision, Guid? versionId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var acquired = false;
        try
        {
            await slots.WaitAsync(token);
            acquired = true;
            var read = await assets.ReadAsync(grant.DocumentId, assetId, new DocumentActor(grant.UserId), revision, versionId, token);
            if (read.Content is not { } asset) return (new(read.Code), read.Revision);
            if (!DocumentAssetValidator.IsImageContentType(asset.Asset.ContentType) || asset.Asset.Width <= 0 || asset.Asset.Height <= 0)
                return (new("INVALID_IMAGE_ASSET"), read.Revision);
            var scale = Math.Min(1d, (double)maxSize / Math.Max(asset.Asset.Width, asset.Asset.Height));
            var width = Math.Max(1, (int)Math.Round(asset.Asset.Width * scale));
            var height = Math.Max(1, (int)Math.Round(asset.Asset.Height * scale));
            var bytes = await browser.ScreenshotAssetAsync(asset.Content, asset.Asset.ContentType, width, height, token);
            token.ThrowIfCancellationRequested();
            return (ScreenCaptureResult.FromPng(bytes), read.Revision);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return (new(grant.CaptureRevoked.IsCancellationRequested ? "ACCESS_DENIED" : "CAPTURE_TIMEOUT"), null); }
        catch (PreviewBrowserUnavailableException) { return (new("RENDER_UNAVAILABLE"), null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Playwright.PlaywrightException or InvalidOperationException or TimeoutException)
        {
            logger.LogWarning("Render capture failed ({CaptureKind}, {ExceptionType}).", "Asset", error.GetType().Name);
            return (new("CAPTURE_FAILED"), null);
        }
        finally { if (acquired) slots.Release(); }
    }

    public async Task<ScreenCaptureResult> CaptureAsync(McpDocumentGrant grant, Guid screenId, long revision,
        CancellationToken ct, string? theme = null, int width = 0, int height = 0)
        => await CaptureWithOverridesAsync(grant, screenId, revision, new(), ct, theme, width, height);

    public async Task<ScreenCaptureResult> CaptureWithOverridesAsync(McpDocumentGrant grant, Guid screenId, long revision,
        ScreenCaptureOverrides overrides, CancellationToken ct, string? theme = null, int width = 0, int height = 0)
    {
        var actor = new DocumentActor(grant.UserId);
        var info = await queries.QueryAsync(grant.DocumentId, new("screen", screenId, Fields: "dimensions", Revision: revision), actor, ct);
        if (info.Response is null) return new(info.Code);
        var dimensions = info.Response.Items.Single().Dimensions!;
        var preview = await previews.CreateAsync(grant.DocumentId, revision,
            new(screenId, null, null, theme == "Dark" ? TokenTheme.Dark : TokenTheme.Light,
                new(width == 0 ? dimensions.Width : width, height == 0 ? dimensions.Height : height)), actor, ct);
        if (preview.Preview is not { } state) return new(preview.Code);
        return await CaptureAsync(grant, revision, state.Session, state.Session.Values, ct, overrides);
    }

    public async Task<ScreenCaptureResult> CaptureDesignAsync(McpDocumentGrant grant, Guid screenId, long revision, CancellationToken ct, string? theme = null)
    {
        var info = await queries.QueryAsync(grant.DocumentId, new("screen", screenId, Fields: "dimensions", Revision: revision), new DocumentActor(grant.UserId), ct);
        if (info.Response is null) return new(info.Code);
        return await CaptureCoreAsync(grant, revision, screenId, info.Response.Items.Single().Dimensions!, theme == "Dark" ? TokenTheme.Dark : TokenTheme.Light, null, new Dictionary<Guid, string?>(), ct, designDataPreview: true);
    }

    internal static bool IsCaptureSizeAllowed(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height) &&
        width >= 1 && height >= 1 && width <= 4096 && height <= 4096 &&
        Math.Ceiling(width) * Math.Ceiling(height) <= 4 * 1024 * 1024;

    // Keep the interface signature explicit: the isolated-document overload
    // must not accidentally fall through to IScreenCaptureService's default
    // RENDER_UNAVAILABLE implementation for ordinary runtime captures.
    Task<ScreenCaptureResult> IScreenCaptureService.CaptureAsync(McpDocumentGrant grant, long revision,
        PreviewSession session, IReadOnlyDictionary<Guid, string?> values, CancellationToken ct,
        ScreenCaptureOverrides? runtimeOverrides, IReadOnlyList<OverlaySurfaceLayout>? overlaySurfaces)
        => CaptureAsync(grant, revision, session, values, ct, runtimeOverrides, overlaySurfaces);

    Task<ScreenCaptureResult> IScreenCaptureService.CaptureAsync(McpDocumentGrant grant, long revision,
        PreviewSession session, IReadOnlyDictionary<Guid, string?> values, CancellationToken ct,
        ScreenCaptureOverrides? runtimeOverrides, IReadOnlyList<OverlaySurfaceLayout>? overlaySurfaces, DocumentPreviewData? isolated)
        => CaptureAsync(grant, revision, session, values, ct, runtimeOverrides, overlaySurfaces, isolated);

    public async Task<ScreenCaptureResult> CaptureAsync(McpDocumentGrant grant, long revision, PreviewSession session,
        IReadOnlyDictionary<Guid, string?> values, CancellationToken ct, ScreenCaptureOverrides? runtimeOverrides = null,
        IReadOnlyList<OverlaySurfaceLayout>? overlaySurfaces = null, DocumentPreviewData? isolated = null)
    {
        var screen = session.Selection.ScreenId;
        if (runtimeOverrides?.PartStates is { Count: > 0 } requestedStates)
        {
            foreach (var state in requestedStates)
            {
                if (!session.IsInteractiveNode(state.NodeId))
                    return new("PREVIEW_NODE_UNAVAILABLE", StateDiagnostic: new("PREVIEW_NODE_UNAVAILABLE",
                        state.NodeId, state.Role, state.TabId, "State target is not on an interactive Preview surface."));
            }
        }
        return await CaptureCoreAsync(grant, revision, screen, new ScreenDimensions(session.Selection.Viewport.Width, session.Selection.Viewport.Height), session.Selection.Theme, session, values, ct, runtimeOverrides, overlaySurfaces, isolated);
    }

    private async Task<ScreenCaptureResult> CaptureCoreAsync(McpDocumentGrant grant, long revision, Guid screen,
        ScreenDimensions dimensions, TokenTheme theme, PreviewSession? session, IReadOnlyDictionary<Guid, string?> values,
        CancellationToken ct, ScreenCaptureOverrides? runtimeOverrides = null, IReadOnlyList<OverlaySurfaceLayout>? overlaySurfaces = null,
        DocumentPreviewData? isolated = null, bool designDataPreview = false)
    {
        var actor = new DocumentActor(grant.UserId);
        if (!IsCaptureSizeAllowed(dimensions.Width, dimensions.Height))
            return new("IMAGE_TOO_LARGE");
        var width = (int)Math.Ceiling(dimensions.Width);
        var height = (int)Math.Ceiling(dimensions.Height);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var acquired = false;
        try
        {
            await slots.WaitAsync(token);
            acquired = true;
            var profile = await queries.ReadProfileAsync(grant.DocumentId, revision, actor, token);
            var manifest = await assets.ListAsync(grant.DocumentId, actor, revision, cancellationToken: token);
            if (profile.Response is null || manifest.Response is null) return new("CAPTURE_FAILED");

            var tokenItems = new List<DesignToken>();
            int total;
            do
            {
                var page = await tokens.ListAsync(grant.DocumentId, revision, tokenItems.Count, 100, actor, token);
                if (page.Response is not { } response) return new(page.Code);
                tokenItems.AddRange(response.Items);
                total = response.Total;
                if (!response.Items.Any() && tokenItems.Count < total) return new("CAPTURE_FAILED");
            } while (tokenItems.Count < total);

            var surfaces = new List<object>();
            var captureNodes = new List<ScreenCaptureNode>();
            var referenced = new HashSet<Guid>();
            var fillPaints = DesignTokenValidator.ResolveValues(tokenItems, theme, TokenType.Fill);
            foreach (var (id, index) in (overlaySurfaces?.Select(s => s.ScreenId) ?? (session is null ? new[] { screen } : session.Overlays.Prepend(screen))).Select((id, index) => (id, index)))
            {
                var surfaceLayout = overlaySurfaces?[index];
                var surfaceId = surfaceLayout?.InstanceId ?? (index == 0 ? Guid.Empty : session!.OverlayInstances[index - 1].Id);
                var scoped = session?.ForSurface(surfaceId);
                var surfaceDimensions = surfaceLayout is null ? dimensions : new ScreenDimensions(surfaceLayout.Bounds.Width, surfaceLayout.Bounds.Height);
                var nodes = new List<StructureItem>();
                var boxes = new List<LayoutBox>();
                var overrides = new List<ScreenLayoutOverride>();
                List<StructureItem>? renderNodes = null;
                if (isolated is null)
                do
                {
                    var page = await queries.QueryAsync(grant.DocumentId, new("nodes", Offset: nodes.Count, Limit: 100,
                        Fields: "kind,properties,name,parentId,childCount,canContainChildren", ScreenId: id, Revision: revision), actor, token);
                    if (page.Response is not { } response) return new(page.Code);
                    nodes.AddRange(response.Items);
                    total = response.Total;
                    if (!response.Items.Any() && nodes.Count < total) return new("CAPTURE_FAILED");
                } while (nodes.Count < total);
                do
                {
                    var page = designDataPreview
                        ? await queries.ReadScreenLayoutAsync(grant.DocumentId, new(id, revision, boxes.Count, 100, Theme: theme) { DesignDataPreview = true }, actor, token)
                        : isolated is not null
                        ? isolated.ReadSessionLayout(session!, revision, id, surfaceId, boxes.Count, 100, runtimeOverrides?.PartStates)
                        : await queries.ReadScreenLayoutAsync(grant.DocumentId, new(id, revision, boxes.Count, 100,
                        surfaceDimensions, index == 0 ? session!.Selection.VariantId : null, session!.Selection.DatasetId, theme)
                    {
                        SplitRatios = scoped!.SplitRatiosFor(id, index == 0 ? session!.Selection.VariantId : null),
                        TabSelections = runtimeOverrides?.TabSelections ?? scoped!.TabSelections(),
                        NumericValues = runtimeOverrides?.NumericValues ?? scoped!.NumericValues(),
                        ToggleValues = scoped!.ToggleValues(),
                        TextValues = scoped!.TextInputValues(),
                        TabHeaderStates = runtimeOverrides?.TabHeaderStates,
                        ControlPartStates = runtimeOverrides?.ControlPartStates,
                        SemanticPartStates = surfaceLayout?.Interactive == true || surfaceLayout is null && index == session!.Overlays.Count
                            ? ControlPartStateOverride.ForSurface(runtimeOverrides?.PartStates, surfaceId)?.Where(state => session!.IsNodeOnScreen(id, state.NodeId)).ToArray() : null,
                        PreviewSession = scoped,
                        PreviewSurfaceId = surfaceLayout?.ContentSource == "ControlTemplatePart" ? surfaceLayout.InstanceId : null
                    }, actor, token);
                    if (page.Response is not { } response) return new(page.Code, StateDiagnostic: page.StateDiagnostic);
                    boxes.AddRange(response.Boxes);
                    overrides.AddRange(response.Overrides ?? []);
                    if (response.RenderNodes is not null) (renderNodes ??= []).AddRange(response.RenderNodes);
                    total = response.Total;
                    if (!response.Boxes.Any() && boxes.Count < total) return new("CAPTURE_FAILED");
                } while (boxes.Count < total);
                if (renderNodes is not null) nodes = renderNodes;
                var names = nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First().Name);
                foreach (var box in boxes)
                {
                    if (!names.TryGetValue(box.ObjectId, out var name)) continue;
                    var bounds = box.ViewportBounds ?? box.Bounds;
                    if ((box.ViewportClip ?? box.Clip) is { } clip)
                    {
                        var left = Math.Max(bounds.X, clip.X);
                        var top = Math.Max(bounds.Y, clip.Y);
                        bounds = new(left, top, Math.Min(bounds.X + bounds.Width, clip.X + clip.Width) - left,
                            Math.Min(bounds.Y + bounds.Height, clip.Y + clip.Height) - top);
                    }
                    if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                    if (surfaceLayout is not null)
                        bounds = bounds with { X = bounds.X + surfaceLayout.Bounds.X, Y = bounds.Y + surfaceLayout.Bounds.Y };
                    captureNodes.Add(new(box.ObjectId, name, surfaceId, bounds));
                }
                referenced.UnionWith(nodes.SelectMany(n => n.Properties?.Values ?? Enumerable.Empty<NodePropertyValue>())
                    .Concat(overrides.SelectMany(o => o.Properties.Values)).OfType<NodeAssetValue>().Select(v => v.AssetId));
                // Resolve only the effective active fill list. Overrides may remove or
                // replace the base list; disabled layers never need image bytes.
                var appearanceOverrides = overrides.GroupBy(o => o.NodeId).ToDictionary(g => g.Key,
                    g => g.SelectMany(o => o.Properties).GroupBy(p => p.Key).ToDictionary(p => p.Key, p => p.Last().Value));
                foreach (var node in nodes)
                {
                    var value = appearanceOverrides.GetValueOrDefault(node.Id)?.GetValueOrDefault("fills")
                        ?? node.Properties?.GetValueOrDefault("fills");
                    if (value is not NodeFillsValue fills) continue;
                    foreach (var layer in fills.Layers.Where(l => l.Enabled))
                    {
                        var paint = layer.Paint;
                        if (layer.TokenId is { } tokenId)
                            paint = (fillPaints.GetValueOrDefault(tokenId) as FillValue)?.Paint;
                        if (paint is ImagePaint image) referenced.Add(image.AssetId);
                    }
                }
                surfaces.Add(new { screen = id, theme = theme.ToString(), nodes, boxes, overrides, surfaceLayout, values = scoped is null ? values : scoped.PublicValues });
            }
            referenced.UnionWith(manifest.Response.Fonts.SelectMany(f => f.Faces).Select(f => f.AssetId).OfType<Guid>());
            var assetData = new Dictionary<Guid, string>();
            foreach (var id in referenced)
            {
                var asset = await assets.ReadAsync(grant.DocumentId, id, actor, revision, cancellationToken: token);
                if (asset.Content is null) return new(asset.Code);
                assetData[id] = Convert.ToBase64String(asset.Content.Content);
            }

            var snapshot = JsonSerializer.Serialize(new { documentId = grant.DocumentId, revision, width, height, theme = theme.ToString(), surfaces,
                fonts = manifest.Response.Fonts,
                kinds = profile.Response.Kinds, tokens = tokenItems, assets = manifest.Response.Assets, assetData, values, designDataPreview }, Json);
            var urls = manifest.Response.Fonts.SelectMany(f => f.Faces).Select(f => f.ExternalUrl).OfType<string>().ToArray();
            var (png, fontDiagnostics, measurements, renderDiagnostics, geometry, _) = await browser.ScreenshotWithFontsAsync(
                snapshot, width, height, urls, token, runtimeOverrides?.MeasureText == true, runtimeOverrides?.MeasureComparisonGeometry == true);
            token.ThrowIfCancellationRequested();
            if (runtimeOverrides?.MeasureText == true)
                return new ScreenCaptureResult("OK", Width: width, Height: height, Theme: theme.ToString())
                { FontDiagnostics = fontDiagnostics, TextMeasurements = measurements, RenderDiagnostics = renderDiagnostics };
            var result = ScreenCaptureResult.FromPng(png) with { Theme = theme.ToString(), FontDiagnostics = fontDiagnostics, LayoutNodes = captureNodes, RenderDiagnostics = renderDiagnostics, ComparisonGeometry = geometry };
            if (result.Png is null) return result;
            return result.Width == width && result.Height == height ? result : new("CAPTURE_FAILED");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(grant.CaptureRevoked.IsCancellationRequested ? "ACCESS_DENIED" : "CAPTURE_TIMEOUT");
        }
        catch (PreviewBrowserUnavailableException) { return new("RENDER_UNAVAILABLE"); }
        catch (System.TimeoutException) { return new("CAPTURE_TIMEOUT"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Playwright.PlaywrightException or InvalidOperationException or FormatException)
        {
            logger.LogWarning("Render capture failed ({CaptureKind}, {ExceptionType}).", "Screen", error.GetType().Name);
            return new("CAPTURE_FAILED");
        }
        finally { if (acquired) slots.Release(); }
    }
}
