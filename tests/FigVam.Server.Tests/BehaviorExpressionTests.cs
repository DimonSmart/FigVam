using FigVam.Domain.Preview;
using FigVam.Domain.Documents;
using System.Text.Json;

namespace FigVam.Server.Tests;

public class BehaviorExpressionTests
{
    private static BehaviorLiteral Lit(double value) => new(PrototypeValue.From(value));
    private static BehaviorLiteral Lit(string value) => new(PrototypeValue.From(value));
    private static BehaviorLiteral Lit(bool value) => new(PrototypeValue.From(value));
    private static BehaviorValueContext Values => new(_ => throw new InvalidOperationException(),
        _ => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException());
    private static BehaviorTypeContext Types => new(_ => throw new InvalidOperationException(),
        _ => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException());

    [Theory]
    [InlineData(BehaviorBinaryOperation.Add, 9)]
    [InlineData(BehaviorBinaryOperation.Subtract, 5)]
    [InlineData(BehaviorBinaryOperation.Multiply, 14)]
    [InlineData(BehaviorBinaryOperation.Divide, 3.5)]
    public void ArithmeticIsTyped(BehaviorBinaryOperation operation, double expected)
    {
        BehaviorExpression expression = new BehaviorBinary(operation, Lit(7d), Lit(2d));
        Assert.Equal(PrototypeValueType.Number, BehaviorExpressions.Infer(expression, Types));
        Assert.Equal(PrototypeValue.From(expected), BehaviorExpressions.Evaluate(expression, Values));
    }

    [Theory]
    [InlineData(BehaviorBinaryOperation.Equal, false)]
    [InlineData(BehaviorBinaryOperation.NotEqual, true)]
    [InlineData(BehaviorBinaryOperation.GreaterThan, true)]
    [InlineData(BehaviorBinaryOperation.GreaterThanOrEqual, true)]
    [InlineData(BehaviorBinaryOperation.LessThan, false)]
    [InlineData(BehaviorBinaryOperation.LessThanOrEqual, false)]
    public void ComparisonsAreTyped(BehaviorBinaryOperation operation, bool expected)
    {
        BehaviorExpression expression = new BehaviorBinary(operation, Lit(7d), Lit(2d));
        Assert.Equal(PrototypeValueType.Boolean, BehaviorExpressions.Infer(expression, Types));
        Assert.Equal(PrototypeValue.From(expected), BehaviorExpressions.Evaluate(expression, Values));
    }

    [Fact]
    public void BindingContextIsLexicalAndSupportsRelativeRefinement()
    {
        var dataset = Guid.NewGuid(); var page = Guid.NewGuid(); var screen = Guid.NewGuid();
        var root = Guid.NewGuid(); var nested = Guid.NewGuid(); var title = Guid.NewGuid();
        var componentRoot = Guid.NewGuid(); var privateTitle = Guid.NewGuid();
        var document = new DocumentStructure(Guid.NewGuid(), [new(page, [screen])], [new(screen, [], new(800, 600))], []);
        document = DocumentStructureEditor.AddNode(document, screen, root, "Frame");
        document = DocumentStructureEditor.AddNode(document, root, nested, "Frame");
        document = DocumentStructureEditor.AddNode(document, nested, title, "Text");
        document = DocumentStructureEditor.AddNode(document, root, componentRoot, "Frame");
        document = DocumentStructureEditor.AddNode(document, componentRoot, privateTitle, "Text");
        var relative = new BehaviorItemReference(new([new DataProperty("title")], ExpectedType: DataExpectedType.String)) { UseBindingContext = true };
        var fixture = """{"details":{"article":{"title":"News"}}}""";
        document = document with
        {
            Datasets = [new(dataset, "News", fixture)],
            ComponentDefinitions = [new(Guid.NewGuid(), "Independent", "", componentRoot, [], [], [])],
            Nodes = document.Nodes.Select(n => n.Id == root ? n with
            { PrototypeBindings = n.PrototypeBindings.SetItem("context", new BehaviorDatasetReference(dataset,
                new([new DataProperty("details")], ExpectedType: DataExpectedType.Object))) }
            : n.Id == nested ? n with
            { PrototypeBindings = n.PrototypeBindings.SetItem("context", new BehaviorItemReference(
                new([new DataProperty("article")], ExpectedType: DataExpectedType.Object)) { UseBindingContext = true }) }
            : n.Id == title ? n with { PrototypeBindings = n.PrototypeBindings.SetItem("text", relative) } : n).ToArray()
        };
        var profile = new VisualNodeProfile();
        Assert.Equal(nested, BindingContexts.Resolve(document, profile)[title].OwnerId);
        Assert.DoesNotContain(privateTitle, BindingContexts.Resolve(document, profile).Keys);
        var compiled = BindingContexts.Compile(document, profile);
        Assert.DoesNotContain("context", compiled.Nodes.Single(n => n.Id == root).PrototypeBindings.Keys);
        var expression = Assert.IsType<BehaviorDatasetReference>(compiled.Nodes.Single(n => n.Id == title).PrototypeBindings["text"]);
        Assert.Equal(dataset, expression.DatasetId);
        Assert.Equal(nested, expression.BindingContextOwnerId);
        Assert.Equal(PrototypeValue.From("News"), BehaviorExpressions.Evaluate(expression, Values with { DatasetFixture = _ => fixture }));
        Assert.True(BehaviorExpressions.Evaluate(expression, Values with { DatasetFixture = _ => "{}" }).IsNull);
        Assert.Throws<BehaviorEvaluationException>(() => BindingContexts.Compile(document with
        {
            Nodes = document.Nodes.Select(n => n.Id == privateTitle ? n with
            { PrototypeBindings = n.PrototypeBindings.SetItem("text", relative) } : n).ToArray()
        }, profile));
    }

    [Fact]
    public void NullAndEmptyAreDifferentAndFormattingIsExplicit()
    {
        var empty = Lit("");
        var missing = new BehaviorLiteral(PrototypeValue.Null(PrototypeValueType.String));
        Assert.Equal(PrototypeValue.From(true), BehaviorExpressions.Evaluate(new BehaviorUnary(BehaviorUnaryOperation.IsEmpty, empty), Values));
        Assert.Equal(PrototypeValue.From(false), BehaviorExpressions.Evaluate(new BehaviorUnary(BehaviorUnaryOperation.IsEmpty, missing), Values));
        Assert.Equal(PrototypeValue.From(true), BehaviorExpressions.Evaluate(new BehaviorUnary(BehaviorUnaryOperation.IsNull, missing), Values));
        Assert.Equal(PrototypeValue.From(false), BehaviorExpressions.Evaluate(new BehaviorUnary(BehaviorUnaryOperation.IsPresent, missing), Values));
        var text = new BehaviorBinary(BehaviorBinaryOperation.Concat, Lit("Items: "), new BehaviorUnary(BehaviorUnaryOperation.FormatNumber, Lit(3.5)));
        Assert.Equal(PrototypeValue.From("Items: 3.5"), BehaviorExpressions.Evaluate(text, Values));
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Infer(new BehaviorBinary(BehaviorBinaryOperation.Concat, Lit("Items: "), Lit(3.5)), Types));
    }

    [Fact]
    public void LazyBranchesAreNotEvaluatedButAreTypeChecked()
    {
        var unavailable = new BehaviorBinary(BehaviorBinaryOperation.GreaterThan, new BehaviorBinary(BehaviorBinaryOperation.Divide, Lit(1d), Lit(0d)), Lit(0d));
        var and = new BehaviorBinary(BehaviorBinaryOperation.And, Lit(false), unavailable);
        var or = new BehaviorBinary(BehaviorBinaryOperation.Or, Lit(true), unavailable);
        Assert.Equal(PrototypeValue.From(false), BehaviorExpressions.Evaluate(and, Values));
        Assert.Equal(PrototypeValue.From(true), BehaviorExpressions.Evaluate(or, Values));
        var conditional = new BehaviorIf(new BehaviorUnary(BehaviorUnaryOperation.Not, Lit(false)), Lit("yes"), Lit("no"));
        Assert.Equal(PrototypeValue.From("yes"), BehaviorExpressions.Evaluate(conditional, Values));
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Infer(new BehaviorIf(Lit(true), Lit("yes"), Lit(1d)), Types));
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Infer(new BehaviorEventReference(), Types));
    }

    [Fact]
    public void ArithmeticErrorsAndExpressionLimitsAreRejected()
    {
        var division = Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Evaluate(new BehaviorBinary(BehaviorBinaryOperation.Divide, Lit(1d), Lit(0d)), Values));
        Assert.Equal("BEHAVIOR_DIVISION_BY_ZERO", division.Code);
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Evaluate(new BehaviorBinary(BehaviorBinaryOperation.Multiply, Lit(double.MaxValue), Lit(2d)), Values));
        BehaviorExpression deep = Lit(true);
        for (var i = 0; i < BehaviorExpressions.MaxDepth; i++) deep = new BehaviorUnary(BehaviorUnaryOperation.Not, deep);
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Infer(deep, Types));
    }

    [Fact]
    public void ReferencesUseStableIdsAndExpressionRoundTrips()
    {
        var variable = Guid.NewGuid();
        var control = Guid.NewGuid();
        var dataset = Guid.NewGuid();
        BehaviorExpression expression = new BehaviorIf(new BehaviorControlReference(control),
            new BehaviorVariableReference(variable), new BehaviorDatasetReference(dataset, new DataBinding([new DataProperty("name")], ExpectedType: DataExpectedType.String)));
        var roundTrip = JsonSerializer.Deserialize<BehaviorExpression>(JsonSerializer.Serialize(expression));
        Assert.Equal(JsonSerializer.Serialize(expression), JsonSerializer.Serialize(roundTrip));
        var values = new BehaviorValueContext(id => id == variable ? PrototypeValue.From("selected") : throw new InvalidOperationException(),
            id => id == control ? PrototypeValue.From(true) : throw new InvalidOperationException(),
            (id, binding) => id == dataset && binding.Path.Single() is DataProperty { Name: "name" } ? PrototypeValue.From("fixture") : throw new InvalidOperationException());
        Assert.Equal(PrototypeValue.From("selected"), BehaviorExpressions.Evaluate(roundTrip!, values));
        Assert.Equal(4, BehaviorExpressions.Descendants(expression).Count);
    }

    [Fact]
    public void ItemReferencesReuseTypedPathsAndRequireAnOccurrence()
    {
        using var json = JsonDocument.Parse("""{"id":102,"name":"Bob"}""");
        var item = new RepeaterItemContext(json.RootElement.Clone(), "n:102", 1, 2);
        BehaviorExpression reference = new BehaviorItemReference(new([new DataProperty("id")], ExpectedType: DataExpectedType.Number));
        Assert.Equal("BEHAVIOR_ITEM_CONTEXT", Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Infer(reference, Types)).Code);
        Assert.Equal(PrototypeValueType.Number, BehaviorExpressions.Infer(reference, Types with { HasItemContext = true }));
        Assert.Equal(PrototypeValue.From(102d), BehaviorExpressions.Evaluate(reference, Values with { Item = item }));
        Assert.Equal(PrototypeValue.From("n:102"), BehaviorExpressions.Evaluate(new BehaviorItemMetadataReference(BehaviorItemField.Key), Values with { Item = item }));
        Assert.Equal(PrototypeValue.From(true), BehaviorExpressions.Evaluate(new BehaviorItemMetadataReference(BehaviorItemField.IsLast), Values with { Item = item }));
        Assert.Equal("BEHAVIOR_ITEM_CONTEXT", Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Evaluate(reference, Values)).Code);
        Assert.Equal(JsonSerializer.Serialize(reference), JsonSerializer.Serialize(JsonSerializer.Deserialize<BehaviorExpression>(JsonSerializer.Serialize(reference))));
    }

    [Fact]
    public void FilteredDatasetCountUsesCurrentFixtureWithoutRepeater()
    {
        var id = Guid.NewGuid();
        var filter = new BehaviorBinary(BehaviorBinaryOperation.Equal,
            new BehaviorItemReference(new([new DataProperty("folder")], ExpectedType: DataExpectedType.String)), Lit("Inbox"));
        var reference = new BehaviorDatasetReference(id, new([new DataProperty("topics")], DataOperation.Count)) { Filter = filter };
        var fixture = """{"topics":[{"folder":"Inbox"},{"folder":"Review"},{"folder":"Inbox"}]}""";
        var values = Values with { DatasetFixture = _ => fixture };
        Assert.Equal(PrototypeValueType.Number, BehaviorExpressions.Infer(reference, Types with { Dataset = (_, binding) => PrototypeBehavior.DatasetType(binding) }));
        Assert.Equal(PrototypeValue.From(2d), BehaviorExpressions.Evaluate(reference, values));
        fixture = """{"topics":[{"folder":"Review"}]}""";
        Assert.Equal(PrototypeValue.From(0d), BehaviorExpressions.Evaluate(reference, values));
        var restored = JsonSerializer.Deserialize<BehaviorExpression>(JsonSerializer.Serialize<BehaviorExpression>(reference));
        Assert.True(DocumentStructuralEquality.Equal<BehaviorExpression>(reference, restored));
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Evaluate(reference with { Filter = new BehaviorControlReference(id) }, values));
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Evaluate(reference with { Filter = Lit("not Boolean") }, values));
    }

    [Fact]
    public void SelectedItemUsesExistingCollectionSourceAndTypedPath()
    {
        var collection = Guid.NewGuid();
        var reference = new BehaviorCollectionReference(collection, CollectionStateField.SelectedItem)
        { SelectedItemBinding = new([new DataProperty("title")], ExpectedType: DataExpectedType.String) };
        var types = Types with { Collection = id => id == collection, SingleSelection = id => id == collection };
        Assert.Equal(PrototypeValueType.String, BehaviorExpressions.Infer(reference, types));
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Infer(reference, types with { SingleSelection = _ => false }));
        Assert.Throws<BehaviorEvaluationException>(() => BehaviorExpressions.Infer(reference with { SelectedItemBinding = null }, types));
        var restored = JsonSerializer.Deserialize<BehaviorExpression>(JsonSerializer.Serialize<BehaviorExpression>(reference));
        Assert.True(DocumentStructuralEquality.Equal<BehaviorExpression>(reference, restored));
        Assert.Equal(PrototypeValue.From("story"), BehaviorExpressions.Evaluate(reference, Values with
        { Collection = r => r == reference ? PrototypeValue.From("story") : throw new InvalidOperationException() }));
    }

    [Fact]
    public void VariablesRequireUniqueNamesIdsAndCompatibleInitialValues()
    {
        var variable = new PrototypeVariable(Guid.NewGuid(), "counter", PrototypeValueType.Number, PrototypeValue.From(0d));
        PrototypeVariable.ValidateDefinitions([variable]);
        Assert.Throws<BehaviorEvaluationException>(() => PrototypeVariable.ValidateDefinitions([variable, variable with { Id = Guid.NewGuid() }]));
        Assert.Throws<BehaviorEvaluationException>(() => variable.ValidateValue(PrototypeValue.From("0")));
        Assert.Throws<BehaviorEvaluationException>(() => variable.ValidateValue(PrototypeValue.Null(PrototypeValueType.Number)));
        Assert.Equal(PrototypeValue.Null(PrototypeValueType.Number), (variable with { AllowNull = true }).ValidateValue(PrototypeValue.Null(PrototypeValueType.Number)));
    }
}
