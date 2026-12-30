using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record DocumentJsonExport(int SchemaVersion, long Revision,
    DocumentVersionMetadata? SavedVersion, DocumentStructure Document);
public sealed record DocumentJsonExportResult(string Code, byte[]? Content = null);

public interface IDocumentJsonExporter
{
    Task<DocumentJsonExportResult> ExportAsync(Guid documentId, long? revision, Guid? versionId,
        DocumentActor actor, CancellationToken cancellationToken = default);
}

// This format is independent of storage serializers and HTTP serializer settings.
public static class DocumentJsonFormat
{
    public const int SchemaVersion = 1;
    public const int MaxBytes = 16 * 1024 * 1024;
    internal const int MaxJsonDepth = 64;
    private const int MaxJsonValues = 100_000;
    public static JsonSerializerOptions CreateOptions() => new(JsonSerializerDefaults.Web)
    {
        AllowOutOfOrderMetadataProperties = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static byte[] Serialize(DocumentJsonExport export)
    {
        var value = JsonSerializer.SerializeToNode(export, CreateOptions())!;
        return JsonSerializer.SerializeToUtf8Bytes(Sort(value));
    }

    internal static JsonNode? ParseBoundedJson(byte[] bytes)
    {
        try
        {
            _ = new UTF8Encoding(false, true).GetCharCount(bytes);
            using var parsed = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
            var values = 0;
            bool Valid(JsonElement value)
            {
                if (++values > MaxJsonValues) return false;
                if (value.ValueKind == JsonValueKind.Object)
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    var ids = new HashSet<Guid>();
                    foreach (var property in value.EnumerateObject())
                        if (property.Name.Length > 1024 || !names.Add(property.Name) ||
                            Guid.TryParse(property.Name, out var id) && !ids.Add(id) || !Valid(property.Value)) return false;
                }
                if (value.ValueKind == JsonValueKind.Array)
                    foreach (var item in value.EnumerateArray()) if (!Valid(item)) return false;
                return value.ValueKind != JsonValueKind.String || value.GetString()!.Length <= 1024 * 1024;
            }
            if (parsed.RootElement.ValueKind != JsonValueKind.Object || !Valid(parsed.RootElement)) return null;
            return JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
        }
        catch (JsonException) { return null; }
        catch (DecoderFallbackException) { return null; }
    }

    // The portable schema uses assetId for binary references and coverAssetId for the cover.
    // Nullable assetId on external font faces is not a binary dependency.
    internal static bool HasAssetReference(JsonNode node) => node is JsonObject obj
        ? obj["assetId"] is JsonValue || obj["coverAssetId"] is JsonValue ||
            obj.Any(p => p.Value is { } value && HasAssetReference(value))
        : node is JsonArray array && array.Any(item => item is not null && HasAssetReference(item));

    internal static bool ExceedsTreeDepth(DocumentStructure document)
    {
        var nodes = document.Nodes.DistinctBy(n => n.Id).ToDictionary(n => n.Id);
        var pending = new Stack<(Guid Id, int Depth)>(document.Screens.SelectMany(s => s.ChildIds).Select(id => (id, 1)));
        var visited = new HashSet<Guid>();
        while (pending.TryPop(out var frame))
        {
            if (frame.Depth > DocumentStructureLimits.MaxTreeDepth) return true;
            if (visited.Add(frame.Id) && nodes.TryGetValue(frame.Id, out var node))
                foreach (var child in node.ChildIds) pending.Push((child, frame.Depth + 1));
        }
        return false;
    }

    private static JsonNode? Sort(JsonNode? value) => value switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new KeyValuePair<string, JsonNode?>(p.Key, Sort(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
        _ => value?.DeepClone()
    };
}

public sealed class DocumentJsonExporter(IDocumentAuthorization authorization, IDocumentStateReader reader,
    IDocumentVersionStore versions, INodeProfile profile) : IDocumentJsonExporter
{
    public async Task<DocumentJsonExportResult> ExportAsync(Guid documentId, long? revision, Guid? versionId,
        DocumentActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        // As with token export, Viewer export requires a policy that is not yet represented.
        if (string.IsNullOrWhiteSpace(actor.Id) ||
            !await authorization.CanEditAsync(actor, documentId, cancellationToken)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || versionId == Guid.Empty) return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        if (revision.HasValue && versionId.HasValue) return new("INVALID_QUERY");

        DocumentState state;
        DocumentVersionMetadata? metadata = null;
        if (versionId is { } savedId)
        {
            var read = await versions.ReadVersionAsync(documentId, savedId, cancellationToken);
            if (read.Version is not { } saved) return new(read.Code);
            state = saved.Snapshot;
            if (saved.Id != savedId) return new("INVALID_VERSION");
            metadata = new(saved.Id, saved.Name, saved.Timestamp, saved.AuthorId, state.Revision);
        }
        else
        {
            var read = await reader.ReadAsync(documentId, revision, cancellationToken);
            if (read.State is not { } current) return new(read.Code);
            state = current;
        }
        if (state.Document.Id != documentId || state.Revision < 0 ||
            revision.HasValue && state.Revision != revision.Value) return new("INVALID_DOCUMENT");
        if (PortableUiProfileResolver.Validate(state.Document.Profile, profile) is { } profileError)
            return new(profileError.Code);
        try
        {
            var content = DocumentJsonFormat.Serialize(new(DocumentJsonFormat.SchemaVersion, state.Revision, metadata, state.Document));
            if (content.Length > DocumentJsonFormat.MaxBytes ||
                DocumentJsonFormat.ParseBoundedJson(content) is not { } parsed ||
                DocumentJsonFormat.ExceedsTreeDepth(state.Document)) return new("EXPORT_TOO_LARGE");
            // Standalone JSON retains the manifest; reopening requires the container's content.
            if (!DocumentAssetValidator.IsValid(state.Document.Assets) ||
                state.Document.Assets.Count == 0 && DocumentJsonFormat.HasAssetReference(parsed["document"]!)) return new("EXPORT_DEPENDENCY_UNAVAILABLE");
            cancellationToken.ThrowIfCancellationRequested();
            return new("OK", content);
        }
        catch (NotSupportedException) { return new("EXPORT_UNSUPPORTED_DATA"); }
        catch (JsonException) { return new("EXPORT_UNSUPPORTED_DATA"); }
        catch (ArgumentException) { return new("EXPORT_UNSUPPORTED_DATA"); }
    }

}
