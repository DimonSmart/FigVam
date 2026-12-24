using System.Net.Http.Json;

namespace FigVam.Server.Tests;

internal static class McpTestAccess
{
    internal const string Path = "/api/v1/account/mcp-access";
    internal static async Task<HttpResponseMessage> GrantDocumentAsync(this HttpClient user, Guid documentId)
    {
        (await user.PutAsJsonAsync(Path, new { enabled = true })).EnsureSuccessStatusCode();
        var selected = await user.PutAsJsonAsync(Path + "/documents", new { documentIds = new[] { documentId } });
        if (!selected.IsSuccessStatusCode) return selected;
        selected.Dispose();
        return await user.PostAsJsonAsync(Path + "/tokens", new { name = "Test client" });
    }
}
