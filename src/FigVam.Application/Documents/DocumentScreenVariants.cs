using System.Collections.Immutable;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

public sealed record AddScreenVariantCommand(Guid DocumentId, Guid CommandId, Guid ScreenId, Guid VariantId, string Name, ViewportWidthRange? WidthRange = null) : IDocumentCommand;
public sealed record SetScreenVariantOverrideCommand(Guid DocumentId, Guid CommandId, Guid ScreenId, Guid VariantId, Guid NodeId, string Property, NodePropertyValue Value) : IDocumentCommand;
public sealed record RemoveScreenVariantOverrideCommand(Guid DocumentId, Guid CommandId, Guid ScreenId, Guid VariantId, Guid NodeId, string Property, long? ExpectedRevision = null) : IDocumentCommand;
public sealed record SetScreenVariantPropertiesCommand(Guid DocumentId, Guid CommandId, Guid ScreenId, Guid VariantId,
    Guid NodeId, IReadOnlyDictionary<string, NodePropertyValue> Properties, long ExpectedRevision, Guid? HistoryGroupId = null) : IDocumentCommand;
public sealed record EditScreenBreakpointCommand(Guid DocumentId, Guid CommandId, Guid ScreenId, Guid VariantId,
    string? Name, ViewportWidthRange? WidthRange, long ExpectedRevision) : IDocumentCommand;
public sealed record ScreenVariantChanged(Guid ScreenId, ScreenVariant Variant, string Operation) : DocumentEvent;

internal sealed partial class DocumentCommandOperations
{
    public Task<CommandResult> HandleAsync(AddScreenVariantCommand c, DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeScreenVariant(c.DocumentId, c.CommandId, c.ScreenId, c.VariantId, c.Name, null, null, null, "ADD_SCREEN_VARIANT", actor, cancellationToken, widthRange: c.WidthRange);
    public Task<CommandResult> HandleAsync(SetScreenVariantOverrideCommand c, DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeScreenVariant(c.DocumentId, c.CommandId, c.ScreenId, c.VariantId, null, c.NodeId, c.Property, c.Value, "SET_SCREEN_VARIANT_OVERRIDE", actor, cancellationToken);
    public Task<CommandResult> HandleAsync(RemoveScreenVariantOverrideCommand c, DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeScreenVariant(c.DocumentId, c.CommandId, c.ScreenId, c.VariantId, null, c.NodeId, c.Property, null, "REMOVE_SCREEN_VARIANT_OVERRIDE", actor, cancellationToken, c.ExpectedRevision);
    public Task<CommandResult> HandleAsync(SetScreenVariantPropertiesCommand c, DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeScreenVariant(c.DocumentId, c.CommandId, c.ScreenId, c.VariantId, null, c.NodeId, null, null, "SET_SCREEN_VARIANT_PROPERTIES", actor, cancellationToken, c.ExpectedRevision, c.Properties, c.HistoryGroupId);

    public Task<CommandResult> HandleAsync(EditScreenBreakpointCommand c, DocumentActor actor, CancellationToken cancellationToken = default)
        => ChangeScreenVariant(c.DocumentId, c.CommandId, c.ScreenId, c.VariantId, c.Name, null, null, null,
            c.WidthRange is null ? "DELETE_SCREEN_BREAKPOINT" : "EDIT_SCREEN_BREAKPOINT", actor, cancellationToken, c.ExpectedRevision, widthRange: c.WidthRange);

    private async Task<CommandResult> ChangeScreenVariant(Guid documentId, Guid commandId, Guid screenId, Guid variantId,
        string? name, Guid? nodeId, string? property, NodePropertyValue? value, string operation, DocumentActor actor, CancellationToken ct,
        long? expectedRevision = null, IReadOnlyDictionary<string, NodePropertyValue>? properties = null, Guid? historyGroupId = null, ViewportWidthRange? widthRange = null)
    {
        CommandResult Result(string code, long? revision = null, string? explanation = null) => new(documentId, commandId, code, revision,
            actor.Id, null, DateTimeOffset.UtcNow, ScreenId: screenId, NodeId: nodeId, Explanation: explanation, Property: property,
            AffectedIds: code == "ACCEPTED" ? new Guid?[] { screenId, variantId, nodeId }.OfType<Guid>().ToArray() : null) { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id)) return Result("FORBIDDEN");
        if (documentId == Guid.Empty || commandId == Guid.Empty) return Result("INVALID_ID");
        return await execution.ExecuteAsync(documentId, commandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (expectedRevision is < 0) return new(Result("INVALID_REVISION"), null);
            if (expectedRevision is not null && state.Revision != expectedRevision) return new(Result("REVISION_CONFLICT"), null);
            if (screenId == Guid.Empty || variantId == Guid.Empty || nodeId == Guid.Empty) return new(Result("INVALID_ID"), null);
            var screen = state.Document.Screens.FirstOrDefault(s => s.Id == screenId);
            if (screen is null) return new(Result("SCREEN_NOT_FOUND"), null);
            var variant = screen.Variants.FirstOrDefault(v => v.Id == variantId);
            if (operation == "ADD_SCREEN_VARIANT")
            {
                if (variant is not null) return new(Result("DUPLICATE_ID"), null);
                variant = new(variantId, name!, []) { WidthRange = widthRange };
            }
            else if (operation is "EDIT_SCREEN_BREAKPOINT" or "DELETE_SCREEN_BREAKPOINT")
            {
                if (variant?.WidthRange is null) return new(Result("SCREEN_VARIANT_NOT_FOUND"), null);
                if (operation == "EDIT_SCREEN_BREAKPOINT")
                    variant = variant with { Name = name!, WidthRange = widthRange };
            }
            else
            {
                if (variant is null) return new(Result("SCREEN_VARIANT_NOT_FOUND"), null);
                var target = state.Document.Nodes.FirstOrDefault(n => n.Id == nodeId);
                if (target is null) return new(Result("NODE_NOT_FOUND"), null);
                if (ProfileFor(state.Document) is VisualNodeProfile iconProfile &&
                    iconProfile.IsUnknownIcon(target.Kind, "iconName",
                        properties?.GetValueOrDefault("iconName") ?? (property == "iconName" ? value : null)))
                    return new(UnknownIcon(Result("INVALID_PROPERTY_VALUE", explanation: "Unknown Lucide icon; use list_icons.")), null);
                var currentProperties = target.Properties.SetItems(variant.Overrides.Where(o => o.NodeId == nodeId)
                    .Select(o => KeyValuePair.Create(o.Property, o.Value)));
                if (operation == "SET_SCREEN_VARIANT_PROPERTIES")
                {
                    if (properties is null || properties.Count is < 1 or > 100 ||
                        properties.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null))
                        return new(Result("INVALID_PROPERTY_VALUE"), null);
                    var edits = DefaultRotationOrigin(ProfileFor(state.Document), target.Kind,
                        properties.ToImmutableSortedDictionary(StringComparer.Ordinal));
                    if (AppearancePrecedence.FindMaskedWrite(currentProperties, edits) is { } masked)
                        return new(Result("INVALID_PROPERTY_VALUE", explanation: masked.Message) with { Property = masked.Property }, null);
                    var items = variant.Overrides.Where(o => o.NodeId != nodeId || !edits.ContainsKey(o.Property)).ToList();
                    items.AddRange(edits.Select(entry => new ScreenPropertyOverride(nodeId!.Value, entry.Key, entry.Value)));
                    variant = variant with { Overrides = items.OrderBy(o => o.NodeId).ThenBy(o => o.Property, StringComparer.Ordinal).ToArray() };
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(property)) return new(Result("UNSUPPORTED_PROPERTY"), null);
                    if (operation == "REMOVE_SCREEN_VARIANT_OVERRIDE" && !variant.Overrides.Any(o => o.NodeId == nodeId && o.Property == property)) return new(Result("VARIANT_OVERRIDE_NOT_FOUND"), null);
                    if (operation == "SET_SCREEN_VARIANT_OVERRIDE" && value is null) return new(Result("INVALID_PROPERTY_TYPE"), null);
                    var edits = value is null
                        ? ImmutableSortedDictionary.Create<string, NodePropertyValue>(StringComparer.Ordinal)
                        : DefaultRotationOrigin(ProfileFor(state.Document), target.Kind,
                            ImmutableSortedDictionary.Create<string, NodePropertyValue>(StringComparer.Ordinal).Add(property, value));
                    if (AppearancePrecedence.FindMaskedWrite(currentProperties, edits) is { } masked)
                        return new(Result("INVALID_PROPERTY_VALUE", explanation: masked.Message) with { Property = masked.Property }, null);
                    var items = variant.Overrides.Where(o => o.NodeId != nodeId ||
                        o.Property != property && !edits.ContainsKey(o.Property) &&
                        !(value is null && property == "rotation" && o.Property == "rotationOrigin")).ToList();
                    items.AddRange(edits.Select(entry => new ScreenPropertyOverride(nodeId!.Value, entry.Key, entry.Value)));
                    variant = variant with { Overrides = items.OrderBy(o => o.NodeId).ThenBy(o => o.Property, StringComparer.Ordinal).ToArray() };
                }
            }
            var changed = operation == "DELETE_SCREEN_BREAKPOINT"
                ? ScreenVariantEditor.Remove(state.Document, screenId, variant.Id) : ScreenVariantEditor.Set(state.Document, screenId, variant);
            if (DocumentStructureValidator.Validate(changed, profile).FirstOrDefault() is { } invalid)
                return new(Result(invalid.Code == "duplicate-id" ? "DUPLICATE_ID" : invalid.Code, explanation: invalid.Message), null);
            var next = new DocumentState(changed, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision), next, new ScreenVariantChanged(screenId, variant, operation), HistoryGroupId: historyGroupId);
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, documentId, ct) ? null : Result("FORBIDDEN"));
    }
}

public sealed record ScreenVariantsResponse(Guid DocumentId, long Revision, Guid ScreenId, IReadOnlyList<ScreenVariant> Items, int Offset, int Limit, int Total);
public sealed record ScreenVariantsResult(string Code, ScreenVariantsResponse? Response = null);
public interface IDocumentScreenVariantQueries
{
    Task<ScreenVariantsResult> ReadAsync(Guid documentId, Guid screenId, Guid? variantId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default);
}
public sealed class DocumentScreenVariantQueries(IDocumentAuthorization authorization, IDocumentStateReader reader) : IDocumentScreenVariantQueries
{
    public async Task<ScreenVariantsResult> ReadAsync(Guid documentId, Guid screenId, Guid? variantId, long? revision, int offset, int limit, DocumentActor actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanReadAsync(actor, documentId, ct)) return new("FORBIDDEN");
        if (documentId == Guid.Empty || screenId == Guid.Empty || variantId == Guid.Empty) return new("INVALID_ID");
        if (revision < 0) return new("INVALID_REVISION");
        if (offset < 0 || limit is < 1 or > 100) return new("INVALID_QUERY");
        var read = await reader.ReadAsync(documentId, revision, ct);
        if (read.State is not { } state) return new(read.Code);
        if (!read.Model!.ScreensById.TryGetValue(screenId, out var screen)) return new("SCREEN_NOT_FOUND");
        var items = screen.Variants.Where(v => variantId is null || v.Id == variantId).ToArray();
        if (variantId is not null && items.Length == 0) return new("SCREEN_VARIANT_NOT_FOUND");
        return new("OK", new(documentId, state.Revision, screenId, items.Skip(offset).Take(limit).ToArray(), offset, limit, items.Length));
    }
}
