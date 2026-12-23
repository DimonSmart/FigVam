using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Server.Mcp;

internal sealed record McpWriteOutcome(string Code, Guid CommandId, long? Revision = null,
    string? Message = null, string? Property = null, string? Expected = null, string? Actual = null,
    IReadOnlyDictionary<string, Guid>? ReferenceIds = null, TokenUsagesResponse? TokenUsages = null, string? PropertyPath = null)
{
    public bool Accepted => Code == "ACCEPTED";
}

/// <summary>Shared argument normalization and command invocation for standalone MCP and batch binding.
/// No MCP SDK response is constructed here.</summary>
internal sealed class McpWriteOperations(Guid DocumentId, DocumentActor Actor, IDocumentCommandHandler handler,
    IDocumentStateReader reader, INodeProfile profile, IDocumentCommandResultReader? results, IDocumentTokenQueries tokenQueries)
{
    private static McpWriteOutcome Error(string code, string message, Guid commandId, long? revision = null,
        string? property = null, string? expected = null, string? actual = null)
        => new(code, commandId, revision, message, property, expected, actual);

    private static McpWriteOutcome Result(CommandResult result, string? affected = null)
    {
        if (!result.Accepted)
        {
            var message = result.Explanation ?? "The command was rejected.";
            if (result.PropertyPath is { } path) message = $"Property '{path}': {message}";
            return Error(result.Code, message, result.CommandId, result.Revision,
                result.PropertyPath ?? result.Property, result.Expected, result.Actual) with { PropertyPath = result.PropertyPath ?? result.Property };
        }
        var references = new Dictionary<string, Guid>();
        if (result.PageId is { } page) references["pageId"] = page;
        if (result.ScreenId is { } screen) references["screenId"] = screen;
        if (result.NodeId is { } node) references["nodeId"] = node;
        if (result.VersionId is { } version) references["versionId"] = version;
        if (affected is not null && result.AffectedIds is { Count: > 0 }) references[affected] = result.AffectedIds[0];
        return new(result.Code, result.CommandId, result.Revision, ReferenceIds: references);
    }

    private async Task<McpWriteOutcome> Run(Guid? commandId, Func<Guid, Task<CommandResult>> action, string? affected = null,
        Func<CommandResult, Task<McpWriteOutcome>>? format = null)
    {
        var id = commandId ?? Guid.NewGuid();
        try
        {
            if (commandId is not null && results is not null && await results.ReadResultAsync(DocumentId, id, Actor) is { } original)
                return format is null ? Result(original, affected) : await format(original);
            var result = await action(id);
            return format is null ? Result(result, affected) : await format(result);
        }
        catch (McpContractException e) { return Error(e.Code, e.Message, id, property: e.Property, expected: e.Expected, actual: e.Actual) with { PropertyPath = e.Property }; }
    }

    private async Task<DocumentState> State(CancellationToken ct)
    {
        var result = await reader.ReadAsync(DocumentId, null, ct);
        return result.State ?? throw new McpContractException(result.Code, "Document unavailable.");
    }

    private INodeProfile Profile(DocumentState state)
    {
        if (PortableUiProfileResolver.Resolve(state.Document.Profile, profile, out var selected) is { } error)
            throw new McpContractException(error.Code, error.Message);
        return selected!;
    }

    public Task<McpWriteOutcome> CreatePage(Guid? commandId = null, Guid? pageId = null, string? name = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new AddPageCommand(DocumentId, id, pageId ?? Guid.NewGuid(), name), Actor, ct));

    public Task<McpWriteOutcome> RenamePage(Guid pageId, string name, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RenamePageCommand(DocumentId, id, pageId, name), Actor, ct));

    public Task<McpWriteOutcome> CreateScreen(Guid pageId, double width, double height, Guid? commandId = null, Guid? screenId = null, string? name = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new AddScreenCommand(DocumentId, id, pageId, screenId ?? Guid.NewGuid(), new(width, height), name), Actor, ct));

    public Task<McpWriteOutcome> RenameScreen(Guid screenId, string name, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RenameScreenCommand(DocumentId, id, screenId, name), Actor, ct));

    public Task<McpWriteOutcome> CreateGuide(Guid screenId, string axis, double position, long expectedRevision, Guid? guideId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new EditScreenGuidesCommand(DocumentId, id, screenId, expectedRevision, "create", [new(guideId ?? Guid.NewGuid(), axis, position)]), Actor, ct), "guideId");

    public Task<McpWriteOutcome> MoveGuide(Guid screenId, Guid guideId, double position, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new EditScreenGuidesCommand(DocumentId, id, screenId, expectedRevision, "move", [new(guideId, "x", position)]), Actor, ct));

    public Task<McpWriteOutcome> DeleteGuide(Guid screenId, Guid guideId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new EditScreenGuidesCommand(DocumentId, id, screenId, expectedRevision, "delete", [new(guideId, "x", 0)]), Actor, ct));

    public Task<McpWriteOutcome> WriteGuidedScenario(string markdown, Guid startScreenId, long expectedRevision,
        IReadOnlyDictionary<string, GuidedTargetBinding>? bindings, Guid? scenarioId, bool create,
        Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, async id =>
        {
            var state = await State(ct);
            if (state.Revision != expectedRevision)
                throw new McpContractException("REVISION_CONFLICT", "The document changed; read its latest revision before editing the guided scenario.");
            var guideId = scenarioId ?? Guid.NewGuid();
            var existing = state.Document.Guides.FirstOrDefault(g => g.Id == guideId);
            if ((existing is not null) == create)
                throw new McpContractException(create ? "DUPLICATE_ID" : "GUIDE_NOT_FOUND",
                    create ? "A guided scenario with this ID already exists." : "The guided scenario does not exist.");
            // Omitted bindings on an update preserve the previous stable IDs.
            // Passing an empty object explicitly opts into tag discovery again.
            var sourceBindings = bindings;
            if (sourceBindings is null && existing is not null &&
                existing.Definition.TryGetProperty("markdown", out var previousMarkdown))
                sourceBindings = previousMarkdown.GetProperty("bindings").EnumerateObject().ToDictionary(
                    b => b.Name, b => new GuidedTargetBinding(b.Value.GetProperty("screenId").GetGuid(),
                        b.Value.TryGetProperty("nodeId", out var node) ? node.GetGuid() : null));
            DocumentGuide compiled;
            try { compiled = GuidedMarkdownCompiler.Compile(state.Document, guideId, startScreenId, markdown, sourceBindings); }
            catch (GuidedMarkdownException error) { throw new McpContractException("INVALID_GUIDED_MARKDOWN", error.Message); }
            return await handler.HandleAsync(new EditGuidesCommand(DocumentId, id, expectedRevision, [new(guideId, compiled.Definition)]), Actor, ct);
        }, "scenarioId");

    public Task<McpWriteOutcome> DeleteGuidedScenario(Guid scenarioId, long expectedRevision, Guid? commandId = null,
        CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new EditGuidesCommand(DocumentId, id, expectedRevision, [new(scenarioId, null)]), Actor, ct), "scenarioId");

    public Task<McpWriteOutcome> ResizeScreen(Guid screenId, double width, double height, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new ResizeScreenCommand(DocumentId, id, screenId, new(width, height)), Actor, ct));

    public Task<McpWriteOutcome> DuplicateScreen(Guid screenId, long expectedRevision, Guid? commandId = null, Guid? newScreenId = null, string? name = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DuplicateScreenCommand(DocumentId, id, screenId, newScreenId ?? Guid.NewGuid(), expectedRevision, name), Actor, ct));

    public Task<McpWriteOutcome> DeleteScreen(Guid screenId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DeleteScreenCommand(DocumentId, id, screenId, expectedRevision), Actor, ct));

    public Task<McpWriteOutcome> CreateNode(Guid parentId, string kind, Dictionary<string, JsonElement>? properties = null, Guid? commandId = null, Guid? nodeId = null, string? name = null, CancellationToken ct = default) =>
        Run(commandId, async id =>
        {
            var state = await State(ct);
            var values = McpPropertyAdapter.ConvertProperties(Profile(state), kind, properties ?? new());
            return await handler.HandleAsync(new AddNodeCommand(DocumentId, id, parentId, nodeId ?? Guid.NewGuid(), kind, values, name), Actor, ct);
        });

    public Task<McpWriteOutcome> RenameNode(Guid nodeId, string name, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new SetNodeNameCommand(DocumentId, id, nodeId, name), Actor, ct));

    public Task<McpWriteOutcome> SetNodeProperties(Guid nodeId, Dictionary<string, JsonElement> properties, Guid? expectedParentId = null, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, async id =>
        {
            var state = await State(ct);
            var node = state.Document.Nodes.FirstOrDefault(n => n.Id == nodeId) ??
                throw new McpContractException("NODE_NOT_FOUND", "Node not found.");
            var values = McpPropertyAdapter.ConvertProperties(Profile(state), node.Kind, properties);
            return await handler.HandleAsync(new SetNodePropertiesCommand(DocumentId, id, nodeId, values, expectedParentId, expectedRevision), Actor, ct);
        });

    public Task<McpWriteOutcome> CreateScreenVariant(Guid screenId, Guid variantId, string name, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new AddScreenVariantCommand(DocumentId, id, screenId, variantId, name), Actor, ct),
            format: result =>
            {
                var outcome = Result(result);
                if (result.Accepted && result.AffectedIds is { Count: > 1 } ids)
                    outcome = outcome with { ReferenceIds = new Dictionary<string, Guid> { ["screenId"] = ids[0], ["variantId"] = ids[1] } };
                return Task.FromResult(outcome);
            });

    public Task<McpWriteOutcome> SetScreenVariantProperties(Guid screenId, Guid variantId, Guid nodeId, Dictionary<string, JsonElement> properties, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, async id =>
        {
            var state = await State(ct);
            var node = state.Document.Nodes.FirstOrDefault(n => n.Id == nodeId) ??
                throw new McpContractException("NODE_NOT_FOUND", "Node not found.");
            var values = McpPropertyAdapter.ConvertProperties(Profile(state), node.Kind, properties);
            return await handler.HandleAsync(new SetScreenVariantPropertiesCommand(DocumentId, id, screenId, variantId, nodeId, values, expectedRevision), Actor, ct);
        });

    public Task<McpWriteOutcome> RemoveScreenVariantOverride(Guid screenId, Guid variantId, Guid nodeId, string property, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RemoveScreenVariantOverrideCommand(DocumentId, id, screenId, variantId, nodeId, property, expectedRevision), Actor, ct));

    public Task<McpWriteOutcome> RemoveNodeProperties(Guid nodeId, string[] properties, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RemoveNodePropertiesCommand(DocumentId, id, nodeId, properties, expectedRevision), Actor, ct));

    public Task<McpWriteOutcome> MoveNode(Guid nodeId, Guid expectedParentId, Guid targetParentId, int position, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new MoveNodeCommand(DocumentId, id, nodeId, expectedParentId, targetParentId, position, expectedRevision), Actor, ct));

    public Task<McpWriteOutcome> DeleteNode(Guid nodeId, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DeleteNodeCommand(DocumentId, id, nodeId), Actor, ct));

    private static T EnumName<T>(string name, string property) where T : struct, Enum =>
        Enum.GetNames<T>().Contains(name, StringComparer.Ordinal) ? Enum.Parse<T>(name) :
            throw new McpContractException("INVALID_ENUM", "Expected one of: " + string.Join(", ", Enum.GetNames<T>()),
                property, string.Join(", ", Enum.GetNames<T>()), "Unsupported enum value");

    public Task<McpWriteOutcome> CreateToken(string name, string type, JsonElement light, JsonElement dark, string? category = null, Guid? commandId = null, Guid? tokenId = null, CancellationToken ct = default) =>
        Run(commandId, id =>
        {
            var tokenType = EnumName<TokenType>(type, "type");
            var tokenCategory = category is null ? (TokenCategory?)null : EnumName<TokenCategory>(category, "category");
            // Preserve the historical compact Spacing shortcut. A canonical expression
            // copied from a legacy Spacing token must instead retain its original type.
            if (tokenType == TokenType.Spacing && tokenCategory is null &&
                !McpPropertyAdapter.IsCanonicalTokenExpression(light) &&
                !McpPropertyAdapter.IsCanonicalTokenExpression(dark))
            {
                tokenType = TokenType.Dimension;
                tokenCategory = TokenCategory.Spacing;
            }
            var values = new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = McpPropertyAdapter.Token(tokenType, light, "light"),
                [TokenTheme.Dark] = McpPropertyAdapter.Token(tokenType, dark, "dark")
            };
            return handler.HandleAsync(new AddTokenCommand(DocumentId, id, new(tokenId ?? Guid.NewGuid(), name, tokenType, values, tokenCategory)), Actor, ct);
        }, "tokenId");

    public Task<McpWriteOutcome> SetTokenValue(Guid tokenId, string theme, JsonElement value, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, async id =>
        {
            var state = await State(ct);
            var token = state.Document.Tokens.FirstOrDefault(t => t.Id == tokenId) ??
                throw new McpContractException("TOKEN_NOT_FOUND", "Token not found.");
            return await handler.HandleAsync(new SetTokenValueCommand(DocumentId, id, tokenId, EnumName<TokenTheme>(theme, "theme"),
                McpPropertyAdapter.Token(token.Type, value)), Actor, ct);
        }, "tokenId");

    public Task<McpWriteOutcome> RenameToken(Guid tokenId, string name, long? expectedRevision = null, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RenameTokenCommand(DocumentId, id, tokenId, name, expectedRevision), Actor, ct), "tokenId");

    public Task<McpWriteOutcome> DeleteToken(Guid tokenId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DeleteTokenCommand(DocumentId, id, tokenId, expectedRevision), Actor, ct), "tokenId",
            async result =>
            {
                if (result.Code != "TOKEN_IN_USE" || result.Revision is not { } revision) return Result(result, "tokenId");
                var usages = await tokenQueries.UsagesAsync(DocumentId, tokenId, revision, 0, 20, Actor, ct);
                if (usages.Response is not { } response) return Result(result, "tokenId");
                return new McpWriteOutcome(result.Code, result.CommandId, revision, result.Explanation, TokenUsages: response);
            });

    public Task<McpWriteOutcome> CreateVariable(PrototypeVariable variable, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new CreateVariableCommand(DocumentId, id, variable, expectedRevision), Actor, ct), "variableId");

    public Task<McpWriteOutcome> UpdateVariable(PrototypeVariable variable, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new UpdateVariableCommand(DocumentId, id, variable, expectedRevision), Actor, ct), "variableId");

    public Task<McpWriteOutcome> DeleteVariable(Guid variableId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DeleteVariableCommand(DocumentId, id, variableId, expectedRevision), Actor, ct), "variableId");

    public Task<McpWriteOutcome> SetPropertyBinding(Guid nodeId, string property, BehaviorExpression expression, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new SetPropertyBindingCommand(DocumentId, id, nodeId, property, expression, expectedRevision), Actor, ct), "nodeId");

    public Task<McpWriteOutcome> RemovePropertyBinding(Guid nodeId, string property, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RemovePropertyBindingCommand(DocumentId, id, nodeId, property, expectedRevision), Actor, ct), "nodeId");

    private static PreviewScenario Scenario(Guid id, Guid screenId, Guid nodeId, string @event, PreviewAction[] actions, Guid? interactionPointId)
        => new(id, screenId, nodeId, EnumName<PreviewEvent>(@event, "event"), actions) { InteractionPointId = interactionPointId };

    public Task<McpWriteOutcome> CreateScenario(Guid screenId, Guid nodeId, string @event, PreviewAction[] actions, long? expectedRevision = null, Guid? commandId = null, Guid? scenarioId = null, CancellationToken ct = default, Guid? interactionPointId = null) =>
        Run(commandId, id => handler.HandleAsync(new CreateScenarioCommand(DocumentId, id, Scenario(scenarioId ?? Guid.NewGuid(), screenId, nodeId, @event, actions, interactionPointId), expectedRevision), Actor, ct), "scenarioId");

    public Task<McpWriteOutcome> UpdateScenario(Guid scenarioId, Guid screenId, Guid nodeId, string @event, PreviewAction[] actions, long expectedRevision, Guid? commandId = null, CancellationToken ct = default, Guid? interactionPointId = null) =>
        Run(commandId, id => handler.HandleAsync(new UpdateScenarioCommand(DocumentId, id, Scenario(scenarioId, screenId, nodeId, @event, actions, interactionPointId), expectedRevision), Actor, ct), "scenarioId");

    public Task<McpWriteOutcome> DeleteScenario(Guid scenarioId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DeleteScenarioCommand(DocumentId, id, scenarioId, expectedRevision), Actor, ct), "scenarioId");

    public Task<McpWriteOutcome> SaveVersion(string name, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new SaveDocumentCommand(DocumentId, id, name), Actor, ct));

    public Task<McpWriteOutcome> CreateComponentInstance(Guid componentId, Guid parentId, int position, Guid? nodeId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new InsertComponentInstanceCommand(DocumentId, id, nodeId ?? Guid.NewGuid(), componentId, parentId, position), Actor, ct));

    public Task<McpWriteOutcome> SetInstanceParameter(Guid nodeId, Guid parameterId, ComponentValue value, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new SetComponentParameterOverrideCommand(DocumentId, id, nodeId, parameterId, value), Actor, ct));

    public Task<McpWriteOutcome> ResetInstanceParameter(Guid nodeId, Guid parameterId, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RemoveComponentParameterOverrideCommand(DocumentId, id, nodeId, parameterId), Actor, ct));

    public Task<McpWriteOutcome> SetInstanceVariant(Guid nodeId, Guid? variantId, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new SetComponentInstanceVariantCommand(DocumentId, id, nodeId, variantId), Actor, ct));

    public Task<McpWriteOutcome> SetComponentSlotContent(Guid nodeId, Guid slotId, Guid[] contentNodeIds, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new SetComponentSlotContentCommand(DocumentId, id, nodeId, slotId, contentNodeIds), Actor, ct));

    public Task<McpWriteOutcome> DetachComponentInstance(Guid nodeId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DetachComponentInstanceCommand(DocumentId, id, nodeId, expectedRevision), Actor, ct));

    public Task<McpWriteOutcome> CreateDataset(string name, string fixtureJson, Guid? datasetId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new AddDatasetCommand(DocumentId, id, datasetId ?? Guid.NewGuid(), name, fixtureJson), Actor, ct), "datasetId");

    public Task<McpWriteOutcome> ReplaceDatasetFixture(Guid datasetId, string fixtureJson, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new ReplaceDatasetFixtureCommand(DocumentId, id, datasetId, expectedRevision, fixtureJson), Actor, ct), "datasetId");

    public Task<McpWriteOutcome> RenameDataset(Guid datasetId, string name, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new RenameDatasetCommand(DocumentId, id, datasetId, expectedRevision, name), Actor, ct), "datasetId");

    public Task<McpWriteOutcome> DeleteDataset(Guid datasetId, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new DeleteDatasetCommand(DocumentId, id, datasetId, expectedRevision), Actor, ct), "datasetId");

    public Task<McpWriteOutcome> CreateDatasetFromCsv(string name, string csv, Guid? datasetId = null, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new AddCsvDatasetCommand(DocumentId, id, datasetId ?? Guid.NewGuid(), name, csv), Actor, ct), "datasetId");

    public Task<McpWriteOutcome> ReplaceDatasetFixtureFromCsv(Guid datasetId, string csv, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new ReplaceDatasetFixtureFromCsvCommand(DocumentId, id, datasetId, expectedRevision, csv), Actor, ct), "datasetId");

    public Task<McpWriteOutcome> SetRepeater(Guid nodeId, NodeRepeater? repeater, long expectedRevision, Guid? commandId = null, CancellationToken ct = default) =>
        Run(commandId, id => handler.HandleAsync(new SetNodeRepeaterCommand(DocumentId, id, nodeId, expectedRevision, repeater), Actor, ct));
}
