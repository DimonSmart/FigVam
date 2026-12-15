using System.Text.RegularExpressions;

namespace FigVam.Domain.Documents;

public sealed record DocumentAsset(Guid Id, string ContentType, string Sha256, int ByteLength, int Width, int Height)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsAnimated { get; init; }
}

public static class ImageAssetNames
{
    public const int MaxLength = 256;
    public static string EffectiveName(DocumentAsset asset) => asset.Name ?? DefaultName(asset.Id);
    public static string DefaultName(Guid id) => "Image " + id.ToString("N");
    public static bool IsValid(string? name) => name is { Length: > 0 and <= MaxLength } &&
        !name.Any(c => char.IsControl(c) || c == '\\') &&
        name.Split('/').All(segment => segment.Length > 0 && segment.Trim() == segment && segment is not ("." or ".."));

    public static string Allocate(string? proposed, Guid id, IEnumerable<string> existing)
    {
        var name = IsValid(proposed) ? proposed! : DefaultName(id);
        var used = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name)) return name;
        for (var i = 2; ; i++)
        {
            var suffix = " " + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var candidate = name[..Math.Min(name.Length, MaxLength - suffix.Length)].TrimEnd(' ', '/') + suffix;
            if (IsValid(candidate) && !used.Contains(candidate)) return candidate;
        }
    }
}

public static partial class DocumentAssetValidator
{
    public const int MaxAssets = 256;
    public const long MaxDocumentBytes = 64 * 1024 * 1024;
    public const int MaxAssetBytes = 5 * 1024 * 1024;
    public const int MaxDimension = 4096;
    public const int MaxPixels = 4 * 1024 * 1024;
    public static bool IsValid(IReadOnlyList<DocumentAsset>? assets) => assets is not null && assets.Count <= MaxAssets &&
        assets.All(a => a is not null && a.Id != Guid.Empty &&
            a.Sha256 is not null && HashPattern().IsMatch(a.Sha256) && a.ByteLength is > 0 and <= MaxAssetBytes &&
            (IsImageContentType(a.ContentType) && a.Width is > 0 and <= MaxDimension && a.Height is > 0 and <= MaxDimension && (long)a.Width * a.Height <= MaxPixels ||
             DocumentFontValidator.IsFontContentType(a.ContentType) && a.Width == 0 && a.Height == 0)) &&
        assets.All(a => IsImageContentType(a.ContentType) ? a.Name is null || ImageAssetNames.IsValid(a.Name) : a.Name is null && a.IsAnimated is null) &&
        assets.Where(a => IsImageContentType(a.ContentType)).Select(ImageAssetNames.EffectiveName).Distinct(StringComparer.OrdinalIgnoreCase).Count() ==
            assets.Count(a => IsImageContentType(a.ContentType)) &&
        assets.Select(a => a.Id).Distinct().Count() == assets.Count && assets.Sum(a => (long)a.ByteLength) <= MaxDocumentBytes;

    public static bool IsImageContentType(string? contentType) =>
        DocumentAssetFormats.Get(contentType)?.Kind is DocumentAssetFormatKind.RasterImage or DocumentAssetFormatKind.SvgImage;

    [GeneratedRegex("\\A[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex HashPattern();
}
