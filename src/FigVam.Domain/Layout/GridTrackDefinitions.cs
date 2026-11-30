using System.Globalization;

namespace FigVam.Domain.Layout;

/// <summary>Portable, flat track-list contract, independent of CSS syntax.</summary>
public static class GridTrackDefinitions
{
    public const int MaxTracks = 128;
    public const double MaxValue = 1_000_000;
    public const string Pattern = @"^\s*(?:Content|(?:Fixed|Fill)\s*:\s*(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))(?:\s*,\s*(?:Content|(?:Fixed|Fill)\s*:\s*(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))){0,127}\s*$";
    public const string FormatError = "Use 1–128 comma-separated tracks: Content, Fixed:<size>, Fill:<positive weight> (decimal point, maximum 1000000).";

    public static bool TryParse(string? value, out IReadOnlyList<LayoutDimension> tracks)
    {
        tracks = [];
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096) return false;
        var entries = value.Split(',', StringSplitOptions.TrimEntries);
        if (entries.Length > MaxTracks) return false;
        var result = new List<LayoutDimension>(entries.Length);
        foreach (var entry in entries)
        {
            if (entry == "Content")
            {
                result.Add(LayoutDimension.Content());
                continue;
            }
            var parts = entry.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !double.TryParse(parts[1], NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) ||
                number < 0 || number > MaxValue) return false;
            if (parts[0] == "Fixed") result.Add(LayoutDimension.Fixed(number));
            else if (parts[0] == "Fill" && number > 0) result.Add(LayoutDimension.Fill(number));
            else return false;
        }
        tracks = result.ToArray();
        return true;
    }

    internal static bool IsValid(IReadOnlyList<LayoutDimension> tracks) =>
        tracks is { Count: > 0 and <= MaxTracks } &&
        tracks.All(track => track is not null && Enum.IsDefined(track.Mode) &&
            double.IsFinite(track.Value) && track.Value >= 0 && track.Value <= MaxValue &&
            track.Min == 0 && track.Max is null &&
            (track.Mode != LayoutSizeMode.Fill || track.Value > 0));
}
