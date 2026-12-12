using FigVam.Domain.Documents;
using FigVam.Domain.Preview;

namespace FigVam.Server.Tests;

public class RuntimeDatasetStateTests
{
    private static readonly Guid Dataset = Guid.NewGuid();
    private const string Fixture = """{"users":[{"id":"a","name":"Amir","profile":{"active":true}},{"id":"b","name":"Nora","profile":{"active":false}}],"folders":[{"id":"left","files":[{"id":"index","name":"old"}]},{"id":"right","files":[{"id":"index","name":"other"}]}]}""";
    private static RuntimeDatasetState Start() => new(new Dictionary<Guid, string> { [Dataset] = Fixture });
    private static RuntimeCollectionAddress Users => new(Dataset, [], [new DataProperty("users")], "id");
    private static RuntimeCollectionAddress Files(string folder) => new(Dataset,
        [new RuntimeCollectionParent([new DataProperty("folders")], "id", "s:" + folder)], [new DataProperty("files")], "id");
    private static RuntimeItemAddress User(string key) => new(Users, "s:" + key);
    private static RuntimeFieldChange Name(string name) => new([new DataProperty("name")], PrototypeValue.From(name));

    [Fact]
    public void UpdatesAreIsolatedAndResetRestoresAuthoredFixture()
    {
        var first = Start();
        var second = first.Update([User("a")], [Name("Changed"), new([new DataProperty("profile"), new DataProperty("active")], PrototypeValue.From(false))]);
        Assert.Equal("Amir", first.Read(User("a")).GetProperty("name").GetString());
        Assert.Equal("Changed", second.Read(User("a")).GetProperty("name").GetString());
        Assert.False(second.Read(User("a")).GetProperty("profile").GetProperty("active").GetBoolean());
        Assert.Equal("Nora", second.Read(User("b")).GetProperty("name").GetString());
        Assert.Equal(Fixture, second.Reset(Dataset).Fixture(Dataset));
        Assert.Equal(Fixture, Start().Fixture(Dataset));
    }

    [Fact]
    public void FailedMultiRecordAndMultiFieldUpdatesDoNotPublishPartialChanges()
    {
        var state = Start();
        var error = Assert.Throws<BehaviorEvaluationException>(() => state.Update([User("a"), User("missing")], [Name("Changed")]));
        Assert.Equal("ITEM_NOT_FOUND", error.Code);
        error = Assert.Throws<BehaviorEvaluationException>(() => state.Update([User("a")],
            [Name("Changed"), new([new DataProperty("id")], PrototypeValue.From("x"))]));
        Assert.Equal("ITEM_KEY_IMMUTABLE", error.Code);
        error = Assert.Throws<BehaviorEvaluationException>(() => state.Update([User("a")],
            [Name("Changed"), new([new DataProperty("name")], PrototypeValue.From(true))]));
        Assert.Equal("ITEM_VALUE_TYPE_MISMATCH", error.Code);
        Assert.Equal(Fixture, state.Fixture(Dataset));
    }

    [Fact]
    public void InsertGeneratesAStableKeyAndRemoveDoesNotAffectOtherRecords()
    {
        var state = Start();
        var inserted = state.Insert(Users, new Dictionary<string, PrototypeValue> { ["name"] = PrototypeValue.From("New") });
        Assert.StartsWith("s:", inserted.Key);
        var target = new RuntimeItemAddress(Users, inserted.Key);
        Assert.Equal("New", inserted.State.Read(target).GetProperty("name").GetString());
        var removed = inserted.State.Remove([target, User("a")]);
        Assert.Equal("Nora", removed.Read(User("b")).GetProperty("name").GetString());
        Assert.Equal("ITEM_NOT_FOUND", Assert.Throws<BehaviorEvaluationException>(() => removed.Read(target)).Code);
        Assert.Equal(Fixture, state.Fixture(Dataset));
    }

    [Fact]
    public void NestedKeysAreScopedAndDuplicateDestinationRejectsMoveAtomically()
    {
        var left = new RuntimeItemAddress(Files("left"), "s:index");
        var right = new RuntimeItemAddress(Files("right"), "s:index");
        var state = Start().Update([left], [Name("renamed")]);
        Assert.Equal("other", state.Read(right).GetProperty("name").GetString());
        Assert.Equal("DUPLICATE_ITEM_KEY", Assert.Throws<BehaviorEvaluationException>(() => state.Move(left, right.Collection)).Code);
        Assert.Equal("renamed", state.Read(left).GetProperty("name").GetString());
        var moved = state.Remove([right]).Move(left, right.Collection);
        Assert.Equal("renamed", moved.Read(right).GetProperty("name").GetString());
        Assert.Equal("ITEM_NOT_FOUND", Assert.Throws<BehaviorEvaluationException>(() => moved.Read(left)).Code);
    }

    [Fact]
    public void MoveWithinCollectionUsesStableBeforeKey()
    {
        var moved = Start().Move(User("b"), Users, "s:a");
        using var json = System.Text.Json.JsonDocument.Parse(moved.Fixture(Dataset)!);
        Assert.Equal("b", json.RootElement.GetProperty("users")[0].GetProperty("id").GetString());
    }
}
