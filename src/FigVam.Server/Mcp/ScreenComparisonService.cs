using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Layout;
using FigVam.VisualCompare;

namespace FigVam.Server.Mcp;

public sealed record ScreenComparisonRequest(
    Guid? ScreenId = null, Guid? PreviewSessionId = null, long? PreviewSessionVersion = null,
    long? Revision = null, string? Theme = null, Guid? ExternalAssetId = null,
    string ReferenceSide = "External", string? ExpectedExternalSha256 = null,
    string? ExternalImageBase64 = null, string? ContentType = null);

public sealed record ComparisonNode(Guid NodeId, string? Name, Guid SurfaceId, LayoutRect Bounds);
public sealed record ComparisonMotion(Rect Bounds, int Dx, int Dy, int SupportingBlocks, int MatchedPixels,
    double Confidence, IReadOnlyList<ComparisonNode> PreviewNodes);
public sealed record ComparisonResidual(Rect Bounds, int Pixels);
public sealed record ScreenComparisonReceipt(Guid ScreenId, long Revision, string Theme, int Width, int Height,
    Guid? PreviewSessionId, long? PreviewSessionVersion, string ReferenceSide, Guid? ExternalAssetId,
    string ExternalSha256, int ExactChangedPixels, int ChangedPixels, int MotionExplainedPixels, int ResidualPixels,
    int TotalMotionRegions, int TotalResidualRegions, bool MotionAnalysisLimited,
    IReadOnlyList<ComparisonMotion> Motions, IReadOnlyList<ComparisonResidual> Residuals, IReadOnlyList<string> FontDiagnostics)
{
    public IReadOnlyList<LayoutDiagnostic> RenderDiagnostics { get; init; } = [];
    public int AntialiasingPixels { get; init; }
}
public sealed record PreviewComparisonResponse(ScreenComparisonReceipt Comparison, string PreviewPngBase64,
    string ExternalPngBase64, string MotionPngBase64);

internal sealed record ScreenCompareResult(string Code, ScreenComparisonReceipt? Receipt = null,
    byte[]? PreviewPng = null, byte[]? ExternalPng = null, byte[]? MotionPng = null, string? Detail = null);

public sealed class ScreenComparisonService(IDocumentStructureQueries queries, IDocumentAssets assets,
    PreviewSessionStore sessions, IScreenCaptureService capture, IDocumentAuthorization authorization)
{
    // Bounded CPU work independent of Chromium's own capture concurrency.
    internal const int MaximumPixels = 4_000_000;
    private readonly SemaphoreSlim slots = new(1, 1);

    internal static bool IsStaticScreenshot(DocumentAsset asset) =>
        asset.ContentType is "image/png" or "image/jpeg" or "image/webp" && asset.IsAnimated != true;

    internal async Task<ScreenCompareResult> CompareAsync(McpDocumentGrant grant, PreviewSessionOwner owner,
        ScreenComparisonRequest request, byte[]? transientImage, bool includeMap, bool includeBoth, CancellationToken ct)
    {
        if (request.ReferenceSide is not ("External" or "Preview") ||
            request.Theme is not (null or "Light" or "Dark") ||
            request.PreviewSessionId.HasValue != request.PreviewSessionVersion.HasValue ||
            request.PreviewSessionVersion < 0 || request.Revision < 0 ||
            request.ScreenId == Guid.Empty || request.PreviewSessionId == Guid.Empty || request.ExternalAssetId == Guid.Empty ||
            request.ExternalAssetId.HasValue == (transientImage is not null))
            return new("INVALID_COMPARISON_REQUEST");

        var actor = owner.Actor;
        if (!await authorization.CanReadAsync(actor, grant.DocumentId, ct)) return new("FORBIDDEN");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var acquired = false;
        try
        {
            await slots.WaitAsync(token);
            acquired = true;
            Guid screenId;
            long revision;
            int width, height;
            string theme;
            PreviewSessionSnapshot? snapshot = null;
            if (request.PreviewSessionId is Guid sessionId)
            {
                var state = await sessions.GetAsync(grant.DocumentId, sessionId, owner, token);
                if (state.State is not { } current) return new(state.Code);
                if (current.Version != request.PreviewSessionVersion) return new("PREVIEW_VERSION_CONFLICT");
                snapshot = current;
                var selection = current.Preview.Session.Selection;
                screenId = selection.ScreenId;
                revision = current.Preview.Revision;
                theme = selection.Theme.ToString();
                if (request.ScreenId is Guid supplied && supplied != screenId ||
                    request.Revision is long requested && requested != revision ||
                    request.Theme is not null && request.Theme != theme)
                    return new("PREVIEW_SESSION_MISMATCH");
                if (!AllowedSize(selection.Viewport.Width, selection.Viewport.Height)) return new("IMAGE_TOO_LARGE");
                width = (int)Math.Ceiling(selection.Viewport.Width);
                height = (int)Math.Ceiling(selection.Viewport.Height);
            }
            else
            {
                if (request.ScreenId is not Guid id) return new("INVALID_COMPARISON_REQUEST");
                screenId = id;
                var screen = await queries.QueryAsync(grant.DocumentId, new("screen", id, Fields: "dimensions", Revision: request.Revision), actor, token);
                if (screen.Response is not { } response) return new(screen.Code);
                revision = response.Revision;
                var size = response.Items.Single().Dimensions!;
                if (!AllowedSize(size.Width, size.Height)) return new("IMAGE_TOO_LARGE");
                width = (int)Math.Ceiling(size.Width);
                height = (int)Math.Ceiling(size.Height);
                theme = request.Theme ?? "Light";
            }

            // Read the saved image at the same revision as the screenshot. Uploads
            // supplied for this request are never written to the document or journal.
            DocumentAsset external;
            byte[] externalBytes;
            if (request.ExternalAssetId is Guid assetId)
            {
                var read = await assets.ReadAsync(grant.DocumentId, assetId, actor, revision, cancellationToken: token);
                if (read.Content is not { } content) return new(read.Code);
                external = content.Asset;
                externalBytes = content.Content;
            }
            else
            {
                externalBytes = transientImage!;
                var metadata = (request.ContentType is null
                    ? new[] { "image/png", "image/jpeg", "image/webp" }
                    : new[] { request.ContentType })
                    .Where(type => type is "image/png" or "image/jpeg" or "image/webp")
                    .Select(type => SafeRasterImage.Inspect(Guid.NewGuid(), type, externalBytes)).FirstOrDefault(asset => asset is not null);
                if (metadata is null) return new("INVALID_COMPARISON_IMAGE");
                external = metadata;
            }
            if (!IsStaticScreenshot(external)) return new("INVALID_COMPARISON_IMAGE");
            if (request.ExpectedExternalSha256 is not null &&
                !string.Equals(request.ExpectedExternalSha256, external.Sha256, StringComparison.OrdinalIgnoreCase))
                return new("COMPARISON_REFERENCE_CHANGED");
            if (width != external.Width || height != external.Height)
                return new("COMPARISON_SIZE_MISMATCH", Detail: $"Preview: {width}×{height}; external: {external.Width}×{external.Height}.");

            ScreenCaptureResult rendered;
            if (snapshot is not null)
            {
                var session = snapshot.Preview.Session;
                var values = session.Values.ToDictionary(p => p.Key, p =>
                    session.IsSensitiveTextInput(p.Key) && p.Value is not null ? new string('•', p.Value.Length) : p.Value);
                rendered = await capture.CaptureAsync(grant, revision, session, values, token, new ScreenCaptureOverrides(PartStates: snapshot.PartStates) { MeasureComparisonGeometry = true },
                    snapshot.Preview.OverlaySurfaces, snapshot.Preview.PlaygroundAnchorId is not null ? snapshot.Preview.Data : null);
            }
            else rendered = await capture.CaptureWithOverridesAsync(grant, screenId, revision,
                new ScreenCaptureOverrides { MeasureComparisonGeometry = true }, token, theme, width, height);
            if (rendered.Png is not { } previewPng) return new(rendered.Code);
            if (rendered.Width != width || rendered.Height != height || rendered.Theme != theme) return new("CAPTURE_FAILED");
            var previewAsset = SafeRasterImage.InspectCapture(previewPng);
            if (previewAsset is null) return new("CAPTURE_FAILED");
            var previewRgba = SafeRasterImage.DecodeRgba(previewAsset, previewPng, token);
            var externalRgba = SafeRasterImage.DecodeRgba(external, externalBytes, token);
            if (previewRgba is null || externalRgba is null) return new("INVALID_COMPARISON_IMAGE");
            var previewRgb = CompositeWhite(previewRgba);
            var externalRgb = CompositeWhite(externalRgba);
            var externalIsReference = request.ReferenceSide == "External";
            var actualRgb = externalIsReference ? previewRgb : externalRgb;
            var targetRgb = externalIsReference ? externalRgb : previewRgb;
            var result = ScreenComparison.Compare(new(width, height, actualRgb), new(width, height, targetRgb), ct: token, geometry: rendered.ComparisonGeometry);
            var summary = result.Summary;
            var motions = summary.Motions.Select(m => new ComparisonMotion(m.Bounds, m.Dx, m.Dy, m.SupportingBlocks,
                m.MatchedPixels, m.Confidence, FindCandidates(rendered.LayoutNodes,
                    externalIsReference ? m.Bounds : m.Bounds.Translate(m.Dx, m.Dy)))).ToArray();
            var receipt = new ScreenComparisonReceipt(screenId, revision, theme, width, height, request.PreviewSessionId,
                request.PreviewSessionVersion, request.ReferenceSide, request.ExternalAssetId, external.Sha256,
                summary.ExactChangedPixels, summary.ChangedPixels, summary.MotionExplainedPixels, summary.ResidualPixels,
                summary.TotalMotionRegions, summary.TotalResidualRegions, summary.MotionAnalysisLimited,
                motions, summary.Residuals.Select(r => new ComparisonResidual(r.Bounds, r.Pixels)).ToArray(), rendered.FontDiagnostics) { RenderDiagnostics = rendered.RenderDiagnostics, AntialiasingPixels = summary.AntialiasingPixels };
            var map = includeMap ? ComparisonMap.Draw(width, height, actualRgb, result, token) : null;
            var externalPng = includeBoth ? SafeRasterImage.EncodeRgbaPng(width, height, OpaqueRgba(externalRgb), token) : null;
            token.ThrowIfCancellationRequested();
            if (!await authorization.CanReadAsync(actor, grant.DocumentId, token) || grant.CaptureRevoked.IsCancellationRequested)
                return new("FORBIDDEN");
            if (request.PreviewSessionId is Guid existing)
            {
                var latest = await sessions.GetAsync(grant.DocumentId, existing, owner, token);
                if (latest.State is not { } current || current.Version != request.PreviewSessionVersion)
                    return new(latest.State is null ? latest.Code : "PREVIEW_VERSION_CONFLICT");
            }
            return new("OK", receipt, includeBoth ? previewPng : null, externalPng, map);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return new(grant.CaptureRevoked.IsCancellationRequested ? "FORBIDDEN" : "COMPARISON_TIMEOUT"); }
        finally { if (acquired) slots.Release(); }
    }

    private static bool AllowedSize(double width, double height) =>
        HeadlessPreviewCapture.IsCaptureSizeAllowed(width, height) &&
        Math.Ceiling(width) * Math.Ceiling(height) <= MaximumPixels;

    internal static byte[] CompositeWhite(byte[] rgba)
    {
        var rgb = new byte[rgba.Length / 4 * 3];
        for (int p = 0, q = 0; p < rgba.Length; p += 4, q += 3)
            for (var c = 0; c < 3; c++)
                rgb[q + c] = (byte)((rgba[p + c] * rgba[p + 3] + 255 * (255 - rgba[p + 3]) + 127) / 255);
        return rgb;
    }

    internal static byte[] OpaqueRgba(byte[] rgb)
    {
        var rgba = new byte[rgb.Length / 3 * 4];
        for (int p = 0, q = 0; p < rgb.Length; p += 3, q += 4)
        {
            rgb.AsSpan(p, 3).CopyTo(rgba.AsSpan(q, 3));
            rgba[q + 3] = 255;
        }
        return rgba;
    }

    internal static IReadOnlyList<ComparisonNode> FindCandidates(IReadOnlyList<ScreenCaptureNode> nodes, Rect region)
    {
        double Overlap(LayoutRect b) => Math.Max(0, Math.Min(b.X + b.Width, region.Right) - Math.Max(b.X, region.X)) *
            Math.Max(0, Math.Min(b.Y + b.Height, region.Bottom) - Math.Max(b.Y, region.Y));
        return nodes.Select(n => (Node: n, Area: Overlap(n.Bounds))).Where(x => x.Area > 0)
            .OrderByDescending(x => x.Area / (x.Node.Bounds.Width * x.Node.Bounds.Height + region.Width * region.Height - x.Area))
            .ThenBy(x => x.Node.NodeId).Take(4)
            .Select(x => new ComparisonNode(x.Node.NodeId, x.Node.Name, x.Node.SurfaceId, x.Node.Bounds)).ToArray();
    }
}
