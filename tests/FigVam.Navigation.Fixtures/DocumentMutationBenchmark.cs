using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;

internal static class DocumentMutationBenchmark
{
    public static async Task<int> RunAsync(string output, int samples)
    {
        if (samples < 3) throw new ArgumentOutOfRangeException(nameof(samples));
        var directory = Path.Combine(Path.GetTempPath(), "figvam-mutations-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        Console.WriteLine(JsonSerializer.Serialize(new { runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            cpuCount = Environment.ProcessorCount, isolatedBatchAuth = Environment.GetEnvironmentVariable("FIGVAM_BENCHMARK_ISOLATE_BATCH_AUTH") == "1" }));
        long recoveries = 0, validations = 0, patches = 0, transactionMicros = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == DocumentMutationMetrics.MeterName) owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            switch (instrument.Name)
            {
                case "document.recoveries": Interlocked.Add(ref recoveries, value); break;
                case "document.full_validations": Interlocked.Add(ref validations, value); break;
                case "document.patch_calculations": Interlocked.Add(ref patches, value); break;
            }
        });
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            if (instrument.Name == "document.transaction_ms") Interlocked.Add(ref transactionMicros, (long)(value * 1000));
        });
        listener.Start();
        try
        {
            foreach (var size in new[] { 100, 1000, 5000, 10000 })
            {
                var profile = new VisualNodeProfile();
                var journal = new SqliteDocumentJournal(Path.Combine(directory, size.ToString()), profile);
                var actor = new DocumentActor("benchmark-owner");
                var bob = new DocumentActor("benchmark-bob");
                var carol = new DocumentActor("benchmark-carol");
                var handler = new DocumentCommandHandler(journal, journal, profile);
                var isolateBatchAuth = Environment.GetEnvironmentVariable("FIGVAM_BENCHMARK_ISOLATE_BATCH_AUTH") == "1";
                IDocumentAuthorization batchAuth = isolateBatchAuth ? new BenchmarkAuthorization() : journal;
                var batch = new DocumentBatchExecutor(batchAuth, journal, profile);
                var fixture = new FixtureBuilder(new("mutation-" + size, size / 100, 1, 100, 5));
                var initial = fixture.Build();
                var doc = initial.Id;
                var screen = initial.Screens[0].Id;
                var title = fixture.Id("screen/0/title");
                var action = fixture.Id("screen/0/action");
                var note = fixture.Id("screen/0/summary");
                var second = new FixtureBuilder(new("parallel-" + size, size / 100, 1, 100, 5));
                var other = second.Build();
                if (initial.Nodes.Count != size || other.Nodes.Count != size) throw new InvalidOperationException("Unexpected fixture size");
                if ((await journal.CreateImportedAsync(initial, fixture.Assets, actor)).Code != "ACCEPTED" ||
                    (await journal.CreateImportedAsync(other, second.Assets, actor)).Code != "ACCEPTED")
                    throw new InvalidOperationException("Cannot seed documents");
                foreach (var editor in new[] { bob, carol })
                    if ((await journal.SetMemberAsync(doc, editor.Id, DocumentRole.Editor, actor)).Code != "ACCEPTED")
                        throw new InvalidOperationException("Cannot add editor");
                int serial = 0;
                long revision = 0;
                async Task Check(Task<CommandResult> task)
                {
                    var result = await task;
                    if (!result.Accepted) throw new InvalidOperationException(result.Code + ": " + result.Explanation);
                }
                Task Set(Guid node, DocumentActor user) => Check(handler.HandleAsync(new SetNodePropertyCommand(doc, Guid.NewGuid(),
                    node, "text", new NodeStringValue("Edit " + Interlocked.Increment(ref serial))), user));
                async Task Measure(string name, int commands, Func<Task> run)
                {
                    await run(); // warmup
                    var times = new List<double>();
                    var allocations = new List<long>();
                    var r = recoveries; var v = validations; var p = patches; var t = transactionMicros;
                    for (var i = 0; i < samples; i++)
                    {
                        var allocated = GC.GetTotalAllocatedBytes(precise: true);
                        var started = Stopwatch.GetTimestamp();
                        await run();
                        times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        allocations.Add(GC.GetTotalAllocatedBytes(precise: true) - allocated);
                    }
                    times.Sort();
                    var row = new { size, name, samples, commandsPerSample = commands, meanMs = times.Average(),
                        medianMs = (times[(samples - 1) / 2] + times[samples / 2]) / 2, p95Ms = times[(int)Math.Ceiling(samples * .95) - 1],
                        commandsPerSecond = commands * samples * 1000 / times.Sum(), allocatedBytes = allocations.Average(),
                        recoveries = recoveries - r, fullValidations = validations - v, patchCalculations = patches - p,
                        transactionMs = (transactionMicros - t) / 1000.0, meanTransactionMs = (transactionMicros - t) / (1000.0 * samples), samplesMs = times, samplesAllocatedBytes = allocations };
                    results.Add(row);
                    Console.WriteLine(JsonSerializer.Serialize(row));
                }
                await Measure("SetProperty", 1, () => Set(title, actor));
                await Measure("SetProperties", 1, () => Check(handler.HandleAsync(new SetNodePropertiesCommand(doc, Guid.NewGuid(), title,
                    new Dictionary<string, NodePropertyValue> { ["text"] = new NodeStringValue("Multi " + ++serial), ["fontSize"] = new NodeNumberValue(24 + serial % 4) }), actor)));
                // For destructive operations use a fresh temporary node, then measure each operation independently.
                var added = new Queue<Guid>();
                await Measure("Add", 1, async () =>
                {
                    var node = Guid.NewGuid();
                    await Check(handler.HandleAsync(new AddNodeCommand(doc, Guid.NewGuid(), screen, node, "Text"), actor));
                    added.Enqueue(node);
                });
                var moving = added.Peek();
                var position = 0;
                await Measure("Move", 1, () => Check(handler.HandleAsync(new MoveNodeCommand(doc, Guid.NewGuid(), moving, screen, screen, position++ % 2), actor)));
                await Measure("Delete", 1, () => Check(handler.HandleAsync(new DeleteNodeCommand(doc, Guid.NewGuid(), added.Dequeue()), actor)));
                revision = (await journal.ReadAsync(doc))!.Revision;
                foreach (var count in new[] { 10, 32, 50, 100, 128 })
                    await Measure("Batch" + count, count, async () =>
                    {
                        await Check(batch.ExecuteAsync(doc, Guid.NewGuid(), revision, actor, async scope =>
                        {
                            for (var i = 0; i < count; i++)
                                await Check(scope.Handler.HandleAsync(new SetNodePropertyCommand(doc, Guid.NewGuid(), title,
                                    "text", new NodeStringValue("Batch " + ++serial)), actor));
                            return new BatchExecution("ACCEPTED", new(BatchResultKind.CommandSequence));
                        }));
                        revision++;
                    });
                await Measure("Sequential10", 10, async () => { for (var i = 0; i < 10; i++) await Set(title, actor); });
                await Measure("UndoRedo", 2, async () =>
                {
                    await Check(handler.HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), actor));
                    await Check(handler.HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), actor));
                });
                await Set(action, bob);
                await Check(handler.HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), bob));
                await Set(note, carol);
                await Check(handler.HandleAsync(new UndoDocumentCommand(doc, Guid.NewGuid()), carol));
                await Measure("ForeignRedo", 1, () => Set(title, actor));
                await Check(handler.HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), bob));
                await Check(handler.HandleAsync(new RedoDocumentCommand(doc, Guid.NewGuid()), carol));
                await Measure("ParallelSame", 2, () => Task.WhenAll(Set(title, actor), Set(action, bob)));
                await Measure("ParallelDifferent", 2, () => Task.WhenAll(Set(title, actor),
                    Check(handler.HandleAsync(new SetNodePropertyCommand(other.Id, Guid.NewGuid(), second.Id("screen/0/title"), "text",
                        new NodeStringValue("Other " + Interlocked.Increment(ref serial))), actor))));
                await Measure("ColdReopen", 1, async () =>
                {
                    var reopened = await new SqliteDocumentJournal(Path.Combine(directory, size.ToString()), profile).ReadAsync(doc);
                    if (reopened is null || DocumentStructureValidator.Validate(reopened.Document, profile).Count != 0)
                        throw new InvalidOperationException("Invalid recovered document");
                });
            }
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new
            {
                runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
                isolatedBatchAuth = Environment.GetEnvironmentVariable("FIGVAM_BENCHMARK_ISOLATE_BATCH_AUTH") == "1",
                cpuCount = Environment.ProcessorCount, results
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class BenchmarkAuthorization : IDocumentAuthorization
    {
        public ValueTask<bool> CanEditAsync(DocumentActor actor, Guid documentId, CancellationToken token) => ValueTask.FromResult(true);
        public ValueTask<bool> CanReadAsync(DocumentActor actor, Guid documentId, CancellationToken token) => ValueTask.FromResult(true);
        public ValueTask<bool> CanDeleteAsync(DocumentActor actor, Guid documentId, CancellationToken token) => ValueTask.FromResult(false);
    }
}
