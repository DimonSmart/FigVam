using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Json.Schema;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpCompactToolCatalogTests
{
    [Fact]
    public async Task RecursiveSchemasAreCompactOnListAndExactOnDemand()
    {
        using var key = RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-compact-tools-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents",new{documentId=doc,name="Schema"})).EnsureSuccessStatusCode();
        var grant=await (await user.GrantDocumentAsync(doc)).Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp=await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint=new Uri(grant.GetProperty("endpoint").GetString()!),TransportMode=HttpTransportMode.StreamableHttp,
            AdditionalHeaders=new Dictionary<string,string>{["Authorization"]="Bearer "+grant.GetProperty("token").GetString()}
        }));
        async Task<JsonElement> Call(string name, object? args = null, bool error = false)
        {
            var values=JsonSerializer.SerializeToElement(args??new{}).EnumerateObject().ToDictionary(p=>p.Name,p=>(object?)p.Value);
            var result=await mcp.CallToolAsync(name,values);
            Assert.Equal(error,result.IsError==true);
            return result.StructuredContent!.Value;
        }
        var tools=await mcp.ListToolsAsync();
        Assert.Contains(tools,t=>t.Name=="get_tool_schema");
        // A byte budget is deterministic and does not add a tokenizer dependency to the server.
        var catalogBytes=JsonSerializer.SerializeToUtf8Bytes(tools.Select(t=>t.ProtocolTool)).Length;
        // Six versioned library tools measured 155097 bytes before shortening their descriptions;
        // allow a 160 KiB total catalog while retaining the unchanged 20 KiB core limit.
        Assert.True(catalogBytes<160*1024,"Catalogue bytes: "+catalogBytes);
        var coreNames = new[] { "list_documents", "create_document", "get_document", "list_screens", "get_screen_tree", "get_node",
            "list_node_types", "get_node_schema", "list_commands", "get_command_schema", "execute_batch", "create_page", "create_screen",
            "create_node", "set_node_properties", "move_node", "delete_node", "render_screen" };
        var core = tools.Where(t=>coreNames.Contains(t.Name)).ToArray();
        Assert.Equal(coreNames.Length, core.Length);
        var coreBytes=JsonSerializer.SerializeToUtf8Bytes(core.Select(t=>t.ProtocolTool)).Length;
        Assert.True(coreBytes<=20*1024,"Core catalogue bytes: "+coreBytes);
        var published=tools.Single(t=>t.Name=="create_scenario").JsonSchema;
        var compact=(await Call("get_tool_schema",new{name="create_scenario"})).GetProperty("inputSchema");
        var exact=(await Call("get_tool_schema",new{name="create_scenario",full=true})).GetProperty("inputSchema");
        Assert.True(JsonElement.DeepEquals(published,compact));
        Assert.True(Encoding.UTF8.GetByteCount(compact.GetRawText())<7000);
        Assert.True(Encoding.UTF8.GetByteCount(exact.GetRawText())>30000);
        Assert.True(JsonElement.DeepEquals(exact,(await Call("get_command_schema",new{command="create_scenario",section="input",detail="full"})).GetProperty("standaloneInputSchema")));
        Assert.True(JsonElement.DeepEquals(compact,(await Call("get_command_schema",new{command="create_scenario",section="input"})).GetProperty("standaloneInputSchema")));
        var summary=await Call("get_behavior_schema");
        Assert.False(summary.TryGetProperty("actionSchema",out _));
        Assert.Contains(summary.GetProperty("actionKinds").EnumerateArray(),k=>k.GetString()=="navigate");
        var action=(await Call("get_behavior_schema",new{section="actions",kind="navigate",detail="full"})).GetProperty("schema");
        var screenId=Guid.NewGuid();
        var example=JsonSerializer.SerializeToNode(new{type="navigate",screenId});
        Assert.True(JsonSchema.Build(action).EvaluateNode(example!).IsValid);
        Assert.False(JsonSchema.Build(action).EvaluateNode(JsonSerializer.SerializeToNode(new{type="navigate"})!).IsValid);
        var choices=(await Call("get_behavior_schema",new{section="actions"})).GetProperty("actionSchema");
        Assert.True(Encoding.UTF8.GetByteCount(choices.GetRawText())<5000);
        await Call("get_behavior_schema",new{section="actions",kind="unrecognized"},true);
        var page=(await Call("create_page")).GetProperty("pageId").GetGuid();
        var source=(await Call("create_screen",new{pageId=page,width=320,height=240})).GetProperty("screenId").GetGuid();
        var target=(await Call("create_screen",new{pageId=page,width=320,height=240})).GetProperty("screenId").GetGuid();
        var node=(await Call("create_node",new{parentId=source,kind="Button"})).GetProperty("nodeId").GetGuid();
        await Call("create_scenario",new{screenId=source,nodeId=node,@event="Click",actions=new[]{new{type="navigate",screenId=target}}});
        var preview=await Call("simulate_preview",new{screenId=source,events=Array.Empty<object>()});
        var next=await Call("simulate_preview",new{sessionId=preview.GetProperty("sessionId").GetGuid(),sessionVersion=preview.GetProperty("sessionVersion").GetInt64(),operationId=Guid.NewGuid(),events=new[]{new{nodeId=node,@event="Click"}},responseMode="Changes"});
        Assert.Equal(target,next.GetProperty("activeScreenId").GetGuid());
    }
}
