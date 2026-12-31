using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Application.Documents;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpComponentShadowTests
{
    [Fact]
    public async Task ShadowParameterUsesExistingBatchContractAndRendersVariantAndOverrideInBothThemes()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(ServerTestIdentity.Production(key));
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Component shadow" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Raw(string name, object? args = null, bool error = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject()
                .ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, values);
            Assert.True(error == (result.IsError == true), name + ": " + result.StructuredContent?.GetRawText());
            return result;
        }
        async Task<JsonElement> Call(string name, object? args = null, bool error = false)
            => (await Raw(name, args, error)).StructuredContent!.Value;
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        object Value(Guid tokenId) => new { valueType = "token", tokenId };
        object Shadow(string color) => new { offsetX = 0, offsetY = 8, blurRadius = 0, spreadRadius = 0, color };
        async Task<Guid> Token(string name, string light, string dark) => (await Call("create_token", new
        { name, type = "Shadow", light = Shadow(light), dark = Shadow(dark) })).GetProperty("tokenId").GetGuid();
        var normal = await Token("normal", "#FF0000", "#00FF00");
        var hover = await Token("hover", "#0000FF", "#FFFF00");
        var custom = await Token("custom", "#FF00FF", "#00FFFF");
        var wrong = (await Call("create_token", new { name = "color", type = "Color", light = "#123456", dark = "#654321" }))
            .GetProperty("tokenId").GetGuid();
        var page = (await Call("create_page")).GetProperty("pageId").GetGuid();
        async Task<Guid> Screen() => (await Call("create_screen", new { pageId = page, width = 200, height = 160 }))
            .GetProperty("screenId").GetGuid();
        var source = await Screen();
        var screen = await Screen();
        var root = (await Call("create_node", new { parentId = source, kind = "Frame",
            properties = new { width = 180, height = 140, backgroundColor = "#FFFFFF" } })).GetProperty("nodeId").GetGuid();
        var button = (await Call("create_node", new { parentId = root, kind = "Button",
            properties = new { x = 20, y = 20, width = 100, height = 50, backgroundColor = "#000000", text = "", borderWidth = 0, cornerRadius = 0 } }))
            .GetProperty("nodeId").GetGuid();
        var component = Guid.NewGuid();
        var parameter = Guid.NewGuid();
        var variant = Guid.NewGuid();
        var batch = await Call("execute_batch", new { expectedRevision = await Revision(), operations = new object[]
        {
            new { id = "component", command = "create_component",
                arguments = new { componentId = component, rootNodeId = root, name = "Card", description = "" } },
            new { id = "shadow", command = "add_component_parameter",
                arguments = new { definitionId = component, parameterId = parameter, name = "Shadow", type = "TokenReference",
                    tokenType = "Shadow", defaultValue = Value(normal), nodeId = button, property = "shadow" } },
            new { id = "variant", command = "add_component_variant",
                arguments = new { definitionId = component, variantId = variant, name = "Hover", kind = "Hover",
                    baseVariantId = (Guid?)null, parameterChanges = new Dictionary<Guid, object> { [parameter] = Value(hover) } } }
        } });
        Assert.Equal(3, batch.GetProperty("results").GetArrayLength());
        var instance = (await Call("create_component_instance", new { componentId = component, parentId = screen, position = 0 }))
            .GetProperty("nodeId").GetGuid();
        await Call("set_node_properties", new { nodeId = instance, properties = new { x = 0, y = 0 } });

        async Task Expect(Guid expected, string origin, string theme, byte[] rgba)
        {
            var effective = (await Call("get_component_instance", new { nodeId = instance }))
                .GetProperty("effectiveParameters").GetProperty(parameter.ToString());
            Assert.Equal(origin, effective.GetProperty("source").GetString());
            Assert.Equal(expected, effective.GetProperty("value").GetProperty("tokenId").GetGuid());
            var captured = await Raw("render_screen", new { screenId = screen, theme });
            var png = Assert.Single(captured.Content.OfType<ImageContentBlock>()).DecodedData.ToArray();
            var image = SafeRasterImage.InspectCapture(png);
            Assert.NotNull(image);
            var pixels = SafeRasterImage.DecodeRgba(image, png, CancellationToken.None);
            Assert.NotNull(pixels);
            // Outside the button (bottom y=70), inside the solid offset shadow.
            Assert.Equal(rgba, pixels.AsSpan((74 * image.Width + 70) * 4, 4).ToArray());
        }
        await Expect(normal, "default", "Light", [255, 0, 0, 255]);
        await Expect(normal, "default", "Dark", [0, 255, 0, 255]);
        await Call("set_instance_variant", new { nodeId = instance, variantId = variant });
        await Expect(hover, "variant", "Light", [0, 0, 255, 255]);
        await Expect(hover, "variant", "Dark", [255, 255, 0, 255]);

        var before = await Revision();
        await Call("set_instance_parameter", new { nodeId = instance, parameterId = parameter, value = Value(wrong) }, true);
        Assert.Equal(before, await Revision());
        await Call("set_instance_parameter", new { nodeId = instance, parameterId = parameter, value = Value(custom) });
        await Expect(custom, "override", "Light", [255, 0, 255, 255]);
        await Expect(custom, "override", "Dark", [0, 255, 255, 255]);
        await Call("reset_instance_parameter", new { nodeId = instance, parameterId = parameter });
        await Expect(hover, "variant", "Dark", [255, 255, 0, 255]);
    }
}
