using FigVam.VisualCompare;
using System.Diagnostics;
using System.Text.Json;

if (args is ["--self-test"])
{
    static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
    var empty = new RgbScreen(12, 12, new byte[12 * 12 * 3]);
    var nearPixels = new byte[12 * 12 * 3];
    nearPixels[0] = 4;
    var near = new RgbScreen(12, 12, nearPixels);
    nearPixels[0] = 255; // RgbScreen snapshots the supplied bytes.
    var tolerant = ScreenComparison.Compare(empty, near);
    Check(tolerant.Summary.ExactChangedPixels == 1 && tolerant.Summary.ChangedPixels == 0,
        "Tolerance must not hide strict differences.");
    var strict = ScreenComparison.Compare(empty, near, new(Tolerance: 0));
    Check(strict.Summary.ChangedPixels == 1 && strict.Summary.ResidualPixels == 1,
        "Strict comparison must report the changed pixel.");
    try
    {
        ScreenComparison.Compare(empty, new RgbScreen(13, 12, new byte[13 * 12 * 3]));
        throw new InvalidOperationException("Mismatched dimensions were accepted.");
    }
    catch (ArgumentException) { }
    try
    {
        _ = new RgbScreen(12, 12, new byte[1]);
        throw new InvalidOperationException("Invalid RGB payload was accepted.");
    }
    catch (ArgumentException) { }
    Console.WriteLine("4/4 API checks passed.");
    return;
}

if (args.Length != 5) throw new ArgumentException("width height actual.rgb reference.rgb output-prefix");
int width = int.Parse(args[0]), height = int.Parse(args[1]);
var actual = new RgbScreen(width, height, File.ReadAllBytes(args[2]));
var reference = new RgbScreen(width, height, File.ReadAllBytes(args[3]));
var sw = Stopwatch.StartNew();
var result = ScreenComparison.Compare(actual, reference, new(IncludeBlockVectors: true));
sw.Stop();
File.WriteAllBytes(args[4] + ".mask", result.Mask);
File.WriteAllText(args[4] + ".json", JsonSerializer.Serialize(result.Summary, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
File.WriteAllText(args[4] + ".vectors.json", JsonSerializer.Serialize(result.BlockVectors, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
Console.WriteLine($"{Path.GetFileName(args[4])}: {sw.ElapsedMilliseconds} ms, changed {result.Summary.ChangedPixels}, motion {result.Summary.MotionExplainedPixels}, residual {result.Summary.ResidualPixels}, regions {result.Summary.TotalMotionRegions}");
