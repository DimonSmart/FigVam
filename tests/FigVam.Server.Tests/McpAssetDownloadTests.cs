using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Server.Mcp;
using Microsoft.AspNetCore.DataProtection;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpAssetDownloadTests
{
    [Fact]
    public void ExpiredOrInvalidTicketIsRejected()
    {
        var protection = new EphemeralDataProtectionProvider();
        var ticket = new McpAssetDownloads.Ticket("owner", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, null);
        var expired = McpAssetDownloads.Protector(protection).Protect(JsonSerializer.Serialize(ticket), DateTimeOffset.UtcNow.AddSeconds(-1));
        Assert.Null(McpAssetDownloads.Unprotect(protection, expired));
        Assert.Null(McpAssetDownloads.Unprotect(protection, "invalid"));
        var valid = McpAssetDownloads.Protector(protection).Protect(JsonSerializer.Serialize(ticket), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(ticket, McpAssetDownloads.Unprotect(protection, valid));
    }

    [Fact]
    public async Task OriginalImageAndUploadedFontDownloadsAreCompactPinnedAndRevocable()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(ServerTestIdentity.Production(key));
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        using var downloader = server.CreateClient(); // no cookies or bearer credentials
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Original assets" })).EnsureSuccessStatusCode();
        using var granted = await user.GrantDocumentAsync(doc);
        granted.EnsureSuccessStatusCode();
        var credentials = await granted.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(credentials.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + credentials.GetProperty("token").GetString() }
        }));
        async Task<JsonElement> Call(string name, object? args = null, bool error = false)
        {
            var result = await mcp.CallToolAsync(name, args is null ? null : JsonSerializer.SerializeToElement(args)
                .EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value));
            Assert.Equal(error, result.IsError == true);
            return result.StructuredContent!.Value;
        }
        var schema = (await mcp.ListToolsAsync()).Single(t => t.Name == "get_asset_info").JsonSchema;
        Assert.Equal("boolean", schema.GetProperty("properties").GetProperty("download").GetProperty("type").GetString());
        var root = $"/api/v1/documents/{doc}/assets";
        var pixels = new byte[512 * (512 * 3 + 1)];
        for (var y = 0; y < 512; y++) RandomNumberGenerator.Fill(pixels.AsSpan(y * (512 * 3 + 1) + 1, 512 * 3));
        var image = DocumentAssetTests.Png(width: 512, height: 512, raw: pixels);
        Assert.True(image.Length > 256 * 1024);
        var imageId = Guid.NewGuid();
        using var body = new ByteArrayContent(image);
        body.Headers.ContentType = new("image/png");
        (await user.PutAsync(root + $"/{imageId}?commandId={Guid.NewGuid()}", body)).EnsureSuccessStatusCode();
        var info = await Call("get_asset_info", new { assetId = imageId });
        Assert.False(info.TryGetProperty("downloadUrl", out _));
        var original = await Call("get_asset_info", new { assetId = imageId, download = true });
        var originalUrl = original.GetProperty("downloadUrl").GetString()!;
        Assert.True(original.GetRawText().Length < 4096);
        Assert.Equal(info.GetProperty("revision").GetInt64(), original.GetProperty("revision").GetInt64());
        Assert.InRange(original.GetProperty("downloadExpiresAt").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddMinutes(9), DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.Equal(new Uri(credentials.GetProperty("endpoint").GetString()!).Authority, new Uri(originalUrl).Authority);
        await Check(originalUrl, image, "image/png", ".png");

        // Historical revision and named saved version retain the exact bytes
        // even after the same stable asset ID is replaced.
        var versionId = (await Call("save_version", new { name = "Before replacement" })).GetProperty("versionId").GetGuid();
        var savedUrl = (await Call("get_asset_info", new { assetId = imageId, versionId, download = true })).GetProperty("downloadUrl").GetString()!;
        var currentRevision = (await Call("get_document")).GetProperty("revision").GetInt64();
        var replacement = DocumentAssetTests.Png();
        await Call("replace_asset", new { assetId = imageId, contentType = "image/png", contentBase64 = Convert.ToBase64String(replacement), expectedRevision = currentRevision });
        await Check(originalUrl, image, "image/png", ".png");
        await Check(savedUrl, image, "image/png", ".png");
        var newUrl = (await Call("get_asset_info", new { assetId = imageId, download = true })).GetProperty("downloadUrl").GetString()!;
        await Check(newUrl, replacement, "image/png", ".png");

        var fontUrls = new List<string>();
        foreach (var (fontType, fontBytes) in McpAssetFontFixtures.Formats())
        {
            var font = new { familyId = Guid.NewGuid(), familyName = "Download probe " + fontType[5..], faceId = Guid.NewGuid(), faceName = "Regular", weightFrom = 400, weightTo = 400, style = "Normal" };
            var fontAsset = (await Call("upload_asset", new { contentType = fontType, contentBase64 = Convert.ToBase64String(fontBytes), font })).GetProperty("assetId").GetGuid();
            var fontInfo = await Call("get_asset_info", new { assetId = fontAsset, download = true });
            var fontUrl = fontInfo.GetProperty("downloadUrl").GetString()!;
            fontUrls.Add(fontUrl);
            await Check(fontUrl, fontBytes, fontType, FigVam.Application.Documents.DocumentAssetContentFormat.Extension(fontType)!);
        }
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg'><rect width='12' height='8'/></svg>";
        var svgId = (await Call("upload_asset", new { svg })).GetProperty("assetId").GetGuid();
        var svgUrl = (await Call("get_asset_info", new { assetId = svgId, download = true })).GetProperty("downloadUrl").GetString()!;
        await Check(svgUrl, System.Text.Encoding.UTF8.GetBytes(svg), "image/svg+xml", ".svg");
        var unchanged = (await Call("get_document")).GetProperty("revision").GetInt64();
        await Call("get_asset_info", new { assetId = svgId, download = true });
        Assert.Equal(unchanged, (await Call("get_document")).GetProperty("revision").GetInt64());

        Assert.Equal("ASSET_NOT_FOUND", (await Call("get_asset_info", new { assetId = Guid.NewGuid(), download = true }, true)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await downloader.GetAsync(new Uri(originalUrl).GetLeftPart(UriPartial.Path) + "?ticket=invalid")).StatusCode);
        // Removing the document invalidates existing URLs, including after re-add.
        (await user.PutAsJsonAsync(McpTestAccess.Path + "/documents", new { documentIds = Array.Empty<Guid>() })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await downloader.GetAsync(originalUrl)).StatusCode);
        (await user.PutAsJsonAsync(McpTestAccess.Path + "/documents", new { documentIds = new[] { doc } })).EnsureSuccessStatusCode();
        var refreshed = (await Call("get_asset_info", new { assetId = imageId, download = true })).GetProperty("downloadUrl").GetString()!;
        Assert.Equal(HttpStatusCode.NotFound, (await downloader.GetAsync(originalUrl)).StatusCode);
        await Check(refreshed, replacement, "image/png", ".png");
        (await user.DeleteAsync(McpTestAccess.Path + "/connections")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await downloader.GetAsync(refreshed)).StatusCode);
        foreach (var fontUrl in fontUrls)
            Assert.Equal(HttpStatusCode.NotFound, (await downloader.GetAsync(fontUrl)).StatusCode);

        async Task Check(string url, byte[] expected, string mime, string extension)
        {
            using var response = await downloader.GetAsync(url);
            response.EnsureSuccessStatusCode();
            Assert.Equal(mime, response.Content.Headers.ContentType!.MediaType);
            Assert.Equal(expected, await response.Content.ReadAsByteArrayAsync());
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
            Assert.EndsWith(extension, response.Content.Headers.ContentDisposition.FileNameStar);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("\"" + Convert.ToHexStringLower(SHA256.HashData(expected)) + "\"", response.Headers.ETag!.Tag);
        }
    }
}
