using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

public sealed class McpNodeSchemaDiscoveryTests
{
    private static readonly VisualNodeProfile Profile = new();
    private static readonly string[] SixKinds = ["Frame", "Text", "Button", "TextInput", "Image", "Checkbox"];

    private static JsonObject Describe(IReadOnlyList<NodeKindDefinition> definitions, string detail,
        string[]? fields = null, string[]? names = null) =>
        McpNodeSchemaDiscovery.Describe(definitions, ControlTemplateContracts.All, detail, fields, names, batch: true);

    private static Dictionary<string, JsonObject> Expand(JsonObject schema, string kind)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var section in schema["propertyGroups"]!.AsArray().Select(n => n!.AsObject()))
        {
            if (section["kinds"] is JsonArray membership && !membership.Any(k => k!.GetValue<string>() == kind)) continue;
            foreach (var group in section["properties"]!.AsArray().Select(n => n!.AsObject()))
                foreach (var name in group["names"]!.AsArray())
                    result.Add(name!.GetValue<string>(), group);
        }
        return result;
    }

    private static Dictionary<string, JsonNode?> ExpandDefaults(JsonObject schema, string kind)
    {
        var result = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (schema["defaultGroups"] is not JsonArray sections) return result;
        foreach (var section in sections.Select(n => n!.AsObject()))
        {
            if (section["kinds"] is JsonArray membership && !membership.Any(k => k!.GetValue<string>() == kind)) continue;
            foreach (var (name, value) in section["values"]!.AsObject())
                result.Add(name, value);
        }
        return result;
    }

    [Theory]
    [InlineData("summary")]
    [InlineData("compact")]
    public void EveryKindCanRecoverItsExactPropertyContract(string detail)
    {
        var schema = Describe(Profile.Kinds, detail);
        foreach (var definition in Profile.Kinds)
        {
            var expanded = Expand(schema, definition.Kind);
            var defaults = ExpandDefaults(schema, definition.Kind);
            var exact = Describe([definition], "full")["nodes"]![0]!["properties"]!.AsObject();
            Assert.Equal(exact.Select(p => p.Key).Order(StringComparer.Ordinal), expanded.Keys.Order(StringComparer.Ordinal));
            foreach (var (name, value) in exact)
            {
                var group = expanded[name];
                foreach (var (key, field) in value!.AsObject())
                {
                    if (key is "defaultValue" or "inputSchema") continue;
                    if (key == "required" && field!.GetValue<bool>() == false)
                    {
                        Assert.False(group.ContainsKey("required"));
                        continue;
                    }
                    Assert.True(JsonNode.DeepEquals(field, group[key]), $"{definition.Kind}.{name}.{key}");
                }
                Assert.False(group.ContainsKey("defaultValue"));
                if (detail == "summary") Assert.False(defaults.ContainsKey(name));
                else
                {
                    Assert.Equal(value.AsObject().ContainsKey("defaultValue"), defaults.ContainsKey(name));
                    if (defaults.TryGetValue(name, out var compactDefault))
                    {
                        var input = new Dictionary<string, JsonElement> { [name] = JsonSerializer.SerializeToElement(compactDefault) };
                        var actual = McpPropertyAdapter.ConvertProperties(Profile, definition.Kind, input)[name];
                        Assert.Equal(definition.Properties[name].DefaultValue, actual);
                    }
                }
            }
        }
        Assert.Equal(schema.ToJsonString(), Describe(Profile.Kinds, detail).ToJsonString());
    }

    [Fact]
    public void RectangularBordersAcceptCompactSideOverridesWithoutChangingDefaults()
    {
        var input = new Dictionary<string, JsonElement>
        {
            ["borderWidth"] = JsonSerializer.SerializeToElement(1),
            ["borderBottomWidth"] = JsonSerializer.SerializeToElement(3),
            ["borderLeftWidth"] = JsonSerializer.SerializeToElement(0),
            ["borderBottomColor"] = JsonSerializer.SerializeToElement("#616161")
        };
        var actual = McpPropertyAdapter.ConvertProperties(Profile, "TextInput", input);
        Assert.Equal(new NodeNumberValue(3), actual["borderBottomWidth"]);
        Assert.Equal(new NodeNumberValue(0), actual["borderLeftWidth"]);
        Assert.Equal(new NodeColorValue(97, 97, 97), actual["borderBottomColor"]);
        Assert.Null(Profile.GetProperty("Frame", "borderRightWidth")!.DefaultValue);
        Assert.Null(Profile.GetProperty("Path", "borderRightWidth"));
        Assert.Null(Profile.GetProperty("Ellipse", "borderRightWidth"));
    }

    [Fact]
    public void BindingDiscoveryIsOptInAndUsesTargetProfile()
    {
        var image = Profile.Kinds.Where(k => k.Kind == "Image").ToArray();
        var summary = Describe(image, "summary");
        Assert.Null(summary["nodes"]![0]!["dataBindings"]);
        var full = Describe(image, "full");
        Assert.Null(full["nodes"]![0]!["properties"]!["asset"]!["dataBindingExpectedTypes"]);
        Assert.False(Expand(Describe(image, "compact"), "Image")["asset"].ContainsKey("dataBindingExpectedTypes"));
        var bindings = Describe(image, "summary", ["dataBindings"], ["asset", "fit"]);
        var fields = bindings["nodes"]![0]!["dataBindings"]!.AsObject();
        Assert.Equal("Object", fields["asset"]![0]!.GetValue<string>());
        Assert.Equal("String", fields["fit"]![0]!.GetValue<string>());
        Assert.Equal(2, fields.Count);
        Assert.NotNull(bindings["dataBindingConventions"]);
    }

    [Fact]
    public void ImageTintIsAnOptionalColorTokenPropertyWithoutASecondTool()
    {
        var image = Profile.Kinds.Single(k => k.Kind == "Image");
        var schema = Describe([image], "compact", ["properties"], ["tintColor"]);
        var tint = Expand(schema, "Image")["tintColor"];
        Assert.Equal("Color", tint["type"]!.GetValue<string>());
        Assert.Equal("Color", tint["tokenType"]!.GetValue<string>());
        Assert.False(ExpandDefaults(schema, "Image").ContainsKey("tintColor"));
        Assert.Null(Profile.GetProperty("Frame", "tintColor"));
        var token = Guid.NewGuid();
        var value = McpPropertyAdapter.ConvertProperties(Profile, "Image", new Dictionary<string, JsonElement>
        {
            ["tintColor"] = JsonSerializer.SerializeToElement(new { tokenId = token })
        });
        Assert.Equal(new NodeTokenValue(token), value["tintColor"]);
    }

    [Fact]
    public void BatchUsesActualMembershipAndRetainsOverridesAndHints()
    {
        var kinds = Profile.Kinds.Where(k => SixKinds.Contains(k.Kind)).ToArray();
        var summary = Describe(kinds, "summary");
        var compact = Describe(kinds, "compact");
        var button = Expand(compact, "Button");
        var frame = Expand(compact, "Frame");
        Assert.Same(Expand(summary, "Button")["x"], Expand(summary, "Frame")["x"]);
        var memberships = summary["propertyGroups"]!.AsArray().Select(section => section!["kinds"]?.ToJsonString() ?? "*").ToArray();
        Assert.Equal(memberships.Length, memberships.Distinct(StringComparer.Ordinal).Count());
        Assert.False(Expand(summary, "Text").ContainsKey("shadow"));
        var buttonDefaults = ExpandDefaults(compact, "Button");
        var frameDefaults = ExpandDefaults(compact, "Frame");
        Assert.Same(button["width"], frame["width"]);
        Assert.Equal(120, buttonDefaults["width"]!.GetValue<double>());
        Assert.Equal(240, frameDefaults["width"]!.GetValue<double>());
        Assert.Equal("#2F57BF", buttonDefaults["backgroundColor"]!.GetValue<string>());
        Assert.DoesNotContain(button["layout"]["enumValues"]!.AsArray(), n => n!.GetValue<string>() == "Split");
        Assert.Contains(frame["layout"]["enumValues"]!.AsArray(), n => n!.GetValue<string>() == "Split");
        Assert.NotEqual(true, Expand(summary, "Image")["asset"]["required"]?.GetValue<bool>());
        Assert.True(compact["formats"]!.AsObject().ContainsKey("Shadow"));
        var select = Describe(Profile.Kinds.Where(k => k.Kind == "Select").ToArray(), "summary");
        Assert.Contains("id=Label", Expand(select, "Select")["options"]["hint"]!.GetValue<string>());
    }

    [Fact]
    public void SixKindPayloadHasAnAbsoluteAndRelativeSizeBudget()
    {
        var kinds = Profile.Kinds.Where(k => SixKinds.Contains(k.Kind)).ToArray();
        int Bytes(JsonObject value) => Encoding.UTF8.GetByteCount(value.ToJsonString());
        var exactBytes = kinds.Sum(k => Bytes(Describe([k], "full")));
        var summaryBytes = Bytes(Describe(kinds, "summary"));
        var compactBytes = Bytes(Describe(kinds, "compact"));
        var summaryProperties = Bytes(Describe(kinds, "summary", ["properties"]));
        var compactProperties = Bytes(Describe(kinds, "compact", ["properties"]));
        var sizes = $"summary={summaryBytes} (properties={summaryProperties}) compact={compactBytes} (properties={compactProperties}) full={exactBytes} UTF-8 bytes";
        Console.WriteLine(sizes);
        // Keep separate absolute budgets for property discovery and total metadata.
        // Text typography and native effects add bounded schema metadata.
        // Measured: summary=15223 (properties=9958), compact=20728 (properties=15463).
        // Appearance adds two short hints and compact property entries. The exact
        // paint/effect union is exposed only through a targeted property query.
        // Preserve the previous relative budgets and narrow absolute allowance.
        // Eight optional scalar side properties add a small, bounded cost; no new tool or object schema.
        Assert.True(summaryProperties <= 11200, sizes);
        Assert.True(compactProperties <= 17350, sizes);
        Assert.True(summaryBytes <= 16400 && summaryBytes <= exactBytes * .30, sizes);
        Assert.True(compactBytes <= 22000 && compactBytes <= exactBytes * .50, sizes);
        var broad = Describe(kinds, "compact");
        Assert.Contains("properties: {fills:", Expand(broad, "Frame")["fills"]["hint"]!.GetValue<string>());
        Assert.False(broad["formats"]!.AsObject().ContainsKey("Fills"));
        Assert.False(broad["formats"]!.AsObject().ContainsKey("Effects"));
        var focused = Describe(kinds, "compact", ["properties"], ["fills", "effects"]);
        Assert.True(focused["formats"]!.AsObject().ContainsKey("Fills"));
        Assert.True(focused["formats"]!.AsObject().ContainsKey("Effects"));
    }

    [Fact]
    public void BasicControlsDiscoverOnlyTheirFunctionalActionsAndGeometryCapabilities()
    {
        var kinds = new[] { "Checkbox", "RadioButton", "Switch", "TextInput", "Slider", "ProgressBar" };
        foreach (var kind in kinds)
        {
            var schema = Describe([Profile.Kinds.Single(k => k.Kind == kind)], "summary")["nodes"]![0]!.AsObject();
            var contract = schema["controlTemplate"]!.AsObject();
            var actions = schema["functionalActions"]!.AsObject();
            var expected = ControlTemplateContracts.FullControls.Single(c => c.ControlKind == kind);
            Assert.Equal(expected.Parts.Where(p => p.IsFunctional).Select(p => p.Name).Order(),
                actions.Select(p => p.Key).Order());
            Assert.Equal(kind is "Slider" or "ProgressBar", contract["normalizedGeometry"] is JsonObject);
            Assert.Equal(kind != "ProgressBar", contract["roleOptional"]!.GetValue<bool>());
            if (kind == "ProgressBar") Assert.Empty(contract["transientStates"]!.AsArray());
        }
    }

    [Fact]
    public void FilteringIsAppliedBeforeGroupingAndFullSchemasRemainAvailable()
    {
        var kinds = Profile.Kinds.Where(k => k.Kind is "Frame" or "Button").ToArray();
        var filtered = Describe(kinds, "summary", ["properties"], ["width", "text"]);
        Assert.Equal(new[] { "width" }, Expand(filtered, "Frame").Keys);
        Assert.Equal(new[] { "text", "width" }, Expand(filtered, "Button").Keys.Order(StringComparer.Ordinal));
        Assert.All(filtered["nodes"]!.AsArray(), n => Assert.False(n!.AsObject().ContainsKey("controlTemplate")));
        var exact = Describe(kinds, "full", ["properties"], ["linearGradient"]);
        foreach (var node in exact["nodes"]!.AsArray())
        {
            var property = Assert.Single(node!["properties"]!.AsObject());
            Assert.Equal("linearGradient", property.Key);
            Assert.True(property.Value!.AsObject().ContainsKey("inputSchema"));
        }
    }
}
