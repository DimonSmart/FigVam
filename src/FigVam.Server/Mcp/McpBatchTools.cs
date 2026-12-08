using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Server.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpBatchTools(IHttpContextAccessor accessor, DocumentBatchExecutor executor, INodeProfile profile)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter() } };
    private static readonly HashSet<string> ComponentCommands = new(StringComparer.Ordinal)
    {
        "create_component", "add_component_parameter", "add_component_variant", "add_component_slot",
        "set_component_parameter_default", "set_component_variant_parameter_change", "remove_component_variant_parameter_change"
    };
    private delegate Task<McpWriteOutcome> BatchBinding(McpWriteOperations operations, BatchArguments args, long revision, CancellationToken ct);

    private static readonly IReadOnlyDictionary<string, BatchBinding> Bindings =
        new Dictionary<string, BatchBinding>(StringComparer.Ordinal)
        {
            ["create_page"] = static (operations, args, revision, ct) =>
            {
                var pageId = args.Optional<Guid?>("pageId");
                var name = args.Optional<string?>("name");
                args.Complete();
                return operations.CreatePage(null, pageId, name, ct);
            },
            ["rename_page"] = static (operations, args, revision, ct) =>
            {
                var pageId = args.Required<Guid>("pageId");
                var name = args.Required<string>("name");
                args.Complete();
                return operations.RenamePage(pageId, name, null, ct);
            },
            ["create_screen"] = static (operations, args, revision, ct) =>
            {
                var pageId = args.Required<Guid>("pageId");
                var width = args.Required<double>("width");
                var height = args.Required<double>("height");
                var screenId = args.Optional<Guid?>("screenId");
                var name = args.Optional<string?>("name");
                args.Complete();
                return operations.CreateScreen(pageId, width, height, null, screenId, name, ct);
            },
            ["rename_screen"] = static (operations, args, revision, ct) =>
            {
                var screenId = args.Required<Guid>("screenId");
                var name = args.Required<string>("name");
                args.Complete();
                return operations.RenameScreen(screenId, name, null, ct);
            },
            ["resize_screen"] = static (operations, args, revision, ct) =>
            {
                var screenId = args.Required<Guid>("screenId");
                var width = args.Required<double>("width");
                var height = args.Required<double>("height");
                args.Complete();
                return operations.ResizeScreen(screenId, width, height, null, ct);
            },
            ["duplicate_screen"] = static (operations, args, revision, ct) =>
            {
                var screenId = args.Required<Guid>("screenId");
                var newScreenId = args.Optional<Guid?>("newScreenId");
                var name = args.Optional<string?>("name");
                args.Complete();
                return operations.DuplicateScreen(screenId, revision, null, newScreenId, name, ct);
            },
            ["create_node"] = static (operations, args, revision, ct) =>
            {
                var parentId = args.Required<Guid>("parentId");
                var kind = args.Required<string>("kind");
                var properties = args.Optional<Dictionary<string, JsonElement>?>("properties");
                var nodeId = args.Optional<Guid?>("nodeId");
                var name = args.Optional<string?>("name");
                args.Complete();
                return operations.CreateNode(parentId, kind, properties, null, nodeId, name, ct);
            },
            ["rename_node"] = static (operations, args, revision, ct) =>
            {
                var nodeId = args.Required<Guid>("nodeId");
                var name = args.Required<string>("name");
                args.Complete();
                return operations.RenameNode(nodeId, name, null, ct);
            },
            ["move_node"] = static (operations, args, revision, ct) =>
            {
                var nodeId = args.Required<Guid>("nodeId");
                var expectedParentId = args.Required<Guid>("expectedParentId");
                var targetParentId = args.Required<Guid>("targetParentId");
                var position = args.Required<int>("position");
                args.Complete();
                return operations.MoveNode(nodeId, expectedParentId, targetParentId, position, revision, null, ct);
            },
            ["delete_node"] = static (operations, args, revision, ct) =>
            {
                var nodeId = args.Required<Guid>("nodeId");
                args.Complete();
                return operations.DeleteNode(nodeId, null, ct);
            },
            ["set_node_properties"] = static (operations, args, revision, ct) =>
            {
                var nodeId = args.Required<Guid>("nodeId");
                var properties = args.Required<Dictionary<string, JsonElement>>("properties");
                var expectedParentId = args.Optional<Guid?>("expectedParentId");
                args.Complete();
                return operations.SetNodeProperties(nodeId, properties, expectedParentId, revision, null, ct);
            },
            ["remove_node_properties"] = static (operations, args, revision, ct) =>
            {
                var nodeId = args.Required<Guid>("nodeId");
                var properties = args.Required<string[]>("properties");
                args.Complete();
                return operations.RemoveNodeProperties(nodeId, properties, revision, null, ct);
            },
            ["create_screen_variant"] = static (operations, args, revision, ct) =>
            {
                var screenId = args.Required<Guid>("screenId");
                var variantId = args.Required<Guid>("variantId");
                var name = args.Required<string>("name");
                args.Complete();
                return operations.CreateScreenVariant(screenId, variantId, name, null, ct);
            },
            ["set_screen_variant_properties"] = static (operations, args, revision, ct) =>
            {
                var screenId = args.Required<Guid>("screenId");
                var variantId = args.Required<Guid>("variantId");
                var nodeId = args.Required<Guid>("nodeId");
                var properties = args.Required<Dictionary<string, JsonElement>>("properties");
                args.Complete();
                return operations.SetScreenVariantProperties(screenId, variantId, nodeId, properties, revision, null, ct);
            },
            ["remove_screen_variant_override"] = static (operations, args, revision, ct) =>
            {
                var screenId = args.Required<Guid>("screenId");
                var variantId = args.Required<Guid>("variantId");
                var nodeId = args.Required<Guid>("nodeId");
                var property = args.Required<string>("property");
                args.Complete();
                return operations.RemoveScreenVariantOverride(screenId, variantId, nodeId, property, revision, null, ct);
            },
            ["create_token"] = static (operations, args, revision, ct) =>
            {
                var name = args.Required<string>("name");
                var type = args.Required<string>("type");
                var light = args.Required<JsonElement>("light");
                var dark = args.Required<JsonElement>("dark");
                var category = args.Optional<string?>("category");
                var tokenId = args.Optional<Guid?>("tokenId");
                args.Complete();
                return operations.CreateToken(name, type, light, dark, category, null, tokenId, ct);
            },
            ["set_token_value"] = static (operations, args, revision, ct) =>
            {
                var tokenId = args.Required<Guid>("tokenId");
                var theme = args.Required<string>("theme");
                var value = args.Required<JsonElement>("value");
                args.Complete();
                return operations.SetTokenValue(tokenId, theme, value, null, ct);
            },
            ["rename_token"] = static (operations, args, revision, ct) =>
            {
                var tokenId = args.Required<Guid>("tokenId");
                var name = args.Required<string>("name");
                args.Complete();
                return operations.RenameToken(tokenId, name, revision, null, ct);
            },
            ["delete_token"] = static (operations, args, revision, ct) =>
            {
                var tokenId = args.Required<Guid>("tokenId");
                args.Complete();
                return operations.DeleteToken(tokenId, revision, null, ct);
            },
            ["create_scenario"] = static (operations, args, revision, ct) =>
            {
                var screenId = args.Required<Guid>("screenId");
                var nodeId = args.Required<Guid>("nodeId");
                var @event = args.Required<string>("event");
                var actions = args.Required<McpWriteTools.ScenarioAction[]>("actions");
                var scenarioId = args.Optional<Guid?>("scenarioId");
                args.Complete();
                return operations.CreateScenario(screenId, nodeId, @event, actions, revision, null, scenarioId, ct);
            },
            ["update_scenario"] = static (operations, args, revision, ct) =>
            {
                var scenarioId = args.Required<Guid>("scenarioId");
                var screenId = args.Required<Guid>("screenId");
                var nodeId = args.Required<Guid>("nodeId");
                var @event = args.Required<string>("event");
                var actions = args.Required<McpWriteTools.ScenarioAction[]>("actions");
                args.Complete();
                return operations.UpdateScenario(scenarioId, screenId, nodeId, @event, actions, revision, null, ct);
            },
            ["delete_scenario"] = static (operations, args, revision, ct) =>
            {
                var scenarioId = args.Required<Guid>("scenarioId");
                args.Complete();
                return operations.DeleteScenario(scenarioId, revision, null, ct);
            },
        };

    private sealed class BatchArguments(JsonObject arguments)
    {
        public T Required<T>(string name)
        {
            if (!arguments.TryGetPropertyValue(name, out var value)) throw new JsonException("Missing required argument: " + name);
            if (value is null) throw new JsonException("Required argument is null.");
            arguments.Remove(name);
            return value.Deserialize<T>(Options)!;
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
    { "pageId", "screenId", "nodeId", "tokenId", "scenarioId", "componentId", "parameterId", "variantId" };

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Operation(string Id, string Command, JsonElement Arguments);

    [McpServerTool(Name = "execute_batch"), Description("Execute 1–128 document mutations atomically at expectedRevision, maximum 1 MiB. Commands: create_page, rename_page, create_screen, rename_screen, resize_screen, duplicate_screen, create_node, rename_node, move_node, delete_node, set_node_properties, remove_node_properties, create_screen_variant, set_screen_variant_properties, remove_screen_variant_override, create_token, set_token_value, rename_token, delete_token, create_scenario, update_scenario, delete_scenario, set_tab_control (arguments: nodeId, tabControl), create_component (componentId, rootNodeId, name, description), add_component_slot (definitionId, slotId, name, containerNodeId), add_component_parameter (definitionId, parameterId, name, type, defaultValue, nodeId, property, optional tokenType, tokenCategory, styleType, enumValues), add_component_variant (definitionId, variantId, name, kind, baseVariantId, parameterChanges), set_component_parameter_default (definitionId, parameterId, value), set_component_variant_parameter_change (definitionId, variantId, parameterId, value), remove_component_variant_parameter_change (definitionId, variantId, parameterId), create_default_control_template (nodeId, componentId), set_control_template (nodeId, controlTemplate), set_control_template_roles (componentId, controlTemplateRoles), duplicate_tab (arguments: nodeId, newNodeId), duplicate_tab_control (arguments: nodeId, newNodeId). Arguments match the standalone tool schemas except commandId and expectedRevision are supplied by the batch. Use a unique operation id and an object {\"$ref\":\"previousId.nodeId\"} anywhere an earlier result ID (pageId, screenId, nodeId, tokenId, scenarioId) is needed. One durable revision; failures roll back all mutations. Repeat commandId to retrieve the original outcome.")]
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
            BatchBinding? binding = null;
            if (operation.Command is null || (operation.Command is not ("set_tab_control" or "create_default_control_template" or "set_control_template" or "set_control_template_roles" or "duplicate_tab" or "duplicate_tab_control") && !ComponentCommands.Contains(operation.Command) && !Bindings.TryGetValue(operation.Command, out binding)))
                return Fail("INVALID_BATCH", "Command is not supported by execute_batch.");
            try
            {
                var resolved = Resolve(operation.Arguments, prior) as JsonObject
                    ?? throw new JsonException("Expected an arguments object.");
                if (resolved.ContainsKey("commandId") || resolved.ContainsKey("expectedRevision"))
                    return Fail("INVALID_BATCH", "Nested commandId and expectedRevision are not allowed.");
                if (ComponentCommands.Contains(operation.Command))
                {
                    var commandId = Guid.NewGuid();
                    resolved["commandId"] = commandId;
                    T Request<T>() where T : class => resolved.Deserialize<T>(Options) ?? throw new JsonException("Invalid component arguments.");
                    CommandResult result;
                    var componentItem = new BatchStepResult(operation.Id);
                    switch (operation.Command)
                    {
                        case "create_component":
                            var definition = Request<AddComponentDefinitionRequest>();
                            result = await scope.Handler.HandleAsync(new AddComponentDefinitionCommand(grant.DocumentId, commandId,
                                definition.ComponentId, definition.Name, definition.Description, definition.RootNodeId), actor, ct);
                            componentItem = componentItem with { ComponentId = definition.ComponentId };
                            break;
                        case "add_component_slot":
                            var slot = Request<AddComponentSlotRequest>();
                            result = await scope.Handler.HandleAsync(new AddComponentSlotCommand(grant.DocumentId, commandId,
                                slot.DefinitionId, new(slot.SlotId, slot.Name, slot.ContainerNodeId)), actor, ct);
                            break;
                        case "add_component_parameter":
                            var parameter = Request<AddComponentParameterRequest>();
                            result = await scope.Handler.HandleAsync(new AddComponentParameterCommand(grant.DocumentId, commandId,
                                parameter.DefinitionId, new(parameter.ParameterId, parameter.Name, parameter.Type, parameter.DefaultValue,
                                    parameter.TokenType, parameter.EnumValues, parameter.TokenCategory, parameter.StyleType),
                                parameter.NodeId, parameter.Property), actor, ct);
                            componentItem = componentItem with { ParameterId = parameter.ParameterId };
                            break;
                        case "add_component_variant":
                            var variant = Request<AddComponentVariantRequest>();
                            result = await scope.Handler.HandleAsync(new AddComponentVariantCommand(grant.DocumentId, commandId,
                                variant.DefinitionId, new(variant.VariantId, variant.Name, variant.Kind, variant.BaseVariantId,
                                    variant.ParameterChanges)), actor, ct);
                            componentItem = componentItem with { VariantId = variant.VariantId };
                            break;
                        case "set_component_parameter_default":
                            var defaultValue = Request<SetComponentParameterDefaultRequest>();
                            result = await scope.Handler.HandleAsync(new SetComponentParameterDefaultCommand(grant.DocumentId, commandId,
                                defaultValue.DefinitionId, defaultValue.ParameterId, defaultValue.Value), actor, ct);
                            break;
                        case "set_component_variant_parameter_change":
                            var change = Request<SetComponentVariantParameterChangeRequest>();
                            result = await scope.Handler.HandleAsync(new SetComponentVariantParameterChangeCommand(grant.DocumentId, commandId,
                                change.DefinitionId, change.VariantId, change.ParameterId, change.Value), actor, ct);
                            break;
                        default:
                            var remove = Request<RemoveComponentVariantParameterChangeRequest>();
                            result = await scope.Handler.HandleAsync(new RemoveComponentVariantParameterChangeCommand(grant.DocumentId, commandId,
                                remove.DefinitionId, remove.VariantId, remove.ParameterId), actor, ct);
                            break;
                    }
                    if (!result.Accepted) return Fail(result.Code, result.Explanation ?? "Component edit rejected.", result.Property);
                    prior.Add(operation.Id, componentItem); results.Add(componentItem);
                    continue;
                }
                if (operation.Command == "create_default_control_template")
                {
                    if (resolved.Count != 2 || resolved["nodeId"] is not { } target || resolved["componentId"] is not { } component)
                        return Fail("INVALID_BATCH_ARGUMENTS", "Expected nodeId and componentId.");
                    var nodeId = target.Deserialize<Guid>(Options);
                    var componentId = component.Deserialize<Guid>(Options);
                    var step = await scope.Handler.ExecuteAsync(new CopyDefaultControlTemplateCommand(grant.DocumentId, Guid.NewGuid(), nodeId, componentId), actor, ct);
                    if (!step.Accepted) return Fail(step.Code, step.Explanation ?? "Cannot create editable standard template.", step.Property);
                    var accepted = new BatchStepResult(operation.Id, NodeId: nodeId, ComponentId: componentId);
                    prior.Add(operation.Id, accepted); results.Add(accepted);
                    continue;
                }
                if (operation.Command is "set_control_template" or "set_control_template_roles")
                {
                    var roleEdit = operation.Command == "set_control_template_roles";
                    var idField = roleEdit ? "componentId" : "nodeId";
                    var configField = roleEdit ? "controlTemplateRoles" : "controlTemplate";
                    if (resolved.Count != 2 || resolved[idField] is not { } target || !resolved.ContainsKey(configField))
                        return Fail("INVALID_BATCH_ARGUMENTS", $"Expected {idField} and {configField}.");
                    var targetId = target.Deserialize<Guid>(Options);
                    var step = roleEdit
                        ? await scope.Handler.ExecuteAsync(new EditControlTemplateRolesCommand(grant.DocumentId, Guid.NewGuid(), targetId, resolved[configField]?.Deserialize<ControlTemplateMetadata>(Options)), actor, ct)
                        : await scope.Handler.ExecuteAsync(new EditControlTemplateCommand(grant.DocumentId, Guid.NewGuid(), targetId, resolved[configField]?.Deserialize<ControlTemplateConfiguration>(Options)), actor, ct);
                    if (!step.Accepted) return Fail(step.Code, step.Explanation ?? "Invalid control template configuration.", step.Property);
                    var accepted = roleEdit ? new BatchStepResult(operation.Id, ComponentId: targetId) : new BatchStepResult(operation.Id, NodeId: targetId);
                    prior.Add(operation.Id, accepted); results.Add(accepted);
                    continue;
                }
                if (operation.Command == "set_tab_control")
                {
                    if (resolved.Count != 2 || resolved["nodeId"] is not { } target || resolved["tabControl"] is not { } config)
                        return Fail("INVALID_BATCH_ARGUMENTS", "Expected nodeId and tabControl.");
                    var nodeId = target.Deserialize<Guid>(Options);
                    var definition = config.Deserialize<TabControlDefinition>(Options);
                    if (definition is null) return Fail("INVALID_BATCH_ARGUMENTS", "Tab control configuration is required.");
                    var step = await scope.Handler.ExecuteAsync(new EditTabControlCommand(grant.DocumentId, Guid.NewGuid(), nodeId, definition), actor, ct);
                    if (!step.Accepted) return Fail(step.Code, "Invalid tab control configuration.");
                    var accepted = new BatchStepResult(operation.Id, NodeId: nodeId);
                    prior.Add(operation.Id, accepted);
                    results.Add(accepted);
                    continue;
                }
                if (operation.Command is "duplicate_tab" or "duplicate_tab_control")
                {
                    if (resolved.Count != 2 || resolved["nodeId"] is not { } target || resolved["newNodeId"] is not { } copy)
                        return Fail("INVALID_BATCH_ARGUMENTS", "Expected nodeId and newNodeId.");
                    var nodeId = target.Deserialize<Guid>(Options);
                    var newId = copy.Deserialize<Guid>(Options);
                    var step = await scope.Handler.ExecuteAsync(new GroupEditCommand(grant.DocumentId, Guid.NewGuid(), operation.Command.Replace('_', '-'), newId, [nodeId]), actor, ct);
                    if (!step.Accepted) return Fail(step.Code, "Cannot duplicate the selected tab subtree.");
                    var accepted = new BatchStepResult(operation.Id, NodeId: newId);
                    prior.Add(operation.Id, accepted); results.Add(accepted);
                    continue;
                }
                var outcome = await binding!(writeOperations, new BatchArguments(resolved), scope.State.Revision, ct);
                if (!outcome.Accepted)
                    return Fail(outcome.Code, outcome.Message ?? "The command was rejected.", outcome.Property);
                Guid? Reference(string field) => outcome.ReferenceIds is { } references && references.TryGetValue(field, out var value) ? value : null;
                var item = new BatchStepResult(operation.Id, Reference("pageId"), Reference("screenId"), Reference("nodeId"),
                    Reference("tokenId"), Reference("scenarioId"), Reference("componentId"), Reference("parameterId"), Reference("variantId"));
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
