using FigVam.Domain.Tokens;

namespace FigVam.Domain.Documents;

// Folder identity is the canonical slash-separated path in a resource namespace.
public sealed record ResourceFolderState(IReadOnlyList<string> Tokens, IReadOnlyList<string> Images);
public sealed record ResourceFolderNode(string Path, int ResourceCount, IReadOnlyList<ResourceFolderNode> Children);
public sealed record ResourceFolderEditResult(string Code, DocumentStructure? Document = null, Guid[]? AffectedIds = null);

public static class ResourceFolders
{
    public const string Tokens = "tokens";
    public const string Images = "images";
    public const string InvalidPathMessage = "Use nonempty path segments without surrounding spaces, at most 256 characters in total (for example Folder/Item).";
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    public static bool IsKind(string? kind) => kind is Tokens or Images;
    public static IReadOnlyList<string> Explicit(DocumentStructure doc, string kind) =>
        (kind == Tokens ? doc.ResourceFolders?.Tokens : doc.ResourceFolders?.Images) ?? [];
    public static DocumentStructure SetExplicit(DocumentStructure doc, string kind, IReadOnlyList<string> paths)
    {
        var tokens = kind == Tokens ? paths : Explicit(doc, Tokens);
        var images = kind == Images ? paths : Explicit(doc, Images);
        return doc with { ResourceFolders = tokens.Count == 0 && images.Count == 0 ? null : new(tokens, images) };
    }
    public static string[] Segments(string name, string kind) => kind == Tokens ? name.Split('.', '/') : name.Split('/');
    public static string Canonical(string name, string kind) => string.Join("/", Segments(name, kind));
    public static string Parent(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
    public static string Leaf(string path) => path[(path.LastIndexOf('/') + 1)..];
    public static string Join(string parent, string leaf) => parent.Length == 0 ? leaf : parent + "/" + leaf;
    public static bool Below(string path, string folder) => folder.Length == 0 ? path.Length > 0 :
        path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
    private static bool AtOrBelow(string path, string folder) => Comparer.Equals(path, folder) || Below(path, folder);
    public static bool ValidName(string? name, string kind) => name is { Length: > 0 and <= 256 } &&
        !name.Any(c => char.IsControl(c) || c == '\\') &&
        Segments(name, kind).All(s => s.Length > 0 && s.Trim() == s && s is not ("." or ".."));
    public static bool ValidFolder(string? path, string kind) => ValidName(path, Images) &&
        (kind != Tokens || !path!.Contains('.'));
    public static bool ValidState(ResourceFolderState? state) => state is null ||
        ValidPaths(state.Tokens, Tokens) && ValidPaths(state.Images, Images);
    private static bool ValidPaths(IReadOnlyList<string>? paths, string kind) =>
        paths is { Count: <= 4096 } && paths.All(path => ValidFolder(path, kind)) &&
        paths.Distinct(Comparer).Count() == paths.Count;

    private static Dictionary<Guid, string> Names(DocumentStructure document, string kind) => kind == Tokens
        ? document.Tokens.ToDictionary(t => t.Id, t => t.Name)
        : document.Assets.Where(a => DocumentAssetValidator.IsImageContentType(a.ContentType))
            .ToDictionary(a => a.Id, ImageAssetNames.EffectiveName);

    private static HashSet<string> Paths(IEnumerable<string> names, IEnumerable<string> explicitPaths, string kind)
    {
        var paths = new HashSet<string>(Comparer);
        void Add(string path)
        {
            while (path.Length > 0 && paths.Add(path)) path = Parent(path);
        }
        foreach (var name in names.Where(n => ValidName(n, kind))) Add(Parent(Canonical(name, kind)));
        foreach (var path in explicitPaths.Where(p => ValidFolder(p, kind))) Add(path);
        return paths;
    }

    public static ResourceFolderNode Tree(DocumentStructure document, string kind)
    {
        var names = Names(document, kind).Values.Select(n => Canonical(n, kind)).ToArray();
        var paths = Paths(Names(document, kind).Values, Explicit(document, kind), kind);
        var children = paths.ToLookup(Parent, Comparer);
        ResourceFolderNode Node(string path) => new(path, names.Count(n => Below(n, path)),
            children[path].OrderBy(p => p, Comparer).Select(Node).ToArray());
        return Node("");
    }

    // Only introduced conflicts are rejected: historical conflicts remain readable
    // and may be corrected one at a time without rewriting unrelated names.
    public static bool IntroducesConflicts(DocumentStructure before, DocumentStructure after, string kind)
    {
        var previous = Conflicts(Names(before, kind), Explicit(before, kind), kind);
        return Conflicts(Names(after, kind), Explicit(after, kind), kind).Except(previous).Any();
    }
    private static HashSet<string> Conflicts(Dictionary<Guid, string> names, IReadOnlyList<string> explicitPaths, string kind)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var byPath = names.GroupBy(p => Canonical(p.Value, kind), Comparer).ToDictionary(g => g.Key, g => g.ToArray(), Comparer);
        var folders = Paths(names.Values, explicitPaths, kind);
        foreach (var item in names)
        {
            var path = Canonical(item.Value, kind);
            if (!ValidName(item.Value, kind)) result.Add("invalid:" + item.Key + ":" + item.Value);
            if (folders.Contains(path)) result.Add("folder:" + item.Key + ":" + path.ToUpperInvariant());
            foreach (var peer in byPath[path].Where(p => p.Key.CompareTo(item.Key) > 0))
                result.Add("duplicate:" + item.Key + ":" + peer.Key + ":" + path.ToUpperInvariant());
        }
        return result;
    }

    public static ResourceFolderEditResult Edit(DocumentStructure document, string kind, string action,
        string? source, string? destination, IReadOnlyList<Guid>? resourceIds = null, bool promote = false)
    {
        ResourceFolderEditResult Reject(string code) => new(code);
        if (!IsKind(kind)) return Reject("INVALID_RESOURCE_KIND");
        var names = Names(document, kind);
        var explicitPaths = Explicit(document, kind).ToList();
        var folders = Paths(names.Values, explicitPaths, kind);
        var changed = new Dictionary<Guid, string>();
        bool Exists(string? path) => path is not null && (path == "" || ValidFolder(path, kind) && folders.Contains(path));
        bool Rename(Guid id, string canonical, string? originalSuffix = null)
        {
            var original = names[id];
            var separator = kind == Tokens && !original.Contains('/') ? '.' : '/';
            var name = canonical.Replace('/', separator) + (originalSuffix ?? "");
            if (!ValidName(name, kind)) return false;
            if (name != original) changed[id] = name;
            return true;
        }
        bool Rebase(string oldPath, string target)
        {
            string NewPath(string path) => Comparer.Equals(path, oldPath) ? target : Join(target, path[(oldPath.Length + 1)..]);
            foreach (var item in names)
            {
                var path = Canonical(item.Value, kind);
                if (Below(path, oldPath))
                {
                    var suffix = item.Value[oldPath.Length..];
                    if (target.Length == 0) suffix = suffix[1..];
                    if (!Rename(item.Key, target, suffix)) return false;
                }
            }
            explicitPaths = explicitPaths.Where(p => !AtOrBelow(p, oldPath))
                .Concat(explicitPaths.Where(p => AtOrBelow(p, oldPath)).Select(NewPath).Where(p => p.Length != 0)).ToList();
            return true;
        }

        switch (action)
        {
            case "create":
                if (!ValidFolder(destination, kind) || !Exists(Parent(destination!))) return Reject("INVALID_RESOURCE_PATH");
                if (folders.Contains(destination!)) return Reject("RESOURCE_FOLDER_CONFLICT");
                explicitPaths.Add(destination!);
                break;
            case "move-resources":
                if (!Exists(destination)) return Reject("RESOURCE_FOLDER_NOT_FOUND");
                if (resourceIds is not { Count: > 0 } || resourceIds.Distinct().Count() != resourceIds.Count ||
                    resourceIds.Any(id => !names.ContainsKey(id))) return Reject("RESOURCE_NOT_FOUND");
                foreach (var id in resourceIds)
                {
                    var path = Canonical(names[id], kind);
                    if (Comparer.Equals(Parent(path), destination)) continue;
                    if (!Rename(id, Join(destination!, Leaf(path)))) return Reject("INVALID_RESOURCE_PATH");
                }
                break;
            case "rename":
            case "move-folder":
                if (string.IsNullOrEmpty(source) || !Exists(source)) return Reject("RESOURCE_FOLDER_NOT_FOUND");
                string target;
                if (action == "rename")
                {
                    if (!ValidFolder(destination, kind) || !Comparer.Equals(Parent(source), Parent(destination!)))
                        return Reject("INVALID_RESOURCE_PATH");
                    target = destination!;
                }
                else
                {
                    if (!Exists(destination)) return Reject("RESOURCE_FOLDER_NOT_FOUND");
                    if (AtOrBelow(destination!, source)) return Reject("INVALID_RESOURCE_PATH");
                    target = Join(destination!, Leaf(source));
                }
                if (source == target) return Reject("RESOURCE_FOLDER_NO_CHANGE");
                if (!ValidFolder(target, kind)) return Reject("INVALID_RESOURCE_PATH");
                if (folders.Contains(target) && !Comparer.Equals(source, target)) return Reject("RESOURCE_FOLDER_CONFLICT");
                if (!Rebase(source, target)) return Reject("INVALID_RESOURCE_PATH");
                break;
            case "delete":
                if (string.IsNullOrEmpty(source) || !Exists(source)) return Reject("RESOURCE_FOLDER_NOT_FOUND");
                var nonEmpty = names.Values.Any(n => Below(Canonical(n, kind), source)) || folders.Any(p => Below(p, source));
                if (nonEmpty && !promote) return Reject("RESOURCE_FOLDER_NOT_EMPTY");
                var parent = Parent(source);
                // Promotion must not implicitly merge a child folder with a sibling.
                if (folders.Any(p => Comparer.Equals(Parent(p), source) && folders.Contains(Join(parent, Leaf(p)))))
                    return Reject("RESOURCE_FOLDER_CONFLICT");
                explicitPaths.RemoveAll(p => Comparer.Equals(p, source));
                if (!Rebase(source, parent)) return Reject("INVALID_RESOURCE_PATH");
                break;
            default:
                return Reject("INVALID_RESOURCE_ACTION");
        }
        var next = SetExplicit(document, kind, explicitPaths.OrderBy(p => p, Comparer).ToArray());
        if (!ValidState(next.ResourceFolders)) return Reject("INVALID_RESOURCE_PATH");
        next = kind == Tokens
            ? next with { Tokens = document.Tokens.Select(t => changed.TryGetValue(t.Id, out var name) ? t with { Name = name } : t).ToArray() }
            : next with { Assets = document.Assets.Select(a => changed.TryGetValue(a.Id, out var name) ? a with { Name = name } : a).ToArray() };
        if (IntroducesConflicts(document, next, kind)) return Reject("RESOURCE_FOLDER_CONFLICT");
        return new("OK", next, changed.Keys.ToArray());
    }
}
