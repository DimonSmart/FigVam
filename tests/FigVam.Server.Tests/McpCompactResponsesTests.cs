using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpCompactResponsesTests
{
    [Fact]
    public async Task DefaultGeometryAndFixturePagesAreBoundedAndFormatsPreserveInformation()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-compact-results-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user=server.CreateClient();user.DefaultRequestHeaders.Authorization=new("Bearer",ServerTestIdentity.Token(key));
        var doc=Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents",new{documentId=doc,name="Complex catalog"})).EnsureSuccessStatusCode();
        var grant=await (await user.GrantDocumentAsync(doc)).Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp=await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint=new Uri(grant.GetProperty("endpoint").GetString()!),TransportMode=HttpTransportMode.StreamableHttp,
            AdditionalHeaders=new Dictionary<string,string>{["Authorization"]="Bearer "+grant.GetProperty("token").GetString()}
        }));
        async Task<CallToolResult> Raw(string name,object? args=null)
            => await mcp.CallToolAsync(name,JsonSerializer.SerializeToElement(args??new{}).EnumerateObject().ToDictionary(p=>p.Name,p=>(object?)p.Value));
        async Task<JsonElement> Call(string name,object? args=null)
        {
            var r=await Raw(name,args);
            Assert.True(r.IsError!=true,name+": "+r.StructuredContent?.GetRawText());
            return r.StructuredContent!.Value;
        }
        var docs=await Call("list_documents");
        Assert.False(docs.GetProperty("items")[0].TryGetProperty("storageSchemaVersion",out _));
        Assert.True((await Call("list_documents",new{includeDetails=true})).GetProperty("items")[0].TryGetProperty("storageSchemaVersion",out _));
        var page=Guid.NewGuid();var screen=Guid.NewGuid();
        var operations=new List<object> {new{id="p",command="create_page",arguments=new{pageId=page}},new{id="s",command="create_screen",arguments=new{pageId=page,screenId=screen,width=800,height=600}}};
        var nodes=Enumerable.Range(0,49).Select(_=>Guid.NewGuid()).ToArray();
        for(int i=0;i<nodes.Length;i++)operations.Add(new{id="n"+i,command="create_node",arguments=new{parentId=screen,nodeId=nodes[i],kind=i==0?"Button":"Text",name="Node "+i,properties=new{text="Product "+i,width=100,height=30}}});
        await Call("execute_batch",new{expectedRevision=0,operations});
        var tree=await Call("get_screen_tree",new{screenId=screen});
        Assert.Equal(49,tree.GetProperty("total").GetInt32());Assert.Equal(25,tree.GetProperty("items").GetArrayLength());
        var geometry=await Call("get_screen_layout",new{screenId=screen});
        Assert.False(geometry.TryGetProperty("renderNodes",out _));
        Assert.Equal(25,geometry.GetProperty("boxes").GetArrayLength());
        Assert.True(Encoding.UTF8.GetByteCount(geometry.GetRawText())<10000);
        var detailed=await Call("get_screen_layout",new{screenId=screen,includeRenderNodes=true,nodeId=nodes[0]});
        Assert.True(detailed.TryGetProperty("renderNodes",out _));
        var structured=await Raw("get_node",new{nodeId=nodes[0],responseFormat="structured"});
        Assert.NotNull(structured.StructuredContent);
        Assert.Empty(structured.Content.OfType<TextContentBlock>());
        var text=await Raw("get_node",new{nodeId=nodes[0],responseFormat="text"});
        Assert.Null(text.StructuredContent);
        Assert.True(JsonElement.DeepEquals(structured.StructuredContent!.Value,JsonSerializer.Deserialize<JsonElement>(Assert.Single(text.Content.OfType<TextContentBlock>()).Text)));
        var both=await Raw("get_node",new{nodeId=nodes[0]});
        Assert.NotNull(both.StructuredContent);Assert.Single(both.Content.OfType<TextContentBlock>());
        var invalid=await Raw("get_node",new{nodeId=nodes[0],responseFormat="invalid"});
        Assert.True(invalid.IsError);
        Assert.Equal("INVALID_RESPONSE_FORMAT",invalid.StructuredContent!.Value.GetProperty("code").GetString());
        var fixture=JsonSerializer.Serialize(new{products=Enumerable.Range(0,250).Select(i=>new{id=i,name="Product "+i,description=new string('x',160)}).ToArray()});
        var datasetId=Guid.NewGuid();
        await Call("create_dataset",new{datasetId,name="Large fixture",fixtureJson=fixture});
        var overview=await Call("get_dataset_fixture",new{datasetId});
        Assert.False(overview.TryGetProperty("fixtureJson",out _));
        Assert.Equal("/products",overview.GetProperty("properties")[0].GetProperty("path").GetString());
        var rows=await Call("get_dataset_fixture",new{datasetId,path="/products",offset=10,limit=3,fields=new[]{"id","name"}});
        Assert.Equal(250,rows.GetProperty("total").GetInt32());Assert.True(rows.GetProperty("hasMore").GetBoolean());
        Assert.Equal(3,rows.GetProperty("items").GetArrayLength());
        Assert.Equal(10,rows.GetProperty("items")[0].GetProperty("id").GetInt32());
        Assert.False(rows.GetProperty("items")[0].TryGetProperty("description",out _));
        Assert.Equal(fixture,(await Call("get_dataset_fixture",new{datasetId,full=true})).GetProperty("fixtureJson").GetString());
        var noPath=await Raw("get_dataset_fixture",new{datasetId,path="/missing"});
        Assert.True(noPath.IsError);
        var inspect=await Call("simulate_preview",new{screenId=screen,events=Array.Empty<object>(),responseMode="Inspection"});
        var part=inspect.GetProperty("functionalParts").EnumerateArray().Single(p=>p.GetProperty("nodeId").GetGuid()==nodes[0]);
        Assert.True(part.TryGetProperty("availableActions",out _));Assert.False(part.TryGetProperty("actions",out _));
        Assert.False(part.TryGetProperty("runtimeAddress",out _));
        var full=await Call("simulate_preview",new{screenId=screen,events=Array.Empty<object>(),responseMode="Full"});
        var fullPart=full.GetProperty("functionalParts").EnumerateArray().Single(p=>p.GetProperty("nodeId").GetGuid()==nodes[0]);
        Assert.True(fullPart.TryGetProperty("runtimeAddress",out _));
    }
}
