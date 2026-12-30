using System.ComponentModel;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpGuidedScenarioTools(IHttpContextAccessor accessor, IDocumentStateReader reader,
    IDocumentAuthorization authorization, PreviewSessionStore sessions)
{
    private McpDocumentGrant Grant => (McpDocumentGrant)accessor.HttpContext!.Items[McpServiceRegistration.GrantKey]!;
    private DocumentActor Actor => new(Grant.UserId);

    [McpServerTool(Name = "get_guided_scenario_schema", ReadOnly = true), Description("Discover the guided demonstration Markdown syntax, semanticKey tags, limits and locator bindings. Use validate_guided_scenario to check a draft without saving.")]
    public CallToolResult GetGuidedScenarioSchema() =>
        McpReadTools.Result("OK", new
        {
            markdown = "A single # scenario title followed by ## step headings and optional prose. Each step may contain one fenced figvam block.",
            commands = new
            {
                banner = "banner 2s",
                highlight = "highlight @element 1s",
                click = "click @button-toggle-or-component",
                fill = "fill @text-input \"Demo text\"",
                requireScreen = "require screen @screen",
                expectScreen = "expect screen @screen",
                expectVariable = "expect variable <variable UUID> <JSON string, number or boolean>",
                scope = "scope @screen",
                point = "point @element",
                caption = "caption \"Exact caption\""
            },
            bindings = "Map aliases (without @) to {screenId,nodeId?,targetOccurrenceId?}. A component instance resolves a unique public Click trigger or compatible native control. For ambiguous nested controls, supply targetOccurrenceId from Preview inspection. Omit nodeId for a screen reference. Aliases match [a-z][a-z0-9_-]{0,63}. Unbound node aliases resolve to a unique matching node semanticKey (tag) on the current authored screen; set_node_semantic_key assigns it and get_screen_tree discovers it. Pinned node IDs never silently rebind. Supply explicit bindings for screens and targets across screens.",
            ordering = "require screen or scope must come first; banner precedes highlight/action; at most one highlight and one click or fill per step; expect follows the action. Actions are executed by Preview, not forced navigation.",
            limits = new { maxMarkdownCharacters = DocumentGuide.MaxMarkdownLength, maxCompiledSteps = DocumentGuide.Limit, maxBindings = DocumentGuide.MaxBindings,
                minPresentationDurationMs = DocumentGuide.MinDurationMs, maxPresentationDurationMs = DocumentGuide.MaxDurationMs },
            example = "# Login\n\n## Enter name\nEnter the demonstration value.\n```figvam\nfill @name \"Anna\"\n```\n\n## Sign in\n```figvam\nclick @login\nexpect screen @home\n```"
        });

    [McpServerTool(Name = "validate_guided_scenario", ReadOnly = true), Description("Compile a Markdown demonstration draft without saving. Checks syntax, limits, target bindings and compatible action kinds using the same compiler as create/update. Returns the resolved stable bindings and compiled step count, or the compiler diagnostic. Pass scenarioId to inherit a saved scenario's bindings when updating; explicit bindings replace them. Use set_node_semantic_key to assign tags and get_screen_tree to find them. Use the validated revision as expectedRevision when saving. Actual transitions are checked by run_guided_scenario, not by static compilation.")]
    public async Task<CallToolResult> ValidateGuidedScenario(string markdown, Guid startScreenId,
        IReadOnlyDictionary<string, GuidedTargetBinding>? bindings = null, Guid? scenarioId = null,
        long? revision = null, CancellationToken ct = default)
    {
        var read = await ReadAsync(revision, ct);
        if (read.State is not { } state) return McpReadTools.Result(read.Code, null);
        var existing = state.Document.Guides.FirstOrDefault(g => g.Id == scenarioId);
        try
        {
            var compiled = McpGuidedScenarioDraft.Compile(state.Document, scenarioId ?? Guid.NewGuid(), startScreenId, markdown, bindings, existing);
            return McpReadTools.Result("OK", new { valid = true, state.Revision,
                stepCount = compiled.Definition.GetProperty("steps").GetArrayLength(),
                bindings = compiled.Definition.GetProperty("markdown").GetProperty("bindings") });
        }
        catch (GuidedMarkdownException error)
        {
            return McpReadTools.Result("INVALID_GUIDED_MARKDOWN", null, error.Message);
        }
    }

    [McpServerTool(Name = "list_guided_scenarios", ReadOnly = true), Description("List saved demonstrations with names, start screens and step counts. Does not list prototype event handlers.")]
    public async Task<CallToolResult> ListGuidedScenarios(long? revision = null, int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (McpReadTools.ValidatePage(offset, limit) is { } invalid) return invalid;
        var read = await ReadAsync(revision, ct);
        if (read.State is not { } state) return McpReadTools.Result(read.Code, null);
        var guides = state.Document.Guides;
        var items = guides.Skip(offset).Take(limit).Select(g => new
        {
            scenarioId = g.Id,
            name = g.Definition.GetProperty("name").GetString(),
            startScreenId = g.Definition.GetProperty("startScreenId").GetGuid(),
            stepCount = g.Definition.GetProperty("steps").GetArrayLength(),
            hasMarkdown = g.Definition.TryGetProperty("markdown", out _)
        }).ToArray();
        return McpReadTools.Result("OK", new { documentId = state.Document.Id, state.Revision, offset, limit, total = guides.Count, items });
    }

    [McpServerTool(Name = "get_guided_scenario", ReadOnly = true), Description("Read the entire saved presentation definition, including its Markdown and bindings when present.")]
    public async Task<CallToolResult> GetGuidedScenario(Guid scenarioId, long? revision = null, CancellationToken ct = default)
    {
        var read = await ReadAsync(revision, ct);
        if (read.State is not { } state) return McpReadTools.Result(read.Code, null);
        var guide = state.Document.Guides.FirstOrDefault(g => g.Id == scenarioId);
        return guide is null ? McpReadTools.Result("GUIDE_NOT_FOUND", null) :
            McpReadTools.Result("OK", new { documentId = state.Document.Id, state.Revision, scenarioId, guide.Definition });
    }

    [McpServerTool(Name = "run_guided_scenario", ReadOnly = true), Description("Execute a saved demonstration in a fresh revision-pinned Preview session. Presentation delays are not slept; every real control action and expectation is checked. Stops at the first blocked step and returns the sessionId/sessionVersion for simulate_preview or render_screen. Never changes the document, fixtures or active editor.")]
    public async Task<CallToolResult> RunGuidedScenario(Guid scenarioId, long? revision = null, TokenTheme theme = TokenTheme.Light, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(theme)) return McpReadTools.Result("INVALID_THEME", null);
        var grant = Grant;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, grant.CaptureRevoked);
        var read = await ReadAsync(revision, linked.Token);
        if (read.State is not { } state) return McpReadTools.Result(read.Code, null);
        var guide = state.Document.Guides.FirstOrDefault(g => g.Id == scenarioId);
        if (guide is null) return McpReadTools.Result("GUIDE_NOT_FOUND", null);
        var result = await GuidedScenarioRunner.RunAsync(state, guide, sessions,
            new(Actor, grant.PreviewScope), theme, linked.Token);
        if (result.Snapshot is not { } snapshot) return McpReadTools.Result(result.Code, null);
        return McpReadTools.Result("OK", new { scenarioId, result.Revision, runStatus = result.Code,
            snapshot.SessionId, sessionVersion = snapshot.Version, initialScreenId = snapshot.Preview.Session.InitialSelection().ScreenId,
            activeScreenId = snapshot.Preview.Session.Selection.ScreenId,
            completedStepCount = result.Steps!.Count(s => s.Status == "Completed"), totalStepCount = result.TotalStepCount,
            steps = result.Steps, blockedStepIndex = result.Code == "Blocked" ? result.Steps!.Count : (int?)null });
    }

    private async Task<DocumentStateReadResult> ReadAsync(long? revision, CancellationToken ct)
    {
        if (revision < 0) return new("INVALID_REVISION");
        var grant = Grant;
        if (!await authorization.CanReadAsync(Actor, grant.DocumentId, ct)) return new("FORBIDDEN");
        return await reader.ReadAsync(grant.DocumentId, revision, ct);
    }
}

internal static class McpGuidedScenarioDraft
{
    internal static DocumentGuide Compile(DocumentStructure document, Guid guideId, Guid startScreenId, string markdown,
        IReadOnlyDictionary<string, GuidedTargetBinding>? bindings, DocumentGuide? existing)
    {
        // Omitted bindings on an update preserve stable IDs. An explicit empty object opts into tag discovery.
        if (bindings is null && existing is not null &&
            existing.Definition.TryGetProperty("markdown", out var previousMarkdown))
            bindings = previousMarkdown.GetProperty("bindings").EnumerateObject().ToDictionary(
                b => b.Name, b => new GuidedTargetBinding(b.Value.GetProperty("screenId").GetGuid(),
                    b.Value.TryGetProperty("nodeId", out var node) ? node.GetGuid() : null,
                    b.Value.TryGetProperty("targetOccurrenceId", out var occurrence) ? occurrence.GetGuid() : null));
        return GuidedMarkdownCompiler.Compile(document, guideId, startScreenId, markdown, bindings);
    }
}
