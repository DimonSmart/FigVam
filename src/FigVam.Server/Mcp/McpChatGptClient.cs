using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace FigVam.Server.Mcp;

// This is deliberately a restricted CIMD provider, not an arbitrary URL fetcher.
// A public client still needs PKCE, an exact redirect URI and explicit user consent.
internal sealed class McpChatGptClient(IHttpClientFactory clients, IMemoryCache cache)
{
    internal const string ClientId = "https://chatgpt.com/oauth/client.json";
    internal const string RedirectUri = "https://chatgpt.com/connector_platform_oauth_redirect";

    internal static void Add(IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddHttpClient(nameof(McpChatGptClient), client =>
        {
            client.Timeout = TimeSpan.FromSeconds(5);
            client.MaxResponseContentBufferSize = 16 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        });
        services.AddSingleton<McpChatGptClient>();
    }

    internal async Task<bool> ValidateAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(ClientId, out bool validated) && validated) return true;
        try
        {
            using var client = clients.CreateClient(nameof(McpChatGptClient));
            using var response = await client.GetAsync(ClientId, ct);
            if (!response.IsSuccessStatusCode) return false;
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if (!IsValid(document.RootElement)) return false;
            cache.Set(ClientId, true, TimeSpan.FromMinutes(10));
            return true;
        }
        catch (HttpRequestException) { return false; }
        catch (JsonException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    internal static bool IsValid(JsonElement metadata)
    {
        static bool EqualsString(JsonElement value, string expected) =>
            value.ValueKind == JsonValueKind.String && value.GetString() == expected;
        bool Has(string key, string value) =>
            metadata.TryGetProperty(key, out var item) && EqualsString(item, value);
        bool Contains(string key, string value) =>
            metadata.TryGetProperty(key, out var items) && items.ValueKind == JsonValueKind.Array &&
            items.EnumerateArray().Any(item => EqualsString(item, value));

        return metadata.ValueKind == JsonValueKind.Object &&
            Has("client_id", ClientId) &&
            Contains("redirect_uris", RedirectUri) &&
            (metadata.TryGetProperty("token_endpoint_auth_methods_supported", out _)
                ? Contains("token_endpoint_auth_methods_supported", "none")
                : Has("token_endpoint_auth_method", "none")) &&
            Contains("grant_types", "authorization_code") &&
            Contains("grant_types", "refresh_token") &&
            Contains("response_types", "code");
    }
}
