using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

// Application-level content inspection using the domain format registry.
public static class DocumentAssetContentFormat
{
    public static IReadOnlyList<string> SupportedContentTypes => DocumentAssetFormats.SupportedContentTypes;

    public static bool IsSupported(string? contentType) => DocumentAssetFormats.Get(contentType) is not null;

    public static string? Extension(string? contentType) => DocumentAssetFormats.Get(contentType)?.Extension;

    public static string? ContentTypeForExtension(string extension) => DocumentAssetFormats.ContentTypeForExtension(extension);

    // User metadata is not part of the content integrity contract. Legacy
    // manifests can omit animation metadata; explicit metadata is verified.
    public static bool Matches(DocumentAsset asset, byte[] content) =>
        Inspect(asset.Id, asset.ContentType, content) is { } inspected &&
        (inspected with { Name = asset.Name, IsAnimated = asset.IsAnimated }) == asset &&
        (asset.IsAnimated is null || asset.IsAnimated == (inspected.IsAnimated ?? false));

    public static bool SameContent(DocumentAsset left, DocumentAsset right) =>
        left.ContentType == right.ContentType && left.Sha256 == right.Sha256 &&
        left.ByteLength == right.ByteLength && left.Width == right.Width && left.Height == right.Height;

    public static DocumentAsset? Inspect(Guid id, string? contentType, byte[]? content) =>
        DocumentAssetFormats.Get(contentType)?.Kind switch
        {
            DocumentAssetFormatKind.RasterImage => SafeRasterImage.Inspect(id, contentType, content),
            DocumentAssetFormatKind.SvgImage => SafeSvgImage.Inspect(id, contentType, content),
            DocumentAssetFormatKind.Font => SafeFontAsset.Inspect(id, contentType, content),
            _ => null
        };
}
