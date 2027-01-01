using System.Text.Json.Serialization;

namespace FigVam.VisualCompare;

public readonly record struct Rect(int X, int Y, int Width, int Height)
{
    [JsonIgnore]
    public int Right => X + Width;
    [JsonIgnore]
    public int Bottom => Y + Height;

    public Rect Translate(int dx, int dy) => new(X + dx, Y + dy, Width, Height);
    public Rect Union(Rect other) => new(Math.Min(X, other.X), Math.Min(Y, other.Y),
        Math.Max(Right, other.Right) - Math.Min(X, other.X),
        Math.Max(Bottom, other.Bottom) - Math.Min(Y, other.Y));
}

// RGB8, row-major, already composited onto the same background in both images.
public sealed class RgbScreen
{
    internal byte[] Pixels { get; }
    public int Width { get; }
    public int Height { get; }

    public RgbScreen(int width, int height, byte[] rgb)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 4_000_000 ||
            (long)width * height * 3 != rgb.Length)
            throw new ArgumentException("Expected 1 to 4,000,000 RGB8 pixels with positive dimensions.");
        Width = width;
        Height = height;
        Pixels = rgb.ToArray();
    }
}

public sealed record MotionOptions(int Radius = 32, int Block = 24, int Stride = 12,
    int Tolerance = 8, int MaxRegions = 12, bool IncludeBlockVectors = false);
public sealed record MotionRegion(Rect Bounds, int Dx, int Dy, int SupportingBlocks,
    int MatchedPixels, double Confidence);
public sealed record DifferenceRegion(Rect Bounds, int Pixels);
public sealed record ComparisonSummary(int Width, int Height, int ExactChangedPixels, int ChangedPixels,
    int MotionExplainedPixels, int ResidualPixels, int TotalMotionRegions, int TotalResidualRegions,
    IReadOnlyList<MotionRegion> Motions, IReadOnlyList<DifferenceRegion> Residuals)
{
    public bool MotionAnalysisLimited { get; init; }
    public int AntialiasingPixels { get; init; }
}
// Block vectors are optional diagnostic evidence, not the compact agent payload.
public sealed record BlockVector(Rect Bounds, int Dx, int Dy);
// Mask: 0 unchanged within tolerance, 1 unexplained, 2 motion-supported, 3 likely antialiasing.
public sealed record ComparisonResult(ComparisonSummary Summary, byte[] Mask, IReadOnlyList<BlockVector> BlockVectors);

public static class ScreenComparison
{
    private readonly record struct Shift(int X, int Y);
    private sealed record Match(Rect Block, Shift Shift, double Confidence);
    private static int Distance(RgbScreen a, int x, int y, RgbScreen b, int u, int v)
    {
        int i = (y * a.Width + x) * 3, j = (v * b.Width + u) * 3;
        return Math.Max(Math.Abs(a.Pixels[i] - b.Pixels[j]),
            Math.Max(Math.Abs(a.Pixels[i + 1] - b.Pixels[j + 1]), Math.Abs(a.Pixels[i + 2] - b.Pixels[j + 2])));
    }

    // Exact 3x3 RGB patch fingerprints supply candidate offsets; flat patches
    // and very frequent patterns have too little information to vote.
    private sealed class PatchIndex
    {
        private readonly Dictionary<ulong, List<int>> _positions = new();
        private const int MaxOccurrences = 192;
        public bool Limited { get; private set; }
        public PatchIndex(RgbScreen image, CancellationToken ct)
        {
            for (int y = 1; y < image.Height - 1; y++)
            {
                ct.ThrowIfCancellationRequested();
                for (int x = 1; x < image.Width - 1; x++)
                {
                    if (!TryFingerprint(image, x, y, out ulong hash)) continue;
                    if (!_positions.TryGetValue(hash, out var positions))
                    {
                        if (_positions.Count >= 250_000) { Limited = true; _positions.Clear(); return; }
                        _positions[hash] = positions = new();
                    }
                    if (positions.Count <= MaxOccurrences) positions.Add(y * image.Width + x);
                }
            }
        }

        public IEnumerable<int> Find(ulong hash) =>
            _positions.TryGetValue(hash, out var p) && p.Count <= MaxOccurrences ? p : [];
    }

    private static bool TryFingerprint(RgbScreen image, int x, int y, out ulong hash)
    {
        hash = 14695981039346656037UL;
        int contrast = 0;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int p = ((y + dy) * image.Width + x + dx) * 3;
                contrast = Math.Max(contrast, Distance(image, x, y, image, x + dx, y + dy));
                for (int c = 0; c < 3; c++) hash = unchecked((hash ^ image.Pixels[p + c]) * 1099511628211UL);
            }
        return contrast >= 24;
    }

    private static bool Fits(RgbScreen image, Rect r) =>
        r.X >= 0 && r.Y >= 0 && r.Right <= image.Width && r.Bottom <= image.Height;

    private static (double Error, int Bad) Score(RgbScreen from, RgbScreen to, Rect block, Shift s, int threshold)
    {
        double sum = 0; int bad = 0;
        for (int y = block.Y; y < block.Bottom; y++)
            for (int x = block.X; x < block.Right; x++)
            {
                int d = Distance(from, x, y, to, x + s.X, y + s.Y);
                sum += d;
                if (d > threshold) bad++;
            }
        return (sum / (block.Width * block.Height), bad);
    }

    private static Match? FindMatch(RgbScreen from, RgbScreen to, Rect block, PatchIndex index, MotionOptions options)
    {
        var baseline = Score(from, to, block, default, options.Tolerance);
        if (baseline.Bad < 8 || baseline.Error < 1.5) return null;
        var votes = new Dictionary<Shift, int>();
        for (int y = Math.Max(1, block.Y + 1); y < Math.Min(from.Height - 1, block.Bottom - 1); y += 2)
            for (int x = Math.Max(1, block.X + 1); x < Math.Min(from.Width - 1, block.Right - 1); x += 2)
            {
                if (!TryFingerprint(from, x, y, out ulong hash)) continue;
                foreach (int p in index.Find(hash))
                {
                    var s = new Shift(p % to.Width - x, p / to.Width - y);
                    if (s == default || s.X * s.X + s.Y * s.Y > options.Radius * options.Radius ||
                        !Fits(to, block.Translate(s.X, s.Y))) continue;
                    votes[s] = votes.GetValueOrDefault(s) + 1;
                }
            }
        var best = votes.Where(v => v.Value >= 3).OrderByDescending(v => v.Value)
            .ThenBy(v => v.Key.X * v.Key.X + v.Key.Y * v.Key.Y).ThenBy(v => v.Key.Y).ThenBy(v => v.Key.X).Take(20)
            .Select(v => (v.Key, Score: Score(from, to, block, v.Key, options.Tolerance), Votes: v.Value))
            .OrderBy(v => v.Score.Error).ThenByDescending(v => v.Votes).ToArray();
        if (best.Length == 0) return null;
        var winner = best[0];
        // Strong improvement and near-identical whole block, not just a matching edge.
        if (winner.Score.Error > Math.Min(3.0, baseline.Error * .18) ||
            winner.Score.Bad > block.Width * block.Height * .08) return null;
        if (best.Length > 1 && best[1].Score.Error - winner.Score.Error < .7) return null;
        return new(block, winner.Key, 1 - winner.Score.Error / baseline.Error);
    }

    public static ComparisonResult Compare(RgbScreen actual, RgbScreen reference, MotionOptions? options = null, CancellationToken ct = default,
        IReadOnlyList<AntialiasGeometryRegion>? geometry = null)
    {
        options ??= new();
        if (actual.Width != reference.Width || actual.Height != reference.Height)
            throw new ArgumentException("Screens must have identical dimensions.");
        if (options.Radius is < 1 or > 128 || options.Block is < 12 or > 64 ||
            options.Stride < 4 || options.Stride > options.Block || options.Tolerance is < 0 or > 64 ||
            options.MaxRegions is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(options));

        int w = actual.Width, h = actual.Height;
        var mask = new byte[w * h]; int changed = 0, exactChanged = 0;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            if (x == 0) ct.ThrowIfCancellationRequested();
            int distance = Distance(actual, x, y, reference, x, y);
            if (distance > 0) exactChanged++;
            if (distance > options.Tolerance) { mask[y * w + x] = 1; changed++; }
        }
        if (changed == 0) return new(new(w, h, exactChanged, 0, 0, 0, 0, 0, [], []), mask, []);

        var referenceIndex = new PatchIndex(reference, ct);
        var actualIndex = new PatchIndex(actual, ct);
        if (referenceIndex.Limited || actualIndex.Limited)
        {
            int antialiasing = ClassifyAntialiasing(actual, reference, mask, geometry, ct);
            var unresolved = ResidualRegions(mask, w, h, options.Stride, ct);
            return new(new(w, h, exactChanged, changed, 0, changed - antialiasing, 0, unresolved.Count, [],
                unresolved.OrderByDescending(r => r.Pixels).Take(options.MaxRegions).ToArray())
                { MotionAnalysisLimited = true, AntialiasingPixels = antialiasing }, mask, []);
        }
        var matches = new List<Match>();
        for (int y = 0; y < h; y += options.Stride) for (int x = 0; x < w; x += options.Stride)
        {
            if (x == 0) ct.ThrowIfCancellationRequested();
            var block = new Rect(x, y, Math.Min(options.Block, w - x), Math.Min(options.Block, h - y));
            if (block.Width < 12 || block.Height < 12) continue;
            var forward = FindMatch(actual, reference, block, referenceIndex, options);
            if (forward is null) continue;
            var sx = forward.Shift.X; var sy = forward.Shift.Y;
            var reverse = FindMatch(reference, actual, block.Translate(sx, sy), actualIndex, options);
            if (reverse?.Shift != new Shift(-sx, -sy)) continue;
            matches.Add(forward);
        }

        var motions = new List<MotionRegion>();
        var blockVectors = new List<BlockVector>();
        // Flood-fill spatially connected blocks with the same integer offset.
        // Never merge distant occurrences solely because their vector agrees.
        var byShift = matches.GroupBy(m => m.Shift);
        foreach (var group in byShift)
        {
            var remaining = group.ToDictionary(m => (m.Block.X, m.Block.Y));
            int reach = (options.Block + options.Stride) / options.Stride;
            foreach (var seed in group)
            {
                ct.ThrowIfCancellationRequested();
                if (!remaining.Remove((seed.Block.X, seed.Block.Y))) continue;
                var cluster = new List<Match> { seed };
                for (int i = 0; i < cluster.Count; i++)
                {
                    var a = cluster[i].Block;
                    for (int dy = -reach; dy <= reach; dy++)
                        for (int dx = -reach; dx <= reach; dx++)
                        {
                            var key = (a.X + dx * options.Stride, a.Y + dy * options.Stride);
                            if (!remaining.TryGetValue(key, out var candidate)) continue;
                            var b = candidate.Block;
                            if (a.X <= b.Right + options.Stride && b.X <= a.Right + options.Stride &&
                               a.Y <= b.Bottom + options.Stride && b.Y <= a.Bottom + options.Stride)
                            { cluster.Add(candidate); remaining.Remove(key); }
                        }
                }
                if (cluster.Count < 2) continue;
                var s = group.Key;
                Rect? bounds = null; var explained = new HashSet<int>();
                foreach (var m in cluster)
                    for (int y = m.Block.Y; y < m.Block.Bottom; y++) for (int x = m.Block.X; x < m.Block.Right; x++)
                    {
                        int u = x + s.X, v = y + s.Y, p = y * w + x, q = v * w + u;
                        if (mask[p] == 0 || mask[q] == 0 || Distance(actual, x, y, reference, u, v) > options.Tolerance ||
                           Distance(actual, x, y, actual, u, v) <= options.Tolerance) continue;
                        explained.Add(p); explained.Add(q);
                        var pixel = new Rect(x, y, 1, 1);
                        bounds = bounds?.Union(pixel) ?? pixel;
                    }
                if (bounds is null || explained.Count < 16) continue;
                foreach (int p in explained) mask[p] = 2;
                if (options.IncludeBlockVectors)
                    blockVectors.AddRange(cluster.Select(m => new BlockVector(m.Block, s.X, s.Y)));
                motions.Add(new(bounds.Value, s.X, s.Y, cluster.Count, explained.Count,
                    Math.Round(cluster.Average(m => m.Confidence), 3)));
            }
        }

        int explainedCount = mask.Count(p => p == 2);
        // Motion is stronger evidence. Never reclassify pixels explained by a shift.
        int antialiasingCount = ClassifyAntialiasing(actual, reference, mask, geometry, ct);
        // Group residuals on a modest tile grid to join nearby glyph fragments.
        var residuals = ResidualRegions(mask, w, h, options.Stride, ct);
        return new(new(w, h, exactChanged, changed, explainedCount, changed - explainedCount - antialiasingCount, motions.Count, residuals.Count,
            motions.OrderByDescending(m => m.MatchedPixels).Take(options.MaxRegions).ToArray(),
            residuals.OrderByDescending(r => r.Pixels).Take(options.MaxRegions).ToArray())
            { AntialiasingPixels = antialiasingCount }, mask, blockVectors);
    }

    private static int ClassifyAntialiasing(RgbScreen actual, RgbScreen reference, byte[] mask, IReadOnlyList<AntialiasGeometryRegion>? geometry, CancellationToken ct)
    {
        int count = 0;
        var decisions = GeometryAntialiasing.Analyze(actual, reference, mask, geometry, ct);
        for (int y = 0; y < actual.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < actual.Width; x++)
            {
                int i = y * actual.Width + x;
                if (mask[i] != 1) continue;
                byte decision = decisions?[i] ?? GeometryAntialiasing.Unknown;
                if (decision == GeometryAntialiasing.Residual ||
                    decision == GeometryAntialiasing.Unknown && !AntialiasingDetector.IsLikelyEdge(actual, reference, x, y)) continue;
                mask[i] = 3;
                count++;
            }
        }
        return count;
    }

    private static List<DifferenceRegion> ResidualRegions(byte[] mask, int w, int h, int size, CancellationToken ct)
    {
        int cols = (w + size - 1) / size, rows = (h + size - 1) / size;
        var tiles = new DifferenceRegion?[cols * rows];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            if (x == 0) ct.ThrowIfCancellationRequested();
            if (mask[y * w + x] != 1) continue;
            int k = y / size * cols + x / size; var p = new Rect(x, y, 1, 1);
            tiles[k] = tiles[k] is { } r ? new(r.Bounds.Union(p), r.Pixels + 1) : new(p, 1);
        }
        var result = new List<DifferenceRegion>();
        for (int k = 0; k < tiles.Length; k++)
        {
            if (tiles[k] is not { } first) continue;
            var queue = new Queue<int>(); queue.Enqueue(k); tiles[k] = null;
            var bounds = first.Bounds; int count = first.Pixels;
            while (queue.TryDequeue(out int p))
            {
                int x = p % cols, y = p / cols;
                foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                {
                    int u = x + dx, v = y + dy; if (u < 0 || v < 0 || u >= cols || v >= rows) continue;
                    int q = v * cols + u; if (tiles[q] is not { } next) continue;
                    bounds = bounds.Union(next.Bounds); count += next.Pixels; tiles[q] = null; queue.Enqueue(q);
                }
            }
            result.Add(new(bounds, count));
        }
        return result;
    }
}
