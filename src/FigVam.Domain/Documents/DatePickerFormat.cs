using System.Globalization;

namespace FigVam.Domain.Documents;

// Keep the stored value and all range checks independent of the display format.
// Full-year presets are deliberately unambiguous and round-trip on every host.
internal static class DatePickerFormat
{
    public const string Iso = "yyyy-MM-dd";
    public static readonly string[] Formats =
        [Iso, "dd/MM/yyyy", "MM/dd/yyyy", "dd.MM.yyyy", "dd MMM yyyy", "d MMM yyyy", "MMM d, yyyy", "MMMM d, yyyy"];

    public static string Normalize(string format) =>
        Formats.Contains(format, StringComparer.Ordinal) ? format : Iso;

    public static string Display(DateOnly date, string format) =>
        date.ToString(Normalize(format), CultureInfo.InvariantCulture);

    public static bool TryParseInput(string input, string format, out DateOnly date) =>
        DateOnly.TryParseExact(input, Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ||
        DateOnly.TryParseExact(input, Normalize(format), CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
