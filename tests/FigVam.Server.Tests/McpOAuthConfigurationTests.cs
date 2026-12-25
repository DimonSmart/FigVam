using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FigVam.Server.Mcp;
using Microsoft.Extensions.Configuration;

namespace FigVam.Server.Tests;

public sealed class McpOAuthConfigurationTests
{
    [Fact]
    public void StorageCertificatesSurviveReloadAndAreSeparate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "figvam-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["UseStorageCertificates"] = "true"
            }).Build();
            using var signing = McpOAuthCertificates.Load(config, directory, "Signing");
            using var encryption = McpOAuthCertificates.Load(config, directory, "Encryption");
            using var reloaded = McpOAuthCertificates.Load(config, directory, "Signing");
            Assert.True(signing.HasPrivateKey);
            Assert.True(encryption.HasPrivateKey);
            Assert.NotEqual(signing.Thumbprint, encryption.Thumbprint);
            Assert.Equal(signing.Thumbprint, reloaded.Thumbprint);
            var path = Path.Combine(directory, ".mcp-oauth-keys", "signing.pfx");
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            File.WriteAllText(path, "corrupt");
            Assert.ThrowsAny<CryptographicException>(() => McpOAuthCertificates.Load(config, directory, "Signing"));
            Assert.Equal("corrupt", File.ReadAllText(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("client_id", "\"https://attacker.example/client.json\"", false)]
    [InlineData("redirect_uris", "[\"https://attacker.example/callback\"]", false)]
    [InlineData("token_endpoint_auth_methods_supported", "[\"private_key_jwt\"]", false)]
    [InlineData("grant_types", "[\"authorization_code\"]", false)]
    [InlineData("response_types", "[\"token\"]", false)]
    public void ValidatesOnlyExpectedMetadata(string? field, string? value, bool expected)
    {
        var metadata = JsonNode.Parse("""
            {
              "client_id": "https://chatgpt.com/oauth/client.json",
              "redirect_uris": ["https://chatgpt.com/connector_platform_oauth_redirect"],
              "token_endpoint_auth_method": "private_key_jwt",
              "token_endpoint_auth_methods_supported": ["none", "private_key_jwt"],
              "grant_types": ["authorization_code", "refresh_token"],
              "response_types": ["code"]
            }
            """)!.AsObject();
        if (field is not null) metadata[field] = JsonNode.Parse(value!);
        Assert.Equal(expected, McpChatGptClient.IsValid(JsonSerializer.SerializeToElement(metadata)));
    }
}
