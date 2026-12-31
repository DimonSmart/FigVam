using FigVam.Application.Documents;
using FigVam.VisualCompare;

namespace FigVam.Server.Mcp;

internal static class ComparisonMap
{
    internal static byte[] Draw(int width, int height, byte[] rgb, ComparisonResult result, CancellationToken ct)
    {
        var rgba = ScreenComparisonService.OpaqueRgba(rgb);
        for (var i = 0; i < result.Mask.Length; i++)
        {
            if (i % width == 0) ct.ThrowIfCancellationRequested();
            var p = i * 4;
            var mask = result.Mask[i];
            for (var c = 0; c < 3; c++)
            {
                int muted = (rgba[p + c] * 42 + 255 * 58) / 100;
                int tint = mask switch
                {
                    1 => c == 0 ? 235 : c == 1 ? 80 : 40,
                    2 => c == 0 ? 32 : c == 1 ? 131 : 231,
                    3 => c == 0 ? 241 : c == 1 ? 203 : 28,
                    _ => 0
                };
                rgba[p + c] = (byte)(mask == 0 ? muted : (muted * 28 + tint * 72) / 100);
            }
        }
        void Pixel(int x, int y)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) return;
            var p = (y * width + x) * 4;
            rgba[p] = 0; rgba[p + 1] = 95; rgba[p + 2] = 205;
        }
        void Line(double x1, double y1, double x2, double y2, int thickness = 1)
        {
            var steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(x2 - x1), Math.Abs(y2 - y1))));
            for (int i = 0; i <= steps; i++)
            {
                var x = (int)Math.Round(x1 + (x2 - x1) * i / steps);
                var y = (int)Math.Round(y1 + (y2 - y1) * i / steps);
                for (int dy = 0; dy < thickness; dy++)
                    for (int dx = 0; dx < thickness; dx++) Pixel(x + dx, y + dy);
            }
        }
        foreach (var m in result.Summary.Motions)
        {
            var b = m.Bounds;
            Line(b.X, b.Y, b.Right - 1, b.Y);
            Line(b.X, b.Bottom - 1, b.Right - 1, b.Bottom - 1);
            Line(b.X, b.Y, b.X, b.Bottom - 1);
            Line(b.Right - 1, b.Y, b.Right - 1, b.Bottom - 1);
            double x = b.X + b.Width / 2d, y = b.Y + b.Height / 2d;
            double length = Math.Sqrt(m.Dx * m.Dx + m.Dy * m.Dy);
            var scale = Math.Max(1, 20 / length);
            var dxArrow = m.Dx * scale;
            var dyArrow = m.Dy * scale;
            if (x + dxArrow < 0 || x + dxArrow >= width) x -= dxArrow;
            if (y + dyArrow < 0 || y + dyArrow >= height) y -= dyArrow;
            var ex = x + dxArrow; var ey = y + dyArrow;
            Line(x, y, ex, ey, 2);
            var angle = Math.Atan2(m.Dy, m.Dx);
            Line(ex, ey, ex - 7 * Math.Cos(angle - .55), ey - 7 * Math.Sin(angle - .55), 2);
            Line(ex, ey, ex - 7 * Math.Cos(angle + .55), ey - 7 * Math.Sin(angle + .55), 2);
        }
        return SafeRasterImage.EncodeRgbaPng(width, height, rgba, ct);
    }
}
