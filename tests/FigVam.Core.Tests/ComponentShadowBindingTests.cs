using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Tokens;

namespace FigVam.Core.Tests;

public sealed class ComponentShadowBindingTests
{
    [Theory]
    [InlineData("shadow")]
    [InlineData("innerShadow")]
    public void TypedShadowReferenceResolvesDefaultVariantAndExplicitOverride(string property)
    {
        DesignToken Shadow(string name, byte light, byte dark) => new(Guid.NewGuid(), name, TokenType.Shadow,
            new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = new LiteralTokenValue(new ShadowValue(0, 3, 5, 0, new(light, 0, 0))),
                [TokenTheme.Dark] = new LiteralTokenValue(new ShadowValue(0, 3, 5, 0, new(dark, 0, 0)))
            });
        var normal = Shadow("Normal", 20, 40);
        var hover = Shadow("Hover", 70, 90);
        var custom = Shadow("Custom", 120, 140);
        var wrong = new DesignToken(Guid.NewGuid(), "Not a shadow", TokenType.Color,
            new Dictionary<TokenTheme, TokenExpression>
            {
                [TokenTheme.Light] = new LiteralTokenValue(new ColorValue(1, 2, 3)),
                [TokenTheme.Dark] = new LiteralTokenValue(new ColorValue(4, 5, 6))
            });
        var root = Guid.NewGuid(); var button = Guid.NewGuid(); var instance = Guid.NewGuid();
        var source = Guid.NewGuid(); var screen = Guid.NewGuid();
        var parameter = new ComponentParameter(Guid.NewGuid(), "Shadow", ComponentParameterType.TokenReference,
            new ComponentToken(normal.Id), TokenType.Shadow);
        var variant = new ComponentVariant(Guid.NewGuid(), "Hover", ComponentVariantKind.Hover, null,
            new Dictionary<Guid, ComponentValue> { [parameter.Id] = new ComponentToken(hover.Id) });
        var definition = new ComponentDefinition(Guid.NewGuid(), "Card", "", root, [parameter], [], [variant])
        { Bindings = [new(parameter.Id, button, property)] };
        var structure = new DocumentStructure(Guid.NewGuid(), [new(Guid.NewGuid(), [source, screen])],
            [new(source, [root], new(320, 240)), new(screen, [instance], new(320, 240))],
            [new(root, "Frame", [button]), new(button, "Button", []), new(instance, "Frame", [])]);
        var authored = new ComponentInstance(instance, definition.Id, null,
            new Dictionary<Guid, ComponentValue>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
        var model = new ComponentModel(structure, [definition], [authored], [normal, hover, custom, wrong], []);
        var profile = new VisualNodeProfile();
        Assert.Empty(ComponentValidator.Validate(model, profile));
        NodePropertyValue Effective(ComponentModel current) => ComponentOperations.Resolve(current, instance, profile)
            .Nodes.Single(n => n.Id == button).Properties[property];

        Assert.Equal(new NodeTokenValue(normal.Id), Effective(model));
        model = model with { Instances = [authored with { VariantId = variant.Id }] };
        Assert.Equal(new NodeTokenValue(hover.Id), Effective(model));
        model = model with { Instances = [model.Instances[0] with
        { ParameterOverrides = new Dictionary<Guid, ComponentValue> { [parameter.Id] = new ComponentToken(custom.Id) } }] };
        Assert.Equal(new NodeTokenValue(custom.Id), Effective(model));
        Assert.False(structure.Nodes.Single(n => n.Id == button).Properties.ContainsKey(property));

        // A valid token with a different type may not enter the contract.
        var invalid = model with { Instances = [model.Instances[0] with
        { ParameterOverrides = new Dictionary<Guid, ComponentValue> { [parameter.Id] = new ComponentToken(wrong.Id) } }] };
        Assert.NotEmpty(ComponentValidator.Validate(invalid, profile));
        Assert.Throws<InvalidOperationException>(() => Effective(invalid));
        // A color parameter cannot be bound directly to a Shadow target either.
        var incompatible = model with
        {
            Definitions = [definition with
            { Parameters = [parameter with { TokenType = TokenType.Color, DefaultValue = new ComponentToken(wrong.Id) }], Variants = [] }],
            Instances = [authored]
        };
        Assert.Contains(ComponentValidator.Validate(incompatible, profile),
            d => d.Code == "incompatible-binding-type" && d.Property == property);
    }
}
