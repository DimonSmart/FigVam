using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpSharedLibraryTests
{
    [Fact]
    public async Task DiscoveryInstallationAndMutationProtectionRespectSelectedSources()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-library-protocol-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var source = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = source, name = "Source" })).EnsureSuccessStatusCode();
        var grant = await (await user.GrantDocumentAsync(source)).Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new(grant.GetProperty("endpoint").GetString()!), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + grant.GetProperty("token").GetString() }
        }));
        async Task<JsonElement> Call(string name, object? args = null, bool error = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, values);
            Assert.Equal(error, result.IsError == true);
            return result.StructuredContent!.Value;
        }
        var page = (await Call("create_page")).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var root = (await Call("create_node", new { parentId = screen, kind = "Button", properties = new { text = "Sample" } })).GetProperty("nodeId").GetGuid();
        var component = Guid.NewGuid();
        await Call("execute_batch", new { expectedRevision = 3, operations = new[]
        {
            new { id = "component", command = "create_component", arguments = new { componentId = component, rootNodeId = root, name = "Sample", description = "" } }
        } });
        var package = new { formatVersion = 1, name = "Shared kit", rootComponentIds = new[] { component } };
        await Call("publish_library_version", new { version = "1.0", revision = 4, package });
        var target = Guid.NewGuid();
        await Call("create_document", new { newDocumentId = target, name = "Consumer" });
        var available = await Call("list_shared_libraries");
        Assert.Equal(source, Assert.Single(available.GetProperty("items").EnumerateArray()).GetProperty("sourceDocumentId").GetGuid());
        var analysis = await Call("analyze_library_version", new { targetDocumentId = target, sourceDocumentId = source, version = "1.0" });
        Assert.Equal("OK", analysis.GetProperty("code").GetString());
        var install = await Call("install_library_version", new { targetDocumentId = target, sourceDocumentId = source, version = "1.0", expectedRevision = 0, commandId = Guid.NewGuid() });
        var localComponent = Assert.Single(install.GetProperty("affectedIds").EnumerateArray()).GetGuid();
        var owned = await Call("list_installed_libraries", new { targetDocumentId = target });
        Assert.Equal("1.0", Assert.Single(owned.GetProperty("items").EnumerateArray()).GetProperty("version").GetString());
        var blocked = await Call("execute_batch", new { targetDocumentId = target, expectedRevision = 1, operations = new[]
        {
            new { id = "edit", command = "edit_component_contract", arguments = new { componentId = localComponent, action = "metadata", name = "Changed", description = "" } }
        } }, true);
        Assert.Equal("LIBRARY_READ_ONLY", blocked.GetProperty("code").GetString());
        Assert.Equal(1, (await Call("get_document", new { targetDocumentId = target })).GetProperty("revision").GetInt64());
        Assert.Equal("LIBRARY_VERSION_NOT_FOUND", (await Call("analyze_library_version",
            new { targetDocumentId = target, sourceDocumentId = Guid.NewGuid(), version = "1.0" }, true)).GetProperty("code").GetString());
        await Call("detach_shared_library", new { targetDocumentId = target, sourceDocumentId = source, expectedRevision = 1, commandId = Guid.NewGuid() });
        Assert.Empty((await Call("list_installed_libraries", new { targetDocumentId = target })).GetProperty("items").EnumerateArray());
    }
}
