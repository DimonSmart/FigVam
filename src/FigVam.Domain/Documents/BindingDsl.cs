using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;

namespace FigVam.Domain.Documents;

public sealed class BindingDslException(string message) : InvalidOperationException(message);

// A compact authoring codec. Only the compiled existing model and Match are persisted.
public static class BindingDsl
{
    public const int MaxLength = 16384;
    public sealed record Parsed(string Source, string? Name, IReadOnlyList<DataPathSegment> Path, BindingMatch? Match, DataExpectedType? ExpectedType = null);

    public static Parsed Parse(string text, NodePropertyDefinition target)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength) throw new BindingDslException("Binding text is missing or too long.");
        return new Parser(text, target).Read();
    }

    public static string Format(string source, Guid? id, IReadOnlyList<DataPathSegment>? path, BindingMatch? match, DataExpectedType? expectedType = null)
    {
        var root = source + (id is Guid value ? "[" + JsonSerializer.Serialize(value.ToString("D")) + "]" : "");
        foreach (var segment in path ?? []) root += segment switch
        {
            DataProperty p => "[" + JsonSerializer.Serialize(p.Name) + "]",
            DataIndex i => $"[{i.Index}]",
            _ => throw new BindingDslException("Unsupported path segment.")
        };
        if (expectedType is not null) root += ":" + expectedType.Value;
        return FormatMatch(root, match);
    }

    private static string FormatMatch(string root, BindingMatch? match) => match is null ? root
        : root + " { " + string.Join(", ", match.Cases.Select(c => Literal(c.When) + ": " + Literal(c.Value)))
            + ", else: " + Literal(match.Otherwise) + " }";

    private static string Literal(NodePropertyValue? value) => value switch
    {
        null => "none",
        NodeStringValue s => JsonSerializer.Serialize(s.Value), NodeEnumValue e => JsonSerializer.Serialize(e.Value),
        NodeNumberValue n => n.Value.ToString("R", CultureInfo.InvariantCulture), NodeBooleanValue b => b.Value ? "true" : "false",
        NodeAssetValue a => "@asset:" + a.AssetId.ToString("D"), NodeTokenValue t => "@token:" + t.TokenId.ToString("D"),
        NodeStyleValue s => "@style:" + s.StyleId.ToString("D"),
        NodeColorValue c => JsonSerializer.Serialize($"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}{c.Alpha:X2}"),
        _ => throw new BindingDslException("Unsupported match literal.")
    };

    public static DocumentStructure Apply(DocumentStructure document, INodeProfile profile, Guid nodeId, string property, string text)
    {
        var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId) ?? throw new BindingDslException("Target node does not exist.");
        if (ComponentParameterDataBindings.TryParse(property, out var parameterId))
        {
            var instance = document.ComponentInstances.FirstOrDefault(i => i.NodeId == nodeId);
            var parameter = document.ComponentDefinitions.FirstOrDefault(d => d.Id == instance?.DefinitionId)?.Parameters.FirstOrDefault(p => p.Id == parameterId)
                ?? throw new BindingDslException("Public parameter does not exist.");
            var parameterType = ParameterType(parameter);
            if (parameterType is null) throw new BindingDslException("Unsupported dynamic public parameter type.");
            var parameterTarget = new NodePropertyDefinition(parameterType.Value);
            var input = Parse(text, parameterTarget);
            if (input.Match is not null) throw new BindingDslException("Map a public parameter inside its component; bind its input directly.");
            var binding = DataPath(input, parameterTarget);
            BehaviorExpression expression = input.Source switch
            {
                "dataset" => new BehaviorDatasetReference(ResolveName(document.Datasets, d => d.Id, d => d.Name, input.Name!).Id, binding),
                "item" => new BehaviorItemReference(binding),
                _ => throw new BindingDslException("A public instance parameter requires an external dataset or item source.")
            };
            return document with { Nodes = document.Nodes.Select(n => n.Id == nodeId ? n with { PrototypeBindings = n.PrototypeBindings.SetItem(property, expression) } : n).ToArray() };
        }
        var target = profile.GetProperty(node.Kind, property) ?? throw new BindingDslException("Unsupported target property.");
        var parsed = Parse(text, target);
        if (parsed.Source == "param")
        {
            var owners = Owners(document, nodeId);
            if (owners.Length != 1) throw new BindingDslException("param requires a node inside one component definition.");
            var owner = owners[0];
            var parameter = ResolveName(owner.Parameters, p => p.Id, p => p.Name, parsed.Name!);
            var (changed, error) = ComponentContractEditing.Apply(document, profile, new ComponentContractEdit
            { Action = "set-binding", DefinitionId = owner.Id, NodeId = nodeId, Property = property, TargetId = parameter.Id, Match = parsed.Match });
            return changed ?? throw new BindingDslException(error?.Message ?? "Invalid component binding.");
        }
        if (parsed.Source == "dataset")
        {
            var dataset = ResolveName(document.Datasets, d => d.Id, d => d.Name, parsed.Name!);
            var binding = new NodeDataBinding(dataset.Id, DataPath(parsed, target)) { Match = parsed.Match };
            if (NodeDataBindingEvaluator.Validate(document, node, property, binding, profile) is { } invalid) throw new BindingDslException(invalid.Message);
            if (NodeDataBindingEvaluator.Evaluate(document, node, property, binding, profile).Diagnostic is { } diagnostic) throw new BindingDslException(diagnostic.Message);
            return DocumentStructureEditor.SetNodeDataBinding(document, nodeId, property, binding);
        }
        if (parsed.Source == "item")
        {
            var nodes = document.Nodes.ToDictionary(n => n.Id);
            // Find the nearest template that owns the node, without passing a nested collection boundary.
            var owners = document.Nodes.Where(n => n.Repeater is { } r && ContainsTemplateNode(nodes, r.TemplateNodeId, nodeId)).ToArray();
            if (owners.Length != 1) throw new BindingDslException("item requires a node in one repeater item template.");
            var owner = owners[0]; var config = owner.Repeater!;
            var next = config with { Bindings = [..config.Bindings.Where(b => b.NodeId != nodeId || b.Property != property),
                new RepeaterItemBinding(nodeId, property, DataPath(parsed, target)) { Match = parsed.Match }] };
            return document with { Nodes = document.Nodes.Select(n => n.Id == owner.Id ? n with { Repeater = next } : n).ToArray() };
        }
        throw new BindingDslException("Use param, dataset or item as the source; existing structured expressions remain available.");
    }

    public static NodePropertyType? ParameterType(ComponentParameter parameter) => parameter.Type switch
    {
        ComponentParameterType.Text or ComponentParameterType.Enum => NodePropertyType.String,
        ComponentParameterType.Bool => NodePropertyType.Boolean, ComponentParameterType.Number => NodePropertyType.Number,
        ComponentParameterType.Asset => NodePropertyType.Asset, _ => null
    };

    public static IReadOnlyDictionary<string, string> Describe(DocumentStructure document, Guid nodeId, INodeProfile? profile = null) =>
        EditorBindings(document, nodeId, profile).ToDictionary(p => p.Key, p => FormatMatch(p.Value.Source, p.Value.Match), StringComparer.Ordinal);

    public sealed record EditorBinding(string Source, BindingMatch? Match);

    public static IReadOnlyDictionary<string, EditorBinding> EditorBindings(DocumentStructure document, Guid nodeId, INodeProfile? profile = null)
    {
        var result = new Dictionary<string, EditorBinding>(StringComparer.Ordinal);
        var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return result;
        DataExpectedType? ExplicitType(string property, DataBinding data, BindingMatch? match) =>
            match is null && (profile?.GetProperty(node.Kind, property) is not { } target ||
            NodeDataBindingEvaluator.ExpectedTypes(target).FirstOrDefault() != data.ExpectedType) ? data.ExpectedType : null;
        foreach (var binding in document.ComponentDefinitions.SelectMany(d => d.Bindings).Where(b => b.NodeId == nodeId))
            result[binding.Property] = new(Format("param", binding.ParameterId, null, null), binding.Match);
        foreach (var (property, binding) in node.DataBindings.Where(b => b.Value.Binding.Operation == DataOperation.Value))
            result[property] = new(Format("dataset", binding.DatasetId, binding.Binding.Path, null, ExplicitType(property, binding.Binding, binding.Match)), binding.Match);
        foreach (var binding in document.Nodes.SelectMany(n => n.Repeater?.Bindings ?? []).Where(b => b.NodeId == nodeId && b.Binding.Operation == DataOperation.Value))
            result[binding.Property] = new(Format("item", null, binding.Binding.Path, null, ExplicitType(binding.Property, binding.Binding, binding.Match)), binding.Match);
        foreach (var (property, expression) in node.PrototypeBindings.Where(p => ComponentParameterDataBindings.IsParameter(p.Key)))
        {
            if (expression is BehaviorDatasetReference { Filter: null, Binding.Operation: DataOperation.Value } data)
                result[property] = new(Format("dataset", data.DatasetId, data.Binding.Path, null, data.Binding.ExpectedType), null);
            else if (expression is BehaviorItemReference { Parent: false, UseBindingContext: null or false, Binding.Operation: DataOperation.Value } item)
                result[property] = new(Format("item", null, item.Binding.Path, null, item.Binding.ExpectedType), null);
        }
        return result;
    }

    public static DocumentStructure? Remove(DocumentStructure document, INodeProfile profile, Guid nodeId, string property)
    {
        var node = document.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return null;
        if (node.DataBindings.ContainsKey(property)) return DocumentStructureEditor.SetNodeDataBinding(document, nodeId, property, null);
        var definition = document.ComponentDefinitions.FirstOrDefault(d => d.Bindings.Any(b => b.NodeId == nodeId && b.Property == property));
        if (definition is not null)
        {
            var binding = definition.Bindings.Single(b => b.NodeId == nodeId && b.Property == property);
            var (changed, error) = ComponentContractEditing.Apply(document, profile, new ComponentContractEdit
            { Action = "remove-binding", DefinitionId = definition.Id, TargetId = binding.ParameterId, NodeId = nodeId, Property = property });
            return changed ?? throw new BindingDslException(error?.Message ?? "Invalid binding removal.");
        }
        var owner = document.Nodes.FirstOrDefault(n => n.Repeater?.Bindings.Any(b => b.NodeId == nodeId && b.Property == property) == true);
        if (owner?.Repeater is not { } config) return null;
        var next = config with { Bindings = config.Bindings.Where(b => b.NodeId != nodeId || b.Property != property).ToArray() };
        return document with { Nodes = document.Nodes.Select(n => n.Id == owner.Id ? n with { Repeater = next } : n).ToArray() };
    }

    public static IReadOnlyList<ComponentParameter> ParameterSources(DocumentStructure document, Guid nodeId)
        => Owners(document, nodeId).SelectMany(d => d.Parameters).ToArray();

    private static ComponentDefinition[] Owners(DocumentStructure document, Guid nodeId)
    {
        var nodes = document.Nodes.ToDictionary(n => n.Id);
        return document.ComponentDefinitions.Where(d => ComponentValidator.Descendants(nodes, d.RootNodeId).Contains(nodeId)).ToArray();
    }

    private static bool ContainsTemplateNode(IReadOnlyDictionary<Guid, NodeStructure> nodes, Guid root, Guid id)
    {
        var pending = new Stack<Guid>(); var seen = new HashSet<Guid>(); pending.Push(root);
        while (pending.TryPop(out var next) && seen.Count <= nodes.Count)
        {
            if (next == id) return true;
            if (!seen.Add(next) || !nodes.TryGetValue(next, out var node) || node.Repeater is not null) continue;
            foreach (var child in node.ChildIds) pending.Push(child);
        }
        return false;
    }

    private static T ResolveName<T>(IEnumerable<T> values, Func<T, Guid> id, Func<T, string> name, string input)
    {
        var matches = Guid.TryParse(input, out var guid) ? values.Where(v => id(v) == guid).ToArray() : values.Where(v => name(v) == input).ToArray();
        return matches.Length == 1 ? matches[0] : throw new BindingDslException("The source name or ID is missing or ambiguous.");
    }

    private static DataBinding DataPath(Parsed binding, NodePropertyDefinition target)
    {
        var expected = binding.ExpectedType ?? (binding.Match?.Cases[0].When switch
        {
            NodeStringValue => DataExpectedType.String, NodeNumberValue => DataExpectedType.Number, NodeBooleanValue => DataExpectedType.Boolean,
            _ => NodeDataBindingEvaluator.ExpectedTypes(target).FirstOrDefault()
        });
        return new(binding.Path, DataOperation.Value, expected);
    }

    private sealed class Parser(string text, NodePropertyDefinition target)
    {
        private int index;
        private BindingDslException Error(string message) => new($"{message} At character {index + 1}.");
        private void Skip() { while (index < text.Length && char.IsWhiteSpace(text[index])) index++; }
        private bool Take(char c) { Skip(); if (index >= text.Length || text[index] != c) return false; index++; return true; }
        private void Need(char c) { if (!Take(c)) throw Error($"Expected '{c}'."); }
        private string Word()
        {
            Skip(); int start = index;
            if (index >= text.Length || !(char.IsLetter(text[index]) || text[index] == '_')) throw Error("Expected a name.");
            index++; while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_')) index++;
            return text[start..index];
        }
        private string Quoted()
        {
            Skip(); int start = index; Need('"');
            while (index < text.Length)
            {
                char c = text[index++];
                if (c == '\\' && index < text.Length) { index++; continue; }
                if (c != '"') continue;
                try { return JsonSerializer.Deserialize<string>(text[start..index])!; }
                catch (JsonException) { throw Error("Invalid quoted string."); }
            }
            throw Error("Unterminated quoted string.");
        }
        private string Name() { if (Take('.')) return Word(); Need('['); var value = Quoted(); Need(']'); return value; }
        public Parsed Read()
        {
            var source = Word();
            if (source is not ("param" or "dataset" or "item")) throw Error("Expected param, dataset or item.");
            var name = source == "item" ? null : Name();
            var path = new List<DataPathSegment>();
            if (source != "param")
                while (true)
                {
                    if (Take('.')) path.Add(new DataProperty(Word()));
                    else if (Take('['))
                    {
                        Skip();
                        if (index < text.Length && text[index] == '"') path.Add(new DataProperty(Quoted()));
                        else
                        {
                            var start = index; while (index < text.Length && char.IsAsciiDigit(text[index])) index++;
                            if (!int.TryParse(text[start..index], out var n)) throw Error("Expected a nonnegative array index or quoted property.");
                            path.Add(new DataIndex(n));
                        }
                        Need(']');
                    }
                    else break;
                    if (path.Count > DataBindingEvaluator.MaxPathSegments) throw Error("Path is too long.");
                }
            DataExpectedType? expectedType = null;
            if (Take(':'))
            {
                if (source == "param" || !Enum.TryParse<DataExpectedType>(Word(), ignoreCase: false, out var parsedType) || !Enum.IsDefined(parsedType))
                    throw Error("Expected a valid data source type.");
                expectedType = parsedType;
            }
            BindingMatch? match = null;
            if (Take('{'))
            {
                var cases = ImmutableArray.CreateBuilder<BindingMatchCase>();
                while (true)
                {
                    Skip();
                    if (text.AsSpan(index).StartsWith("else", StringComparison.Ordinal))
                    {
                        if (Word() != "else") throw Error("Expected else."); Need(':'); var otherwise = Result(); Need('}');
                        if (cases.Count == 0) throw Error("Match requires cases before else.");
                        match = new(cases.ToImmutable(), otherwise); break;
                    }
                    var key = Scalar(); Need(':'); cases.Add(new(key, Result())); Need(',');
                    if (cases.Count > BindingMatch.MaxCases) throw Error("Too many match cases.");
                }
            }
            Skip(); if (index != text.Length) throw Error("Unexpected input.");
            return new(source, name, path.ToArray(), match, expectedType);
        }
        private NodePropertyValue Scalar()
        {
            Skip(); if (index < text.Length && text[index] == '"') return new NodeStringValue(Quoted());
            var start = index;
            while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] is not (':' or ',' or '}')) index++;
            var word = text[start..index];
            if (word == "true" || word == "false") return new NodeBooleanValue(word == "true");
            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) return new NodeNumberValue(number);
            throw Error("Expected a quoted string, number or Boolean.");
        }
        private NodePropertyValue? Result()
        {
            Skip();
            if (text.AsSpan(index).StartsWith("none", StringComparison.Ordinal))
            { if (Word() != "none") throw Error("Expected none."); return null; }
            if (Take('@'))
            {
                int start = index;
                while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] is not (',' or '}')) index++;
                var reference = text[start..index].Split(':', 2);
                var kind = reference.Length == 2 ? reference[0] : target.Type switch
                { NodePropertyType.Asset => "asset", NodePropertyType.StyleReference => "style", _ when target.TokenType is not null => "token", _ => "" };
                if (!Guid.TryParse(reference[^1], out var id) || id == Guid.Empty) throw Error("Expected a resource GUID.");
                return kind switch { "asset" => new NodeAssetValue(id), "style" => new NodeStyleValue(id), "token" => new NodeTokenValue(id), _ => throw Error("Specify asset, style or token reference kind.") };
            }
            var scalar = Scalar();
            if (scalar is NodeStringValue s)
            {
                if (target.Type == NodePropertyType.Enum) return new NodeEnumValue(s.Value);
                if (target.Type == NodePropertyType.Color)
                    return NodeDataBindingEvaluator.ConvertValue(target, JsonSerializer.SerializeToElement(s.Value)) ?? throw Error("Expected a hexadecimal color.");
            }
            return scalar;
        }
    }
}
