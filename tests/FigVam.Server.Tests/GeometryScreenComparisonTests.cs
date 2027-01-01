using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Server.Mcp;
using FigVam.VisualCompare;

namespace FigVam.Server.Tests;

public sealed class GeometryScreenComparisonTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "GeometryAa", name);

    private static byte[] Decode(string name)
    {
        var png = File.ReadAllBytes(Fixture(name));
        var asset = SafeRasterImage.InspectCapture(png)!;
        Assert.Equal(780, asset.Width);
        Assert.Equal(480, asset.Height);
        return ScreenComparisonService.CompositeWhite(SafeRasterImage.DecodeRgba(asset, png, CancellationToken.None)!);
    }

    private static IReadOnlyList<AntialiasGeometryRegion> Geometry()
    {
        var specs = JsonSerializer.Deserialize<BrowserGeometryRegion[]>(File.ReadAllText(Fixture("regions.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var result = ComparisonGeometryCapture.Build(File.ReadAllBytes(Fixture("figvam-dpr8.png")),
            780, 480, 8, specs, specs, CancellationToken.None);
        Assert.Equal(12, result.Count);
        return result;
    }

    [Fact]
    public void ActualIdenticalLayoutLcdAndGrayCapturesHaveZeroUnexplainedPixelsInBothDirections()
    {
        // FigVam research #229, CI 53175130671: same Chromium, exact pinned
        // Roboto/Plex Latin font files, positions, CSS and text; DPR1 LCD/gray.
        // Independent DPR8 render supplies geometry. Strict counters retain
        // all raw differences; the new classifier changes only the explanation.
        var geometry = Geometry();
        var a = new RgbScreen(780, 480, Decode("figvam-mcp.png"));
        var b = new RgbScreen(780, 480, Decode("figvam-preview.png"));
        foreach (var result in new[] { ScreenComparison.Compare(a, b, geometry: geometry), ScreenComparison.Compare(b, a, geometry: geometry) })
        {
            Assert.Equal(13595, result.Summary.ExactChangedPixels);
            Assert.Equal(12391, result.Summary.ChangedPixels);
            Assert.Equal(0, result.Summary.MotionExplainedPixels);
            Assert.Equal(12391, result.Summary.AntialiasingPixels);
            Assert.Equal(0, result.Summary.ResidualPixels);
            Assert.Empty(result.Summary.Residuals);
        }
    }

    [Fact]
    public void GeometryGuardsKeepActualClippingColorChangeAndTinyDotLossVisible()
    {
        const int w = 780, h = 480;
        var geometry = Geometry();
        var gray = Decode("figvam-mcp.png");
        var lcd = Decode("figvam-preview.png");
        var a = new RgbScreen(w, h, gray);
        var clipped = ScreenComparison.Compare(a, new(w, h, Decode("reference-html.png")), geometry: geometry);
        Assert.True(clipped.Summary.ResidualPixels > 500);

        var tinted = lcd.Select(p => (byte)(255 - Math.Round((255 - p) * 220d / 232))).ToArray();
        var recolored = ScreenComparison.Compare(a, new(w, h, tinted), geometry: geometry);
        Assert.True(recolored.Summary.ResidualPixels > 0);

        // A coherent foreground hue change can preserve the scalar luminance
        // mass and create opposing channel deltas; it is not LCD AA.
        int[] contrast = [250, 232, 214];
        var hueShift = lcd.Select((p, i) => (byte)(255 - Math.Round((255 - p) * contrast[i % 3] / 232d))).ToArray();
        var hue = ScreenComparison.Compare(a, new(w, h, hueShift), geometry: geometry);
        Assert.True(hue.Summary.ResidualPixels > 0);

        // Delete a detached i-dot in the narrow Roboto line from the actual
        // LCD image. The test discovers the coordinate in the captured fixture
        // below; the region is a real two-by-two glyph component, not a global mask.
        var missing = lcd.ToArray();
        for (int y = 343; y < 347; y++)
            for (int x = 46; x < 51; x++)
                Array.Fill(missing, (byte)255, (y * w + x) * 3, 3);
        Assert.False(lcd.SequenceEqual(missing));
        var dot = ScreenComparison.Compare(a, new(w, h, missing), geometry: geometry);
        Assert.True(dot.Summary.ResidualPixels > 0);

        var shifted = Enumerable.Repeat((byte)255, gray.Length).ToArray();
        for (int y = 0; y < h; y++)
            Array.Copy(gray, y * w * 3, shifted, (y * w + 1) * 3, (w - 1) * 3);
        var shift = ScreenComparison.Compare(a, new(w, h, shifted), geometry: geometry);
        Assert.True(shift.Summary.MotionExplainedPixels + shift.Summary.ResidualPixels > 0);
        Assert.Equal(shift.Summary.ChangedPixels, shift.Summary.MotionExplainedPixels + shift.Summary.ResidualPixels + shift.Summary.AntialiasingPixels);
    }

    [Fact]
    public void CoherentGrayscaleGammaDoesNotHideMissingThinDetail()
    {
        const int w = 24, h = 16;
        var coverage = new float[w * h];
        for (int y = 4; y < 12; y++)
            for (int x = 3; x < 16; x++)
                coverage[y * w + x] = y == 4 ? .35f : y == 11 ? .6f : x == 3 || x == 15 ? .8f : 1;
        coverage[8 * w + 20] = .8f;
        byte[] Draw(double gamma)
        {
            var result = new byte[coverage.Length * 3];
            for (int i = 0; i < coverage.Length; i++)
                Array.Fill(result, (byte)Math.Round(255 * (1 - Math.Pow(coverage[i], gamma))), i * 3, 3);
            return result;
        }
        var a = new RgbScreen(w, h, Draw(.8));
        var b = Draw(1.3);
        var region = new AntialiasGeometryRegion(new(0, 0, w, h), 0, 0xffffff, coverage);
        var same = ScreenComparison.Compare(a, new(w, h, b), geometry: [region]);
        Assert.True(same.Summary.ChangedPixels > 0);
        Assert.Equal(0, same.Summary.ResidualPixels);
        Array.Fill(b, (byte)255, (8 * w + 20) * 3, 3);
        var deleted = ScreenComparison.Compare(a, new(w, h, b), geometry: [region]);
        Assert.True(deleted.Summary.ResidualPixels > 0);
    }

    [Fact]
    public void CaptureBudgetAndMismatchedGeometryAreConservative()
    {
        Assert.Equal(8, ComparisonGeometryCapture.Density(780, 480));
        Assert.Equal(2, ComparisonGeometryCapture.Density(2048, 2048));
        Assert.Equal(1, ComparisonGeometryCapture.Density(8192, 1));
        var spec = new BrowserGeometryRegion("a", 0, 0, 8, 8, 0, 0xffffff);
        Assert.Empty(ComparisonGeometryCapture.Build([1, 2, 3], 8, 8, 8, [spec], [spec with { X = 1 }], default));
    }
}
