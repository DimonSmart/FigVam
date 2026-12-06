using System.Security.Cryptography;
using System.Text;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class AnimatedImageAssetsTests
{
    public static IEnumerable<object[]> Formats()
    {
        yield return ["image/png", ".png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAACAAAAAgAAAAAAAAAAAAEAAgAA5keNuAAAABZJREFUeJxj/M/AwMDAwMTAwMDAwAAADR0BA2rCm+kAAAAaZmNUTAAAAAEAAAACAAAAAgAAAAAAAAAAAAEAAgAAfTRnbAAAABpmZEFUAAAAAnicY2Rg+M/AwMDEwMDAwMAAAAsfAQM5oA0PAAAAAElFTkSuQmCC")];
        yield return ["image/apng", ".apng", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAACAAAAAgAAAAAAAAAAAAEAAgAA5keNuAAAABZJREFUeJxj/M/AwMDAwMTAwMDAwAAADR0BA2rCm+kAAAAaZmNUTAAAAAEAAAACAAAAAgAAAAAAAAAAAAEAAgAAfTRnbAAAABpmZEFUAAAAAnicY2Rg+M/AwMDEwMDAwMAAAAsfAQM5oA0PAAAAAElFTkSuQmCC")];
        yield return ["image/gif", ".gif", Convert.FromBase64String("R0lGODlhAgACAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAMgAAACwAAAAAAgACAAAIBgABCAQQEAAh+QQBMgABACwAAAAAAgACAIEAAP8AAAAAAAAAAAAIBgABCAQQEAA7")];
        yield return ["image/webp", ".webp", Convert.FromBase64String("UklGRsQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GSgAAAAAAAAAAAAEAAAEAAPQBAAJWUDggMgAAADABAJ0BKgIAAgABQCYloAADcAD+8ut///mwP/bz/wR6Af//0uD//pcH//S4P/SkAAAAQU5NRkYAAAAAAAAAAAABAAABAAD0AQAAVlA4IC4AAAA0AQCdASoCAAIAAAAmJaAAA3AA/vtV4///S4P/+lwf/9Lg/9Lg//rV5Vesq6AA")];
        yield return ["image/jpeg", ".jpg", Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAACAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDi6KKK+ZP3E//Z")];
        yield return ["image/svg+xml", ".svg", Encoding.UTF8.GetBytes("""
            <svg xmlns="http://www.w3.org/2000/svg" width="2" height="2" viewBox="0 0 2 2">
            <style>.picture { stroke: none; }</style>
            <defs><filter id="f"><feGaussianBlur stdDeviation="0"/></filter><mask id="m"><rect width="2" height="2" fill="white"/></mask></defs>
            <rect class="picture" width="2" height="2" mask="url(#m)" filter="url(#f)" fill="red"><animate attributeName="fill" values="red;blue" calcMode="discrete" dur="1s" repeatCount="indefinite"/></rect>
            <script>window.__figvamSvgExecuted = true;</script><image href="https://example.invalid/blocked.svg" width="1" height="1"/>
            </svg>
            """)];
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void OriginalBytesAndMetadataArePreserved(string type, string extension, byte[] bytes)
    {
        var id = Guid.NewGuid();
        var asset = DocumentAssetContentFormat.Inspect(id, type, bytes);
        Assert.NotNull(asset);
        Assert.Equal(type, asset.ContentType);
        Assert.Equal(2, asset.Width);
        Assert.Equal(2, asset.Height);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), asset.Sha256);
        Assert.Equal(bytes.Length, asset.ByteLength);
        Assert.True(DocumentAssetValidator.IsValid([asset]));
        Assert.Contains(type, DocumentAssetContentFormat.SupportedContentTypes);
        var path = $"assets/{id:N}{extension}";
        Assert.Equal(path, DocumentContainerFormat.AssetPath(asset));
        Assert.True(DocumentContainerFormat.IsAssetPath(path));
        Assert.Null(DocumentAssetContentFormat.Inspect(id, type, [1, 2, 3]));
    }

    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY x 'test'>]><svg xmlns='http://www.w3.org/2000/svg'>&x;</svg>")]
    [InlineData("<!DOCTYPE svg SYSTEM 'https://example.invalid/entity'><svg xmlns='http://www.w3.org/2000/svg'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><g></svg>")]
    [InlineData("<svg width='24' height='24'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='4097' height='1'/>")]
    public void SvgRejectsInvalidOrUnboundedXml(string source) =>
        Assert.Null(SafeSvgImage.Inspect(Guid.NewGuid(), "image/svg+xml", Encoding.UTF8.GetBytes(source)));

    [Fact]
    public void SvgDepthAndElementCountAreBounded()
    {
        var prefix = "<svg xmlns='http://www.w3.org/2000/svg' width='2' height='2'>";
        foreach (var source in new[]
        {
            prefix + string.Concat(Enumerable.Repeat("<g>", 65)) + string.Concat(Enumerable.Repeat("</g>", 65)) + "</svg>",
            prefix + string.Concat(Enumerable.Repeat("<g/>", 10001)) + "</svg>"
        })
            Assert.Null(SafeSvgImage.Inspect(Guid.NewGuid(), "image/svg+xml", Encoding.UTF8.GetBytes(source)));
    }
}
