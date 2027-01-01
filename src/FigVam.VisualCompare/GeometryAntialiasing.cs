namespace FigVam.VisualCompare;

// Coverage is the area-averaged high-density renderer mask, in screen coordinates.
// The colors are known to the renderer; no inferred foreground or global fuzz.
public sealed record AntialiasGeometryRegion(Rect Bounds, int ForegroundRgb, int BackgroundRgb, float[] Coverage);

internal static class GeometryAntialiasing
{
    internal const byte Unknown = 0, Residual = 1, Antialiasing = 3;
    private static readonly double[] Linear = Enumerable.Range(0, 256).Select(v =>
    {
        double x = v / 255d;
        return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4);
    }).ToArray();

    // Only evaluate regions known to be LCD-vs-neutral candidates. The existing
    // classifier remains applicable to screenshots without reliable geometry.
    internal static byte[]? Analyze(RgbScreen a, RgbScreen b, byte[] mask,
        IReadOnlyList<AntialiasGeometryRegion>? regions, CancellationToken ct)
    {
        if (regions is null || regions.Count == 0) return null;
        var decisions = new byte[mask.Length];
        foreach (var region in regions)
        {
            ct.ThrowIfCancellationRequested();
            Rect r = region.Bounds;
            if (r.Width <= 0 || r.Height <= 0 || r.X < 0 || r.Y < 0 || r.Right > a.Width || r.Bottom > a.Height ||
                (long)r.Width * r.Height != region.Coverage.Length) continue;
            bool changed = false;
            for (int y = r.Y; y < r.Bottom && !changed; y++)
                changed = mask.AsSpan(y * a.Width + r.X, r.Width).Contains((byte)1);
            if (changed) EvaluateRegion(a, b, mask, region, decisions, ct);
        }
        return decisions;
    }

    private static void EvaluateRegion(RgbScreen a, RgbScreen b, byte[] mask, AntialiasGeometryRegion geometry,
        byte[] decisions, CancellationToken ct)
    {
        var r = geometry.Bounds;
        int w = r.Width, h = r.Height, n = w * h;
        var f = Channels(geometry.ForegroundRgb);
        var bg = Channels(geometry.BackgroundRgb);
        var encoded = new CoverageProjection(f, bg, false);
        var linear = new CoverageProjection(f, bg, true);
        if (!encoded.Valid || !linear.Valid) return;
        var delta = new double[n];
        var encodedA = new double[n];
        var encodedB = new double[n];
        var opposing = new bool[n];
        var outOfColor = new bool[n];
        bool chromatic = false, changed = false;
        double massA = 0, massB = 0;
        var channelMassDelta = new double[3];
        for (int y = 0; y < h; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, screen = (r.Y + y) * a.Width + r.X + x, p = screen * 3;
                int dr = b.Pixels[p] - a.Pixels[p], dg = b.Pixels[p + 1] - a.Pixels[p + 1], db = b.Pixels[p + 2] - a.Pixels[p + 2];
                opposing[i] = Math.Min(dr, Math.Min(dg, db)) < -2 && Math.Max(dr, Math.Max(dg, db)) > 2;
                chromatic |= opposing[i] && mask[screen] == 1;
                changed |= mask[screen] == 1;
                encodedA[i] = encoded.Project(a.Pixels, p); encodedB[i] = encoded.Project(b.Pixels, p);
                massA += encodedA[i]; massB += encodedB[i];
                for (int c = 0; c < 3; c++)
                    if (Math.Abs(f[c] - bg[c]) >= 24)
                        channelMassDelta[c] += (double)(b.Pixels[p + c] - a.Pixels[p + c]) / (f[c] - bg[c]);
                delta[i] = linear.Project(a.Pixels, p) - linear.Project(b.Pixels, p);
                // Channels with known identical foreground/background color are
                // still required to stay within their physically possible range.
                outOfColor[i] = !encoded.WithinRange(a.Pixels, p) || !encoded.WithinRange(b.Pixels, p);
            }
        }
        if (!changed) return;
        var band = Dilate(Dilate(geometry.Coverage.Select(x => x > .005f && x < .995f).ToArray(), w, h), w, h);
        if (!chromatic)
        {
            // A grayscale renderer may change gamma/compositing, rather than
            // produce chromatic fringes. Require a single coherent coverage
            // transfer for the whole region in each image; do not fit each pixel.
            if (outOfColor.Any(x => x) ||
                FitCoverage(a, r, geometry.Coverage, f, bg, encoded, linear, ct) is not { } fittedA ||
                FitCoverage(b, r, geometry.Coverage, f, bg, encoded, linear, ct) is not { } fittedB)
                return;
            var loss = ComponentMassChanges(geometry.Coverage, fittedA, fittedB, w, h, ct);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, p = (r.Y + y) * a.Width + r.X + x;
                    if (mask[p] == 1) decisions[p] = band[i] && !loss[i] ? Antialiasing : Residual;
                }
            return;
        }
        // A real recolor or a missing stroke must not be averaged into AA.
        double blockBudget = Math.Max(.4, .02 * Math.Max(massA, massB));
        var chromaBalance = Enumerable.Range(0, 3).Where(c => Math.Abs(f[c] - bg[c]) >= 24)
            .Select(c => channelMassDelta[c]).ToArray();
        // LCD fringes redistribute channel coverage along an edge; persistent
        // chromatic bias across the entire element is a real color change,
        // even when mean scalar coverage is nearly identical.
        bool blockMassChanged = Math.Abs(massA - massB) > blockBudget ||
            (chromaBalance.Length > 1 && chromaBalance.Max() - chromaBalance.Min() > blockBudget);
        var componentLoss = ComponentMassChanges(geometry.Coverage, encodedA, encodedB, w, h, ct);
        var fine = Gaussian(delta, w, h, .75, ct);
        var coarse = Gaussian(delta, w, h, 1.5, ct);
        for (int y = 0; y < h; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, p = (r.Y + y) * a.Width + r.X + x;
                if (mask[p] != 1) continue; // motion always has priority
                bool safe = !blockMassChanged && !componentLoss[i] && !outOfColor[i] && band[i] &&
                    Math.Abs(delta[i]) <= .10 && Math.Abs(fine[i]) <= .075 && Math.Abs(coarse[i]) <= .05 &&
                    HasNeighbour(opposing, w, h, x, y);
                decisions[p] = safe ? Antialiasing : Residual;
            }
        }
    }

    private static double[]? FitCoverage(RgbScreen image, Rect r, float[] nominal,
        int[] f, int[] bg, CoverageProjection encoded, CoverageProjection linear, CancellationToken ct)
    {
        foreach (bool linearBlend in new[] { false, true })
        {
            var projection = linearBlend ? linear : encoded;
            var ratios = new List<double>();
            var observed = new double[nominal.Length];
            for (int y = 0; y < r.Height; y++)
            {
                ct.ThrowIfCancellationRequested();
                for (int x = 0; x < r.Width; x++)
                {
                    int i = y * r.Width + x, p = ((r.Y + y) * image.Width + r.X + x) * 3;
                    double value = observed[i] = projection.Project(image.Pixels, p);
                    if (nominal[i] is > .08f and < .92f && value is > .025 and < .985)
                        ratios.Add(Math.Log(value) / Math.Log(nominal[i]));
                }
            }
            if (ratios.Count < 3) continue;
            ratios.Sort();
            double gamma = Math.Clamp(ratios[ratios.Count / 2], .65, 1.5);
            bool compatible = true;
            for (int y = 0; y < r.Height && compatible; y++)
            {
                ct.ThrowIfCancellationRequested();
                for (int x = 0; x < r.Width && compatible; x++)
                {
                    int i = y * r.Width + x, p = ((r.Y + y) * image.Width + r.X + x) * 3;
                    double alpha = Math.Pow(nominal[i], gamma);
                    for (int c = 0; c < 3; c++)
                    {
                        double predicted = linearBlend ? ToSrgb(Linear[bg[c]] + alpha * (Linear[f[c]] - Linear[bg[c]])) * 255
                            : bg[c] + alpha * (f[c] - bg[c]);
                        if (Math.Abs(image.Pixels[p + c] - predicted) > 8) { compatible = false; break; }
                    }
                    observed[i] = Math.Pow(observed[i], 1 / gamma);
                }
            }
            if (compatible) return observed;
        }
        return null;
    }

    private static double ToSrgb(double x) => x <= .0031308 ? 12.92 * x : 1.055 * Math.Pow(x, 1 / 2.4) - .055;

    private static int[] Channels(int rgb) => [(rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255];

    private sealed class CoverageProjection(int[] foreground, int[] background, bool linear)
    {
        private readonly double[] bg = background.Select(v => linear ? Linear[v] : v / 255d).ToArray();
        private readonly double[] d = foreground.Zip(background, (f, b) => linear ? Linear[f] - Linear[b] : (f - b) / 255d).ToArray();
        private readonly double denominator = foreground.Zip(background, (f, b) => linear ? Linear[f] - Linear[b] : (f - b) / 255d).Sum(x => x * x);
        internal bool Valid => denominator > .005;
        internal double Project(byte[] pixels, int p)
        {
            double dot = 0;
            for (int c = 0; c < 3; c++)
                dot += ((linear ? Linear[pixels[p + c]] : pixels[p + c] / 255d) - bg[c]) * d[c];
            return Math.Clamp(dot / denominator, 0, 1);
        }
        internal bool WithinRange(byte[] pixels, int p)
        {
            for (int c = 0; c < 3; c++)
                if (pixels[p + c] < Math.Min(foreground[c], background[c]) - 8 ||
                    pixels[p + c] > Math.Max(foreground[c], background[c]) + 8) return false;
            return true;
        }
    }

    private static bool HasNeighbour(bool[] a, int w, int h, int x, int y)
    {
        for (int v = Math.Max(0, y - 1); v <= Math.Min(h - 1, y + 1); v++)
            for (int u = Math.Max(0, x - 1); u <= Math.Min(w - 1, x + 1); u++)
                if (a[v * w + u]) return true;
        return false;
    }

    private static bool[] Dilate(bool[] a, int w, int h)
    {
        var result = new bool[a.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                result[p] = a[p] || (x > 0 && a[p - 1]) || (x + 1 < w && a[p + 1]) ||
                    (y > 0 && a[p - w]) || (y + 1 < h && a[p + w]);
            }
        return result;
    }

    private static bool[] ComponentMassChanges(float[] coverage, double[] a, double[] b, int w, int h, CancellationToken ct)
    {
        int n = coverage.Length;
        var visited = new bool[n];
        var guard = new bool[n];
        var haloStamp = new int[n];
        int stamp = 0;
        var component = new List<int>();
        var halo = new List<int>();
        for (int p = 0; p < n; p++)
        {
            if (p % w == 0) ct.ThrowIfCancellationRequested();
            if (visited[p] || coverage[p] <= .04f) continue;
            component.Clear(); halo.Clear(); stamp++;
            visited[p] = true; component.Add(p);
            for (int i = 0; i < component.Count; i++)
            {
                int v = component[i], x = v % w, y = v / w;
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                    {
                        int q = ny * w + nx;
                        if (!visited[q] && coverage[q] > .04f) { visited[q] = true; component.Add(q); }
                        if (Math.Abs(nx - x) + Math.Abs(ny - y) <= 1 && haloStamp[q] != stamp)
                        { haloStamp[q] = stamp; halo.Add(q); }
                    }
            }
            double ma = 0, mb = 0;
            foreach (int q in halo) { ma += a[q]; mb += b[q]; }
            if (Math.Abs(ma - mb) > Math.Max(.35, .15 * Math.Max(ma, mb)))
                foreach (int q in halo) guard[q] = true;
        }
        return guard;
    }

    // Small separable Gaussian windows; reflect at the measured region boundary.
    private static double[] Gaussian(double[] data, int w, int h, double sigma, CancellationToken ct)
    {
        int radius = (int)Math.Round(4 * sigma);
        var kernel = Enumerable.Range(-radius, 2 * radius + 1).Select(i => Math.Exp(-.5 * i * i / (sigma * sigma))).ToArray();
        double total = kernel.Sum();
        for (int i = 0; i < kernel.Length; i++) kernel[i] /= total;
        var temp = new double[data.Length]; var result = new double[data.Length];
        for (int y = 0; y < h; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < w; x++)
                for (int k = -radius; k <= radius; k++)
                    temp[y * w + x] += kernel[k + radius] * data[y * w + Reflect(x + k, w)];
        }
        for (int y = 0; y < h; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < w; x++)
                for (int k = -radius; k <= radius; k++)
                    result[y * w + x] += kernel[k + radius] * temp[Reflect(y + k, h) * w + x];
        }
        return result;
    }

    private static int Reflect(int p, int n)
    {
        int k = (p % (2 * n) + 2 * n) % (2 * n);
        return k < n ? k : 2 * n - 1 - k;
    }
}
