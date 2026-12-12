using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using FigVam.Domain.Documents;

namespace FigVam.Domain.Preview;

// Paths through record collections use stable keys, never projected indices.
public sealed record RuntimeCollectionAddress(Guid DatasetId, IReadOnlyList<RuntimeCollectionParent> Parents,
    IReadOnlyList<DataPathSegment> Path, string KeyField)
{
    internal static RuntimeCollectionAddress? From(NodeRepeater config, RepeaterItemContext? parent)
    {
        if (config.ItemKey is not { } field) return null;
        if (!config.UseParentItem) return new(config.DatasetId, [], config.Items.Path, field);
        if (parent?.RuntimeAddress is not { } item) return null;
        var collection = item.Collection;
        return new(collection.DatasetId, [.. collection.Parents,
            new RuntimeCollectionParent(collection.Path, collection.KeyField, item.Key)], config.Items.Path, field);
    }
}
public sealed record RuntimeCollectionParent(IReadOnlyList<DataPathSegment> Path, string KeyField, string Key);
public sealed record RuntimeItemAddress(RuntimeCollectionAddress Collection, string Key);
public sealed record RuntimeFieldChange(IReadOnlyList<DataPathSegment> Path, PrototypeValue Value);
public sealed record RuntimeDatasetInsertion(RuntimeDatasetState State, string Key);

// An immutable snapshot of changed fixtures. Only touched datasets are parsed
// and copied. No authoring mutation, shared JsonNode or mutable transaction escapes.
public sealed class RuntimeDatasetState
{
    private readonly IReadOnlyDictionary<Guid, string> authored;
    private readonly IReadOnlyDictionary<Guid, string> changed;

    public RuntimeDatasetState(IReadOnlyDictionary<Guid, string> fixtures)
        : this(new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(fixtures)),
            new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>())) { }

    private RuntimeDatasetState(IReadOnlyDictionary<Guid, string> authored, IReadOnlyDictionary<Guid, string> changed)
        => (this.authored, this.changed) = (authored, changed);

    public bool HasChanges => changed.Count != 0;
    public string? Fixture(Guid datasetId) => changed.GetValueOrDefault(datasetId) ?? authored.GetValueOrDefault(datasetId);
    public IReadOnlyDictionary<Guid, string> ChangedFixtures => changed;

    public DocumentStructure Project(DocumentStructure document)
    {
        if (!HasChanges) return document;
        return document with { Datasets = document.Datasets.Select(dataset =>
            changed.TryGetValue(dataset.Id, out var fixture) ? dataset with { FixtureJson = fixture } : dataset).ToArray() };
    }

    internal RuntimeDatasetState Rebase(IReadOnlyDictionary<Guid, string> fixtures)
    {
        foreach (var id in changed.Keys)
            if (fixtures.GetValueOrDefault(id) != authored.GetValueOrDefault(id))
                throw Error("PREVIEW_REVISION_CONFLICT", "The authored fixture of an edited dataset has changed.");
        return new(new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(fixtures)), changed);
    }

    public RuntimeDatasetState Reset(Guid datasetId)
    {
        RequireFixture(datasetId);
        if (!changed.ContainsKey(datasetId)) return this;
        var next = new Dictionary<Guid, string>(changed);
        next.Remove(datasetId);
        return new(authored, new ReadOnlyDictionary<Guid, string>(next));
    }

    public JsonElement Read(RuntimeItemAddress target)
        => JsonSerializer.SerializeToElement(Find(Resolve(Parse(target.Collection.DatasetId), target.Collection), target.Collection.KeyField, target.Key));

    public RuntimeDatasetState Update(IReadOnlyList<RuntimeItemAddress> targets, IReadOnlyList<RuntimeFieldChange> changes)
    {
        if (targets.Count == 0 || changes.Count == 0) throw Error("INVALID_ITEM_PATH", "No records or fields were specified.");
        var transaction = new Transaction(this);
        foreach (var target in targets)
        {
            var item = Find(Resolve(transaction.Root(target.Collection.DatasetId), target.Collection), target.Collection.KeyField, target.Key);
            foreach (var change in changes)
            {
                ValidatePath(change.Path, true);
                if (change.Path[0] is DataProperty property && property.Name == target.Collection.KeyField)
                    throw Error("ITEM_KEY_IMMUTABLE", "The stable key cannot be changed.");
                // Only object properties can be edited. Arrays are edited using
                // stable collection operations, not through positional field paths.
                var owner = Follow(item, change.Path.Take(change.Path.Count - 1)) as JsonObject
                    ?? throw Error("INVALID_ITEM_PATH", "The field parent must be an object.");
                var field = ((DataProperty)change.Path[^1]).Name;
                if (!owner.TryGetPropertyValue(field, out var previous))
                    throw Error("INVALID_ITEM_PATH", "The field does not exist.");
                var value = change.Value.Validate();
                if (previous is not null && !Matches(previous.GetValueKind(), value.Type))
                    throw Error("ITEM_VALUE_TYPE_MISMATCH", "The new value has an incompatible type.");
                owner[field] = ToJson(value);
            }
        }
        return transaction.Commit();
    }

    public RuntimeDatasetInsertion Insert(RuntimeCollectionAddress target, IReadOnlyDictionary<string, PrototypeValue> fields)
    {
        var transaction = new Transaction(this);
        var array = Resolve(transaction.Root(target.DatasetId), target);
        var item = new JsonObject();
        foreach (var (name, value) in fields)
        {
            ValidatePath([new DataProperty(name)], true);
            item[name] = ToJson(value.Validate());
        }
        if (!item.ContainsKey(target.KeyField)) item[target.KeyField] = Guid.NewGuid().ToString("N");
        var key = Key(item, target.KeyField);
        EnsureUnique(array, target.KeyField, key);
        if (array.Count >= DataBindingEvaluator.MaxRepeaterItems)
            throw Error("DATA_REPEATER_LIMIT", "The collection exceeds the record limit.");
        array.Add(item);
        return new(transaction.Commit(), key);
    }

    public RuntimeDatasetState Remove(IReadOnlyList<RuntimeItemAddress> targets)
    {
        if (targets.Count == 0) throw Error("ITEM_NOT_FOUND", "No records were specified.");
        var transaction = new Transaction(this);
        foreach (var target in targets)
        {
            var array = Resolve(transaction.Root(target.Collection.DatasetId), target.Collection);
            array.Remove(Find(array, target.Collection.KeyField, target.Key));
        }
        return transaction.Commit();
    }

    // beforeKey refers to the destination's original stable identity; null appends.
    public RuntimeDatasetState Move(RuntimeItemAddress source, RuntimeCollectionAddress destination, string? beforeKey = null)
    {
        if (!string.Equals(source.Collection.KeyField, destination.KeyField, StringComparison.Ordinal))
            throw Error("INVALID_ITEM_MOVE", "The source and destination key fields differ.");
        var transaction = new Transaction(this);
        var from = Resolve(transaction.Root(source.Collection.DatasetId), source.Collection);
        var to = Resolve(transaction.Root(destination.DatasetId), destination);
        var item = Find(from, source.Collection.KeyField, source.Key);
        for (JsonNode? ancestor = to; ancestor is not null; ancestor = ancestor.Parent)
            if (ReferenceEquals(ancestor, item)) throw Error("INVALID_ITEM_MOVE", "A record cannot move into itself.");
        if (!ReferenceEquals(from, to))
        {
            EnsureUnique(to, destination.KeyField, source.Key);
            if (to.Count >= DataBindingEvaluator.MaxRepeaterItems)
                throw Error("DATA_REPEATER_LIMIT", "The collection exceeds the record limit.");
        }
        var before = beforeKey is null ? null : Find(to, destination.KeyField, beforeKey);
        if (ReferenceEquals(before, item)) return this;
        from.Remove(item);
        to.Insert(before is null ? to.Count : to.IndexOf(before), item);
        return transaction.Commit();
    }

    private string RequireFixture(Guid id) => Fixture(id) ??
        throw Error("INVALID_COLLECTION_TARGET", "The dataset does not exist.");
    private JsonNode Parse(Guid id) => JsonNode.Parse(RequireFixture(id)) ??
        throw Error("INVALID_COLLECTION_TARGET", "The dataset root is null.");

    private sealed class Transaction(RuntimeDatasetState state)
    {
        private readonly Dictionary<Guid, JsonNode> roots = [];
        public JsonNode Root(Guid id)
        {
            if (!roots.TryGetValue(id, out var root)) roots[id] = root = state.Parse(id);
            return root;
        }
        public RuntimeDatasetState Commit()
        {
            var next = new Dictionary<Guid, string>(state.changed);
            foreach (var (id, root) in roots)
            {
                var fixture = root.ToJsonString();
                if (!DatasetValidator.IsValidFixture(fixture))
                    throw Error("DATASET_RUNTIME_LIMIT", "The runtime dataset exceeds its fixture budget.");
                next[id] = fixture;
            }
            if (next.Values.Sum(value => (long)System.Text.Encoding.UTF8.GetByteCount(value)) > DatasetValidator.MaxDocumentFixtureBytes)
                throw Error("DATASET_RUNTIME_LIMIT", "Runtime datasets exceed their aggregate budget.");
            return new(state.authored, new ReadOnlyDictionary<Guid, string>(next));
        }
    }

    private static JsonArray Resolve(JsonNode root, RuntimeCollectionAddress address)
    {
        if (address.Parents.Count > 8) throw Error("INVALID_COLLECTION_TARGET", "Nested collection depth exceeded.");
        JsonNode current = root;
        foreach (var parent in address.Parents)
        {
            var array = ResolveArray(current, parent.Path, parent.KeyField);
            current = Find(array, parent.KeyField, parent.Key);
        }
        return ResolveArray(current, address.Path, address.KeyField);
    }

    private static JsonArray ResolveArray(JsonNode root, IReadOnlyList<DataPathSegment> path, string keyField)
    {
        ValidatePath(path, false);
        ValidatePath([new DataProperty(keyField)], true);
        var array = Follow(root, path) as JsonArray ??
            throw Error("INVALID_COLLECTION_TARGET", "The collection path does not resolve to an array.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array)
            if (!keys.Add(Key(item, keyField))) throw Error("DUPLICATE_ITEM_KEY", "Collection keys are not unique.");
        return array;
    }

    private static void ValidatePath(IReadOnlyList<DataPathSegment> path, bool field)
    {
        if (DataBindingEvaluator.Validate(new DataBinding(path)) is not null ||
            field && (path.Count == 0 || path.Any(p => p is not DataProperty)))
            throw Error("INVALID_ITEM_PATH", "The item path is invalid.");
    }

    private static JsonNode? Follow(JsonNode? value, IEnumerable<DataPathSegment> path)
    {
        foreach (var segment in path)
            value = segment switch
            {
                DataProperty p when value is JsonObject obj && obj.TryGetPropertyValue(p.Name, out var child) => child,
                DataIndex i when value is JsonArray array && i.Index < array.Count => array[i.Index],
                _ => throw Error("INVALID_ITEM_PATH", "The path does not exist.")
            };
        return value;
    }

    private static string Key(JsonNode? item, string field)
        => item is JsonObject obj && obj[field] is { } value &&
            NodeRepeaterEvaluator.CanonicalKey(JsonSerializer.SerializeToElement(value)) is { } key
            ? key : throw Error("INVALID_ITEM_KEY", "A record requires a valid stable key.");

    private static JsonObject Find(JsonArray array, string field, string key)
        => array.FirstOrDefault(item => Key(item, field) == key) as JsonObject ??
            throw Error("ITEM_NOT_FOUND", "The stable record key does not exist.");

    private static void EnsureUnique(JsonArray array, string field, string key)
    {
        if (array.Any(item => Key(item, field) == key))
            throw Error("DUPLICATE_ITEM_KEY", "The stable key already exists.");
    }

    private static bool Matches(JsonValueKind kind, PrototypeValueType type) => type switch
    {
        PrototypeValueType.String => kind == JsonValueKind.String,
        PrototypeValueType.Number => kind == JsonValueKind.Number,
        PrototypeValueType.Boolean => kind is JsonValueKind.True or JsonValueKind.False,
        _ => false
    };

    private static JsonNode? ToJson(PrototypeValue value) => value.Type switch
    {
        PrototypeValueType.String => JsonValue.Create(value.String),
        PrototypeValueType.Number => JsonValue.Create(value.Number),
        PrototypeValueType.Boolean => JsonValue.Create(value.Boolean),
        _ => throw Error("ITEM_VALUE_TYPE_MISMATCH", "Unsupported field type.")
    };

    private static BehaviorEvaluationException Error(string code, string message) => new(code, message);
}
