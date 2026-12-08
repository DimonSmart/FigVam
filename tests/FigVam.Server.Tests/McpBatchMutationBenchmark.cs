using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpBatchMutationBenchmark
{
    // Copy this file unchanged into the baseline checkout. Server and client are
    // separate processes; allocations below describe the client, not the server.
    [Fact]
    public async Task MeasureMcpBatchBindingAndReferences()
    {
        var output = Environment.GetEnvironmentVariable("FIGVAM_MCP_BATCH_BENCHMARK");
        if (string.IsNullOrWhiteSpace(output)) return;
        var rows = new List<object>();
        foreach (var size in new[] { 1000, 10000 })
        {
            var directory = Path.Combine(Path.GetTempPath(), "figvam-mcp-benchmark-" + Guid.NewGuid().ToString("N"));
            try
            {
                var documentId = Guid.NewGuid();
                var nodes = Enumerable.Range(0, size).Select(i => new NodeStructure(Guid.NewGuid(), "Text", [])).ToArray();
                var screens = nodes.Chunk(100).Select(group => new ScreenStructure(Guid.NewGuid(), group.Select(n => n.Id).ToArray(), new(800, 600))).ToArray();
                var document = new DocumentStructure(documentId, [new(Guid.NewGuid(), screens.Select(s => s.Id).ToArray())], screens, nodes);
                var journal = new SqliteDocumentJournal(directory, new VisualNodeProfile());
                var seeded = await journal.CreateImportedAsync(document, [], new DocumentActor("owner"));
                Assert.Equal("ACCEPTED", seeded.Code);
                using var key = RSA.Create(2048);
                var config = ServerTestIdentity.Production(key);
                config["Storage__Directory"] = directory;
                config["PLAYWRIGHT_BROWSERS_PATH"] = Path.Combine(directory, "missing-chromium");
                config["RateLimiting__McpPermitLimit"] = "300";
                await using var server = new ServerProcess(config);
                await server.WaitUntilReadyAsync();
                using var user = server.CreateClient();
                user.DefaultRequestHeaders.Authorization = new("Bearer", ServerTestIdentity.Token(key, subject: "owner", expires: DateTime.UtcNow.AddHours(2)));
                using var grant = await user.PostAsync($"/api/v1/documents/{documentId}/mcp-access", null);
                grant.EnsureSuccessStatusCode();
                var access = await grant.Content.ReadFromJsonAsync<JsonElement>();
                await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri(access.GetProperty("endpoint").GetString()!),
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + access.GetProperty("token").GetString()! }
                }));
                var revision = 0L;
                var times = new List<double>();
                var allocations = new List<long>();
                for (var sample = -3; sample < 30; sample++)
                {
                    var reference = new Dictionary<string, string> { ["$ref"] = "create.nodeId" };
                    var operations = new List<object>
                    {
                        new { id = "create", command = "create_node", arguments = new { parentId = screens[0].Id, kind = "Text" } },
                        new { id = "set", command = "set_node_properties", arguments = new { nodeId = reference, properties = new { text = "Temporary" } } },
                        new { id = "rename", command = "rename_node", arguments = new { nodeId = reference, name = "Temporary node" } },
                        new { id = "delete", command = "delete_node", arguments = new { nodeId = reference } }
                    };
                    for (var i = 0; i < 28; i++)
                        operations.Add(new { id = "edit" + i, command = "set_node_properties", arguments = new { nodeId = nodes[i].Id, properties = new { text = $"Sample {sample}, edit {i}" } } });
                    var args = new { commandId = Guid.NewGuid(), expectedRevision = revision, operations };
                    var allocated = GC.GetTotalAllocatedBytes(precise: true);
                    var started = Stopwatch.GetTimestamp();
                    var values = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
                    var response = await mcp.CallToolAsync("execute_batch", values);
                    var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
                    Assert.False(response.IsError == true, response.StructuredContent?.GetRawText());
                    var payload = response.StructuredContent!.Value;
                    Assert.Equal(++revision, payload.GetProperty("revision").GetInt64());
                    Assert.Equal(32, payload.GetProperty("results").GetArrayLength());
                    if (sample >= 0) { times.Add(elapsed); allocations.Add(bytes); }
                }
                var ordered = times.OrderBy(x => x).ToArray();
                rows.Add(new { size, name = "McpBatch32", samples = times.Count, commandsPerSample = 32,
                    medianMs = (ordered[14] + ordered[15]) / 2, p95Ms = ordered[(int)Math.Ceiling(ordered.Length * .95) - 1],
                    clientAllocatedBytes = allocations.Average(), samplesMs = times, samplesClientAllocatedBytes = allocations });
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        }
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { results = rows }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
