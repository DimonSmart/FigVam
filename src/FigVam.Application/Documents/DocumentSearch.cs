using FigVam.Domain.Documents;
using FigVam.Domain.Components;

namespace FigVam.Application.Documents;

public sealed record DocumentSearchMatch(Guid NodeId, string Name, string Kind, Guid? PageId, string? PageName,
    Guid? ScreenId, string? ScreenName, Guid? ComponentId, string? ComponentName,
    string Field, string Property, Guid? VariantId, string? VariantName, string Excerpt, int MatchCount, bool Replaceable);
public sealed record DocumentSearchResponse(Guid DocumentId, long Revision, IReadOnlyList<DocumentSearchMatch> Items,
    int Total, int ReplaceableTotal, int Offset, int Limit);
public sealed record DocumentSearchResult(string Code, DocumentSearchResponse? Response = null);

public sealed class DocumentSearchQuery(IDocumentAuthorization authorization, IDocumentStateReader reader)
{
    public async Task<DocumentSearchResult> SearchAsync(Guid documentId, string query, string field, bool caseSensitive,
        long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct)
    {
        if (!await authorization.CanReadAsync(actor, documentId, ct)) return new("FORBIDDEN");
        if (!DocumentTextSearch.Valid(query, field) || revision < 0 || offset < 0 || limit is < 1 or > 100) return new("INVALID_QUERY");
        var read = await reader.ReadAsync(documentId, revision, ct);
        if (read.State is not { } state) return new(read.Code);
        var editable = await authorization.CanEditAsync(actor, documentId, ct);
        var matches = DocumentTextSearch.Find(state.Document, query, field, caseSensitive)
            .Select(m => editable ? m : m with { Replaceable = false }).ToArray();
        return new("OK", new(documentId, state.Revision, matches.Skip(offset).Take(limit).ToArray(), matches.Length,
            matches.Count(m => m.Replaceable), offset, limit));
    }
}

public sealed record ReplaceDocumentTextCommand(Guid DocumentId, Guid CommandId, string Query, string Replacement,
    string Field, bool CaseSensitive, long ExpectedRevision, Guid? NodeId = null) : IDocumentCommand;

internal sealed partial class DocumentCommandOperations
{
    public async Task<CommandResult> HandleAsync(ReplaceDocumentTextCommand command, DocumentActor actor, CancellationToken ct)
    {
        CommandResult Result(string code, long? revision = null, string? explanation = null) =>
            new(command.DocumentId, command.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow, Explanation: explanation) { Source = actor.Source };
        if (command.DocumentId == Guid.Empty || command.CommandId == Guid.Empty || command.NodeId == Guid.Empty) return Result("INVALID_ID");
        if (!DocumentTextSearch.Valid(command.Query, command.Field) || command.Field is not ("name" or "text") ||
            command.Replacement is null || command.Replacement.Length > 4096 || command.ExpectedRevision < 0) return Result("INVALID_REQUEST");
        return await execution.ExecuteAsync(command.DocumentId, command.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != command.ExpectedRevision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            if (PortableUiProfileResolver.Resolve(state.Document.Profile, profile, out var selected) is { } invalid) return new(Result(invalid.Code), null);
            var matches = DocumentTextSearch.Find(state.Document, command.Query, command.Field, command.CaseSensitive, command.Replacement)
                .Where(m => m.Replaceable && (command.NodeId is null || command.NodeId == m.NodeId)).ToArray();
            if (matches.Length == 0) return new(Result("NO_MATCHES", state.Revision, "No editable matches require replacement."), null);
            var updated = DocumentTextSearch.Replace(state.Document, matches, command.Query, command.Replacement, command.CaseSensitive);
            if (DocumentStructureValidator.Validate(updated, selected!).FirstOrDefault() is { } error)
                return new(Result(error.Code, state.Revision, error.Message), null);
            var next = new DocumentState(updated, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision) with { AffectedIds = matches.Select(m => m.NodeId).Distinct().ToArray() },
                next, new BatchApplied(DocumentPatch.Between(state.Document, updated)));
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, command.DocumentId, ct) ? null : Result("FORBIDDEN"));
    }
}

internal static class DocumentTextSearch
{
    public static bool Valid(string? query, string? field) => query is { Length: > 0 and <= 256 } &&
        field is "any" or "name" or "text" or "kind" or "tag" or "token";
    private static StringComparison Comparison(bool sensitive) => sensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private static bool TextProperty(string property) => property is "text" or "placeholder" or "altText";
    private static string? Text(NodePropertyValue? value) => value switch { NodeStringValue text => text.Value, NodeRichTextValue rich => rich.PlainText, _ => null };
    private static IEnumerable<int> Occurrences(string text, string query, StringComparison comparison)
    {
        for (int position = 0; position <= text.Length - query.Length;)
        {
            var index = text.IndexOf(query, position, comparison);
            if (index < 0) yield break;
            yield return index;
            position = index + query.Length;
        }
    }
    public static IEnumerable<DocumentSearchMatch> Find(DocumentStructure document, string query, string field, bool caseSensitive, string? replacement = null)
    {
        var comparison = Comparison(caseSensitive);
        bool Has(string type) => field == "any" || field == type;
        var model = new DocumentReadModel(document);
        var owned = InstalledLibraries.OwnedIds(document);
        var pages = document.Pages.SelectMany(p => p.ScreenIds.Select(id => (id, p))).ToDictionary(p => p.id, p => p.p);
        var screens = model.NodesByScreenId.SelectMany(s => s.Value.Select(n => (n.Node.Id, Screen: model.ScreensById[s.Key]))).ToDictionary(n => n.Id, n => n.Screen);
        var definitions = document.ComponentDefinitions.ToDictionary(c => c.RootNodeId);
        var bindings = document.ComponentDefinitions.SelectMany(c => c.Bindings).Select(b => (b.NodeId, b.Property)).ToHashSet();
        var variants = document.Screens.SelectMany(s => s.Variants).SelectMany(v => v.Overrides.Select(o => (Variant: v, Override: o))).ToLookup(x => x.Override.NodeId);
        var tokenNames = new Dictionary<Guid,List<string>>();
        if (Has("token"))
        {
            var matched = document.Tokens.Where(t => t.Name.Contains(query, comparison) || t.Id.ToString("D").Contains(query, comparison)).ToArray();
            if (matched.Length > 0)
            {
                var graph = new DesignResourceDependencies(document);
                foreach (var t in matched)
                foreach (var id in graph.Usages("token", t.Id).Select(u => u.OwnerId).Where(model.NodesById.ContainsKey).Distinct())
                {
                    if (!tokenNames.TryGetValue(id, out var names)) tokenNames[id] = names = [];
                    names.Add(t.Name);
                }
            }
        }
        foreach (var n in document.Screens.SelectMany(s => model.NodesByScreenId[s.Id]).Select(row => row.Node))
        {
            var screen = screens.GetValueOrDefault(n.Id);
            var page = screen is null ? null : pages.GetValueOrDefault(screen.Id);
            ComponentDefinition? definition = null;
            for (var id = n.Id; ; )
            {
                if (definitions.TryGetValue(id, out definition)) break;
                if (!model.ParentByNodeId.TryGetValue(id, out id)) break;
            }
            bool Editable(string property) => !owned.Contains(n.Id) && !bindings.Contains((n.Id, property)) &&
                !n.DataBindings.ContainsKey(property) && !n.PrototypeBindings.ContainsKey(property);
            DocumentSearchMatch? Match(string type, string property, string? value, bool replaceable = false, ScreenVariant? variant = null)
            {
                if (!Has(type) || string.IsNullOrEmpty(value)) return null;
                var positions = Occurrences(value, query, comparison).ToArray();
                if (positions.Length == 0) return null;
                var start = Math.Max(0, positions[0] - 60);
                var end = Math.Min(value.Length, start + 320);
                var excerpt = (start > 0 ? "…" : "") + value[start..end] + (end < value.Length ? "…" : "");
                return new(n.Id, n.Name ?? n.Kind, n.Kind, page?.Id, page?.Name, screen?.Id, screen?.Name,
                    definition?.Id, definition?.Name, type, property, variant?.Id, variant?.Name, excerpt, positions.Length,
                    replaceable && (replacement is null || positions.Any(index => !value.AsSpan(index, query.Length).SequenceEqual(replacement.AsSpan()))));
            }
            if (Match("name", "name", n.Name, !owned.Contains(n.Id)) is { } name) yield return name;
            if (Match("kind", "kind", n.Kind) is { } kind) yield return kind;
            if (Match("tag", "semanticKey", n.SemanticKey) is { } tag) yield return tag;
            if (tokenNames.TryGetValue(n.Id, out var names))
                yield return new(n.Id, n.Name ?? n.Kind, n.Kind, page?.Id, page?.Name, screen?.Id, screen?.Name,
                    definition?.Id, definition?.Name, "token", "token", null, null, string.Join(", ", names.Take(5)), names.Count, false);
            foreach (var property in n.Properties.Where(p => TextProperty(p.Key)))
                if (Match("text", property.Key, Text(property.Value), Editable(property.Key)) is { } text) yield return text;
            foreach (var v in variants[n.Id].Where(x => TextProperty(x.Override.Property)))
                if (Match("text", v.Override.Property, Text(v.Override.Value), Editable(v.Override.Property), v.Variant) is { } text) yield return text;
        }
    }
    public static DocumentStructure Replace(DocumentStructure document, IReadOnlyList<DocumentSearchMatch> matches,
        string query, string replacement, bool sensitive)
    {
        var comparison = Comparison(sensitive);
        var byNode = matches.ToLookup(m => m.NodeId);
        var byVariant = matches.Where(m => m.VariantId is not null).ToLookup(m => m.VariantId!.Value);
        NodePropertyValue Change(NodePropertyValue value) => value switch
        {
            NodeStringValue text => new NodeStringValue(text.Value.Replace(query, replacement, comparison)),
            NodeRichTextValue rich => ReplaceRich(rich, query, replacement, comparison),
            _ => value
        };
        return document with
        {
            Nodes = document.Nodes.Select(n =>
            {
                var changes = byNode[n.Id].Where(m => m.VariantId is null).ToArray();
                if (changes.Length == 0) return n;
                var properties = n.Properties;
                foreach (var match in changes.Where(m => m.Field == "text")) properties = properties.SetItem(match.Property, Change(properties[match.Property]));
                return n with { Properties = properties, Name = changes.Any(m => m.Field == "name") ? n.Name!.Replace(query, replacement, comparison) : n.Name };
            }).ToArray(),
            Screens = document.Screens.Select(s => s with
            {
                Variants = s.Variants.Select(v => byVariant[v.Id].Any() ? v with
                { Overrides = v.Overrides.Select(o => byVariant[v.Id].Any(m => m.NodeId == o.NodeId && m.Property == o.Property) ? o with { Value = Change(o.Value) } : o).ToArray() } : v).ToArray()
            }).ToArray()
        };
    }
    private static NodePropertyValue ReplaceRich(NodeRichTextValue rich, string query, string replacement, StringComparison comparison)
    {
        var plain = rich.PlainText;
        if (plain.Replace(query, replacement, comparison) == plain) return rich;
        var output = new List<RichTextRun>();
        var offsets = new List<(int Start, int End, RichTextRun Run)>();
        var end = 0;
        foreach (var run in rich.Runs) { var start = end; end += run.Text.Length; offsets.Add((start, end, run)); }
        void Append(RichTextRun run, string value)
        {
            if (value.Length == 0) return;
            if (output.LastOrDefault() is { } last && last with { Text = "" } == run with { Text = "" })
                output[^1] = last with { Text = last.Text + value };
            else output.Add(run with { Text = value });
        }
        void Range(int start, int finish)
        {
            foreach (var (a, b, run) in offsets)
            {
                var lo = Math.Max(a, start); var hi = Math.Min(b, finish);
                if (lo < hi) Append(run, run.Text[(lo-a)..(hi-a)]);
            }
        }
        var position = 0;
        foreach (var match in Occurrences(plain, query, comparison))
        {
            Range(position, match);
            if (plain.AsSpan(match, query.Length).SequenceEqual(replacement.AsSpan()))
                Range(match, match + query.Length);
            else
                Append(offsets.First(o => o.Start <= match && match < o.End).Run, replacement);
            position = match + query.Length;
        }
        Range(position, end);
        return output.Count == 0 ? new NodeStringValue("") : new NodeRichTextValue(output);
    }
}
