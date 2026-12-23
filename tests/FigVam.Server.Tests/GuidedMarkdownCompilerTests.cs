using FigVam.Domain.Documents;
using System.Text.Json;

namespace FigVam.Server.Tests;

public sealed class GuidedMarkdownCompilerTests
{
    private static Guid Id(int n) => Guid.Parse($"00000000-0000-0000-0000-{n:D12}");
    private static readonly Guid First = Id(1), Done = Id(2), Input = Id(3), Button = Id(4), Other = Id(5), Guide = Id(6);
    private static readonly DocumentStructure Document = new(Id(7), [],
        [new(First, [Input, Button], new(640, 480)), new(Done, [Other], new(640, 480))],
        [new(Input, "TextInput", []) { SemanticKey = "client-name" },
            new(Button, "Button", []) { SemanticKey = "save" },
            new(Other, "TextInput", []) { SemanticKey = "buyer" }]);
    // The formatting and expected wire definition are identical to the existing
    // browser's guided Markdown tests before the compiler moved to the server.
    private const string Source = """
        # Клиент
        ## Имя
        Введите имя.

        Можно использовать пример.
        ```figvam
        highlight @client-name 1s
        fill @client-name " Анна "
        ```
        ## Сохранение
        ```figvam
        click @save
        expect screen @done
        ```
        ## Результат
        Готовая карточка.
        """;
    private static DocumentGuide Compile(string source = Source, DocumentStructure? document = null,
        IReadOnlyDictionary<string, GuidedTargetBinding>? bindings = null) =>
        GuidedMarkdownCompiler.Compile(document ?? Document, Guide, First, source,
            bindings ?? new Dictionary<string, GuidedTargetBinding> { ["done"] = new(Done) });

    [Fact]
    public void CompilesProseActionsAndExpectedDestinationIntoExistingWireShape()
    {
        var guide = Compile();
        Assert.True(guide.IsValid());
        var definition = guide.Definition;
        Assert.Equal("Клиент", definition.GetProperty("name").GetString());
        var expected = JsonSerializer.SerializeToElement(new object[]
        {
            new { heading = "Имя", text = "Введите имя.\n\nМожно использовать пример.", screenId = First,
                highlight = new { nodeId = Input, ms = 1000 }, action = "input", nodeId = Input, value = " Анна " },
            new { heading = "Сохранение", text = "Сохранение", screenId = First, action = "click", nodeId = Button, expect = new { screenId = Done } },
            new { heading = "Результат", text = "Готовая карточка.", screenId = Done, action = "note" }
        });
        Assert.True(JsonElement.DeepEquals(expected, definition.GetProperty("steps")));
        Assert.Equal(Input, definition.GetProperty("markdown").GetProperty("bindings").GetProperty("client-name").GetProperty("nodeId").GetGuid());
    }

    [Fact]
    public void PinnedTargetsSurviveTagChangesButNeverSilentlyRebindToAnotherNode()
    {
        var binding = new Dictionary<string, GuidedTargetBinding> { ["done"] = new(Done), ["client-name"] = new(First, Input) };
        var changed = Document with { Nodes = Document.Nodes.Select(n => n.Id == Input ? n with { SemanticKey = "name-renamed" } : n).ToArray() };
        Assert.Equal(Input, Compile(document: changed, bindings: binding).Definition.GetProperty("steps")[0].GetProperty("nodeId").GetGuid());
        var removed = changed with { Screens = [Document.Screens[0] with { ChildIds = [Button, Other] }, Document.Screens[1] with { ChildIds = [] }],
            Nodes = [Document.Nodes[1], Document.Nodes[2] with { SemanticKey = "client-name" }] };
        Assert.Equal(7, Assert.Throws<GuidedMarkdownException>(() => Compile(document: removed, bindings: binding)).Line);
        var duplicate = Document with { Screens = [Document.Screens[0] with { ChildIds = [Input, Button, Other] }, Document.Screens[1] with { ChildIds = [] }],
            Nodes = [Document.Nodes[0], Document.Nodes[1], Document.Nodes[2] with { SemanticKey = "client-name" }] };
        Assert.Contains("неоднозначен", Assert.Throws<GuidedMarkdownException>(() => Compile(document: duplicate)).Message);
    }

    [Theory]
    [InlineData("highlight @client-name 1s", "highlight @client-name 0s", 7)]
    [InlineData("click @save", "click @client-name", 12)]
    [InlineData("click @save", "click @orders[3].edit", 12)]
    [InlineData("expect screen @done", "expect screen @done\nclick @save", 14)]
    public void RejectsInvalidCommandsWithSourceLine(string before, string after, int line)
    {
        Assert.Equal(line, Assert.Throws<GuidedMarkdownException>(() => Compile(Source.Replace(before, after))).Line);
    }

    [Fact]
    public void CompilesTimedBannerAndExplicitScreenRequirementAsIndependentRows()
    {
        var markup = """
            # Заказ
            ## Открыть форму
            ```figvam
            click @save
            ```
            ## Подтверждение
            Заказ оформлен.
            ```figvam
            require screen @done
            banner 2s
            ```
            """;
        var steps = Compile(markup).Definition.GetProperty("steps");
        Assert.Equal(new[] { "click", "require", "banner" }, steps.EnumerateArray().Select(s => s.GetProperty("action").GetString()));
        Assert.False(steps[0].TryGetProperty("expect", out _));
        Assert.Equal(Done, steps[1].GetProperty("screenId").GetGuid());
        Assert.Equal(2000, steps[2].GetProperty("durationMs").GetInt32());
        Assert.Equal("Заказ оформлен.", steps[2].GetProperty("text").GetString());
    }

    [Fact]
    public void PinnedTargetOnNextScreenDoesNotInventNavigation()
    {
        var markup = """
            # Заказ
            ## Открыть
            ```figvam
            click @save
            ```
            ## Далее
            ```figvam
            banner 1s
            fill @buyer "Анна"
            ```
            """;
        var steps = Compile(markup, bindings: new Dictionary<string, GuidedTargetBinding> { ["buyer"] = new(Done, Other) }).Definition.GetProperty("steps");
        Assert.False(steps[0].TryGetProperty("expect", out _));
        Assert.Equal("banner", steps[1].GetProperty("action").GetString());
        Assert.Equal(Done, steps[2].GetProperty("screenId").GetGuid());
        Assert.Equal(Other, steps[2].GetProperty("nodeId").GetGuid());
    }

    [Fact]
    public void ReadsVisualEditorsCanonicalMarkdownIncludingLegacyVariableExpectation()
    {
        // This is the form emitted by writeGuidedMarkdown for an existing visual-table scenario.
        var markup = $$"""
            # Client
            ## —
            Короткая подсказка
            ```figvam
            banner 1.7s
            ```
            ## —
            ```figvam
            highlight @client-name 1s
            ```
            ## —
            ```figvam
            fill @client-name "Анна"
            ```
            ## —
            ```figvam
            click @save
            expect variable {{Id(8)}} true
            ```
            ## —
            ```figvam
            require screen @done
            ```
            ## —
            Готово
            """;
        var steps = Compile(markup).Definition.GetProperty("steps");
        Assert.Equal(new[] { "banner", "highlight", "input", "click", "require", "note" }, steps.EnumerateArray().Select(s => s.GetProperty("action").GetString()));
        Assert.True(steps[3].GetProperty("expect").GetProperty("variable").GetProperty("value").GetBoolean());
    }
}
