using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace FigVam.Server.Tests;

internal static class ServerTestIdentity
{
    private const string Issuer = "https://identity.test";
    private const string Audience = "figvam";
    internal static Dictionary<string, string> Production(RSA key) => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Testing", ["Authentication__Mode"] = "Test", ["Authentication__Issuer"] = Issuer,
        ["Authentication__Audience"] = Audience, ["Authentication__SigningPublicKeyPem"] = key.ExportSubjectPublicKeyInfoPem()
    };

    internal static string Token(RSA key, string issuer = Issuer, string audience = Audience,
        DateTime? expires = null, DateTime? notBefore = null, string subject = "verified-user",
        bool duplicateSubject = false, bool unsigned = false, bool noExpiration = false)
    {
        var claims = new List<Claim>();
        if (subject.Length > 0) claims.Add(new Claim("sub", subject));
        if (duplicateSubject) claims.Add(new Claim("sub", "another-user"));
        var jwt = new JwtSecurityToken(issuer, audience, claims,
            notBefore ?? DateTime.UtcNow.AddMinutes(-10), noExpiration ? null : expires ?? DateTime.UtcNow.AddMinutes(10),
            unsigned ? null : new SigningCredentials(new RsaSecurityKey(key), SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

}

internal sealed class ServerProcess : IAsyncDisposable
{
    private readonly Process process;
    private readonly Task output;
    private readonly Task error;
    private readonly StringBuilder log = new();
    private readonly Stopwatch lifetime = Stopwatch.StartNew();
    private readonly int port;
    private readonly bool https;
    private readonly string? isolatedUserProfile;

    public ServerProcess(Dictionary<string, string> configuration, bool isolateUserSecrets = false, bool https = false)
    {
        this.https = https;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        if (isolateUserSecrets)
        {
            isolatedUserProfile = Path.Combine(Path.GetTempPath(), "figvam-auth-profile", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(isolatedUserProfile);
            start.Environment["APPDATA"] = isolatedUserProfile;
            start.Environment["HOME"] = isolatedUserProfile;
        }
        start.Environment["Storage__Directory"] = Path.Combine(Path.GetTempPath(), "figvam-auth-tests", Guid.NewGuid().ToString("N"));
        foreach (var key in start.Environment.Keys.ToArray())
            if (key.StartsWith("Authentication__", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("ASPNETCORE_Authentication__", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("DOTNET_Authentication__", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("Kestrel__", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("McpTunnel__", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("Mcp__", StringComparison.OrdinalIgnoreCase) ||
                key is "DOTNET_ENVIRONMENT" or "ASPNETCORE_HTTP_PORTS" or "ASPNETCORE_HTTPS_PORTS")
                start.Environment.Remove(key);
        start.Environment["ASPNETCORE_URLS"] = $"{(https ? "https" : "http")}://127.0.0.1:{port}";
        foreach (var entry in configuration) start.Environment[entry.Key] = entry.Value;
        if (https && configuration.ContainsKey("Mcp__OAuth__Enabled"))
            start.Environment["Mcp__PublicEndpoint"] = $"https://127.0.0.1:{port}/mcp";
        process = Process.Start(start)!;
        output = CaptureAsync(process.StandardOutput, "stdout");
        error = CaptureAsync(process.StandardError, "stderr");
    }

    public HttpClient CreateClient(TimeSpan? timeout = null) => new(new DiagnosticHandler(this))
    {
        // Allow cold endpoint activation and SQLite's 30-second busy timeout on slow CI runners.
        // This is a test deadline, not a production latency requirement. Explicit overrides still apply.
        BaseAddress = new Uri($"{(https ? "https" : "http")}://127.0.0.1:{port}"), Timeout = timeout ?? TimeSpan.FromSeconds(60)
    };

    public async Task WaitUntilReadyAsync(TimeSpan? timeout = null)
    {
        // Readiness probes use their own short timeout and the existing overall startup deadline.
        using var client = CreateClient(TimeSpan.FromSeconds(3));
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(45));
        try
        {
            while (true)
            {
                if (process.HasExited)
                {
                    await Task.WhenAll(output, error);
                    Assert.Fail("Server exited before readiness. " + Diagnostics());
                }
                try
                {
                    using var response = await client.GetAsync("/health", deadline.Token);
                    if (response.StatusCode == HttpStatusCode.OK) return;
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!deadline.IsCancellationRequested) { }
                await Task.Delay(100, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            Assert.Fail("Server readiness timed out. " + Diagnostics());
        }
    }

    public async Task AssertStartupFailureAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { Assert.Fail("Server did not reject startup. " + Diagnostics()); }
        await Task.WhenAll(output, error);
        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("Authentication configuration is invalid", Diagnostics());
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited) process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync();
        await output;
        await error;
        process.Dispose();
        if (isolatedUserProfile is not null) Directory.Delete(isolatedUserProfile, recursive: true);
    }

    private async Task CaptureAsync(StreamReader reader, string stream)
    {
        while (await reader.ReadLineAsync() is { } line)
            lock (log) log.AppendLine($"[{lifetime.Elapsed}] {stream}: {line}");
    }

    internal bool LogContains(string value)
    {
        lock (log) return log.ToString().Contains(value, StringComparison.Ordinal);
    }

    private string Diagnostics()
    {
        lock (log)
            return $"PID={process.Id}, port={port}, elapsed={lifetime.Elapsed}, " +
                $"exit={(process.HasExited ? process.ExitCode.ToString() : "running")}{Environment.NewLine}{log}";
    }

    private sealed class DiagnosticHandler(ServerProcess server) : DelegatingHandler(new HttpClientHandler { ServerCertificateCustomValidationCallback = server.https ? HttpClientHandler.DangerousAcceptAnyServerCertificateValidator : null })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var elapsed = Stopwatch.StartNew();
            try { return await base.SendAsync(request, cancellationToken); }
            catch (OperationCanceledException exception)
            {
                // Keep cancellation semantics so the readiness polling deadline remains effective.
                throw new OperationCanceledException($"{request.Method} {request.RequestUri} canceled after {elapsed.Elapsed}. {server.Diagnostics()}", exception, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                throw new HttpRequestException($"{request.Method} {request.RequestUri} failed after {elapsed.Elapsed}. {server.Diagnostics()}", exception);
            }
        }
    }
}

