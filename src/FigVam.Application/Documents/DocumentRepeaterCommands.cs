using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

internal sealed partial class DocumentCommandOperations
{
    public async Task<CommandResult> HandleAsync(SetNodeRepeaterCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
    {
        CommandResult Result(string code, long? revision = null, string? explanation = null, string? property = "repeater") => new(command.DocumentId, command.CommandId,
            code, revision, actor.Id, null, DateTimeOffset.UtcNow, NodeId: command.NodeId, Explanation: explanation, Property: property) { Source = actor.Source };
        if (string.IsNullOrWhiteSpace(actor.Id) || !await authorization.CanEditAsync(actor, command.DocumentId, cancellationToken)) return Result("FORBIDDEN");
        if (command.DocumentId == Guid.Empty || command.CommandId == Guid.Empty || command.NodeId == Guid.Empty) return Result("INVALID_ID");
        return await execution.ExecuteAsync(command.DocumentId, command.CommandId, (state, _, _) =>
        {
            if (state is null) return new(Result("DOCUMENT_NOT_FOUND"), null);
            if (command.ExpectedRevision < 0) return new(Result("INVALID_REVISION"), null);
            var node = state.Document.Nodes.FirstOrDefault(n => n.Id == command.NodeId);
            if (node is null) return new(Result("NODE_NOT_FOUND"), null);
            if (command.ExpectedRevision != state.Revision) return new(Result("REVISION_CONFLICT"), null);
            if (command.Repeater?.Bindings.FirstOrDefault(binding =>
                    binding.Property.StartsWith("parameter:", StringComparison.Ordinal)) is { } parameterBinding)
                return new(Result("UNSUPPORTED_PROPERTY", explanation: "Component parameters are behavior bindings, not repeater visual property bindings. Use set_property_binding with the authored component instance nodeId and property parameter:<parameterId>; discover supported parameters with get_property_binding.", property: parameterBinding.Property), null);
            var changed = DocumentStructureEditor.SetNodeRepeater(state.Document, node.Id, command.Repeater);
            if (DocumentStructureValidator.Validate(changed, profile).FirstOrDefault() is { } invalid)
                return new(Result(invalid.Code, explanation: invalid.Message, property: invalid.Property), null);
            if (command.Repeater is { UseParentItem: false } config)
            {
                var evaluation = NodeRepeaterEvaluator.Evaluate(changed, changed.Nodes.Single(n => n.Id == node.Id), config, ProfileFor(changed));
                if (evaluation.Diagnostic is { } error)
                    return new(Result(error.Code, explanation: error.Message), null);
                // Reject an apparently invalid binding at authoring time when no sampled
                // record can supply its value. Mixed records retain per-item fallback.
                var failed = evaluation.ItemDiagnostics.GroupBy(d => (d.NodeId, d.Property))
                    .FirstOrDefault(group => group.Count() == evaluation.Items?.Count);
                if (failed is not null)
                {
                    var first = failed.First();
                    return new(Result(first.Code, explanation: first.Message, property: first.Property), null);
                }
            }
            var next = new DocumentState(changed, checked(state.Revision + 1));
            return new(Result("ACCEPTED", next.Revision), next, new NodeRepeaterSet(node.Id, command.Repeater));
        }, cancellationToken, authorize: async () => await authorization.CanEditAsync(actor, command.DocumentId, cancellationToken) ? null : Result("FORBIDDEN"));
    }
}
