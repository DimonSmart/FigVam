using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Tokens;

namespace FigVam.Core.Tests;

public class PrototypeBehaviorSessionTests
{
    private static BehaviorLiteral Number(double value) => new(PrototypeValue.From(value));
    private static BehaviorLiteral Text(string value) => new(PrototypeValue.From(value));

    [Fact]
    public void VariableActionsAndConditionalNavigationAreSequentialAndSnapshotScoped()
    {
        var screen = Guid.NewGuid(); var next = Guid.NewGuid(); var button = Guid.NewGuid();
        var counter = new PrototypeVariable(Guid.NewGuid(), "counter", PrototypeValueType.Number, PrototypeValue.From(0d));
        var definition = new PreviewDefinition([new(screen, [button]), new(next, [])], [], [],
            [new(Guid.NewGuid(), screen, button, PreviewEvent.Click,
                [new SetVariable(counter.Id, new BehaviorBinary(BehaviorBinaryOperation.Add, new BehaviorVariableReference(counter.Id), Number(1))),
                 new ConditionalAction(new BehaviorBinary(BehaviorBinaryOperation.GreaterThanOrEqual, new BehaviorVariableReference(counter.Id), Number(2)),
                    [new Navigate(next)], [])])], new(screen, null, null, TokenTheme.Light, new(800, 600)))
            { Variables = [counter] };
        var first = PreviewSession.Start(definition);
        var independent = PreviewSession.Start(definition);
        var once = first.Trigger(button, PreviewEvent.Click);
        var twice = once.Trigger(button, PreviewEvent.Click);
        Assert.Equal(PrototypeValue.From(1d), once.VariableValues[counter.Id]);
        Assert.Equal(PrototypeValue.From(2d), twice.VariableValues[counter.Id]);
        Assert.Equal(next, twice.Selection.ScreenId);
        Assert.Equal("Else", once.ActionTrace.Single(a => a.Type == "if").Branch);
        Assert.Equal("Then", twice.ActionTrace.Single(a => a.Type == "if").Branch);
        Assert.Equal(new[] { "setVariable", "if", "navigate" }, twice.ActionTrace.Select(a => a.Type));
        Assert.Equal(once.VariableValues[counter.Id], twice.Back().VariableValues[counter.Id]);
        Assert.Equal(PrototypeValue.From(0d), twice.Reset().VariableValues[counter.Id]);
        Assert.Equal(PrototypeValue.From(0d), twice.RestartFlow().VariableValues[counter.Id]);
        Assert.Equal(PrototypeValue.From(0d), independent.VariableValues[counter.Id]);
        Assert.Equal(twice.VariableValues[counter.Id], twice.WithPresentation(TokenTheme.Dark, new(400, 300)).VariableValues[counter.Id]);
    }

    [Fact]
    public void ResetControlValueRestoresBindingWithoutCopyingOrResettingOtherState()
    {
        var screen = Guid.NewGuid(); var input = Guid.NewGuid(); var other = Guid.NewGuid();
        var reset = Guid.NewGuid(); var update = Guid.NewGuid(); var read = Guid.NewGuid();
        var source = new PrototypeVariable(Guid.NewGuid(), "source", PrototypeValueType.String, PrototypeValue.From("initial"));
        var result = new PrototypeVariable(Guid.NewGuid(), "result", PrototypeValueType.String, PrototypeValue.From(""));
        var definition = new PreviewDefinition([new(screen, [input, other, reset, update, read])], [], [],
            [new(Guid.NewGuid(), screen, reset, PreviewEvent.Click, [new ResetControlValue(input)]),
             new(Guid.NewGuid(), screen, update, PreviewEvent.Click, [new SetVariable(source.Id, Text("new source"))]),
             new(Guid.NewGuid(), screen, read, PreviewEvent.Click, [new SetVariable(result.Id, new BehaviorControlReference(input))])],
            new(screen, null, null, TokenTheme.Light, new(800, 600)))
        {
            Variables = [source, result],
            ValueKinds = new Dictionary<Guid, PreviewValueKind> { [input] = PreviewValueKind.String, [other] = PreviewValueKind.String },
            BoundValues = new Dictionary<Guid, BehaviorExpression> { [input] = new BehaviorVariableReference(source.Id) },
            EditableBoundValueIds = new HashSet<Guid> { input }
        };
        var original = PreviewSession.Start(definition).WithInput(input, "draft").WithInput(other, "unrelated");
        var independent = PreviewSession.Start(definition).WithInput(input, "independent");
        var changed = original.Trigger(read, PreviewEvent.Click);
        Assert.Equal(PrototypeValue.From("draft"), changed.VariableValues[result.Id]);
        var restored = changed.Trigger(reset, PreviewEvent.Click);
        Assert.DoesNotContain(input, restored.Values.Keys);
        Assert.Equal("unrelated", restored.Values[other]);
        Assert.Equal("draft", original.Values[input]);
        Assert.Equal("independent", independent.Values[input]);
        Assert.Equal(PrototypeValue.From("initial"), restored.Trigger(read, PreviewEvent.Click).VariableValues[result.Id]);
        var updated = restored.Trigger(update, PreviewEvent.Click).Trigger(reset, PreviewEvent.Click).Trigger(read, PreviewEvent.Click);
        Assert.Equal(PrototypeValue.From("new source"), updated.VariableValues[result.Id]);
        Assert.DoesNotContain(input, updated.Values.Keys);
        Assert.Equal("unrelated", updated.Values[other]);
    }

    [Fact]
    public void BindingConsistencyResetIsIsolatedBetweenOverlayInstancesAndHistory()
    {
        var main = Guid.NewGuid(); var overlay = Guid.NewGuid();
        var open = Guid.NewGuid(); var reset = Guid.NewGuid(); var input = Guid.NewGuid();
        var definition = new PreviewDefinition([new(main, [open]), new(overlay, [reset, input])], [], [],
            [new(Guid.NewGuid(), main, open, PreviewEvent.Click,
                [new OpenOverlay(overlay) { Configuration = new OverlayConfiguration { Modal = false } }]),
             new(Guid.NewGuid(), overlay, reset, PreviewEvent.Click, [new ResetControlValue(input)])],
            new(main, null, null, TokenTheme.Light, new(800, 600)))
            { ValueKinds = new Dictionary<Guid, PreviewValueKind> { [input] = PreviewValueKind.String } };
        var session = PreviewSession.Start(definition).Trigger(open, PreviewEvent.Click)
            .Trigger(open, PreviewEvent.Click, sourceSurfaceId: Guid.Empty);
        var first = session.OverlayInstances[0].Id;
        var second = session.OverlayInstances[1].Id;
        session = session.ForSurface(first).WithInput(input, "first").WithoutSurfaceScope();
        session = session.ForSurface(second).WithInput(input, "second").WithoutSurfaceScope();
        var restored = session.Trigger(reset, PreviewEvent.Click, sourceSurfaceId: first);
        Assert.DoesNotContain(input, restored.PublicValuesForSurface(first).Keys);
        Assert.Equal("second", restored.PublicValuesForSurface(second)[input]);
        Assert.Equal("first", session.PublicValuesForSurface(first)[input]);
        Assert.Equal(2, restored.OverlayInstances.Count);
        Assert.Equal("first", restored.Back().PublicValuesForSurface(first)[input]);
    }

    [Fact]
    public void SelectedItemFollowsStableKeyAndDiscardsOldDraft()
    {
        var screen = Guid.NewGuid(); var list = Guid.NewGuid(); var input = Guid.NewGuid(); var read = Guid.NewGuid();
        var dataset = Guid.NewGuid();
        var result = new PrototypeVariable(Guid.NewGuid(), "result", PrototypeValueType.String, PrototypeValue.From(""), AllowNull: true);
        var binding = new BehaviorCollectionReference(list, CollectionStateField.SelectedItem)
        { SelectedItemBinding = new([new DataProperty("title")], ExpectedType: DataExpectedType.String) };
        var address = new RuntimeCollectionAddress(dataset, [], [], "id");
        var info = new RepeaterCollectionInfo(list, true, CollectionSelectionMode.Single, 2, 2, 2, 0, null, null)
        { RuntimeAddress = address, SourceKeys = ["s:a", "s:b"], VisibleKeys = ["s:a", "s:b"], PageKeys = ["s:a", "s:b"], FilteredKeys = ["s:a", "s:b"] };
        var definition = new PreviewDefinition([new(screen, [list, input, read])], [], [dataset],
            [new(Guid.NewGuid(), screen, read, PreviewEvent.Click, [new SetVariable(result.Id, new BehaviorControlReference(input))])],
            new(screen, null, null, TokenTheme.Light, new(800, 600)))
        {
            DatasetFixtures = new Dictionary<Guid, string> { [dataset] = """[{"id":"a","title":"Alpha"},{"id":"b","title":"Beta"}]""" },
            Variables = [result], ValueKinds = new Dictionary<Guid, PreviewValueKind> { [input] = PreviewValueKind.String },
            BoundValues = new Dictionary<Guid, BehaviorExpression> { [input] = binding }, EditableBoundValueIds = new HashSet<Guid> { input },
            AuthoredCollectionViews = new Dictionary<Guid, CollectionView?> { [list] = new() { Selection = CollectionSelectionMode.Single } },
            CollectionContexts = new Dictionary<PreviewControlAddress, RepeaterCollectionInfo> { [new(Guid.Empty, list)] = info }
        };
        var session = PreviewSession.Start(definition);
        Assert.True(session.Trigger(read, PreviewEvent.Click).VariableValues[result.Id].IsNull);
        var first = session.WithCollectionSelection(list, CollectionSelectionMode.Single, "s:a");
        Assert.Equal(PrototypeValue.From("Alpha"), first.Trigger(read, PreviewEvent.Click).VariableValues[result.Id]);
        var draft = first.WithInput(input, "draft");
        var second = draft.WithCollectionSelection(list, CollectionSelectionMode.Single, "s:b");
        Assert.DoesNotContain(input, second.Values.Keys);
        Assert.Equal(PrototypeValue.From("Beta"), second.Trigger(read, PreviewEvent.Click).VariableValues[result.Id]);
        Assert.Equal("draft", draft.Values[input]);
        Assert.True(second.WithCollectionSelection(list, CollectionSelectionMode.Single, null)
            .Trigger(read, PreviewEvent.Click).VariableValues[result.Id].IsNull);
    }

    [Fact]
    public void ModalFormCanInsertIntoOpeningCollectionWithoutUnlockingItsControls()
    {
        var main = Guid.NewGuid(); var form = Guid.NewGuid(); var list = Guid.NewGuid();
        var open = Guid.NewGuid(); var input = Guid.NewGuid(); var save = Guid.NewGuid();
        var dataset = Guid.NewGuid();
        var address = new RuntimeCollectionAddress(dataset, [], [], "id");
        var info = new RepeaterCollectionInfo(list, true, CollectionSelectionMode.None, 1, 1, 1, 0, null, null)
        { RuntimeAddress = address, SourceKeys = ["s:a"], VisibleKeys = ["s:a"], PageKeys = ["s:a"], FilteredKeys = ["s:a"] };
        var definition = new PreviewDefinition([new(main, [list, open]), new(form, [input, save])], [], [dataset],
            [new(Guid.NewGuid(), main, open, PreviewEvent.Click, [new OpenOverlay(form) { Configuration = new() { Modal = true } }]),
             new(Guid.NewGuid(), form, save, PreviewEvent.Click,
                [new CollectionAction(list, CollectionActionOperation.InsertItem)
                 { Changes = [new([new DataProperty("id")], Text("b")), new([new DataProperty("title")], new BehaviorControlReference(input))] }, new CloseOverlay()])],
            new(main, null, null, TokenTheme.Light, new(800, 600)))
        {
            DatasetFixtures = new Dictionary<Guid, string> { [dataset] = """[{"id":"a","title":"Alpha"}]""" },
            ValueKinds = new Dictionary<Guid, PreviewValueKind> { [input] = PreviewValueKind.String },
            CollectionContexts = new Dictionary<PreviewControlAddress, RepeaterCollectionInfo> { [new(Guid.Empty, list)] = info }
        };
        var initial = PreviewSession.Start(definition);
        var modal = initial.Trigger(open, PreviewEvent.Click);
        var surface = Assert.Single(modal.OverlayInstances).Id;
        Assert.Throws<InvalidOperationException>(() => modal.Trigger(open, PreviewEvent.Click, sourceSurfaceId: Guid.Empty));
        modal = modal.ForSurface(surface).WithInput(input, "Beta").WithoutSurfaceScope();
        var saved = modal.Trigger(save, PreviewEvent.Click, sourceSurfaceId: surface);
        Assert.Empty(saved.OverlayInstances);
        Assert.Equal("Beta", saved.RuntimeDatasets.Read(new(address, "s:b")).GetProperty("title").GetString());
        Assert.Equal(1, initial.RuntimeDatasets.Count(address));
        Assert.Equal(1, saved.Back().RuntimeDatasets.Count(address));
    }

    [Fact]
    public void InvalidLaterActionDoesNotPublishAnyEarlierAssignment()
    {
        var screen = Guid.NewGuid(); var button = Guid.NewGuid();
        var counter = new PrototypeVariable(Guid.NewGuid(), "counter", PrototypeValueType.Number, PrototypeValue.From(0d));
        var definition = new PreviewDefinition([new(screen, [button])], [], [],
            [new(Guid.NewGuid(), screen, button, PreviewEvent.Click,
                [new SetVariable(counter.Id, Number(5)),
                 new SetVariable(counter.Id, new BehaviorBinary(BehaviorBinaryOperation.Divide, Number(1), Number(0)))])],
            new(screen, null, null, TokenTheme.Light, new(800, 600))) { Variables = [counter] };
        var session = PreviewSession.Start(definition);
        var error = Assert.Throws<BehaviorEvaluationException>(() => session.Trigger(button, PreviewEvent.Click));
        Assert.Equal("BEHAVIOR_DIVISION_BY_ZERO", error.Code);
        Assert.Equal(PrototypeValue.From(0d), session.VariableValues[counter.Id]);
        Assert.False(session.CanGoBack);
    }

    [Fact]
    public void EventValueIsCapturedAndProtectedControlsCannotBeRead()
    {
        var screen = Guid.NewGuid(); var input = Guid.NewGuid();
        var variable = new PrototypeVariable(Guid.NewGuid(), "text", PrototypeValueType.String, PrototypeValue.From(""));
        var definition = new PreviewDefinition([new(screen, [input])], [], [],
            [new(Guid.NewGuid(), screen, input, PreviewEvent.Change,
                [new SetDemoValue(input, "programmatic"), new SetVariable(variable.Id, new BehaviorEventReference())])],
            new(screen, null, null, TokenTheme.Light, new(800, 600))) { Variables = [variable],
                ValueKinds = new Dictionary<Guid, PreviewValueKind> { [input] = PreviewValueKind.String } };
        var changed = PreviewSession.Start(definition).WithInput(input, "user").Trigger(input, PreviewEvent.Change);
        Assert.Equal("programmatic", changed.Values[input]);
        Assert.Equal(PrototypeValue.From("user"), changed.VariableValues[variable.Id]);
        Assert.Throws<InvalidOperationException>(() => PreviewSession.Start(definition with { SensitiveTextInputs = new HashSet<Guid> { input } }));
    }

    [Fact]
    public void ClosingOneConfiguredOverlayDoesNotCloseItsSibling()
    {
        var main = Guid.NewGuid(); var overlay = Guid.NewGuid();
        var open = Guid.NewGuid(); var close = Guid.NewGuid(); var input = Guid.NewGuid();
        var definition = new PreviewDefinition([new(main, [open]), new(overlay, [close, input])], [], [],
            [new(Guid.NewGuid(), main, open, PreviewEvent.Click,
                [new OpenOverlay(overlay) { Configuration = new OverlayConfiguration { Modal = false } }]),
             new(Guid.NewGuid(), overlay, close, PreviewEvent.Click, [new CloseOverlay()])],
            new(main, null, null, TokenTheme.Light, new(800, 600)))
            { ValueKinds = new Dictionary<Guid, PreviewValueKind> { [input] = PreviewValueKind.String } };
        var session = PreviewSession.Start(definition).Trigger(open, PreviewEvent.Click)
            .Trigger(open, PreviewEvent.Click, sourceSurfaceId: Guid.Empty);
        var first = session.OverlayInstances[0].Id;
        var second = session.OverlayInstances[1].Id;
        Assert.Throws<InvalidOperationException>(() => session.WithInput(input, "ambiguous"));
        session = session.ForSurface(first).WithInput(input, "first").WithoutSurfaceScope();
        session = session.ForSurface(second).WithInput(input, "second").WithoutSurfaceScope();
        var closed = session.Trigger(close, PreviewEvent.Click, sourceSurfaceId: first);
        Assert.Equal(second, Assert.Single(closed.OverlayInstances).Id);
        Assert.Equal("second", closed.PublicValuesForSurface(second)[input]);
        Assert.Equal("first", session.PublicValuesForSurface(first)[input]);
    }

    [Fact]
    public void NestedActionsResolveComponentLocalControlTargetsAtRuntime()
    {
        var screen = Guid.NewGuid(); var source = Guid.NewGuid(); var occurrence = Guid.NewGuid(); var trigger = Guid.NewGuid();
        var scenario = new PreviewScenario(Guid.NewGuid(), screen, trigger, PreviewEvent.Click,
            [new ConditionalAction(new BehaviorLiteral(PrototypeValue.From(true)), [new SetDemoValue(source, "local")], [])]);
        var definition = new PreviewDefinition([new(screen, [source, occurrence, trigger])], [], [], [scenario],
            new(screen, null, null, TokenTheme.Light, new(800, 600)))
        {
            ValueKinds = new Dictionary<Guid, PreviewValueKind> { [source] = PreviewValueKind.String, [occurrence] = PreviewValueKind.String },
            ControlReferenceScopes = new Dictionary<Guid, IReadOnlyDictionary<Guid, Guid>>
            {
                [trigger] = new Dictionary<Guid, Guid> { [source] = occurrence }
            }
        };
        var session = PreviewSession.Start(definition).WithInput(source, "original");
        var changed = session.Trigger(trigger, PreviewEvent.Click);
        Assert.Equal("original", changed.Values[source]);
        Assert.Equal("local", changed.Values[occurrence]);
    }

    [Fact]
    public void DatasetOperationsReuseExistingBindingSemantics()
    {
        var binding = new DataBinding([new DataProperty("items")], DataOperation.Count);
        Assert.Equal(PrototypeValue.From(3d), PrototypeBehavior.ReadDataset("{\"items\":[1,2,3]}", binding));
        Assert.Throws<BehaviorEvaluationException>(() => PrototypeBehavior.ReadDataset("{}", binding));
    }
    [Fact]
    public void RepeatedVariableChangesDoNotReevaluateIndependentDatasetExpressions()
    {
        const int bindingCount = 128;
        const int interactions = 1000;
        var variable = Guid.NewGuid(); var dataset = Guid.NewGuid();
        var keys = Enumerable.Range(0, bindingCount).Select(_ => (Guid.Empty, Guid.NewGuid(), "text")).ToArray();
        var independent = new BehaviorDatasetReference(dataset, new DataBinding([], DataOperation.Count));
        var dependent = new BehaviorVariableReference(variable);
        var cache = new BehaviorEvaluationCache();
        var counter = 0d; var datasetReads = 0;
        var context = new BehaviorValueContext(_ => PrototypeValue.From(counter), _ => throw new InvalidOperationException(),
            (_, _) => { datasetReads++; return PrototypeValue.From(2d); });
        for (var i = 0; i < interactions; i++)
        {
            counter = i;
            Assert.Equal(PrototypeValue.From(counter), cache.Evaluate(keys[0], dependent, context));
            foreach (var key in keys.Skip(1))
                Assert.Equal(PrototypeValue.From(2d), cache.Evaluate(key, independent, context));
        }
        Assert.Equal(bindingCount - 1, datasetReads);
    }

    [Fact]
    public void BindingCacheReusesIndependentResultsAndDoesNotReadInactiveBranches()
    {
        var variable = Guid.NewGuid(); var dataset = Guid.NewGuid(); var key = (Guid.Empty, Guid.NewGuid(), "text");
        var flag = true; var reads = 0;
        var expression = new BehaviorIf(new BehaviorVariableReference(variable),
            new BehaviorDatasetReference(dataset, new DataBinding([], DataOperation.Count)), Number(0));
        var context = new BehaviorValueContext(_ => PrototypeValue.From(flag), _ => throw new InvalidOperationException(),
            (_, _) => { reads++; return PrototypeValue.From(2d); });
        var cache = new BehaviorEvaluationCache();
        Assert.Equal(PrototypeValue.From(2d), cache.Evaluate(key, expression, context));
        Assert.Equal(PrototypeValue.From(2d), cache.Evaluate(key, expression, context));
        Assert.Equal(1, reads);
        flag = false;
        Assert.Equal(PrototypeValue.From(0d), cache.Evaluate(key, expression, context));
        Assert.Equal(1, reads);
    }
}
