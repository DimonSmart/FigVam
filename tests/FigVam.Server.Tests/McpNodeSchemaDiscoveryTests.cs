using System.Text;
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

    [Theory]
    [InlineData("summary")]
    [InlineData("compact")]
    public void EveryKindCanRecoverItsExactPropertyContract(string detail)
    {
        var schema = Describe(Profile.Kinds, detail);
        foreach (var definition in Profile.Kinds)
        {
            var expanded = Expand(schema, definition.Kind);
            var legacy = McpNodeSchemaDiscovery.Legacy(definition, ControlTemplateContracts.All, compact: true)["properties"]!.AsObject();
            Assert.Equal(legacy.Select(p => p.Key).Order(StringComparer.Ordinal), expanded.Keys.Order(StringComparer.Ordinal));
            foreach (var (name, value) in legacy)
            {
                var group = expanded[name];
                foreach (var (key, field) in value!.AsObject())
                {
                    if (key is "defaultValue" or "format") continue;
                    if (key == "required" && field!.GetValue<bool>() == false)
                    {
                        Assert.False(group.ContainsKey("required"));
                        continue;
                    }
                    Assert.True(JsonNode.DeepEquals(field, group[key]), $"{definition.Kind}.{name}.{key}");
                }
                if (detail == "summary") Assert.False(group.ContainsKey("defaultValue"));
                else Assert.Equal(value.AsObject().ContainsKey("defaultValue"), group.ContainsKey("defaultValue"));
            }
        }
        Assert.Equal(schema.ToJsonString(), Describe(Profile.Kinds, detail).ToJsonString());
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
        Assert.Equal(120, button["width"]["defaultValue"]!.GetValue<double>());
        Assert.Equal(240, frame["width"]["defaultValue"]!.GetValue<double>());
        Assert.Equal("#2F57BF", button["backgroundColor"]["defaultValue"]!.GetValue<string>());
        Assert.DoesNotContain(button["layout"]["enumValues"]!.AsArray(), n => n!.GetValue<string>() == "Split");
        Assert.Contains(frame["layout"]["enumValues"]!.AsArray(), n => n!.GetValue<string>() == "Split");
        Assert.True(Expand(summary, "Image")["asset"]["required"]!.GetValue<bool>());
        Assert.True(compact["formats"]!.AsObject().ContainsKey("Shadow"));
        var select = Describe(Profile.Kinds.Where(k => k.Kind == "Select").ToArray(), "summary");
        Assert.Contains("id=Label", Expand(select, "Select")["options"]["hint"]!.GetValue<string>());
    }

    [Fact]
    public void SixKindPayloadHasAnAbsoluteAndRelativeSizeBudget()
    {
        var kinds = Profile.Kinds.Where(k => SixKinds.Contains(k.Kind)).ToArray();
        int Bytes(JsonObject value) => Encoding.UTF8.GetByteCount(value.ToJsonString());
        var legacyBytes = kinds.Sum(k => Bytes(McpNodeSchemaDiscovery.Legacy(k, ControlTemplateContracts.All, compact: true)));
        var summaryBytes = Bytes(Describe(kinds, "summary"));
        var compactBytes = Bytes(Describe(kinds, "compact"));
        Assert.True(summaryBytes <= 9000 && summaryBytes <= legacyBytes * .30,
            $"summary={summaryBytes} legacy={legacyBytes} UTF-8 bytes");
        Assert.True(compactBytes <= 16000 && compactBytes <= legacyBytes * .50,
            $"compact={compactBytes} legacy={legacyBytes} UTF-8 bytes");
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
