using System.Reflection;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

public sealed class DocumentCommandRegistryTests
{
    [Fact]
    public void RegistryCoversTheTypedCommandContractWithoutDuplicates()
    {
        var descriptors = DocumentCommandRegistry.Descriptors;
        Assert.Equal(descriptors.Count, descriptors.Select(d => d.Id).Distinct().Count());
        Assert.Equal(descriptors.Count, descriptors.Select(d => d.CommandType).Distinct().Count());
        var standalone = typeof(IDocumentCommandHandler).GetMethods()
            .Where(m => m.Name == "HandleAsync")
            .Select(m => m.GetParameters()[0].ParameterType).ToHashSet();
        Assert.True(standalone.SetEquals(descriptors.Where(d => d.Channels.HasFlag(DocumentCommandChannel.Single)).Select(d => d.CommandType)));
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
        var tools = new McpBatchTools(null!, null!, null!);
        var discovered = tools.ListCommands(limit: 100).StructuredContent!.Value.GetProperty("items").EnumerateArray()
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
