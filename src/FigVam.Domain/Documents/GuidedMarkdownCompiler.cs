using System.Diagnostics.CodeAnalysis;
using FigVam.Domain.Layout;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FigVam.Domain.Documents;

public static class GuidedTargetActions
{
    public static bool CanClick(string kind) => kind is "Button" or "Checkbox" or "Switch" or "RadioButton";
    public static bool Supports(string kind, string action) => action == "click" ? CanClick(kind) : kind == "TextInput";
}

public sealed record GuidedTargetBinding(Guid ScreenId, Guid? NodeId = null, Guid? TargetOccurrenceId = null);

public sealed class GuidedMarkdownException(string message, int? line = null)
    : Exception(line is int n ? $"Строка {n}: {message}" : message)
{
    public int? Line { get; } = line;
}

/// <summary>Compiles the authoring syntax to the same persisted presentation steps used by both players.</summary>
public static partial class GuidedMarkdownCompiler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record Source(string Text, IReadOnlyDictionary<string, GuidedTargetBinding> Bindings);
    private sealed record Definition(Guid Id, string Name, Guid StartScreenId, IReadOnlyList<Step> Steps, Source Markdown);
    private sealed record Highlight(Guid NodeId, int Ms);
    private sealed record ExpectedVariable(Guid Id, JsonElement Value);
    private sealed record Expectation(Guid? ScreenId = null, ExpectedVariable? Variable = null);
    private sealed record Step(Guid ScreenId, string Action, string Text, string? Heading = null,
        Highlight? Highlight = null, Guid? NodeId = null, string? Value = null, int? DurationMs = null, Expectation? Expect = null, Guid? ActionNodeId = null);
    private sealed record Section(string Heading, int Line)
    {
        public List<string> Prose { get; } = [];
        public List<Command> Commands { get; } = [];
    }
    private sealed record Command(string Kind, int Line, string? Alias = null, int Ms = 0,
        string? Value = null, ExpectedVariable? Variable = null);

    [GeneratedRegex(@"^(highlight|click|fill|expect screen|require screen|scope|point) @([a-z][a-z0-9_-]{0,63})(?:[ \t]+(.+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex LocatorCommand();
    [GeneratedRegex(@"^expect variable ([0-9a-f-]{36}) (.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VariableCommand();
    [GeneratedRegex(@"^\d+(?:\.\d{1,3})?s$", RegexOptions.CultureInvariant)]
    private static partial Regex DurationPattern();

    public static DocumentGuide Compile(DocumentStructure document, Guid scenarioId, Guid startScreenId,
        string markdown, IReadOnlyDictionary<string, GuidedTargetBinding>? bindings = null)
    {
        bindings ??= new Dictionary<string, GuidedTargetBinding>();
        if (scenarioId == Guid.Empty || bindings.Count > DocumentGuide.MaxBindings || bindings.Any(b => !DocumentGuide.IsValidAlias(b.Key) ||
            b.Value is null || b.Value.ScreenId == Guid.Empty || b.Value.NodeId == Guid.Empty || b.Value.TargetOccurrenceId == Guid.Empty ||
            b.Value.TargetOccurrenceId is not null && b.Value.NodeId is null))
            throw new GuidedMarkdownException("Недопустимый ID или привязка цели.");
        var (name, sections) = Read(markdown);
        var screens = document.Screens.ToDictionary(s => s.Id);
        if (!screens.ContainsKey(startScreenId)) throw new GuidedMarkdownException("Стартовый экран не найден.");
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        var screenNodes = new Dictionary<Guid, IReadOnlyList<NodeStructure>>();
        IReadOnlyList<NodeStructure> Nodes(Guid screen)
        {
            if (screenNodes.TryGetValue(screen, out var cached)) return cached;
            List<NodeStructure> result = [];
            if (screens.TryGetValue(screen, out var root))
            {
                var visited = new HashSet<Guid>();
                var stack = new Stack<Guid>(root.ChildIds.Reverse());
                while (stack.TryPop(out var id))
                    if (visited.Add(id) && nodes.TryGetValue(id, out var node))
                    {
                        result.Add(node);
                        foreach (var child in node.ChildIds.Reverse()) stack.Push(child);
                    }
            }
            return screenNodes[screen] = result;
        }

        var projections = new Dictionary<Guid, (IReadOnlyDictionary<Guid, NodeStructure> Nodes, IReadOnlyList<PreviewInteractionOccurrence> Points)>();
        (IReadOnlyDictionary<Guid, NodeStructure> Nodes, IReadOnlyList<PreviewInteractionOccurrence> Points) Projection(Guid screen)
        {
            if (projections.TryGetValue(screen, out var cached)) return cached;
            List<PreviewInteractionOccurrence> points = [];
            List<LayoutDiagnostic> diagnostics = [];
            // The occurrence projection resolves actual instance parameters and
            // nested component IDs without generating decorative control parts.
            var expanded = PreviewTreeProjection.Expand(document, screen, new VisualNodeProfile(), null,
                TokenTheme.Light, diagnostics, new() { RuntimeOccurrence = (_, _, _) => { }, RuntimeInteraction = points.Add });
            return projections[screen] = (expanded.Nodes.ToDictionary(n => n.Id), points);
        }
        Guid? ActionTarget(Command cmd, GuidedTargetBinding binding)
        {
            var anchor = nodes[binding.NodeId!.Value];
            if (!document.ComponentInstances.Any(instance => instance.NodeId == anchor.Id))
            {
                if (binding.TargetOccurrenceId is not null || !GuidedTargetActions.Supports(anchor.Kind, cmd.Kind))
                    Problem(cmd.Line, $"Тип элемента @{cmd.Alias} не подходит для {cmd.Kind}.");
                return null;
            }
            (IReadOnlyDictionary<Guid, NodeStructure> Nodes, IReadOnlyList<PreviewInteractionOccurrence> Points) projected;
            try { projected = Projection(binding.ScreenId); }
            catch (InvalidOperationException) { throw new GuidedMarkdownException($"Не удалось разрешить экземпляр @{cmd.Alias}.", cmd.Line); }
            var members = new HashSet<Guid>();
            var pending = new Stack<Guid>([anchor.Id]);
            while (pending.TryPop(out var id))
                if (members.Add(id) && projected.Nodes.TryGetValue(id, out var item))
                    foreach (var child in item.ChildIds) pending.Push(child);
            var candidates = members.Where(id => projected.Nodes.TryGetValue(id, out var item) &&
                !item.TemplateVisual && GuidedTargetActions.Supports(item.Kind, cmd.Kind)).ToArray();
            if (binding.TargetOccurrenceId is Guid selected)
            {
                if (!candidates.Contains(selected)) Problem(cmd.Line, $"Цель @{cmd.Alias} не принадлежит экземпляру или не поддерживает {cmd.Kind}.");
                return selected;
            }
            // Public Click points are the component's contract. Prefer a unique
            // public trigger; otherwise a unique native control is sufficient.
            if (cmd.Kind == "click")
            {
                var clickPointIds = document.ComponentDefinitions.SelectMany(d => d.InteractionPoints ?? [])
                    .Where(p => p.Event == PreviewEvent.Click).Select(p => p.Id).ToHashSet();
                var publicTriggers = projected.Points.Where(p => p.ConsumerId == anchor.Id && clickPointIds.Contains(p.PointId))
                    .Select(p => p.TriggerId).Where(candidates.Contains).Distinct().ToArray();
                if (publicTriggers.Length != 0) candidates = publicTriggers;
            }
            if (candidates.Length != 1)
                Problem(cmd.Line, candidates.Length == 0 ? $"В экземпляре @{cmd.Alias} нет цели для {cmd.Kind}." :
                    $"В экземпляре @{cmd.Alias} несколько целей для {cmd.Kind}. Укажите targetOccurrenceId.");
            return candidates[0];
        }

        Dictionary<string, GuidedTargetBinding> used = new(StringComparer.Ordinal);
        Guid screenId = startScreenId;

        GuidedTargetBinding Bound(Command cmd)
        {
            var alias = cmd.Alias!;
            var screenTarget = cmd.Kind is "expect" or "require" or "scope";
            var binding = used.GetValueOrDefault(alias) ?? bindings.GetValueOrDefault(alias);
            if (binding is null && !screenTarget)
            {
                var tagged = Nodes(screenId).Where(n => n.SemanticKey == alias).Take(2).ToArray();
                if (tagged.Length > 1) Problem(cmd.Line, $"Тег @{alias} неоднозначен на этом экране. Выберите элемент.");
                if (tagged.Length == 1) binding = new(screenId, tagged[0].Id);
            }
            if (binding is null) Problem(cmd.Line, $"Привяжите @{alias} к элементу или экрану.");
            if (screenTarget)
            {
                if (binding.NodeId is not null || !screens.ContainsKey(binding.ScreenId))
                    Problem(cmd.Line, $"@{alias} должен ссылаться на существующий экран.");
            }
            else
            {
                if (binding.ScreenId != screenId) Problem(cmd.Line, $"@{alias} находится на другом экране.");
                var node = Nodes(screenId).FirstOrDefault(n => n.Id == binding.NodeId);
                if (node is null) Problem(cmd.Line, $"Элемент @{alias} удалён или перенесён на другой экран. Обновите привязку.");

            }
            used[alias] = binding;
            return binding;
        }

        var steps = new List<Step>();
        foreach (var section in sections)
        {
            var prose = string.Join('\n', section.Prose).Trim();
            var silent = section.Heading == "—";
            string? heading = silent ? null : section.Heading;
            var step = new Step(screenId, "note", prose.Length != 0 ? prose : heading ?? "", heading);
            if (step.Text.Length > 500 || section.Heading.Length > 120)
                Problem(section.Line, "До 120 символов в заголовке и до 500 в пояснении.");
            var prefix = new List<Step>();
            for (var index = 0; index < section.Commands.Count; index++)
            {
                var cmd = section.Commands[index];
                if (step.Expect is not null && cmd.Kind is not ("expect" or "variable"))
                    Problem(cmd.Line, "expect screen должен быть последней командой шага.");
                switch (cmd.Kind)
                {
                    case "caption":
                        step = step with { Text = cmd.Value! };
                        continue;
                    case "variable":
                        step = step with { Expect = (step.Expect ?? new()) with { Variable = cmd.Variable } };
                        continue;
                    case "scope":
                        if (index != 0) Problem(cmd.Line, "scope ставится первым в шаге.");
                        screenId = Bound(cmd).ScreenId;
                        step = step with { ScreenId = screenId };
                        continue;
                    case "banner":
                        if (section.Commands.Take(index).Any(c => c.Kind is not ("scope" or "caption" or "require")))
                            Problem(cmd.Line, "banner ставится перед подсветкой или действием.");
                        prefix.Add(new(screenId, "banner", step.Text, step.Heading, DurationMs: cmd.Ms));
                        step = step with { Text = "", Heading = null };
                        continue;
                    case "require":
                        if (index != 0) Problem(cmd.Line, "require screen ставится первым в шаге.");
                        screenId = Bound(cmd).ScreenId;
                        step = step with { ScreenId = screenId };
                        prefix.Add(new(screenId, "require", ""));
                        continue;
                }

                // A pinned target can declare the screen of its own step without
                // falsely assuming a navigation was successful in the previous one.
                if (cmd.Kind != "expect" && step.Action == "note" && step.Highlight is null &&
                    section.Commands[0].Kind is not ("require" or "scope") &&
                    bindings.TryGetValue(cmd.Alias!, out var pinned) && pinned.NodeId is not null)
                {
                    screenId = pinned.ScreenId;
                    step = step with { ScreenId = screenId };
                }
                var binding = Bound(cmd);
                switch (cmd.Kind)
                {
                    case "highlight":
                        if (step.Highlight is not null || step.Action != "note") Problem(cmd.Line, "Одна подсветка до действия в шаге.");
                        step = step with { Highlight = new(binding.NodeId!.Value, cmd.Ms) };
                        break;
                    case "expect":
                        step = step with { Expect = (step.Expect ?? new()) with { ScreenId = binding.ScreenId } };
                        break;
                    case "point":
                        step = step with { NodeId = binding.NodeId };
                        break;
                    default:
                        if (step.Action != "note") Problem(cmd.Line, "В шаге может быть только один click или fill.");
                        step = step with { NodeId = binding.NodeId, Action = cmd.Kind == "fill" ? "input" : "click", Value = cmd.Value, ActionNodeId = ActionTarget(cmd, binding) };
                        break;
                }
            }
            screenId = step.Expect?.ScreenId ?? screenId;
            steps.AddRange(prefix);
            if (prefix.Count > 0 && step.Action == "note")
            {
                if (step.Highlight is not null) step = step with { Action = "highlight" };
                else if (step.Expect is null && (prose.Length == 0 || prefix.Any(p => p.Action == "banner"))) continue;
                else if (step.Text.Length == 0) step = step with { Text = prose.Length == 0 ? section.Heading : prose, Heading = section.Heading };
            }
            if (silent && step.Action == "note" && step.Highlight is not null && step.Text.Length == 0)
                step = step with { Action = "highlight" };
            steps.Add(step);
        }

        // Match the existing persisted format and normalization. Keep an empty
        // caption on action steps; actual note/banner text must be nonempty.
        steps = steps.Select(s => s with { Text = s.Text.Trim(), Heading = s.Heading?.Trim() }).ToList();
        var definition = JsonSerializer.SerializeToElement(new Definition(scenarioId, name, startScreenId, steps,
            new(markdown, used)), Json);
        var guide = new DocumentGuide(scenarioId, definition);
        if (!guide.IsValid())
            throw new GuidedMarkdownException("Некорректный сценарий: проверьте подписи, цели, стартовый экран и лимит 50 шагов.");
        return guide;
    }

    private static (string Name, List<Section> Sections) Read(string markdown)
    {
        if (markdown is null || markdown.Length > DocumentGuide.MaxMarkdownLength) throw new GuidedMarkdownException("Markdown слишком большой или отсутствует.");
        List<Section> sections = [];
        string name = "";
        Section? section = null;
        int fence = 0;
        bool seenFence = false;
        int line = 0;
        foreach (var raw in markdown.Split('\n'))
        {
            line++;
            var value = raw.Trim();
            if (fence != 0)
            {
                if (value == "```") { fence = 0; continue; }
                if (value.Length == 0) continue;
                if (section is null) Problem(line, "Нужен заголовок шага.");
                section.Commands.Add(ReadCommand(value, line));
                continue;
            }
            if (value.Length == 0) { section?.Prose.Add(""); continue; }
            if (value.StartsWith("# ", StringComparison.Ordinal))
            {
                if (name.Length != 0 || section is not null) Problem(line, "Название указывается один раз перед шагами.");
                name = value[2..].Trim();
            }
            else if (value.StartsWith("## ", StringComparison.Ordinal))
            {
                if (name.Length == 0) Problem(line, "Сначала укажите название: # Сценарий.");
                section = new(value[3..].Trim(), line);
                sections.Add(section);
                seenFence = false;
            }
            else if (value == "```figvam")
            {
                if (section is null || seenFence) Problem(line, "В шаге допускается один блок figvam.");
                fence = line;
                seenFence = true;
            }
            else if (value.StartsWith("```", StringComparison.Ordinal)) Problem(line, "Поддерживаются только блоки figvam.");
            else if (section is not null) section.Prose.Add(value);
            else Problem(line, "Пояснение должно находиться под заголовком шага.");
        }
        if (fence != 0) Problem(fence, "Закройте блок figvam.");
        if (name.Length == 0 || sections.Count == 0) throw new GuidedMarkdownException("Нужны название (#) и хотя бы один шаг (##).");
        if (name.Length > 120 || sections.Count > DocumentGuide.Limit) throw new GuidedMarkdownException("До 120 символов в названии и до 50 шагов.");
        return (name, sections);
    }

    private static Command ReadCommand(string text, int line)
    {
        if (text.StartsWith("banner ", StringComparison.Ordinal)) return new("banner", line, Ms: Duration(text[7..].Trim(), line));
        if (text.StartsWith("caption ", StringComparison.Ordinal))
        {
            var value = JsonValue(text[8..]);
            if (value is { ValueKind: JsonValueKind.String }) return new("caption", line, Value: value.Value.GetString());
            Problem(line, "Для caption нужен текст в двойных кавычках.");
        }
        var variable = VariableCommand().Match(text);
        if (variable.Success)
        {
            var value = JsonValue(variable.Groups[2].Value);
            if (Guid.TryParseExact(variable.Groups[1].Value, "D", out var id) && id != Guid.Empty &&
                value is { ValueKind: JsonValueKind.String or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number } &&
                (value.Value.ValueKind != JsonValueKind.Number || value.Value.TryGetDouble(out var number) && double.IsFinite(number)))
                return new("variable", line, Variable: new(id, value.Value));
            Problem(line, "Недопустимое значение переменной.");
        }
        var match = LocatorCommand().Match(text);
        if (!match.Success) Problem(line, "Ожидается highlight @client-name 1s, click @save, fill @client-name \"текст\" или require screen @next-screen.");
        var verb = match.Groups[1].Value;
        var alias = match.Groups[2].Value;
        var argument = match.Groups[3].Value;
        if (verb == "highlight") return new(verb, line, alias, Duration(argument, line));
        if (verb == "fill")
        {
            var value = JsonValue(argument);
            if (value is not { ValueKind: JsonValueKind.String } || string.IsNullOrWhiteSpace(value.Value.GetString()) || value.Value.GetString()!.Length > 1024)
                Problem(line, "Введите демонстрационный текст в двойных кавычках до 1024 символов.");
            return new(verb, line, alias, Value: value.Value.GetString());
        }
        if (argument.Length != 0) Problem(line, "Лишние аргументы команды.");
        return new(verb switch { "expect screen" => "expect", "require screen" => "require", _ => verb }, line, alias);
    }

    private static JsonElement? JsonValue(string text)
    {
        try { using var parsed = JsonDocument.Parse(text); return parsed.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    private static int Duration(string text, int line)
    {
        decimal seconds = 0;
        if (!DurationPattern().IsMatch(text) || !decimal.TryParse(text[..^1], NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out seconds) || seconds < DocumentGuide.MinDurationMs / 1000m || seconds > DocumentGuide.MaxDurationMs / 1000m)
            Problem(line, "Длительность от 0.1s до 30s.");
        return (int)(seconds * 1000);
    }

    [DoesNotReturn]
    private static void Problem(int line, string message) => throw new GuidedMarkdownException(message, line);
}
