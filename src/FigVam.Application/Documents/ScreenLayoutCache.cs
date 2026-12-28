using System.Text.Json;
using System.Text.Json.Serialization;
using FigVam.Domain.Layout;

namespace FigVam.Application.Documents;

internal sealed record ScreenLayoutRow(LayoutBox Box, ScreenLayoutOverride? Override, StructureItem? RenderNode);

internal sealed record CalculatedScreenLayout(IReadOnlyList<ScreenLayoutRow> Rows, IReadOnlyList<LayoutDiagnostic> Diagnostics,
    bool HasRenderNodes, Guid? ActiveBreakpointId = null)
{
    public ScreenLayoutResponse Page(Guid documentId, long revision, ScreenLayoutQuery query)
    {
        var rows = query.NodeId is Guid target ? Rows.Where(row => row.Box.ObjectId == target).ToArray() : Rows;
        var page = rows.Skip(query.Offset).Take(query.Limit).ToArray();
        return new(documentId, revision, query.ScreenId, page.Select(row => row.Box).ToArray(), Diagnostics,
            query.Offset, query.Limit, rows.Count,
            query.IncludeRenderNodes ? page.Select(row => row.Override).OfType<ScreenLayoutOverride>().ToArray() : null,
            query.IncludeRenderNodes && HasRenderNodes ? page.Select(row => row.RenderNode).OfType<StructureItem>().ToArray() : null,
            ActiveBreakpointId: ActiveBreakpointId);
    }
}

internal sealed record ScreenLayoutCalculation(string Code, CalculatedScreenLayout? Layout = null, SemanticStateDiagnostic? StateDiagnostic = null);

internal sealed class ScreenLayoutCache
{
    internal const int MaxEntries = 16;
    internal const long MaxSerializedBytes = 16L * 1024 * 1024;
    private static readonly JsonSerializerOptions SizeOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private sealed record Key(Guid DocumentId, long Revision, string Parameters)
    {
        public static Key Create(Guid documentId, long revision, ScreenLayoutQuery query, Func<Guid, string?>? primaryRole) =>
            new(documentId, revision, JsonSerializer.Serialize(query with
            {
                Revision = null,
                Offset = 0,
                Limit = 100,
                NodeId = null,
                IncludeRenderNodes = true,
                SplitRatios = Ordered(query.SplitRatios),
                TabSelections = Ordered(query.TabSelections),
                TabHeaderStates = Ordered(query.TabHeaderStates),
                NumericValues = Ordered(query.NumericValues),
                ToggleValues = Ordered(query.ToggleValues),
                TextValues = Ordered(query.TextValues),
                ControlPartStates = Ordered(query.ControlPartStates),
                SemanticPartStates = FigVam.Domain.Components.ControlPartStateOverride.CacheStates(query.SemanticPartStates, primaryRole)
            }));

        private static IReadOnlyDictionary<Guid, T>? Ordered<T>(IReadOnlyDictionary<Guid, T>? values) =>
            values is { Count: > 0 } ? values.OrderBy(pair => pair.Key).ToDictionary() : null;
    }

    private sealed record Entry(Key Key, ScreenLayoutCalculation Calculation, long SerializedBytes);

    private readonly object gate = new();
    private readonly Dictionary<Key, LinkedListNode<Entry>> entries = [];
    private readonly LinkedList<Entry> recency = new();
    private readonly Dictionary<Key, TaskCompletionSource<ScreenLayoutCalculation>> pending = [];
    private long serializedBytes;

    public Task<ScreenLayoutCalculation> GetOrCalculate(Guid documentId, long revision, ScreenLayoutQuery query,
        Func<ScreenLayoutCalculation> calculate, Func<Guid, string?>? primaryRole = null)
    {
        var key = Key.Create(documentId, revision, query, primaryRole);
        TaskCompletionSource<ScreenLayoutCalculation>? completion = null;
        lock (gate)
        {
            if (entries.TryGetValue(key, out var existing))
            {
                recency.Remove(existing);
                recency.AddFirst(existing);
                return Task.FromResult(existing.Value.Calculation);
            }
            if (pending.TryGetValue(key, out var running)) return RecheckRejectedAsync(running.Task, calculate);
            if (pending.Count < MaxEntries)
            {
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                pending.Add(key, completion);
            }
        }

        if (completion is null) return Task.FromResult(calculate());

        try
        {
            var result = calculate();
            var size = result.Layout is { } layout ? SerializedSize(layout) + key.Parameters.Length * sizeof(char) : 0;
            lock (gate)
            {
                if (size is > 0 and <= MaxSerializedBytes)
                {
                    entries.Add(key, recency.AddFirst(new Entry(key, result, size)));
                    serializedBytes += size;
                    while (entries.Count > MaxEntries || serializedBytes > MaxSerializedBytes)
                    {
                        var oldest = recency.Last!;
                        recency.RemoveLast();
                        entries.Remove(oldest.Value.Key);
                        serializedBytes -= oldest.Value.SerializedBytes;
                    }
                }
                completion.SetResult(result);
                pending.Remove(key);
            }
        }
        catch (Exception error)
        {
            lock (gate)
            {
                completion.SetException(error);
                _ = completion.Task.Exception;
                pending.Remove(key);
            }
        }
        return completion.Task;
    }

    // Canonical keys share successful layouts, not diagnostics tied to the caller's original address.
    private static async Task<ScreenLayoutCalculation> RecheckRejectedAsync(Task<ScreenLayoutCalculation> running,
        Func<ScreenLayoutCalculation> calculate)
    {
        var result = await running.ConfigureAwait(false);
        return result.StateDiagnostic is null ? result : calculate();
    }

    private static long SerializedSize(CalculatedScreenLayout layout)
    {
        // The serialized weight bounds retention without holding a second copy of the layout.
        using var writer = new Utf8JsonWriter(Stream.Null);
        JsonSerializer.Serialize(writer, layout, SizeOptions);
        writer.Flush();
        return writer.BytesCommitted;
    }
}
