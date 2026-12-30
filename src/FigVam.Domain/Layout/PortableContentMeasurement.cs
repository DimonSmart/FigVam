using System.Globalization;
using System.Text;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Layout;

// Logical, platform-independent intrinsic measurement. Browser rendering consumes
// these bounds rather than feeding DOM measurements back into the document.
internal sealed record PortableContentMeasurement(string? Text, LayoutSize NaturalSize, LayoutPadding Padding,
    double FontSize = 16, double LineHeight = 1.25, double LetterSpacing = 0, bool Wrap = false,
    bool Monospace = false, bool PreserveNewlines = false, double WeightFactor = 1,
    bool BreakLongWords = true, int MaxLines = 0)
{
    public static PortableContentMeasurement Create(string kind, Func<string, NodePropertyValue?> value,
        LayoutSize defaultSize, IReadOnlyDictionary<Guid, DocumentAsset> assets)
    {
        string Str(string name) => value(name) switch { NodeStringValue s => s.Value, NodeRichTextValue rich => rich.PlainText, _ => "" };
        double Num(string name, double fallback = 0) => (value(name) as NodeNumberValue)?.Value ?? fallback;
        bool Flag(string name) => value(name) is NodeBooleanValue { Value: true };
        string Option(string name) => (value(name) as NodeEnumValue)?.Value ?? "";
        var border = Num("borderWidth");
        var left = Num("borderLeftWidth", border);
        var top = Num("borderTopWidth", border);
        var right = Num("borderRightWidth", border);
        var bottom = Num("borderBottomWidth", border);
        string? text = kind switch
        {
            "Text" or "Button" or "Checkbox" or "RadioButton" or "Switch" => Str("text"),
            "TextInput" => Str("value").Length == 0 ? Str("placeholder") :
                Option("inputType") == "Password" ? new string('•', Str("value").Length) : Str("value"),
            "NumericInput" => Num("value").ToString(CultureInfo.InvariantCulture),
            "Select" or "ComboBox" => ChoiceText(),
            "DatePicker" => Str("value").Length == 0 ? "0000-00-00" : Str("value"),
            "TimePicker" => Str("value").Length == 0 ? "00:00" : Str("value"),
            _ => null
        };

        if (kind == "Image" && value("asset") is NodeAssetValue image && assets.TryGetValue(image.AssetId, out var asset))
            return new(null, new(asset.Width, asset.Height), default);
        if (text is null)
            return new(null, defaultSize, default);

        // Native controls have intrinsic chrome; Text has no chrome. TextInput
        // uses its actual portable padding and border instead of a fixed estimate.
        var padding = kind switch
        {
            "Text" => default,
            "TextInput" => new LayoutPadding(Num("paddingLeft") + left, Num("paddingTop") + top,
                Num("paddingRight") + right, Num("paddingBottom") + bottom),
            "Checkbox" or "RadioButton" => new LayoutPadding(24 + left, 4 + top, 4 + right, 4 + bottom),
            "Switch" => new LayoutPadding(44 + left, 4 + top, 4 + right, 4 + bottom),
            "Select" or "ComboBox" or "DatePicker" or "TimePicker" =>
                new LayoutPadding(4 + left, 4 + top, 24 + right, 4 + bottom),
            "NumericInput" => new LayoutPadding(4 + left, 4 + top, 18 + right, 4 + bottom),
            _ => new LayoutPadding(4 + left, 4 + top, 4 + right, 4 + bottom)
        };
        return new(text, default, padding, Num("fontSize", 16), Num("lineHeight", 1.25),
            Num("letterSpacing"), kind == "Text" && Flag("wrap") || kind == "TextInput" && Flag("multiline"),
            Option("fontFallback") == "Monospace" || Str("fontFamily").Contains("Mono", StringComparison.OrdinalIgnoreCase),
            kind == "Text" || kind == "TextInput" && Flag("multiline"),
            1 + Math.Max(0, ((value("fontWeight") as NodeNumberValue)?.Value ?? (Option("fontWeight") switch
            {
                "Medium" => 500, "Semibold" => 600, "Bold" => 700, _ => 400
            })) - 400) / 6000,
            kind != "Text" || value("breakLongWords") is not NodeBooleanValue { Value: false },
            kind == "Text" ? (int)Num("maxLines") : 0);

        string ChoiceText()
        {
            var selected = Str("value");
            foreach (var line in Str("options").Split('\n'))
            {
                var separator = line.IndexOf('=');
                if (separator > 0 && line[..separator].Trim() == selected)
                    return line[(separator + 1)..];
            }
            return kind == "ComboBox" && selected.Length > 0 ? selected : Str("placeholder");
        }
    }

    public LayoutSize Measure(double? availableWidth)
    {
        if (Text is null) return NaturalSize;
        var limit = Wrap ? availableWidth ?? double.PositiveInfinity : double.PositiveInfinity;
        var width = 0d;
        var lineWidth = 0d;
        var lines = 1;
        var sinceBreak = 0d;
        var beforeBreak = 0d;
        foreach (var rune in Text.EnumerateRunes())
        {
            if (rune.Value == '\r') continue;
            if (rune.Value == '\n' && PreserveNewlines)
            {
                width = Math.Max(width, lineWidth);
                lineWidth = sinceBreak = beforeBreak = 0;
                lines++;
                continue;
            }
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
                continue;
            var advance = Math.Max(0, FontSize * (Monospace ? 0.6 : rune.Value >= 0x2e80 ? 1 :
                Rune.IsWhiteSpace(rune) ? 0.33 : rune.Value <= 127 && "ilI.,'!:;|".Contains((char)rune.Value) ? 0.3 :
                rune.Value <= 127 && "MW@%".Contains((char)rune.Value) ? 0.85 : 0.58) * WeightFactor + LetterSpacing);
            if (lineWidth > 0 && lineWidth + advance > limit && (BreakLongWords || beforeBreak > 0))
            {
                // Prefer a whitespace boundary, falling back to breaking a word
                // when the word itself cannot fit (overflow-wrap: anywhere).
                if (beforeBreak > 0 && (!BreakLongWords || sinceBreak + advance <= limit))
                {
                    width = Math.Max(width, beforeBreak);
                    lineWidth = sinceBreak;
                }
                else
                {
                    width = Math.Max(width, lineWidth);
                    lineWidth = sinceBreak = 0;
                }
                beforeBreak = 0;
                lines++;
            }
            lineWidth += advance;
            sinceBreak += advance;
            if ((Rune.IsWhiteSpace(rune) && rune.Value is not (0x00a0 or 0x2007 or 0x202f)) ||
                rune.Value is '-' or 0x2010 || rune.Value >= 0x2e80)
            {
                beforeBreak = lineWidth;
                sinceBreak = 0;
            }
        }
        width = Math.Max(width, lineWidth);
        return new(Math.Min(width, limit), (MaxLines > 0 ? Math.Min(lines, MaxLines) : lines) * FontSize * LineHeight);
    }
}
