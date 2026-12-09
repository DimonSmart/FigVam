using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;
using FigVam.Server.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpBatchTools(IHttpContextAccessor accessor, DocumentBatchExecutor executor, INodeProfile profile)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowOutOfOrderMetadataProperties = true, Converters = { new JsonStringEnumConverter() } };
    private sealed record Binding(Type CommandType, Func<BindingContext, JsonObject, CancellationToken, Task<McpWriteOutcome>> Execute);
    private sealed record BindingContext(Guid DocumentId, DocumentActor Actor, DocumentBatchScope Scope, McpWriteOperations Operations);
    private static readonly IReadOnlyDictionary<string, Binding> Bindings = BuildBindings();

    public static IReadOnlyCollection<string> SupportedCommands => Bindings.Keys.ToArray();

    private static IReadOnlyDictionary<string, Binding> BuildBindings()
    {
        var entries = new Dictionary<string, Binding>(StringComparer.Ordinal);
        void Register<T>(string name, Func<BindingContext, JsonObject, CancellationToken, Task<McpWriteOutcome>> execute)
        {
            var descriptor = DocumentCommandRegistry.Descriptors.Single(d => d.CommandType == typeof(T));
            if (!descriptor.Channels.HasFlag(DocumentCommandChannel.McpBatch))
                throw new InvalidOperationException("Command is not available in MCP batches: " + name);
            entries.Add(name, new(typeof(T), execute));
        }

        Register<AddPageCommand>("create_page", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var pageId = args.Optional<Guid?>("pageId");
            var name = args.Optional<string?>("name");
            args.Complete();
            return context.Operations.CreatePage(null, pageId, name, ct);
        });
        Register<RenamePageCommand>("rename_page", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var pageId = args.Required<Guid>("pageId");
            var name = args.Required<string>("name");
            args.Complete();
            return context.Operations.RenamePage(pageId, name, null, ct);
        });
        Register<AddScreenCommand>("create_screen", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var pageId = args.Required<Guid>("pageId");
            var width = args.Required<double>("width");
            var height = args.Required<double>("height");
            var screenId = args.Optional<Guid?>("screenId");
            var name = args.Optional<string?>("name");
            args.Complete();
            return context.Operations.CreateScreen(pageId, width, height, null, screenId, name, ct);
        });
        Register<RenameScreenCommand>("rename_screen", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var screenId = args.Required<Guid>("screenId");
            var name = args.Required<string>("name");
            args.Complete();
            return context.Operations.RenameScreen(screenId, name, null, ct);
        });
        Register<ResizeScreenCommand>("resize_screen", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var screenId = args.Required<Guid>("screenId");
            var width = args.Required<double>("width");
            var height = args.Required<double>("height");
            args.Complete();
            return context.Operations.ResizeScreen(screenId, width, height, null, ct);
        });
        Register<DuplicateScreenCommand>("duplicate_screen", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var screenId = args.Required<Guid>("screenId");
            var newScreenId = args.Optional<Guid?>("newScreenId");
            var name = args.Optional<string?>("name");
            args.Complete();
            return context.Operations.DuplicateScreen(screenId, context.Scope.State.Revision, null, newScreenId, name, ct);
        });
        Register<AddNodeCommand>("create_node", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var parentId = args.Required<Guid>("parentId");
            var kind = args.Required<string>("kind");
            var properties = args.Optional<Dictionary<string, JsonElement>?>("properties");
            var nodeId = args.Optional<Guid?>("nodeId");
            var name = args.Optional<string?>("name");
            args.Complete();
            return context.Operations.CreateNode(parentId, kind, properties, null, nodeId, name, ct);
        });
        Register<SetNodeNameCommand>("rename_node", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var name = args.Required<string>("name");
            args.Complete();
            return context.Operations.RenameNode(nodeId, name, null, ct);
        });
        Register<MoveNodeCommand>("move_node", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var expectedParentId = args.Required<Guid>("expectedParentId");
            var targetParentId = args.Required<Guid>("targetParentId");
            var position = args.Required<int>("position");
            args.Complete();
            return context.Operations.MoveNode(nodeId, expectedParentId, targetParentId, position, context.Scope.State.Revision, null, ct);
        });
        Register<DeleteNodeCommand>("delete_node", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            args.Complete();
            return context.Operations.DeleteNode(nodeId, null, ct);
        });
        Register<SetNodePropertiesCommand>("set_node_properties", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var properties = args.Required<Dictionary<string, JsonElement>>("properties");
            var expectedParentId = args.Optional<Guid?>("expectedParentId");
            args.Complete();
            return context.Operations.SetNodeProperties(nodeId, properties, expectedParentId, context.Scope.State.Revision, null, ct);
        });
        Register<RemoveNodePropertiesCommand>("remove_node_properties", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var properties = args.Required<string[]>("properties");
            args.Complete();
            return context.Operations.RemoveNodeProperties(nodeId, properties, context.Scope.State.Revision, null, ct);
        });
        Register<AddScreenVariantCommand>("create_screen_variant", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var screenId = args.Required<Guid>("screenId");
            var variantId = args.Required<Guid>("variantId");
            var name = args.Required<string>("name");
            args.Complete();
            return context.Operations.CreateScreenVariant(screenId, variantId, name, null, ct);
        });
        Register<SetScreenVariantPropertiesCommand>("set_screen_variant_properties", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var screenId = args.Required<Guid>("screenId");
            var variantId = args.Required<Guid>("variantId");
            var nodeId = args.Required<Guid>("nodeId");
            var properties = args.Required<Dictionary<string, JsonElement>>("properties");
            args.Complete();
            return context.Operations.SetScreenVariantProperties(screenId, variantId, nodeId, properties, context.Scope.State.Revision, null, ct);
        });
        Register<RemoveScreenVariantOverrideCommand>("remove_screen_variant_override", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var screenId = args.Required<Guid>("screenId");
            var variantId = args.Required<Guid>("variantId");
            var nodeId = args.Required<Guid>("nodeId");
            var property = args.Required<string>("property");
            args.Complete();
            return context.Operations.RemoveScreenVariantOverride(screenId, variantId, nodeId, property, context.Scope.State.Revision, null, ct);
        });
        Register<AddTokenCommand>("create_token", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var name = args.Required<string>("name");
            var type = args.Required<string>("type");
            var light = args.Required<JsonElement>("light");
            var dark = args.Required<JsonElement>("dark");
            var category = args.Optional<string?>("category");
            var tokenId = args.Optional<Guid?>("tokenId");
            args.Complete();
            return context.Operations.CreateToken(name, type, light, dark, category, null, tokenId, ct);
        });
        Register<SetTokenValueCommand>("set_token_value", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var tokenId = args.Required<Guid>("tokenId");
            var theme = args.Required<string>("theme");
            var value = args.Required<JsonElement>("value");
            args.Complete();
            return context.Operations.SetTokenValue(tokenId, theme, value, null, ct);
        });
        Register<RenameTokenCommand>("rename_token", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var tokenId = args.Required<Guid>("tokenId");
            var name = args.Required<string>("name");
            args.Complete();
            return context.Operations.RenameToken(tokenId, name, context.Scope.State.Revision, null, ct);
        });
        Register<DeleteTokenCommand>("delete_token", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var tokenId = args.Required<Guid>("tokenId");
            args.Complete();
            return context.Operations.DeleteToken(tokenId, context.Scope.State.Revision, null, ct);
        });
        Register<CreateScenarioCommand>("create_scenario", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var screenId = args.Required<Guid>("screenId");
            var nodeId = args.Required<Guid>("nodeId");
            var @event = args.Required<string>("event");
            var actions = args.Required<PreviewAction[]>("actions");
            var scenarioId = args.Optional<Guid?>("scenarioId");
            args.Complete();
            return context.Operations.CreateScenario(screenId, nodeId, @event, actions, context.Scope.State.Revision, null, scenarioId, ct);
        });
        Register<UpdateScenarioCommand>("update_scenario", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var scenarioId = args.Required<Guid>("scenarioId");
            var screenId = args.Required<Guid>("screenId");
            var nodeId = args.Required<Guid>("nodeId");
            var @event = args.Required<string>("event");
            var actions = args.Required<PreviewAction[]>("actions");
            args.Complete();
            return context.Operations.UpdateScenario(scenarioId, screenId, nodeId, @event, actions, context.Scope.State.Revision, null, ct);
        });
        Register<DeleteScenarioCommand>("delete_scenario", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var scenarioId = args.Required<Guid>("scenarioId");
            args.Complete();
            return context.Operations.DeleteScenario(scenarioId, context.Scope.State.Revision, null, ct);
        });
        Register<AddComponentDefinitionCommand>("create_component", static async (context, resolved, ct) =>
        {
            var id = Guid.NewGuid();
            var request = ComponentRequest<AddComponentDefinitionRequest>(resolved, id);
            var result = await context.Scope.Handler.ExecuteAsync(new AddComponentDefinitionCommand(context.DocumentId, id, request.ComponentId, request.Name, request.Description, request.RootNodeId), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", new Dictionary<string, Guid> { ["componentId"] = request.ComponentId });
        });
        Register<AddComponentSlotCommand>("add_component_slot", static async (context, resolved, ct) =>
        {
            var id = Guid.NewGuid();
            var request = ComponentRequest<AddComponentSlotRequest>(resolved, id);
            var result = await context.Scope.Handler.ExecuteAsync(new AddComponentSlotCommand(context.DocumentId, id, request.DefinitionId, new(request.SlotId, request.Name, request.ContainerNodeId)), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", null);
        });
        Register<AddComponentParameterCommand>("add_component_parameter", static async (context, resolved, ct) =>
        {
            var id = Guid.NewGuid();
            var request = ComponentRequest<AddComponentParameterRequest>(resolved, id);
            var result = await context.Scope.Handler.ExecuteAsync(new AddComponentParameterCommand(context.DocumentId, id, request.DefinitionId, new(request.ParameterId, request.Name, request.Type, request.DefaultValue, request.TokenType, request.EnumValues, request.TokenCategory, request.StyleType), request.NodeId, request.Property), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", new Dictionary<string, Guid> { ["parameterId"] = request.ParameterId });
        });
        Register<AddComponentVariantCommand>("add_component_variant", static async (context, resolved, ct) =>
        {
            var id = Guid.NewGuid();
            var request = ComponentRequest<AddComponentVariantRequest>(resolved, id);
            var result = await context.Scope.Handler.ExecuteAsync(new AddComponentVariantCommand(context.DocumentId, id, request.DefinitionId, new(request.VariantId, request.Name, request.Kind, request.BaseVariantId, request.ParameterChanges)), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", new Dictionary<string, Guid> { ["variantId"] = request.VariantId });
        });
        Register<SetComponentParameterDefaultCommand>("set_component_parameter_default", static async (context, resolved, ct) =>
        {
            var id = Guid.NewGuid();
            var request = ComponentRequest<SetComponentParameterDefaultRequest>(resolved, id);
            var result = await context.Scope.Handler.ExecuteAsync(new SetComponentParameterDefaultCommand(context.DocumentId, id, request.DefinitionId, request.ParameterId, request.Value), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", null);
        });
        Register<SetComponentVariantParameterChangeCommand>("set_component_variant_parameter_change", static async (context, resolved, ct) =>
        {
            var id = Guid.NewGuid();
            var request = ComponentRequest<SetComponentVariantParameterChangeRequest>(resolved, id);
            var result = await context.Scope.Handler.ExecuteAsync(new SetComponentVariantParameterChangeCommand(context.DocumentId, id, request.DefinitionId, request.VariantId, request.ParameterId, request.Value), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", null);
        });
        Register<RemoveComponentVariantParameterChangeCommand>("remove_component_variant_parameter_change", static async (context, resolved, ct) =>
        {
            var id = Guid.NewGuid();
            var request = ComponentRequest<RemoveComponentVariantParameterChangeRequest>(resolved, id);
            var result = await context.Scope.Handler.ExecuteAsync(new RemoveComponentVariantParameterChangeCommand(context.DocumentId, id, request.DefinitionId, request.VariantId, request.ParameterId), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", null);
        });
        Register<CopyDefaultControlTemplateCommand>("create_default_control_template", static async (context, resolved, ct) =>
        {
            if (resolved.Count != 2 || resolved["nodeId"] is not { } target || resolved["componentId"] is not { } component)
                return Invalid("Expected nodeId and componentId.");
            var nodeId = target.Deserialize<Guid>(Options);
            var componentId = component.Deserialize<Guid>(Options);
            var step = await context.Scope.Handler.ExecuteAsync(new CopyDefaultControlTemplateCommand(context.DocumentId, Guid.NewGuid(), nodeId, componentId), context.Actor, ct);
            return Outcome(step, "Cannot create editable standard template.", new Dictionary<string, Guid> { ["nodeId"] = nodeId, ["componentId"] = componentId });
        });
        Register<EditControlTemplateCommand>("set_control_template", static async (context, resolved, ct) =>
        {
            if (resolved.Count != 2 || resolved["nodeId"] is not { } target || !resolved.ContainsKey("controlTemplate"))
                return Invalid("Expected nodeId and controlTemplate.");
            var nodeId = target.Deserialize<Guid>(Options);
            var step = await context.Scope.Handler.ExecuteAsync(new EditControlTemplateCommand(context.DocumentId, Guid.NewGuid(), nodeId, resolved["controlTemplate"]?.Deserialize<ControlTemplateConfiguration>(Options)), context.Actor, ct);
            return Outcome(step, "Invalid control template configuration.", new Dictionary<string, Guid> { ["nodeId"] = nodeId });
        });
        Register<EditControlTemplateRolesCommand>("set_control_template_roles", static async (context, resolved, ct) =>
        {
            if (resolved.Count != 2 || resolved["componentId"] is not { } target || !resolved.ContainsKey("controlTemplateRoles"))
                return Invalid("Expected componentId and controlTemplateRoles.");
            var componentId = target.Deserialize<Guid>(Options);
            var step = await context.Scope.Handler.ExecuteAsync(new EditControlTemplateRolesCommand(context.DocumentId, Guid.NewGuid(), componentId, resolved["controlTemplateRoles"]?.Deserialize<ControlTemplateMetadata>(Options)), context.Actor, ct);
            return Outcome(step, "Invalid control template configuration.", new Dictionary<string, Guid> { ["componentId"] = componentId });
        });
        Register<EditTabControlCommand>("set_tab_control", static async (context, resolved, ct) =>
        {
            if (resolved.Count != 2 || resolved["nodeId"] is not { } target || resolved["tabControl"] is not { } config)
                return Invalid("Expected nodeId and tabControl.");
            var nodeId = target.Deserialize<Guid>(Options);
            var definition = config.Deserialize<TabControlDefinition>(Options);
            if (definition is null) return Invalid("Tab control configuration is required.");
            var step = await context.Scope.Handler.ExecuteAsync(new EditTabControlCommand(context.DocumentId, Guid.NewGuid(), nodeId, definition), context.Actor, ct);
            return step.Accepted ? Outcome(step, "", new Dictionary<string, Guid> { ["nodeId"] = nodeId })
                : new(step.Code, step.CommandId, step.Revision, "Invalid tab control configuration.");
        });
        Register<GroupEditCommand>("duplicate_tab", static (context, resolved, ct) => DuplicateTab(context, resolved, "duplicate-tab", ct));
        Register<GroupEditCommand>("duplicate_tab_control", static (context, resolved, ct) => DuplicateTab(context, resolved, "duplicate-tab-control", ct));
        Register<InsertComponentInstanceCommand>("create_component_instance", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var componentId = args.Required<Guid>("componentId");
            var parentId = args.Required<Guid>("parentId");
            var position = args.Required<int>("position");
            var nodeId = args.Optional<Guid?>("nodeId");
            args.Complete();
            return context.Operations.CreateComponentInstance(componentId, parentId, position, nodeId, null, ct);
        });
        Register<SetComponentParameterOverrideCommand>("set_instance_parameter", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var parameterId = args.Required<Guid>("parameterId");
            var value = args.Required<ComponentValue>("value");
            args.Complete();
            return context.Operations.SetInstanceParameter(nodeId, parameterId, value, null, ct);
        });
        Register<RemoveComponentParameterOverrideCommand>("reset_instance_parameter", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var parameterId = args.Required<Guid>("parameterId");
            args.Complete();
            return context.Operations.ResetInstanceParameter(nodeId, parameterId, null, ct);
        });
        Register<SetComponentInstanceVariantCommand>("set_instance_variant", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var variantId = args.RequiredNullable<Guid?>("variantId");
            args.Complete();
            return context.Operations.SetInstanceVariant(nodeId, variantId, null, ct);
        });
        Register<SetComponentSlotContentCommand>("set_component_slot_content", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var slotId = args.Required<Guid>("slotId");
            var contentNodeIds = args.Required<Guid[]>("contentNodeIds");
            args.Complete();
            return context.Operations.SetComponentSlotContent(nodeId, slotId, contentNodeIds, null, ct);
        });
        Register<DetachComponentInstanceCommand>("detach_component_instance", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            args.Complete();
            return context.Operations.DetachComponentInstance(nodeId, context.Scope.State.Revision, null, ct);
        });
        Register<AddDatasetCommand>("create_dataset", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var name = args.Required<string>("name");
            var fixtureJson = args.Required<string>("fixtureJson");
            var datasetId = args.Optional<Guid?>("datasetId");
            args.Complete();
            return context.Operations.CreateDataset(name, fixtureJson, datasetId, null, ct);
        });
        Register<ReplaceDatasetFixtureCommand>("replace_dataset_fixture", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var datasetId = args.Required<Guid>("datasetId");
            var fixtureJson = args.Required<string>("fixtureJson");
            args.Complete();
            return context.Operations.ReplaceDatasetFixture(datasetId, fixtureJson, context.Scope.State.Revision, null, ct);
        });
        Register<DeleteDatasetCommand>("delete_dataset", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var datasetId = args.Required<Guid>("datasetId");
            args.Complete();
            return context.Operations.DeleteDataset(datasetId, context.Scope.State.Revision, null, ct);
        });
        Register<AddCsvDatasetCommand>("create_dataset_from_csv", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var name = args.Required<string>("name");
            var csv = args.Required<string>("csv");
            var datasetId = args.Optional<Guid?>("datasetId");
            args.Complete();
            return context.Operations.CreateDatasetFromCsv(name, csv, datasetId, null, ct);
        });
        Register<ReplaceDatasetFixtureFromCsvCommand>("replace_dataset_fixture_from_csv", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var datasetId = args.Required<Guid>("datasetId");
            var csv = args.Required<string>("csv");
            args.Complete();
            return context.Operations.ReplaceDatasetFixtureFromCsv(datasetId, csv, context.Scope.State.Revision, null, ct);
        });
        Register<SetNodeRepeaterCommand>("set_repeater", static (context, resolved, ct) =>
        {
            var args = new BatchArguments(resolved);
            var nodeId = args.Required<Guid>("nodeId");
            var repeater = args.RequiredNullable<NodeRepeater?>("repeater");
            args.Complete();
            return context.Operations.SetRepeater(nodeId, repeater, context.Scope.State.Revision, null, ct);
        });
        var available = DocumentCommandRegistry.Descriptors.Where(d => d.Channels.HasFlag(DocumentCommandChannel.McpBatch)).Select(d => d.CommandType).ToHashSet();
        if (!available.SetEquals(entries.Values.Select(b => b.CommandType)))
            throw new InvalidOperationException("MCP batch bindings do not cover the application registry.");
        return entries;
    }

    private static T ComponentRequest<T>(JsonObject resolved, Guid id) where T : class
    {
        resolved["commandId"] = id;
        return resolved.Deserialize<T>(Options) ?? throw new JsonException("Invalid component arguments.");
    }

    private static McpWriteOutcome Invalid(string message) => new("INVALID_BATCH_ARGUMENTS", Guid.Empty, Message: message);

    private static McpWriteOutcome Outcome(CommandResult result, string fallback, IReadOnlyDictionary<string, Guid>? references) =>
        new(result.Code, result.CommandId, result.Revision, result.Accepted ? null : result.Explanation ?? fallback,
            result.Property, ReferenceIds: result.Accepted ? references : null);

    private static async Task<McpWriteOutcome> DuplicateTab(BindingContext context, JsonObject resolved, string action, CancellationToken ct)
    {
        if (resolved.Count != 2 || resolved["nodeId"] is not { } target || resolved["newNodeId"] is not { } copy)
            return Invalid("Expected nodeId and newNodeId.");
        var nodeId = target.Deserialize<Guid>(Options);
        var newId = copy.Deserialize<Guid>(Options);
        var step = await context.Scope.Handler.ExecuteAsync(new GroupEditCommand(context.DocumentId, Guid.NewGuid(), action, newId, [nodeId]), context.Actor, ct);
        return step.Accepted ? Outcome(step, "", new Dictionary<string, Guid> { ["nodeId"] = newId })
            : new(step.Code, step.CommandId, step.Revision, "Cannot duplicate the selected tab subtree.");
    }

    private sealed class BatchArguments(JsonObject arguments)
    {
        public T Required<T>(string name)
        {
            if (!arguments.TryGetPropertyValue(name, out var value)) throw new JsonException("Missing required argument: " + name);
            if (value is null) throw new JsonException("Required argument is null.");
            arguments.Remove(name);
            return value.Deserialize<T>(Options)!;
        }

        public T RequiredNullable<T>(string name)
        {
            if (!arguments.TryGetPropertyValue(name, out var value)) throw new JsonException("Missing required argument: " + name);
            arguments.Remove(name);
            return value is null ? default! : value.Deserialize<T>(Options)!;
        }

        public T? Optional<T>(string name)
        {
            if (!arguments.TryGetPropertyValue(name, out var value)) return default;
            arguments.Remove(name);
            return value is null ? default : value.Deserialize<T>(Options);
        }

        public void Complete()
        {
            if (arguments.Count != 0) throw new JsonException("Unknown argument.");
        }
    }

    private static readonly HashSet<string> ReferenceFields = new(StringComparer.Ordinal)
    { "pageId", "screenId", "nodeId", "tokenId", "scenarioId", "componentId", "parameterId", "variantId", "datasetId" };

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Operation(string Id, string Command, JsonElement Arguments);

    [McpServerTool(Name = "execute_batch"), Description("Execute 1–128 document mutations atomically at expectedRevision, maximum 1 MiB. Commands: create_page, rename_page, create_screen, rename_screen, resize_screen, duplicate_screen, create_node, rename_node, move_node, delete_node, set_node_properties, remove_node_properties, create_screen_variant, set_screen_variant_properties, remove_screen_variant_override, create_token, set_token_value, rename_token, delete_token, create_scenario, update_scenario, delete_scenario, set_tab_control (arguments: nodeId, tabControl), create_component (componentId, rootNodeId, name, description), add_component_slot (definitionId, slotId, name, containerNodeId), add_component_parameter (definitionId, parameterId, name, type, defaultValue, nodeId, property, optional tokenType, tokenCategory, styleType, enumValues), add_component_variant (definitionId, variantId, name, kind, baseVariantId, parameterChanges), set_component_parameter_default (definitionId, parameterId, value), set_component_variant_parameter_change (definitionId, variantId, parameterId, value), remove_component_variant_parameter_change (definitionId, variantId, parameterId), create_default_control_template (nodeId, componentId), set_control_template (nodeId, controlTemplate), set_control_template_roles (componentId, controlTemplateRoles), duplicate_tab (arguments: nodeId, newNodeId), duplicate_tab_control (arguments: nodeId, newNodeId), create_component_instance, set_instance_parameter, reset_instance_parameter, set_instance_variant, set_component_slot_content, detach_component_instance, create_dataset, replace_dataset_fixture, delete_dataset, create_dataset_from_csv, replace_dataset_fixture_from_csv, set_repeater. Arguments match the standalone tool schemas except commandId and expectedRevision are supplied by the batch. Use a unique operation id and an object {\"$ref\":\"previousId.nodeId\"} anywhere an earlier result ID (pageId, screenId, nodeId, tokenId, scenarioId) is needed. One durable revision; failures roll back all mutations. Repeat commandId to retrieve the original outcome.")]
    public async Task<CallToolResult> ExecuteBatch(long expectedRevision, Operation[] operations, Guid? commandId = null, CancellationToken ct = default)
    {
        var id = commandId ?? Guid.NewGuid();
        if (operations is null || operations.Length is < 1 or > 128 ||
            Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(operations, Options)) > 1024 * 1024)
            return Respond(JsonSerializer.SerializeToElement(new { status = "REJECTED", commandId = id, code = "INVALID_BATCH", message = "Expected 1–128 operations and at most 1 MiB.", rolledBack = true }), true);
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var actor = new DocumentActor(grant.UserId) { Source = "MCP" };
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var result = await executor.ExecuteAsync(grant.DocumentId, id, expectedRevision, actor,
            scope => Apply(scope, operations, linked.Token), linked.Token, DocumentCommandChannel.McpBatch);
        if (result.Batch is { Kind: BatchResultKind.Mcp } batch)
        {
            if (result.Accepted)
                return Respond(JsonSerializer.SerializeToElement(new { status = "ACCEPTED", commandId = result.CommandId,
                    revision = result.Revision, results = batch.Steps!.Select(WireStep).ToArray() }, Options), false);
            return Respond(JsonSerializer.SerializeToElement(new { status = "REJECTED", commandId = result.CommandId,
                revision = result.Revision, failedOperation = batch.FailedOperation, operationIndex = batch.OperationIndex,
                code = result.Code, message = batch.Message, property = batch.Property, rolledBack = true }, Options), true);
        }
        return Respond(JsonSerializer.SerializeToElement(new { status = "REJECTED", commandId = id, revision = result.Revision,
            code = result.Accepted ? "COMMAND_ID_IN_USE" : result.Code, rolledBack = true }), true);
    }

    private async Task<BatchExecution> Apply(DocumentBatchScope scope, Operation[] operations, CancellationToken ct)
    {
        var grant = (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
        var actor = new DocumentActor(grant.UserId) { Source = "MCP" };
        var writeOperations = new McpWriteOperations(grant.DocumentId, actor, scope.Handler, scope, profile, null, scope.TokenQueries);
        var prior = new Dictionary<string, BatchStepResult>(StringComparer.Ordinal);
        var results = new List<BatchStepResult>();
        for (var index = 0; index < operations.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var operation = operations[index];
            BatchExecution Fail(string code, string message, string? property = null) =>
                new(code, new(BatchResultKind.Mcp, FailedOperation: operation?.Id, OperationIndex: index, Message: message, Property: property));
            if (operation is null || string.IsNullOrWhiteSpace(operation.Id) || operation.Id.Length > 128 ||
                operation.Id.Contains('.') || prior.ContainsKey(operation.Id))
                return Fail("INVALID_BATCH", "Operation IDs must be unique, nonempty, at most 128 characters, and cannot contain a dot.");
            if (operation.Command is null || !Bindings.TryGetValue(operation.Command, out var binding))
                return Fail("INVALID_BATCH", "Command is not supported by execute_batch.");
            try
            {
                var resolved = Resolve(operation.Arguments, prior) as JsonObject
                    ?? throw new JsonException("Expected an arguments object.");
                if (resolved.ContainsKey("commandId") || resolved.ContainsKey("expectedRevision"))
                    return Fail("INVALID_BATCH", "Nested commandId and expectedRevision are not allowed.");
                var outcome = await binding.Execute(new(grant.DocumentId, actor, scope, writeOperations), resolved, ct);
                if (!outcome.Accepted)
                    return Fail(outcome.Code, outcome.Message ?? "The command was rejected.", outcome.Property);
                Guid? Reference(string field) => outcome.ReferenceIds is { } references && references.TryGetValue(field, out var value) ? value : null;
                var item = new BatchStepResult(operation.Id, Reference("pageId"), Reference("screenId"), Reference("nodeId"),
                    Reference("tokenId"), Reference("scenarioId"), Reference("componentId"), Reference("parameterId"), Reference("variantId"), Reference("datasetId"));
                prior.Add(operation.Id, item);
                results.Add(item);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
            {
                return Fail("INVALID_BATCH_ARGUMENTS", "Invalid arguments or reference for " + operation.Command + ".");
            }
        }
        return new("ACCEPTED", new(BatchResultKind.Mcp, results.ToArray()));
    }

    private static Guid? Reference(BatchStepResult step, string field) => field switch
    {
        "pageId" => step.PageId,
        "screenId" => step.ScreenId,
        "nodeId" => step.NodeId,
        "tokenId" => step.TokenId,
        "scenarioId" => step.ScenarioId,
        "componentId" => step.ComponentId,
        "parameterId" => step.ParameterId,
        "variantId" => step.VariantId,
        "datasetId" => step.DatasetId,
        _ => null
    };

    private static Dictionary<string, object> WireStep(BatchStepResult step)
    {
        var result = new Dictionary<string, object> { ["id"] = step.Id, ["status"] = "ACCEPTED" };
        foreach (var field in ReferenceFields)
            if (Reference(step, field) is { } id) result[field] = id;
        return result;
    }

    private static JsonNode? Resolve(JsonElement value, IReadOnlyDictionary<string, BatchStepResult> prior)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("$ref", out var reference))
            {
                if (value.EnumerateObject().Count() != 1 || reference.ValueKind != JsonValueKind.String)
                    throw new JsonException("Invalid reference.");
                var parts = reference.GetString()!.Split('.');
                if (parts.Length != 2 || !ReferenceFields.Contains(parts[1]) || !prior.TryGetValue(parts[0], out var source) ||
                    Reference(source, parts[1]) is not { } target)
                    throw new JsonException("Reference must point to a previous operation result.");
                return JsonValue.Create(target);
            }
            var obj = new JsonObject();
            foreach (var member in value.EnumerateObject()) obj.Add(member.Name, Resolve(member.Value, prior));
            return obj;
        }
        if (value.ValueKind == JsonValueKind.Array) return new JsonArray(value.EnumerateArray().Select(v => Resolve(v, prior)).ToArray());
        if (value.ValueKind == JsonValueKind.Undefined) throw new JsonException("Missing arguments.");
        return JsonNode.Parse(value.GetRawText());
    }

    private static CallToolResult Respond(JsonElement value, bool error) =>
        new() { IsError = error, StructuredContent = value, Content = [new TextContentBlock { Text = value.GetRawText() }] };
}
