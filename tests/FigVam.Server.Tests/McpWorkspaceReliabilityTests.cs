using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpWorkspaceReliabilityTests
{
    [Fact]
    public async Task WorkspaceConsentExplicitTargetsIndependentCopiesPackagesAndHistory()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-workspace-" + Guid.NewGuid().ToString("N"));
        config["RateLimiting__McpPermitLimit"] = "500";
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        using var foreign = server.CreateClient();
        foreign.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "other"));
        var source = Guid.NewGuid();
        var foreignId = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = source, name = "Source" })).EnsureSuccessStatusCode();
        (await foreign.PostAsJsonAsync("/api/v1/documents", new { documentId = foreignId, name = "Foreign" })).EnsureSuccessStatusCode();
        var route = $"/api/v1/documents/{source}/mcp-access";
        async Task<McpClient> Grant(bool workspace)
        {
            using var response = await user.PostAsync(route + (workspace ? "?workspaceAccess=true" : ""), null);
            response.EnsureSuccessStatusCode();
            var access = await response.Content.ReadFromJsonAsync<JsonElement>();
            return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
            }));
        }
        static async Task<JsonElement> Call(McpClient client, string name, object? args = null, bool error = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await client.CallToolAsync(name, values);
            Assert.Equal(error, result.IsError == true);
            return result.StructuredContent!.Value;
        }
        await using (var ordinary = await Grant(false))
        {
            Assert.Equal("MCP_WORKSPACE_ACCESS_REQUIRED", (await Call(ordinary, "list_documents", error: true)).GetProperty("code").GetString());
            Assert.Equal("DOCUMENT_SCOPE_MISMATCH", (await Call(ordinary, "get_document", new { targetDocumentId = foreignId }, true)).GetProperty("code").GetString());
            Assert.Equal(source, (await Call(ordinary, "get_document")).GetProperty("documentId").GetGuid());
        }
        (await user.DeleteAsync(route)).EnsureSuccessStatusCode();
        await using var mcp = await Grant(true);
        var documents = await Call(mcp, "list_documents");
        Assert.Contains(documents.GetProperty("items").EnumerateArray(), item => item.GetProperty("documentId").GetGuid() == source);
        Assert.DoesNotContain(documents.GetProperty("items").EnumerateArray(), item => item.GetProperty("documentId").GetGuid() == foreignId);
        Assert.Equal("DOCUMENT_TARGET_REQUIRED", (await Call(mcp, "create_page", new { name = "wrong" }, true)).GetProperty("code").GetString());
        Assert.Equal("FORBIDDEN", (await Call(mcp, "get_document", new { targetDocumentId = foreignId }, true)).GetProperty("code").GetString());
        var page = (await Call(mcp, "create_page", new { targetDocumentId = source, name = "Library" })).GetProperty("pageId").GetGuid();
        var screen = (await Call(mcp, "create_screen", new { targetDocumentId = source, pageId = page, width = 400, height = 300 })).GetProperty("screenId").GetGuid();
        var root = (await Call(mcp, "create_node", new { targetDocumentId = source, parentId = screen, kind = "Button", properties = new { text = "Sample" } })).GetProperty("nodeId").GetGuid();
        async Task<long> Revision(Guid document) => (await Call(mcp, "get_document", new { targetDocumentId = document })).GetProperty("revision").GetInt64();
        var componentId = Guid.NewGuid();
        await Call(mcp, "execute_batch", new { targetDocumentId = source, expectedRevision = await Revision(source), operations = new[]
        {
            new { id = "component", command = "create_component", arguments = new { componentId, rootNodeId = root, name = "Sample", description = "" } }
        } });
        var revision = await Revision(source);
        var copy = Guid.NewGuid();
        await Call(mcp, "duplicate_document", new { targetDocumentId = source, newDocumentId = copy, sourceRevision = revision });
        Assert.Equal(copy, (await Call(mcp, "open_document", new { targetDocumentId = copy })).GetProperty("documentId").GetGuid());
        Assert.Equal(0, await Revision(copy));
        Assert.Equal(revision, await Revision(source));
        await Call(mcp, "create_page", new { targetDocumentId = copy, name = "Copy only" });
        Assert.Equal(revision, await Revision(source));
        var target = Guid.NewGuid();
        await Call(mcp, "create_document", new { newDocumentId = target, name = "Package target" });
        var package = new { formatVersion = 1, name = "Sample package", rootComponentIds = new[] { componentId } };
        var exported = await Call(mcp, "export_component_package", new { targetDocumentId = source, package, revision });
        Assert.False(exported.GetProperty("hasMore").GetBoolean());
        var packageBase64 = exported.GetProperty("chunkBase64").GetString();
        var bytes = Convert.FromBase64String(packageBase64!);
        var uploadId = Guid.NewGuid();
        var sha256 = exported.GetProperty("sha256").GetString();
        var first = bytes.Length / 2;
        var staged = await Call(mcp, "put_component_package_chunk", new { targetDocumentId = target, uploadId, offset = 0,
            totalBytes = bytes.Length, sha256, chunkBase64 = Convert.ToBase64String(bytes, 0, first) });
        Assert.False(staged.GetProperty("complete").GetBoolean());
        await Call(mcp, "analyze_component_package_import", new { targetDocumentId = target, uploadId }, true);
        staged = await Call(mcp, "put_component_package_chunk", new { targetDocumentId = target, uploadId, offset = first,
            totalBytes = bytes.Length, sha256, chunkBase64 = Convert.ToBase64String(bytes, first, bytes.Length - first) });
        Assert.True(staged.GetProperty("complete").GetBoolean());
        await Call(mcp, "analyze_component_package_import", new { targetDocumentId = copy, uploadId }, true);
        var analysis = await Call(mcp, "analyze_component_package_import", new { targetDocumentId = target, uploadId });
        Assert.Equal("OK", analysis.GetProperty("code").GetString());
        Assert.Equal(0, await Revision(target));
        var commandId = Guid.NewGuid();
        await Call(mcp, "import_component_package", new { targetDocumentId = target, documentId = target, commandId, expectedRevision = 0, uploadId });
        await Call(mcp, "discard_component_package_upload", new { targetDocumentId = target, uploadId });
        var map = await Call(mcp, "get_component_package_import_result", new { targetDocumentId = target, commandId });
        var rootMapping = map.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("sourceId").GetGuid() == componentId);
        Assert.NotEqual(componentId, rootMapping.GetProperty("targetId").GetGuid());
        Assert.Equal(1, await Revision(target));
        await Call(mcp, "undo_document", new { targetDocumentId = target, documentId = target, commandId = Guid.NewGuid() });
        await Call(mcp, "redo_document", new { targetDocumentId = target, documentId = target, commandId = Guid.NewGuid() });
        var saved = await Call(mcp, "save_version", new { targetDocumentId = target, name = "Package imported" });
        var versions = await Call(mcp, "list_document_versions", new { targetDocumentId = target });
        Assert.Contains(versions.GetProperty("versions").EnumerateArray(), item => item.GetProperty("id").GetGuid() == saved.GetProperty("versionId").GetGuid());
        Assert.Equal(revision, await Revision(source));
    }
}
