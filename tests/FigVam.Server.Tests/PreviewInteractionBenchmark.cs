using System.Diagnostics;
using System.Text.Json;
using FigVam.Application.Connectors;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using Xunit.Abstractions;

namespace FigVam.Server.Tests;

// Copy this exact file into the baseline checkout and build with PREVIEW_BASELINE.
// Both runs use the same fixture and workload. This measures the application
// interaction path, not network latency or browser layout request counts.
public sealed class PreviewInteractionBenchmark(ITestOutputHelper output)
{
    private sealed class Authorization : IDocumentAuthorization
    {
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(actor.Id == "viewer");
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid id, CancellationToken ct) => ValueTask.FromResult(false);
    }
    private sealed class Reader(DocumentStructure document) : IDocumentStateReader, IDocumentReconnectReader
    {
        public long Reads { get; private set; }
        public Task<DocumentReconnectResult> ReadAsync(Guid id, long revision, DocumentActor actor, CancellationToken ct)
            => throw new InvalidOperationException("Pinned preview interactions must not read the revision journal.");
        public Task<DocumentStateReadResult> ReadAsync(Guid id, long? revision, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(new DocumentStateReadResult("OK", new(document, 7)));
        }
    }
    private sealed class Remote : IRemoteJsonReader
    {
        public Task<RemoteJsonResult> ReadAsync(string connectorId, CancellationToken ct = default)
            => throw new InvalidOperationException("Benchmark uses local fixtures.");
    }

    [Fact]
    public async Task MeasureReplayAndIncrementalInteraction()
    {
        if (Environment.GetEnvironmentVariable("FIGVAM_PREVIEW_BENCHMARK") != "1") return;
        var screens = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        var document = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), screens)],
            screens.Select(id => new ScreenStructure(id, [], new(1000, 800))).ToArray(), []);
        var button = Guid.NewGuid();
        var input = Guid.NewGuid();
        document = DocumentStructureEditor.AddNode(document, screens[0], button, "Button");
        document = DocumentStructureEditor.AddNode(document, screens[0], input, "TextInput");
        foreach (var screen in screens)
        {
            for (var index = 0; index < 32; index++)
                document = DocumentStructureEditor.AddNode(document, screen, Guid.NewGuid(), "Text");
            var tab = Guid.NewGuid();
            document = DocumentStructureEditor.AddNode(document, screen, tab, "TabControl");
            var content = document.Nodes.Single(n => n.Id == tab).TabControl!.Tabs[0].ContentNodeId;
            document = DocumentStructureEditor.AddNode(document, content, Guid.NewGuid(), "TabControl");
            document = DocumentStructureEditor.AddNode(document, screen, Guid.NewGuid(), "NumericInput");
        }
        var numeric = document.Nodes.First(n => n.Kind == "NumericInput").Id;
        document = DefaultNumericTemplate.CreateEditableCopy(document, numeric, Guid.NewGuid(), new VisualNodeProfile());
        document = document with { Scenarios = [
            new(Guid.NewGuid(), screens[0], button, PreviewEvent.Click, [new SetDemoValue(input, "value")])
        ] };
        var many = Environment.GetEnvironmentVariable("FIGVAM_PREVIEW_BENCHMARK_MANY") == "1";
        if (many)
            foreach (var screen in screens)
                foreach (var kind in new[] { "Checkbox", "RadioButton", "Switch", "TextInput", "Slider", "ProgressBar" })
                    for (var index = 0; index < 12; index++)
                        document = DocumentStructureEditor.AddNode(document, screen, Guid.NewGuid(), kind);
        var profile = new VisualNodeProfile();
        Assert.Empty(DocumentStructureValidator.Validate(document, profile));
        var selection = new PreviewSelection(screens[0], null, null, TokenTheme.Light, new(1000, 800));
        var authorization = new Authorization();
        var reader = new Reader(document);
        var factory = new DocumentPreviewFactory(authorization, reader, profile, new Remote());
        var actor = new DocumentActor("viewer");
        var checkpoints = new[] { 10, 50, 100, 128, 1000, 10000 };
#if PREVIEW_BASELINE
        const string mode = "baseline";
        var limit = 128;
#else
        const string mode = "incremental";
        var limit = many ? 1000 : 10000;
#endif
        if (int.TryParse(Environment.GetEnvironmentVariable("FIGVAM_PREVIEW_BENCHMARK_LIMIT"), out var requestedLimit))
        {
            Assert.InRange(requestedLimit, 128, limit);
            limit = requestedLimit;
        }
        checkpoints = checkpoints.Append(limit).Distinct().Order().ToArray();
        // Warm both execution paths with identical work before measuring.
        Assert.Equal("OK", (await factory.ReplayAsync(document.Id, 7, selection, [new(button, PreviewEvent.Click)], actor)).Code);
        var readsBefore = reader.Reads;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var memoryBefore = GC.GetTotalMemory(true);
        var samples = new List<double>();
        var report = new List<object>();
        long executedEvents = 0;
#if PREVIEW_BASELINE
        var triggers = new List<PreviewTrigger>();
#else
        using var store = new PreviewSessionStore(factory, authorization, reader);
        var owner = new PreviewSessionOwner(actor);
        var started = await store.StartAsync(document.Id, 7, selection, owner);
        Assert.Equal("OK", started.Code);
        var state = started.State!;
#endif
        for (var index = 1; index <= limit; index++)
        {
            var start = Stopwatch.GetTimestamp();
#if PREVIEW_BASELINE
            triggers.Add(new(button, PreviewEvent.Click));
            var result = await factory.ReplayAsync(document.Id, 7, selection, triggers, actor);
            Assert.Equal("OK", result.Code);
            Assert.Equal("value", result.Preview!.Session.Values[input]);
            executedEvents += triggers.Count;
#else
            var result = await store.ExecuteAsync(document.Id, state.SessionId, owner,
                new(Guid.NewGuid(), state.Version, PreviewSessionOperation.Interact, [new(button, "Click")]));
            Assert.Equal("OK", result.Code);
            state = result.State!;
            Assert.Equal("value", state.Preview.Session.Values[input]);
            executedEvents += result.Steps!.Count;
#endif
            samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (!checkpoints.Contains(index)) continue;
            var sorted = samples.Order().ToArray();
            report.Add(new { count = index, lastMs = samples[^1], medianMs = sorted[sorted.Length / 2],
                p95Ms = sorted[(int)Math.Ceiling(sorted.Length * .95) - 1], executedEvents,
                documentReads = reader.Reads - readsBefore, managedBytes = GC.GetTotalMemory(true) - memoryBefore });
            samples.Clear();
        }
#if !PREVIEW_BASELINE
        var id = state.SessionId;
        Assert.Equal("OK", (await store.CloseAsync(document.Id, id, owner)).Code);
        Assert.Equal("PREVIEW_SESSION_NOT_FOUND", (await store.GetAsync(document.Id, id, owner)).Code);
        state = null!;
        started = null!;
#endif
        var json = JsonSerializer.Serialize(new { mode, workload = many ? "many-controls" : "original", authoredNodes = document.Nodes.Count, report,
            memoryAfterCloseBytes = GC.GetTotalMemory(true) - memoryBefore }, new JsonSerializerOptions { WriteIndented = true });
        output.WriteLine(json);
        var path = Environment.GetEnvironmentVariable("FIGVAM_PREVIEW_BENCHMARK_OUTPUT");
        if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, json);
    }
}
