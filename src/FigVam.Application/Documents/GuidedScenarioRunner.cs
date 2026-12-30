using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using System.Text.Json;

namespace FigVam.Application.Documents;

public sealed record GuidedRunStep(int Index, string Action, Guid ScreenIdBefore, Guid ScreenIdAfter, string Status,
    string? Code = null, string? Message = null, Guid? NodeId = null, Guid? HighlightNodeId = null);
public sealed record GuidedRunResult(string Code, long Revision, Guid ScenarioId,
    PreviewSessionSnapshot? Snapshot = null, int TotalStepCount = 0, IReadOnlyList<GuidedRunStep>? Steps = null);

/// <summary>Execute a saved presentation as an isolated Preview session. Presentation delays have no effect on state.</summary>
public static class GuidedScenarioRunner
{
    public static async Task<GuidedRunResult> RunAsync(DocumentState state, DocumentGuide guide,
        PreviewSessionStore sessions, PreviewSessionOwner owner, TokenTheme theme,
        CancellationToken ct = default)
    {
        if (!guide.IsValid()) return new("INVALID_GUIDE", state.Revision, guide.Id);
        var definition = guide.Definition;
        var startId = definition.GetProperty("startScreenId").GetGuid();
        var screen = state.Document.Screens.FirstOrDefault(s => s.Id == startId);
        if (screen is null) return new("SCREEN_NOT_FOUND", state.Revision, guide.Id);
        var steps = definition.GetProperty("steps").EnumerateArray().ToArray();
        var opened = await sessions.StartAsync(state.Document.Id, state.Revision,
            new(startId, null, null, theme, new(screen.Dimensions.Width, screen.Dimensions.Height)), owner, ct);
        if (opened.State is not { } snapshot) return new(opened.Code, state.Revision, guide.Id);

        var receipts = new List<GuidedRunStep>(steps.Length);
        var componentAnchors = state.Document.ComponentInstances.Select(i => i.NodeId).ToHashSet();
        bool returned = false;
        try
        {
            foreach (var step in steps)
            {
                ct.ThrowIfCancellationRequested();
                var action = step.GetProperty("action").GetString()!;
                var before = snapshot.Preview.Session.Selection.ScreenId;
                var required = step.GetProperty("screenId").GetGuid();
                var nodeId = step.TryGetProperty("nodeId", out var node) ? node.GetGuid() : (Guid?)null;
                var actionNodeId = step.TryGetProperty("actionNodeId", out var actionNode) ? actionNode.GetGuid() : nodeId;
                var highlightId = step.TryGetProperty("highlight", out var highlight) ? highlight.GetProperty("nodeId").GetGuid() : (Guid?)null;
                string? code = null, message = null;
                if (action != "banner" && before != required)
                {
                    code = "GUIDED_SCREEN_MISMATCH";
                    message = "A different screen is open. Check the preceding prototype transition.";
                }

                if (code is null && (nodeId is not null || highlightId is not null))
                {
                    try
                    {
                        var preview = snapshot.Preview;
                        var session = preview.Session;
                        if (!session.IsInteractiveSurface(Guid.Empty))
                            throw new PreviewInteractionException("INACTIVE_PREVIEW_SURFACE", "The base screen is not interactive.");
                        var projection = preview.Data.ProjectRuntime(session.ForSurface(Guid.Empty), snapshot.PartStates);
                        if (highlightId is Guid target) projection.RequireControl(target, requireEnabled: false);
                        if (nodeId is Guid id)
                        {
                            projection.RequireControl(id, requireEnabled: actionNodeId == id && action is ("click" or "input"));
                            if (action is "click" or "input")
                            {
                                var targetId = actionNodeId!.Value;
                                if (step.TryGetProperty("actionNodeId", out _) &&
                                    (!componentAnchors.Contains(id) || !projection.ContainsDescendant(id, targetId)))
                                    throw new PreviewInteractionException("UNSUPPORTED_GUIDED_TARGET", "The action target no longer belongs to the component.");
                                var control = projection.RequireControl(targetId);
                                var kind = (control.ToggleOwner ?? control.TogglePart)?.Kind ??
                                    ((control.TextInputOwner ?? control.TextInputPart) is not null ? "TextInput" : control.Kind);
                                if (!GuidedTargetActions.Supports(kind, action))
                                    throw new PreviewInteractionException("UNSUPPORTED_GUIDED_TARGET", "The target does not support this guided action.");
                                if (action == "input" && (session.IsSensitiveTextInput(targetId) ||
                                    (control.TextInputOwner ?? control.TextInputPart)?.IsPassword == true))
                                    throw new PreviewInteractionException("UNSUPPORTED_GUIDED_TARGET", "Guided input cannot target a password field.");
                            }
                        }
                    }
                    catch (PreviewInteractionException error)
                    {
                        code = error.Code;
                        message = error.Message;
                    }
                    catch (InvalidOperationException)
                    {
                        code = "GUIDED_TARGET_UNAVAILABLE";
                        message = "The target could not be resolved in the current Preview projection.";
                    }
                }

                if (code is null && action is ("click" or "input"))
                {
                    var interaction = action == "click"
                        ? new ControlInteraction(actionNodeId!.Value, "Click", TargetSurfaceId: Guid.Empty)
                        : new ControlInteraction(actionNodeId!.Value, "Change", step.GetProperty("value").GetString(), HasValue: true, TargetSurfaceId: Guid.Empty);
                    var executed = await sessions.ExecuteAsync(state.Document.Id, snapshot.SessionId, owner,
                        new(Guid.NewGuid(), snapshot.Version, PreviewSessionOperation.Interact, [interaction]), ct);
                    if (executed.State is { } next) snapshot = next;
                    var receipt = executed.Steps?.SingleOrDefault();
                    if (executed.Code != "OK" || receipt is null || receipt.Code is not null)
                    {
                        code = receipt?.Code ?? (executed.Code == "OK" ? "GUIDED_ACTION_UNCONFIRMED" : executed.Code);
                        // Do not echo any submitted values or evaluated expressions.
                        message = "Preview did not confirm the requested guided action.";
                    }
                }

                if (code is null && step.TryGetProperty("expect", out var expect))
                {
                    var session = snapshot.Preview.Session;
                    if (expect.TryGetProperty("screenId", out var expectedScreen) && expectedScreen.GetGuid() != session.Selection.ScreenId)
                    {
                        code = "GUIDED_EXPECTED_SCREEN_NOT_OPEN";
                        message = "The expected screen did not open.";
                    }
                    else if (expect.TryGetProperty("variable", out var variable) &&
                        !Matches(session.VariableValues.GetValueOrDefault(variable.GetProperty("id").GetGuid()), variable.GetProperty("value")))
                    {
                        code = "GUIDED_EXPECTED_VARIABLE_MISMATCH";
                        message = "The expected prototype variable value was not reached.";
                    }
                }

                receipts.Add(new(receipts.Count + 1, action, before, snapshot.Preview.Session.Selection.ScreenId,
                    code is null ? "Completed" : "Blocked", code, message, nodeId, highlightId));
                if (code is not null)
                {
                    returned = true;
                    return new("Blocked", state.Revision, guide.Id, snapshot, steps.Length, receipts);
                }
            }
            returned = true;
            return new("Completed", state.Revision, guide.Id, snapshot, steps.Length, receipts);
        }
        finally
        {
            // Keep the final (or blocked) session for normal MCP inspection;
            // cancel or failed infrastructure calls do not leak a session slot.
            if (!returned) await sessions.CloseAsync(state.Document.Id, snapshot.SessionId, owner, CancellationToken.None);
        }
    }

    private static bool Matches(PrototypeValue? actual, JsonElement expected) => expected.ValueKind switch
    {
        JsonValueKind.String => actual is { Type: PrototypeValueType.String } && actual.String == expected.GetString(),
        JsonValueKind.True or JsonValueKind.False => actual is { Type: PrototypeValueType.Boolean } && actual.Boolean == expected.GetBoolean(),
        JsonValueKind.Number => actual is { Type: PrototypeValueType.Number } && expected.TryGetDouble(out var number) && actual.Number == number,
        _ => false
    };
}
