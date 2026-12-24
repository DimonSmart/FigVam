using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpAccountProtocolTests
{
    [Fact]
    public async Task EmptyAccountCanCreateDocumentsAndClientsShareOnlyExplicitSelection()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-mcp-account-" + Guid.NewGuid().ToString("N"));
        var route=McpTestAccess.Path;
        var id=Guid.NewGuid();
        string secondToken;
        async Task<McpClient> Connect(HttpClient http,string token)=>await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint=new Uri(http.BaseAddress!,"/mcp"),TransportMode=HttpTransportMode.StreamableHttp,
            AdditionalHeaders=new Dictionary<string,string>{["Authorization"]="Bearer "+token}
        }));
        async Task<JsonElement> Call(McpClient client,string name,object? args=null,bool error=false)
        {
            var values=JsonSerializer.SerializeToElement(args??new{}).EnumerateObject().ToDictionary(p=>p.Name,p=>(object?)p.Value);
            var result=await client.CallToolAsync(name,values);
            Assert.Equal(error,result.IsError==true);
            return result.StructuredContent!.Value;
        }
        async Task<JsonElement> Issue(HttpClient http,string name)
        {
            using var response=await http.PostAsJsonAsync(route+"/tokens",new{name});
            response.EnsureSuccessStatusCode();return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        await using(var server=new ServerProcess(config))
        {
            await server.WaitUntilReadyAsync();
            using var alice=server.CreateClient(); using var bob=server.CreateClient();
            alice.DefaultRequestHeaders.Authorization=new("Bearer",ServerTestIdentity.Token(key,subject:"alice"));
            bob.DefaultRequestHeaders.Authorization=new("Bearer",ServerTestIdentity.Token(key,subject:"bob"));
            Assert.False((await alice.GetFromJsonAsync<JsonElement>(route)).GetProperty("enabled").GetBoolean());
            Assert.Equal(HttpStatusCode.Conflict,(await alice.PostAsJsonAsync(route+"/tokens",new{name="disabled"})).StatusCode);
            (await alice.PutAsJsonAsync(route,new{enabled=true})).EnsureSuccessStatusCode();
            var first=await Issue(alice,"First");var second=await Issue(alice,"Second");
            secondToken=second.GetProperty("token").GetString()!;
            var firstToken=first.GetProperty("token").GetString()!;
            await using var a=await Connect(alice,firstToken);
            await using var b=await Connect(alice,secondToken);
            Assert.Empty((await Call(a,"list_documents")).GetProperty("items").EnumerateArray());
            await Call(a,"create_document",new{newDocumentId=id,name="First"});
            Assert.Equal(id,(await Call(b,"get_document")).GetProperty("documentId").GetGuid());
            var hidden=Guid.NewGuid();var foreign=Guid.NewGuid();
            (await alice.PostAsJsonAsync("/api/v1/documents",new{documentId=hidden,name="Hidden"})).EnsureSuccessStatusCode();
            (await bob.PostAsJsonAsync("/api/v1/documents",new{documentId=foreign,name="Foreign"})).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Forbidden,(await alice.PutAsJsonAsync(route+"/documents",new{documentIds=new[]{foreign}})).StatusCode);
            Assert.Equal("DOCUMENT_SCOPE_MISMATCH",(await Call(a,"get_document",new{targetDocumentId=hidden},true)).GetProperty("code").GetString());
            (await alice.PutAsJsonAsync(route+"/documents",new{documentIds=new[]{id,hidden}})).EnsureSuccessStatusCode();
            Assert.Equal(2,(await Call(b,"list_documents")).GetProperty("items").GetArrayLength());
            Assert.Equal("DOCUMENT_TARGET_REQUIRED",(await Call(a,"get_document",error:true)).GetProperty("code").GetString());
            for(int i=2;i<8;i++)await Call(a,"create_document",new{newDocumentId=Guid.NewGuid(),name="Extra "+i});
            Assert.Equal(8,(await Call(b,"list_documents")).GetProperty("items").GetArrayLength());
            var rejected=Guid.NewGuid();
            Assert.Equal("MCP_DOCUMENT_LIMIT",(await Call(a,"create_document",new{newDocumentId=rejected,name="Too many"},true)).GetProperty("code").GetString());
            Assert.DoesNotContain((await alice.GetFromJsonAsync<JsonElement>("/api/v1/documents?limit=100")).GetProperty("items").EnumerateArray(),d=>d.GetProperty("documentId").GetGuid()==rejected);
            (await alice.PutAsJsonAsync(route+"/documents",new{documentIds=new[]{id}})).EnsureSuccessStatusCode();
            (await alice.DeleteAsync(route+"/connections/"+first.GetProperty("connection").GetProperty("id").GetGuid())).EnsureSuccessStatusCode();
            using var denied=server.CreateClient();denied.DefaultRequestHeaders.Authorization=new("Bearer",firstToken);
            Assert.Equal(HttpStatusCode.Unauthorized,(await denied.GetAsync("/mcp")).StatusCode);
            Assert.Equal(id,(await Call(b,"get_document")).GetProperty("documentId").GetGuid());
            Assert.False(server.LogContains(firstToken));
        }
        await using(var server=new ServerProcess(config))
        {
            await server.WaitUntilReadyAsync();
            using var alice=server.CreateClient();
            alice.DefaultRequestHeaders.Authorization=new("Bearer",ServerTestIdentity.Token(key,subject:"alice"));
            await using var b=await Connect(alice,secondToken);
            Assert.Equal(id,(await Call(b,"get_document")).GetProperty("documentId").GetGuid());
            (await alice.PutAsJsonAsync(route,new{enabled=false})).EnsureSuccessStatusCode();
            (await alice.PutAsJsonAsync(route,new{enabled=true})).EnsureSuccessStatusCode();
            using var denied=server.CreateClient();denied.DefaultRequestHeaders.Authorization=new("Bearer",secondToken);
            Assert.Equal(HttpStatusCode.Unauthorized,(await denied.GetAsync("/mcp")).StatusCode);
            Assert.Equal(id,(await alice.GetFromJsonAsync<JsonElement>(route)).GetProperty("documentIds")[0].GetGuid());
        }
    }
}
