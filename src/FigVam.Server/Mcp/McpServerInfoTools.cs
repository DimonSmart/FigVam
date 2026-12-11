using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpServerInfoTools
{
    // Bump for incompatible MCP wire contract changes. The build ID identifies
    // the actual loaded assembly even when the compatibility version is unchanged.
    internal const string ContractVersion = "1";
    private static readonly JsonElement Info = ReadBuildIdentity();

    [McpServerTool(Name = "get_server_info", ReadOnly = true),
     Description("Identify the running FigVam server assembly and MCP compatibility version. Call before regression testing. Git commit and optional build timestamp are embedded at build time, never read from the current checkout.")]
    public CallToolResult GetServerInfo() => new()
    {
        StructuredContent = Info,
        Content = [new TextContentBlock { Text = Info.GetRawText() }]
    };

    private static JsonElement ReadBuildIdentity()
    {
        var assembly = typeof(McpServerInfoTools).Assembly;
        string? Metadata(string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value;
        var commit = Metadata("FigVamGitCommit");
        if (commit is not { Length: 40 or 64 } || !commit.All(Uri.IsHexDigit))
            commit = null;
        var timestamp = DateTimeOffset.TryParse(Metadata("FigVamBuildTimestamp"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed.ToUniversalTime().ToString("O") : null;
        using var process = Process.GetCurrentProcess();
        return JsonSerializer.SerializeToElement(new
        {
            applicationVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString(),
            gitCommit = commit,
            buildTimestamp = timestamp,
            mcpContractVersion = ContractVersion,
            buildId = assembly.ManifestModule.ModuleVersionId,
            processStartedAtUtc = process.StartTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
        });
    }
}
