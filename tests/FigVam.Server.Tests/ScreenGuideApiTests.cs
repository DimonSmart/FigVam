using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class ScreenGuideApiTests
{
    [Fact]
    public async Task ViewerReadsButCannotEditSharedGuides()
    {
        using var key = RSA.Create(2048);
        var config = Production(key);
        config["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-guides-api", Guid.NewGuid().ToString("N"));
        await using var server = new ServerProcess(config); await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        void Actor(string actor) => client.DefaultRequestHeaders.Authorization = new("Bearer", Token(key, subject: actor));
        Actor("owner");
        var doc = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid(); var guide = Guid.NewGuid();
        var root = $"/api/v1/documents/{doc}";
        Assert.Equal(201, (int)(await client.PostAsJsonAsync("/api/v1/documents", new { documentId = doc })).StatusCode);
        Assert.Equal(200, (int)(await client.PutAsJsonAsync(root + "/members", new { memberId = "viewer", role = "Viewer" })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-page", new { commandId = Guid.NewGuid(), pageId = page })).StatusCode);
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/add-screen", new { commandId = Guid.NewGuid(), pageId = page, screenId = screen, dimensions = new { width = 100, height = 200 } })).StatusCode);
        var command = new { commandId = Guid.NewGuid(), screenId = screen, expectedRevision = 2, action = "create", guides = new[] { new { id = guide, axis = "x", position = 25 } } };
        Actor("viewer");
        Assert.Equal(403, (int)(await client.PostAsJsonAsync(root + "/commands/edit-screen-guides", command)).StatusCode);
        Actor("owner");
        Assert.Equal(200, (int)(await client.PostAsJsonAsync(root + "/commands/edit-screen-guides", command with { commandId = Guid.NewGuid() })).StatusCode);
        Actor("viewer");
        using var read = JsonDocument.Parse(await client.GetStringAsync(root + $"/screens/{screen}?fields=guides"));
        var item = read.RootElement.GetProperty("items")[0].GetProperty("guides")[0];
        Assert.Equal(guide, item.GetProperty("id").GetGuid());
        Assert.Equal("x", item.GetProperty("axis").GetString());
        Assert.Equal(25, item.GetProperty("position").GetDouble());
        using var old = JsonDocument.Parse(await client.GetStringAsync(root + $"/screens/{screen}?fields=guides&revision=2"));
        Assert.Equal(0, old.RootElement.GetProperty("items")[0].GetProperty("guides").GetArrayLength());
    }
}
