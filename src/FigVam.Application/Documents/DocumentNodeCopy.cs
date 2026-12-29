using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Application.Documents;

public sealed record CopyNodesCommand(Guid DocumentId, Guid CommandId, IReadOnlyList<Guid> NodeIds,
    Guid TargetParentId, IReadOnlyList<Guid> NewNodeIds, long ExpectedRevision, long? SourceRevision = null) : IDocumentCommand;

internal sealed partial class DocumentCommandOperations
{
    public async Task<CommandResult> HandleAsync(CopyNodesCommand command, DocumentActor actor, CancellationToken ct)
    {
        CommandResult Result(string code, long? revision = null, string? detail = null) =>
            new(command.DocumentId, command.CommandId, code, revision, actor.Id, null, DateTimeOffset.UtcNow,
                Explanation: detail) { Source = actor.Source };
        if (command.DocumentId == Guid.Empty || command.CommandId == Guid.Empty || command.TargetParentId == Guid.Empty)
            return Result("INVALID_ID");
        if (command.ExpectedRevision < 0 || command.SourceRevision < 0 || command.SourceRevision > command.ExpectedRevision)
            return Result("INVALID_REVISION");
        if (!await authorization.CanEditAsync(actor, command.DocumentId, ct)) return Result("FORBIDDEN");
        DocumentStructure? historical = null;
        string? historicalError = null;
        if (command.SourceRevision is long sourceRevision && sourceRevision != command.ExpectedRevision)
        {
            if (execution is not JournalCommandExecutionContext journal || journal.StateReader is not { } reader)
                return Result("REVISION_UNAVAILABLE");
            var read = await reader.ReadAsync(command.DocumentId, sourceRevision, ct);
            if (read.State is null) historicalError = read.Code;
            else historical = read.State.Document;
        }
        return await execution.ExecuteAsync(command.DocumentId, command.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (state.Revision != command.ExpectedRevision) return new(Result("REVISION_CONFLICT", state.Revision), null);
            if (historicalError is not null) return new(Result(historicalError, state.Revision), null);
            if (PortableUiProfileResolver.Resolve(state.Document.Profile, profile, out var selected) is { } error)
                return new(Result(error.Code), null);
            var outcome = NodeCopy.Apply(historical ?? state.Document, state.Document, selected!, command);
            if (outcome.Document is not { } updated) return new(Result(outcome.Code, state.Revision, outcome.Diagnostic?.Message), null);
            var next = new DocumentState(updated, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision) with { NodeId = command.NewNodeIds[0], AffectedIds = command.NewNodeIds },
                next, new BatchApplied(DocumentPatch.Between(state.Document, updated)));
        }, ct, authorize: async () => await authorization.CanEditAsync(actor, command.DocumentId, ct) ? null : Result("FORBIDDEN"));
    }
}

internal static class NodeCopy
{
    public static StructuralEditResult Apply(DocumentStructure source, DocumentStructure target, INodeProfile profile, CopyNodesCommand command)
    {
        if (command.NodeIds is not { Count: >= 1 and <= 128 } || command.NewNodeIds is null ||
            command.NodeIds.Count != command.NewNodeIds.Count || command.NodeIds.Distinct().Count() != command.NodeIds.Count ||
            command.NewNodeIds.Distinct().Count() != command.NewNodeIds.Count || command.NewNodeIds.Contains(Guid.Empty))
            return new("INVALID_REQUEST");
        var sourceNodes = source.Nodes.ToDictionary(n => n.Id);
        var targetNodes = target.Nodes.ToDictionary(n => n.Id);
        if (command.NewNodeIds.Any(targetNodes.ContainsKey)) return new("DUPLICATE_ID");
        Dictionary<Guid, Guid> Parents(DocumentStructure d) => d.Screens.Select(s => (s.Id, s.ChildIds))
            .Concat(d.Nodes.Select(n => (n.Id, n.ChildIds))).SelectMany(p => p.ChildIds.Select(id => (id, p.Id)))
            .ToDictionary(p => p.id, p => p.Id);
        var sourceParents = Parents(source);
        var targetParents = Parents(target);
        Guid Root(Guid id, Dictionary<Guid, Guid> parents)
        {
            while (parents.TryGetValue(id, out var parent)) id = parent;
            return id;
        }
        var sourceScreen = source.Screens.FirstOrDefault(s => s.Id == Root(command.NodeIds[0], sourceParents));
        var targetScreen = target.Screens.FirstOrDefault(s => s.Id == Root(command.TargetParentId, targetParents));
        if (sourceScreen is null || targetScreen is null || command.NodeIds.Any(id => !sourceNodes.ContainsKey(id) || Root(id, sourceParents) != sourceScreen.Id))
            return new("INVALID_LAYOUT_CONTEXT");
        if (command.TargetParentId != targetScreen.Id && (!targetNodes.TryGetValue(command.TargetParentId, out var parent) || !profile.CanContainChildren(parent.Kind)))
            return new("INVALID_LAYOUT_CONTEXT");
        var ids = command.NodeIds.Zip(command.NewNodeIds).ToDictionary(p => p.First, p => p.Second);
        var pending = new Stack<Guid>(command.NodeIds.SelectMany(id => sourceNodes[id].ChildIds));
        while (pending.TryPop(out var id))
        {
            if (!ids.TryAdd(id, Guid.NewGuid()) || !sourceNodes.TryGetValue(id, out var child)) return new("INVALID_LAYOUT_CONTEXT");
            foreach (var nested in child.ChildIds) pending.Push(nested);
        }
        Guid Local(Guid id) => ids.GetValueOrDefault(id, id);
        Guid? Optional(Guid? id) => id is Guid value ? Local(value) : null;
        BehaviorExpression Expression(BehaviorExpression e) => PrototypeBehavior.RemapControlReferences(e, Local);
        BehaviorExpression? Maybe(BehaviorExpression? e) => e is null ? null : Expression(e);
        var reachable = ids.Keys.ToHashSet();
        var copies = ScreenDuplication.CopyNodes(source, reachable, Local).Select(n => n with
        {
            SemanticKey = null,
            Repeater = n.Repeater is { View: { } view } repeater ? repeater with { View = view with { Filter = Maybe(view.Filter) } } : n.Repeater
        }).ToArray();
        var instances = ScreenDuplication.CopyInstances(source, reachable, Local);
        // Preserve matching destination variants without creating unrelated variants.
        var variants = targetScreen.Variants.Select(v => v with
        {
            Overrides = [.. v.Overrides, .. sourceScreen.Variants.Where(old => old.Id == v.Id ||
                (sourceScreen.Id != targetScreen.Id && old.Name == v.Name && old.WidthRange == v.WidthRange))
                .SelectMany(old => old.Overrides).Where(o => reachable.Contains(o.NodeId)).Select(o => o with { NodeId = Local(o.NodeId) })]
        }).ToArray();
        Guid Variant(Guid id) => sourceScreen.Id == targetScreen.Id ? id :
            sourceScreen.Variants.FirstOrDefault(v => v.Id == id) is { } old &&
            targetScreen.Variants.FirstOrDefault(v => v.Name == old.Name && v.WidthRange == old.WidthRange) is { } next ? next.Id : id;
        PreviewAction Action(PreviewAction action) => action switch
        {
            ResetControlValue reset => reset with { NodeId = Local(reset.NodeId) },
            SetDemoValue set => set with { NodeId = Local(set.NodeId),
                Value = ids.ContainsKey(set.NodeId) ? TabControlSelection.RemapDemoValue(sourceNodes[set.NodeId].TabControl, set.Value, Local) : set.Value,
                Expression = ids.ContainsKey(set.NodeId) && set.Expression is BehaviorLiteral { Value.String: string literal } value &&
                    sourceNodes[set.NodeId].TabControl is { } tabControl
                    ? value with { Value = value.Value with { String = TabControlSelection.RemapDemoValue(tabControl, literal, Local) } }
                    : Maybe(set.Expression) },
            ShowVariant { VariantId: Guid id } show => show with { VariantId = Variant(id) },
            OpenOverlay { Configuration: { } config } overlay => overlay with { Configuration = config with { AnchorNodeId = Optional(config.AnchorNodeId) } },
            SetVariable set => set with { Expression = Expression(set.Expression) },
            ConditionalAction conditional => conditional with { Condition = Expression(conditional.Condition),
                ThenActions = conditional.ThenActions.Select(Action).ToArray(), ElseActions = conditional.ElseActions.Select(Action).ToArray() },
            CollectionAction collection => collection with { RepeaterId = Local(collection.RepeaterId),
                DestinationRepeaterId = Optional(collection.DestinationRepeaterId), Expression = Maybe(collection.Expression),
                View = collection.View is { } view ? view with { Filter = Maybe(view.Filter) } : null,
                DestinationParentKey = Maybe(collection.DestinationParentKey), BeforeKey = Maybe(collection.BeforeKey),
                Changes = collection.Changes?.Select(c => c with { Expression = Expression(c.Expression) }).ToArray() },
            _ => action
        };
        var scenarios = source.Scenarios.Where(s => reachable.Contains(s.NodeId)).Select(s => s with
        {
            Id = Guid.NewGuid(), ScreenId = targetScreen.Id, NodeId = Local(s.NodeId), Actions = s.Actions.Select(Action).ToArray()
        }).ToArray();
        Guid[] Insert(IReadOnlyList<Guid> children)
        {
            var remaining = command.NewNodeIds.ToList();
            var output = new List<Guid>();
            foreach (var child in children)
            {
                output.Add(child);
                if (ids.TryGetValue(child, out var copy) && remaining.Remove(copy)) output.Add(copy);
            }
            output.AddRange(remaining);
            return output.ToArray();
        }
        var candidate = target with
        {
            Nodes = [.. target.Nodes.Select(n => n.Id == command.TargetParentId ? n with { ChildIds = Insert(n.ChildIds) } : n), .. copies],
            Screens = target.Screens.Select(s => s.Id != targetScreen.Id ? s : s with
            { ChildIds = s.Id == command.TargetParentId ? Insert(s.ChildIds) : s.ChildIds, Variants = variants }).ToArray(),
            ComponentInstances = [.. target.ComponentInstances, .. instances],
            Scenarios = [.. target.Scenarios, .. scenarios]
        };
        candidate = TabControlDocument.Reconcile(candidate);
        return DocumentStructureValidator.Validate(candidate, profile).FirstOrDefault() is { } validationError
            ? new(validationError.Code == "duplicate-id" ? "DUPLICATE_ID" : validationError.Code, Diagnostic: validationError)
            : new("ACCEPTED", candidate);
    }
}
