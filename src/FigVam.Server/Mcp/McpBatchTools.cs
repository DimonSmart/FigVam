using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Schema;
using FigVam.Domain.Tokens;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;
using FigVam.Server.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpBatchTools(IHttpContextAccessor accessor, DocumentBatchExecutor executor, INodeProfile profile, McpToolCatalog catalog)
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowOutOfOrderMetadataProperties = true,
            RespectNullableAnnotations = true,
            NumberHandling = JsonNumberHandling.Strict,
            PropertyNameCaseInsensitive = false,
            Converters =
            {
                // ControlVisualState is a flags contract. Existing clients send
                // integer masks (for example 5 = Hover | Focused) or names.
                new JsonStringEnumConverter<ControlVisualState>(allowIntegerValues: true),
                new JsonStringEnumConverter(allowIntegerValues: false)
            }
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private enum StandaloneRevision { None, Optional, Required }
    private sealed record Binding(DocumentCommandDescriptor Application, string Category, string Description,
        bool SupportsStandalone, StandaloneRevision Revision, Type ArgumentsType, bool InjectCommandId,
        string[] ReferenceFields, string[] RelatedDiscovery,
        Func<BindingContext, JsonObject, CancellationToken, Task<McpWriteOutcome>>? Execute)
    {
        public bool SupportsBatch => Execute is not null;
    }
    private sealed record BindingContext(Guid DocumentId, DocumentActor Actor, DocumentBatchScope Scope, McpWriteOperations Operations);
    private static readonly IReadOnlyDictionary<string, Binding> Bindings = BuildBindings();

    public static IReadOnlyCollection<string> SupportedCommands => Bindings.Where(p => p.Value.SupportsBatch).Select(p => p.Key).ToArray();

    private static IReadOnlyDictionary<string, Binding> BuildBindings()
    {
        var entries = new Dictionary<string, Binding>(StringComparer.Ordinal);
        void Register<TCommand, TArguments>(string name, string category, string description, bool standalone,
            StandaloneRevision revision, string[] references, string[] related,
            Func<BindingContext, TArguments, CancellationToken, Task<McpWriteOutcome>> execute,
            bool injectCommandId = false) where TArguments : class
        {
            var descriptor = DocumentCommandRegistry.Descriptors.Single(d => d.CommandType == typeof(TCommand));
            if (!descriptor.Channels.HasFlag(DocumentCommandChannel.McpBatch))
                throw new InvalidOperationException("Command is not available in MCP batches: " + name);
            entries.Add(name, new(descriptor, category, description, standalone, revision, typeof(TArguments),
                injectCommandId, references, related, (context, resolved, ct) =>
                {
                    if (injectCommandId) resolved["commandId"] = Guid.NewGuid();
                    var arguments = resolved.Deserialize<TArguments>(Options)
                        ?? throw new JsonException("Expected a typed arguments object.");
                    return execute(context, arguments, ct);
                }));
        }

        void RegisterStandalone<TCommand, TArguments>(string name, string category, string description, bool standalone,
            StandaloneRevision revision, string[] references, string[] related) where TArguments : class
        {
            var descriptor = DocumentCommandRegistry.Descriptors.Single(d => d.CommandType == typeof(TCommand));
            entries.Add(name, new(descriptor, category, description, standalone, revision, typeof(TArguments),
                false, references, related, null));
        }

        Register<AddPageCommand, CreatePageArguments>("create_page", "Document", "Create a page with an optional display name.", true, StandaloneRevision.None, ["pageId"], [], static (context, args, ct) =>
        {
            var pageId = args.PageId;
            var name = args.Name;
            return context.Operations.CreatePage(null, pageId, name, ct);
        });
        Register<RenamePageCommand, RenamePageArguments>("rename_page", "Document", "Rename an existing page.", true, StandaloneRevision.None, ["pageId"], [], static (context, args, ct) =>
        {
            var pageId = args.PageId;
            var name = args.Name;
            return context.Operations.RenamePage(pageId, name, null, ct);
        });
        Register<AddScreenCommand, CreateScreenArguments>("create_screen", "Screen", AddScreenCommand.McpDescription, true, StandaloneRevision.None, ["pageId", "screenId"], [], static (context, args, ct) =>
        {
            var pageId = args.PageId;
            var width = args.Width;
            var height = args.Height;
            var screenId = args.ScreenId;
            var name = args.Name;
            return context.Operations.CreateScreen(pageId, width, height, null, screenId, name, ct);
        });
        Register<RenameScreenCommand, RenameScreenArguments>("rename_screen", "Screen", "Rename an existing screen.", true, StandaloneRevision.None, ["screenId"], [], static (context, args, ct) =>
        {
            var screenId = args.ScreenId;
            var name = args.Name;
            return context.Operations.RenameScreen(screenId, name, null, ct);
        });
        Register<ResizeScreenCommand, ResizeScreenArguments>("resize_screen", "Screen", "Resize a screen without changing its children.", true, StandaloneRevision.None, ["screenId"], [], static (context, args, ct) =>
        {
            var screenId = args.ScreenId;
            var width = args.Width;
            var height = args.Height;
            return context.Operations.ResizeScreen(screenId, width, height, null, ct);
        });
        Register<DuplicateScreenCommand, DuplicateScreenArguments>("duplicate_screen", "Screen", "Duplicate a screen and all its children at the expected revision, optionally specifying the new screen name.", true, StandaloneRevision.Required, ["pageId", "screenId"], [], static (context, args, ct) =>
        {
            var screenId = args.ScreenId;
            var newScreenId = args.NewScreenId;
            var name = args.Name;
            return context.Operations.DuplicateScreen(screenId, context.Scope.State.Revision, null, newScreenId, name, ct);
        });
        Register<AddNodeCommand, CreateNodeArguments>("create_node", "Node", "Create a node atomically. name is an optional top-level argument, not a property. properties contains only node-kind properties; use get_node_schema for inputSchema. Accepts compact or canonical get_node property values. For a composite Button, create the Button first and add decorative children using its node ID as parentId; Text is the fallback when there are no children. Independently interactive children are rejected.", true, StandaloneRevision.None, ["nodeId"], ["get_node_schema", "list_icons"], static (context, args, ct) =>
        {
            var parentId = args.ParentId;
            var kind = args.Kind;
            var properties = args.Properties;
            var nodeId = args.NodeId;
            var name = args.Name;
            return context.Operations.CreateNode(parentId, kind, properties, null, nodeId, name, ct);
        });
        Register<AddNodeCommand, CreatePathArguments>("create_path", "Node", McpPathData.CreateDescription, true, StandaloneRevision.None, ["nodeId"], ["get_node_schema"], static (context, args, ct) =>
            context.Operations.CreatePath(args.ParentId, args.PathData, args.X, args.Y, args.Width, args.Height, args.BorderWidth, args.BorderColor, args.NodeId, null, ct));
        Register<SetNodePropertiesCommand, SetPathArguments>("set_path", "Node", McpPathData.SetDescription, true, StandaloneRevision.Optional, ["nodeId"], ["get_node"], static (context, args, ct) =>
            context.Operations.SetPath(args.NodeId, args.PathData, context.Scope.State.Revision, null, ct));
        Register<SetNodeNameCommand, RenameNodeArguments>("rename_node", "Node", "Set the display name of an existing node.", true, StandaloneRevision.None, ["nodeId"], [], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var name = args.Name;
            return context.Operations.RenameNode(nodeId, name, null, ct);
        });
        Register<SetDesignIntentCommand, SetDesignIntentArguments>("set_design_intent", "Document", "Replace optional user requirement and design rationale on an authored target. Null or omitted clears a field.", true, StandaloneRevision.Optional, [], ["list_design_intents"], static (context, args, ct) =>
            context.Operations.SetDesignIntent(args.TargetId, args.UserIntent, args.DesignRationale, context.Scope.State.Revision, null, ct));
        Register<SetNodeSemanticKeyCommand, SetNodeTagArguments>("set_node_tag", "Node", "Set or clear a node tag for search and guided scenario aliases.", true, StandaloneRevision.None, ["nodeId"], ["get_guided_scenario_schema"], static (context, args, ct) =>
            context.Operations.SetNodeSemanticKey(args.NodeId, args.Tag, null, ct));
        Register<SetNodeSemanticKeyCommand, SetNodeSemanticKeyArguments>("set_node_semantic_key", "Node", "Legacy alias of set_node_tag; use set_node_tag for new calls.", true, StandaloneRevision.None, ["nodeId"], ["get_guided_scenario_schema"], static (context, args, ct) =>
            context.Operations.SetNodeSemanticKey(args.NodeId, args.SemanticKey, null, ct));
        Register<MoveNodeCommand, MoveNodeArguments>("move_node", "Node", "Move or reorder a node. Position is a zero-based index; expectedParentId guards concurrent moves.", true, StandaloneRevision.Optional, ["nodeId"], [], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var expectedParentId = args.ExpectedParentId;
            var targetParentId = args.TargetParentId;
            var position = args.Position;
            return context.Operations.MoveNode(nodeId, expectedParentId, targetParentId, position, context.Scope.State.Revision, null, ct);
        });
        Register<DeleteNodeCommand, DeleteNodeArguments>("delete_node", "Node", "Delete a node and its descendants using the domain deletion rules.", true, StandaloneRevision.None, ["nodeId"], [], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            return context.Operations.DeleteNode(nodeId, null, ct);
        });
        Register<SetNodePropertiesCommand, SetNodePropertiesArguments>("set_node_properties", "Node", "Atomically set only the supplied node properties. Accepts compact or canonical get_node property values, mixed in one request. Use get_node_schema for inputSchema.", true, StandaloneRevision.Optional, ["nodeId"], ["get_node_schema"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var properties = args.Properties;
            var expectedParentId = args.ExpectedParentId;
            return context.Operations.SetNodeProperties(nodeId, properties, expectedParentId, context.Scope.State.Revision, null, ct);
        });
        Register<RemoveNodePropertiesCommand, RemoveNodePropertiesArguments>("remove_node_properties", "Node", "Remove explicitly stored properties at an expected revision.", true, StandaloneRevision.Required, ["nodeId"], ["get_node_schema"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var properties = args.Properties;
            return context.Operations.RemoveNodeProperties(nodeId, properties, context.Scope.State.Revision, null, ct);
        });
        Register<AddScreenVariantCommand, CreateScreenVariantArguments>("create_screen_variant", "Screen", "Create an empty explicit screen variant, or a responsive breakpoint if widthRange is supplied (inclusive minWidth, exclusive maxWidth, null means open).", true, StandaloneRevision.None, ["screenId", "variantId"], [], static (context, args, ct) =>
        {
            var screenId = args.ScreenId;
            var variantId = args.VariantId;
            var name = args.Name;
            return context.Operations.CreateScreenVariant(screenId, variantId, name, null, ct, args.WidthRange);
        });
        Register<SetScreenVariantPropertiesCommand, SetScreenVariantPropertiesArguments>("set_screen_variant_properties", "Screen", "Atomically set typed property overrides for a node in a screen variant. Accepts the same property values as set_node_properties.", true, StandaloneRevision.Required, ["screenId", "nodeId"], ["get_node_schema"], static (context, args, ct) =>
        {
            var screenId = args.ScreenId;
            var variantId = args.VariantId;
            var nodeId = args.NodeId;
            var properties = args.Properties;
            return context.Operations.SetScreenVariantProperties(screenId, variantId, nodeId, properties, context.Scope.State.Revision, null, ct);
        });
        Register<RemoveScreenVariantOverrideCommand, RemoveScreenVariantOverrideArguments>("remove_screen_variant_override", "Screen", "Remove a property override from a screen variant to inherit its base property.", true, StandaloneRevision.Required, ["screenId", "nodeId"], [], static (context, args, ct) =>
        {
            var screenId = args.ScreenId;
            var variantId = args.VariantId;
            var nodeId = args.NodeId;
            var property = args.Property;
            return context.Operations.RemoveScreenVariantOverride(screenId, variantId, nodeId, property, context.Scope.State.Revision, null, ct);
        });
        Register<AddTokenCommand, CreateTokenArguments>("create_token", "Token", "Create a design token with required independent light and dark values. Use names such as Brand/Primary or Brand.Primary with no surrounding spaces in segments. Category is a semantic constraint; required categories depend on type. Use list_token_types and get_token_schema for allowed categories and exact value formats (including aliases and typography). Accepts unchanged expressions from list_tokens.", true, StandaloneRevision.None, ["tokenId"], ["get_token_schema"], static (context, args, ct) =>
        {
            var name = args.Name;
            var type = args.Type;
            var light = args.Light;
            var dark = args.Dark;
            var category = args.Category;
            var tokenId = args.TokenId;
            return context.Operations.CreateToken(name, type, light, dark, category, null, tokenId, ct);
        });
        Register<SetTokenValueCommand, SetTokenValueArguments>("set_token_value", "Token", "Set one design token value for Light or Dark without changing the other. Use list_tokens for the stored type/category and list_token_types and get_token_schema for the exact accepted value formats and constraints.", true, StandaloneRevision.None, ["tokenId"], ["get_token_schema"], static (context, args, ct) =>
        {
            var tokenId = args.TokenId;
            var theme = args.Theme;
            var value = args.Value;
            return context.Operations.SetTokenValue(tokenId, theme, value, null, ct);
        });
        Register<RenameTokenCommand, RenameTokenArguments>("rename_token", "Token", "Rename a token without changing its ID, values or references. Use valid path segments, e.g. Brand/Primary. Optional expectedRevision prevents concurrent changes.", true, StandaloneRevision.Optional, ["tokenId"], [], static (context, args, ct) =>
        {
            var tokenId = args.TokenId;
            var name = args.Name;
            return context.Operations.RenameToken(tokenId, name, context.Scope.State.Revision, null, ct);
        });
        Register<DeleteTokenCommand, DeleteTokenArguments>("delete_token", "Token", "Delete an unused token at the required expectedRevision. TOKEN_IN_USE includes a bounded list of dependencies; use get_token_usages to read all.", true, StandaloneRevision.Required, ["tokenId"], [], static (context, args, ct) =>
        {
            var tokenId = args.TokenId;
            return context.Operations.DeleteToken(tokenId, context.Scope.State.Revision, null, ct);
        });
        Register<CreateVariableCommand, CreateVariableArguments>("create_variable", "Behavior", "Create a typed variable.", true, StandaloneRevision.Required, ["variableId"], ["list_variables", "get_behavior_schema"], static (context, args, ct) =>
            context.Operations.CreateVariable(args.Variable, context.Scope.State.Revision, null, ct));
        Register<UpdateVariableCommand, UpdateVariableArguments>("update_variable", "Behavior", "Update a typed variable.", true, StandaloneRevision.Required, ["variableId"], ["list_variables", "get_behavior_schema"], static (context, args, ct) =>
            context.Operations.UpdateVariable(args.Variable, context.Scope.State.Revision, null, ct));
        Register<DeleteVariableCommand, DeleteVariableArguments>("delete_variable", "Behavior", "Delete an unused variable.", true, StandaloneRevision.Required, ["variableId"], ["list_variables", "get_behavior_schema"], static (context, args, ct) =>
            context.Operations.DeleteVariable(args.VariableId, context.Scope.State.Revision, null, ct));
        Register<SetPropertyBindingCommand, SetPropertyBindingArguments>("set_property_binding", "Behavior", "Set a property binding using dsl or a typed expression.", true, StandaloneRevision.Required, ["nodeId"], ["list_variables", "get_behavior_schema"], static (context, args, ct) =>
            context.Operations.SetPropertyBinding(args.NodeId, args.Property, args.Expression, context.Scope.State.Revision, null, ct, args.Dsl));
        Register<RemovePropertyBindingCommand, RemovePropertyBindingArguments>("remove_property_binding", "Behavior", "Remove a property binding.", true, StandaloneRevision.Required, ["nodeId"], ["list_variables", "get_behavior_schema"], static (context, args, ct) =>
            context.Operations.RemovePropertyBinding(args.NodeId, args.Property, context.Scope.State.Revision, null, ct));
        Register<CreateScenarioCommand, CreateScenarioArguments>("create_scenario", "Scenario", "Create an interactive scenario with profile-supported Preview events and actions. Use get_scenario_capabilities to discover contextually valid events and actions.", true, StandaloneRevision.Optional, ["scenarioId"], ["get_scenario_capabilities", "get_node_schema"], static (context, args, ct) =>
        {
            var screenId = args.ScreenId;
            var nodeId = args.NodeId;
            var @event = args.Event;
            var actions = args.Actions;
            var scenarioId = args.ScenarioId;
            return context.Operations.CreateScenario(screenId, nodeId, @event, actions, context.Scope.State.Revision, null, scenarioId, ct, args.InteractionPointId);
        });
        Register<UpdateScenarioCommand, UpdateScenarioArguments>("update_scenario", "Scenario", "Replace a scenario at the expected revision.", true, StandaloneRevision.Required, ["scenarioId"], ["get_scenario_capabilities", "get_node_schema"], static (context, args, ct) =>
        {
            var scenarioId = args.ScenarioId;
            var screenId = args.ScreenId;
            var nodeId = args.NodeId;
            var @event = args.Event;
            var actions = args.Actions;
            return context.Operations.UpdateScenario(scenarioId, screenId, nodeId, @event, actions, context.Scope.State.Revision, null, ct, args.InteractionPointId);
        });
        Register<DeleteScenarioCommand, DeleteScenarioArguments>("delete_scenario", "Scenario", "Delete a scenario at the expected revision.", true, StandaloneRevision.Required, ["scenarioId"], ["get_scenario_capabilities", "get_node_schema"], static (context, args, ct) =>
        {
            var scenarioId = args.ScenarioId;
            return context.Operations.DeleteScenario(scenarioId, context.Scope.State.Revision, null, ct);
        });
        Register<AddComponentDefinitionCommand, AddComponentDefinitionRequest>("create_component", "Component", "Create Component. Uses the existing application command.", false, StandaloneRevision.None, ["componentId"], [], static async (context, request, ct) =>
        {
            var id = request.CommandId;
            var result = await context.Scope.Handler.HandleAsync(new AddComponentDefinitionCommand(context.DocumentId, id, request.ComponentId, request.Name, request.Description, request.RootNodeId), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", new Dictionary<string, Guid> { ["componentId"] = request.ComponentId });
        }, injectCommandId: true);
        Register<AddComponentSlotCommand, AddComponentSlotRequest>("add_component_slot", "Component", "Add Component Slot. Uses the existing application command.", false, StandaloneRevision.None, ["slotId"], [], static async (context, request, ct) =>
        {
            var id = request.CommandId;
            var result = await context.Scope.Handler.HandleAsync(new AddComponentSlotCommand(context.DocumentId, id, request.DefinitionId, new(request.SlotId, request.Name, request.ContainerNodeId)), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", new Dictionary<string, Guid> { ["slotId"] = request.SlotId });
        }, injectCommandId: true);
        Register<AddComponentParameterCommand, AddComponentParameterRequest>("add_component_parameter", "Component", "Add Component Parameter. Uses the existing application command.", false, StandaloneRevision.None, ["parameterId"], [], static async (context, request, ct) =>
        {
            var id = request.CommandId;
            var result = await context.Scope.Handler.HandleAsync(new AddComponentParameterCommand(context.DocumentId, id, request.DefinitionId, new(request.ParameterId, request.Name, request.Type, request.DefaultValue, request.TokenType, request.EnumValues, request.TokenCategory, request.StyleType), request.NodeId, request.Property), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", new Dictionary<string, Guid> { ["parameterId"] = request.ParameterId });
        }, injectCommandId: true);
        Register<AddComponentVariantCommand, AddComponentVariantRequest>("add_component_variant", "Component", "Add Component Variant. Uses the existing application command.", false, StandaloneRevision.None, ["variantId"], [], static async (context, request, ct) =>
        {
            var id = request.CommandId;
            var result = await context.Scope.Handler.HandleAsync(new AddComponentVariantCommand(context.DocumentId, id, request.DefinitionId, new(request.VariantId, request.Name, request.Kind, request.BaseVariantId, request.ParameterChanges)), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", new Dictionary<string, Guid> { ["variantId"] = request.VariantId });
        }, injectCommandId: true);
        Register<SetComponentParameterDefaultCommand, SetComponentParameterDefaultRequest>("set_component_parameter_default", "Component", "Set Component Parameter Default. Uses the existing application command.", false, StandaloneRevision.None, [], [], static async (context, request, ct) =>
        {
            var id = request.CommandId;
            var result = await context.Scope.Handler.HandleAsync(new SetComponentParameterDefaultCommand(context.DocumentId, id, request.DefinitionId, request.ParameterId, request.Value), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", null);
        }, injectCommandId: true);
        Register<SetComponentVariantParameterChangeCommand, SetComponentVariantParameterChangeRequest>("set_component_variant_parameter_change", "Component", "Set Component Variant Parameter Change. Uses the existing application command.", false, StandaloneRevision.None, [], [], static async (context, request, ct) =>
        {
            var id = request.CommandId;
            var result = await context.Scope.Handler.HandleAsync(new SetComponentVariantParameterChangeCommand(context.DocumentId, id, request.DefinitionId, request.VariantId, request.ParameterId, request.Value), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", null);
        }, injectCommandId: true);
        Register<RemoveComponentVariantParameterChangeCommand, RemoveComponentVariantParameterChangeRequest>("remove_component_variant_parameter_change", "Component", "Remove Component Variant Parameter Change. Uses the existing application command.", false, StandaloneRevision.None, [], [], static async (context, request, ct) =>
        {
            var id = request.CommandId;
            var result = await context.Scope.Handler.HandleAsync(new RemoveComponentVariantParameterChangeCommand(context.DocumentId, id, request.DefinitionId, request.VariantId, request.ParameterId), context.Actor, ct);
            return Outcome(result, "Component edit rejected.", null);
        }, injectCommandId: true);
        Register<CopyDefaultControlTemplateCommand, CreateDefaultControlTemplateArguments>("create_default_control_template", "ControlTemplate", "Create Default Control Template. Uses the existing application command.", false, StandaloneRevision.None, ["nodeId", "componentId"], ["get_node_schema"], static async (context, args, ct) =>
        {
            var step = await context.Scope.Handler.HandleAsync(new CopyDefaultControlTemplateCommand(context.DocumentId, Guid.NewGuid(), args.NodeId, args.ComponentId), context.Actor, ct);
            return Outcome(step, "Cannot create editable standard template.", new Dictionary<string, Guid> { ["nodeId"] = args.NodeId, ["componentId"] = args.ComponentId });
        });
        Register<EditControlTemplateCommand, SetControlTemplateArguments>("set_control_template", "ControlTemplate", "Set Control Template. Uses the existing application command.", false, StandaloneRevision.None, ["nodeId"], ["get_node_schema"], static async (context, args, ct) =>
        {
            var step = await context.Scope.Handler.HandleAsync(new EditControlTemplateCommand(context.DocumentId, Guid.NewGuid(), args.NodeId, args.ControlTemplate), context.Actor, ct);
            return Outcome(step, "Invalid control template configuration.", new Dictionary<string, Guid> { ["nodeId"] = args.NodeId });
        });
        Register<EditComponentContractCommand, ComponentContractEdit>("edit_component_contract", "Component", "Edit component metadata, parameter bindings, slots and variants without changing IDs. Use get_component to discover the current contract. Deletion rejects dependent entities. Actions: create-empty, create-selection, metadata, set-value, rename-parameter, set-enum-values, set-binding, remove-binding, delete-parameter, edit-variant, reset-variant, delete-variant, edit-slot, delete-slot, set-interaction-point, delete-interaction-point, set-instance-value, set-instance-variant, reset-instance-overrides, set-instance-slot, replace-usages, replace-and-delete, detach-and-delete, delete-definition, reset-template-usages, detach-usages. Interaction points use targetId (stable point ID), nodeId (internal source), name and interactionEvent (Click or Change); deletion rejects assigned reactions. Instance actions require nodeId; value=null clears an override, nodeIds are the ordered children for a slot. Lifecycle actions use usageKeys from get_component_usages mode=direct (omit for all) and an explicit replacement mapping of parameterIds, variantIds and slotIds. Delete retains the source tree.", false, StandaloneRevision.None, ["componentId"], ["get_component"], static async (context, args, ct) =>
        {
            var step = await context.Scope.Handler.HandleAsync(new EditComponentContractCommand(context.DocumentId, Guid.NewGuid(), args), context.Actor, ct);
            return Outcome(step, "Invalid component contract edit.", new Dictionary<string, Guid> { ["componentId"] = args.DefinitionId });
        });
        Register<EditControlTemplateRolesCommand, SetControlTemplateRolesArguments>("set_control_template_roles", "ControlTemplate", "Set Control Template Roles. Uses the existing application command.", false, StandaloneRevision.None, ["componentId"], ["get_node_schema"], static async (context, args, ct) =>
        {
            var step = await context.Scope.Handler.HandleAsync(new EditControlTemplateRolesCommand(context.DocumentId, Guid.NewGuid(), args.ComponentId, args.ControlTemplateRoles), context.Actor, ct);
            var outcome = Outcome(step, "Invalid control template configuration.", new Dictionary<string, Guid> { ["componentId"] = args.ComponentId });
            return outcome.Property is "omitEmptyLabel" or "geometryBindings" or "textBindings"
                ? outcome with { PropertyPath = "arguments.controlTemplateRoles." + outcome.Property }
                : outcome;
        });
        Register<EditTabControlCommand, SetTabControlArguments>("set_tab_control", "ControlTemplate", "Set Tab Control. Uses the existing application command.", false, StandaloneRevision.None, ["nodeId"], ["get_node_schema"], static async (context, args, ct) =>
        {
            var step = await context.Scope.Handler.HandleAsync(new EditTabControlCommand(context.DocumentId, Guid.NewGuid(), args.NodeId, args.TabControl), context.Actor, ct);
            return Outcome(step, "Invalid tab control configuration.", new Dictionary<string, Guid> { ["nodeId"] = args.NodeId });
        });
        Register<ConvertShapeToPathCommand, ConvertShapeToPathArguments>("convert_shape_to_path", "Node", McpPathTools.DescriptionText, true, StandaloneRevision.Required, ["nodeId"], ["get_node_schema"], static async (context, args, ct) =>
        {
            var step = await context.Scope.Handler.HandleAsync(new ConvertShapeToPathCommand(context.DocumentId, Guid.NewGuid(), args.NodeId), context.Actor, ct);
            return Outcome(step, "Shape conversion rejected.", new Dictionary<string, Guid> { ["nodeId"] = args.NodeId });
        });
        Register<GroupEditCommand, DuplicateTabArguments>("duplicate_tab", "ControlTemplate", "Duplicate Tab. Uses the existing application command.", false, StandaloneRevision.None, ["nodeId"], ["get_node_schema"], static (context, args, ct) => DuplicateTab(context, args, "duplicate-tab", ct));
        Register<GroupEditCommand, DuplicateTabArguments>("duplicate_tab_control", "ControlTemplate", "Duplicate Tab Control. Uses the existing application command.", false, StandaloneRevision.None, ["nodeId"], ["get_node_schema"], static (context, args, ct) => DuplicateTab(context, args, "duplicate-tab-control", ct));
        Register<InsertComponentInstanceCommand, CreateComponentInstanceArguments>("create_component_instance", "ComponentInstance", "Create an instance of an existing component at a child position.", true, StandaloneRevision.None, ["nodeId"], ["get_component", "get_component_instance"], static (context, args, ct) =>
        {
            var componentId = args.ComponentId;
            var parentId = args.ParentId;
            var position = args.Position;
            var nodeId = args.NodeId;
            return context.Operations.CreateComponentInstance(componentId, parentId, position, nodeId, null, ct);
        });
        Register<SetComponentParameterOverrideCommand, SetInstanceParameterArguments>("set_instance_parameter", "ComponentInstance", "Set a typed ComponentValue override on an instance.", true, StandaloneRevision.None, ["nodeId"], ["get_component", "get_component_instance"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var parameterId = args.ParameterId;
            var value = args.Value;
            return context.Operations.SetInstanceParameter(nodeId, parameterId, value, null, ct);
        });
        Register<RemoveComponentParameterOverrideCommand, ResetInstanceParameterArguments>("reset_instance_parameter", "ComponentInstance", "Remove an explicit instance parameter override.", true, StandaloneRevision.None, ["nodeId"], ["get_component", "get_component_instance"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var parameterId = args.ParameterId;
            return context.Operations.ResetInstanceParameter(nodeId, parameterId, null, ct);
        });
        Register<SetComponentInstanceVariantCommand, SetInstanceVariantArguments>("set_instance_variant", "ComponentInstance", "Set the instance variant; explicit null clears the selection.", true, StandaloneRevision.None, ["nodeId"], ["get_component", "get_component_instance"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var variantId = args.VariantId;
            return context.Operations.SetInstanceVariant(nodeId, variantId, null, ct);
        });
        Register<SetComponentSlotContentCommand, SetComponentSlotContentArguments>("set_component_slot_content", "ComponentInstance", "Assign existing content nodes to a component slot; empty array clears it.", true, StandaloneRevision.None, ["nodeId"], ["get_component", "get_component_instance"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var slotId = args.SlotId;
            var contentNodeIds = args.ContentNodeIds;
            return context.Operations.SetComponentSlotContent(nodeId, slotId, contentNodeIds, null, ct);
        });
        Register<DetachComponentInstanceCommand, DetachComponentInstanceArguments>("detach_component_instance", "ComponentInstance", "Materialize a component instance using the current effective appearance.", true, StandaloneRevision.Required, ["nodeId"], ["get_component", "get_component_instance"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            return context.Operations.DetachComponentInstance(nodeId, context.Scope.State.Revision, null, ct);
        });
        Register<AddDatasetCommand, CreateDatasetArguments>("create_dataset", "Dataset", "Create a dataset from a saved JSON fixture string; no remote connector.", true, StandaloneRevision.None, ["datasetId"], [], static (context, args, ct) =>
        {
            var name = args.Name;
            var fixtureJson = args.FixtureJson;
            var datasetId = args.DatasetId;
            return context.Operations.CreateDataset(name, fixtureJson, datasetId, null, ct);
        });
        Register<ReplaceDatasetFixtureCommand, ReplaceDatasetFixtureArguments>("replace_dataset_fixture", "Dataset", "Replace a dataset's local JSON fixture.", true, StandaloneRevision.Required, ["datasetId"], [], static (context, args, ct) =>
        {
            var datasetId = args.DatasetId;
            var fixtureJson = args.FixtureJson;
            return context.Operations.ReplaceDatasetFixture(datasetId, fixtureJson, context.Scope.State.Revision, null, ct);
        });
        Register<RenameDatasetCommand, RenameDatasetArguments>("rename_dataset", "Dataset", "Rename a dataset without changing its ID, fixture or references at the expected revision.", true, StandaloneRevision.Required, ["datasetId"], [], static (context, args, ct) =>
        {
            return context.Operations.RenameDataset(args.DatasetId, args.Name, context.Scope.State.Revision, null, ct);
        });
        Register<DeleteDatasetCommand, DeleteDatasetArguments>("delete_dataset", "Dataset", "Delete an unused dataset at the expected revision.", true, StandaloneRevision.Required, ["datasetId"], [], static (context, args, ct) =>
        {
            var datasetId = args.DatasetId;
            return context.Operations.DeleteDataset(datasetId, context.Scope.State.Revision, null, ct);
        });
        Register<AddCsvDatasetCommand, CreateDatasetFromCsvArguments>("create_dataset_from_csv", "Dataset", "Import a local CSV fixture using the existing CSV importer.", true, StandaloneRevision.None, ["datasetId"], [], static (context, args, ct) =>
        {
            var name = args.Name;
            var csv = args.Csv;
            var datasetId = args.DatasetId;
            return context.Operations.CreateDatasetFromCsv(name, csv, datasetId, null, ct);
        });
        Register<ReplaceDatasetFixtureFromCsvCommand, ReplaceDatasetFixtureFromCsvArguments>("replace_dataset_fixture_from_csv", "Dataset", "Replace a saved fixture using the existing CSV importer.", true, StandaloneRevision.Required, ["datasetId"], [], static (context, args, ct) =>
        {
            var datasetId = args.DatasetId;
            var csv = args.Csv;
            return context.Operations.ReplaceDatasetFixtureFromCsv(datasetId, csv, context.Scope.State.Revision, null, ct);
        });
        Register<SetNodeRepeaterCommand, SetRepeaterArguments>("set_repeater", "Repeater", "Set the complete NodeRepeater configuration; explicit null removes it. For item binding types request get_node_schema fields=dataBindings.", true, StandaloneRevision.Required, ["nodeId"], ["get_node_schema"], static (context, args, ct) =>
        {
            var nodeId = args.NodeId;
            var repeater = args.Repeater;
            return context.Operations.SetRepeater(nodeId, repeater, context.Scope.State.Revision, null, ct);
        });
        RegisterStandalone<EditGuidesCommand, CreateGuidedScenarioArguments>("create_guided_scenario", "GuidedScenario", "Create a Markdown demonstration scenario with stable target bindings.", true, StandaloneRevision.Required, ["scenarioId"], ["get_guided_scenario_schema", "validate_guided_scenario"]);
        RegisterStandalone<EditGuidesCommand, UpdateGuidedScenarioArguments>("update_guided_scenario", "GuidedScenario", "Replace a saved Markdown demonstration scenario. Omitted bindings preserve previous stable IDs.", true, StandaloneRevision.Required, ["scenarioId"], ["get_guided_scenario_schema", "get_guided_scenario"]);
        RegisterStandalone<EditGuidesCommand, DeleteGuidedScenarioArguments>("delete_guided_scenario", "GuidedScenario", "Delete a saved demonstration scenario.", true, StandaloneRevision.Required, ["scenarioId"], ["list_guided_scenarios"]);
        RegisterStandalone<EditScreenGuidesCommand, CreateGuideArguments>("create_guide", "Layout", "Create a shared screen guide. Axis x is vertical, y is horizontal; position is in logical UI units.", true, StandaloneRevision.Required, ["screenId", "guideId"], []);
        RegisterStandalone<EditScreenGuidesCommand, MoveGuideArguments>("move_guide", "Layout", "Move a shared guide without changing its orientation.", true, StandaloneRevision.Required, ["screenId"], []);
        RegisterStandalone<EditScreenGuidesCommand, DeleteGuideArguments>("delete_guide", "Layout", "Delete a shared screen guide.", true, StandaloneRevision.Required, ["screenId"], []);
        RegisterStandalone<EditScreenBreakpointCommand, EditScreenBreakpointArguments>("edit_screen_breakpoint", "Screen", "Update an existing breakpoint name and nonoverlapping widthRange. Null widthRange deletes the breakpoint and its overrides, not the screen.", true, StandaloneRevision.Required, ["screenId", "variantId"], ["list_screen_variants"]);
        RegisterStandalone<DeleteScreenCommand, DeleteScreenArguments>("delete_screen", "Screen", "Delete a screen and its contents at the expected revision. Retained references block deletion.", true, StandaloneRevision.Required, ["screenId"], []);
        RegisterStandalone<UpsertStyleCommand, UpsertStyleArguments>("upsert_style", "Style", "Create or replace a reusable text or border style.", true, StandaloneRevision.Required, [], ["list_styles", "get_style_usages"]);
        RegisterStandalone<DeleteStyleCommand, DeleteStyleArguments>("delete_style", "Style", "Delete an unused style.", true, StandaloneRevision.Required, [], ["get_style_usages"]);
        RegisterStandalone<RenameDocumentCommand, RenameDocumentArguments>("rename_document", "Document", "Rename the selected document.", true, StandaloneRevision.None, [], ["get_document"]);
        RegisterStandalone<DeletePageCommand, DeletePageArguments>("delete_page", "Document", "Delete a page and its contents at an exact revision.", true, StandaloneRevision.Required, ["pageId"], ["list_pages"]);
        RegisterStandalone<RestoreDocumentVersionCommand, RestoreVersionArguments>("restore_version", "Document", "Restore an immutable saved version as a new revision.", true, StandaloneRevision.None, ["versionId"], ["list_document_versions"]);
        RegisterStandalone<ImportDesignTokensCommand, ImportDesignTokensArguments>("import_design_tokens", "Token", "Import DTCG Light and Dark tokens atomically.", true, StandaloneRevision.Required, [], ["get_token_schema", "list_tokens"]);
        RegisterStandalone<SetDatasetConnectorCommand, SetDatasetConnectorArguments>("set_dataset_connector", "Dataset", "Attach a configured connector without fetching data.", true, StandaloneRevision.Required, [], ["list_dataset_connectors", "get_dataset"]);
        RegisterStandalone<RemoveDatasetConnectorCommand, RemoveDatasetConnectorArguments>("remove_dataset_connector", "Dataset", "Remove a connector while preserving the fixture.", true, StandaloneRevision.Required, [], ["get_dataset"]);
        RegisterStandalone<SetDocumentCoverCommand, SetDocumentCoverArguments>("set_document_cover", "Document", "Set or replace the document cover with an existing image asset; explicit null clears it.", true, StandaloneRevision.Required, [], ["list_assets"]);
        RegisterStandalone<SaveDocumentCommand, SaveVersionArguments>("save_version", "Document", "Save a named immutable version of the document.", true, StandaloneRevision.None, ["versionId"], []);
        RegisterStandalone<ReplaceDocumentTextCommand, ReplaceDocumentTextArguments>("replace_document_text", "Document", "Replace literal text or node names after inspecting search results.", true, StandaloneRevision.Required, [], ["search_nodes"]);
        RegisterStandalone<CopyNodesCommand, CopyNodesArguments>("copy_nodes", "Layout", "Copy authored node subtrees inside one document, optionally from a saved revision.", true, StandaloneRevision.Required, ["nodeId"], ["get_node"]);
        RegisterStandalone<GroupEditCommand, GroupNodesArguments>("group_nodes", "Layout", "Atomically group sibling nodes into a structural Group in all screen variants. The new node ID may be supplied or generated. Supply an optional name to name the group in the same operation; omit it or pass null for the default Group name.", true, StandaloneRevision.Required, ["nodeId"], []);
        RegisterStandalone<GroupEditCommand, UngroupNodesArguments>("ungroup_nodes", "Layout", "Atomically remove one Group level and preserve its children's transforms.", true, StandaloneRevision.Required, ["nodeId"], []);
        RegisterStandalone<GroupEditCommand, ConvertFrameToGroupArguments>("convert_frame_to_group", "Layout", "Convert a neutral nonempty Frame to a structural Group in all screen variants. The command rejects conversions that would lose properties or move layers.", true, StandaloneRevision.Required, ["nodeId"], []);
        RegisterStandalone<GroupEditCommand, DuplicateGroupArguments>("duplicate_group", "Layout", "Copy a Group and its entire subtree, including variant overrides and interactions, next to the source.", true, StandaloneRevision.Required, ["nodeId"], []);
        RegisterStandalone<SetExternalFontFaceCommand, SetExternalFontArguments>("set_external_font", "Asset", "Register, replace or remove a document font face using a direct versioned HTTPS fonts.gstatic.com WOFF2 URL; explicit null removes the existing external face.", true, StandaloneRevision.Required, [], ["list_assets"]);
        RegisterStandalone<UploadDocumentAssetCommand, UploadAssetArguments>("upload_asset", "Asset", "Upload exactly one source: file (ChatGPT file reference with download_url and file_id), url (HTTP(S) image URL), svg (raw SVG), or contentBase64 (requires contentType and standard padded Base64 without whitespace or a data URI). Prefer file for images attached in ChatGPT; do not convert the file to text. Use list_assets for supported MIME types and size limits. Original bytes are preserved. Optional name is a slash-separated image path (e.g. Illustration/Coast house); invalid explicit names are rejected. Use commandId for retries; use returned assetId in Image.properties.asset. Fonts require Base64 and font metadata.", true, StandaloneRevision.None, ["assetId"], ["list_assets"]);
        RegisterStandalone<EditResourceFoldersCommand, EditResourceFoldersArguments>("edit_resource_folders", "Resource", "Atomically edit virtual resource folders or move resources. Folder paths are slash-separated; empty destination means root.", true, StandaloneRevision.Required, [], ["get_resource_folders"]);
        RegisterStandalone<UpdateImageAssetMetadataCommand, UpdateAssetMetadataArguments>("update_asset_metadata", "Asset", "Atomically rename or move images.", true, StandaloneRevision.Required, [], ["list_assets"]);
        RegisterStandalone<DeleteImageAssetsCommand, DeleteAssetArguments>("delete_asset", "Asset", "Delete unused images atomically.", true, StandaloneRevision.Required, [], ["list_assets", "find_asset_usages"]);
        RegisterStandalone<ReplaceImageAssetCommand, ReplaceAssetArguments>("replace_asset", "Asset", "Replace image bytes without changing identity.", true, StandaloneRevision.Required, [], ["list_assets", "find_asset_usages"]);
        var available = DocumentCommandRegistry.Descriptors.Where(d => d.Channels.HasFlag(DocumentCommandChannel.McpBatch)).Select(d => d.CommandType).ToHashSet();
        if (!available.SetEquals(entries.Values.Where(b => b.SupportsBatch).Select(b => b.Application.CommandType)))
            throw new InvalidOperationException("MCP batch bindings do not cover the application registry.");
        return entries;
    }

    private sealed class CreatePageArguments
    {
        public CreatePageArguments() { }
        public Guid? PageId { get; init; }
        public string? Name { get; init; }
    }

    private sealed class UpsertStyleArguments { public required DesignStyle Style { get; init; } }
    private sealed class DeleteStyleArguments { public required Guid StyleId { get; init; } }
    private sealed class RenameDocumentArguments { public required string Name { get; init; } }
    private sealed class DeletePageArguments { public required Guid PageId { get; init; } }
    private sealed class RestoreVersionArguments { public required Guid VersionId { get; init; } }
    private sealed class ImportDesignTokensArguments
    {
        public required string LightJson { get; init; }
        public required string DarkJson { get; init; }
        public required IReadOnlyDictionary<string, TokenType> DimensionTypes { get; init; }
        public IReadOnlyDictionary<string, TokenCategory>? DimensionCategories { get; init; }
        public IReadOnlyDictionary<string, TokenCategory>? NumberCategories { get; init; }
    }
    private sealed class SetDatasetConnectorArguments { public required Guid DatasetId { get; init; } public required string ConnectorId { get; init; } }
    private sealed class RemoveDatasetConnectorArguments { public required Guid DatasetId { get; init; } }

    private sealed class RenamePageArguments
    {
        public RenamePageArguments() { }
        public required Guid PageId { get; init; }
        public required string Name { get; init; }
    }

    private sealed class CreateScreenArguments
    {
        public CreateScreenArguments() { }
        public required Guid PageId { get; init; }
        public required double Width { get; init; }
        public required double Height { get; init; }
        public Guid? ScreenId { get; init; }
        public string? Name { get; init; }
    }

    private sealed class RenameScreenArguments
    {
        public RenameScreenArguments() { }
        public required Guid ScreenId { get; init; }
        public required string Name { get; init; }
    }

    private sealed class ResizeScreenArguments
    {
        public ResizeScreenArguments() { }
        public required Guid ScreenId { get; init; }
        public required double Width { get; init; }
        public required double Height { get; init; }
    }

    private sealed class DuplicateScreenArguments
    {
        public DuplicateScreenArguments() { }
        public required Guid ScreenId { get; init; }
        public Guid? NewScreenId { get; init; }
        public string? Name { get; init; }
    }

    private sealed class CreatePathArguments
    {
        public CreatePathArguments() { }
        public required Guid ParentId { get; init; }
        public required string PathData { get; init; }
        public double? X { get; init; }
        public double? Y { get; init; }
        public double? Width { get; init; }
        public double? Height { get; init; }
        public double? BorderWidth { get; init; }
        public string? BorderColor { get; init; }
        public Guid? NodeId { get; init; }
    }

    private sealed class SetPathArguments
    {
        public SetPathArguments() { }
        public required Guid NodeId { get; init; }
        public required string PathData { get; init; }
    }

    private sealed class CreateNodeArguments
    {
        public CreateNodeArguments() { }
        public required Guid ParentId { get; init; }
        public required string Kind { get; init; }
        public Dictionary<string, JsonElement>? Properties { get; init; }
        public Guid? NodeId { get; init; }
        public string? Name { get; init; }
    }

    private sealed class RenameNodeArguments
    {
        public RenameNodeArguments() { }
        public required Guid NodeId { get; init; }
        public required string Name { get; init; }
    }

    private sealed class ReplaceDocumentTextArguments
    {
        public ReplaceDocumentTextArguments() { }
        public required string Query { get; init; }
        public required string Replacement { get; init; }
        public string Field { get; init; } = "text";
        public bool CaseSensitive { get; init; }
        public Guid? NodeId { get; init; }
    }

    private sealed class CopyNodesArguments
    {
        public CopyNodesArguments() { }
        public required Guid[] NodeIds { get; init; }
        public required Guid TargetParentId { get; init; }
        public long? SourceRevision { get; init; }
    }

    private sealed class SetDesignIntentArguments
    {
        public SetDesignIntentArguments() { }
        public required Guid TargetId { get; init; }
        public string? UserIntent { get; init; }
        public string? DesignRationale { get; init; }
    }

    private sealed class SetNodeTagArguments
    {
        public SetNodeTagArguments() { }
        public required Guid NodeId { get; init; }
        public required string? Tag { get; init; }
    }

    private sealed class SetNodeSemanticKeyArguments
    {
        public SetNodeSemanticKeyArguments() { }
        public required Guid NodeId { get; init; }
        public required string? SemanticKey { get; init; }
    }

    private sealed class MoveNodeArguments
    {
        public MoveNodeArguments() { }
        public required Guid NodeId { get; init; }
        public required Guid ExpectedParentId { get; init; }
        public required Guid TargetParentId { get; init; }
        public required int Position { get; init; }
    }

    private sealed class DeleteNodeArguments
    {
        public DeleteNodeArguments() { }
        public required Guid NodeId { get; init; }
    }

    private sealed class SetNodePropertiesArguments
    {
        public SetNodePropertiesArguments() { }
        public required Guid NodeId { get; init; }
        public required Dictionary<string, JsonElement> Properties { get; init; }
        public Guid? ExpectedParentId { get; init; }
    }

    private sealed class RemoveNodePropertiesArguments
    {
        public RemoveNodePropertiesArguments() { }
        public required Guid NodeId { get; init; }
        public required string[] Properties { get; init; }
    }

    private sealed class CreateScreenVariantArguments
    {
        public CreateScreenVariantArguments() { }
        public required Guid ScreenId { get; init; }
        public required Guid VariantId { get; init; }
        public required string Name { get; init; }
        public ViewportWidthRange? WidthRange { get; init; }
    }

    private sealed class EditScreenBreakpointArguments
    {
        public EditScreenBreakpointArguments() { }
        public required Guid ScreenId { get; init; }
        public required Guid VariantId { get; init; }
        public required string? Name { get; init; }
        public required ViewportWidthRange? WidthRange { get; init; }
    }

    private sealed class SetScreenVariantPropertiesArguments
    {
        public SetScreenVariantPropertiesArguments() { }
        public required Guid ScreenId { get; init; }
        public required Guid VariantId { get; init; }
        public required Guid NodeId { get; init; }
        public required Dictionary<string, JsonElement> Properties { get; init; }
    }

    private sealed class RemoveScreenVariantOverrideArguments
    {
        public RemoveScreenVariantOverrideArguments() { }
        public required Guid ScreenId { get; init; }
        public required Guid VariantId { get; init; }
        public required Guid NodeId { get; init; }
        public required string Property { get; init; }
    }

    private sealed class CreateTokenArguments
    {
        public CreateTokenArguments() { }
        public required string Name { get; init; }
        public required string Type { get; init; }
        public required JsonElement Light { get; init; }
        public required JsonElement Dark { get; init; }
        public string? Category { get; init; }
        public Guid? TokenId { get; init; }
    }

    private sealed class SetTokenValueArguments
    {
        public SetTokenValueArguments() { }
        public required Guid TokenId { get; init; }
        public required string Theme { get; init; }
        public required JsonElement Value { get; init; }
    }

    private sealed class RenameTokenArguments
    {
        public RenameTokenArguments() { }
        public required Guid TokenId { get; init; }
        public required string Name { get; init; }
    }

    private sealed class DeleteTokenArguments
    {
        public DeleteTokenArguments() { }
        public required Guid TokenId { get; init; }
    }

    private sealed class CreateVariableArguments
    {
        public CreateVariableArguments() { }
        public required PrototypeVariable Variable { get; init; }
    }

    private sealed class UpdateVariableArguments
    {
        public UpdateVariableArguments() { }
        public required PrototypeVariable Variable { get; init; }
    }

    private sealed class DeleteVariableArguments
    {
        public DeleteVariableArguments() { }
        public required Guid VariableId { get; init; }
    }

    private sealed class SetPropertyBindingArguments
    {
        public SetPropertyBindingArguments() { }
        public required Guid NodeId { get; init; }
        public required string Property { get; init; }
        public BehaviorExpression? Expression { get; init; }
        public string? Dsl { get; init; }
    }

    private sealed class RemovePropertyBindingArguments
    {
        public RemovePropertyBindingArguments() { }
        public required Guid NodeId { get; init; }
        public required string Property { get; init; }
    }

    private sealed class CreateScenarioArguments
    {
        public CreateScenarioArguments() { }
        public required Guid ScreenId { get; init; }
        public required Guid NodeId { get; init; }
        public required string Event { get; init; }
        public required PreviewAction[] Actions { get; init; }
        public Guid? ScenarioId { get; init; }
        public Guid? InteractionPointId { get; init; }
    }

    private sealed class UpdateScenarioArguments
    {
        public UpdateScenarioArguments() { }
        public required Guid ScenarioId { get; init; }
        public required Guid ScreenId { get; init; }
        public required Guid NodeId { get; init; }
        public required string Event { get; init; }
        public required PreviewAction[] Actions { get; init; }
        public Guid? InteractionPointId { get; init; }
    }

    private sealed class DeleteScenarioArguments
    {
        public DeleteScenarioArguments() { }
        public required Guid ScenarioId { get; init; }
    }

    private sealed class CreateComponentInstanceArguments
    {
        public CreateComponentInstanceArguments() { }
        public required Guid ComponentId { get; init; }
        public required Guid ParentId { get; init; }
        public required int Position { get; init; }
        public Guid? NodeId { get; init; }
    }

    private sealed class SetInstanceParameterArguments
    {
        public SetInstanceParameterArguments() { }
        public required Guid NodeId { get; init; }
        public required Guid ParameterId { get; init; }
        public required ComponentValue Value { get; init; }
    }

    private sealed class ResetInstanceParameterArguments
    {
        public ResetInstanceParameterArguments() { }
        public required Guid NodeId { get; init; }
        public required Guid ParameterId { get; init; }
    }

    private sealed class SetInstanceVariantArguments
    {
        public SetInstanceVariantArguments() { }
        public required Guid NodeId { get; init; }
        public required Guid? VariantId { get; init; }
    }

    private sealed class SetComponentSlotContentArguments
    {
        public SetComponentSlotContentArguments() { }
        public required Guid NodeId { get; init; }
        public required Guid SlotId { get; init; }
        public required Guid[] ContentNodeIds { get; init; }
    }

    private sealed class DetachComponentInstanceArguments
    {
        public DetachComponentInstanceArguments() { }
        public required Guid NodeId { get; init; }
    }

    private sealed class CreateDatasetArguments
    {
        public CreateDatasetArguments() { }
        public required string Name { get; init; }
        public required string FixtureJson { get; init; }
        public Guid? DatasetId { get; init; }
    }

    private sealed class ReplaceDatasetFixtureArguments
    {
        public ReplaceDatasetFixtureArguments() { }
        public required Guid DatasetId { get; init; }
        public required string FixtureJson { get; init; }
    }

    private sealed class RenameDatasetArguments
    {
        public RenameDatasetArguments() { }
        public required Guid DatasetId { get; init; }
        public required string Name { get; init; }
    }

    private sealed class DeleteDatasetArguments
    {
        public DeleteDatasetArguments() { }
        public required Guid DatasetId { get; init; }
    }

    private sealed class CreateDatasetFromCsvArguments
    {
        public CreateDatasetFromCsvArguments() { }
        public required string Name { get; init; }
        public required string Csv { get; init; }
        public Guid? DatasetId { get; init; }
    }

    private sealed class ReplaceDatasetFixtureFromCsvArguments
    {
        public ReplaceDatasetFixtureFromCsvArguments() { }
        public required Guid DatasetId { get; init; }
        public required string Csv { get; init; }
    }

    private sealed class SetRepeaterArguments
    {
        public SetRepeaterArguments() { }
        public required Guid NodeId { get; init; }
        public required NodeRepeater? Repeater { get; init; }
    }

    private sealed class CreateDefaultControlTemplateArguments
    {
        public CreateDefaultControlTemplateArguments() { }
        public required Guid NodeId { get; init; }
        public required Guid ComponentId { get; init; }
    }

    private sealed class SetControlTemplateArguments
    {
        public SetControlTemplateArguments() { }
        public required Guid NodeId { get; init; }
        public required ControlTemplateConfiguration? ControlTemplate { get; init; }
    }

    private sealed class SetControlTemplateRolesArguments
    {
        public SetControlTemplateRolesArguments() { }
        public required Guid ComponentId { get; init; }
        public required ControlTemplateMetadata? ControlTemplateRoles { get; init; }
    }

    private sealed class SetTabControlArguments
    {
        public SetTabControlArguments() { }
        public required Guid NodeId { get; init; }
        public required TabControlDefinition TabControl { get; init; }
    }

    private sealed class DuplicateTabArguments
    {
        public DuplicateTabArguments() { }
        public required Guid NodeId { get; init; }
        public required Guid NewNodeId { get; init; }
    }

    private class GuidedScenarioArguments
    {
        public required string Markdown { get; init; }
        public required Guid StartScreenId { get; init; }
        public IReadOnlyDictionary<string, GuidedTargetBinding>? Bindings { get; init; }
    }

    private sealed class CreateGuidedScenarioArguments : GuidedScenarioArguments
    {
        public Guid? ScenarioId { get; init; }
    }

    private sealed class UpdateGuidedScenarioArguments : GuidedScenarioArguments
    {
        public required Guid ScenarioId { get; init; }
    }

    private sealed class DeleteGuidedScenarioArguments
    {
        public required Guid ScenarioId { get; init; }
    }

    private sealed class CreateGuideArguments
    {
        public CreateGuideArguments() { }
        public required Guid ScreenId { get; init; }
        public required string Axis { get; init; }
        public required double Position { get; init; }
        public Guid? GuideId { get; init; }
    }

    private sealed class MoveGuideArguments
    {
        public MoveGuideArguments() { }
        public required Guid ScreenId { get; init; }
        public required Guid GuideId { get; init; }
        public required double Position { get; init; }
    }

    private sealed class DeleteGuideArguments
    {
        public DeleteGuideArguments() { }
        public required Guid ScreenId { get; init; }
        public required Guid GuideId { get; init; }
    }

    private sealed class DeleteScreenArguments
    {
        public DeleteScreenArguments() { }
        public required Guid ScreenId { get; init; }
    }

    private sealed class SetDocumentCoverArguments
    {
        public required Guid? AssetId { get; init; }
    }

    private sealed class SaveVersionArguments
    {
        public SaveVersionArguments() { }
        public required string Name { get; init; }
    }

    private sealed class GroupNodesArguments
    {
        public GroupNodesArguments() { }
        public required Guid[] NodeIds { get; init; }
        public Guid? GroupId { get; init; }
        public string? Name { get; init; }
    }

    private sealed class UngroupNodesArguments
    {
        public UngroupNodesArguments() { }
        public required Guid GroupId { get; init; }
    }

    private sealed class ConvertShapeToPathArguments
    {
        public ConvertShapeToPathArguments() { }
        public required Guid NodeId { get; init; }
    }

    private sealed class ConvertFrameToGroupArguments
    {
        public ConvertFrameToGroupArguments() { }
        public required Guid FrameId { get; init; }
    }

    private sealed class DuplicateGroupArguments
    {
        public DuplicateGroupArguments() { }
        public required Guid GroupId { get; init; }
        public Guid? NewGroupId { get; init; }
    }

    private sealed class SetExternalFontArguments
    {
        public required FontUploadMetadata Font { get; init; }
        public required string? ExternalUrl { get; init; }
    }

    private sealed class UploadAssetArguments
    {
        public UploadAssetArguments() { }
        public string? ContentType { get; init; }
        public string? ContentBase64 { get; init; }
        public Guid? AssetId { get; init; }
        public FontUploadMetadata? Font { get; init; }
        public string? Svg { get; init; }
        public string? Url { get; init; }
        public string? Name { get; init; }
        public McpAssetFile? File { get; init; }
    }

    private sealed class EditResourceFoldersArguments
    {
        public required string Kind { get; init; }
        public required string Action { get; init; }
        public string? Source { get; init; }
        public string? Destination { get; init; }
        public IReadOnlyList<Guid>? ResourceIds { get; init; }
        public bool Promote { get; init; }
    }

    private sealed class UpdateAssetMetadataArguments
    {
        public required IReadOnlyDictionary<Guid, string> Names { get; init; }
    }
    private sealed class DeleteAssetArguments
    {
        public required IReadOnlyList<Guid> AssetIds { get; init; }
    }
    private sealed class ReplaceAssetArguments
    {
        public required Guid AssetId { get; init; }
        public required string ContentType { get; init; }
        public required string ContentBase64 { get; init; }
    }

    private static McpWriteOutcome Outcome(CommandResult result, string fallback, IReadOnlyDictionary<string, Guid>? references) =>
        new(result.Code, result.CommandId, result.Revision, result.Accepted ? null : result.Explanation ?? fallback,
            result.Property, result.Expected, result.Actual, ReferenceIds: result.Accepted ? references : null, PropertyPath: result.PropertyPath ?? result.Property);

    private static async Task<McpWriteOutcome> DuplicateTab(BindingContext context, DuplicateTabArguments args, string action, CancellationToken ct)
    {
        var step = await context.Scope.Handler.HandleAsync(new GroupEditCommand(context.DocumentId, Guid.NewGuid(), action, args.NewNodeId, [args.NodeId]), context.Actor, ct);
        return Outcome(step, "Cannot duplicate the selected tab subtree.", new Dictionary<string, Guid> { ["nodeId"] = args.NewNodeId });
    }

    private static JsonObject ArgumentSchema(Binding binding, bool standalone)
    {
        var schema = Options.GetJsonSchemaAsNode(binding.ArgumentsType,
            new JsonSchemaExporterOptions
            {
                TreatNullObliviousAsNonNullable = true,
                TransformSchemaNode = (context, node) =>
                {
                    if (context.TypeInfo.Type != typeof(ControlVisualState) ||
                        node is JsonObject { } reference && reference.ContainsKey("$ref"))
                        return node;
                    var mask = Enum.GetValues<ControlVisualState>().Aggregate(0, (value, flag) => value | (int)flag);
                    return new JsonObject
                    {
                        ["anyOf"] = new JsonArray(
                            new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = mask },
                            new JsonObject { ["type"] = "string" }),
                        ["description"] = "Visual state bitmask or comma-separated state names: " +
                            string.Join(", ", Enum.GetNames<ControlVisualState>()) +
                            ". Supported combinations depend on the control contract."
                    };
                }
            }).AsObject();
        var properties = schema["properties"]!.AsObject();
        var required = schema["required"] as JsonArray ?? new JsonArray();
        if (schema["required"] is null) schema["required"] = required;
        if (binding.InjectCommandId)
        {
            properties.Remove("commandId");
            var index = required.ToList().FindIndex(n => n?.GetValue<string>() == "commandId");
            if (index >= 0) required.RemoveAt(index);
        }
        // These arguments are string-backed on the wire, but the shared
        // normalizer accepts only exact domain enum names.
        void EnumValues<T>(string name, bool nullable = false) where T : struct, Enum
        {
            if (properties[name] is not JsonObject field) return;
            field["enum"] = new JsonArray(Enum.GetNames<T>().Select(n => (JsonNode?)JsonValue.Create(n))
                .Concat(nullable ? new JsonNode?[] { null } : []).ToArray());
        }
        if (binding.ArgumentsType == typeof(CreateTokenArguments))
        {
            EnumValues<TokenType>("type");
            EnumValues<TokenCategory>("category", nullable: true);
        }
        if (binding.ArgumentsType == typeof(SetTokenValueArguments)) EnumValues<TokenTheme>("theme");
        if (binding.ArgumentsType == typeof(CreateScenarioArguments) || binding.ArgumentsType == typeof(UpdateScenarioArguments))
            EnumValues<PreviewEvent>("event");
        if (binding.ArgumentsType == typeof(CreatePathArguments) || binding.ArgumentsType == typeof(SetPathArguments))
            properties["pathData"] = McpPropertyContracts.PathSchema();
        if (typeof(GuidedScenarioArguments).IsAssignableFrom(binding.ArgumentsType))
            properties["markdown"]!.AsObject()["maxLength"] = DocumentGuide.MaxMarkdownLength;
        if (binding.ArgumentsType == typeof(CreateGuideArguments))
            properties["axis"]!.AsObject()["enum"] = new JsonArray("x", "y");
        if (binding.ArgumentsType == typeof(CreateScreenArguments))
            foreach (var axis in new[] { "width", "height" })
                properties[axis]!.AsObject()["minimum"] = AddScreenCommand.MinimumDimension;
        if (standalone)
        {
            properties["commandId"] = Options.GetJsonSchemaAsNode(typeof(Guid?));
            if (binding.Revision != StandaloneRevision.None)
            {
                properties["expectedRevision"] = Options.GetJsonSchemaAsNode(binding.Revision == StandaloneRevision.Required ? typeof(long) : typeof(long?));
                if (binding.Revision == StandaloneRevision.Required) required.Add("expectedRevision");
            }
        }
        return schema;
    }

    internal static JsonObject? StandaloneSchema(string command)
    {
        if (!Bindings.TryGetValue(command, out var binding) || !binding.SupportsStandalone) return null;
        var schema = ArgumentSchema(binding, true);
        if (command == "upload_asset") ApplyAssetContract(schema);
        schema["properties"]!["targetDocumentId"] = McpServiceRegistration.TargetDocumentSchema();
        schema["properties"]!["responseFormat"] = McpServiceRegistration.ResponseFormatSchema();
        return schema;
    }

    private static void ApplyAssetContract(JsonObject schema)
    {
        schema["properties"]!["contentType"]!["enum"] = JsonSerializer.SerializeToNode(DocumentAssetContentFormat.SupportedContentTypes);
        schema["properties"]!["contentBase64"]!["maxLength"] = McpAssetTools.MaxEncodedAssetLength;
        schema["properties"]!["svg"]!["maxLength"] = DocumentAssetValidator.MaxAssetBytes;
        schema["properties"]!["url"]!["maxLength"] = 8192;
        schema["properties"]!["name"]!["maxLength"] = ImageAssetNames.MaxLength;
        schema["properties"]!["name"]!["description"] = "Optional image path, e.g. Illustration/Coast house. No whitespace around path separators.";
        // A file parameter has the OpenAI-prescribed object shape. The field itself is optional.
        schema["properties"]!["file"] = JsonNode.Parse("""
            {"type":"object","description":"An image file supplied by ChatGPT or another client with a temporary HTTPS download URL.","properties":{"download_url":{"type":"string","format":"uri","maxLength":8192},"file_id":{"type":"string","minLength":1,"maxLength":256},"mime_type":{"type":"string"},"file_name":{"type":"string"}},"required":["download_url","file_id"],"additionalProperties":false}
            """);
        schema["oneOf"] = JsonNode.Parse("""
            [
              {"required":["svg"],"properties":{"svg":{"type":"string"},"contentType":{"enum":["image/svg+xml",null]},"font":{"type":"null"},"url":{"type":"null"},"contentBase64":{"type":"null"},"file":{"type":"null"}}},
              {"required":["url"],"properties":{"url":{"type":"string"},"font":{"type":"null"},"svg":{"type":"null"},"contentBase64":{"type":"null"},"file":{"type":"null"}}},
              {"required":["contentBase64","contentType"],"properties":{"contentBase64":{"type":"string"},"font":{},"svg":{"type":"null"},"url":{"type":"null"},"file":{"type":"null"}}},
              {"required":["file"],"properties":{"file":{"type":"object"},"font":{"type":"null"},"svg":{"type":"null"},"url":{"type":"null"},"contentBase64":{"type":"null"}}}
            ]
            """);
    }

    private sealed record CatalogRow(string Name, string Description, string Category, bool SupportsStandalone,
        bool SupportsBatch, bool MutatesDocument, bool ReadOnly, string Scope, CommandRevisionPolicy? RevisionPolicy);

    private static bool DocumentMutation(string name) => Bindings.ContainsKey(name) ||
        name is "create_document" or "duplicate_document" or "undo_document" or "redo_document" or "import_component_package" or "execute_batch";

    private static string Category(string name, bool readOnly) => Bindings.TryGetValue(name, out var binding) ? binding.Category :
        McpServiceRegistration.IsStaticDiscoveryTool(name) ? "Discovery" :
        name is "simulate_preview" or "manage_preview_session" or "start_component_playground" or "render_screen" or "compare_screen" or "run_guided_scenario" ? "Preview" :
        DocumentMutation(name) ? "Document" : readOnly ? "Read" : "Transfer";

    private static int SearchRank(string name, string? search)
    {
        if (string.IsNullOrEmpty(search) || name.Equals(search, StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.Split('_').Contains(search, StringComparer.OrdinalIgnoreCase)) return 1;
        return name.Contains(search, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
    }

    private static string ShortDescription(string description)
    {
        const int max = 240;
        if (description.Length <= max) return description;
        var end = description.LastIndexOf(' ', max - 1);
        return description[..(end > 0 ? end : max - 1)] + "…";
    }

    private static string Scope(string name) => McpServiceRegistration.IsAccountTool(name) ? "account" : "document";

    [McpServerTool(Name = "list_commands", ReadOnly = true), Description("Page through all available MCP tools and batch-only commands. Search by name/description or category; mutationsOnly=true excludes read and transient operations. Use get_command_schema for arguments.")]
    public CallToolResult ListCommands(string? search = null, string? category = null, int offset = 0, int limit = 10, bool mutationsOnly = false)
    {
        if (offset < 0 || limit is < 1 or > 100 || search?.Length > 256 || category?.Length > 64)
            return McpReadTools.Result("INVALID_QUERY", null);
        var published = catalog.Describe();
        var rows = published.Select(t =>
        {
            Bindings.TryGetValue(t.Name, out var binding);
            return new CatalogRow(t.Name, binding?.Description ?? t.Description, Category(t.Name, t.ReadOnly),
                true, binding?.SupportsBatch == true, DocumentMutation(t.Name), t.ReadOnly,
                Scope(t.Name), binding?.Application.Revision);
        }).Concat(Bindings.Where(p => !p.Value.SupportsStandalone).Select(p => new CatalogRow(p.Key, p.Value.Description,
            p.Value.Category, false, p.Value.SupportsBatch, true, false, "document", p.Value.Application.Revision)));
        var matches = rows.Where(p => (!mutationsOnly || p.MutatesDocument) &&
            (category is null || p.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
            (search is null || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Description.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(p => SearchRank(p.Name, search)).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
        return McpReadTools.Result("OK", new { offset, limit, total = matches.Length,
            items = matches.Skip(offset).Take(limit).Select(p => p with { Description = ShortDescription(p.Description) }).ToArray(),
            categories = rows.Select(p => p.Category).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            hasMore = (long)offset + limit < matches.Length },
            requestedLimit: limit, availableFilters: ["search", "category", "mutationsOnly", "offset", "limit"]);
    }

    [McpServerTool(Name = "get_command_schema", ReadOnly = true), Description("Read the typed wire contract of any published tool or batch-only document command. Batch arguments are shown after reference resolution and exclude commandId and expectedRevision. Use relatedDiscovery for context-dependent property and token contracts. Set section to summary, input or result. detail=full expands recursive arguments; compact is the default.")]
    public CallToolResult GetCommandSchema(string command, string section = "all", string detail = "compact")
    {
        if (section is not ("all" or "summary" or "input" or "result") || detail is not ("compact" or "full")) return McpReadTools.Result("INVALID_QUERY", null);
        if (string.IsNullOrEmpty(command)) return McpReadTools.Result("COMMAND_NOT_FOUND", null);
        if (!Bindings.TryGetValue(command, out var binding))
        {
            var tool = catalog.Get(command, detail == "full");
            if (tool is null) return McpReadTools.Result("COMMAND_NOT_FOUND", null);
            var readOnly = tool.Annotations?.ReadOnlyHint == true;
            return McpReadTools.Result("OK", new { command, description = tool.Description, category = Category(command, readOnly), supportsStandalone = true,
                supportsBatch = false, mutatesDocument = DocumentMutation(command), readOnly, scope = Scope(command),
                standaloneInputSchema = section is "all" or "input" ? (JsonElement?)tool.InputSchema : null,
                referenceFields = Array.Empty<string>(), relatedDiscovery = Array.Empty<string>() });
        }
        JsonObject? Project(JsonObject? value, bool batch = false) => value is null || detail == "full" ? value : McpToolCatalog.Compact(command, value, batch);
        return McpReadTools.Result("OK", new { command, description = binding.Description, binding.Category, binding.SupportsStandalone, binding.SupportsBatch, mutatesDocument = true, readOnly = false, scope = "document",
            standaloneInputSchema = section is "all" or "input" ? Project(StandaloneSchema(command)) : null,
            batchInputSchema = (section is "all" or "input") && binding.SupportsBatch ? Project(ArgumentSchema(binding, false), true) : null,
            resultSchema = section is "all" or "result" ? ResultSchema(binding) : null,
            batchResultSchema = (section is "all" or "result") && binding.SupportsBatch ? BatchStepSchema(binding) : null,
            referenceFields = binding.SupportsBatch ? binding.ReferenceFields : [],
            referenceSyntax = binding.SupportsBatch ? new { syntax = "{\"$ref\":\"operationId.field\"}", resolution = "Before typed argument parsing; only fields declared by a previous successful operation are available." } : null,
            relatedDiscovery = binding.RelatedDiscovery }, availableFilters: ["section"], suggestedArguments: new { section = "summary" });
    }

    private static JsonObject BatchStepSchema(Binding binding)
    {
        var properties = new JsonObject
        {
            ["id"] = new JsonObject { ["type"] = "string" },
            ["status"] = new JsonObject { ["const"] = "ACCEPTED" }
        };
        var required = new JsonArray("id", "status");
        foreach (var field in binding.ReferenceFields)
        {
            properties[field] = Options.GetJsonSchemaAsNode(typeof(Guid));
            required.Add(field);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = properties,
            ["required"] = required, ["additionalProperties"] = false };
    }

    private static JsonObject ResultSchema(Binding binding)
    {
        var properties = new JsonObject
        {
            ["status"] = Options.GetJsonSchemaAsNode(typeof(string)),
            ["code"] = Options.GetJsonSchemaAsNode(typeof(string)),
            ["commandId"] = Options.GetJsonSchemaAsNode(typeof(Guid)),
            ["revision"] = Options.GetJsonSchemaAsNode(typeof(long?)),
            ["id"] = Options.GetJsonSchemaAsNode(typeof(string))
        };
        foreach (var field in binding.ReferenceFields) properties[field] = Options.GetJsonSchemaAsNode(typeof(Guid));
        foreach (var field in new[] { "message", "property", "propertyPath", "expected", "actual" })
            properties[field] = Options.GetJsonSchemaAsNode(typeof(string));
        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = new JsonArray("status") };
    }

    // Retain JsonElement so malformed input reaches the executor and yields a structured,
    // revision-preserving batch rejection. tools/list advertises the required object shape.
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Operation(string Id, string Command, JsonElement Arguments);

    [McpServerTool(Name = "execute_batch"), Description("Execute 1–128 document mutations atomically at expectedRevision, maximum 1 MiB. Discover supported commands with list_commands and their arguments with get_command_schema. Each operation's arguments must be a JSON object, not a JSON-encoded string. Nested commandId and expectedRevision are prohibited. Use a unique operation id and a single-property $ref object pointing to a previous operation ID and its declared result field. One durable revision; failures roll back all changes. Repeat commandId to retrieve the original outcome.")]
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
                code = result.Code, message = batch.Message, property = batch.Property, command = batch.Command,
                propertyPath = batch.PropertyPath, expected = batch.Expected, actual = batch.Actual, rolledBack = true }, Options), true);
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
            BatchExecution Fail(string code, string message, string? property = null,
                string? path = null, string? expected = null, string? actual = null) =>
                new(code, new BatchResult(BatchResultKind.Mcp, FailedOperation: operation?.Id, OperationIndex: index, Message: message, Property: property)
                { Command = operation?.Command is { } name ? McpPropertyDiagnostics.SafePath(name) : null,
                    PropertyPath = path ?? property, Expected = expected, Actual = actual });
            if (operation is null || string.IsNullOrWhiteSpace(operation.Id) || operation.Id.Length > 128 ||
                operation.Id.Contains('.') || prior.ContainsKey(operation.Id))
                return Fail("INVALID_BATCH", "Operation IDs must be unique, nonempty, at most 128 characters, and cannot contain a dot.");
            if (operation.Command is null || !Bindings.TryGetValue(operation.Command, out var binding) || binding.Execute is null)
                return Fail("INVALID_BATCH", "Command is not supported by execute_batch.");
            JsonObject? resolved = null;
            try
            {
                resolved = Resolve(operation.Arguments, prior, "$") as JsonObject
                    ?? throw new JsonException("Expected an arguments object.");
                if (resolved.ContainsKey("commandId") || resolved.ContainsKey("expectedRevision"))
                {
                    var forbidden = resolved.ContainsKey("commandId") ? "commandId" : "expectedRevision";
                    return Fail("INVALID_BATCH", "Nested commandId and expectedRevision are not allowed.",
                        "arguments." + forbidden, expected: "Batch envelope only", actual: "Nested argument");
                }
                var outcome = await binding.Execute(new(grant.DocumentId, actor, scope, writeOperations), resolved, ct);
                if (!outcome.Accepted)
                    return Fail(outcome.Code, outcome.Message ?? "The command was rejected.", outcome.Property, outcome.PropertyPath, outcome.Expected, outcome.Actual);
                var references = new Dictionary<string, Guid>(StringComparer.Ordinal);
                foreach (var field in binding.ReferenceFields)
                {
                    if (outcome.ReferenceIds?.TryGetValue(field, out var value) != true || value == Guid.Empty)
                        return Fail("INVALID_COMMAND_RESULT", "The command did not return a declared result reference.",
                            "results." + field, expected: "Nonempty GUID", actual: "Missing result reference");
                    references.Add(field, value);
                }
                var item = new BatchStepResult(operation.Id) { ReferenceIds = references };
                prior.Add(operation.Id, item);
                results.Add(item);
            }
            catch (McpContractException error)
            {
                return Fail(error.Code, error.Message, error.Property, error.Property, error.Expected, error.Actual);
            }
            catch (JsonException error)
            {
                var detail = McpBatchArgumentDiagnostics.Describe(
                    resolved is null ? operation.Arguments : JsonSerializer.SerializeToElement(resolved, Options),
                    ArgumentSchema(binding, false), error.Path);
                return Fail("INVALID_BATCH_ARGUMENTS", detail.Message, detail.Property, detail.Property, detail.Expected, detail.Actual);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                return Fail("INVALID_BATCH_ARGUMENTS", "Invalid arguments for the declared command.",
                    "arguments", expected: "Declared command arguments", actual: "Invalid argument");
            }
        }
        return new("ACCEPTED", new(BatchResultKind.Mcp, results.ToArray()));
    }

    private static IEnumerable<KeyValuePair<string, Guid>> References(BatchStepResult step)
    {
        if (step.ReferenceIds is { } references)
        {
            foreach (var field in references) yield return field;
            yield break;
        }
        // Legacy typed receipt fields remain readable without a document migration.
        foreach (var field in new (string Name, Guid? Value)[]
        {
            ("pageId", step.PageId), ("screenId", step.ScreenId), ("nodeId", step.NodeId),
            ("tokenId", step.TokenId), ("scenarioId", step.ScenarioId), ("componentId", step.ComponentId),
            ("parameterId", step.ParameterId), ("variantId", step.VariantId), ("datasetId", step.DatasetId)
        })
            if (field.Value is Guid value) yield return new(field.Name, value);
    }

    private static Dictionary<string, object> WireStep(BatchStepResult step)
    {
        var result = new Dictionary<string, object> { ["id"] = step.Id, ["status"] = "ACCEPTED" };
        foreach (var field in References(step)) result.Add(field.Key, field.Value);
        return result;
    }

    private static JsonNode? Resolve(JsonElement value, IReadOnlyDictionary<string, BatchStepResult> prior, string path)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("$ref", out var reference))
            {
                var safePath = McpPropertyDiagnostics.SafePath("arguments" + path[1..]);
                McpContractException Invalid(string expected, string actual) => new("INVALID_BATCH_ARGUMENTS",
                    "Invalid batch result reference.", safePath, expected, actual);
                if (value.EnumerateObject().Count() != 1 || reference.ValueKind != JsonValueKind.String)
                    throw Invalid("Single-property object with a string $ref", reference.ValueKind != JsonValueKind.String
                        ? reference.ValueKind.ToString() : "Additional object members");
                var parts = reference.GetString()!.Split('.');
                if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
                    throw Invalid("operationId.field", "Invalid reference syntax");
                if (!prior.TryGetValue(parts[0], out var source))
                    throw Invalid("Previous successful operation ID", "Unknown or forward operation reference");
                var fields = References(source).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                if (!fields.TryGetValue(parts[1], out var target))
                    throw Invalid(fields.Count == 0 ? "An operation that returns a reference" :
                        string.Join(", ", fields.Keys.Order(StringComparer.Ordinal)), "Undeclared result field");
                if (target == Guid.Empty) throw Invalid("Nonempty GUID", "Empty GUID");
                return JsonValue.Create(target);
            }
            var obj = new JsonObject();
            foreach (var member in value.EnumerateObject())
            {
                var memberPath = path + "." + member.Name;
                if (obj.ContainsKey(member.Name))
                    throw new McpContractException("INVALID_BATCH_ARGUMENTS", "Duplicate argument.",
                        McpPropertyDiagnostics.SafePath("arguments" + memberPath[1..]), "Unique property", "Duplicate property");
                obj.Add(member.Name, Resolve(member.Value, prior, memberPath));
            }
            return obj;
        }
        if (value.ValueKind == JsonValueKind.Array) return new JsonArray(value.EnumerateArray().Select((v, i) => Resolve(v, prior, path + "[" + i + "]")).ToArray());
        if (value.ValueKind == JsonValueKind.Undefined) throw new JsonException("Missing arguments.", path, null, null);
        return JsonNode.Parse(value.GetRawText());
    }

    private static CallToolResult Respond(JsonElement value, bool error) =>
        new() { IsError = error, StructuredContent = value, Content = [] };
}
