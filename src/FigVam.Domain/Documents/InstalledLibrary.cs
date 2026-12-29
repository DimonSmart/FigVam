namespace FigVam.Domain.Documents;

// The local snapshot consists of normal document entities; only provenance and
// ownership are new. Nothing in rendering needs access to a publication.
public sealed record InstalledLibrary(Guid SourceDocumentId, string Name, string Version, string Sha256,
    IReadOnlyDictionary<Guid, Guid> IdentityMap);

public static class InstalledLibraries
{
    public const int Limit = 32;
    public static bool ValidVersion(string? v) => v is { Length: > 0 and <= 64 } &&
        char.IsAsciiLetterOrDigit(v[0]) && v.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+');
    public static IReadOnlyList<InstalledLibrary> Of(DocumentStructure d) => d.InstalledLibraries ?? [];
    public static HashSet<Guid> OwnedIds(DocumentStructure d) => Of(d).SelectMany(l => l.IdentityMap.Values).ToHashSet();
    public static IEnumerable<Guid> EntityIds(DocumentStructure d) =>
        d.Pages.Select(p => p.Id).Concat(d.Screens.Select(s => s.Id))
        .Concat(d.Screens.SelectMany(s => s.Variants.Select(v => v.Id)))
        .Concat(d.Nodes.Select(n => n.Id)).Concat(d.Assets.Select(a => a.Id))
        .Concat(d.Fonts.Select(f => f.Id)).Concat(d.Fonts.SelectMany(f => f.Faces.Select(face => face.Id)))
        .Concat(d.Tokens.Select(t => t.Id)).Concat(d.Styles.Select(s => s.Id))
        .Concat(d.Datasets.Select(x => x.Id)).Concat(d.PrototypeVariables.Select(v => v.Id)).Concat(d.Scenarios.Select(s => s.Id))
        .Concat(d.ComponentDefinitions.SelectMany(c => new[] { c.Id }.Concat(c.Parameters.Select(p => p.Id))
            .Concat(c.Slots.Select(s => s.Id)).Concat(c.Variants.Select(v => v.Id)).Concat((c.InteractionPoints ?? []).Select(p => p.Id))));
    public static bool IsValid(DocumentStructure d)
    {
        if (d.InstalledLibraries is null) return true;
        if (d.InstalledLibraries.Count > Limit) return false;
        var sourceIds = new HashSet<Guid>();
        var entities = EntityIds(d).ToHashSet();
        var owned = new Dictionary<Guid, Guid>();
        foreach (var l in d.InstalledLibraries)
        {
            if (l is null || l.SourceDocumentId == Guid.Empty || !sourceIds.Add(l.SourceDocumentId) ||
                !DocumentNameValidator.IsValid(l.Name) || !ValidVersion(l.Version) ||
                l.Sha256 is not { Length: 64 } || !l.Sha256.All(Uri.IsHexDigit) ||
                l.IdentityMap is not { Count: > 0 } ||
                l.IdentityMap.Any(p => p.Key == Guid.Empty || !entities.Contains(p.Value) || !owned.TryAdd(p.Value, l.SourceDocumentId)))
                return false;
        }
        // Whole containment trees belong to the same snapshot (or all local).
        bool Consistent(Guid parent, IReadOnlyList<Guid> children) =>
            children.All(id => owned.GetValueOrDefault(id) == owned.GetValueOrDefault(parent));
        return d.Pages.All(p => Consistent(p.Id, p.ScreenIds)) &&
            d.Screens.All(s => Consistent(s.Id, s.ChildIds)) && d.Nodes.All(n => Consistent(n.Id, n.ChildIds));
    }

    // Central writer guard. Local instances of an installed component are not
    // owned definitions and their public overrides remain editable.
    public static bool AllowsOrdinaryEdit(DocumentStructure before, DocumentStructure after)
    {
        var old = Of(before); var next = Of(after);
        if (old.Count != next.Count || !old.Zip(next).All(p => DocumentStructuralEquality.Equal(p.First, p.Second))) return false;
        if (old.Count == 0) return true;
        var ids = OwnedIds(before);
        return Same(before.Pages, after.Pages, p => p.Id) &&
            Same(before.Screens, after.Screens, s => s.Id) &&
            Same(before.Nodes, after.Nodes, n => n.Id) &&
            Same(before.ComponentDefinitions, after.ComponentDefinitions, d => d.Id) &&
            Same(before.ComponentInstances, after.ComponentInstances, i => i.NodeId) &&
            Same(before.Tokens, after.Tokens, t => t.Id) && Same(before.Styles, after.Styles, s => s.Id) &&
            Same(before.Assets, after.Assets, a => a.Id) && Same(before.Fonts, after.Fonts, f => f.Id) &&
            Same(before.Datasets, after.Datasets, d => d.Id) &&
            Same(before.PrototypeVariables, after.PrototypeVariables, v => v.Id) &&
            Same(before.Scenarios, after.Scenarios, s => s.Id);
        bool Same<T>(IReadOnlyList<T> left, IReadOnlyList<T> right, Func<T, Guid> key) where T : class
        {
            if (ReferenceEquals(left, right)) return true;
            var prior = left.Where(item => ids.Contains(key(item))).ToArray();
            var updated = right.Where(item => ids.Contains(key(item))).ToArray();
            return prior.Length == updated.Length &&
                prior.Zip(updated).All(pair => DocumentStructuralEquality.Equal(pair.First, pair.Second));
        }
    }
}
