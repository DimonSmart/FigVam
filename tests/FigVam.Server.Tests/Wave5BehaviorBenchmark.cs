using System.Diagnostics;
using System.Text.Json;
using FigVam.Application.Connectors;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using Xunit.Abstractions;

namespace FigVam.Server.Tests;

// Exercise the actual pinned application session and effective projection, not
// only the AST cache. Enable explicitly in the isolated benchmark workflow.
public sealed class Wave5BehaviorBenchmark(ITestOutputHelper output)
{
    private sealed class Authorization : IDocumentAuthorization
    {
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
    }
    private sealed class Reader(DocumentStructure document) : IDocumentStateReader, IDocumentReconnectReader
    {
        public int Reads { get; private set; }
        public Task<DocumentReconnectResult> ReadAsync(Guid id, long revision, DocumentActor actor, CancellationToken ct)
            => throw new InvalidOperationException("Pinned interactions must not read revision history.");
        public Task<DocumentStateReadResult> ReadAsync(Guid id, long? revision, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(new DocumentStateReadResult("OK", new(document, 7)));
        }
    }
    private sealed class Remote : IRemoteJsonReader
    {
        public Task<RemoteJsonResult> ReadAsync(string connectorId, CancellationToken ct = default)
            => throw new InvalidOperationException("Behavior benchmark must not access the network.");
    }

    [Fact]
    public async Task MeasureIncrementalBehaviorWith128BindingsAnd1000Interactions()
    {
        if (Environment.GetEnvironmentVariable("FIGVAM_WAVE5_BEHAVIOR_BENCHMARK") != "1") return;
        var screen = Guid.NewGuid(); var button = Guid.NewGuid(); var counter = Guid.NewGuid();
        var labels = Enumerable.Range(0, 128).Select(_ => Guid.NewGuid()).ToArray();
        var document = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [screen])],
            [new(screen, [], new(1000, 800))], []);
        document = DocumentStructureEditor.AddNode(document, screen, button, "Button");
        foreach (var label in labels) document = DocumentStructureEditor.AddNode(document, screen, label, "Text");
        var variable = new PrototypeVariable(counter, "counter", PrototypeValueType.Number, PrototypeValue.From(0d));
        var independent = new BehaviorLiteral(PrototypeValue.From("Independent"));
        document = document with
        {
            PrototypeVariables = [variable],
            Nodes = document.Nodes.Select(n => labels.Contains(n.Id)
                ? n with { PrototypeBindings = n.PrototypeBindings.SetItem("text", n.Id == labels[0]
                    ? new BehaviorUnary(BehaviorUnaryOperation.FormatNumber, new BehaviorVariableReference(counter))
                    : independent) } : n).ToArray(),
            Scenarios = [new(Guid.NewGuid(), screen, button, PreviewEvent.Click,
                [new SetVariable(counter, new BehaviorBinary(BehaviorBinaryOperation.Add,
                    new BehaviorVariableReference(counter), new BehaviorLiteral(PrototypeValue.From(1d))))])]
        };
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));
        var auth = new Authorization(); var reader = new Reader(document);
        var factory = new DocumentPreviewFactory(auth, reader, profile, new Remote());
        using var store = new PreviewSessionStore(factory, auth, reader);
        var owner = new PreviewSessionOwner(new("viewer"));
        var opened = await store.StartAsync(document.Id, 7, new(screen, null, null, TokenTheme.Light, new(1000, 800)), owner);
        Assert.Equal("OK", opened.Code);
        var state = opened.State!;
        var reads = reader.Reads;
        var samples = new List<double>(1000);
        for (var i = 1; i <= 1050; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var result = await store.ExecuteAsync(document.Id, state.SessionId, owner,
                new(Guid.NewGuid(), state.Version, PreviewSessionOperation.Interact, [new(button, "Click")]));
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Assert.Equal("OK", result.Code);
            state = result.State!;
            Assert.Equal(PrototypeValue.From((double)i), state.Preview.Session.VariableValues[counter]);
            Assert.Single(result.Steps!);
            if (i > 50) samples.Add(elapsed);
        }
        Assert.Equal(reads, reader.Reads);
        var properties = state.Preview.Data.InspectBehaviorBindings(state.Preview.Session, Guid.Empty);
        Assert.Equal(128, properties.Count);
        Assert.Equal(new NodeStringValue("1050"), properties.Single(p => p.NodeId == labels[0]).Value);
        Assert.All(properties.Where(p => p.NodeId != labels[0]), p => Assert.Equal(new NodeStringValue("Independent"), p.Value));
        static double Percentile(IEnumerable<double> values, double percentile)
        {
            var sorted = values.Order().ToArray();
            return sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];
        }
        var firstP95 = Percentile(samples.Take(250), .95);
        var lastP95 = Percentile(samples.TakeLast(250), .95);
        var report = JsonSerializer.Serialize(new
        {
            interactions = samples.Count, bindings = 128, documentReadsDuringInteractions = reader.Reads - reads,
            p50Ms = Percentile(samples, .50), p95Ms = Percentile(samples, .95), firstP95Ms = firstP95, lastP95Ms = lastP95
        }, new JsonSerializerOptions { WriteIndented = true });
        output.WriteLine(report);
        var path = Environment.GetEnvironmentVariable("FIGVAM_WAVE5_BEHAVIOR_OUTPUT");
        if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, report);
        Assert.True(lastP95 <= firstP95 * 2 + 5, "Interaction latency must not grow with accumulated history: " + report);
        Assert.Equal("OK", (await store.CloseAsync(document.Id, state.SessionId, owner)).Code);
    }
}
