namespace FigVam.Domain.Documents;

// Only direct, versioned Google Fonts CDN WOFF2 URLs. No CSS, credentials,
// redirects, query strings, percent encoding, alternate ports or arbitrary hosts.
public static partial class ExternalFontSource
{
    public const string Origin = "https://fonts.gstatic.com";
    public static bool IsAllowed(string? url) => url is { Length: > 0 and <= 1024 } && Pattern().IsMatch(url);

    [System.Text.RegularExpressions.GeneratedRegex(@"\Ahttps://fonts\.gstatic\.com/s/[A-Za-z0-9_-]+/v[0-9]+/[A-Za-z0-9_-]+\.woff2\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}
