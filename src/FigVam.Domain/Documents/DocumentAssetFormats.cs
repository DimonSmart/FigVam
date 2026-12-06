namespace FigVam.Domain.Documents;

public enum DocumentAssetFormatKind { RasterImage, SvgImage, Font }

// Shared format policy: domain manifests, content inspection and transport contracts.
public static class DocumentAssetFormats
{
    public sealed record Format(string Extension, DocumentAssetFormatKind Kind);

    private static readonly IReadOnlyDictionary<string, Format> Formats =
        new Dictionary<string, Format>(StringComparer.Ordinal)
        {
            ["image/png"] = new(".png", DocumentAssetFormatKind.RasterImage),
            ["image/apng"] = new(".apng", DocumentAssetFormatKind.RasterImage),
            ["image/jpeg"] = new(".jpg", DocumentAssetFormatKind.RasterImage),
            ["image/gif"] = new(".gif", DocumentAssetFormatKind.RasterImage),
            ["image/webp"] = new(".webp", DocumentAssetFormatKind.RasterImage),
            ["image/svg+xml"] = new(".svg", DocumentAssetFormatKind.SvgImage),
            ["font/woff2"] = new(".woff2", DocumentAssetFormatKind.Font),
            ["font/woff"] = new(".woff", DocumentAssetFormatKind.Font),
            ["font/ttf"] = new(".ttf", DocumentAssetFormatKind.Font),
            ["font/otf"] = new(".otf", DocumentAssetFormatKind.Font)
        };

    public static IReadOnlyList<string> SupportedContentTypes { get; } =
        Array.AsReadOnly(Formats.Keys.Order(StringComparer.Ordinal).ToArray());

    public static Format? Get(string? contentType) =>
        contentType is not null && Formats.TryGetValue(contentType, out var format) ? format : null;

    public static string? ContentTypeForExtension(string extension) =>
        Formats.FirstOrDefault(pair => pair.Value.Extension == extension).Key;
}
