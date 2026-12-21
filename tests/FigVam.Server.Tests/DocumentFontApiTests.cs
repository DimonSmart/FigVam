using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FigVam.Server.Documents;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class DocumentFontApiTests
{
    [Fact]
    public async Task FontUploadUsesDocumentPermissionsAndPublishesFaces()
    {
        using var key = RSA.Create(2048);
        var config = Production(key);
        var directory = Path.Combine(Path.GetTempPath(), "figvam-font-api-" + Guid.NewGuid());
        config["Storage__Directory"] = directory;
        var documentId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var regularAssetId = Guid.NewGuid();
        var regularFaceId = Guid.NewGuid();
        var (regularType, regularBytes) = McpAssetFontFixtures.Formats().Single(f => f.Type == "font/woff2");
        var (italicType, italicBytes) = McpAssetFontFixtures.Formats().Single(f => f.Type == "font/otf");
        var assets = $"/api/v1/documents/{documentId}/assets";
        string UploadPath(Guid assetId, Guid faceId, string name, int min, int max, string style) =>
            $"{assets}/{assetId}/font?commandId={Guid.NewGuid()}&familyId={familyId}&familyName=Test%20Fonts&faceId={faceId}&faceName={name}&weightFrom={min}&weightTo={max}&style={style}";

        try
        {
            await using var server = new ServerProcess(config);
            await server.WaitUntilReadyAsync();
            using var client = server.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "owner"));
            Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId })).StatusCode);

            var regularPath = UploadPath(regularAssetId, regularFaceId, "Regular", 400, 400, "normal");
            using var unsupported = await Put(client, regularPath, regularBytes, "image/png");
            Assert.Equal(415, (int)unsupported.StatusCode);
            using var corrupt = await Put(client, UploadPath(regularAssetId, regularFaceId, "Regular", 400, 400, "normal"), [1, 2, 3], regularType);
            Assert.Equal(400, (int)corrupt.StatusCode);
            Assert.Equal("INVALID_ASSET", (await corrupt.Content.ReadFromJsonAsync<ApiError>())!.Code);
            using var regular = await Put(client, regularPath, regularBytes, regularType);
            Assert.Equal(200, (int)regular.StatusCode);
            var result = (await regular.Content.ReadFromJsonAsync<CommandResponse>())!;
            Assert.Equal(new[] { regularAssetId }, result.AffectedIds);

            using var overlapping = await Put(client, UploadPath(Guid.NewGuid(), Guid.NewGuid(), "Overlap", 200, 500, "normal"), italicBytes, italicType);
            Assert.Equal(400, (int)overlapping.StatusCode);
            Assert.Equal("INVALID_FONT_MANIFEST", (await overlapping.Content.ReadFromJsonAsync<ApiError>())!.Code);

            var italicAssetId = Guid.NewGuid();
            var italicFaceId = Guid.NewGuid();
            using var italic = await Put(client, UploadPath(italicAssetId, italicFaceId, "Italic", 400, 400, "italic"), italicBytes, italicType);
            Assert.Equal(200, (int)italic.StatusCode);
            var manifest = JsonNode.Parse(await client.GetStringAsync(assets))!;
            var family = Assert.Single(manifest["fonts"]!.AsArray());
            Assert.Equal(familyId, family!["id"]!.GetValue<Guid>());
            Assert.Equal("Test Fonts", family["name"]!.GetValue<string>());
            Assert.Equal(new[] { regularFaceId, italicFaceId }, family["faces"]!.AsArray().Select(face => face!["id"]!.GetValue<Guid>()));
            Assert.Equal(regularBytes, await client.GetByteArrayAsync($"{assets}/{regularAssetId}"));

            var openapi = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
            var types = openapi["paths"]!["/api/v1/documents/{documentId}/assets/{assetId}/font"]!["put"]!["requestBody"]!["content"]!;
            Assert.Equal("binary", types["font/woff2"]!["schema"]!["format"]!.GetValue<string>());
            Assert.Null(types["image/png"]);

            Assert.Equal(200, (int)(await client.PutAsJsonAsync($"/api/v1/documents/{documentId}/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: "viewer"));
            Assert.Equal(italicBytes, await client.GetByteArrayAsync($"{assets}/{italicAssetId}"));
            using var denied = await Put(client, UploadPath(Guid.NewGuid(), Guid.NewGuid(), "Denied", 500, 500, "normal"), regularBytes, regularType);
            Assert.Equal(403, (int)denied.StatusCode);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static async Task<HttpResponseMessage> Put(HttpClient client, string path, byte[] bytes, string type)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return await client.SendAsync(request);
    }
}
