namespace FigVam.VisualCompare;

// Intensity-slope detector adapted from Pixelmatch (Mapbox, ISC license; see
// Pixelmatch.LICENSE.txt), itself based on Vyšniauskas' 2009 AA detector.
// Classify only likely mixed edge pixels, not entire edges or regions.
internal static class AntialiasingDetector
{
    // The central 3x3 proposes an edge; the outer 16 samples can veto it.
    // Luminance uses integer thousandths of an RGB8 intensity throughout.
    internal static bool IsLikelyEdge(RgbScreen image, RgbScreen other, int x, int y)
    {
        if (Continues(image, other, x, y, 1, 0) || Continues(image, other, x, y, 0, 1))
            return false;

        int coreSum = 0, coreAbsolute = 0, ringSum = 0, ringAbsolute = 0;
        int minA = int.MaxValue, maxA = 0, minB = int.MaxValue, maxB = 0;
        int minChroma = 0, maxChroma = 0;
        bool coreFringe = false;
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int nx = Reflect(x + dx, image.Width), ny = Reflect(y + dy, image.Height);
                int a = Pixel(image, nx, ny), b = Pixel(other, nx, ny);
                int la = Luminance(a), lb = Luminance(b);
                int delta = la - lb, absolute = Math.Abs(delta);
                // A strong difference anywhere in the window is not safely
                // attributable to rasterization, even if the core looks mixed.
                if (absolute > 64_000) return false;

                int chroma = RedBlue(a) - RedBlue(b);
                minChroma = Math.Min(minChroma, chroma);
                maxChroma = Math.Max(maxChroma, chroma);
                if (Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1)
                {
                    coreSum += delta;
                    coreAbsolute += absolute;
                    minA = Math.Min(minA, la);
                    maxA = Math.Max(maxA, la);
                    minB = Math.Min(minB, lb);
                    maxB = Math.Max(maxB, lb);
                    int saturationA = Saturation(a), saturationB = Saturation(b);
                    coreFringe |= (saturationA >= 8 && saturationB <= 2) ||
                                  (saturationB >= 8 && saturationA <= 2);
                }
                else
                {
                    ringSum += delta;
                    ringAbsolute += absolute;
                }
            }

        // Separate ring budget: do not average a contradictory edge into the core.
        // Eight intensity levels preserve a valid diagonal 60-level AA transition.
        if (Math.Abs(ringSum) > 16 * 8_000 || ringAbsolute > 16 * 16_000)
            return false;

        if (HasMixedSlope(image, other, x, y) || HasMixedSlope(other, image, x, y))
            return true;

        // LCD vs grayscale rasterization can have a near-identical luminance
        // profile but opposite red/blue fringes. Require local contrast and
        // actual fringe evidence in the core, not only in the outer ring.
        return coreFringe && minChroma <= -8 && maxChroma >= 8 &&
               maxA - minA >= 24_000 && maxB - minB >= 24_000 &&
               Math.Abs(coreSum) <= 9 * 6_000 && coreAbsolute <= 9 * 16_000;
    }

    private static int Reflect(int coordinate, int length) =>
        length == 1 ? 0 : coordinate < 0 ? -coordinate - 1 :
        coordinate >= length ? 2 * length - coordinate - 1 : coordinate;

    private static int RedBlue(int pixel) => (pixel >> 16) - (pixel & 255);

    private static int Saturation(int pixel)
    {
        int r = pixel >> 16, g = (pixel >> 8) & 255, b = pixel & 255;
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
    }

    private static bool HasMixedSlope(RgbScreen image, RgbScreen other, int x, int y)
    {
        int x0 = Math.Max(0, x - 1), x1 = Math.Min(image.Width - 1, x + 1);
        int y0 = Math.Max(0, y - 1), y1 = Math.Min(image.Height - 1, y + 1);
        int center = Luminance(image, x, y);
        int equal = x == x0 || x == x1 || y == y0 || y == y1 ? 1 : 0;
        int min = 0, max = 0;
        (int X, int Y) darker = default, brighter = default;
        for (int ny = y0; ny <= y1; ny++)
            for (int nx = x0; nx <= x1; nx++)
            {
                if (nx == x && ny == y) continue;
                int delta = Luminance(image, nx, ny) - center;
                if (delta == 0)
                {
                    if (++equal > 2) return false;
                }
                else if (delta < min) { min = delta; darker = (nx, ny); }
                else if (delta > max) { max = delta; brighter = (nx, ny); }
            }

        // A genuine transition pixel lies between brighter and darker neighbors.
        // At least one nearby extreme belongs to a flat region in both pictures.
        return min < 0 && max > 0 &&
            (FlatInBoth(darker) || FlatInBoth(brighter));

        bool FlatInBoth((int X, int Y) p) =>
            HasEqualNeighbors(image, p.X, p.Y) && HasEqualNeighbors(other, p.X, p.Y);
    }

    private static bool Continues(RgbScreen image, RgbScreen other, int x, int y, int dx, int dy)
    {
        if (x - dx < 0 || x + dx >= image.Width || y - dy < 0 || y + dy >= image.Height)
            return false;
        return SameStroke(image) && SameStroke(other);
        bool SameStroke(RgbScreen screen)
        {
            int value = Pixel(screen, x, y);
            return Pixel(screen, x - dx, y - dy) == value && Pixel(screen, x + dx, y + dy) == value;
        }
    }

    private static bool HasEqualNeighbors(RgbScreen image, int x, int y)
    {
        int x0 = Math.Max(0, x - 1), x1 = Math.Min(image.Width - 1, x + 1);
        int y0 = Math.Max(0, y - 1), y1 = Math.Min(image.Height - 1, y + 1);
        int center = Pixel(image, x, y);
        int equal = x == x0 || x == x1 || y == y0 || y == y1 ? 1 : 0;
        for (int ny = y0; ny <= y1; ny++)
            for (int nx = x0; nx <= x1; nx++)
                if ((nx != x || ny != y) && Pixel(image, nx, ny) == center && ++equal > 2)
                    return true;
        return false;
    }

    private static int Pixel(RgbScreen image, int x, int y)
    {
        int p = (y * image.Width + x) * 3;
        return (image.Pixels[p] << 16) | (image.Pixels[p + 1] << 8) | image.Pixels[p + 2];
    }

    private static int Luminance(RgbScreen image, int x, int y) => Luminance(Pixel(image, x, y));

    private static int Luminance(int pixel) =>
        299 * (pixel >> 16) + 587 * ((pixel >> 8) & 255) + 114 * (pixel & 255);
}
