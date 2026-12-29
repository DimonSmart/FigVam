using System.Text.Json;
using System.Text.Json.Serialization;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Mcp;

// Compact flat objects are convenient for models. Canonical values returned
// by get_node retain stable IDs and round-trip without conversion.
internal static class McpAppearanceInput
{
    internal static NodeFillsValue Fills(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
            return McpPropertyContracts.Read<NodePropertyValue>(value) as NodeFillsValue ?? throw new JsonException("Expected fills.");
        return new(value.EnumerateArray().Select(layer =>
        {
            var id = OptionalGuid(layer, "id") ?? Guid.NewGuid();
            var enabled = !layer.TryGetProperty("enabled", out var flag) || flag.GetBoolean();
            var payload = WithoutLayerFields(layer);
            if (payload.TryGetProperty("tokenId", out _))
                return new FillLayer(id, TokenId: McpPropertyContracts.Read<McpTokenReferenceInput>(payload).TokenId, Enabled: enabled);
            return new FillLayer(id, Paint(payload), Enabled: enabled);
        }).ToArray());
    }

    internal static NodeEffectsValue Effects(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
            return McpPropertyContracts.Read<NodePropertyValue>(value) as NodeEffectsValue ?? throw new JsonException("Expected effects.");
        return new(value.EnumerateArray().Select(layer =>
        {
            var id = OptionalGuid(layer, "id") ?? Guid.NewGuid();
            var enabled = !layer.TryGetProperty("enabled", out var flag) || flag.GetBoolean();
            var payload = WithoutLayerFields(layer);
            AppearanceEffect effect = Kind(payload) switch
            {
                "shadow" => Shadow(payload),
                "blur" => Blur(payload),
                _ => throw new JsonException("Unknown effect kind.")
            };
            return new EffectLayer(id, effect, enabled);
        }).ToArray());
    }

    internal static FillValue FillToken(JsonElement value) =>
        value.TryGetProperty("type", out _)
            ? McpPropertyContracts.Read<TokenValue>(value) as FillValue ?? throw new JsonException("Expected Fill token.")
            : new FillValue(Paint(value));

    private static FillPaint Paint(JsonElement value) => Kind(value) switch
    {
        "solid" => Solid(value),
        "linear" => Linear(value),
        "radial" => Radial(value),
        "image" => Image(value),
        _ => throw new JsonException("Unknown fill kind.")
    };

    private static SolidPaint Solid(JsonElement value)
    {
        var input = McpPropertyContracts.Read<McpSolidPaintInput>(value);
        return new(Color(input.Color), input.ColorTokenId);
    }
    private static LinearPaint Linear(JsonElement value)
    {
        var input = McpPropertyContracts.Read<McpLinearPaintInput>(value);
        return new(input.Angle, Stops(input.Stops));
    }
    private static RadialPaint Radial(JsonElement value)
    {
        var input = McpPropertyContracts.Read<McpRadialPaintInput>(value);
        return new(Stops(input.Stops), input.CenterX, input.CenterY);
    }
    private static ImagePaint Image(JsonElement value)
    {
        var input = McpPropertyContracts.Read<McpImagePaintInput>(value);
        return new(input.AssetId, input.Fit, input.FocalX, input.FocalY);
    }

    private static ShadowEffect Shadow(JsonElement value)
    {
        if (value.TryGetProperty("tokenId", out _))
        {
            var reference = McpPropertyContracts.Read<McpShadowEffectReferenceInput>(value);
            return new(reference.Inner, TokenId: reference.TokenId);
        }
        var input = McpPropertyContracts.Read<McpShadowEffectInput>(value);
        return new(input.Inner, new NodeShadowValue(input.OffsetX, input.OffsetY, input.BlurRadius, input.SpreadRadius,
            McpPropertyAdapter.Color(input.Color)));
    }

    private static BlurEffect Blur(JsonElement value)
    {
        var input = McpPropertyContracts.Read<McpBlurEffectInput>(value);
        return new(input.Background, input.Radius, input.TokenId);
    }

    private static NodeColorValue? Color(JsonElement? value) =>
        value is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } actual ? McpPropertyAdapter.Color(actual) : null;
    private static NodeGradientStop[] Stops(IReadOnlyList<McpPaintStopInput> stops) =>
        stops.Select(stop => new NodeGradientStop(stop.Position, Color(stop.Color), stop.TokenId)).ToArray();
    private static string? Kind(JsonElement value) => value.GetProperty("kind").GetString();
    private static Guid? OptionalGuid(JsonElement value, string name) =>
        value.TryGetProperty(name, out var item) ? item.GetGuid() : null;

    private static JsonElement WithoutLayerFields(JsonElement value)
    {
        var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in value.EnumerateObject())
        {
            if (!seen.Add(member.Name)) throw new JsonException("Duplicate layer member.");
            if (member.Name is not ("id" or "enabled")) members.Add(member.Name, member.Value);
        }
        return JsonSerializer.SerializeToElement(members);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpSolidPaintInput(string Kind, JsonElement? Color = null, Guid? ColorTokenId = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpPaintStopInput([property: JsonRequired] double Position, JsonElement? Color = null, Guid? TokenId = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpLinearPaintInput(string Kind, [property: JsonRequired] double Angle, [property: JsonRequired] IReadOnlyList<McpPaintStopInput> Stops);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpRadialPaintInput(string Kind, [property: JsonRequired] IReadOnlyList<McpPaintStopInput> Stops, double CenterX = .5, double CenterY = .5);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpImagePaintInput(string Kind, [property: JsonRequired] Guid AssetId, string Fit = "Cover", double FocalX = .5, double FocalY = .5);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpShadowEffectReferenceInput(string Kind, [property: JsonRequired] Guid TokenId, bool Inner = false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpShadowEffectInput(string Kind, [property: JsonRequired] double OffsetX, [property: JsonRequired] double OffsetY,
    [property: JsonRequired] double BlurRadius, [property: JsonRequired] double SpreadRadius, [property: JsonRequired] JsonElement Color, bool Inner = false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record McpBlurEffectInput(string Kind, double? Radius = null, Guid? TokenId = null, bool Background = false);
