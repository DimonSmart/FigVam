using System.Text.Json.Serialization;

namespace FigVam.Domain.Documents;

// One paint can be reused by a themed Fill token; layer state belongs to the use.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SolidPaint), "solid")]
[JsonDerivedType(typeof(LinearPaint), "linear")]
[JsonDerivedType(typeof(RadialPaint), "radial")]
[JsonDerivedType(typeof(ImagePaint), "image")]
public abstract record FillPaint
{
    public abstract bool IsValid();
    public virtual IEnumerable<Guid> ColorTokenIds() => [];
    private protected static bool ValidStops(IReadOnlyList<NodeGradientStop>? stops) =>
        stops is { Count: >= 2 and <= 16 } && stops.All(s => s is not null &&
            InRange(s.Position, 0, 1) && ValidColor(s.Color, s.TokenId));
    private protected static bool ValidColor(NodeColorValue? color, Guid? tokenId) =>
        (color is null) != (tokenId is null) && tokenId != Guid.Empty;
    private protected static bool InRange(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SolidPaint(NodeColorValue? Color = null, Guid? ColorTokenId = null) : FillPaint
{
    public override bool IsValid() => ValidColor(Color, ColorTokenId);
    public override IEnumerable<Guid> ColorTokenIds() => ColorTokenId is { } id ? [id] : [];
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinearPaint(double Angle, IReadOnlyList<NodeGradientStop> Stops) : FillPaint
{
    public override bool IsValid() => double.IsFinite(Angle) && ValidStops(Stops);
    public override IEnumerable<Guid> ColorTokenIds() => Stops.Where(s => s.TokenId.HasValue).Select(s => s.TokenId!.Value);
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RadialPaint(IReadOnlyList<NodeGradientStop> Stops, double CenterX = .5, double CenterY = .5) : FillPaint
{
    public override bool IsValid() => ValidStops(Stops) && InRange(CenterX, 0, 1) && InRange(CenterY, 0, 1);
    public override IEnumerable<Guid> ColorTokenIds() => Stops.Where(s => s.TokenId.HasValue).Select(s => s.TokenId!.Value);
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ImagePaint(Guid AssetId, string Fit = "Cover", double FocalX = .5, double FocalY = .5) : FillPaint
{
    public override bool IsValid() => AssetId != Guid.Empty && Fit is "Cover" or "Contain" or "Stretch" &&
        InRange(FocalX, 0, 1) && InRange(FocalY, 0, 1);
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FillLayer(Guid Id, FillPaint? Paint = null, Guid? TokenId = null, bool Enabled = true)
{
    public bool IsValid() => Id != Guid.Empty && (Paint is null) != (TokenId is null) &&
        TokenId != Guid.Empty && (Paint?.IsValid() ?? true);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ShadowEffect), "shadow")]
[JsonDerivedType(typeof(BlurEffect), "blur")]
public abstract record AppearanceEffect
{
    public abstract bool IsValid();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShadowEffect(bool Inner, NodeShadowValue? Shadow = null, Guid? TokenId = null) : AppearanceEffect
{
    public override bool IsValid() => (Shadow is null) != (TokenId is null) && TokenId != Guid.Empty &&
        (Shadow is null || NodePropertyValidator.IsValidShadow(Shadow));
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BlurEffect(bool Background, double? Radius = null, Guid? TokenId = null) : AppearanceEffect
{
    public override bool IsValid() => (Radius is null) != (TokenId is null) && TokenId != Guid.Empty &&
        (Radius is null || (double.IsFinite(Radius.Value) && Radius.Value is >= 0 and <= 256));
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EffectLayer(Guid Id, AppearanceEffect Effect, bool Enabled = true)
{
    public bool IsValid() => Id != Guid.Empty && Effect is not null && Effect.IsValid();
}

public static class AppearanceValidation
{
    public const int MaxLayers = 16;
    public static bool ValidFills(IReadOnlyList<FillLayer>? layers) =>
        layers is { Count: <= MaxLayers } && layers.All(layer => layer is not null && layer.IsValid()) &&
        layers.Select(layer => layer.Id).Distinct().Count() == layers.Count;
    public static bool ValidEffects(IReadOnlyList<EffectLayer>? layers) =>
        layers is { Count: <= MaxLayers } && layers.All(layer => layer is not null && layer.IsValid()) &&
        layers.Select(layer => layer.Id).Distinct().Count() == layers.Count;
}

// Presence of a modern collection is authoritative even when all layers are
// disabled or the collection is empty. Legacy values are retained as fallback
// for removing the collection; a masked write is not a visible edit.
public static class AppearancePrecedence
{
    public static string? MaskingCollection(string property, Func<string, NodePropertyValue?> value) => property switch
    {
        "backgroundColor" or "linearGradient" when value("fills") is NodeFillsValue => "fills",
        "shadow" or "innerShadow" or "layerBlur" or "backgroundBlur" when value("effects") is NodeEffectsValue => "effects",
        _ => null
    };

    public static (string Property, string Message)? FindMaskedWrite(
        IReadOnlyDictionary<string, NodePropertyValue> current, IReadOnlyDictionary<string, NodePropertyValue> edits)
    {
        foreach (var property in edits.Keys)
            if (MaskingCollection(property, name => edits.GetValueOrDefault(name) ?? current.GetValueOrDefault(name)) is { } collection)
                return (property, $"'{property}' is masked by '{collection}', even when empty. Edit '{collection}' or remove the collection to use legacy values.");
        return null;
    }
}
