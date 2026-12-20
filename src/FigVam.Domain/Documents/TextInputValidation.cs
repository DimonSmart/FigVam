using System.Text.RegularExpressions;

namespace FigVam.Domain.Documents;

internal static class TextInputValidation
{
    internal const int MaxPatternLength = 256;
    internal const string Hint = "Optional .NET regular expression for the whole TextInput value, such as [0-9]{5}. " +
        "Use non-backtracking syntax (no lookaround or backreferences). Leave empty to disable.";
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    internal static bool IsSupported(string pattern) =>
        pattern.Length == 0 || (pattern.Length <= MaxPatternLength && TryMatch(pattern, "") is not null);

    internal static bool Matches(string pattern, string value) =>
        pattern.Length <= MaxPatternLength && TryMatch(pattern, value) == true;

    private static bool? TryMatch(string pattern, string value)
    {
        try
        {
            return Regex.IsMatch(value, @"\A(?:" + pattern + @")\z", Options, Timeout);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            return null;
        }
    }
}
