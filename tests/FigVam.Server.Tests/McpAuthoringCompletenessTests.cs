using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpAuthoringCompletenessTests
{
    [Fact]
    public async Task StylesVariantsHistoryTokenImportConnectorAndAssetPreviewUseExistingDocumentContracts()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-mcp-authoring-" + Guid.NewGuid().ToString("N"));
        config["RemoteJson__Connectors__products__Url"] = "https://does-not-exist.invalid/data";
        config["RemoteJson__Connectors__products__AllowedAuthorities__0__Host"] = "does-not-exist.invalid";
        config["RemoteJson__Connectors__products__SecretId"] = "secret-marker";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        (await user.PutAsJsonAsync(McpTestAccess.Path, new { enabled = true })).EnsureSuccessStatusCode();
        var issued = await (await user.PostAsJsonAsync(McpTestAccess.Path + "/tokens", new { name = "authoring" })).Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(issued.GetProperty("endpoint").GetString()!), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + issued.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Raw(string name, object? arguments = null)
            => await mcp.CallToolAsync(name, JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value));
        async Task<JsonElement> Call(string name, object? arguments = null, bool error = false)
        {
            var result = await Raw(name, arguments);
            Assert.True((result.IsError == true) == error, name + ": " + result.StructuredContent?.GetRawText() + " " + string.Join(" ", result.Content.OfType<TextContentBlock>().Select(t => t.Text)));
            return result.StructuredContent!.Value;
        }
        var published = await mcp.ListToolsAsync();
        foreach (var name in new[] { "upsert_style","delete_style","list_styles","get_style_usages","list_screen_variants","rename_document","delete_page","restore_version","import_design_tokens","get_asset_preview","get_storage_usage","list_dataset_connectors","set_dataset_connector","remove_dataset_connector" })
            Assert.Contains(published, t => t.Name == name);
        Assert.True((await Call("get_storage_usage")).GetProperty("userQuotaBytes").GetInt64() > 0);
        var connectorList = await Call("list_dataset_connectors");
        Assert.Equal("products", connectorList.GetProperty("connectorIds")[0].GetString());
        Assert.DoesNotContain("does-not-exist", connectorList.GetRawText());
        Assert.DoesNotContain("secret-marker", connectorList.GetRawText());
        // Discovery is available even when no document exists.
        var firstPage = await Call("list_commands", new { limit = 100 });
        var secondPage = await Call("list_commands", new { offset = 100, limit = 100 });
        var discovered = firstPage.GetProperty("items").EnumerateArray().Concat(secondPage.GetProperty("items").EnumerateArray()).ToArray();
        Assert.Equal(discovered.Length, firstPage.GetProperty("total").GetInt32());
        Assert.Equal(published.Select(t => t.Name).Order(), discovered.Where(d => d.GetProperty("supportsStandalone").GetBoolean()).Select(d => d.GetProperty("name").GetString()).Order());
        Assert.Equal(McpBatchTools.SupportedCommands.Order(), discovered.Where(d => d.GetProperty("supportsBatch").GetBoolean()).Select(d => d.GetProperty("name").GetString()).Order());
        Assert.Equal("account", (await Call("get_command_schema", new { command = "create_document" })).GetProperty("scope").GetString());
        Assert.True((await Call("get_command_schema", new { command = "get_document" })).GetProperty("readOnly").GetBoolean());
        Assert.True((await Call("get_command_schema", new { command = "undo_document" })).GetProperty("mutatesDocument").GetBoolean());
        Assert.Contains((await Call("get_behavior_schema")).GetProperty("actionKinds").EnumerateArray(), k => k.GetString() == "navigate");
        await Call("list_commands", new { targetDocumentId = Guid.NewGuid() }, true);
        var documentId = Guid.NewGuid();
        await Call("create_document", new { newDocumentId = documentId, name = "Before" });
        await Call("rename_document", new { name = "Renamed" });
        Assert.Equal("Renamed", (await Call("get_document")).GetProperty("name").GetString());
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        var externalFont = new { familyId = Guid.NewGuid(), familyName = "CDN font", faceId = Guid.NewGuid(), faceName = "Regular", weightFrom = 400, weightTo = 400, style = "Normal" };
        var beforeExternal = await Revision();
        var blockedFont = await Call("set_external_font", new { font = externalFont, externalUrl = "https://127.0.0.1/s/a/v1/b.woff2", expectedRevision = beforeExternal }, true);
        Assert.Equal("INVALID_EXTERNAL_FONT_URL", blockedFont.GetProperty("code").GetString());
        Assert.Equal(beforeExternal, await Revision());
        const string fontUrl = "https://fonts.gstatic.com/s/oswald/v57/TK3_WkUHHAIjg75cFRf3bXL8LICs1_FvsUZiZQ.woff2";
        await Call("set_external_font", new { font = externalFont, externalUrl = fontUrl, expectedRevision = beforeExternal });
        var fonts = await Call("list_assets");
        Assert.Empty(fonts.GetProperty("assets").EnumerateArray());
        var fontFace = Assert.Single(Assert.Single(fonts.GetProperty("fonts").EnumerateArray()).GetProperty("faces").EnumerateArray());
        Assert.Equal(fontUrl, fontFace.GetProperty("externalUrl").GetString());
        await Call("set_external_font", new { font = externalFont, externalUrl = (string?)null, expectedRevision = await Revision() });
        Assert.Empty((await Call("list_assets")).GetProperty("fonts").EnumerateArray());
        var pageId = (await Call("create_page", new { name = "Page" })).GetProperty("pageId").GetGuid();
        var screenId = (await Call("create_screen", new { pageId, width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var nodeId = (await Call("create_node", new { parentId = screenId, kind = "Text", properties = new { text = "Hello" } })).GetProperty("nodeId").GetGuid();
        var styleId = Guid.NewGuid();
        object style = new { id = styleId, name = "Reusable text", type = "TextStyle", fields = new { fontSize = new { type = "number", value = 18 } } };
        await Call("upsert_style", new { style, expectedRevision = await Revision() });
        var list = await Call("list_styles", new { search = "Reusable" });
        Assert.Equal(styleId, list.GetProperty("items")[0].GetProperty("id").GetGuid());
        var rest = await user.GetFromJsonAsync<JsonElement>($"/api/v1/documents/{documentId}/styles");
        Assert.Equal(styleId, rest.GetProperty("items")[0].GetProperty("id").GetGuid());
        await Call("set_node_properties", new { nodeId, properties = new { textStyle = new { styleId } } });
        Assert.NotEmpty((await Call("get_style_usages", new { styleId })).GetProperty("items").EnumerateArray());
        var beforeReject = await Revision();
        await Call("delete_style", new { styleId, expectedRevision = beforeReject }, true);
        Assert.Equal(beforeReject, await Revision());
        await Call("remove_node_properties", new { nodeId, properties = new[] { "textStyle" }, expectedRevision = await Revision() });
        await Call("delete_style", new { styleId, expectedRevision = await Revision() });
        Assert.Empty((await Call("list_styles")).GetProperty("items").EnumerateArray());
        var beforeInvalidVariant = await Revision();
        var missingVariant = await Call("create_screen_variant", new { screenId, name = "Missing" }, true);
        Assert.Equal("INVALID_TOOL_ARGUMENTS", missingVariant.GetProperty("code").GetString());
        Assert.Equal("arguments.variantId", missingVariant.GetProperty("propertyPath").GetString());
        Assert.Equal("Missing", missingVariant.GetProperty("actual").GetString());
        var invalidVariant = await Call("create_screen_variant", new { screenId, variantId = "not-a-guid", name = "Invalid" }, true);
        Assert.Equal("INVALID_TOOL_ARGUMENTS", invalidVariant.GetProperty("code").GetString());
        Assert.Equal("arguments.variantId", invalidVariant.GetProperty("propertyPath").GetString());
        Assert.DoesNotContain("not-a-guid", invalidVariant.GetRawText());
        Assert.Equal(beforeInvalidVariant, await Revision());
        var variantId = Guid.NewGuid();
        await Call("create_screen_variant", new { screenId, variantId, name = "Option" });
        await Call("set_screen_variant_properties", new { screenId, variantId, nodeId, properties = new { text = "Variant" }, expectedRevision = await Revision() });
        var variant = (await Call("list_screen_variants", new { screenId, variantId })).GetProperty("items")[0];
        Assert.Equal(variantId, variant.GetProperty("id").GetGuid());
        Assert.Equal("text", variant.GetProperty("overrides")[0].GetProperty("property").GetString());
        // The MCP catalog exposes a compact responsive layer with ordinary variant selection.
        var mobileId = Guid.NewGuid();
        await Call("create_screen_variant", new { screenId, variantId = mobileId, name = "Mobile", widthRange = new { maxWidth = 600 } });
        await Call("set_screen_variant_properties", new { screenId, variantId = mobileId, nodeId, properties = new { width = 90 }, expectedRevision = await Revision() });
        var mobile = (await Call("list_screen_variants", new { screenId, variantId = mobileId })).GetProperty("items")[0];
        Assert.Equal(600, mobile.GetProperty("widthRange").GetProperty("maxWidth").GetDouble());
        var responsive = await Call("get_screen_layout", new { screenId, viewportWidth = 390, variantId });
        Assert.Equal(mobileId, responsive.GetProperty("activeBreakpointId").GetGuid());
        Assert.Equal(390, responsive.GetProperty("boxes").EnumerateArray().Single(b => b.GetProperty("objectId").GetGuid() == screenId).GetProperty("bounds").GetProperty("width").GetDouble());
        Assert.Equal(90, responsive.GetProperty("boxes").EnumerateArray().Single(b => b.GetProperty("objectId").GetGuid() == nodeId).GetProperty("bounds").GetProperty("width").GetDouble());
        var beforeRender = await Revision();
        var rendered = await Raw("render_screen", new { screenId, viewportWidth = 390 });
        Assert.False(rendered.IsError == true, rendered.StructuredContent?.GetRawText());
        Assert.Equal(390, ScreenCaptureResult.FromPng(Assert.Single(rendered.Content.OfType<ImageContentBlock>()).DecodedData.ToArray()).Width);
        Assert.Equal(beforeRender, await Revision());
        await Call("edit_screen_breakpoint", new { screenId, variantId = mobileId, name = "Phone", widthRange = new { maxWidth = 500 }, expectedRevision = await Revision() });
        Assert.Equal("Phone", (await Call("list_screen_variants", new { screenId, variantId = mobileId })).GetProperty("items")[0].GetProperty("name").GetString());
        await Call("edit_screen_breakpoint", new { screenId, variantId = mobileId, name = (string?)null, widthRange = (object?)null, expectedRevision = await Revision() });
        const string dtcg = """{"color":{"$type":"color","$value":{"colorSpace":"srgb","components":[1,0,0],"alpha":1}},"space":{"$type":"dimension","$value":{"value":8,"unit":"px"}}}""";
        await Call("import_design_tokens", new { lightJson = dtcg, darkJson = dtcg, dimensionTypes = new Dictionary<string,string> { ["space"] = "Spacing" }, expectedRevision = await Revision() });
        Assert.Equal(2, (await Call("list_tokens")).GetProperty("items").GetArrayLength());
        var datasetId = Guid.NewGuid();
        await Call("create_dataset", new { datasetId, name = "Catalog", fixtureJson = "[1]" });
        await Call("set_dataset_connector", new { datasetId, connectorId = "products", expectedRevision = await Revision() });
        Assert.Contains("products", (await Call("get_dataset", new { datasetId })).GetRawText());
        await Call("remove_dataset_connector", new { datasetId, expectedRevision = await Revision() });
        Assert.DoesNotContain("products", (await Call("get_dataset", new { datasetId })).GetRawText());
        Assert.Contains("[1]", (await Call("get_dataset_fixture", new { datasetId })).GetRawText());
        var assetId = Guid.NewGuid();
        await Call("upload_asset", new { assetId, svg = """<svg xmlns="http://www.w3.org/2000/svg" width="640" height="320"><rect width="640" height="320" fill="red"/></svg>""" });
        var beforePreview = await Revision();
        var preview = await Raw("get_asset_preview", new { assetId, maxSize = 128 });
        Assert.True(preview.IsError != true, string.Join(" ", preview.Content.OfType<TextContentBlock>().Select(t => t.Text)));
        var png = Assert.Single(preview.Content.OfType<ImageContentBlock>());
        var image = ScreenCaptureResult.FromPng(png.DecodedData.ToArray());
        Assert.Equal((128,64), (image.Width,image.Height));
        Assert.Equal(beforePreview, await Revision());
        await Call("get_asset_preview", new { assetId = Guid.NewGuid() }, true);
        var saved = await Call("save_version", new { name = "Before deleting page" });
        var versionId = saved.GetProperty("versionId").GetGuid();
        await Call("delete_page", new { pageId, expectedRevision = await Revision() });
        Assert.Empty((await Call("list_pages")).GetProperty("items").EnumerateArray());
        await Call("restore_version", new { versionId });
        Assert.Equal(pageId, (await Call("list_pages")).GetProperty("items")[0].GetProperty("id").GetGuid());
    }
}
