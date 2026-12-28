using FigVam.Domain.Preview;
using FigVam.Domain.Components;

namespace FigVam.Domain.Documents;

public static class DocumentScenarioEditor
{
    public static DocumentStructure Set(DocumentStructure document, Guid id, PreviewScenario? scenario)
        => document with { Scenarios = scenario is null ? document.Scenarios.Where(s => s.Id != id).ToArray()
            : document.Scenarios.Any(s => s.Id == id) ? document.Scenarios.Select(s => s.Id == id ? scenario : s).ToArray() : [.. document.Scenarios, scenario] };
}

public sealed class ScenarioActionContext(Guid sourceScreen)
{
    private readonly Stack<Guid> overlays = new();
    public Guid? NavigationScreen { get; private set; } = sourceScreen;
    public Guid? DemoScreen => overlays.TryPeek(out var top) ? top : NavigationScreen;

    public ScenarioActionContext Copy()
    {
        var result = new ScenarioActionContext(NavigationScreen ?? Guid.Empty) { NavigationScreen = NavigationScreen };
        foreach (var item in overlays.Reverse()) result.overlays.Push(item);
        return result;
    }

    public string Key => (NavigationScreen?.ToString("D") ?? "unknown") + ":" + string.Join(",", overlays);

    public void Advance(PreviewAction action)
    {
        switch (action)
        {
            case Navigate a: NavigationScreen = a.ScreenId; overlays.Clear(); break;
            case OpenOverlay a: overlays.Push(a.ScreenId); break;
            case CloseOverlay:
                if (overlays.Count > 0) overlays.Pop();
                else NavigationScreen = null;
                break;
            case ResetPreview or ConditionalAction: NavigationScreen = null; overlays.Clear(); break;
        }
    }
}

public static class DocumentScenarioValidator
{
    public const int MaxScenarios = 1000;
    public const int MaxActions = 32;
    public static IReadOnlyList<StructureError> Validate(DocumentStructure document, INodeProfile profile)
    {
        var errors = new List<StructureError>();
        if (document.Scenarios.Count > MaxScenarios) errors.Add(new("INVALID_SCENARIO", document.Id, null, "At most 1000 scenarios are allowed."));
        var nodes = document.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        HashSet<Guid> Members(Guid screenId)
        {
            var found = new HashSet<Guid>();
            var stack = new Stack<Guid>(document.Screens.FirstOrDefault(s => s.Id == screenId)?.ChildIds ?? []);
            while (stack.TryPop(out var id)) if (found.Add(id) && nodes.TryGetValue(id, out var node)) foreach (var child in node.ChildIds) stack.Push(child);
            return found;
        }
        var reactions = new HashSet<(Guid NodeId, Guid PointId)>();
        foreach (var scenario in document.Scenarios)
        {
            void Error(Guid? reference, string reason) => errors.Add(new("INVALID_SCENARIO", scenario.Id, reference, reason));
            bool Screen(Guid id) => document.Screens.Any(s => s.Id == id);
            if (!Screen(scenario.ScreenId)) Error(scenario.ScreenId, "Scenario screen must exist.");
            if (!Members(scenario.ScreenId).Contains(scenario.NodeId) || !nodes.TryGetValue(scenario.NodeId, out var trigger)) Error(scenario.NodeId, "Event node must belong to the scenario screen.");
            else if (scenario.InteractionPointId is Guid pointId)
            {
                if (ComponentInteractions.Find(document, scenario.NodeId, pointId) is not { } point ||
                    point.Event != scenario.Event || !nodes.TryGetValue(point.NodeId, out var source) ||
                    !profile.SupportsPreviewEvent(source.Kind, point.Event))
                    Error(pointId, "Reaction must target a supported Interaction Point of this instance.");
                if (!reactions.Add((scenario.NodeId, pointId))) Error(pointId, "Only one reaction may be assigned to an instance Interaction Point.");
            }
            else if (!Enum.IsDefined(scenario.Event) || !profile.SupportsPreviewEvent(trigger.Kind, scenario.Event)) Error(scenario.NodeId, "Event is not supported by the node profile.");
            if (scenario.Actions is null || scenario.Actions.Count is < 1 or > MaxActions) { Error(null, "A scenario requires 1-32 actions."); continue; }
            try { _ = PrototypeBehavior.AllActions(scenario.Actions); }
            catch (BehaviorEvaluationException error) { Error(null, error.Message); continue; }
            ValidateActions(scenario.Actions, [new ScenarioActionContext(scenario.ScreenId)]);

            IReadOnlyList<ScenarioActionContext> ValidateActions(IReadOnlyList<PreviewAction> actions, IReadOnlyList<ScenarioActionContext> contexts)
            {
            foreach (var action in actions)
            {
                if (action is ConditionalAction conditional)
                {
                    if (!profile.SupportsPreviewAction(action)) { Error(null, "Action is not supported by the profile."); continue; }
                    var yes = ValidateActions(conditional.ThenActions, contexts.Select(c => c.Copy()).ToArray());
                    var no = ValidateActions(conditional.ElseActions, contexts.Select(c => c.Copy()).ToArray());
                    contexts = yes.Concat(no).DistinctBy(c => c.Key).Take(129).ToArray();
                    if (contexts.Count > 128)
                    {
                        var unknown = new ScenarioActionContext(scenario.ScreenId);
                        unknown.Advance(new ResetPreview());
                        contexts = [unknown];
                    }
                    continue;
                }
                if (action is null || !profile.SupportsPreviewAction(action)) { Error(null, "Action is not supported by the profile."); continue; }
                switch (action)
                {
                    case Navigate a:
                        if (!Screen(a.ScreenId)) Error(a.ScreenId, "Navigation target must be a screen.");
                        break;
                    case OpenOverlay a:
                        if (!Screen(a.ScreenId)) Error(a.ScreenId, "Overlay target must be a screen.");
                        if (a.Configuration is { } config)
                        {
                            if (config.ValidationError() is { } error) Error(null, error);
                            if (config.BackdropTokenId is Guid token && !document.Tokens.Any(t => t.Id == token && t.Type == FigVam.Domain.Tokens.TokenType.Color))
                                Error(token, "Backdrop token must be an existing color token.");
                            if (config.UseEventPoint && scenario.Event != PreviewEvent.ContextMenu)
                                Error(null, "Event point requires ContextMenu.");
                            if (config.AnchorNodeId is Guid anchor && !Members(scenario.ScreenId).Contains(anchor))
                                Error(anchor, "Overlay anchor must belong to the scenario screen.");
                        }
                        break;
                    case ShowVariant { VariantId: Guid id }:
                        if (!document.Screens.Any(s => contexts.Any(context => context.NavigationScreen is null || s.Id == context.NavigationScreen) && s.Variants.Any(v => v.Id == id && v.WidthRange is null))) Error(id, "Variant must belong to the navigation screen at this action.");
                        break;
                    case ResetControlValue reset:
                        if (!contexts.Any(context => context.DemoScreen is Guid active ? Members(active).Contains(reset.NodeId) : document.Screens.Any(s => Members(s.Id).Contains(reset.NodeId))) ||
                            !nodes.TryGetValue(reset.NodeId, out var resetTarget) || !profile.SupportsDemoValue(resetTarget.Kind) || !PreviewDemoValues.SupportsReset(resetTarget.Kind))
                            Error(reset.NodeId, "Reset target must be an eligible control on the active screen.");
                        break;
                    case SetDemoValue a:
                        if (!contexts.Any(context => context.DemoScreen is Guid active ? Members(active).Contains(a.NodeId) : document.Screens.Any(s => Members(s.Id).Contains(a.NodeId))) ||
                            !nodes.TryGetValue(a.NodeId, out var target) || !profile.SupportsDemoValue(target.Kind))
                        {
                            Error(a.NodeId, "Demo value target must be an eligible node on the active screen.");
                            break;
                        }
                        if (a.Expression is not null)
                        {
                            if (a.Value is not null) Error(a.NodeId, "A computed demo value cannot also specify a literal.");
                        }
                        else if (a.Value?.Length > 4096) Error(a.NodeId, "Demo values are limited to 4096 characters.");
                        else
                        {
                            try
                            {
                                if (target.Kind == "TabControl" && target.TabControl is null &&
                                    document.ComponentInstances.FirstOrDefault(i => i.NodeId == target.Id) is { } instance &&
                                    document.ComponentDefinitions.FirstOrDefault(d => d.Id == instance.DefinitionId) is { } definition)
                                    target = target with { TabControl = nodes[definition.RootNodeId].TabControl };
                                _ = PreviewDemoValues.Parse(PreviewDemoValues.KindForNode(target.Kind) ?? PreviewValueKind.String,
                                    a.Value, VisualNodeProfile.DemoValueConstraint(profile, target));
                            }
                            catch (InvalidOperationException error)
                            {
                                Error(a.NodeId, error.Message);
                            }
                        }
                        break;
                    case SelectDataset { DatasetId: Guid id }:
                        if (!document.Datasets.Any(d => d.Id == id)) Error(id, "Dataset must exist."); break;
                    case CollectionAction collection:
                        if (!nodes.TryGetValue(collection.RepeaterId, out var collectionNode) || collectionNode.Repeater?.ItemKey is null)
                            Error(collection.RepeaterId, "Collection action requires an existing keyed repeater.");
                        if (collection.DestinationRepeaterId is Guid destination &&
                            (!nodes.TryGetValue(destination, out var destinationNode) || destinationNode.Repeater?.ItemKey is null))
                            Error(destination, "The move destination must be an existing keyed repeater.");
                        break;
                    case CloseOverlay or ResetPreview or SetVariable or ResetVariable: break;
                    case ShowVariant or SelectDataset: break;
                    default: Error(null, "Unknown action."); break;
                }
                foreach (var context in contexts) context.Advance(action);
            }
            return contexts;
            }
        }
        if (errors.Count == 0 && System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(document.Scenarios).Length > 1024 * 1024)
            errors.Add(new("INVALID_SCENARIO", document.Id, null, "Saved scenarios are limited to 1 MiB of JSON."));
        return errors;
    }
}
