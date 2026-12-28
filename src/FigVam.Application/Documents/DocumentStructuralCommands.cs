using FigVam.Domain.Documents;
using FigVam.Domain.Components;

namespace FigVam.Application.Documents;

public sealed record EditComponentContractCommand(Guid DocumentId, Guid CommandId, ComponentContractEdit Edit) : IDocumentCommand;
public sealed record ConvertShapeToPathCommand(Guid DocumentId, Guid CommandId, Guid NodeId) : IDocumentCommand;
public sealed record GroupEditCommand(Guid DocumentId, Guid CommandId, string Action, Guid GroupId, IReadOnlyList<Guid>? NodeIds = null, string? Name = null) : IDocumentCommand;
public sealed record EditTabControlCommand(Guid DocumentId, Guid CommandId, Guid NodeId, TabControlDefinition Definition) : IDocumentCommand;
public sealed record CopyDefaultControlTemplateCommand(Guid DocumentId, Guid CommandId, Guid NodeId, Guid ComponentId) : IDocumentCommand;
public sealed record EditControlTemplateCommand(Guid DocumentId, Guid CommandId, Guid NodeId, ControlTemplateConfiguration? Configuration) : IDocumentCommand;
public sealed record EditControlTemplateRolesCommand(Guid DocumentId, Guid CommandId, Guid DefinitionId, ControlTemplateMetadata? Metadata) : IDocumentCommand;

// These structural operations form the final BatchApplied patch once, not a
// separate journal event or full diff for every staged operation.
internal sealed record StructuralEditResult(string Code, DocumentStructure? Document = null, StructureError? Diagnostic = null);

internal interface IStagedDocumentCommandExecutionContext : IDocumentCommandExecutionContext
{
    Task<CommandResult> ExecuteStructuralAsync(Guid documentId, Guid commandId, DocumentActor actor,
        Func<DocumentStructure, StructuralEditResult> apply, CancellationToken ct);
}

internal sealed partial class DocumentCommandOperations
{
    private Task<CommandResult> Structural(Guid documentId, Guid commandId, DocumentActor actor,
        Func<DocumentStructure, INodeProfile, StructuralEditResult> apply, CancellationToken ct)
    {
        if (execution is not IStagedDocumentCommandExecutionContext staged)
            throw new InvalidOperationException("Structural edits require atomic staging.");
        return staged.ExecuteStructuralAsync(documentId, commandId, actor, document =>
        {
            if (PortableUiProfileResolver.Resolve(document.Profile, profile, out var selected) is { } error)
                return new(error.Code);
            return apply(document, selected!);
        }, ct);
    }

    public Task<CommandResult> HandleAsync(ConvertShapeToPathCommand command, DocumentActor actor, CancellationToken ct)
        => Structural(command.DocumentId, command.CommandId, actor, (document, selected) =>
            DocumentPathConversion.Apply(document, selected, command.NodeId), ct);

    public Task<CommandResult> HandleAsync(GroupEditCommand command, DocumentActor actor, CancellationToken ct)
        => Structural(command.DocumentId, command.CommandId, actor, (document, selected) =>
        {
            var result = DocumentGroupEditing.Apply(document, selected, command.Action, command.GroupId, command.NodeIds, command.Name);
            return new(result.Code, result.Document);
        }, ct);

    public Task<CommandResult> HandleAsync(EditTabControlCommand command, DocumentActor actor, CancellationToken ct)
        => Structural(command.DocumentId, command.CommandId, actor, (document, selected) =>
        {
            if (!document.Nodes.Any(n => n.Id == command.NodeId && n.TabControl is not null)) return new("NODE_NOT_FOUND");
            try
            {
                var updated = TabControlDocument.SetDefinition(document, command.NodeId, command.Definition);
                if (DocumentStructureValidator.Validate(updated, selected).Count != 0) return new("INVALID_TAB_CONTROL");
                return new("ACCEPTED", updated);
            }
            catch (InvalidOperationException) { return new("INVALID_TAB_CONTROL"); }
        }, ct);

    public Task<CommandResult> HandleAsync(CopyDefaultControlTemplateCommand command, DocumentActor actor, CancellationToken ct)
        => Structural(command.DocumentId, command.CommandId, actor, (document, selected) =>
        {
            var owner = document.Nodes.FirstOrDefault(n => n.Id == command.NodeId && ControlTemplateContracts.FullControls.Any(c => c.ControlKind == n.Kind));
            if (owner is null) return new("NODE_NOT_FOUND");
            if (command.ComponentId == Guid.Empty || document.ComponentDefinitions.Any(d => d.Id == command.ComponentId)) return new("DUPLICATE_ID");
            return ValidateTemplate(owner.Kind == "Button"
                ? DefaultButtonTemplate.CreateEditableCopy(document, command.NodeId, command.ComponentId, selected)
                : ControlTemplateContracts.IsToggle(owner.Kind)
                    ? DefaultToggleTemplate.CreateEditableCopy(document, command.NodeId, command.ComponentId, selected)
                    : owner.Kind == "TextInput"
                        ? DefaultTextInputTemplate.CreateEditableCopy(document, command.NodeId, command.ComponentId, selected)
                        : ControlTemplateContracts.IsRange(owner.Kind)
                            ? DefaultRangeTemplate.CreateEditableCopy(document, command.NodeId, command.ComponentId, selected)
                            : ControlTemplateContracts.IsDisclosure(owner.Kind)
                                ? DefaultDisclosureTemplate.CreateEditableCopy(document, command.NodeId, command.ComponentId, selected)
                                : DefaultNumericTemplate.CreateEditableCopy(document, command.NodeId, command.ComponentId, selected), selected);
        }, ct);

    public Task<CommandResult> HandleAsync(EditControlTemplateCommand command, DocumentActor actor, CancellationToken ct)
        => Structural(command.DocumentId, command.CommandId, actor, (document, selected) =>
        {
            if (!document.Nodes.Any(n => n.Id == command.NodeId && ControlTemplateContracts.FullControls.Any(c => c.ControlKind == n.Kind))) return new("NODE_NOT_FOUND");
            return ValidateTemplate(document with
            {
                Nodes = document.Nodes.Select(n => n.Id == command.NodeId ? n with { ControlTemplate = command.Configuration } : n).ToArray()
            }, selected);
        }, ct);

    public Task<CommandResult> HandleAsync(EditControlTemplateRolesCommand command, DocumentActor actor, CancellationToken ct)
        => Structural(command.DocumentId, command.CommandId, actor, (document, selected) =>
        {
            if (!document.ComponentDefinitions.Any(d => d.Id == command.DefinitionId)) return new("COMPONENT_NOT_FOUND");
            return ValidateTemplate(document with
            {
                ComponentDefinitions = document.ComponentDefinitions.Select(d => d.Id == command.DefinitionId
                    ? d with { ControlTemplate = command.Metadata } : d).ToArray()
            }, selected);
        }, ct);

    public Task<CommandResult> HandleAsync(EditComponentContractCommand command, DocumentActor actor, CancellationToken ct)
        => Structural(command.DocumentId, command.CommandId, actor, (document, selected) =>
        {
            if (command.Edit.Action is "create-empty" or "create-selection") return ComponentCreation.Apply(document, selected, command.Edit);
            var result = ComponentContractEditing.Apply(document, selected, command.Edit);
            return result.Error is { } error ? new(error.Code, Diagnostic: error) : new("ACCEPTED", result.Document);
        }, ct);

    private static StructuralEditResult ValidateTemplate(DocumentStructure document, INodeProfile selected)
        => DocumentStructureValidator.Validate(document, selected).FirstOrDefault() is { } diagnostic
            ? new(diagnostic.Code, Diagnostic: diagnostic) : new("ACCEPTED", document);
}
