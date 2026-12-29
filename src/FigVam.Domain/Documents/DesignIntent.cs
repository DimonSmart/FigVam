using System.Text.Json.Serialization;

namespace FigVam.Domain.Documents;

// Authored metadata only. Absence means no explicit statement; neither field
// changes geometry, preview behavior, nor property resolution.
public sealed record DesignIntent(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UserIntent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DesignRationale = null)
{
    public const int MaxLength = 1024;

    public static DesignIntent? Create(string? userIntent, string? designRationale)
    {
        static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var user = Normalize(userIntent);
        var rationale = Normalize(designRationale);
        return user is null && rationale is null ? null : new(user, rationale);
    }

    public static bool IsValid(DesignIntent? intent) => intent is null ||
        (intent.UserIntent is not null || intent.DesignRationale is not null) &&
        ValidText(intent.UserIntent) && ValidText(intent.DesignRationale);

    public static bool ValidText(string? text) => text is null ||
        text.Length <= MaxLength && !string.IsNullOrWhiteSpace(text) &&
        !text.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t');
}
