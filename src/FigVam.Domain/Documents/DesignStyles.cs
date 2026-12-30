using FigVam.Domain.Tokens;
using FigVam.Domain.Layout;

namespace FigVam.Domain.Documents;

public enum DesignStyleType { TextStyle, BorderStyle }

// Null or missing fields are not defaults: each style contains only explicit overrides.
public sealed record DesignStyle(Guid Id, string Name, DesignStyleType Type,
    IReadOnlyDictionary<string, NodePropertyValue> Fields, Guid? BasedOnStyleId = null);

public sealed class DesignStyleException(string code, Guid styleId, string field, Guid? referenceId, string message)
    : Exception(message)
{
    public string Code { get; } = code;
    public Guid StyleId { get; } = styleId;
    public string Field { get; } = field;
    public Guid? ReferenceId { get; } = referenceId;
}

public static class DesignStyleValidator
{
    private static readonly IReadOnlySet<string> TextFields =
        new HashSet<string>(["typography", "fontFamily", "fontSize", "fontWeight", "lineHeight", "letterSpacing", "textColor", "fontStyle", "fontFallback", "underline", "strikethrough"], StringComparer.Ordinal);
    private static readonly IReadOnlySet<string> BorderFields =
        new HashSet<string>(["borderColor", "borderWidth", "cornerRadius", "borderPattern", "radiusTopLeft", "radiusTopRight", "radiusBottomRight", "radiusBottomLeft", .. VisualNodeProfile.BorderSidePropertyNames], StringComparer.Ordinal);

    public static IReadOnlyList<StructureError> Validate(DocumentStructure document, INodeProfile profile)
    {
        if (document.Styles is null)
            return [new("invalid-styles", document.Id, null, "Styles collection is required.")];
        var errors = new List<StructureError>();
        if (document.Styles.Count > 2000)
            errors.Add(new("style-limit", document.Id, null, "At most 2000 design styles are supported."));
        var ids = new HashSet<Guid>();
        foreach (var style in document.Styles)
        {
            if (style is null)
            {
                errors.Add(new("invalid-style", document.Id, null, "Design style cannot be null."));
                continue;
            }
            if (style.Id == Guid.Empty || !ids.Add(style.Id))
                errors.Add(new("duplicate-id", style.Id, null, "Design style ID must be unique and nonempty."));
            if (!Enum.IsDefined(style.Type))
                errors.Add(new("invalid-style-type", style.Id, null, "Unknown design style type."));
            if (!DesignTokenValidator.IsValidName(style.Name))
                errors.Add(new("invalid-style-name", style.Id, null, "Invalid design style name.", "name"));
            if (style.Fields is null || style.Fields.Count > 16)
            {
                errors.Add(new("invalid-style-fields", style.Id, null, "Style fields are required (at most 16)."));
                continue;
            }
            var allowed = style.Type == DesignStyleType.TextStyle ? TextFields : BorderFields;
            foreach (var (name, value) in style.Fields)
            {
                if (!allowed.Contains(name) || value is null)
                    errors.Add(new("invalid-style-field", style.Id, null, "Unknown or empty style field.", name));
                if (name == "typography" && value is not (NodeTokenValue or NodeTypographyValue))
                    errors.Add(new("invalid-style-field", style.Id, null, "Typography must be a typed token reference or inline value.", name));
                if (name != "typography" && allowed.Contains(name) &&
                    NodePropertyValidator.Validate(profile, style.Type == DesignStyleType.TextStyle ? "Text" : "Frame",
                        name, value) is { } invalid)
                    errors.Add(new(invalid.Code, style.Id, null, invalid.Reason, name));
            }
        }
        var byId = document.Styles.Where(s => s is not null).GroupBy(s => s.Id)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var style in byId.Values)
        {
            if (style.BasedOnStyleId is not { } parent) continue;
            if (!byId.TryGetValue(parent, out var target))
                errors.Add(new("missing-reference", style.Id, parent, "Parent design style does not exist.", "basedOnStyleId"));
            else if (target.Type != style.Type)
                errors.Add(new("type-mismatch", style.Id, parent, "Parent design style has a different type.", "basedOnStyleId"));
        }
        if (errors.Count != 0) return errors;
        var resolver = new DesignStyleResolver(document, profile);
        foreach (var style in document.Styles)
        foreach (var theme in Enum.GetValues<TokenTheme>())
        {
            try
            {
                var fields = resolver.Resolve(style.Id, theme);
                var kind = style.Type == DesignStyleType.TextStyle ? "Text" : "Frame";
                foreach (var (name, value) in fields)
                {
                    if (NodePropertyValidator.Validate(profile, kind, name, value) is { } error)
                        errors.Add(new(error.Code, style.Id, null, $"{theme}: {error.Reason}", name));
                }
            }
            catch (DesignStyleException error)
            {
                errors.Add(new(error.Code, error.StyleId, error.ReferenceId, $"{theme}: {error.Message}", error.Field));
            }
        }
        return errors;
    }
}

// Resolves references for a theme without ever replacing the source document's IDs or fields.
public sealed class DesignStyleResolver
{
    public static readonly IReadOnlySet<string> TypographyPropertyNames =
        new HashSet<string>(["fontFamily", "fontSize", "fontWeight", "lineHeight", "letterSpacing"], StringComparer.Ordinal);

    private readonly DocumentStructure document;
    private readonly INodeProfile profile;
    private readonly DesignTokenResolver tokens;
    private readonly Dictionary<(Guid, TokenTheme), IReadOnlyDictionary<string, NodePropertyValue>> cache = [];

    public DesignStyleResolver(DocumentStructure document, INodeProfile profile)
    {
        this.document = document;
        this.profile = profile;
        tokens = new DesignTokenResolver(document.Tokens);
    }

    public IReadOnlyDictionary<string, NodePropertyValue> Resolve(Guid id, TokenTheme theme)
        => Resolve(id, theme, new HashSet<Guid>());

    private IReadOnlyDictionary<string, NodePropertyValue> Resolve(Guid id, TokenTheme theme, HashSet<Guid> visiting)
    {
        if (cache.TryGetValue((id, theme), out var cached)) return cached;
        var style = document.Styles.FirstOrDefault(item => item.Id == id)
            ?? throw Invalid("missing-reference", id, "styleId", id, "Design style does not exist.");
        if (visiting.Count >= 32 || !visiting.Add(id))
            throw Invalid("style-cycle", style.Id, "basedOnStyleId", id, "Style inheritance has a cycle or exceeds 32 levels.");
        var result = style.BasedOnStyleId is { } parent
            ? Resolve(parent, theme, visiting).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            : new Dictionary<string, NodePropertyValue>(StringComparer.Ordinal);
        // Older documents can contain a whole Typography token/value. It supplies
        // the five fields first; individual overrides always take precedence.
        if (style.Fields.TryGetValue("typography", out var typography))
            foreach (var field in Typography(typography, theme, style.Id, "typography"))
                result[field.Key] = field.Value;
        foreach (var (name, value) in style.Fields)
        {
            if (name == "typography") continue;
            var kind = style.Type == DesignStyleType.TextStyle ? "Text" : "Frame";
            // A Typography token can be the source of an individual text-style
            // field. Its matching member is projected, not flattened into a
            // literal, so both themes and subsequent token edits remain live.
            result[name] = style.Type == DesignStyleType.TextStyle &&
                TypographyPropertyNames.Contains(name) && value is NodeTokenValue token &&
                tokens.Find(token.TokenId)?.Type == TokenType.Typography
                ? Typography(token, theme, style.Id, name)[name]
                : Scalar(kind, name, value, theme, style.Id);
        }
        visiting.Remove(id);
        return cache[(id, theme)] = result;
    }

    private DesignStyleException Invalid(string code, Guid styleId, string field, Guid? reference, string message) =>
        new(code, styleId, field, reference, message);

    private NodePropertyValue Scalar(string kind, string name, NodePropertyValue value, TokenTheme theme, Guid owner)
    {
        if (value is not NodeTokenValue token) return value;
        if (profile.GetProperty(kind, name) is not { } definition)
            throw Invalid("invalid-style-field", owner, name, null, "Style field is not supported by the profile.");
        var (resolved, error) = NodePropertyValidator.ResolveValueToken(tokens, definition, name, token, theme);
        if (error is not null)
            throw Invalid(error.Code, owner, name, token.TokenId, error.Reason);
        return resolved!;
    }

    public IReadOnlyDictionary<string, NodePropertyValue> Typography(NodePropertyValue property,
        TokenTheme theme, Guid ownerId, string field)
    {
        TokenResolution resolution;
        if (property is NodeTokenValue token)
        {
            var definition = profile.GetProperty("Text", "typography");
            if (NodePropertyValidator.ValidateTokenReference(tokens, definition, field, token, theme) is { } invalid)
                throw Invalid(invalid.Code, ownerId, field, invalid.Id, invalid.Reason);
            resolution = tokens.Resolve(token.TokenId, theme);
        }
        else if (property is NodeTypographyValue { Value: TypographyFieldsValue fields })
            resolution = tokens.ResolveInlineTypography(fields, theme, ownerId, "style.typography");
        else if (property is NodeTypographyValue { Value: TypographyValue flat })
            resolution = DesignTokenValidator.Matches(TokenType.Typography, flat)
                ? new(flat, []) : new(null, [new("type-mismatch", ownerId, theme, null, "Invalid inline Typography.")]);
        else throw Invalid("type-mismatch", ownerId, field, null, "Typography must be a token reference or typed inline value.");

        if (!resolution.IsSuccess || resolution.Value is not TypographyValue result)
        {
            var error = resolution.Diagnostics.FirstOrDefault();
            throw Invalid(error?.Code ?? "type-mismatch", ownerId, error?.Field ?? field,
                error?.ReferenceId, error?.Message ?? "Typography could not be resolved.");
        }
        return new Dictionary<string, NodePropertyValue>(StringComparer.Ordinal)
        {
            ["fontFamily"] = new NodeStringValue(result.FontFamily),
            ["fontSize"] = new NodeNumberValue(result.FontSize),
            ["fontWeight"] = new NodeNumberValue(result.FontWeight),
            ["lineHeight"] = new NodeNumberValue(result.LineHeight),
            ["letterSpacing"] = new NodeNumberValue(result.LetterSpacing)
        };
    }

    public IReadOnlyDictionary<string, NodePropertyValue> EffectiveNode(NodeStructure node,
        TokenTheme theme, IReadOnlyDictionary<string, NodePropertyValue>? variant = null,
        Action<string, PreviewPropertyOrigin>? origin = null, IReadOnlySet<string>? variantProperties = null)
    {
        var properties = new Dictionary<string, NodePropertyValue>(StringComparer.Ordinal);
        void Record(string property, string kind, Guid? sourceId, string? name, string? detail = null,
            IReadOnlyList<Guid>? relatedIds = null) => origin?.Invoke(property,
                new(kind, sourceId, name, Detail: detail, RelatedIds: relatedIds));
        IReadOnlyList<Guid> StyleChain(Guid styleId)
        {
            var result = new List<Guid>();
            var current = document.Styles.FirstOrDefault(item => item.Id == styleId);
            while (current is not null)
            {
                result.Add(current.Id);
                current = current.BasedOnStyleId is Guid parent ? document.Styles.FirstOrDefault(item => item.Id == parent) : null;
            }
            return result;
        }
        static IEnumerable<Guid> TokensIn(NodePropertyValue value) => value switch
        {
            NodeTokenValue token => [token.TokenId],
            NodeTypographyValue { Value: TypographyFieldsValue fields } =>
                new[] { fields.FontFamily, fields.FontSize, fields.FontWeight, fields.LineHeight, fields.LetterSpacing }
                    .OfType<TokenAlias>().Select(alias => alias.TokenId),
            _ => []
        };
        void ApplyStyle(IReadOnlyDictionary<string, NodePropertyValue> source, string name, DesignStyleType type,
            bool overrideSource)
        {
            if (!source.TryGetValue(name, out var value)) return;
            if (value is not NodeStyleValue reference)
                throw Invalid("type-mismatch", node.Id, name, null, "Expected a typed style reference.");
            var style = document.Styles.FirstOrDefault(s => s.Id == reference.StyleId);
            if (style is null || style.Type != type)
                throw Invalid("type-mismatch", node.Id, name, reference.StyleId, "Incompatible or absent design style.");
            var chain = StyleChain(style.Id);
            foreach (var item in Resolve(style.Id, theme))
                if (profile.GetProperty(node.Kind, item.Key) is not null)
                {
                    var isTypography = TypographyPropertyNames.Contains(item.Key);
                    var sourceStyle = chain.Select(id => document.Styles.First(candidate => candidate.Id == id))
                        .FirstOrDefault(candidate => candidate.Fields.ContainsKey(item.Key) ||
                            isTypography && candidate.Fields.ContainsKey("typography")) ?? style;
                    var sourceField = sourceStyle.Fields.ContainsKey(item.Key) ? item.Key : isTypography ? "typography" : item.Key;
                    var tokenIds = sourceStyle.Fields.TryGetValue(sourceField, out var sourceValue)
                        ? TokensIn(sourceValue).Distinct().ToArray() : [];
                    properties[item.Key] = item.Value;
                    Record(item.Key, "designStyle", sourceStyle.Id, sourceStyle.Name,
                        $"reference={name}; field={sourceField}; theme={theme}; styleReference={style.Id}; inheritance={string.Join(',', chain)}" +
                        (overrideSource && variantProperties?.Contains(name) == true ? "; input=screenVariant" : "") +
                        (tokenIds.Length == 0 ? "" : $"; tokenIds={string.Join(',', tokenIds)}"),
                        [sourceStyle.Id, .. tokenIds]);
                }
        }
        void ApplyTypography(IReadOnlyDictionary<string, NodePropertyValue> source, bool overrideSource)
        {
            if (source.TryGetValue("typography", out var value))
            {
                var tokenIds = TokensIn(value).Distinct().ToArray();
                foreach (var item in Typography(value, theme, node.Id, "typography"))
                {
                    properties[item.Key] = item.Value;
                    Record(item.Key, tokenIds.Length == 0 ? "inlineTypography" : "designToken",
                        tokenIds.FirstOrDefault() is var tokenId && tokenId != Guid.Empty ? tokenId : node.Id,
                        "typography", $"theme={theme}" +
                            (overrideSource && variantProperties?.Contains("typography") == true ? "; input=screenVariant" : ""),
                        tokenIds.Length == 0 ? null : tokenIds);
                }
            }
        }
        void ApplyIndividual(IReadOnlyDictionary<string, NodePropertyValue> source, bool overrideSource)
        {
            foreach (var (name, value) in source)
                if (name is not ("textStyle" or "borderStyle" or "typography"))
                {
                    properties[name] = Scalar(node.Kind, name, value, theme, node.Id);
                    if (value is NodeTokenValue token)
                        Record(name, "designToken", token.TokenId, name, $"theme={theme}" +
                            (overrideSource && variantProperties?.Contains(name) == true ? "; input=screenVariant" : ""), [token.TokenId]);
                    else
                        Record(name, "nodeProperty", node.Id, name,
                            overrideSource && variantProperties?.Contains(name) == true ? "input=screenVariant" : null);
                }
        }
        ApplyStyle(node.Properties, "textStyle", DesignStyleType.TextStyle, false);
        ApplyStyle(node.Properties, "borderStyle", DesignStyleType.BorderStyle, false);
        ApplyTypography(node.Properties, false);
        ApplyIndividual(node.Properties, false);
        if (variant is not null)
        {
            ApplyStyle(variant, "textStyle", DesignStyleType.TextStyle, true);
            ApplyStyle(variant, "borderStyle", DesignStyleType.BorderStyle, true);
            ApplyTypography(variant, true);
            ApplyIndividual(variant, true);
        }
        return properties;
    }
}
