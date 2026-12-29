namespace FigVam.Domain.Preview;

// Retained immutable snapshots and the screen dependencies of a live flow.
internal static class PreviewHistory
{
    // Bound the retained demonstration Back history independently of interaction count.
    private const int MaxBackEntries = 256;
    internal static IReadOnlyList<PreviewSnapshot> Append(IReadOnlyList<PreviewSnapshot> history, PreviewSnapshot current, PreviewSnapshot next)
    {
        // Bound retained changed fixture strings, including snapshots used by Back.
        const long maxHistoryBytes = 32L * 1024 * 1024;
        var retained = new HashSet<string>(ReferenceEqualityComparer.Instance);
        long bytes = 0;
        void Charge(PreviewSnapshot snapshot)
        {
            foreach (var fixture in snapshot.Datasets.ChangedFixtures.Values)
                if (retained.Add(fixture)) bytes += 2L * fixture.Length;
        }
        Charge(next);
        var entries = new List<PreviewSnapshot>();
        foreach (var snapshot in history.Append(current).Reverse().Take(MaxBackEntries))
        {
            Charge(snapshot);
            if (bytes > maxHistoryBytes) break;
            entries.Add(snapshot);
        }
        entries.Reverse();
        return entries;
    }
    internal static IReadOnlySet<Guid> DependentScreenIds(PreviewDefinition definition, PreviewSnapshot initial, PreviewSnapshot current, IReadOnlyList<PreviewSnapshot> history)
    {
        var screens = new HashSet<Guid>();
        var nodes = new HashSet<Guid>();
        foreach (var snapshot in history.Append(initial).Append(current))
        {
            screens.Add(snapshot.Selection.ScreenId);
            screens.UnionWith(snapshot.OverlayInstances.Select(o => o.ScreenId));
            nodes.UnionWith(snapshot.Values.Keys.Select(a => a.NodeId));
            nodes.UnionWith(snapshot.DisclosureStates.Keys.Select(a => a.NodeId));
            foreach (var key in snapshot.SplitRatios.Keys)
                screens.Add(Guid.Parse(key.Split(':', 3)[1]));
        }
        foreach (var screen in definition.Screens)
            if (screen.NodeIds.Any(nodes.Contains)) screens.Add(screen.Id);

        var scenarios = definition.Scenarios.ToLookup(scenario => scenario.ScreenId);
        var pending = new Queue<Guid>(screens);
        while (pending.TryDequeue(out var screen))
            foreach (var action in scenarios[screen].SelectMany(scenario => PrototypeBehavior.AllActions(scenario.Actions)))
            {
                var target = action switch
                {
                    Navigate navigation => navigation.ScreenId,
                    OpenOverlay overlay => overlay.ScreenId,
                    _ => Guid.Empty
                };
                if (target != Guid.Empty && screens.Add(target)) pending.Enqueue(target);
            }
        return screens;
    }
}
