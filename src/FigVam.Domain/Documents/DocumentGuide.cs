using System.Text.Json;

namespace FigVam.Domain.Documents;

// Guided playback is presentation data, not a Preview event handler.
public sealed record DocumentGuide(Guid Id, JsonElement Definition)
{
    public const int Limit = 50;
    public const int MaxLength = 200_000;
    public const int MaxMarkdownLength = 50_000;
    public const int MaxBindings = 150;
    public const int MinDurationMs = 100;
    public const int MaxDurationMs = 30_000;

    public bool IsValid()
    {
        if (Definition.ValueKind != JsonValueKind.Object || Definition.GetRawText().Length > MaxLength ||
            !HasId(Definition, "id", out var embeddedId) || Id == Guid.Empty || embeddedId != Id ||
            !HasId(Definition, "startScreenId", out var startScreenId) ||
            !Definition.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(name.GetString()) || name.GetString()!.Length > 120 ||
            !Definition.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array ||
            steps.GetArrayLength() is < 1 or > Limit)
            return false;
        var first = true;
        foreach (var step in steps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object || !HasId(step, "screenId", out var screenId) ||
                !step.TryGetProperty("action", out var action) || action.ValueKind != JsonValueKind.String ||
                !step.TryGetProperty("text", out var txt) || txt.ValueKind != JsonValueKind.String ||
                txt.GetString()!.Length > 500)
                return false;
            var kind = action.GetString();
            if (kind is not ("note" or "banner" or "highlight" or "require" or "click" or "input") ||
                (kind is "click" or "input" && !HasId(step, "nodeId", out _)) ||
                (first && kind != "banner" && startScreenId != screenId) ||
                (kind is "note" or "banner" && string.IsNullOrWhiteSpace(txt.GetString())))
                return false;
            first = false;
            if (kind == "input" && !ValidText(step, "value", 1024)) return false;
            if (step.TryGetProperty("heading", out _) && !ValidText(step, "heading", 120)) return false;
            if (step.TryGetProperty("nodeId", out _) && !HasId(step, "nodeId", out _)) return false;
            if (step.TryGetProperty("actionNodeId", out _) && (kind is not ("click" or "input") || !HasId(step, "actionNodeId", out _))) return false;
            if (step.TryGetProperty("durationMs", out _) && (kind != "banner" || !ValidDuration(step, "durationMs"))) return false;
            if (step.TryGetProperty("highlight", out var h))
            {
                if (h.ValueKind != JsonValueKind.Object || !HasId(h, "nodeId", out _) || !ValidDuration(h, "ms")) return false;
            }
            else if (kind == "highlight") return false;
            if (step.TryGetProperty("expect", out var expect))
            {
                if (expect.ValueKind != JsonValueKind.Object) return false;
                var screen = expect.TryGetProperty("screenId", out _);
                var hasVariable = expect.TryGetProperty("variable", out var variable);
                if ((!screen && !hasVariable) || (screen && !HasId(expect, "screenId", out _))) return false;
                if (hasVariable && (variable.ValueKind != JsonValueKind.Object || !HasId(variable, "id", out _) ||
                    !variable.TryGetProperty("value", out var val) || val.ValueKind is not
                    (JsonValueKind.String or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number))) return false;
            }
        }
        if (Definition.TryGetProperty("markdown", out var markdown))
        {
            if (markdown.ValueKind != JsonValueKind.Object || !ValidText(markdown, "text", MaxMarkdownLength) ||
                !markdown.TryGetProperty("bindings", out var bindings) || bindings.ValueKind != JsonValueKind.Object)
                return false;
            var count = 0;
            foreach (var binding in bindings.EnumerateObject())
            {
                if (++count > MaxBindings || !IsValidAlias(binding.Name) || binding.Value.ValueKind != JsonValueKind.Object ||
                    !HasId(binding.Value, "screenId", out _) ||
                    (binding.Value.TryGetProperty("nodeId", out _) && !HasId(binding.Value, "nodeId", out _)) ||
                    (binding.Value.TryGetProperty("targetOccurrenceId", out _) && (!HasId(binding.Value, "targetOccurrenceId", out _) || !HasId(binding.Value, "nodeId", out _))))
                    return false;
            }
        }
        return true;
    }

    private static bool ValidText(JsonElement obj, string key, int maxLength) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { } text && text.Length <= maxLength && !string.IsNullOrWhiteSpace(text);

    private static bool ValidDuration(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var ms) && ms is >= MinDurationMs and <= MaxDurationMs;

    internal static bool IsValidAlias(string value) => value.Length is >= 1 and <= 64 && value[0] is >= 'a' and <= 'z' &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');

    private static bool HasId(JsonElement obj, string key, out Guid id)
    {
        id = Guid.Empty;
        return obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
            value.TryGetGuid(out id) && id != Guid.Empty;
    }
}
