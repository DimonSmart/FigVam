using System.ComponentModel;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpWriteTools(IHttpContextAccessor accessor, IDocumentCommandHandler handler,
    IDocumentStateReader reader, INodeProfile profile, IDocumentCommandResultReader results, IDocumentTokenQueries tokenQueries)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private Guid DocumentId => Grant.DocumentId;
    private DocumentActor Actor => new(Grant.UserId) { Source = "MCP" };

    private McpWriteOperations Operations => new(DocumentId, Actor, handler, reader, profile, results, tokenQueries);

    private static CallToolResult Format(McpWriteOutcome outcome)
    {
        if (outcome.TokenUsages is { } usages)
        {
            var detail = McpReadTools.Result(outcome.Code, new { status = "REJECTED", code = outcome.Code,
                commandId = outcome.CommandId, revision = outcome.Revision, tokenId = usages.TokenId,
                message = outcome.Message, referenceCount = usages.Total, references = usages.Items });
            return new CallToolResult { StructuredContent = detail.StructuredContent, Content = detail.Content, IsError = true };
        }
        if (!outcome.Accepted)
        {
            var json = JsonSerializer.SerializeToElement(new { status = "REJECTED", code = outcome.Code,
                message = outcome.Message, commandId = outcome.CommandId, revision = outcome.Revision,
                property = outcome.Property, propertyPath = outcome.PropertyPath ?? outcome.Property, expected = outcome.Expected, actual = outcome.Actual },
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
            return new CallToolResult { IsError = true, StructuredContent = json, Content = [] };
        }
        var data = new Dictionary<string, object?> { ["status"] = outcome.Code, ["revision"] = outcome.Revision, ["commandId"] = outcome.CommandId };
        if (outcome.ReferenceIds is { } references)
            foreach (var reference in references) data[reference.Key] = reference.Value;
        if (outcome.NodeIds is { } nodeIds) data["nodeIds"] = nodeIds;
        if (outcome.AffectedCount is { } count) data["affectedCount"] = count;
        return McpReadTools.Result(outcome.Code, data);
    }

    [McpServerTool(Name = "set_design_intent"), Description("Replace the two optional rationale fields on an authored document, screen, node or component. Set userIntent only for an explicit user requirement; designRationale records discretionary design choices. Omitted or null fields clear that field; read existing intent before changing it. No visual properties change.")]
    public async Task<CallToolResult> SetDesignIntent(Guid targetId, string? userIntent = null, string? designRationale = null, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetDesignIntent(targetId, userIntent, designRationale, expectedRevision, commandId, ct));

    [McpServerTool(Name = "replace_document_text"), Description("Replace literal text, placeholders, alt text or node names in one atomic edit. First call search_nodes with field text or name, review replaceable matches, pass that revision. Optional nodeId limits to one node. Bound and read-only library values are skipped; no regex.")]
    public async Task<CallToolResult> ReplaceDocumentText(string query, string replacement, long expectedRevision, string field = "text",
        bool caseSensitive = false, Guid? nodeId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.ReplaceDocumentText(query, replacement, expectedRevision, field, caseSensitive, nodeId, commandId, ct));

    [McpServerTool(Name = "copy_nodes"), Description("Copy authored nodes and their descendants inside one document to a screen or container. Supply root node IDs only. Returns new root IDs in input order. Resources remain shared; internal references are remapped. Optional sourceRevision pins the copied content.")]
    public async Task<CallToolResult> CopyNodes(Guid[] nodeIds, Guid targetParentId, long expectedRevision, long? sourceRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.CopyNodes(nodeIds, targetParentId, expectedRevision, sourceRevision, commandId, ct));

    [McpServerTool(Name = "create_page"), Description("Create a page with an optional display name.")]
    public async Task<CallToolResult> CreatePage(Guid? commandId = null, Guid? pageId = null, string? name = null, CancellationToken ct = default) =>
        Format(await Operations.CreatePage(commandId, pageId, name, ct));

    [McpServerTool(Name = "rename_page"), Description("Rename an existing page.")]
    public async Task<CallToolResult> RenamePage(Guid pageId, string name, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RenamePage(pageId, name, commandId, ct));

    [McpServerTool(Name = "create_screen"), Description(AddScreenCommand.McpDescription)]
    public async Task<CallToolResult> CreateScreen(Guid pageId, double width, double height, Guid? commandId = null, Guid? screenId = null, string? name = null, CancellationToken ct = default) =>
        Format(await Operations.CreateScreen(pageId, width, height, commandId, screenId, name, ct));

    [McpServerTool(Name = "rename_screen"), Description("Rename an existing screen.")]
    public async Task<CallToolResult> RenameScreen(Guid screenId, string name, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RenameScreen(screenId, name, commandId, ct));

    [McpServerTool(Name = "create_guide"), Description("Create a shared screen guide. Axis x is vertical, y is horizontal; position is in logical UI units.")]
    public async Task<CallToolResult> CreateGuide(Guid screenId, string axis, double position, long expectedRevision, Guid? guideId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.CreateGuide(screenId, axis, position, expectedRevision, guideId, commandId, ct));

    [McpServerTool(Name = "move_guide"), Description("Move a shared guide without changing its orientation.")]
    public async Task<CallToolResult> MoveGuide(Guid screenId, Guid guideId, double position, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.MoveGuide(screenId, guideId, position, expectedRevision, commandId, ct));

    [McpServerTool(Name = "delete_guide"), Description("Delete a shared screen guide.")]
    public async Task<CallToolResult> DeleteGuide(Guid screenId, Guid guideId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteGuide(screenId, guideId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "resize_screen"), Description("Resize a screen without changing its children.")]
    public async Task<CallToolResult> ResizeScreen(Guid screenId, double width, double height, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.ResizeScreen(screenId, width, height, commandId, ct));

    [McpServerTool(Name = "duplicate_screen"), Description("Duplicate a screen and all its children at the expected revision, optionally specifying the new screen name.")]
    public async Task<CallToolResult> DuplicateScreen(Guid screenId, long expectedRevision, Guid? commandId = null, Guid? newScreenId = null, string? name = null, CancellationToken ct = default) =>
        Format(await Operations.DuplicateScreen(screenId, expectedRevision, commandId, newScreenId, name, ct));

    [McpServerTool(Name = "delete_screen"), Description("Delete a screen and its contents at the expected revision. Retained references block deletion.")]
    public async Task<CallToolResult> DeleteScreen(Guid screenId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteScreen(screenId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "create_node"), Description("Create a node atomically. name is an optional top-level argument, not a property. properties contains only node-kind properties; use get_node_schema for inputSchema. Accepts compact or canonical get_node property values. For a composite Button, create the Button first and add decorative children using its node ID as parentId; Text is the fallback when there are no children. Independently interactive children are rejected.")]
    public async Task<CallToolResult> CreateNode(Guid parentId, string kind, Dictionary<string, JsonElement>? properties = null, Guid? commandId = null, Guid? nodeId = null, string? name = null, CancellationToken ct = default) =>
        Format(await Operations.CreateNode(parentId, kind, properties, commandId, nodeId, name, ct));

    [McpServerTool(Name = "create_path"), Description(McpPathData.CreateDescription)]
    public async Task<CallToolResult> CreatePath(Guid parentId, string pathData, double? x = null, double? y = null,
        double? width = null, double? height = null, double? borderWidth = null, string? borderColor = null,
        Guid? nodeId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.CreatePath(parentId, pathData, x, y, width, height, borderWidth, borderColor, nodeId, commandId, ct));

    [McpServerTool(Name = "set_path"), Description(McpPathData.SetDescription)]
    public async Task<CallToolResult> SetPath(Guid nodeId, string pathData, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetPath(nodeId, pathData, expectedRevision, commandId, ct));

    [McpServerTool(Name = "rename_node"), Description("Set the display name of an existing node.")]
    public async Task<CallToolResult> RenameNode(Guid nodeId, string name, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RenameNode(nodeId, name, commandId, ct));

    [McpServerTool(Name = "set_node_tag"), Description("Set a node tag for search and guided scenario @alias lookup; explicit null clears it. Tags may repeat, but automatic binding requires one matching node on the current screen. Markdown aliases use lowercase letters, digits, hyphens or underscores, starting with a letter. Existing pinned IDs are not changed.")]
    public async Task<CallToolResult> SetNodeTag(Guid nodeId, string? tag, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetNodeSemanticKey(nodeId, tag, commandId, ct));

    [McpServerTool(Name = "set_node_semantic_key"), Description("Legacy alias of set_node_tag; use set_node_tag for new calls. Explicit null clears the same stored tag.")]
    public async Task<CallToolResult> SetNodeSemanticKey(Guid nodeId, string? semanticKey, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetNodeSemanticKey(nodeId, semanticKey, commandId, ct));

    [McpServerTool(Name = "set_node_properties"), Description("Atomically set only the supplied node properties. Accepts compact or canonical get_node property values, mixed in one request. Use get_node_schema for inputSchema.")]
    public async Task<CallToolResult> SetNodeProperties(Guid nodeId, Dictionary<string, JsonElement> properties, Guid? expectedParentId = null, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetNodeProperties(nodeId, properties, expectedParentId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "create_screen_variant"), Description("Create an empty explicit screen variant, or a responsive breakpoint if widthRange is supplied (inclusive minWidth, exclusive maxWidth, null means open).")]
    public async Task<CallToolResult> CreateScreenVariant(Guid screenId, Guid variantId, string name, Guid? commandId = null, CancellationToken ct = default, ViewportWidthRange? widthRange = null) =>
        Format(await Operations.CreateScreenVariant(screenId, variantId, name, commandId, ct, widthRange));

    [McpServerTool(Name = "set_screen_variant_properties"), Description("Atomically set typed property overrides for a node in a screen variant. Accepts the same property values as set_node_properties.")]
    public async Task<CallToolResult> SetScreenVariantProperties(Guid screenId, Guid variantId, Guid nodeId, Dictionary<string, JsonElement> properties, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetScreenVariantProperties(screenId, variantId, nodeId, properties, expectedRevision, commandId, ct));

    [McpServerTool(Name = "remove_screen_variant_override"), Description("Remove a property override from a screen variant to inherit its base property.")]
    public async Task<CallToolResult> RemoveScreenVariantOverride(Guid screenId, Guid variantId, Guid nodeId, string property, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RemoveScreenVariantOverride(screenId, variantId, nodeId, property, expectedRevision, commandId, ct));

    [McpServerTool(Name = "remove_node_properties"), Description("Remove explicitly stored properties at an expected revision.")]
    public async Task<CallToolResult> RemoveNodeProperties(Guid nodeId, string[] properties, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RemoveNodeProperties(nodeId, properties, expectedRevision, commandId, ct));

    [McpServerTool(Name = "move_node"), Description("Move or reorder a node. Position is a zero-based index; expectedParentId guards concurrent moves.")]
    public async Task<CallToolResult> MoveNode(Guid nodeId, Guid expectedParentId, Guid targetParentId, int position, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.MoveNode(nodeId, expectedParentId, targetParentId, position, expectedRevision, commandId, ct));

    [McpServerTool(Name = "delete_node"), Description("Delete a node and its descendants using the domain deletion rules.")]
    public async Task<CallToolResult> DeleteNode(Guid nodeId, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteNode(nodeId, commandId, ct));

    [McpServerTool(Name = "create_token"), Description("Create a design token with required independent light and dark values. Use names such as Brand/Primary or Brand.Primary with no surrounding spaces in segments. Category is a semantic constraint; required categories depend on type. Use list_token_types and get_token_schema for allowed categories and exact value formats (including aliases and typography). Accepts unchanged expressions from list_tokens.")]
    public async Task<CallToolResult> CreateToken(string name, string type, JsonElement light, JsonElement dark, string? category = null, Guid? commandId = null, Guid? tokenId = null, CancellationToken ct = default) =>
        Format(await Operations.CreateToken(name, type, light, dark, category, commandId, tokenId, ct));

    [McpServerTool(Name = "set_token_value"), Description("Set one design token value for Light or Dark without changing the other. Use list_tokens for the stored type/category and list_token_types and get_token_schema for the exact accepted value formats and constraints.")]
    public async Task<CallToolResult> SetTokenValue(Guid tokenId, string theme, JsonElement value, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetTokenValue(tokenId, theme, value, commandId, ct));

    [McpServerTool(Name = "rename_token"), Description("Rename a token without changing its ID, values or references. Use valid path segments, e.g. Brand/Primary. Optional expectedRevision prevents concurrent changes.")]
    public async Task<CallToolResult> RenameToken(Guid tokenId, string name, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RenameToken(tokenId, name, expectedRevision, commandId, ct));

    [McpServerTool(Name = "delete_token"), Description("Delete an unused token at the required expectedRevision. TOKEN_IN_USE includes a bounded list of dependencies; use get_token_usages to read all.")]
    public async Task<CallToolResult> DeleteToken(Guid tokenId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteToken(tokenId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "create_variable"), Description("Create a typed prototype variable.")]
    public async Task<CallToolResult> CreateVariable(PrototypeVariable variable, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.CreateVariable(variable, expectedRevision, commandId, ct));

    [McpServerTool(Name = "update_variable"), Description("Replace a prototype variable at an expected revision.")]
    public async Task<CallToolResult> UpdateVariable(PrototypeVariable variable, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.UpdateVariable(variable, expectedRevision, commandId, ct));

    [McpServerTool(Name = "delete_variable"), Description("Delete an unused prototype variable.")]
    public async Task<CallToolResult> DeleteVariable(Guid variableId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteVariable(variableId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "set_property_binding"), Description("Set a property binding with dsl (param, dataset, item; optional typed match cases and else) or an existing typed expression. Example: param.Value { \"Q\": @asset:<guid>, else: none }. Use exactly one input. Read get_property_binding for current DSL.")]
    public async Task<CallToolResult> SetPropertyBinding(Guid nodeId, string property, long expectedRevision, BehaviorExpression? expression = null, string? dsl = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetPropertyBinding(nodeId, property, expression, expectedRevision, commandId, ct, dsl));

    [McpServerTool(Name = "remove_property_binding"), Description("Remove a property binding, including component, dataset or current-item bindings.")]
    public async Task<CallToolResult> RemovePropertyBinding(Guid nodeId, string property, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RemovePropertyBinding(nodeId, property, expectedRevision, commandId, ct));

    [McpServerTool(Name = "create_scenario"), Description("Create an interactive scenario with profile-supported Preview events and actions. Use get_scenario_capabilities to discover events, public Interaction Points and actions. To assign a reaction, use the instance nodeId and interactionPointId with the point's event.")]
    public async Task<CallToolResult> CreateScenario(Guid screenId, Guid nodeId, string @event, PreviewAction[] actions, long? expectedRevision = null, Guid? commandId = null, Guid? scenarioId = null, CancellationToken ct = default, Guid? interactionPointId = null) =>
        Format(await Operations.CreateScenario(screenId, nodeId, @event, actions, expectedRevision, commandId, scenarioId, ct, interactionPointId));

    [McpServerTool(Name = "update_scenario"), Description("Replace a scenario at the expected revision.")]
    public async Task<CallToolResult> UpdateScenario(Guid scenarioId, Guid screenId, Guid nodeId, string @event, PreviewAction[] actions, long expectedRevision, Guid? commandId = null, CancellationToken ct = default, Guid? interactionPointId = null) =>
        Format(await Operations.UpdateScenario(scenarioId, screenId, nodeId, @event, actions, expectedRevision, commandId, ct, interactionPointId));

    [McpServerTool(Name = "delete_scenario"), Description("Delete a scenario at the expected revision.")]
    public async Task<CallToolResult> DeleteScenario(Guid scenarioId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteScenario(scenarioId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "create_guided_scenario"), Description("Create a demonstration scenario from Markdown and stable target bindings in one revision. Separate from prototype event handlers. See get_guided_scenario_schema for syntax and validate_guided_scenario for a read-only check.")]
    public async Task<CallToolResult> CreateGuidedScenario(string markdown, Guid startScreenId, long expectedRevision,
        IReadOnlyDictionary<string, GuidedTargetBinding>? bindings = null, Guid? scenarioId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.WriteGuidedScenario(markdown, startScreenId, expectedRevision, bindings, scenarioId, true, commandId, ct));

    [McpServerTool(Name = "update_guided_scenario"), Description("Replace the Markdown of a saved demonstration while preserving its ID. Omitted bindings keep the previous stable target IDs; an explicit object replaces them. Validate a draft with validate_guided_scenario before saving.")]
    public async Task<CallToolResult> UpdateGuidedScenario(Guid scenarioId, string markdown, Guid startScreenId, long expectedRevision,
        IReadOnlyDictionary<string, GuidedTargetBinding>? bindings = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.WriteGuidedScenario(markdown, startScreenId, expectedRevision, bindings, scenarioId, false, commandId, ct));

    [McpServerTool(Name = "delete_guided_scenario"), Description("Delete a saved demonstration scenario at the expected revision; prototype event handlers are unaffected.")]
    public async Task<CallToolResult> DeleteGuidedScenario(Guid scenarioId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteGuidedScenario(scenarioId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "set_document_cover"), Description("Set or replace the document cover using an existing image assetId in this document. Use list_assets to find eligible uploaded images and the current coverAssetId. Pass explicit null to clear the cover without deleting the image. Requires expectedRevision; use commandId for safe retries.")]
    public async Task<CallToolResult> SetDocumentCover(Guid? assetId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetDocumentCover(assetId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "save_version"), Description("Save a named immutable version of the document.")]
    public async Task<CallToolResult> SaveVersion(string name, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SaveVersion(name, commandId, ct));

    [McpServerTool(Name = "create_component_instance"), Description("Create an instance of an existing component at a child position.")]
    public async Task<CallToolResult> CreateComponentInstance(Guid componentId, Guid parentId, int position, Guid? nodeId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.CreateComponentInstance(componentId, parentId, position, nodeId, commandId, ct));

    [McpServerTool(Name = "set_instance_parameter"), Description("Set a typed ComponentValue override on an instance.")]
    public async Task<CallToolResult> SetInstanceParameter(Guid nodeId, Guid parameterId, ComponentValue value, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetInstanceParameter(nodeId, parameterId, value, commandId, ct));

    [McpServerTool(Name = "reset_instance_parameter"), Description("Remove an explicit instance parameter override.")]
    public async Task<CallToolResult> ResetInstanceParameter(Guid nodeId, Guid parameterId, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.ResetInstanceParameter(nodeId, parameterId, commandId, ct));

    [McpServerTool(Name = "set_instance_variant"), Description("Set the instance variant; explicit null clears the selection.")]
    public async Task<CallToolResult> SetInstanceVariant(Guid nodeId, Guid? variantId, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetInstanceVariant(nodeId, variantId, commandId, ct));

    [McpServerTool(Name = "set_component_slot_content"), Description("Assign existing content nodes to a component slot; empty array clears it.")]
    public async Task<CallToolResult> SetComponentSlotContent(Guid nodeId, Guid slotId, Guid[] contentNodeIds, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetComponentSlotContent(nodeId, slotId, contentNodeIds, commandId, ct));

    [McpServerTool(Name = "detach_component_instance"), Description("Materialize a component instance using the current effective appearance.")]
    public async Task<CallToolResult> DetachComponentInstance(Guid nodeId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DetachComponentInstance(nodeId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "create_dataset"), Description("Create a dataset from a saved JSON fixture string; no remote connector.")]
    public async Task<CallToolResult> CreateDataset(string name, string fixtureJson, Guid? datasetId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.CreateDataset(name, fixtureJson, datasetId, commandId, ct));

    [McpServerTool(Name = "replace_dataset_fixture"), Description("Replace a dataset's local JSON fixture.")]
    public async Task<CallToolResult> ReplaceDatasetFixture(Guid datasetId, string fixtureJson, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.ReplaceDatasetFixture(datasetId, fixtureJson, expectedRevision, commandId, ct));

    [McpServerTool(Name = "rename_dataset"), Description("Rename a dataset without changing its ID, fixture or references at the expected revision.")]
    public async Task<CallToolResult> RenameDataset(Guid datasetId, string name, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.RenameDataset(datasetId, name, expectedRevision, commandId, ct));

    [McpServerTool(Name = "delete_dataset"), Description("Delete an unused dataset at the expected revision.")]
    public async Task<CallToolResult> DeleteDataset(Guid datasetId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.DeleteDataset(datasetId, expectedRevision, commandId, ct));

    [McpServerTool(Name = "create_dataset_from_csv"), Description("Import a local CSV fixture using the existing CSV importer.")]
    public async Task<CallToolResult> CreateDatasetFromCsv(string name, string csv, Guid? datasetId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.CreateDatasetFromCsv(name, csv, datasetId, commandId, ct));

    [McpServerTool(Name = "replace_dataset_fixture_from_csv"), Description("Replace a saved fixture using the existing CSV importer.")]
    public async Task<CallToolResult> ReplaceDatasetFixtureFromCsv(Guid datasetId, string csv, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.ReplaceDatasetFixtureFromCsv(datasetId, csv, expectedRevision, commandId, ct));

    [McpServerTool(Name = "set_repeater"), Description("Set the complete NodeRepeater configuration; explicit null removes it. Discover compatible item binding types via get_node_schema fields=dataBindings.")]
    public async Task<CallToolResult> SetRepeater(Guid nodeId, NodeRepeater? repeater, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Format(await Operations.SetRepeater(nodeId, repeater, expectedRevision, commandId, ct));
}
