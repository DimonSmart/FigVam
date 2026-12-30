using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Core.Tests;

public sealed class ComponentEnumReplacementTests
{
    private sealed class TestProfile : INodeProfile
    {
        public PortableUiProfileReference Identity => PortableUiProfileReference.Current;
        public bool SupportsPreviewEvent(string kind, FigVam.Domain.Preview.PreviewEvent @event) => false;
        public bool SupportsPreviewAction(FigVam.Domain.Preview.PreviewAction action) => false;
        public bool SupportsDemoValue(string kind) => false;
        public NodePropertyDefinition? GetProperty(string kind, string property) => null;
        public bool IsKnownKind(string kind) => kind is "container" or "leaf";
        public bool CanContainChildren(string kind) => kind == "container";
    }

    private static readonly INodeProfile Profile = new TestProfile();

    private static ComponentModel Model()
    {
        var root = Guid.NewGuid();
        var slot = Guid.NewGuid();
        var anchor = Guid.NewGuid();
        var content = Guid.NewGuid();
        var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "A reusable card", root,
            [new(Guid.NewGuid(), "Title", ComponentParameterType.Text, new ComponentText("Base"))],
            [new(Guid.NewGuid(), "Content", slot)], []);
        var structure = new DocumentStructure(Guid.NewGuid(), [], [new(Guid.NewGuid(), [root, anchor], new(800, 600))],
            [new(root, "container", [slot]), new(slot, "container", []), new(anchor, "container", [content]), new(content, "leaf", [])]);
        var instance = new ComponentInstance(anchor, definition.Id, null, new Dictionary<Guid, ComponentValue>(),
            new Dictionary<Guid, IReadOnlyList<Guid>> { [definition.Slots[0].Id] = [content] });
        return new(structure, [definition], [instance], [], []);
    }

    [Fact]
    public void ReplacementCannotNarrowAnEnumUsedByAnInstanceOverride()
    {
        var model = Model();
        var source = model.Definitions[0];
        var sourceParameter = source.Parameters[0] with
        {
            Type = ComponentParameterType.Enum,
            DefaultValue = new ComponentEnum("Large"),
            EnumValues = ["Small", "Large"]
        };
        var sourceSlot = source.Slots[0];
        source = source with { Parameters = [sourceParameter] };
        var targetParameter = sourceParameter with
        {
            Id = Guid.NewGuid(),
            DefaultValue = new ComponentEnum("Small"),
            EnumValues = ["Small"]
        };
        var targetSlot = sourceSlot with { Id = Guid.NewGuid(), ContainerNodeId = Guid.NewGuid() };
        var target = source with
        {
            Id = Guid.NewGuid(),
            Name = "Narrow enum replacement",
            RootNodeId = Guid.NewGuid(),
            Parameters = [targetParameter],
            Slots = [targetSlot]
        };
        var instance = model.Instances[0] with
        {
            ParameterOverrides = new Dictionary<Guid, ComponentValue>
            {
                [sourceParameter.Id] = new ComponentEnum("Large")
            }
        };
        var structure = model.Structure;
        model = model with
        {
            Structure = structure with
            {
                Screens = [structure.Screens[0] with { ChildIds = [.. structure.Screens[0].ChildIds, target.RootNodeId] }],
                Nodes = [.. structure.Nodes, new(target.RootNodeId, "container", [targetSlot.ContainerNodeId]),
                    new(targetSlot.ContainerNodeId, "container", [])]
            },
            Definitions = [source, target], Instances = [instance]
        };
        Assert.Empty(ComponentValidator.Validate(model, Profile));

        var mapping = new ComponentReplacement(target.Id,
            new Dictionary<Guid, Guid> { [sourceParameter.Id] = targetParameter.Id },
            new Dictionary<Guid, Guid> { [sourceSlot.Id] = targetSlot.Id },
            new Dictionary<Guid, Guid>());

        Assert.Throws<InvalidOperationException>(() => ComponentOperations.DeleteDefinition(model, source.Id, Profile, mapping));
        Assert.Equal(source.Id, model.Instances[0].DefinitionId);
        Assert.Equal(new ComponentEnum("Large"), model.Instances[0].ParameterOverrides[sourceParameter.Id]);
    }
}
