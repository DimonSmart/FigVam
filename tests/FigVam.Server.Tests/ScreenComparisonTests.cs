using FigVam.Application.Documents;
using FigVam.Server.Mcp;
using FigVam.VisualCompare;

namespace FigVam.Server.Tests;

public sealed class ScreenComparisonTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 7)]
    [InlineData(24, 0)]
    [InlineData(-17, 11)]
    public void LocalMotionHasCorrectDirectionInBothOrders(int dx, int dy)
    {
        const int width = 300, height = 220;
        byte[] Draw(int x, int y)
        {
            var bytes = Enumerable.Repeat((byte)255, width * height * 3).ToArray();
            var random = new Random(128);
            for (int j = 0; j < 42; j++)
                for (int i = 0; i < 128; i++)
                {
                    var color = random.Next(20, 200);
                    var p = ((y + j) * width + x + i) * 3;
                    bytes[p] = bytes[p + 1] = bytes[p + 2] = (byte)color;
                }
            return bytes;
        }
        var original = new RgbScreen(width, height, Draw(75, 75));
        var moved = new RgbScreen(width, height, Draw(75 + dx, 75 + dy));
        var forward = ScreenComparison.Compare(moved, original);
        var backward = ScreenComparison.Compare(original, moved);
        Assert.Contains(forward.Summary.Motions, r => r.Dx == -dx && r.Dy == -dy);
        Assert.Contains(backward.Summary.Motions, r => r.Dx == dx && r.Dy == dy);
        Assert.Equal(forward.Summary.ChangedPixels, forward.Summary.MotionExplainedPixels + forward.Summary.ResidualPixels + forward.Summary.AntialiasingPixels);
        Assert.Equal(forward.Summary.ExactChangedPixels, backward.Summary.ExactChangedPixels);
    }

    [Fact]
    public void ExactDifferenceIsNotHiddenByToleranceAndMapIsValid()
    {
        var a = new byte[16 * 16 * 3];
        var b = a.ToArray();
        b[0] = 4;
        var tolerant = ScreenComparison.Compare(new(16, 16, a), new(16, 16, b));
        Assert.Equal(1, tolerant.Summary.ExactChangedPixels);
        Assert.Equal(0, tolerant.Summary.ChangedPixels);
        var strict = ScreenComparison.Compare(new(16, 16, a), new(16, 16, b), new(Tolerance: 0));
        Assert.Equal(1, strict.Summary.ResidualPixels);
        var png = ComparisonMap.Draw(16, 16, a, strict, CancellationToken.None);
        Assert.Equal("OK", ScreenCaptureResult.FromPng(png).Code);
        Assert.Equal(new byte[] { 255, 255, 255, 0, 0, 0 }, ScreenComparisonService.CompositeWhite([0, 0, 0, 0, 0, 0, 0, 255]));
        Assert.Throws<ArgumentException>(() => ScreenComparison.Compare(new(16, 16, a), new(16, 15, new byte[16 * 15 * 3])));
    }

    [Fact]
    public void IntermediateDiagonalEdgeDifferencesAreReportedSeparatelyInBothDirections()
    {
        const int width = 96, height = 64;
        byte[] Draw(byte edge)
        {
            var bytes = new byte[width * height * 3];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var color = (byte)(x - y > 16 ? 255 : x - y < 16 ? 15 : y is >= 10 and < 50 ? edge : 100);
                    var p = (y * width + x) * 3;
                    bytes[p] = bytes[p + 1] = bytes[p + 2] = color;
                }
            return bytes;
        }

        var a = new RgbScreen(width, height, Draw(100));
        var b = new RgbScreen(width, height, Draw(160));
        foreach (var result in new[] { ScreenComparison.Compare(a, b), ScreenComparison.Compare(b, a) })
        {
            Assert.Equal(40, result.Summary.ExactChangedPixels);
            Assert.Equal(40, result.Summary.ChangedPixels);
            Assert.Equal(40, result.Summary.AntialiasingPixels);
            Assert.Equal(0, result.Summary.ResidualPixels);
            Assert.Equal(0, result.Summary.MotionExplainedPixels);
            Assert.Empty(result.Summary.Residuals);
            Assert.Equal(40, result.Mask.Count(p => p == 3));
            Assert.Equal("OK", ScreenCaptureResult.FromPng(ComparisonMap.Draw(width, height, Draw(100), result, CancellationToken.None)).Code);
        }
    }

    [Fact]
    public void HardOnePixelEdgeShiftAndInteriorColorChangeRemainDifferences()
    {
        const int width = 96, height = 64;
        byte[] Draw(int x0, byte color)
        {
            var bytes = Enumerable.Repeat((byte)255, width * height * 3).ToArray();
            for (int y = 12; y < 52; y++)
                for (int x = x0; x < x0 + 30; x++)
                {
                    var p = (y * width + x) * 3;
                    bytes[p] = bytes[p + 1] = bytes[p + 2] = color;
                }
            return bytes;
        }
        var original = new RgbScreen(width, height, Draw(30, 20));
        var shifted = ScreenComparison.Compare(original, new(width, height, Draw(31, 20)));
        Assert.Equal(80, shifted.Summary.ChangedPixels);
        Assert.Equal(0, shifted.Summary.AntialiasingPixels);
        Assert.Equal(80, shifted.Summary.MotionExplainedPixels + shifted.Summary.ResidualPixels);
        var recolored = ScreenComparison.Compare(original, new(width, height, Draw(30, 80)));
        Assert.Equal(1200, recolored.Summary.ChangedPixels);
        Assert.Equal(0, recolored.Summary.AntialiasingPixels);
        Assert.Equal(1200, recolored.Summary.ResidualPixels);
    }

    [Fact]
    public void ActualOnePixelBorderRecolorIsNotClassifiedAsAntialiasing()
    {
        const int width = 48, height = 32;
        byte[] Draw(byte border)
        {
            var bytes = Enumerable.Repeat((byte)255, width * height * 3).ToArray();
            for (int y = 8; y <= 24; y++)
                for (int x = 8; x <= 40; x++)
                {
                    var color = x is 8 or 40 || y is 8 or 24 ? border : (byte)100;
                    int p = (y * width + x) * 3;
                    bytes[p] = bytes[p + 1] = bytes[p + 2] = color;
                }
            return bytes;
        }
        var a = new RgbScreen(width, height, Draw(80));
        var b = new RgbScreen(width, height, Draw(120));
        foreach (var result in new[] { ScreenComparison.Compare(a, b), ScreenComparison.Compare(b, a) })
        {
            Assert.Equal(96, result.Summary.ChangedPixels);
            Assert.Equal(1, result.Mask[8 * width + 24]);
            Assert.Equal(1, result.Mask[16 * width + 8]);
            Assert.True(result.Summary.ResidualPixels >= 88);
        }
    }

    [Fact]
    public void RealChromiumLcdAndGrayAntialiasingRemainVisibleButArePartlyClassified()
    {
        // 180x60 crops from the controlled Roboto experiment #224, same exact
        // font, CSS coordinates and Chromium159, only LCD AA differs.
        var lcd = Convert.FromBase64String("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");
        var gray = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAALQAAAA8CAIAAABATAfQAAAJJUlEQVR42u2cfUiTXRvAz/woc/oYc9GtzGklmjM/YMWKqS1tSqZuJuFXUBFZYVYUiRajVMTKrGh9YRPFSEWRtFpmopmj0Grm/Ji6QPGexZaydDhnbPN+/rjfd4xI357n6QHtvX5/ucPttXOd87uvc+4zNgpBEAgAfoQdDAEAcgAgBwByACAHAHIAIAcAcgAgBwByACAHAIAcAMgBgBwAyAGAHADIAYAcAMgBgBwAyAEAIAcAcgAgx3JmcHBwcHDwd5PDYDAkJiaGhobiOG7brtfrY2Nj2Wy2VquFuf+f1NTUXL58eW5u7jesHBqNpqWlxbZFpVL19fXBrNsiFouzsrLIv7VabWRkpEKhIF/m5eVVVFQ4OTn9hnJER0fX19fr9XryJUEQ9fX1GzZscHV1JVtmZ2dFIhGDwcAwbM+ePZ8/f0YIKRQKHo937969wMBADMOOHTtGRjCZTHfv3vXz88MwbPv27f39/WQQk8lUWFjo4eHh4+MjEom4XC45uHq9/uzZsx4eHh4eHiKRaHZ21toxgiBOnjx59OhRs9mMEBobG2Oz2W1tbQRBtLa2cjgcDMM4HE57e/sP54/NZr948QIhlJWVdebMmZ07dyYmJhoMBmt8k8lUVFRkzctaPtvb28ngYWFhb968IUMVFhbW1dWx2eyioqKQkBClUhkTEyMWi8n45PuKxeIDBw6IRCIyzYqKCvLLqovknpmZSeZ+7Nixr1+/Ljk5uFzu9PS0ddVUq9UymSw9Pd3O7j/BL1++rFQqe3p6RkZGPD098/PzrbOlUChkMllHR4dcLm9oaEAI1dbWPnz48NmzZ2q1WiAQZGdnk9JUVVU9fvy4paVlYGCASqVqNBpy1M6cOTMzM6NSqeRyuVwuLysrs3aMQqHExsZ2d3dPTEwghIaGhqhUalBQUFdXV1ZWlkgkUqvVOTk5GRkZnZ2di+f45MmT48ePl5WVOTs7Wxtra2ulUqlMJhsZGfH29s7OzjYajZ2dnadPn7506dL4+PiRI0dycnLMZrNcLj9//vzevXvlcnlubq5CoWCxWM3NzVYXrTQ3N/v7+4+Ojl69evXatWsfP35cKHeEUElJiUajUSqVfX19X758uXLlyq/95vMvkMPJySkiIqKhoYHsWUtLy5o1a1gslu3tW1lZSafTnZ2dExISlErl9PQ0Qsjb21skEtFoND8/Pw6H09PTgxCKi4uTSqW+vr6Ojo5RUVE6nU6j0RgMhoaGhoyMjE2bNlGp1IMHD3p7eyOElEqlQqE4efKkq6urp6fnoUOHXr16ZVs8goODEUK9vb0IoY6ODi6X6+7uXl1dLRAIdu/e7ejoKBQKk5KSqqurFx/WzMxMoVBIo9EoFIq1EcdxX19fBoPh7OycnZ19+PBhgiCqq6tjYmJ4PJ6Dg0N8fLyzs/PQ0NDPD6ZQKExPT3dycgoPD1+xYoVarV4od7PZPD4+Hhoaunr1ajqdXlRUFBcXZ7FYlpYcer0+KSlJJpORmTx9+jQuLs7FxcV6+1IolIsXLzIYDH9//6ysLIPBQFYOOzs7e3t72yqNEFqxYsX9+/f9/PzWr1+flpY2MTFhNBpnZmZwHPfy8vrurbVaLY7jPB4PwzAMwzIzMy0Wi+00Yxi2bdu29vb2ycnJzs5OPp9vNBpxHN+8eTM5zRQKJSAgAMdxW6V+MEx2dj+cyN7e3s2bNxcUFMzOzkZGRhIEgeN4eXm5h4cHhmEbN27s6en5SxPm4OBg9Y8gCIvFslDuDg4O+/btKy8vDwsLu3XrFpVK5XK5Dg4OS+5RNjAwkMFgtLS0DA4OTkxM8Pl8rVZLlgez2Zybm2s0GlUq1fDwMLnKLsKtW7c6OjrevHkzMjJSVVXl5ua2+PUhISFDQ0Oa//Lo0SMqlWq7sggEgrdv33Z1ddnb2wcFBf3CsQsICOjq6rp9+7Zer+fz+efOnSOlv337tsaG6Ojof2nDuGPHjv7+/gsXLvT29nI4nNLS0qV4zrFq1ark5OT6+nqJRBIeHm6r+bdv37RabUJCArlak+VhEXAc5/P5dDodITQ/Pz8/P48QcnFxYTKZarWavMZisZDtNBptcnLSugb/kKCgoPn5+Xv37rHZbHJpYzKZ79+/JwsMQRCDg4NMJpPsntls/sll22w2v379enR0NCwsrLi4WCKRvHz5cmZmZu3atdbgv4SFcjcaja2trdPT09HR0aWlpXl5eU1NTbb75SV0CBYWFqbX66VSaVJSku3CbG9v7+bmVldXp1aru7u78/LyFo9Do9GamppUKpVKpbp48SJZfqhUqlAoLC0t7e/vn5qaqqysJAcrMDCQxWKdP39+cnJydna2pKSkuLj4u4B0On3r1q3v3r3j8XjkGpeamtrY2CiVSk0mk1QqbWxsTE1NpVAoDAZDJpP19PRMTU2Vl5d/+vRpkX7a29s/f/787NmzOI7Pzc11d3fTaDRXV9fU1NSampqGhgaz2dzf35+SkjI6Okr+y9TUlE6nI28Pk8k0OTn5M3O5UO4IoYqKivz8fJ1Op9frP3z4sHbt2pUrVy5FOeh0enh4OJfLDQwM/G67mp+f/+XLly1btpw4cSI1NRUhtMiBz6lTp5hMZkRERGJiYmRkpJubG3lxWlpaQkICn88PDQ01GAwYhpEV6+bNm+vWrQsKClq/fv3Q0ND+/fu/C0ihUPh8/rp168jNKUKIw+GIxeKCggIvL6+CgoI7d+5s3bqV3AvHx8fv2rUrICBgbGzM3d19kXwpFEpubm5wcDCHw/Hx8WlraxOLxX/88UdERIREIrl06RKDwUhOTk5JSfHx8UEIRUZG9vb2btmyRaVSubu783i89PR0kUj0M2O7UO4lJSVms5nFYvn5+X379i0/P//X7jkQsQwZHh4mn25+8nqJRHLixIn5+Xli+fNXc/8nLJvPViQSSU5Ojk6n0+l0169fZzKZvr6+P3PAPzAwUFlZKRAIbBe75cXfy/3/6IO3pKQki8USHBzMYrFmZmZu3Lhh+1SyEA8ePIiKitq5c2d4ePjyPXr/e7n/cyjwa4LAsq8cAMgBgBwAyAGAHADIAYAcAAByACAHAHIAIAcAcgAgBwByACAHAHIAIAcAcgAAyAGAHADIAfz7/AksZoVWBhGvtgAAAABJRU5ErkJggg==");
        static byte[] Decode(byte[] png)
        {
            var asset = SafeRasterImage.InspectCapture(png)!;
            Assert.Equal(180, asset.Width);
            Assert.Equal(60, asset.Height);
            var rgba = SafeRasterImage.DecodeRgba(asset, png, CancellationToken.None)!;
            return ScreenComparisonService.CompositeWhite(rgba);
        }
        const int width = 180, height = 60;
        var lcdPixels = Decode(lcd);
        var grayPixels = Decode(gray);
        var a = new RgbScreen(width, height, lcdPixels);
        var b = new RgbScreen(width, height, grayPixels);
        var comparison = ScreenComparison.Compare(a, b);
        Assert.Equal(836, comparison.Summary.ExactChangedPixels);
        Assert.Equal(766, comparison.Summary.ChangedPixels);
        Assert.InRange(comparison.Summary.AntialiasingPixels, 550, 630);
        Assert.Equal(comparison.Summary.AntialiasingPixels, ScreenComparison.Compare(b, a).Summary.AntialiasingPixels);
        Assert.Equal(comparison.Summary.ChangedPixels, comparison.Summary.MotionExplainedPixels +
            comparison.Summary.AntialiasingPixels + comparison.Summary.ResidualPixels);
        Assert.True(comparison.Summary.ResidualPixels > 0);

        // A real one-pixel displacement of the same captured text is not AA,
        // including when the displaced version also uses a different rasterizer.
        var shifted = Enumerable.Repeat((byte)255, width * height * 3).ToArray();
        for (int y = 0; y < height; y++)
            Array.Copy(grayPixels, y * width * 3, shifted, (y * width + 1) * 3, (width - 1) * 3);
        var moved = new RgbScreen(width, height, shifted);
        foreach (var original in new[] { a, b })
        {
            var forward = ScreenComparison.Compare(original, moved);
            var reverse = ScreenComparison.Compare(moved, original);
            Assert.True(forward.Summary.ChangedPixels > 900);
            Assert.Equal(0, forward.Summary.AntialiasingPixels);
            Assert.Equal(0, reverse.Summary.AntialiasingPixels);
            Assert.Equal(forward.Summary.ChangedPixels,
                forward.Summary.ResidualPixels + forward.Summary.MotionExplainedPixels);
        }

        // Real clipping: erase a trailing part of the very same text capture.
        var clipped = grayPixels.ToArray();
        for (int y = 0; y < height; y++)
            Array.Fill(clipped, (byte)255, (y * width + 100) * 3, (width - 100) * 3);
        var truncated = new RgbScreen(width, height, clipped);
        foreach (var result in new[] { ScreenComparison.Compare(b, truncated), ScreenComparison.Compare(truncated, b) })
        {
            Assert.Equal(313, result.Summary.ChangedPixels);
            Assert.Equal(0, result.Summary.AntialiasingPixels);
            Assert.Equal(313, result.Summary.MotionExplainedPixels + result.Summary.ResidualPixels);
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 3)]
    [InlineData(2, 2)]
    public void TinyImagesHaveSafeWindowBoundaries(int width, int height)
    {
        var a = new RgbScreen(width, height, new byte[width * height * 3]);
        var b = new RgbScreen(width, height, Enumerable.Repeat((byte)255, width * height * 3).ToArray());
        var result = ScreenComparison.Compare(a, b);
        Assert.Equal(width * height, result.Summary.ResidualPixels);
        Assert.Equal(0, result.Summary.AntialiasingPixels);
    }

    [Fact]
    public void CancelledMotionAnalysisDoesNotRun()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var a = new RgbScreen(16, 16, new byte[16 * 16 * 3]);
        Assert.Throws<OperationCanceledException>(() => ScreenComparison.Compare(a, a, ct: cts.Token));
    }
}
