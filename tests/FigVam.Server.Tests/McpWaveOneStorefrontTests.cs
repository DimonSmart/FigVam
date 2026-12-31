using System.Net.Http.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpWaveOneStorefrontTests
{
    [Fact]
    public async Task StorefrontCanBeBuiltAndExercisedThroughMcpOnly()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-wave-one-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "300";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var documentId = Guid.NewGuid();
        // Bootstrap the document and its access grant, as the editor would.
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId, name = "MCP storefront" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(documentId);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<CallToolResult> Raw(string name, object? args = null)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            if (name == "simulate_preview") values.TryAdd("responseMode", "Full");
            return await mcp.CallToolAsync(name, values);
        }
        async Task<JsonElement> Call(string name, object? args = null, bool rejected = false)
        {
            var result = await Raw(name, args);
            Assert.True((result.IsError == true) == rejected, name + ": " + (result.StructuredContent?.GetRawText() ?? JsonSerializer.Serialize(result.Content)));
            return result.StructuredContent!.Value;
        }
        async Task<long> Revision() => (await Call("get_document")).GetProperty("revision").GetInt64();
        async Task<Guid> Node(Guid parentId, string kind, object properties) =>
            (await Call("create_node", new { parentId, kind, properties })).GetProperty("nodeId").GetGuid();
        async Task<Guid> Screen(Guid pageId, string name, int width = 1000, int height = 800) =>
            (await Call("create_screen", new { pageId, name, width, height })).GetProperty("screenId").GetGuid();
        static object Op(string id, string command, object arguments) => new { id, command, arguments };
        static object Ref(string value) => new Dictionary<string, string> { ["$ref"] = value };
        static object Text(string value) => new { valueType = "text", value };
        static object Number(double value) => new { valueType = "number", value };
        static object Bool(bool value) => new { valueType = "bool", value };
        static object Asset(Guid assetId) => new { valueType = "asset", assetId };
        var resultSchemas = new Dictionary<string, JsonSchema>();
        async Task<JsonElement> Batch(params object[] operations)
        {
            var result = await Call("execute_batch", new { expectedRevision = await Revision(), operations });
            var steps = result.GetProperty("results");
            Assert.Equal(operations.Length, steps.GetArrayLength());
            for (var i = 0; i < operations.Length; i++)
            {
                var command = JsonSerializer.SerializeToElement(operations[i]).GetProperty("command").GetString()!;
                if (!resultSchemas.TryGetValue(command, out var validator))
                {
                    var schema = (await Call("get_command_schema", new { command })).GetProperty("batchResultSchema");
                    validator = JsonSchema.Build(schema, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
                    resultSchemas.Add(command, validator);
                }
                Assert.True(validator.EvaluateNode(JsonNode.Parse(steps[i].GetRawText())!).IsValid, command);
            }
            return result;
        }

        var pageId = (await Call("create_page", new { name = "Shop" })).GetProperty("pageId").GetGuid();
        var screenId = await Screen(pageId, "Products");
        var library = await Screen(pageId, "Component library");
        var overlay = await Screen(pageId, "Cart", 360, 240);
        var cart = await Node(screenId, "Button", new { x = 800, y = 16, text = "Cart" });
        var close = await Node(overlay, "Button", new { x = 200, y = 16, text = "Close" });
        var disabled = await Node(screenId, "Button", new { x = 800, y = 64, text = "Unavailable", enabled = false });
        var reset = await Node(screenId, "Button", new { x = 800, y = 110, text = "Reset" });
        var check = await Node(screenId, "Checkbox", new { x = 800, y = 155, text = "In stock only" });

        var icons = await Call("list_icons", new { search = "shopping-cart", limit = 20 });
        Assert.Contains(icons.GetProperty("items").EnumerateArray(), n => n.GetString() == "shopping-cart");
        await Node(cart, "Icon", new { iconName = "shopping-cart", width = 20, height = 20 });
        await Node(cart, "Text", new { text = "Cart", x = 24, width = 80 });
        var grid = await Node(screenId, "Frame", new { x = 16, y = 64, width = 760, height = 400,
            layout = "Grid", gridColumns = "Fill:1, Fill:1, Fill:1", gridRows = "Content, Content", gridColumnGap = 12, gridRowGap = 12 });
        var gridSchema = (await Call("get_node_schema", new { kind = "Frame", detail = "full", properties = new[] { "gridRow", "gridColumn" } }))
            .GetProperty("properties").GetProperty("gridRow");
        Assert.Contains("0 = automatic", gridSchema.GetProperty("hint").GetString()!);

        var root = await Node(library, "Frame", new { width = 220, height = 180, backgroundColor = "#FFFFFF", cornerRadius = 8 });
        var title = await Node(root, "Text", new { x = 12, y = 12, text = "Product", width = 180 });
        var price = await Node(root, "NumericInput", new { x = 12, y = 92, width = 100, maximum = 1000, value = 49 });
        var assetId = (await Call("upload_asset", new { svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"80\" height=\"40\"><rect width=\"80\" height=\"40\" fill=\"#8FAAC5\"/></svg>" })).GetProperty("assetId").GetGuid();
        var image = await Node(root, "Image", new { x = 12, y = 40, width = 80, height = 40, asset = new { assetId } });
        var available = await Node(root, "Checkbox", new { x = 12, y = 134, width = 180, text = "Available", @checked = true });
        var slotContainer = await Node(root, "Frame", new { x = 120, y = 45, width = 90, height = 45 });
        var componentId = Guid.NewGuid();
        var titleId = Guid.NewGuid();
        var priceId = Guid.NewGuid();
        var imageId = Guid.NewGuid();
        var availableId = Guid.NewGuid();
        var slotId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        object Parameter(Guid parameterId, string name, string type, Guid nodeId, string property, object defaultValue) =>
            new { definitionId = componentId, parameterId, name, type, nodeId, property, defaultValue };
        await Batch(
            Op("component", "create_component", new { componentId, rootNodeId = root, name = "product-card", description = "" }),
            Op("title", "add_component_parameter", Parameter(titleId, "Title", "Text", title, "text", Text("Product"))),
            Op("price", "add_component_parameter", Parameter(priceId, "Price", "Number", price, "value", Number(49))),
            Op("image", "add_component_parameter", Parameter(imageId, "Image", "Asset", image, "asset", Asset(assetId))),
            Op("available", "add_component_parameter", Parameter(availableId, "Available", "Bool", available, "checked", Bool(true))),
            Op("slot", "add_component_slot", new { definitionId = componentId, slotId, name = "Badge", containerNodeId = slotContainer }),
            Op("variant", "add_component_variant", new { definitionId = componentId, variantId, name = "Sold out", kind = "Custom",
                baseVariantId = (Guid?)null, parameterChanges = new Dictionary<Guid, object> { [availableId] = Bool(false) } }));

        var cards = await Batch(Enumerable.Range(0, 5).SelectMany(i => new[]
        {
            Op("card" + i, "create_component_instance", new { componentId, parentId = grid, position = i }),
            Op("layout" + i, "set_node_properties", new { nodeId = Ref("card" + i + ".nodeId"), properties = new { gridRow = i / 3 + 1, gridColumn = i % 3 + 1 } })
        }).ToArray());
        var first = cards.GetProperty("results")[0].GetProperty("nodeId").GetGuid();
        var fifth = cards.GetProperty("results")[8].GetProperty("nodeId").GetGuid();
        Assert.Equal(5, (await Call("get_component_usages", new { componentId })).GetProperty("total").GetInt32());
        async Task<JsonElement> Effective(Guid nodeId, Guid parameterId) =>
            (await Call("get_component_instance", new { nodeId })).GetProperty("effectiveParameters").GetProperty(parameterId.ToString());
        Assert.Equal("default", (await Effective(first, titleId)).GetProperty("source").GetString());
        await Call("set_instance_variant", new { nodeId = first, variantId });
        Assert.Equal("variant", (await Effective(first, availableId)).GetProperty("source").GetString());
        await Call("set_instance_parameter", new { nodeId = first, parameterId = availableId, value = Bool(true) });
        Assert.Equal("override", (await Effective(first, availableId)).GetProperty("source").GetString());
        await Call("reset_instance_parameter", new { nodeId = first, parameterId = availableId });
        Assert.Equal("variant", (await Effective(first, availableId)).GetProperty("source").GetString());
        await Call("set_instance_variant", new { nodeId = first, variantId = (Guid?)null });
        Assert.Equal("default", (await Effective(first, availableId)).GetProperty("source").GetString());
        await Call("set_instance_parameter", new { nodeId = first, parameterId = titleId, value = Text("Keyboard") });
        await Call("set_instance_parameter", new { nodeId = first, parameterId = priceId, value = Number(49) });
        var badge = await Node(first, "Text", new { text = "Sale" });
        await Call("set_component_slot_content", new { nodeId = first, slotId, contentNodeIds = new[] { badge } });
        Assert.Equal(badge, (await Call("get_component_instance", new { nodeId = first })).GetProperty("slotContent").GetProperty(slotId.ToString())[0].GetGuid());
        await Call("set_component_slot_content", new { nodeId = first, slotId, contentNodeIds = Array.Empty<Guid>() });
        await Call("detach_component_instance", new { nodeId = fifth, expectedRevision = await Revision() });
        Assert.Equal(4, (await Call("get_component_usages", new { componentId })).GetProperty("total").GetInt32());

        const string fixture = """{"products":[{"title":"Keyboard","price":49},{"title":"Mouse","price":25},{"title":"Monitor","price":299}]}""";
        var list = await Node(screenId, "Frame", new { x = 16, y = 480, width = 760, height = 280, layout = "Vertical", gap = 8 });
        var template = await Node(list, "Text", new { text = "Product", width = 200 });
        var empty = await Node(list, "Text", new { text = "No products", width = 200 });
        static object BindingPath(string name, string expectedType) => new { path = new[] { new { type = "property", name } }, operation = "Value", expectedType };
        var datasetBatch = await Batch(
            Op("products", "create_dataset", new { name = "products", fixtureJson = fixture }),
            Op("repeater", "set_repeater", new { nodeId = list, repeater = new
            {
                datasetId = Ref("products.datasetId"), items = BindingPath("products", "Array"), templateNodeId = template, emptyViewNodeId = empty,
                bindings = new[] { new { nodeId = template, property = "text", binding = BindingPath("title", "String") } },
                itemKey = "title", view = new { sort = new[] { new { binding = BindingPath("title", "String"), descending = false } }, selection = "Multiple" }
            }}));
        var datasetId = datasetBatch.GetProperty("results")[0].GetProperty("datasetId").GetGuid();
        Assert.Equal(1, (await Call("list_datasets")).GetProperty("total").GetInt32());
        Assert.Equal(datasetId, (await Call("get_repeater", new { nodeId = list })).GetProperty("repeater").GetProperty("datasetId").GetGuid());
        Assert.Equal(3, (await Call("evaluate_repeater", new { nodeId = list })).GetProperty("total").GetInt32());
        await Call("replace_dataset_fixture", new { datasetId, expectedRevision = await Revision(), fixtureJson = """{"products":[]}""" });
        var emptyResult = await Call("evaluate_repeater", new { nodeId = list });
        Assert.Equal(0, emptyResult.GetProperty("total").GetInt32());
        Assert.Equal(empty, emptyResult.GetProperty("emptyViewNodeId").GetGuid());
        await Call("replace_dataset_fixture", new { datasetId, expectedRevision = await Revision(), fixtureJson = fixture });
        var csvId = (await Call("create_dataset_from_csv", new { name = "CSV products", csv = "title,price\nKeyboard,49\nMouse,25" })).GetProperty("datasetId").GetGuid();
        await Call("replace_dataset_fixture_from_csv", new { datasetId = csvId, expectedRevision = await Revision(), csv = "title,price\nMonitor,299" });
        await Call("get_dataset_fixture", new { datasetId = csvId });
        await Call("delete_dataset", new { datasetId = csvId, expectedRevision = await Revision() });

        // A component validation error discovered while validating a repeater must keep its actual field.
        var invalidRoot = await Node(library, "Frame", new { width = 60, height = 40 });
        var invalidComponent = Guid.NewGuid();
        await Batch(Op("component", "create_component", new { componentId = invalidComponent, rootNodeId = invalidRoot, name = "Invalid label test", description = "" }));
        var beforeInvalid = await Revision();
        var invalidRoles = await Call("execute_batch", new { expectedRevision = beforeInvalid, operations = new[]
        {
            Op("badRoles", "set_control_template_roles", new { componentId = invalidComponent, controlTemplateRoles = new
                { controlKind = "NumericInput", roles = new Dictionary<Guid, string>(), omitEmptyLabel = true } })
        } }, rejected: true);
        Assert.Equal("INVALID_EMPTY_LABEL", invalidRoles.GetProperty("code").GetString());
        Assert.Equal("omitEmptyLabel", invalidRoles.GetProperty("property").GetString());
        Assert.Equal("arguments.controlTemplateRoles.omitEmptyLabel", invalidRoles.GetProperty("propertyPath").GetString());
        Assert.Equal("badRoles", invalidRoles.GetProperty("failedOperation").GetString());
        Assert.True(invalidRoles.GetProperty("rolledBack").GetBoolean());
        Assert.Equal(beforeInvalid, await Revision());

        var collectionPreview = await Call("simulate_preview", new { screenId, datasetId, events = Array.Empty<object>() });
        var collectionSessionId = collectionPreview.GetProperty("sessionId").GetGuid();
        var collectionVersion = collectionPreview.GetProperty("sessionVersion").GetInt64();
        var view = (await Call("discover_preview_collections", new { sessionId = collectionSessionId, sessionVersion = collectionVersion, repeaterId = list }))
            .GetProperty("inspection").GetProperty("view");
        Assert.Equal("Multiple", view.GetProperty("selection").GetString());
        var changedView = JsonNode.Parse(view.GetRawText())!.AsObject();
        changedView["sort"]![0]!["descending"] = true;
        changedView["pageSize"] = 2;
        changedView["pageIndex"] = 1;
        var updatedView = await Call("simulate_preview", new { screenId, sessionId = collectionSessionId,
            sessionVersion = collectionVersion, operationId = Guid.NewGuid(),
            events = new[] { new { nodeId = list, @event = "SetCollectionView", value = changedView.ToJsonString() } } });
        Assert.Equal("Completed", updatedView.GetProperty("simulationStatus").GetString());
        var roundTrip = (await Call("discover_preview_collections", new { sessionId = collectionSessionId,
            sessionVersion = updatedView.GetProperty("sessionVersion").GetInt64(), repeaterId = list }))
            .GetProperty("inspection").GetProperty("view");
        Assert.Equal("Multiple", roundTrip.GetProperty("selection").GetString());
        Assert.True(roundTrip.GetProperty("sort")[0].GetProperty("descending").GetBoolean());
        Assert.Equal(1, roundTrip.GetProperty("pageIndex").GetInt32());
        Assert.Equal(2, roundTrip.GetProperty("pageSize").GetInt32());

        // The browser's HTTP transport consumes the very same canonical runtime view string.
        var httpPath = $"/api/v1/documents/{documentId}/preview/sessions";
        using var httpStart = await user.PostAsJsonAsync(httpPath, new { revision = beforeInvalid,
            selection = new PreviewSelection(screenId, null, datasetId, TokenTheme.Light, new(1000, 800)) });
        Assert.True(httpStart.IsSuccessStatusCode, await httpStart.Content.ReadAsStringAsync());
        var httpSnapshot = await httpStart.Content.ReadFromJsonAsync<JsonElement>();
        var httpId = httpSnapshot.GetProperty("sessionId").GetGuid();
        var httpVersion = httpSnapshot.GetProperty("version").GetInt64();
        using var httpApply = await user.PostAsJsonAsync($"{httpPath}/{httpId}/interact",
            new PreviewSessionCommand(Guid.NewGuid(), httpVersion, PreviewSessionOperation.Interact,
                [new(list, "SetCollectionView", changedView.ToJsonString())]));
        Assert.True(httpApply.IsSuccessStatusCode, await httpApply.Content.ReadAsStringAsync());
        var httpChanged = await httpApply.Content.ReadFromJsonAsync<JsonElement>();
        var httpInspection = await user.GetFromJsonAsync<JsonElement>($"{httpPath}/{httpId}/collections?version={httpChanged.GetProperty("version").GetInt64()}&repeaterId={list}");
        var httpView = httpInspection.GetProperty("view");
        Assert.Equal(roundTrip.GetProperty("pageIndex").GetInt32(), httpView.GetProperty("pageIndex").GetInt32());
        Assert.Equal(roundTrip.GetProperty("pageSize").GetInt32(), httpView.GetProperty("pageSize").GetInt32());
        Assert.Equal(roundTrip.GetProperty("sort")[0].GetProperty("descending").GetBoolean(), httpView.GetProperty("sort")[0].GetProperty("descending").GetBoolean());
        Assert.Equal((int)FigVam.Domain.Documents.CollectionSelectionMode.Multiple, httpView.GetProperty("selection").GetInt32());
        Assert.Equal(beforeInvalid, await Revision());

        var screenVariant = Guid.NewGuid();
        await Call("create_screen_variant", new { screenId, variantId = screenVariant, name = "Filtered" });
        await Call("create_scenario", new { screenId, nodeId = cart, @event = "Click", actions = new object[]
        {
            new { type = "showVariant", variantId = screenVariant }, new { type = "selectDataset", datasetId },
            new { type = "setDemoValue", nodeId = check, value = "true" }, new { type = "openOverlay", screenId = overlay }
        }});
        await Call("create_scenario", new { screenId = overlay, nodeId = close, @event = "Click", actions = new[] { new { type = "closeOverlay" } } });
        await Call("create_scenario", new { screenId, nodeId = reset, @event = "Click", actions = new[] { new { type = "resetPreview" } } });
        var revision = await Revision();
        var rejected = await Call("simulate_preview", new { screenId, events = new[] { new { nodeId = disabled, @event = "Click" } } });
        Assert.Equal("Rejected", rejected.GetProperty("simulationStatus").GetString());
        Assert.NotEmpty(rejected.GetProperty("diagnostics").EnumerateArray());
        var simulation = await Call("simulate_preview", new { screenId, variantId = screenVariant, datasetId, events = new[]
        {
            new { nodeId = cart, @event = "Click" }, new { nodeId = close, @event = "Click" }
        }});
        Assert.Equal("Completed", simulation.GetProperty("simulationStatus").GetString());
        Assert.Equal(0, simulation.GetProperty("overlays").GetArrayLength());
        Assert.Equal(screenVariant, simulation.GetProperty("variantId").GetGuid());
        Assert.Equal(datasetId, simulation.GetProperty("datasetId").GetGuid());
        var resetResult = await Call("simulate_preview", new { screenId, variantId = screenVariant, datasetId, events = new[] { new { nodeId = reset, @event = "Click" } } });
        Assert.Equal("Completed", resetResult.GetProperty("simulationStatus").GetString());
        var rendered = await Raw("render_screen", new { screenId, revision });
        Assert.NotEqual(true, rendered.IsError);
        var png = Assert.Single(rendered.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/png", png.MimeType);
        Assert.Equal("OK", FigVam.Server.Mcp.ScreenCaptureResult.FromPng(png.DecodedData.ToArray()).Code);
        if (Environment.GetEnvironmentVariable("FIGVAM_WAVE1_PNG") is { Length: > 0 } output)
            await File.WriteAllBytesAsync(output, png.DecodedData.ToArray());
        Assert.Equal(revision, await Revision());

        // Repeater discovery, parameter binding diagnostics and actual declarative action trace.
        var cardsScreen = await Screen(pageId, "Repeated controls");
        var cardsList = await Node(cardsScreen, "Frame", new { width = 500, height = 400, layout = "Vertical" });
        var cardAnchor = (await Call("create_component_instance", new { componentId, parentId = cardsList, position = 0 })).GetProperty("nodeId").GetGuid();
        var emptyCard = await Node(cardsList, "Text", new { text = "Empty" });
        var cardBinding = "parameter:" + titleId.ToString("D");
        object RepeaterConfig(object[] bindings) => new { datasetId, items = BindingPath("products", "Array"), templateNodeId = cardAnchor,
            emptyViewNodeId = emptyCard, bindings, itemKey = "title", view = new { selection = "Single", searchFields = new[] { BindingPath("title", "String") } } };
        var badBinding = await Call("set_repeater", new { nodeId = cardsList, expectedRevision = await Revision(),
            repeater = RepeaterConfig(new object[] { new { nodeId = cardAnchor, property = cardBinding, binding = BindingPath("title", "String") } }) }, true);
        Assert.Equal("UNSUPPORTED_PROPERTY", badBinding.GetProperty("code").GetString());
        Assert.Contains("set_property_binding", badBinding.GetProperty("message").GetString());
        await Call("set_repeater", new { nodeId = cardsList, expectedRevision = await Revision(), repeater = RepeaterConfig([]) });
        var parameterDiscovery = await Call("get_property_binding", new { nodeId = cardAnchor });
        Assert.True(parameterDiscovery.GetProperty("supportedParameters").TryGetProperty(cardBinding, out _));
        await Call("set_property_binding", new { expectedRevision = await Revision(), nodeId = cardAnchor, property = cardBinding,
            expression = new { type = "itemValue", binding = BindingPath("title", "String") } });
        var selectButton = await Node(cardsScreen, "Button", new { text = "Select" });
        var editButton = await Node(cardsScreen, "Button", new { text = "Edit" });
        var insertButton = await Node(cardsScreen, "Button", new { text = "Insert" });
        var removeButton = await Node(cardsScreen, "Button", new { text = "Remove" });
        var searchButton = await Node(cardsScreen, "Button", new { text = "Search" });
        var demoButton = await Node(cardsScreen, "Button", new { text = "Demo" });
        var resetButton = await Node(cardsScreen, "Button", new { text = "Reset" });
        var demo = await Node(cardsScreen, "TextInput", new { });
        var context = await Node(cardsScreen, "Frame", new { width = 100, height = 100 });
        var contextChild = await Node(context, "Text", new { text = "" });
        var collectionContext = new { type = "collectionState", repeaterId = cardsList, field = "SelectedItem",
            selectedItemBinding = new { path = Array.Empty<object>(), operation = "Value", expectedType = "Object" } };
        await Call("set_property_binding", new { expectedRevision = await Revision(), nodeId = context, property = "context", expression = collectionContext });
        await Call("set_property_binding", new { expectedRevision = await Revision(), nodeId = contextChild, property = "text",
            expression = new { type = "itemValue", useBindingContext = true, binding = BindingPath("title", "String") } });
        Assert.Equal("Own", (await Call("get_property_binding", new { nodeId = context })).GetProperty("bindingContext").GetProperty("ownership").GetString());
        var inherited = (await Call("get_property_binding", new { nodeId = contextChild })).GetProperty("bindingContext");
        Assert.Equal("Inherited", inherited.GetProperty("ownership").GetString());
        Assert.Equal(context, inherited.GetProperty("ownerId").GetGuid());
        static object Literal(string value) => new { type = "literal", value = new { type = "String", @string = value } };
        static object Field(string name, object expression) => new { path = new[] { new { type = "property", name } }, expression };
        async Task Scenario(Guid button, object action) => _ = await Call("create_scenario", new { screenId = cardsScreen, nodeId = button, @event = "Click", actions = new[] { action } });
        await Scenario(selectButton, new { type = "collectionAction", repeaterId = cardsList, operation = "SelectItem", expression = Literal("s:Keyboard") });
        await Scenario(editButton, new { type = "collectionAction", repeaterId = cardsList, operation = "UpdateItem", target = "SelectedItems",
            changes = new[] { Field("price", new { type = "literal", value = new { type = "Number", number = 42 } }) } });
        await Scenario(insertButton, new { type = "collectionAction", repeaterId = cardsList, operation = "InsertItem",
            changes = new[] { Field("title", Literal("New")), Field("price", new { type = "literal", value = new { type = "Number", number = 15 } }) } });
        await Scenario(removeButton, new { type = "collectionAction", repeaterId = cardsList, operation = "RemoveItem", target = "ExplicitKey", expression = Literal("s:New") });
        await Scenario(searchButton, new { type = "collectionAction", repeaterId = cardsList, operation = "SetSearch", expression = Literal("Keyboard") });
        await Scenario(demoButton, new { type = "setDemoValue", nodeId = demo, value = "example" });
        await Scenario(resetButton, new { type = "resetControlValue", nodeId = demo });
        var addScreen = await Screen(pageId, "Add product form", 420, 260);
        var openAdd = await Node(cardsScreen, "Button", new { text = "Open Add" });
        var addTitle = await Node(addScreen, "TextInput", new { });
        var saveAdd = await Node(addScreen, "Button", new { text = "Save" });
        await Scenario(openAdd, new { type = "openOverlay", screenId = addScreen, configuration = new { modal = true } });
        await Call("create_scenario", new { screenId = addScreen, nodeId = saveAdd, @event = "Click", actions = new object[]
        {
            new { type = "collectionAction", repeaterId = cardsList, operation = "InsertItem", changes = new[]
            {
                Field("title", new { type = "controlValue", nodeId = addTitle }),
                Field("price", new { type = "literal", value = new { type = "Number", number = 15 } })
            } },
            new { type = "closeOverlay" }
        } });
        var cardRevision = await Revision();
        var discovered = await Call("simulate_preview", new { screenId = cardsScreen, revision = cardRevision, datasetId, events = Array.Empty<object>(),
            responseMode = "Inspection", includeFunctionalParts = true });
        var id = discovered.GetProperty("sessionId").GetGuid();
        var version = discovered.GetProperty("sessionVersion").GetInt64();
        var record = await Call("discover_preview_collections", new { sessionId = id, sessionVersion = version, repeaterId = cardsList, itemKey = "s:Keyboard" });
        var part = record.GetProperty("functionalParts").EnumerateArray().First(p => p.GetProperty("role").GetString() == "ValueEditor");
        var address = part.GetProperty("runtimeAddress");
        Assert.Equal(cardAnchor, address.GetProperty("sourceComponentInstanceId").GetGuid());
        Assert.Equal(componentId, address.GetProperty("componentDefinitionId").GetGuid());
        Assert.NotEqual(cardAnchor, address.GetProperty("componentInstanceId").GetGuid());
        Assert.Equal("s:Keyboard", address.GetProperty("collectionAddress").GetProperty("itemKey").GetString());
        var occurrence = part.GetProperty("nodeId").GetGuid();
        var matching = discovered.GetProperty("functionalParts").EnumerateArray().Single(p => p.GetProperty("nodeId").GetGuid() == occurrence && p.GetProperty("role").GetString() == "ValueEditor");
        Assert.Equal(address.GetProperty("componentInstanceId").GetGuid(), matching.GetProperty("runtimeAddress").GetProperty("componentInstanceId").GetGuid());
        var layout = await Call("get_screen_layout", new { screenId = cardsScreen, previewSessionId = id, previewSessionVersion = version, nodeId = occurrence, includeRenderNodes = false });
        Assert.Equal(occurrence, layout.GetProperty("boxes")[0].GetProperty("objectId").GetGuid());
        var acted = await Call("simulate_preview", new { screenId = cardsScreen, sessionId = id, sessionVersion = version, operationId = Guid.NewGuid(), includeBehaviorTrace = true,
            events = new[] { selectButton, editButton, insertButton, removeButton, searchButton, demoButton, resetButton }.Select(nodeId => new { nodeId, @event = "Click" }).ToArray() });
        Assert.Equal("Completed", acted.GetProperty("simulationStatus").GetString());
        var steps = acted.GetProperty("steps").EnumerateArray().ToArray();
        Assert.Equal(7, steps.Length);
        Assert.Equal("collectionAction", steps[0].GetProperty("executedActions")[0].GetProperty("type").GetString());
        Assert.Equal("s:Keyboard", steps[0].GetProperty("behaviorTrace")[0].GetProperty("itemKey").GetString());
        Assert.Equal("UpdateItem", steps[1].GetProperty("behaviorTrace")[0].GetProperty("operation").GetString());
        Assert.Equal(1, steps[1].GetProperty("behaviorTrace")[0].GetProperty("affectedCount").GetInt32());
        Assert.Equal("price", steps[1].GetProperty("behaviorTrace")[0].GetProperty("changedPaths")[0].GetString());
        Assert.Equal("InsertItem", steps[2].GetProperty("behaviorTrace")[0].GetProperty("operation").GetString());
        Assert.Equal("RemoveItem", steps[3].GetProperty("behaviorTrace")[0].GetProperty("operation").GetString());
        Assert.Equal("SetSearch", steps[4].GetProperty("behaviorTrace")[0].GetProperty("operation").GetString());
        Assert.Equal("setDemoValue", steps[5].GetProperty("executedActions")[0].GetProperty("type").GetString());
        Assert.Equal("resetControlValue", steps[6].GetProperty("executedActions")[0].GetProperty("type").GetString());
        var addOpened = await Call("simulate_preview", new { screenId = cardsScreen, revision = cardRevision,
            events = new[] { new { nodeId = openAdd, @event = "Click" } } });
        var addSurface = addOpened.GetProperty("overlayInstances")[0].GetProperty("id").GetGuid();
        var addSaved = await Call("simulate_preview", new { sessionId = addOpened.GetProperty("sessionId").GetGuid(),
            sessionVersion = addOpened.GetProperty("sessionVersion").GetInt64(), operationId = Guid.NewGuid(), includeBehaviorTrace = true,
            events = new object[] { new { nodeId = addTitle, @event = "Change", value = "Overlay product", targetSurfaceId = addSurface },
                new { nodeId = saveAdd, @event = "Click", targetSurfaceId = addSurface } } });
        Assert.Equal("Completed", addSaved.GetProperty("simulationStatus").GetString());
        Assert.Equal(0, addSaved.GetProperty("overlayCount").GetInt32());
        var added = await Call("discover_preview_collections", new { sessionId = addSaved.GetProperty("sessionId").GetGuid(),
            sessionVersion = addSaved.GetProperty("sessionVersion").GetInt64(), repeaterId = cardsList, itemKey = "s:Overlay product" });
        Assert.Equal("Overlay product", added.GetProperty("inspection").GetProperty("records")[0].GetProperty("fields").GetProperty("title").GetString());
        Assert.Equal(cardRevision, await Revision());
    }
}
