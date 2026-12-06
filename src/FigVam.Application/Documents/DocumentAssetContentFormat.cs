using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

// Application-level content inspection using the domain format registry.
public static class DocumentAssetContentFormat
{
    public static IReadOnlyList<string> SupportedContentTypes => DocumentAssetFormats.SupportedContentTypes;

    public static bool IsSupported(string? contentType) => DocumentAssetFormats.Get(contentType) is not null;

    public static string? Extension(string? contentType) => DocumentAssetFormats.Get(contentType)?.Extension;

    public static string? ContentTypeForExtension(string extension) => DocumentAssetFormats.ContentTypeForExtension(extension);

    public static DocumentAsset? Inspect(Guid id, string? contentType, byte[]? content) =>
        DocumentAssetFormats.Get(contentType)?.Kind switch
        {
            DocumentAssetFormatKind.RasterImage => SafeRasterImage.Inspect(id, contentType, content),
            DocumentAssetFormatKind.SvgImage => SafeSvgImage.Inspect(id, contentType, content),
            DocumentAssetFormatKind.Font => SafeFontAsset.Inspect(id, contentType, content),
            _ => null
        };
}
