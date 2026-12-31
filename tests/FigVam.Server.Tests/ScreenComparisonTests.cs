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
    public void CancelledMotionAnalysisDoesNotRun()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var a = new RgbScreen(16, 16, new byte[16 * 16 * 3]);
        Assert.Throws<OperationCanceledException>(() => ScreenComparison.Compare(a, a, ct: cts.Token));
    }
}
