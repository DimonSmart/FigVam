namespace FigVam.VisualCompare;

// Intensity-slope detector adapted from Pixelmatch (Mapbox, ISC license; see
// Pixelmatch.LICENSE.txt), itself based on Vyšniauskas' 2009 AA detector.
// Classify only likely mixed edge pixels, not entire edges or regions.
internal static class AntialiasingDetector
{
    internal static bool IsLikelyEdge(RgbScreen image, RgbScreen other, int x, int y)
    {
        int x0 = Math.Max(0, x - 1), x1 = Math.Min(image.Width - 1, x + 1);
        int y0 = Math.Max(0, y - 1), y1 = Math.Min(image.Height - 1, y + 1);
        // A uniform one-pixel border can sit between brighter and darker
        // colors too. Pixelmatch's slope heuristic alone mislabels a border
        // recolor; keep a continued horizontal/vertical stroke as residual.
        if (Continues(image, other, x, y, 1, 0) || Continues(image, other, x, y, 0, 1))
            return false;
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

    private static int Luminance(RgbScreen image, int x, int y)
    {
        int p = (y * image.Width + x) * 3;
        return 299 * image.Pixels[p] + 587 * image.Pixels[p + 1] + 114 * image.Pixels[p + 2];
    }
}
