using System.Net;
using System.IO.Compression;
using System.Text;
using FigVam.Domain.Documents;
using FigVam.Server.Documents;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

public sealed class ExternalImageDownloaderTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("168.63.129.16")]
    [InlineData("100.100.100.200")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:7f00:1::1")]
    [InlineData("64:ff9b::7f00:1")]
    public void NonPublicAddressesAreDenied(string address) =>
        Assert.False(ExternalImageDownloader.IsPublicAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("2606:4700:4700::1111")]
    public void PublicAddressesAreAllowed(string address) =>
        Assert.True(ExternalImageDownloader.IsPublicAddress(IPAddress.Parse(address)));

    [Fact]
    public async Task ResolutionRejectsAnyPrivateAddressAndDoesNotResolveAgain()
    {
        int calls = 0;
        Task<IPAddress[]> Resolve(string _, CancellationToken ct)
        {
            calls++;
            return Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Loopback });
        }
        await Assert.ThrowsAsync<ExternalImageDownloader.ForbiddenDestinationException>(() =>
            ExternalImageDownloader.ResolvePublicAddressesAsync("example.com", Resolve, default));
        Assert.Equal(1, calls);
        var pinned = await ExternalImageDownloader.ResolvePublicAddressesAsync("example.com",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") }), default);
        Assert.Equal(IPAddress.Parse("8.8.8.8"), Assert.Single(pinned));
    }

    [Theory]
    [InlineData("file:///etc/passwd", "INVALID_ASSET_URL")]
    [InlineData("ftp://example.com/image", "INVALID_ASSET_URL")]
    [InlineData("https://user:password@example.com/image", "ASSET_URL_FORBIDDEN")]
    public async Task InvalidUrlsAreRejectedBeforeNetwork(string url, string code)
    {
        using var downloader = new ExternalImageDownloader(new Handler((_, _) =>
            throw new InvalidOperationException("No network call expected")));
        Assert.Equal(code, (await downloader.DownloadAsync(url, default)).Code);
    }

    [Fact]
    public async Task RedirectToPrivateAddressIsDeniedBeforeRequest()
    {
        var requests = 0;
        using var downloader = new ExternalImageDownloader(new Handler((request, _) =>
        {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri("http://169.254.169.254/image") } });
        }));
        var result = await downloader.DownloadAsync("https://example.com/image", default);
        Assert.Equal("ASSET_URL_FORBIDDEN", result.Code);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task OriginalBytesSurviveDownloadRegardlessOfMediaType()
    {
        var original = DocumentAssetTests.Png();
        using var downloader = new ExternalImageDownloader(new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(original) { Headers = { ContentType = new("application/octet-stream") } } })));
        var result = await downloader.DownloadAsync("https://example.com/image", default);
        Assert.Equal("OK", result.Code);
        Assert.Equal(original, result.Content);
    }

    [Fact]
    public async Task CompressedResponseIsBoundedAfterDecompression()
    {
        using var body = new MemoryStream();
        using (var gzip = new GZipStream(body, CompressionLevel.Fastest, true))
            gzip.Write(new byte[DocumentAssetValidator.MaxAssetBytes + 1]);
        using var downloader = new ExternalImageDownloader(new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(body.ToArray()) { Headers = { ContentEncoding = { "gzip" } } } })));
        Assert.Equal("ASSET_TOO_LARGE", (await downloader.DownloadAsync("https://example.com/image", default)).Code);
    }

    [Fact]
    public async Task CancelledDownloadPropagatesCancellation()
    {
        using var downloader = new ExternalImageDownloader(new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var cancel = new CancellationTokenSource();
        var operation = downloader.DownloadAsync("https://example.com/image", cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
    }

    [Fact]
    public void SvgEncodingIsUtf8WithoutBomAndChecksActualByteSize()
    {
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg'>Привет</svg>";
        Assert.Equal(Encoding.UTF8.GetBytes(svg), McpAssetTools.EncodeSvg(svg).Content);
        Assert.Equal("INVALID_ASSET", McpAssetTools.EncodeSvg("<?xml version='1.0' encoding='utf-16'?>" + svg).Code);
        Assert.Equal("ASSET_TOO_LARGE", McpAssetTools.EncodeSvg(new string('Ж', DocumentAssetValidator.MaxAssetBytes / 2 + 1)).Code);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
