using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

// User SVG is an opaque image resource (ENG-0010), never inline markup.
// Validate XML and bound structural complexity without interpreting SVG graphics.
public static class SafeSvgImage
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    public static DocumentAsset? Inspect(Guid id, string? contentType, byte[]? content)
    {
        if (id == Guid.Empty || contentType != "image/svg+xml" || content is null ||
            content.Length is 0 or > DocumentAssetValidator.MaxAssetBytes) return null;
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = DocumentAssetValidator.MaxAssetBytes
            });
            var count = 0;
            var width = 0;
            var height = 0;
            var animated = false;
            while (reader.Read())
            {
                if (reader.Depth > 64) return null;
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (++count > 10000) return null;
                if (reader.NamespaceURI == SvgNamespace && reader.LocalName is "animate" or "animateMotion" or "animateTransform" or "set") animated = true;
                if (count != 1) continue;
                if (reader.LocalName != "svg" || reader.NamespaceURI != SvgNamespace) return null;
                var viewBox = reader.GetAttribute("viewBox")?.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                double vw = 300, vh = 150;
                if (viewBox is not null &&
                    (viewBox.Length != 4 || !Parse(viewBox[0], out _) || !Parse(viewBox[1], out _) ||
                    !Parse(viewBox[2], out vw) || !Parse(viewBox[3], out vh) || vw <= 0 || vh <= 0)) return null;
                if (!Dimension(reader.GetAttribute("width"), vw, out width) ||
                    !Dimension(reader.GetAttribute("height"), vh, out height) ||
                    (long)width * height > DocumentAssetValidator.MaxPixels) return null;
            }
            if (count == 0) return null;
            return new(id, contentType, Convert.ToHexStringLower(SHA256.HashData(content)), content.Length, width, height) { IsAnimated = animated ? true : null };
        }
        catch (XmlException) { return null; }
    }

    private static bool Parse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static bool Dimension(string? text, double fallback, out int size)
    {
        size = 0;
        var value = fallback;
        if (text is not null)
        {
            text = text.Trim();
            // Relative dimensions resolve against the intrinsic viewport for manifest metadata.
            if (text.EndsWith('%'))
            {
                if (!Parse(text[..^1], out var percent)) return false;
                value = fallback * percent / 100;
            }
            else
            {
                var factor = 1.0;
                foreach (var (unit, scale) in new (string, double)[] { ("px", 1), ("in", 96), ("cm", 96 / 2.54),
                    ("mm", 96 / 25.4), ("pt", 96.0 / 72), ("pc", 16), ("q", 96 / 101.6) })
                {
                    if (!text.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) continue;
                    text = text[..^unit.Length]; factor = scale; break;
                }
                if (!Parse(text, out value)) return false;
                value *= factor;
            }
        }
        if (!double.IsFinite(value) || value <= 0 || value > DocumentAssetValidator.MaxDimension) return false;
        size = (int)Math.Ceiling(value);
        return true;
    }
}
