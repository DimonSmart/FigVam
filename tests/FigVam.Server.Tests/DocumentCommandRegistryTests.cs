using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

public sealed class DocumentCommandRegistryTests
{
    private static ServiceProvider CreateMcpServices()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.AddDocumentMcp();
        return builder.Services.BuildServiceProvider();
    }

    [Fact]
    public void RegistryCoversTheTypedCommandContractWithoutDuplicates()
    {
        var descriptors = DocumentCommandRegistry.Descriptors;
        Assert.Equal(descriptors.Count, descriptors.Select(d => d.Id).Distinct().Count());
        Assert.Equal(descriptors.Count, descriptors.Select(d => d.CommandType).Distinct().Count());
        var commandTypes = typeof(IDocumentCommand).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IDocumentCommand).IsAssignableFrom(t)).ToHashSet();
        Assert.True(commandTypes.SetEquals(descriptors.Select(d => d.CommandType)));
        var entry = Assert.Single(typeof(IDocumentCommandHandler).GetMethods());
        Assert.True(entry.IsGenericMethodDefinition);
        Assert.Equal(typeof(IDocumentCommand), Assert.Single(entry.GetGenericArguments()[0].GetGenericParameterConstraints()));
        Assert.All(descriptors, d => Assert.Equal(typeof(CommandResult), d.ResultType));
        Assert.All(new[] { typeof(UploadDocumentAssetCommand), typeof(DeleteDocumentCommand), typeof(SaveDocumentCommand),
            typeof(RestoreDocumentVersionCommand), typeof(UndoDocumentCommand), typeof(RedoDocumentCommand) },
            type => Assert.Equal(DocumentCommandChannel.Single, descriptors.Single(d => d.CommandType == type).Channels));
        Assert.Equal(CommandAuthorizationPolicy.Owner, descriptors.Single(d => d.CommandType == typeof(DeleteDocumentCommand)).Authorization);
        Assert.DoesNotContain(typeof(DocumentBatchScope).GetInterfaces(), t => t == typeof(IDocumentCommandJournal));
        Assert.DoesNotContain(typeof(DocumentBatchScope).GetInterfaces(), t => t == typeof(IDocumentCommandResultReader));
    }

    [Fact]
    public void DiscoveryCoversExecutableBindings()
    {
        using var services = CreateMcpServices();
        var tools = new McpBatchTools(null!, null!, null!, services.GetRequiredService<McpToolCatalog>());
        var discovered = tools.ListCommands(limit: 100, mutationsOnly: true).StructuredContent!.Value.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("supportsBatch").GetBoolean())
            .Select(item => item.GetProperty("name").GetString()).ToArray();
        Assert.Equal(discovered.OrderBy(x => x), McpBatchTools.SupportedCommands.OrderBy(x => x));
        foreach (var command in McpBatchTools.SupportedCommands)
        {
            var result = tools.GetCommandSchema(command);
            Assert.False(result.IsError == true);
            var schema = result.StructuredContent!.Value.GetProperty("batchInputSchema");
            Assert.False(schema.GetProperty("properties").TryGetProperty("commandId", out _));
            Assert.False(schema.GetProperty("properties").TryGetProperty("expectedRevision", out _));
        }
    }

    [Fact]
    public void StandaloneDiscoveryMatchesEveryPublishedMutationSignature()
    {
        using var services = CreateMcpServices();
        var tools = new McpBatchTools(null!, null!, null!, services.GetRequiredService<McpToolCatalog>());
        var methods = new[] { typeof(McpWriteTools), typeof(McpGroupTools), typeof(McpPathTools), typeof(McpAssetTools), typeof(McpAuthoringTools) }
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            .Select(m => (Method: m, Tool: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(item => item.Tool is not null && item.Tool.ReadOnly != true)
            .ToDictionary(item => item.Tool!.Name!, item => item.Method);
        var commands = tools.ListCommands(limit: 100, mutationsOnly: true).StructuredContent!.Value.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("supportsStandalone").GetBoolean())
            .Select(item => item.GetProperty("name").GetString()!).ToArray();
        Assert.All(methods.Keys, name => Assert.Contains(name, commands));
        foreach (var command in methods.Keys)
        {
            var parameters = methods[command].GetParameters().Where(p => p.ParameterType != typeof(CancellationToken)).ToArray();
            var schema = tools.GetCommandSchema(command).StructuredContent!.Value.GetProperty("standaloneInputSchema");
            Assert.Equal(parameters.Select(p => p.Name).Append("targetDocumentId").Append("responseFormat").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
                schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal(parameters.Where(p => !p.HasDefaultValue).Select(p => p.Name).Order(StringComparer.Ordinal),
                schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void DiscoveryPublishesExactNamedEnumsAndBatchResultReferences()
    {
        using var services = CreateMcpServices();
        var tools = new McpBatchTools(null!, null!, null!, services.GetRequiredService<McpToolCatalog>());
        JsonElement Schema(string command) => tools.GetCommandSchema(command).StructuredContent!.Value;
        Assert.Equal(Enum.GetNames<PreviewEvent>(), Schema("create_scenario").GetProperty("batchInputSchema")
            .GetProperty("properties").GetProperty("event").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(Enum.GetNames<TokenType>(), Schema("create_token").GetProperty("batchInputSchema")
            .GetProperty("properties").GetProperty("type").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        foreach (var command in McpBatchTools.SupportedCommands)
        {
            var result = Schema(command);
            var fields = result.GetProperty("referenceFields").EnumerateArray().Select(f => f.GetString()!).ToArray();
            var stepSchema = result.GetProperty("batchResultSchema");
            Assert.Equal(new[] { "id", "status" }.Concat(fields).Order(StringComparer.Ordinal),
                stepSchema.GetProperty("required").EnumerateArray().Select(f => f.GetString()).Order(StringComparer.Ordinal));
            Assert.False(stepSchema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(fields.Length + 2, stepSchema.GetProperty("properties").EnumerateObject().Count());
        }
    }

    [Fact]
    public void ApplicationAndDomainDoNotReferenceTransportOrStorageAssemblies()
    {
        foreach (var assembly in new[] { typeof(DocumentCommandRegistry).Assembly, typeof(DocumentStructure).Assembly })
        {
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference =>
                reference.Name is "FigVam.Server" or "FigVam.Infrastructure" ||
                reference.Name!.StartsWith("ModelContextProtocol", StringComparison.Ordinal) ||
                reference.Name.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal));
        }
    }
}
