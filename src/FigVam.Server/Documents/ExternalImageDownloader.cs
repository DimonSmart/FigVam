using System.Net;
using System.Net.Sockets;
using FigVam.Domain.Documents;

namespace FigVam.Server.Documents;

public sealed class ExternalImageDownloader : IDisposable
{
    private readonly HttpClient client;

    public ExternalImageDownloader() : this(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ActivityHeadersPropagator = null,
        MaxResponseHeadersLength = 32,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectCallback = ConnectAsync,
        PooledConnectionLifetime = TimeSpan.Zero
    }) { }

    internal ExternalImageDownloader(HttpMessageHandler handler) => client = new(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return !(b[0] is 0 or 10 or 127 or >= 224 ||
                b[0] == 100 && b[1] is >= 64 and <= 127 ||
                b[0] == 169 && b[1] == 254 ||
                b[0] == 172 && b[1] is >= 16 and <= 31 ||
                b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99) ||
                b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100) ||
                b[0] == 203 && b[1] == 0 && b[2] == 113 ||
                address.Equals(IPAddress.Parse("168.63.129.16")));
        // Allow only global unicast IPv6; exclude special-purpose, documentation and transition ranges.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0 &&
            (b[0] & 0xe0) == 0x20 &&
            !(b[0] == 0x20 && (b[1] == 2 || b[1] == 1 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8))) &&
            !(b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xf0) == 0);
    }

    internal sealed class ForbiddenDestinationException : Exception { }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await ResolvePublicAddressesAsync(context.DnsEndPoint.Host, Dns.GetHostAddressesAsync, ct);
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                if (socket.RemoteEndPoint is not IPEndPoint peer || !IsPublicAddress(peer.Address))
                    throw new ForbiddenDestinationException();
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("Connection failed.");
    }

    internal static async Task<IPAddress[]> ResolvePublicAddressesAsync(string host,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct)
    {
        IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
            ? [literal] : await resolve(host, ct);
        if (addresses.Length == 0 || addresses.Any(a => !IsPublicAddress(a)))
            throw new ForbiddenDestinationException();
        return addresses;
    }

    internal static string? CheckUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            return "INVALID_ASSET_URL";
        if (uri.UserInfo.Length != 0 || uri.IsLoopback ||
            IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var address) && !IsPublicAddress(address))
            return "ASSET_URL_FORBIDDEN";
        return null;
    }

    public Task<(string Code, byte[]? Content)> DownloadAsync(string? url, CancellationToken ct)
        => DownloadAsync(url, ct, false);

    // Reuse the same pinned public-address connection and bounded body reader.
    // Font URLs must never follow redirects, even to another public destination.
    internal Task<(string Code, byte[]? Content)> DownloadFontAsync(string? url, CancellationToken ct)
        => DownloadAsync(url, ct, true);

    private async Task<(string Code, byte[]? Content)> DownloadAsync(string? url, CancellationToken ct, bool font)
    {
        if (font && !ExternalFontSource.IsAllowed(url)) return ("INVALID_EXTERNAL_FONT_URL", null);
        if (url is null || url.Length > 8192 || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return ("INVALID_ASSET_URL", null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(font ? 4 : 15));
        try
        {
            for (var redirects = 0; ; redirects++)
            {
                if (CheckUri(uri) is { } invalid) return (invalid, null);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.ConnectionClose = true;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (font || redirects == 5 || response.Headers.Location is not { } location)
                        return ("ASSET_DOWNLOAD_FAILED", null);
                    uri = new Uri(uri, location);
                    continue;
                }
                if (!response.IsSuccessStatusCode) return ("ASSET_DOWNLOAD_FAILED", null);
                if (font && (response.Content.Headers.ContentType?.MediaType != "font/woff2" ||
                    !response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins) ||
                    !origins.Contains("*", StringComparer.Ordinal)))
                    return ("FONT_DOWNLOAD_FAILED", null);
                if (response.Content.Headers.ContentLength > DocumentAssetValidator.MaxAssetBytes)
                    return ("ASSET_TOO_LARGE", null);
                // No negotiated compression. Decode an explicitly compressed response, with the same bound on decoded bytes.
                await using var wire = await response.Content.ReadAsStreamAsync(timeout.Token);
                Stream input = wire;
                if (response.Content.Headers.ContentEncoding.Count > 3) return ("ASSET_DOWNLOAD_FAILED", null);
                foreach (var encoding in response.Content.Headers.ContentEncoding.Reverse())
                    input = encoding.ToLowerInvariant() switch
                    {
                        "identity" => input,
                        "gzip" => new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress),
                        "deflate" => new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress),
                        "br" => new System.IO.Compression.BrotliStream(input, System.IO.Compression.CompressionMode.Decompress),
                        _ => throw new InvalidDataException()
                    };
                await using var decoded = input;
                using var body = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = await decoded.ReadAsync(buffer, timeout.Token)) != 0)
                {
                    if (body.Length + read > DocumentAssetValidator.MaxAssetBytes) return ("ASSET_TOO_LARGE", null);
                    body.Write(buffer, 0, read);
                }
                return ("OK", body.ToArray());
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return ("ASSET_DOWNLOAD_TIMEOUT", null); }
        catch (HttpRequestException ex) when (HasForbiddenDestination(ex)) { return ("ASSET_URL_FORBIDDEN", null); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UriFormatException or InvalidDataException)
        { return ("ASSET_DOWNLOAD_FAILED", null); }
    }

    private static bool HasForbiddenDestination(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is ForbiddenDestinationException) return true;
        return false;
    }

    public void Dispose() => client.Dispose();
}
