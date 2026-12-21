using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

[Flags]
public enum DocumentCommandChannel { Single = 1, InternalBatch = 2, HttpBatch = 4, McpBatch = 8, GroupBatch = 16 }
public enum CommandRevisionPolicy { None, Required, Optional, OptionalOrAddressed }
public enum CommandAuthorizationPolicy { Editor, Owner }

public sealed record DocumentCommandDescriptor(string Id, Type CommandType, Type ResultType,
    DocumentCommandChannel Channels, CommandRevisionPolicy Revision, CommandAuthorizationPolicy Authorization);

public static class DocumentCommandRegistry
{
    private interface IRegistration { DocumentCommandDescriptor Descriptor { get; } }
    private sealed record Registration<T>(DocumentCommandDescriptor Descriptor,
        Func<DocumentCommandOperations, T, DocumentActor, CancellationToken, Task<CommandResult>> Handler) : IRegistration;

    private static readonly IReadOnlyDictionary<Type, IRegistration> Registrations = Build();
    public static IReadOnlyList<DocumentCommandDescriptor> Descriptors { get; } =
        Array.AsReadOnly(Registrations.Values.Select(r => r.Descriptor).ToArray());

    private static IReadOnlyDictionary<Type, IRegistration> Build()
    {
        var entries = new Dictionary<Type, IRegistration>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Register<T>(string id, DocumentCommandChannel channels, CommandRevisionPolicy revision,
            Func<DocumentCommandOperations, T, DocumentActor, CancellationToken, Task<CommandResult>> handler,
            CommandAuthorizationPolicy authorization = CommandAuthorizationPolicy.Editor)
        {
            if (!ids.Add(id) || !entries.TryAdd(typeof(T), new Registration<T>(
                new(id, typeof(T), typeof(CommandResult), channels, revision, authorization), handler)))
                throw new InvalidOperationException("Duplicate document command registration: " + id);
        }

        Register<EditScreenGuidesCommand>("EditScreenGuides", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteDocumentCommand>("DeleteDocument", DocumentCommandChannel.Single,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct), CommandAuthorizationPolicy.Owner);
        Register<EditResourceFoldersCommand>("EditResourceFolders", DocumentCommandChannel.Single,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<UpdateImageAssetMetadataCommand>("UpdateImageAssetMetadata", DocumentCommandChannel.Single,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteImageAssetsCommand>("DeleteImageAssets", DocumentCommandChannel.Single,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<ReplaceImageAssetCommand>("ReplaceImageAsset", DocumentCommandChannel.Single,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<UploadDocumentAssetCommand>("UploadDocumentAsset", DocumentCommandChannel.Single,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<CreateVariableCommand>("CreateVariable", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<UpdateVariableCommand>("UpdateVariable", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteVariableCommand>("DeleteVariable", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetPropertyBindingCommand>("SetPropertyBinding", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RemovePropertyBindingCommand>("RemovePropertyBinding", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<CreateScenarioCommand>("CreateScenario", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Optional, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<EditGuidesCommand>("EditGuides", DocumentCommandChannel.Single,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<UpdateScenarioCommand>("UpdateScenario", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteScenarioCommand>("DeleteScenario", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddScreenVariantCommand>("AddScreenVariant", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetScreenVariantOverrideCommand>("SetScreenVariantOverride", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetScreenVariantPropertiesCommand>("SetScreenVariantProperties", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RemoveScreenVariantOverrideCommand>("RemoveScreenVariantOverride", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.Optional, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<ImportDesignTokensCommand>("ImportDesignTokens", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetNodeRepeaterCommand>("SetNodeRepeater", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<BindNodeDataCommand>("BindNodeData", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<UnbindNodeDataCommand>("UnbindNodeData", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetDatasetConnectorCommand>("SetDatasetConnector", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RemoveDatasetConnectorCommand>("RemoveDatasetConnector", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RenameDatasetCommand>("RenameDataset", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteDatasetCommand>("DeleteDataset", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddCsvDatasetCommand>("AddCsvDataset", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<ReplaceDatasetFixtureFromCsvCommand>("ReplaceDatasetFixtureFromCsv", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddDatasetCommand>("AddDataset", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<ReplaceDatasetFixtureCommand>("ReplaceDatasetFixture", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddComponentSlotCommand>("AddComponentSlot", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetComponentSlotContentCommand>("SetComponentSlotContent", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddComponentVariantCommand>("AddComponentVariant", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetComponentInstanceVariantCommand>("SetComponentInstanceVariant", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteComponentDefinitionCommand>("DeleteComponentDefinition", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DetachComponentInstanceCommand>("DetachComponentInstance", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<InsertComponentInstanceCommand>("InsertComponentInstance", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Optional, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetComponentParameterOverrideCommand>("SetComponentParameterOverride", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RemoveComponentParameterOverrideCommand>("RemoveComponentParameterOverride", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetComponentVariantParameterChangeCommand>("SetComponentVariantParameterChange", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RemoveComponentVariantParameterChangeCommand>("RemoveComponentVariantParameterChange", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetComponentParameterDefaultCommand>("SetComponentParameterDefault", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddComponentParameterCommand>("AddComponentParameter", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddComponentDefinitionCommand>("AddComponentDefinition", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetTokenValueCommand>("SetTokenValue", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RenameTokenCommand>("RenameToken", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Optional, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddTokenCommand>("AddToken", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteTokenCommand>("DeleteToken", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<UpsertStyleCommand>("UpsertStyle", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteStyleCommand>("DeleteStyle", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RemoveNodePropertiesCommand>("RemoveNodeProperties", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetNodeNameCommand>("SetNodeName", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetNodeSemanticKeyCommand>("SetNodeSemanticKey", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetNodePropertyCommand>("SetNodeProperty", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SetNodePropertiesCommand>("SetNodeProperties", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.OptionalOrAddressed, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<UndoDocumentCommand>("UndoDocument", DocumentCommandChannel.Single,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RedoDocumentCommand>("RedoDocument", DocumentCommandChannel.Single,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RestoreDocumentVersionCommand>("RestoreDocumentVersion", DocumentCommandChannel.Single,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<SaveDocumentCommand>("SaveDocument", DocumentCommandChannel.Single,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<MoveNodeCommand>("MoveNode", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.OptionalOrAddressed, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteNodeCommand>("DeleteNode", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddNodeCommand>("AddNode", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.HttpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeletePageCommand>("DeletePage", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DeleteScreenCommand>("DeleteScreen", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RenameDocumentCommand>("RenameDocument", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RenamePageCommand>("RenamePage", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<RenameScreenCommand>("RenameScreen", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddPageCommand>("AddPage", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<ResizeScreenCommand>("ResizeScreen", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<AddScreenCommand>("AddScreen", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<DuplicateScreenCommand>("DuplicateScreen", DocumentCommandChannel.Single | DocumentCommandChannel.InternalBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.Required, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<GroupEditCommand>("GroupEdit", DocumentCommandChannel.InternalBatch | DocumentCommandChannel.HttpBatch | DocumentCommandChannel.McpBatch | DocumentCommandChannel.GroupBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<EditTabControlCommand>("EditTabControl", DocumentCommandChannel.InternalBatch | DocumentCommandChannel.HttpBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<CopyDefaultControlTemplateCommand>("CopyDefaultControlTemplate", DocumentCommandChannel.InternalBatch | DocumentCommandChannel.HttpBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<EditControlTemplateCommand>("EditControlTemplate", DocumentCommandChannel.InternalBatch | DocumentCommandChannel.HttpBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<EditComponentContractCommand>("EditComponentContract", DocumentCommandChannel.InternalBatch | DocumentCommandChannel.HttpBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        Register<EditControlTemplateRolesCommand>("EditControlTemplateRoles", DocumentCommandChannel.InternalBatch | DocumentCommandChannel.HttpBatch | DocumentCommandChannel.McpBatch,
            CommandRevisionPolicy.None, static (h, c, a, ct) => h.HandleAsync(c, a, ct));
        return entries;
    }

    internal static Task<CommandResult> ExecuteAsync<T>(DocumentCommandOperations operations, DocumentCommandChannel channel,
        T command, DocumentActor actor, CancellationToken ct)
    {
        if (!Registrations.TryGetValue(typeof(T), out var registration) || registration is not Registration<T> typed)
            throw new InvalidOperationException("Unregistered document command: " + typeof(T).Name);
        if ((typed.Descriptor.Channels & channel) == 0)
            throw new InvalidOperationException("Command is unavailable in this execution mode: " + typed.Descriptor.Id);
        return typed.Handler(operations, command, actor, ct);
    }
}

// Both journal-backed and staged execution run the same command decisions against
// the authoritative state supplied by their execution context.
internal interface IDocumentCommandExecutionContext
{
    Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, DocumentChange> apply,
        CancellationToken cancellationToken = default, Func<ValueTask<CommandResult?>>? authorize = null);
}

internal sealed class JournalCommandExecutionContext(IDocumentCommandJournal journal) : IDocumentCommandExecutionContext
{
    public IDocumentDeletionJournal? DeletionJournal => journal as IDocumentDeletionJournal;

    public Task<CommandResult> ExecuteAsync(Guid documentId, Guid commandId,
        Func<DocumentState?, Func<Guid, DocumentVersionResult>, Func<string, IReadOnlyList<DocumentCommandHistoryEntry>>, DocumentChange> apply,
        CancellationToken cancellationToken = default, Func<ValueTask<CommandResult?>>? authorize = null)
        => journal.ExecuteAsync(documentId, commandId, apply, cancellationToken, authorize);
}

/// <summary>Typed execution facade shared by the standalone journal and an isolated batch.</summary>
public class DocumentCommandExecutor : IDocumentCommandHandler
{
    private readonly DocumentCommandOperations operations;
    private readonly DocumentCommandChannel channel;
    internal DocumentCommandExecutor(DocumentCommandOperations operations, DocumentCommandChannel channel)
    {
        this.operations = operations;
        this.channel = channel;
    }

    public Task<CommandResult> ExecuteAsync<T>(T command, DocumentActor actor, CancellationToken cancellationToken = default)
        => DocumentCommandRegistry.ExecuteAsync(operations, channel, command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(EditScreenGuidesCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteDocumentCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(EditResourceFoldersCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(UpdateImageAssetMetadataCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteImageAssetsCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(ReplaceImageAssetCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(UploadDocumentAssetCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(CreateVariableCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(UpdateVariableCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteVariableCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetPropertyBindingCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RemovePropertyBindingCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(CreateScenarioCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(EditGuidesCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(UpdateScenarioCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteScenarioCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddScreenVariantCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetScreenVariantOverrideCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetScreenVariantPropertiesCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RemoveScreenVariantOverrideCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(ImportDesignTokensCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetNodeRepeaterCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(BindNodeDataCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(UnbindNodeDataCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetDatasetConnectorCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RemoveDatasetConnectorCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RenameDatasetCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteDatasetCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddCsvDatasetCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(ReplaceDatasetFixtureFromCsvCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddDatasetCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(ReplaceDatasetFixtureCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddComponentSlotCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetComponentSlotContentCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddComponentVariantCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetComponentInstanceVariantCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteComponentDefinitionCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DetachComponentInstanceCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(InsertComponentInstanceCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetComponentParameterOverrideCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RemoveComponentParameterOverrideCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetComponentVariantParameterChangeCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RemoveComponentVariantParameterChangeCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetComponentParameterDefaultCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddComponentParameterCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddComponentDefinitionCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetTokenValueCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RenameTokenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddTokenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteTokenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(UpsertStyleCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteStyleCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RemoveNodePropertiesCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetNodeNameCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetNodeSemanticKeyCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetNodePropertyCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SetNodePropertiesCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(UndoDocumentCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RedoDocumentCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RestoreDocumentVersionCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(SaveDocumentCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(MoveNodeCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteNodeCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddNodeCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeletePageCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DeleteScreenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RenameDocumentCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RenamePageCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(RenameScreenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddPageCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(ResizeScreenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(AddScreenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);

    public Task<CommandResult> HandleAsync(DuplicateScreenCommand command, DocumentActor actor, CancellationToken cancellationToken = default)
        => ExecuteAsync(command, actor, cancellationToken);
}

// Keep the existing DI and standalone entry point; no alternate handler path.
public sealed class DocumentCommandHandler(IDocumentAuthorization authorization, IDocumentCommandJournal journal, INodeProfile profile,
    FigVam.Application.Connectors.IRemoteJsonConnectorCatalog? connectors = null)
    : DocumentCommandExecutor(new DocumentCommandOperations(authorization, new JournalCommandExecutionContext(journal), profile, connectors),
        DocumentCommandChannel.Single) { }
