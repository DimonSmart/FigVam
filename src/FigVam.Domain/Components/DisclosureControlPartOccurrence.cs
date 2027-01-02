using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

public sealed record DisclosureOption(string Id, string Label);

// Native marks state chrome supplied by the portable renderer, rather than a resolved authored state appearance.
public sealed record DisclosurePartOccurrence(Guid ControlId, string Kind, string Role, string? Key,
    string Value, string Label, bool Enabled, bool Selected, bool Active, bool Invalid,
    string State, Guid StateKey, bool Native = false);

public sealed record DisclosureVisualPartOccurrence(Guid ControlId, string Kind, string Role, Guid StateKey);


public sealed record DisclosureControlPartOccurrence(
    Guid ControlId, string Kind, string Value, string DisplayValue, string Placeholder,
    bool HasValue, bool Enabled, bool Invalid, bool Expanded, string? Query, string? ActiveKey,
    bool AllowEmpty, bool AllowCustom, string MinimumDate, string MaximumDate, string WeekStartsOn,
    int Month, int Year, string Today, string SelectedDate, string ActiveDate,
    string MinimumTime, string MaximumTime, int MinuteStep, string HourCycle, int Hour, int Minute,
    string DraftTime, bool ShowAlpha, string DraftColor, double Hue, double Alpha,
    IReadOnlyList<DisclosureOption> Options, IReadOnlyList<string> Swatches)
{
    private string DateFormat { get; init; } = DatePickerFormat.Iso;

    public bool TryParseDateInput(string input, out DateOnly date) =>
        DatePickerFormat.TryParseInput(input, DateFormat, out date);

    public bool AllowsDate(DateOnly date)
    {
        var min = DateOnly.TryParseExact(MinimumDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var minimum) ? minimum : (DateOnly?)null;
        var max = DateOnly.TryParseExact(MaximumDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var maximum) ? maximum : (DateOnly?)null;
        return (min is null || date >= min.Value) && (max is null || date <= max.Value);
    }

    public static DisclosureControlPartOccurrence Create(NodeStructure owner, INodeProfile profile,
        string? value, string? query = null, string? activeKey = null, bool expanded = false,
        string? draftValue = null, DateOnly? today = null, int? visibleMonth = null, int? visibleYear = null)
    {
        NodePropertyValue? Property(string name) =>
            owner.Properties.GetValueOrDefault(name) ?? profile.GetProperty(owner.Kind, name)?.DefaultValue;
        string Text(string name) => (Property(name) as NodeStringValue)?.Value ?? "";
        bool Flag(string name, bool fallback = false) => Property(name) is NodeBooleanValue item ? item.Value : fallback;
        double Number(string name, double fallback = 0) => (Property(name) as NodeNumberValue)?.Value ?? fallback;
        string Enum(string name, string fallback) => (Property(name) as NodeEnumValue)?.Value ?? fallback;

        var current = value ?? Text("value");
        var options = ParseOptions(Text("options"));
        var selected = options.FirstOrDefault(item => item.Id == current);
        var selectedLabel = selected?.Label ?? (owner.Kind == "ComboBox" && Flag("allowCustom") ? current : "");
        var placeholder = Text("placeholder");
        var enabled = Flag("enabled", true);
        var invalid = Flag("invalid");
        var allowEmpty = Flag("allowEmpty", true);
        var allowCustom = Flag("allowCustom");
        var localToday = today ?? DateOnly.FromDateTime(DateTime.UnixEpoch);
        var activeMonth = visibleMonth ?? localToday.Month;
        var activeYear = visibleYear ?? localToday.Year;
        var parsedDate = DateOnly.TryParseExact(current, "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? date : (DateOnly?)null;
        var parsedTime = TimeOnly.TryParse(current, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var time) ? time : (TimeOnly?)null;
        var draftColor = draftValue ?? current;
        var color = NormalizeColor(draftColor, "#2F57BFFF");
        var alpha = byte.Parse(color.AsSpan(7, 2), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture) / 255d;
        var hue = HueFromHex(color);

        var dateFormat = DatePickerFormat.Normalize(Enum("dateFormat", DatePickerFormat.Iso));
        var display = owner.Kind switch
        {
            "Select" => selectedLabel.Length > 0 ? selectedLabel : placeholder,
            "ComboBox" => expanded ? query ?? "" : selectedLabel.Length > 0 ? selectedLabel : current,
            "DatePicker" => draftValue ?? (parsedDate is { } validDate ? DatePickerFormat.Display(validDate, dateFormat) : current),
            "TimePicker" when draftValue is not null => draftValue,
            "TimePicker" when Enum("hourCycle", "24") == "12" && parsedTime is not null =>
                parsedTime.Value.ToString("hh:mm tt", System.Globalization.CultureInfo.InvariantCulture),
            "TimePicker" => current,
            "ColorPicker" => current,
            _ => current
        };
        var swatches = ParseSwatches(Text("swatches"));
        return new(owner.Id, owner.Kind, current, display, placeholder, current.Length > 0, enabled, invalid,
            expanded, query, activeKey, allowEmpty, allowCustom,
            Text("minimumDate"), Text("maximumDate"), Enum("weekStartsOn", "Monday"),
            activeMonth, activeYear, localToday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            parsedDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            activeKey ?? parsedDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            Text("minimumTime"), Text("maximumTime"), (int)Number("minuteStep", 15),
            Enum("hourCycle", "24"), parsedTime?.Hour ?? 0, parsedTime?.Minute ?? 0,
            draftValue ?? current, Flag("showAlpha", true), draftColor, hue, alpha, options, swatches)
        { DateFormat = dateFormat };
    }

    public IReadOnlyDictionary<string, ComponentValue> Context()
    {
        var values = new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
        {
            ["Value"] = new ComponentText(Value), ["DisplayValue"] = new ComponentText(DisplayValue),
            ["Placeholder"] = new ComponentText(Placeholder), ["HasValue"] = new ComponentBool(HasValue), ["Enabled"] = new ComponentBool(Enabled),
            ["Invalid"] = new ComponentBool(Invalid), ["Expanded"] = new ComponentBool(Expanded),
            ["ActiveKey"] = new ComponentText(ActiveKey ?? "")
        };
        switch (Kind)
        {
            case "Select":
                values["AllowEmpty"] = new ComponentBool(AllowEmpty);
                values["OptionCount"] = new ComponentNumber(Options.Count);
                values["SelectedLabel"] = new ComponentText(DisplayValue);
                break;
            case "ComboBox":
                var matches = FilteredOptions();
                values["Query"] = new ComponentText(Query ?? "");
                values["AllowCustom"] = new ComponentBool(AllowCustom);
                values["HasResults"] = new ComponentBool(matches.Count > 0);
                values["ResultCount"] = new ComponentNumber(matches.Count);
                break;
            case "DatePicker":
                values["MinimumDate"] = new ComponentText(MinimumDate);
                values["MaximumDate"] = new ComponentText(MaximumDate);
                values["WeekStartsOn"] = new ComponentEnum(WeekStartsOn);
                values["Month"] = new ComponentNumber(Month);
                values["Year"] = new ComponentNumber(Year);
                values["MonthLabel"] = new ComponentText(new DateOnly(Year, Month, 1)
                    .ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
                values["Today"] = new ComponentText(Today);
                values["SelectedDate"] = new ComponentText(SelectedDate);
                values["ActiveDate"] = new ComponentText(ActiveDate);
                break;
            case "TimePicker":
                values["MinimumTime"] = new ComponentText(MinimumTime);
                values["MaximumTime"] = new ComponentText(MaximumTime);
                values["MinuteStep"] = new ComponentNumber(MinuteStep);
                values["HourCycle"] = new ComponentEnum(HourCycle);
                values["Hour"] = new ComponentNumber(Hour);
                values["Minute"] = new ComponentNumber(Minute);
                values["DraftTime"] = new ComponentText(DraftTime);
                break;
            case "ColorPicker":
                values["ShowAlpha"] = new ComponentBool(ShowAlpha);
                values["DraftColor"] = new ComponentText(DraftColor);
                values["Hue"] = new ComponentNumber(Hue);
                values["Alpha"] = new ComponentNumber(Alpha);
                values["SwatchCount"] = new ComponentNumber(Swatches.Count);
                break;
        }
        return values;
    }

    public IReadOnlyList<DisclosureOption> FilteredOptions()
    {
        if (Kind != "ComboBox" || string.IsNullOrWhiteSpace(Query)) return Options;
        return Options.Where(option => option.Label.Contains(Query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public static IReadOnlyList<DisclosureOption> ParseOptions(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return [];
        return raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var separator = line.IndexOf('=');
            return separator <= 0 || separator == line.Length - 1
                ? null : new DisclosureOption(line[..separator].Trim(), line[(separator + 1)..].Trim());
        }).Where(option => option is not null).Cast<DisclosureOption>().ToArray();
    }

    public static IReadOnlyList<string> ParseSwatches(string raw) =>
        raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(value => System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9A-Fa-f]{8}$"))
            .Select(value => value.ToUpperInvariant()).Distinct(StringComparer.Ordinal).Take(64).ToArray();

    public static string NormalizeColor(string value, string fallback) =>
        System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9A-Fa-f]{8}$")
            ? value.ToUpperInvariant() : fallback;

    public static Guid StablePartId(Guid ownerId, string role, string key = "")
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(ownerId.ToString("N") + "|" + role + "|" + key);
        var hash = System.Security.Cryptography.SHA256.HashData(bytes);
        var id = new Guid(hash.AsSpan(0, 16));
        return id == Guid.Empty ? new Guid(hash.AsSpan(16, 16)) : id;
    }

    private static double HueFromHex(string hex)
    {
        var r = byte.Parse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) / 255d;
        var g = byte.Parse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) / 255d;
        var b = byte.Parse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        if (delta == 0) return 0;
        var hue = max == r ? 60 * (((g - b) / delta) % 6) :
            max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        return (hue + 360) % 360;
    }
}
