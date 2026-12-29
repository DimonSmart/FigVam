using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol.Client;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

public sealed class RichTextTests
{
    [Fact]
    public void TextHasOneTypedContentValueAndCompactMcpInput()
    {
        var profile = new VisualNodeProfile();
        var input = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""
            {"text":[{"text":"Total "},{"text":"€29","bold":true,"fontSize":24,"color":"#007700"}]}
            """)!;
        var value = Assert.IsType<NodeRichTextValue>(McpPropertyAdapter.ConvertProperties(profile,"Text",input)["text"]);
        Assert.Equal("Total €29",value.PlainText);
        var roundTrip=JsonSerializer.Deserialize<NodePropertyValue>(JsonSerializer.Serialize<NodePropertyValue>(value,DocumentJsonFormat.CreateOptions()),DocumentJsonFormat.CreateOptions());
        Assert.True(DocumentStructuralEquality.Equal(value,roundTrip));
        Assert.Null(NodePropertyValidator.Validate(profile,"Text","text",value));
        Assert.NotNull(NodePropertyValidator.Validate(profile,"Button","text",value));
        Assert.NotNull(NodePropertyValidator.Validate(profile,"Text","text",new NodeRichTextValue([new("bad",FontSize:0)])));
        Assert.IsType<NodeStringValue>(McpPropertyAdapter.ConvertProperties(profile,"Text",JsonSerializer.Deserialize<Dictionary<string,JsonElement>>("""{"text":"plain"}""")!)["text"]);
    }
}

[Collection(ProcessTestCollection.Name)]
public sealed class McpRichTextTests
{
    [Fact]
    public async Task SetRichTextAndReadBackOnRealMcpServer()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var config = ServerTestIdentity.Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-rich-" + Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var user = server.CreateClient();
        user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner"));
        var doc = Guid.NewGuid();
        (await user.PostAsJsonAsync("/api/v1/documents", new { documentId = doc, name = "Rich text" })).EnsureSuccessStatusCode();
        using var grant = await user.GrantDocumentAsync(doc);
        grant.EnsureSuccessStatusCode();
        var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString() }
        }));
        async Task<JsonElement> Call(string name, object args)
        {
            var values = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await mcp.CallToolAsync(name, values);
            Assert.False(result.IsError == true, name + ": " + result.StructuredContent?.GetRawText());
            return result.StructuredContent!.Value;
        }
        var page = (await Call("create_page", new { name = "Main" })).GetProperty("pageId").GetGuid();
        var screen = (await Call("create_screen", new { pageId = page, width = 400, height = 800 })).GetProperty("screenId").GetGuid();
        var node = (await Call("create_node",new {parentId=screen,kind="Text"})).GetProperty("nodeId").GetGuid();
        await Call("set_design_intent",new {targetId=node,userIntent="A readable price"});
        var runs = new object[]{new {text="Total "},new {text="€29",bold=true,fontSize=24,color="#007700"}};
        await Call("set_node_properties",new {nodeId=node,properties=new {text=runs}});
        var result=await Call("get_node",new {nodeId=node,fields="properties"});
        var text=result.GetProperty("items")[0].GetProperty("properties").GetProperty("text");
        Assert.Equal("richText",text.GetProperty("type").GetString());
        Assert.Equal(2,text.GetProperty("runs").GetArrayLength());
        await Call("set_node_properties",new {nodeId=node,properties=new {text="Plain"}});
        var updated=await Call("get_node",new {nodeId=node,fields="properties"});
        Assert.Equal("Plain",updated.GetProperty("items")[0].GetProperty("properties").GetProperty("text").GetProperty("value").GetString());
        var intent=await Call("get_node",new {nodeId=node,fields="intent"});
        Assert.Equal("A readable price",intent.GetProperty("items")[0].GetProperty("intent").GetProperty("userIntent").GetString());
    }
}
