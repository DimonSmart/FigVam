using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using FigVam.Server.Authentication;
using Microsoft.IdentityModel.Tokens;

using static FigVam.Server.Tests.ServerTestIdentity;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class ServerAuthenticationTests
{
    private const string Issuer = "https://identity.test";
    private const string Audience = "figvam";
    private const string LocalToken = "figvam-local-development-bearer-token";

    [Fact]
    public async Task IsolatedTestIdentityRequiresVerifiedBearerAndUsesOnlyItsSubject()
    {
        using var key = RSA.Create(2048);
        await using var server = new ServerProcess(Production(key));
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var anonymous = await client.GetAsync("/api/identity");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Bearer", anonymous.Headers.WwwAuthenticate.Single().Scheme);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        client.DefaultRequestHeaders.Add("X-Actor-Id", "attacker");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/identity?actorId=attacker")
        {
            Content = new StringContent("{\"actorId\":\"attacker\"}", System.Text.Encoding.UTF8, "application/json")
        };
        using var valid = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal("{\"id\":\"verified-user\"}", await valid.Content.ReadAsStringAsync());
        Assert.False(valid.Headers.Contains("Set-Cookie"));

        using var otherKey = RSA.Create(2048);
        string[] invalid = ["malformed", Token(otherKey), Token(key, issuer: "https://other.test"),
            Token(key, audience: "other"), Token(key, expires: DateTime.UtcNow.AddMinutes(-5)),
            Token(key, notBefore: DateTime.UtcNow.AddMinutes(5)), Token(key, subject: ""),
            Token(key, duplicateSubject: true), Token(key, unsigned: true), Token(key, noExpiration: true)];
        foreach (var token in invalid)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.GetAsync("/api/identity");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add("Cookie", $"access_token={Token(key)}");
        using var cookie = await client.GetAsync("/api/identity");
        Assert.Equal(HttpStatusCode.Unauthorized, cookie.StatusCode);
        using var queryToken = await client.GetAsync($"/api/identity?access_token={Token(key)}");
        Assert.Equal(HttpStatusCode.Unauthorized, queryToken.StatusCode);
    }

    [Fact]
    public async Task LocalModeRequiresExplicitBearerAndIgnoresClaimedActor()
    {
        await using var server = new ServerProcess(Local());
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var missing = await client.GetAsync("/api/identity");
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong");
        using var invalid = await client.GetAsync("/api/identity");
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", LocalToken);
        client.DefaultRequestHeaders.Add("X-Actor-Id", "attacker");
        using var valid = await client.GetAsync("/api/identity");
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal("{\"id\":\"local-developer\"}", await valid.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AuthenticatedPreviewSessionsHaveSeparateBoundedMutationBudget()
    {
        await using var server = new ServerProcess(Local());
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", LocalToken);
        var documentId = Guid.NewGuid();
        var ordinaryPath = $"/api/v1/documents/{documentId}/commands/add-page";
        var previewPath = $"/api/v1/documents/{documentId}/preview/sessions/{Guid.NewGuid()}/interact";
        async Task<HttpStatusCode> Post(string path)
        {
            using var body = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(path, body);
            return response.StatusCode;
        }
        // Invalid requests are sufficient to exercise the actual middleware
        // without creating documents or retaining Preview sessions.
        for (var index = 0; index < 120; index++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await Post(ordinaryPath));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Post(ordinaryPath));
        for (var index = 0; index < 121; index++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await Post(previewPath));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Post(ordinaryPath));
    }

    [Theory]
    [InlineData("Production", "http://127.0.0.1:5211", null)]
    [InlineData("Development", "http://0.0.0.0:5211", null)]
    [InlineData("Development", "http://*:5211", null)]
    [InlineData("Development", "http://example.com:5211", null)]
    [InlineData("Development", "http://127.0.0.1:5211;http://[::]:5212", null)]
    [InlineData("Development", "http://127.0.0.1:5211", "http://0.0.0.0:5212")]
    public async Task LocalModeRefusesUnsafeEnvironmentOrBindings(string environment, string urls, string? kestrel)
    {
        var configuration = Local();
        configuration["ASPNETCORE_ENVIRONMENT"] = environment;
        configuration["ASPNETCORE_URLS"] = urls;
        if (kestrel is not null) configuration["Kestrel__Endpoints__Public__Url"] = kestrel;
        await using var server = new ServerProcess(configuration);
        await server.AssertStartupFailureAsync();
    }

    [Theory]
    [InlineData("Authentication__Issuer", "")]
    [InlineData("Authentication__Issuer", "http://identity.test")]
    [InlineData("Authentication__Audience", "")]
    [InlineData("Authentication__SigningPublicKeyPem", "")]
    [InlineData("Authentication__SigningPublicKeyPem", "invalid")]
    public async Task TestIdentityRefusesIncompleteTrust(string setting, string value)
    {
        using var key = RSA.Create(2048);
        var configuration = Production(key);
        configuration[setting] = value;
        await using var server = new ServerProcess(configuration);
        await server.AssertStartupFailureAsync();
    }

    [Fact]
    public async Task DevelopmentDoesNotImplicitlyEnableLocalAuthentication()
    {
        await using var server = new ServerProcess(new() { ["ASPNETCORE_ENVIRONMENT"] = "Development" },
            isolateUserSecrets: true);
        await server.AssertStartupFailureAsync();
    }

    [Fact]
    public async Task LocalModeRequiresConfiguredToken()
    {
        var configuration = Local();
        configuration["Authentication__LocalDevelopment__Token"] = "";
        await using var server = new ServerProcess(configuration);
        await server.AssertStartupFailureAsync();
    }

    [Theory]
    [InlineData("Test")]
    [InlineData("Local")]
    [InlineData("Jwt")]
    [InlineData("Development")]
    public async Task ProductionRejectsAllNonGoogleModes(string mode)
    {
        var settings = Local();
        settings["ASPNETCORE_ENVIRONMENT"] = "Production";
        settings["Authentication__Mode"] = mode;
        await using var server = new ServerProcess(settings);
        await server.AssertStartupFailureAsync();
    }

    [Fact]
    public async Task DevelopmentSimulatesAnEqualPrivilegedAdminWithoutGoogleSignIn()
    {
        await using var server = new ServerProcess(Development(), isolateUserSecrets: true);
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();

        using var config = await client.GetAsync("/api/auth/config");
        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        var payload = await config.Content.ReadAsStringAsync();
        Assert.Contains("\"mode\":\"development\"", payload);
        Assert.Contains("testuser@gmail.com", payload);
        Assert.Contains("TestUser", payload);
        Assert.Contains("\"admin\":true", payload);

        using var anonymous = await client.GetAsync("/api/identity");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");
        using var invalid = await client.GetAsync("/api/identity");
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DocumentAuthentication.SimulatedToken);
        client.DefaultRequestHeaders.Add("X-Actor-Id", "attacker");
        using var identity = await client.GetAsync("/api/identity?actorId=attacker");
        Assert.Equal(HttpStatusCode.OK, identity.StatusCode);
        var subject = await identity.Content.ReadAsStringAsync();
        Assert.StartsWith("{\"id\":\"google:", subject);
        Assert.EndsWith("\"}", subject);

        using var users = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, users.StatusCode);
        var list = await users.Content.ReadAsStringAsync();
        Assert.Contains("testuser@gmail.com", list);
        Assert.Contains("\"isSimulated\":true", list);
        Assert.Contains("\"isAdmin\":true", list);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task DevelopmentRefusesNonDevelopmentEnvironments(string environment)
    {
        var configuration = Development();
        configuration["ASPNETCORE_ENVIRONMENT"] = environment;
        await using var server = new ServerProcess(configuration, isolateUserSecrets: true);
        await server.AssertStartupFailureAsync();
    }

    [Fact]
    public void ActorCannotBeResolvedFromUnauthenticatedClaims()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "attacker")]));
        Assert.Throws<InvalidOperationException>(() => principal.GetDocumentActor());
    }

    private static Dictionary<string, string> Local() => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Development", ["Authentication__Mode"] = "Local", ["Authentication__LocalDevelopment__Enabled"] = "true",
        ["Authentication__LocalDevelopment__Token"] = LocalToken
    };

    private static Dictionary<string, string> Development() => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Development", ["Authentication__Mode"] = "Development"
    };

}
