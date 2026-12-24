using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using FigVam.Application.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpDataReadTools(IHttpContextAccessor accessor, IDocumentDatasetQueries datasets,
    IDocumentRepeaterQueries repeaters, IDocumentComponentQueries components, IScenarioCapabilitiesQuery capabilities,
    IDocumentStateReader reader, IDocumentAuthorization authorization, INodeProfile profile)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId);

    [McpServerTool(Name = "list_icons", ReadOnly = true), Description("Search and page through the exact installed Lucide icon names accepted by the editor and MCP.")]
    public CallToolResult ListIcons(string? search = null, int offset = 0, int limit = 50)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        if (search?.Length > 100)
            return McpReadTools.Result("INVALID_QUERY", null);
        if (profile is not VisualNodeProfile { IconNames: { } names })
            return McpReadTools.Result("ICON_CATALOG_UNAVAILABLE", null);
        var matches = names.Where(n => search is null || n.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).ToArray();
        return McpReadTools.Result("OK", new { offset, limit, total = matches.Length, items = matches.Skip(offset).Take(limit).ToArray() });
    }

    [McpServerTool(Name = "get_scenario_capabilities", ReadOnly = true), Description("Read contextually valid Preview events and actions for candidate targets at a revision. Prefix uses the same PreviewAction contract as create_scenario.")]
    public async Task<CallToolResult> GetScenarioCapabilities(long revision, Guid nodeId,
        Guid? targetId = null, Guid? screenId = null, Guid? variantId = null, Guid? datasetId = null,
        Guid? demoNodeId = null, string? demoValue = null, Guid? sourceScreenId = null,
        PreviewAction[]? prefix = null, CancellationToken ct = default)
    {
        var result = await capabilities.ReadAsync(Grant.DocumentId, revision, nodeId, targetId, screenId,
            variantId, datasetId, demoNodeId, demoValue, Actor, ct, sourceScreenId, prefix);
        return McpReadTools.Result(result.Code, result.Response);
    }

    [McpServerTool(Name = "list_datasets", ReadOnly = true), Description("List saved dataset metadata, without fixtures or remote fetch.")]
    public async Task<CallToolResult> ListDatasets(long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        var result = await datasets.ListAsync(Grant.DocumentId, revision, offset, limit, Actor, ct);
        return McpReadTools.Result(result.Code, result.Response);
    }

    [McpServerTool(Name = "get_dataset", ReadOnly = true), Description("Read saved dataset metadata at a revision.")]
    public async Task<CallToolResult> GetDataset(Guid datasetId, long? revision = null, CancellationToken ct = default)
    {
        var result = await datasets.ReadAsync(Grant.DocumentId, datasetId, revision, Actor, ct);
        return McpReadTools.Result(result.Code, result.Response);
    }

    [McpServerTool(Name = "get_dataset_usages", ReadOnly = true), Description("List authored dataset dependencies and saved fixture binding diagnostics at a revision.")]
    public async Task<CallToolResult> GetDatasetUsages(Guid datasetId, long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        var result = await datasets.UsagesAsync(Grant.DocumentId, datasetId, revision, offset, limit, Actor, ct);
        return McpReadTools.Result(result.Code, result.Response);
    }

    [McpServerTool(Name = "get_dataset_fixture", ReadOnly = true), Description("Read saved fixture data. Small fixtures return fixtureJson; large objects list child paths, arrays page rows (default 20). Use JSON pointer path, offset, limit and fields to select rows/fields; full=true returns the complete original fixtureJson. No remote fetch.")]
    public async Task<CallToolResult> GetDatasetFixture(Guid datasetId, long? revision = null, string? path = null,
        int offset = 0, int? limit = null, string[]? fields = null, bool full = false, CancellationToken ct = default)
    {
        var result = await datasets.ReadFixtureAsync(Grant.DocumentId, datasetId, revision, Actor, ct);
        return result.Response is { } fixture ? McpDatasetFixtureProjection.Read(fixture, path, offset, limit, fields, full)
            : McpReadTools.Result(result.Code, null);
    }

    [McpServerTool(Name = "get_repeater", ReadOnly = true), Description("Read the saved NodeRepeater configuration; null means the node has no repeater.")]
    public async Task<CallToolResult> GetRepeater(Guid nodeId, long? revision = null, CancellationToken ct = default)
    {
        if (!await authorization.CanReadAsync(Actor, Grant.DocumentId, ct))
            return McpReadTools.Result("FORBIDDEN", null);
        if (nodeId == Guid.Empty || revision < 0)
            return McpReadTools.Result("INVALID_QUERY", null);
        var read = await reader.ReadAsync(Grant.DocumentId, revision, ct);
        if (read.State is not { } state) return McpReadTools.Result(read.Code, null);
        var node = state.Document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return McpReadTools.Result("NODE_NOT_FOUND", null);
        // Keep explicit null even when the general response serializer omits null fields.
        return McpReadTools.Result("OK", new { documentId = Grant.DocumentId, state.Revision, nodeId,
            repeater = JsonSerializer.SerializeToElement(node.Repeater, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { Converters = { new JsonStringEnumConverter() } }) });
    }

    [McpServerTool(Name = "evaluate_repeater", ReadOnly = true), Description("Evaluate a saved repeater at a revision with paginated item values, template nodes, empty view and diagnostics.")]
    public async Task<CallToolResult> EvaluateRepeater(Guid nodeId, long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        var result = await repeaters.EvaluateAsync(Grant.DocumentId, nodeId, revision, offset, limit, Actor, ct);
        return McpReadTools.Result(result.Code, result.Response);
    }

    [McpServerTool(Name = "get_component_usages", ReadOnly = true), Description("List component instance usages at a revision (legacy default). Set mode to summary for counts, direct for all authored references, or impact for indirect usages; parameter:<uuid>, variant:<uuid>, slot:<uuid> and role:<uuid> filter direct references by public contract member.")]
    public async Task<CallToolResult> GetComponentUsages(Guid componentId, long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default, string? mode = null)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalidPage) return invalidPage;
        if (mode is null)
        {
            var legacy = await components.UsagesAsync(Grant.DocumentId, componentId, revision, offset, limit, Actor, ct);
            return McpReadTools.Result(legacy.Code, legacy.Response);
        }
        var result = await components.ReferencesAsync(Grant.DocumentId, componentId, revision, mode, offset, limit, Actor, ct);
        return McpReadTools.Result(result.Code, result.Response, requestedLimit: limit, availableFilters: ["mode", "offset", "limit"], suggestedArguments: new { mode = "summary" });
    }

    [McpServerTool(Name = "validate_component_lifecycle", ReadOnly = true), Description("Validate a replacement, deletion or mass detachment at an exact revision without changing the document. Use the same edit arguments as edit_component_contract.")]
    public async Task<CallToolResult> ValidateComponentLifecycle(Guid componentId, long revision, ComponentContractEdit edit, CancellationToken ct = default)
    {
        var result = await components.ValidateLifecycleAsync(Grant.DocumentId, componentId, revision, edit, Actor, ct);
        return McpReadTools.Result(result.Code, result.Response);
    }

    [McpServerTool(Name = "get_component_instance", ReadOnly = true), Description("Read component identity, explicit overrides, effective parameter values and sources, slots and structural position at a revision. Set includeDetails=false for identity and counts.")]
    public async Task<CallToolResult> GetComponentInstance(Guid nodeId, long? revision = null, CancellationToken ct = default, bool includeDetails = true)
    {
        var result = await components.InstanceAsync(Grant.DocumentId, nodeId, revision, Actor, ct);
        if (result.Response is not { } inspection) return McpReadTools.Result(result.Code, null);
        var instance = inspection.Instance;
        var definition = inspection.Component;
        if (!includeDetails) return McpReadTools.Result("OK", new { inspection.DocumentId, inspection.Revision, nodeId,
            componentId = instance.DefinitionId, instance.VariantId, inspection.ParentId, inspection.Name,
            parameterCount = definition.Parameters.Count, slotCount = definition.Slots.Count });
        var effective = inspection.EffectiveParameters;
        return McpReadTools.Result("OK", new { inspection.DocumentId, inspection.Revision, nodeId,
            componentId = instance.DefinitionId,
            variantId = JsonSerializer.SerializeToElement(instance.VariantId),
            instance.ParameterOverrides, effectiveParameters = effective, instance.SlotContent,
            parameterBindingDiscovery = new { tool = "get_property_binding", nodeId, revision = inspection.Revision, setTool = "set_property_binding", propertyFormat = "parameter:<parameterId>",
                supportedParameters = definition.Parameters.Where(parameter => ComponentParameterDataBindings.ScalarType(parameter.Type) is not null || parameter.Type == ComponentParameterType.Asset)
                    .ToDictionary(parameter => ComponentParameterDataBindings.Key(parameter.Id)) },
            slots = definition.Slots, inspection.ParentId, inspection.Position,
            inspection.Name }, availableFilters: ["includeDetails"], suggestedArguments: new { includeDetails = false });
    }
}
