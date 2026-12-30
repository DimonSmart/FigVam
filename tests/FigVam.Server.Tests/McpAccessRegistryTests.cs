using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

public sealed class McpAccessRegistryTests
{
    [Fact]
    public async Task GrantsAreAccountScopedPersistentAndIndependentlyRevocable()
    {
        var path = Path.Combine(Path.GetTempPath(), "mcp-account-" + Guid.NewGuid().ToString("N"), "mcp.sqlite");
        var registry = new McpAccessRegistry(path);
        var doc = Guid.NewGuid();
        Assert.Null(await registry.IssueTokenAsync("alice", "First", default));
        await registry.SetEnabledAsync("alice", true, default);
        await registry.SetEnabledAsync("bob", true, default);
        using (await registry.LockAccountAsync("alice", default)) Assert.True(registry.SetDocuments("alice", [doc]));
        var first = (await registry.IssueTokenAsync("alice", "First", default))!;
        var second = (await registry.IssueTokenAsync("alice", "Second", default))!;
        var bob = (await registry.IssueTokenAsync("bob", "Bob", default))!;
        var oauth = (await registry.IssueOAuthAsync("alice", "ChatGPT", default))!;
        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal("alice", registry.Resolve(first.Token)!.UserId);
        Assert.Equal("bob", registry.Resolve(bob.Token)!.UserId);
        Assert.Null(registry.ResolveOAuth("bob", oauth.Id));
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream))
            Assert.DoesNotContain(first.Token, reader.ReadToEnd());
        registry = new McpAccessRegistry(path);
        Assert.Equal(new[]{doc}, registry.Documents("alice"));
        Assert.NotNull(registry.Resolve(first.Token));
        Assert.NotNull(registry.ResolveOAuth("alice", oauth.Id));
        await registry.RevokeConnectionAsync("bob", first.Connection.Id, default);
        Assert.NotNull(registry.Resolve(first.Token));
        await registry.RevokeConnectionAsync("alice", first.Connection.Id, default);
        Assert.Null(registry.Resolve(first.Token));
        Assert.NotNull(registry.Resolve(second.Token));
        await registry.SetEnabledAsync("alice", false, default);
        await registry.SetEnabledAsync("alice", true, default);
        Assert.Null(registry.Resolve(second.Token));
        Assert.Null(registry.ResolveOAuth("alice", oauth.Id));
        Assert.Equal(new[]{doc}, registry.Documents("alice"));
        Assert.NotNull(registry.Resolve(bob.Token));
        Assert.Null(new McpAccessRegistry(path).Resolve(first.Token));
    }

    [Fact]
    public async Task DocumentScopeAndConnectionScopeAreIndependent()
    {
        var registry = new McpAccessRegistry();
        await registry.SetEnabledAsync("alice", true, default);
        var one = Guid.NewGuid(); var two = Guid.NewGuid();
        using (await registry.LockAccountAsync("alice", default)) Assert.True(registry.SetDocuments("alice", [one, two]));
        var token = (await registry.IssueTokenAsync("alice", "Client", default))!;
        var connection = registry.Resolve(token.Token)!;
        McpDocumentGrant first, second;
        using (await registry.EnterAsync(connection, default))
        {
            first = connection.ForDocument(one); second = connection.ForDocument(two);
            Assert.NotEqual(first.PreviewScope, second.PreviewScope);
            Assert.Same(first, connection.ForDocument(one));
        }
        await registry.RevokeAsync(one, "alice", default);
        Assert.True(first.CaptureRevoked.IsCancellationRequested);
        Assert.False(second.CaptureRevoked.IsCancellationRequested);
        Assert.Equal(new[]{two}, registry.Documents("alice"));
        Assert.NotNull(registry.Resolve(token.Token));
        using (await registry.LockAccountAsync("alice", default))
        {
            Assert.True(registry.SetDocuments("alice", [one, two]));
            Assert.NotSame(first, connection.ForDocument(one));
            Assert.False(registry.SetDocuments("alice", Enumerable.Range(0, 9).Select(_ => Guid.NewGuid()).ToArray()));
        }
        await registry.RevokeConnectionAsync("alice", token.Connection.Id, default);
        Assert.True(second.CaptureRevoked.IsCancellationRequested);
    }

    [Fact]
    public async Task DocumentLimitsPersistInheritAndAllowRemovingOverLimitSelections()
    {
        var path = Path.Combine(Path.GetTempPath(), "mcp-limits-" + Guid.NewGuid().ToString("N"), "mcp.sqlite");
        var registry = new McpAccessRegistry(path);
        Assert.Equal(8, registry.DocumentLimits("alice").Effective);
        Assert.Null(registry.DocumentLimits("alice").Override);
        var docs = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        using (await registry.LockAccountAsync("alice", default))
            Assert.True(registry.SetDocuments("alice", docs));
        await registry.SetDocumentLimitOverrideAsync("bob", 5, default);
        registry.SetDefaultDocumentLimit(2);
        Assert.Equal(2, registry.DocumentLimits("alice").Effective);
        Assert.Equal(5, registry.DocumentLimits("bob").Effective);
        Assert.Equal(2, registry.DocumentLimits("new-user").Effective);
        registry = new McpAccessRegistry(path);
        Assert.Equal(2, registry.DefaultDocumentLimit);
        Assert.Equal((5, 5, 0), (registry.DocumentLimits("bob").Override!.Value, registry.DocumentLimits("bob").Effective, registry.DocumentLimits("bob").Selected));
        Assert.Equal(docs, registry.Documents("alice"));
        using (await registry.LockAccountAsync("alice", default))
        {
            Assert.False(registry.CanAddDocument("alice", Guid.NewGuid()));
            Assert.False(registry.SetDocuments("alice", [docs[0], docs[1], Guid.NewGuid()]));
            Assert.True(registry.SetDocuments("alice", [docs[0], docs[1]]));
            Assert.False(registry.AddDocument("alice", Guid.NewGuid()));
            Assert.True(registry.SetDocuments("alice", [docs[0]]));
            Assert.True(registry.AddDocument("alice", Guid.NewGuid()));
        }
        await registry.SetDocumentLimitOverrideAsync("bob", null, default);
        registry = new McpAccessRegistry(path);
        Assert.Null(registry.DocumentLimits("bob").Override);
        Assert.Equal(2, registry.DocumentLimits("bob").Effective);
        registry.SetDefaultDocumentLimit(0);
        Assert.False(registry.CanAddDocument("new-user", Guid.NewGuid()));
        await registry.RevokeAsync(docs[0], "alice", default);
        Assert.DoesNotContain(docs[0], registry.Documents("alice"));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.SetDefaultDocumentLimit(-1));
    }

    [Fact]
    public async Task RevocationWaitsForAdmittedOperations()
    {
        var registry = new McpAccessRegistry();
        await registry.SetEnabledAsync("alice", true, default);
        var token = (await registry.IssueTokenAsync("alice", "Client", default))!;
        var grant = registry.Resolve(token.Token)!;
        using var lease = await registry.EnterAsync(grant, default);
        Assert.NotNull(lease);
        var revoke = registry.RevokeConnectionAsync("alice", token.Connection.Id, default);
        Assert.False(revoke.IsCompleted);
        lease!.Dispose();
        await revoke;
        Assert.Null(await registry.EnterAsync(grant, default));
    }

    [Fact]
    public async Task TunnelUsesSameAccountPermissionsButCannotBeTakenByAnotherUser()
    {
        var registry = new McpAccessRegistry();
        await registry.SetEnabledAsync("alice", true, default);
        await registry.SetEnabledAsync("bob", true, default);
        Assert.True(await registry.ConnectTunnelAsync("alice", default));
        Assert.False(await registry.ConnectTunnelAsync("bob", default));
        Assert.Equal("alice", registry.GetTunnelGrant()!.UserId);
        await registry.SetEnabledAsync("alice", false, default);
        Assert.Null(registry.GetTunnelGrant());
        Assert.True(await registry.ConnectTunnelAsync("bob", default));
        Assert.Null(new McpAccessRegistry().GetTunnelGrant());
    }
}
