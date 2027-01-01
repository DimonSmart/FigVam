using FigVam.VisualCompare;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace FigVam.Server.Mcp;

// Internal only; the raw high-density PNG and geometry never enter the document,
// asset library or public response. Limits are independent of uploaded rasters.
internal sealed record BrowserGeometryRegion(string NodeId, int X, int Y, int Width, int Height,
    int ForegroundRgb, int BackgroundRgb)
{
    internal Rect Bounds => new(X, Y, Width, Height);
}

internal static class ComparisonGeometryCapture
{
    internal const int MaximumPixels = 24 * 1024 * 1024;
    internal const int MaximumDimension = 8192;
    internal const int MaximumEncodedBytes = 8 * 1024 * 1024;

    internal static int Density(int width, int height) =>
        new[] { 8, 4, 2 }.FirstOrDefault(d => (long)width * height * d * d <= MaximumPixels &&
            width * d <= MaximumDimension && height * d <= MaximumDimension, 1);

    internal static IReadOnlyList<AntialiasGeometryRegion> Build(byte[] png, int width, int height, int density,
        IReadOnlyList<BrowserGeometryRegion> normal, IReadOnlyList<BrowserGeometryRegion> high, CancellationToken ct)
    {
        if (density < 2 || width <= 0 || height <= 0 || density != Density(width, height) ||
            png.Length is < 24 or > MaximumEncodedBytes ||
            !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return [];
        int highWidth = width * density, highHeight = height * density;
        if (ImageCodecs.DetectFormat(png) != ImageFormat.Png ||
            !ImageCodecs.TryReadInfo(png, out var info) || info.Width != highWidth || info.Height != highHeight ||
            info.FrameCount != 1) return [];
        var rgba = new byte[checked(highWidth * highHeight * 4)];
        if (!ImageCodecs.TryDecodeInto(png, rgba, 0, PixelFormat.Rgba32, cancellationToken: ct)) return [];

        var regions = normal.Where(r => high.Contains(r) && r.X >= 0 && r.Y >= 0 && r.Width > 0 && r.Height > 0 &&
            r.Bounds.Right <= width && r.Bounds.Bottom <= height).Take(256).ToArray();
        var result = new List<AntialiasGeometryRegion>();
        foreach (var spec in regions)
        {
            ct.ThrowIfCancellationRequested();
            // Overlapping or uncertain style regions are deliberately left to
            // existing comparison, rather than assigning contradictory masks.
            if (regions.Any(other => !ReferenceEquals(other, spec) && Intersects(other.Bounds, spec.Bounds))) continue;
            var coverage = Project(rgba, highWidth, spec, density, ct);
            if (coverage is not null) result.Add(new(spec.Bounds, spec.ForegroundRgb, spec.BackgroundRgb, coverage));
        }
        return result;
    }

    private static bool Intersects(Rect a, Rect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    private static float[]? Project(byte[] rgba, int highWidth, BrowserGeometryRegion region, int density, CancellationToken ct)
    {
        static int[] Channels(int rgb) => [(rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255];
        var f = Channels(region.ForegroundRgb); var b = Channels(region.BackgroundRgb);
        var d = f.Zip(b, (x, y) => x - y).ToArray();
        double denominator = d.Sum(x => x * x);
        if (denominator < 24 * 24) return null;
        var coverage = new float[region.Width * region.Height];
        bool foregroundFound = false, backgroundFound = false;
        for (int y = 0; y < region.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < region.Width; x++)
            {
                double sum = 0;
                for (int dy = 0; dy < density; dy++)
                    for (int dx = 0; dx < density; dx++)
                    {
                        int p = (((region.Y + y) * density + dy) * highWidth + (region.X + x) * density + dx) * 4;
                        if (rgba[p + 3] != 255) return null;
                        double dot = 0;
                        for (int c = 0; c < 3; c++) dot += (rgba[p + c] - b[c]) * d[c];
                        double a = Math.Clamp(dot / denominator, 0, 1);
                        // Flat-color evidence must explain the captured samples.
                        // A gradient, image, different color or overlapping shape
                        // invalidates this region; it is never blindly masked.
                        for (int c = 0; c < 3; c++)
                            if (Math.Abs(rgba[p + c] - (b[c] + a * d[c])) > 8) return null;
                        foregroundFound |= a > .6; backgroundFound |= a < .02;
                        sum += a;
                    }
                coverage[y * region.Width + x] = (float)(sum / (density * density));
            }
        }
        return foregroundFound && backgroundFound ? coverage : null;
    }
}
