using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FigVam.Application.Documents;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpSvgTintTests
{
    [Fact]
    public async Task OptionalSvgTintPreservesOriginalAssetsAndSurvivesThemesVariantsAndLibraries()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(ServerTestIdentity.Production(key));
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "SVG tint" })).EnsureSuccessStatusCode();
        var grant = await (await user.GrantDocumentAsync(doc)).Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new(grant.GetProperty("endpoint").GetString()!), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + grant.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Raw(string name, object? args = null, bool error = false)
        {
            var result = await mcp.CallToolAsync(name, JsonSerializer.SerializeToElement(args ?? new { })
                .EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value));
            Assert.True((result.IsError == true) == error, name + ": " + result.StructuredContent);
            return result;
        }
        async Task<JsonElement> Call(string name, object? args = null, bool error = false)
            => (await Raw(name, args, error)).StructuredContent!.Value;
        async Task<long> Revision() => (await Call("get_document", new { targetDocumentId = doc })).GetProperty("revision").GetInt64();
        var page = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, width = 160, height = 40 })).GetProperty("screenId").GetGuid();
        var frame = (await Call("create_node", new { parentId = screen, kind = "Frame",
            properties = new { x = 0, y = 0, width = 160, height = 40, backgroundColor = "#FFFFFF", borderWidth = 0 } })).GetProperty("nodeId").GetGuid();
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="40" height="40">
              <rect x="0" y="0" width="10" height="10" fill="#FF0000"/>
              <rect x="15" y="0" width="10" height="10" fill="#0000FF"/>
              <rect x="0" y="15" width="10" height="10" fill="#000000" fill-opacity="0.5"/>
            </svg>
            """;
        var assetId = (await Call("upload_asset", new { svg })).GetProperty("assetId").GetGuid();
        var bitmap = (await Call("upload_asset", new { contentType = "image/png", contentBase64 = Convert.ToBase64String(
            SafeRasterImage.EncodeRgbaPng(1, 1, [255, 0, 0, 255], CancellationToken.None)) })).GetProperty("assetId").GetGuid();
        var token = (await Call("create_token", new { name = "Icon/Foreground", type = "Color", light = "#112233", dark = "#66CCFF" })).GetProperty("tokenId").GetGuid();
        var second = (await Call("create_token", new { name = "Icon/Selected", type = "Color", light = "#00FF00", dark = "#FF00FF" })).GetProperty("tokenId").GetGuid();

        var tinted = (await Call("create_node", new { parentId = frame, kind = "Image", properties = new
        {
            asset = new { assetId }, x = 0, y = 0, width = 40, height = 40, altText = "Original icon", tintColor = new { tokenId = token }
        } })).GetProperty("nodeId").GetGuid();
        var untinted = (await Call("create_node", new { parentId = frame, kind = "Image", properties = new
        {
            asset = new { assetId }, x = 40, y = 0, width = 40, height = 40
        } })).GetProperty("nodeId").GetGuid();
        await Call("create_node", new { parentId = frame, kind = "Image", properties = new
        {
            asset = new { assetId = bitmap }, x = 80, y = 0, width = 40, height = 40, tintColor = "#00FF00"
        } });

        async Task<byte[]> Capture(string theme)
        {
            var r = await Raw("render_screen", new { screenId = screen, theme });
            Assert.Empty(r.StructuredContent!.Value.GetProperty("renderDiagnostics").EnumerateArray());
            var png = Assert.Single(r.Content.OfType<ImageContentBlock>()).DecodedData.ToArray();
            var info = SafeRasterImage.InspectCapture(png);
            Assert.NotNull(info);
            Assert.Equal(160, info.Width);
            Assert.Equal(40, info.Height);
            return SafeRasterImage.DecodeRgba(info, png, CancellationToken.None)!;
        }
        static void Pixel(byte[] data, int x, int y, byte red, byte green, byte blue, int tolerance = 0)
        {
            var actual = data.AsSpan((y * 160 + x) * 4, 4).ToArray();
            Assert.InRange((int)actual[0], red - tolerance, red + tolerance);
            Assert.InRange((int)actual[1], green - tolerance, green + tolerance);
            Assert.InRange((int)actual[2], blue - tolerance, blue + tolerance);
            Assert.Equal(255, actual[3]);
        }
        var light = await Capture("Light");
        var dark = await Capture("Dark");
        Pixel(light, 5, 5, 17, 34, 51);
        Pixel(light, 20, 5, 17, 34, 51);
        Pixel(dark, 5, 5, 102, 204, 255);
        Pixel(dark, 20, 5, 102, 204, 255);
        Pixel(light, 5, 20, 136, 144, 153, 1); // existing source opacity
        Pixel(light, 35, 35, 255, 255, 255); // transparent area, not filled rectangle
        Pixel(light, 45, 5, 255, 0, 0); // SVG without tint
        Pixel(dark, 60, 5, 0, 0, 255);
        Pixel(light, 85, 5, 255, 0, 0); // bitmap never tinted

        var beforeReject = await Revision();
        var wrong = (await Call("create_token", new { name = "Icon/Wrong", type = "Spacing", light = 5, dark = 5 })).GetProperty("tokenId").GetGuid();
        await Call("set_node_properties", new { nodeId = tinted, properties = new { tintColor = new { tokenId = wrong } } }, error: true);
        Assert.Equal(beforeReject + 1, await Revision());
        await Call("set_node_properties", new { nodeId = tinted, properties = new { tintColor = "#00FF0080" } });
        Pixel(await Capture("Light"), 5, 5, 127, 255, 127, 1);
        await Call("remove_node_properties", new { nodeId = tinted, properties = new[] { "tintColor" }, expectedRevision = await Revision() });
        Pixel(await Capture("Light"), 5, 5, 255, 0, 0);
        Assert.False((await Call("get_node", new { nodeId = untinted })).GetProperty("items")[0].GetProperty("properties").TryGetProperty("tintColor", out _));

        // Public parameter and variant use the ordinary Color token contract.
        var componentId = Guid.NewGuid();
        var parameterId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        object Value(Guid id) => new { valueType = "token", tokenId = id };
        object Op(string id, string command, object arguments) => new { id, command, arguments };
        await Call("execute_batch", new { expectedRevision = await Revision(), operations = new[]
        {
            Op("component", "create_component", new { componentId, rootNodeId = tinted, name = "Themed icon", description = "" }),
            Op("parameter", "add_component_parameter", new { definitionId = componentId, parameterId, name = "Foreground",
                type = "TokenReference", tokenType = "Color", defaultValue = Value(token), nodeId = tinted, property = "tintColor" }),
            Op("variant", "add_component_variant", new { definitionId = componentId, variantId, name = "Selected", kind = "Custom",
                baseVariantId = (Guid?)null, parameterChanges = new Dictionary<Guid, object> { [parameterId] = Value(second) } })
        } });
        var instance = (await Call("create_component_instance", new { componentId, parentId = frame, position = 3 })).GetProperty("nodeId").GetGuid();
        await Call("set_node_properties", new { nodeId = instance, properties = new { x = 120, y = 0, width = 40, height = 40 } });
        await Call("set_instance_variant", new { nodeId = instance, variantId });
        Pixel(await Capture("Light"), 125, 5, 0, 255, 0);
        Pixel(await Capture("Dark"), 125, 5, 255, 0, 255);

        var sha = (await Call("get_asset_info", new { assetId })).GetProperty("asset").GetProperty("sha256").GetString();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(svg))), sha);
        await Call("publish_library_version", new { version = "1.0", revision = await Revision(), name = "Icons", rootComponentIds = new[] { componentId } });
        var target = Guid.NewGuid();
        await Call("create_document", new { newDocumentId = target, name = "Consumer" });
        var installed = await Call("install_library_version", new { targetDocumentId = target, sourceDocumentId = doc, version = "1.0", expectedRevision = 0, commandId = Guid.NewGuid() });
        var localComponent = Assert.Single(installed.GetProperty("affectedIds").EnumerateArray()).GetGuid();
        var localDefinition = (await Call("get_component", new { targetDocumentId = target, componentId = localComponent })).GetProperty("component");
        var localRoot = localDefinition.GetProperty("rootNodeId").GetGuid();
        var imported = (await Call("get_node", new { targetDocumentId = target, nodeId = localRoot })).GetProperty("items")[0].GetProperty("properties");
        var importedAsset = imported.GetProperty("asset").GetProperty("assetId").GetGuid();
        var importedToken = Assert.Single(localDefinition.GetProperty("parameters").EnumerateArray())
            .GetProperty("defaultValue").GetProperty("tokenId").GetGuid();
        Assert.Equal("tintColor", Assert.Single(localDefinition.GetProperty("bindings").EnumerateArray()).GetProperty("property").GetString());
        var importedList = await Call("list_tokens", new { targetDocumentId = target });
        Assert.Contains(importedList.GetProperty("items").EnumerateArray(), t => t.GetProperty("id").GetGuid() == importedToken);
        var importedSha = (await Call("get_asset_info", new { targetDocumentId = target, assetId = importedAsset })).GetProperty("asset").GetProperty("sha256").GetString();
        Assert.Equal(sha, importedSha);
    }
}
