using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Server.Mcp;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpTunnelProtocolTests
{
    [Fact]
    public async Task TunnelDiscoversToolsAndUsesSharedAccountPermissions()
    {
        using var signingKey = RSA.Create(2048);
        var config = ServerTestIdentity.Production(signingKey);
        var key = "fvmt_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        config["McpTunnel__Key"] = key;
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-tunnel-" + Guid.NewGuid().ToString("N"));
        var route = McpTestAccess.Path;
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var alice = server.CreateClient();
        using var bob = server.CreateClient();
        alice.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(signingKey, subject: "alice"));
        bob.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(signingKey, subject: "bob"));
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(alice.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { [McpTunnelCredential.Header] = key }
        }));
        async Task<JsonElement> Call(string name, object? args = null, bool error = false)
        {
            var values = JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, values);
            Assert.Equal(error, result.IsError == true);
            return result.StructuredContent!.Value;
        }
        Assert.Contains(await mcp.ListToolsAsync(), t=>t.Name=="create_document");
        Assert.Equal("MCP_TUNNEL_ACCESS_REQUIRED", (await Call("list_documents", error:true)).GetProperty("code").GetString());
        (await alice.PutAsJsonAsync(route,new {enabled=true})).EnsureSuccessStatusCode();
        (await bob.PutAsJsonAsync(route,new {enabled=true})).EnsureSuccessStatusCode();
        (await alice.PostAsync(route+"/tunnel",null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict,(await bob.PostAsync(route+"/tunnel",null)).StatusCode);
        Assert.Empty((await Call("list_documents")).GetProperty("items").EnumerateArray());
        var id = Guid.NewGuid();
        await Call("create_document", new {newDocumentId=id,name="First document"});
        Assert.Equal(id,(await Call("get_document")).GetProperty("documentId").GetGuid());
        var second = Guid.NewGuid();
        (await alice.PostAsJsonAsync("/api/v1/documents",new {documentId=second,name="Other document"})).EnsureSuccessStatusCode();
        (await alice.PutAsJsonAsync(route+"/documents",new {documentIds=new[]{second}})).EnsureSuccessStatusCode();
        Assert.Equal(second,(await Call("get_document")).GetProperty("documentId").GetGuid());
        Assert.Equal("DOCUMENT_SCOPE_MISMATCH",(await Call("get_document",new {targetDocumentId=id},true)).GetProperty("code").GetString());
        (await alice.PutAsJsonAsync(route,new {enabled=false})).EnsureSuccessStatusCode();
        Assert.Equal("MCP_TUNNEL_ACCESS_REQUIRED",(await Call("list_documents",error:true)).GetProperty("code").GetString());
        using var transport = server.CreateClient();
        transport.DefaultRequestHeaders.Add(McpTunnelCredential.Header,key);
        Assert.Equal(HttpStatusCode.Unauthorized,(await transport.GetAsync(route)).StatusCode);
        transport.DefaultRequestHeaders.Authorization=new("Bearer","fvm_invalid");
        Assert.Equal(HttpStatusCode.Unauthorized,(await transport.GetAsync("/mcp")).StatusCode);
    }

    [Fact]
    public async Task UnconfiguredTunnelDoesNotAuthenticate()
    {
        using var signingKey = RSA.Create(2048);
        var config = ServerTestIdentity.Production(signingKey);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(),"figvam-no-tunnel-"+Guid.NewGuid().ToString("N"));
        await using var server=new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var owner=server.CreateClient();
        owner.DefaultRequestHeaders.Authorization=new("Bearer",ServerTestIdentity.Token(signingKey));
        var status=await owner.GetFromJsonAsync<JsonElement>(McpTestAccess.Path);
        Assert.False(status.GetProperty("tunnelConfigured").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound,(await owner.PostAsync(McpTestAccess.Path+"/tunnel",null)).StatusCode);
        using var transport=server.CreateClient();
        transport.DefaultRequestHeaders.Add(McpTunnelCredential.Header,"fvmt_"+new string('A',64));
        Assert.Equal(HttpStatusCode.Unauthorized,(await transport.GetAsync("/mcp")).StatusCode);
    }
}
