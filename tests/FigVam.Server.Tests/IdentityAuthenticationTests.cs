using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class IdentityAuthenticationTests
{
    private static Dictionary<string, string> Configuration(bool passwordEnabled = true, bool googleEnabled = false) => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Development",
        ["Authentication__Mode"] = "Google",
        ["Authentication__GoogleEnabled"] = googleEnabled.ToString(),
        ["Authentication__PasswordEnabled"] = passwordEnabled.ToString(),
        ["Authentication__DevelopmentUser__Enabled"] = "true",
        ["Authentication__DevelopmentUser__UserName"] = "test user",
        ["Authentication__DevelopmentUser__Email"] = "test@example.invalid",
        ["Authentication__DevelopmentUser__Password"] = "TestPassword123!"
    };

    [Theory]
    [InlineData("127.0.0.1", "https")]
    [InlineData("192.0.2.1", "http")]
    public async Task GoogleLoginUsesForwardedSchemeOnlyFromConfiguredProxy(string proxy, string expectedScheme)
    {
        var settings = Configuration(googleEnabled: true);
        settings["Authentication__Google__ClientId"] = "test-client";
        settings["Authentication__Google__ClientSecret"] = "test-secret";
        settings["ReverseProxy__KnownProxy"] = proxy;
        await using var server = new ServerProcess(settings, isolateUserSecrets: true);
        await server.WaitUntilReadyAsync();
        using var root = server.CreateClient();
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = root.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/login");
        request.Headers.Host = "figvam.example.invalid";
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-For", "198.51.100.10");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var redirect = new Uri(QueryHelpers.ParseQuery(response.Headers.Location!.Query)["redirect_uri"].ToString());
        Assert.Equal(expectedScheme, redirect.Scheme);
        Assert.Equal("figvam.example.invalid", redirect.Host);
        Assert.Equal("/signin-google", redirect.AbsolutePath);
    }

    [Fact]
    public async Task PasswordLoginRequiresCsrfAndAcceptsDevelopmentSeed()
    {
        await using var server = new ServerProcess(Configuration());
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var session = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var csrf = (await session.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("csrfToken").GetString();
        Assert.False(string.IsNullOrEmpty(csrf));
        var credentials = new { userName = "test user", password = "TestPassword123!" };
        using var unprotected = await client.PostAsJsonAsync("/api/auth/password-login", credentials);
        Assert.Equal(HttpStatusCode.BadRequest, unprotected.StatusCode);
        var cookie = session.Headers.GetValues("Set-Cookie").Select(x => x.Split(';')[0]);
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookie));
        using var invalidRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password-login")
        {
            Content = JsonContent.Create(credentials)
        };
        invalidRequest.Headers.Add("X-CSRF-TOKEN", "invalid");
        using var invalid = await client.SendAsync(invalidRequest);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password-login")
        {
            Content = JsonContent.Create(credentials)
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DeveloperAuthenticationPrefillsSeededCredentialsAndUsesPasswordLogin()
    {
        var settings = Configuration();
        settings["Authentication__DeveloperAuthentication"] = "true";
        await using var server = new ServerProcess(settings);
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();

        using var config = await client.GetAsync("/api/auth/config");
        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        var authConfig = await config.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.True(authConfig.GetProperty("developerAuthentication").GetBoolean());
        Assert.False(authConfig.GetProperty("googleEnabled").GetBoolean());
        Assert.Equal("test user", authConfig.GetProperty("developerUserName").GetString());
        Assert.Equal("TestPassword123!", authConfig.GetProperty("developerUserPassword").GetString());

        using var session = await client.GetAsync("/api/auth/session");
        var csrf = (await session.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("csrfToken").GetString();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password-login")
        {
            Content = JsonContent.Create(new { userName = "test user", password = "TestPassword123!" })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        using var login = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task DeveloperAuthenticationFalseHidesSeededCredentials()
    {
        var settings = Configuration();
        settings["Authentication__DeveloperAuthentication"] = "false";
        await using var server = new ServerProcess(settings);
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var config = await client.GetAsync("/api/auth/config");
        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        var authConfig = await config.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.False(authConfig.GetProperty("developerAuthentication").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, authConfig.GetProperty("developerUserName").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, authConfig.GetProperty("developerUserPassword").ValueKind);
    }

    [Fact]
    public async Task FailedPasswordAttemptsEventuallyLockOutDevelopmentUser()
    {
        await using var server = new ServerProcess(Configuration());
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var session = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var csrf = (await session.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("csrfToken").GetString();
        Assert.False(string.IsNullOrEmpty(csrf));
        var cookies = session.Headers.GetValues("Set-Cookie").Select(x => x.Split(';')[0]);
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));

        async Task<HttpStatusCode> SignIn(string password)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password-login")
            {
                Content = JsonContent.Create(new { userName = "test user", password })
            };
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, await SignIn("wrong-password"));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignIn("TestPassword123!"));
        using var state = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        Assert.False((await state.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("authenticated").GetBoolean());
    }

    [Fact]
    public async Task AnonymousConfirmationResendRejectsMissingAndInvalidCsrf()
    {
        await using var server = new ServerProcess(Configuration());
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var session = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var csrf = (await session.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("csrfToken").GetString();
        Assert.False(string.IsNullOrEmpty(csrf));
        var cookies = session.Headers.GetValues("Set-Cookie").Select(x => x.Split(';')[0]);
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));

        var data = new { email = "unknown@example.invalid" };
        using var missing = await client.PostAsJsonAsync("/api/auth/resend-confirmation", data);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var invalidRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/resend-confirmation")
        {
            Content = JsonContent.Create(data)
        };
        invalidRequest.Headers.Add("X-CSRF-TOKEN", "invalid");
        using var invalid = await client.SendAsync(invalidRequest);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var validRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/resend-confirmation")
        {
            Content = JsonContent.Create(data)
        };
        validRequest.Headers.Add("X-CSRF-TOKEN", csrf);
        using var valid = await client.SendAsync(validRequest);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var response = await valid.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.True(response.GetProperty("requested").GetBoolean());
        Assert.False(response.TryGetProperty("token", out _));
    }

    [Fact]
    public async Task InvalidEmailConfirmationLinksCannotConfirmAnAccount()
    {
        await using var server = new ServerProcess(Configuration());
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var unknown = await client.GetAsync("/api/auth/confirm-email?userId=missing&token=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using var invalidChange = await client.GetAsync(
            "/api/auth/confirm-email-change?userId=missing&email=other%40example.invalid&token=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidChange.StatusCode);
    }

    [Fact]
    public void ConfirmationResendThrottleAllowsOneRequestPerAccountPerCooldown()
    {
        var throttle = new FigVam.Server.Authentication.EmailConfirmationResendThrottle();
        Assert.True(throttle.TryAcquire("user-1"));
        Assert.False(throttle.TryAcquire("user-1"));
        Assert.True(throttle.TryAcquire("user-2"));
    }

    [Fact]
    public async Task BothLoginMethodsDisabledRefusesStartup()
    {
        var settings = Configuration(passwordEnabled: false);
        settings["Authentication__DevelopmentUser__Enabled"] = "false";
        await using var server = new ServerProcess(settings);
        await server.AssertStartupFailureAsync();
    }

    [Fact]
    public async Task PasswordLoginCanBeDisabledIndependently()
    {
        var settings = Configuration(passwordEnabled: false, googleEnabled: true);
        settings["Authentication__Google__ClientId"] = "test-client";
        settings["Authentication__Google__ClientSecret"] = "test-secret";
        settings["Authentication__DevelopmentUser__Enabled"] = "false";
        await using var server = new ServerProcess(settings);
        await server.WaitUntilReadyAsync();
        using var client = server.CreateClient();
        using var config = await client.GetAsync("/api/auth/config");
        var json = await config.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.True(json.GetProperty("googleEnabled").GetBoolean());
        Assert.False(json.GetProperty("passwordEnabled").GetBoolean());
        using var session = await client.GetAsync("/api/auth/session");
        var csrf = (await session.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("csrfToken").GetString();
        var cookie = session.Headers.GetValues("Set-Cookie").Select(x => x.Split(';')[0]);
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookie));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password-login")
        {
            Content = JsonContent.Create(new { userName = "missing", password = "wrong" })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        using var login = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);
    }
}
