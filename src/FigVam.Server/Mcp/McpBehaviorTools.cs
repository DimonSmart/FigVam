using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpBehaviorTools(IHttpContextAccessor accessor, IDocumentStateReader reader, IDocumentAuthorization authorization, INodeProfile profile)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;

    private async Task<CallToolResult> Read(long? revision, Func<DocumentState, CallToolResult> read, CancellationToken ct)
    {
        if (!await authorization.CanReadAsync(new(Grant.UserId), Grant.DocumentId, ct)) return McpReadTools.Result("ACCESS_DENIED", null);
        if (revision < 0) return McpReadTools.Result("INVALID_REVISION", null);
        var result = await reader.ReadAsync(Grant.DocumentId, revision, ct);
        return result.State is { } state ? read(state) : McpReadTools.Result(result.Code, null);
    }

    [McpServerTool(Name = "list_variables", ReadOnly = true), Description("Page through saved prototype variable definitions.")]
    public Task<CallToolResult> ListVariables(long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default)
        => Read(revision, state => McpReadTools.ValidatePage(offset, limit) ??
            McpReadTools.Result("OK", new BehaviorVariablesResponse(state.Revision, state.Document.PrototypeVariables.Skip(offset).Take(limit).ToArray(),
                state.Document.PrototypeVariables.Count, offset, limit)), ct);

    [McpServerTool(Name = "get_variable", ReadOnly = true), Description("Read one saved prototype variable.")]
    public Task<CallToolResult> GetVariable(Guid variableId, long? revision = null, CancellationToken ct = default)
        => Read(revision, state => state.Document.PrototypeVariables.FirstOrDefault(v => v.Id == variableId) is { } variable
            ? McpReadTools.Result("OK", new { state.Revision, variable }) : McpReadTools.Result("BEHAVIOR_VARIABLE_NOT_FOUND", null), ct);

    [McpServerTool(Name = "get_variable_usages", ReadOnly = true), Description("Page through property and scenario usages of a variable.")]
    public Task<CallToolResult> GetVariableUsages(Guid variableId, long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default)
        => Read(revision, state =>
        {
            if (McpReadTools.ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
            if (!state.Document.PrototypeVariables.Any(v => v.Id == variableId)) return McpReadTools.Result("BEHAVIOR_VARIABLE_NOT_FOUND", null);
            var usages = DocumentBehaviorQueries.Usages(state.Document, variableId);
            return McpReadTools.Result("OK", new BehaviorUsagesResponse(state.Revision, usages.Skip(offset).Take(limit).ToArray(), usages.Count, offset, limit));
        }, ct);

    [McpServerTool(Name = "get_property_binding", ReadOnly = true), Description("Read saved DSL and prototype bindings, supported property types and supported public instance parameters. Parameter targets use parameter:<parameterId> as the property address. Set or remove Binding Context using property=context with set_property_binding or remove_property_binding; discover the effective source and ownership in bindingContext. Dataset, current item or keyed Single SelectedItem context uses a Value/Object binding; itemValue.useBindingContext=true refines a parent context. Asset parameters accept typed object-valued dataset/item references. includeSources pages eligible same-screen control-value sources without exposing protected values.")]
    public Task<CallToolResult> GetPropertyBinding(Guid nodeId, long? revision = null, bool includeSources = false,
        int sourceOffset = 0, int sourceLimit = 50, CancellationToken ct = default)
        => Read(revision, state =>
        {
            if (McpReadTools.ValidatePage(sourceOffset, sourceLimit, 100, "sourceOffset", "sourceLimit") is { } invalidPage) return invalidPage;
            if (DocumentBehaviorQueries.Binding(state, nodeId, profile) is not { } binding)
                return McpReadTools.Result("NODE_NOT_FOUND", null);
            var context = new { property = BindingContexts.Property, canSet = binding.CanSetBindingContext,
                setCommand = "set_property_binding", removeCommand = "remove_property_binding",
                expressionTypes = new[] { "datasetValue", "itemValue", "collectionState" },
                bindingOperation = "Value", expectedType = "Object", collectionField = "SelectedItem",
                relativePathFlag = "useBindingContext", expressionSchemaTool = "get_behavior_schema",
                ownerId = binding.BindingContextOwnerId, source = binding.BindingContextSource,
                ownership = binding.BindingContextOwnerId is null ? "None" : binding.BindingContextOwnerId == nodeId ? "Own" : "Inherited" };
            if (!includeSources) return McpReadTools.Result("OK", new { binding.Revision, binding.NodeId, binding.Bindings, binding.DslBindings, binding.DslSupportedProperties,
                binding.SupportedProperties, binding.SupportedParameters, binding.CanSetBindingContext, binding.BindingContextOwnerId,
                binding.BindingContextSource, bindingContext = context });
            var sources = DocumentBehaviorQueries.ControlSources(state.Document, nodeId);
            return McpReadTools.Result("OK", new { binding.Revision, binding.NodeId, binding.Bindings, binding.DslBindings, binding.DslSupportedProperties, binding.SupportedProperties, binding.SupportedParameters, binding.CanSetBindingContext, binding.BindingContextOwnerId, binding.BindingContextSource, bindingContext = context,
                controlSources = sources.Skip(sourceOffset).Take(sourceLimit).ToArray(), sourceTotal = sources.Count, sourceOffset, sourceLimit });
        }, ct);

    [McpServerTool(Name = "get_behavior_schema", ReadOnly = true), Description("Discover behavior types. Default summary lists action/expression kinds. Use section=actions or expressions and kind (e.g. navigate or literal) for one contract; detail=full requests exact nested schemas. Other sections: variables, collections, all.")]
    public CallToolResult GetBehaviorSchema(string section = "summary", string? kind = null, string detail = "compact")
    {
        if (section is not ("all" or "summary" or "expressions" or "variables" or "actions" or "collections") || detail is not ("compact" or "full") || (kind is not null && section is not ("actions" or "expressions")))
            return McpReadTools.Result("INVALID_QUERY", null, "Unknown schema section.");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };
        options.MakeReadOnly(populateMissingResolver: true);
        string[] Kinds(Type type) => options.GetTypeInfo(type).PolymorphismOptions!.DerivedTypes
            .Select(t => (string)t.TypeDiscriminator!).ToArray();
        JsonNode Project(JsonNode schema) => detail == "full" || schema is not JsonObject obj
            ? schema : McpSchemaProjection.Outline(obj, "Request detail=full for the exact contract; specify a kind for a single action/expression.");
        if (kind is not null)
        {
            var root = section == "actions" ? typeof(PreviewAction) : typeof(BehaviorExpression);
            var polymorphism = options.GetTypeInfo(root).PolymorphismOptions!;
            var derived = polymorphism.DerivedTypes.FirstOrDefault(t => Equals(t.TypeDiscriminator, kind));
            if (derived.DerivedType is null)
                return McpReadTools.Result("UNKNOWN_BEHAVIOR_KIND", null, "Choose one of: " + string.Join(", ", Kinds(root)));
            var schema = options.GetJsonSchemaAsNode(derived.DerivedType).AsObject();
            var discriminator = polymorphism.TypeDiscriminatorPropertyName;
            var properties = schema["properties"] as JsonObject;
            if (properties is null) schema["properties"] = properties = new JsonObject();
            properties[discriminator] = new JsonObject { ["const"] = kind };
            var required = schema["required"] as JsonArray;
            if (required is null) schema["required"] = required = new JsonArray();
            if (!required.Any(v => v?.GetValue<string>() == discriminator)) required.Add(discriminator);
            return McpReadTools.Result("OK", new { section, kind, detail, schema = Project(schema) });
        }
        return McpReadTools.Result("OK", new
        {
            expressionSchema = section is "all" or "expressions" ? Project(options.GetJsonSchemaAsNode(typeof(BehaviorExpression))) : null,
            variableSchema = section is "all" or "variables" ? Project(options.GetJsonSchemaAsNode(typeof(PrototypeVariable))) : null,
            actionSchema = section is "all" or "actions" ? Project(options.GetJsonSchemaAsNode(typeof(PreviewAction))) : null,
            collectionViewSchema = section is "all" or "collections" ? Project(options.GetJsonSchemaAsNode(typeof(CollectionView))) : null,
            detail, actionKinds = Kinds(typeof(PreviewAction)), expressionKinds = Kinds(typeof(BehaviorExpression)),
            dataBindingValueConventions = section is "all" or "collections" ? NodeDataBindingEvaluator.ValueConventions : null,
            previewEvents = ControlInteractionEngine.SupportedEvents,
            collectionViewSemantics = "SetCollectionView.value is a JSON string containing a complete CollectionView. Omitted members use model defaults; null restores the authored view. Empty sort/searchFields clear those lists. Use the discovered view for read-modify-write. Declarative SetPage and related operations preserve other members.",
            limits = new { variables = PrototypeVariable.MaxVariables, bindings = DocumentBehaviorValidator.MaxBindings,
                depth = BehaviorExpressions.MaxDepth, expressionNodes = BehaviorExpressions.MaxNodes, stringLength = PrototypeValue.MaxStringLength,
                variableNameLength = PrototypeVariable.MaxNameLength, variableDescriptionLength = PrototypeVariable.MaxDescriptionLength, actions = PrototypeBehavior.MaxActions, actionDepth = PrototypeBehavior.MaxActionDepth },
            propertyNames = new[] { "visible", "enabled", "text", "invalid", "value", "checked", "indeterminate" },
            collectionOperations = Enum.GetNames<CollectionActionOperation>(),
            collectionItemTargets = Enum.GetNames<CollectionItemTarget>(),
            runtimeDatasetSemantics = "UpdateItem/InsertItem use typed property paths and expressions in changes. RemoveItem and MoveItem address stable keys or current/captured/selected items; MoveItem accepts destinationRepeaterId, optional destinationParentKey and beforeKey. ResetDataset restores the authored fixture. A computed setDemoValue uses value=null and expression. resetControlValue removes the addressed control runtime value, restoring its binding or authored default. OpenOverlay captures the current keyed item context. Runtime changes never change the document revision.",
            collectionFields = Enum.GetNames<CollectionStateField>(),
            bindingContextSemantics = "Set property binding context on a container to a datasetValue, itemValue or collectionState SelectedItem with a Value/Object binding. itemValue.useBindingContext=true reads a relative path from the nearest declared context; a declaration with that flag refines its parent context. Component definitions start a new scope. GetPropertyBinding reports the effective context owner and source.",
            filteredCountSemantics = "datasetValue with binding.operation=Count and optional filter evaluates a Boolean item expression over the entire array, independent of collection view/search. Filter supports current item fields and literals only.",
            selectedItemSemantics = "collectionState field SelectedItem uses selectedItemBinding with a typed relative DataBinding, only for a keyed Single selection collection; absent selection returns typed null, IsPresent=false or IsNull=true.",
            collectionSelectionScopes = Enum.GetNames<CollectionSelectionScope>(),
            groupFields = Enum.GetNames<GroupStateField>(),
            eventValue = "Change or Submit only; protected controls cannot be read."
        }, availableFilters: ["section", "kind", "detail"], suggestedArguments: new { section = "summary" });
    }
}
