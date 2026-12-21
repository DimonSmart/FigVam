using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

// Builds a real compatible owner in the temporary document. All role resolution,
// hit testing, functional state and rendering remain in the existing Preview engine.
internal static class ComponentPlaygroundTemplate
{
    internal sealed record Result(string Code, DocumentStructure? Document = null,
        IReadOnlyList<StructureError>? Diagnostics = null);

    internal static Result Create(DocumentStructure source, ComponentDefinition definition, NodeStructure root,
        NodeStructure anchor, PageStructure page, ScreenStructure screen, string kind,
        ComponentPlaygroundStart configuration, IReadOnlyDictionary<Guid, ComponentValue> overrides, INodeProfile profile)
    {
        var contract = ControlTemplateContracts.All.FirstOrDefault(c => c.ControlKind == kind);
        if (contract is null || !profile.IsKnownKind(kind)) return new("PLAYGROUND_TEMPLATE_SOURCE_NOT_SUPPORTED");
        var roles = definition.ControlTemplate?.Roles;
        var selectedRole = configuration.TemplateRole;
        var tab = kind == "TabControl";
        if (!tab)
        {
            if (roles is null) return new("INVALID_PLAYGROUND_CONFIGURATION");
            var fullErrors = ControlTemplateContracts.ValidateRoles(contract, definition, source.Nodes, roles);
            var choices = new List<string>();
            if (fullErrors.Count == 0) choices.Add("Full");
            if (roles.Count == 1)
            {
                var role = roles.Values.Single();
                if (ControlTemplateContracts.ValidateRoles(contract, definition, source.Nodes, roles, role).Count == 0)
                    choices.Add(role);
            }
            if (selectedRole is null)
            {
                if (choices.Count > 1) return new("PLAYGROUND_TEMPLATE_ROLE_REQUIRED");
                selectedRole = choices.SingleOrDefault();
            }
            if (selectedRole is null || !choices.Contains(selectedRole))
                return new("INVALID_PLAYGROUND_TEMPLATE", Diagnostics: fullErrors.Select(e =>
                    new StructureError(e.Code, e.ObjectId, e.ReferenceId, e.Message, e.Property)).ToArray());
        }
        else
        {
            if (selectedRole is not (null or "Header" or "IndividualHeader"))
                return new("INVALID_PLAYGROUND_TEMPLATE");
            // Automatic tab templates use the shared header, not the header's own
            // Content-sized geometry for the synthetic TabControl owner.
            selectedRole ??= "Header";
        }

        var existing = ComponentVisualProjection.DemoAssignment(source, definition.Id);
        var bindings = existing?.ContextBindings.Where(p => contract.Context.ContainsKey(p.Value)).ToDictionary()
            ?? definition.Parameters.Where(p => contract.Context.TryGetValue(p.Name, out var type) && type == p.Type)
                .ToDictionary(p => p.Id, p => p.Name);
        if (overrides.Keys.Any(bindings.ContainsKey)) return new("PLAYGROUND_CONTEXT_PARAMETER_READ_ONLY");
        var states = existing?.StateVariants.ToDictionary(v => v.State, v => v.VariantId) ?? [];
        // Without an existing assignment, only the explicitly typed built-in
        // variant kinds have a known state meaning. Never infer custom variants by name.
        if (existing is null)
            foreach (var variant in definition.Variants)
            {
                ControlVisualState? state = variant.Kind switch
                {
                    ComponentVariantKind.Default => ControlVisualState.Default,
                    ComponentVariantKind.Hover => ControlVisualState.Hover,
                    ComponentVariantKind.Disabled => ControlVisualState.Disabled,
                    ComponentVariantKind.Selected => ControlVisualState.Selected,
                    _ => null
                };
                if (state is { } flag && (flag & ~contract.States) == 0) states[flag] = variant.Id;
            }
         var assignment = new ControlTemplateAssignment(definition.Id, bindings,
            states.Select(p => new ControlTemplateVariant(p.Key, p.Value)).ToArray());
        var use = new ControlTemplateUse(assignment, overrides);
        var owner = ComponentVisualProjection.CreateDemoControl(anchor,
            selectedRole is null or "Full" ? root : new NodeStructure(anchor.Id, kind, []), kind, profile);
        var document = source with
        {
            Pages = [.. source.Pages, page], Screens = [.. source.Screens, screen],
            Nodes = [.. source.Nodes, owner]
        };
        try
        {
            if (tab)
            {
                document = TabControlDocument.Initialize(document, owner.Id);
                var tabs = document.Nodes.Single(n => n.Id == owner.Id).TabControl!;
                var items = tabs.Tabs.Select((item, index) => selectedRole == "IndividualHeader" && index != 1
                    ? item : item with { HeaderParameters = overrides, HeaderTemplate = selectedRole == "IndividualHeader" ? assignment : null }).ToArray();
                var configurationTabs = tabs with { Tabs = items, HeaderTemplate = selectedRole == "IndividualHeader" ? tabs.HeaderTemplate : assignment };
                return new("OK", TabControlDocument.SetDefinition(document, owner.Id, configurationTabs));
            }
            if (selectedRole == "Full")
                return new("OK", document with { Nodes = document.Nodes.Select(n => n.Id == owner.Id
                    ? n with { ControlTemplate = new(use, new Dictionary<string, ControlTemplateUse>()) } : n).ToArray() });

            // Materialize the product's standard full template only in this
            // temporary context, then replace precisely the requested role.
            var seed = DefaultNumericTemplate.StableId(owner.Id, "playground-standard");
            document = kind switch
            {
                "NumericInput" => DefaultNumericTemplate.CreateEditableCopy(document, owner.Id, seed, profile),
                "Button" => DefaultButtonTemplate.CreateEditableCopy(document, owner.Id, seed, profile),
                "TextInput" => DefaultTextInputTemplate.CreateEditableCopy(document, owner.Id, seed, profile),
                _ when ControlTemplateContracts.IsToggle(kind) => DefaultToggleTemplate.CreateEditableCopy(document, owner.Id, seed, profile),
                _ when ControlTemplateContracts.IsRange(kind) => DefaultRangeTemplate.CreateEditableCopy(document, owner.Id, seed, profile),
                _ when ControlTemplateContracts.IsDisclosure(kind) => DefaultDisclosureTemplate.CreateEditableCopy(document, owner.Id, seed, profile),
                _ => throw new InvalidOperationException("No standard full template for this control.")
            };
            var standard = document.Nodes.Single(n => n.Id == owner.Id).ControlTemplate!;
            var standardDefinition = document.ComponentDefinitions.Single(d => d.Id == standard.Full.Assignment.DefinitionId);
            if (!standardDefinition.ControlTemplate!.Roles.Values.Contains(selectedRole!))
                return new("PLAYGROUND_TEMPLATE_ROLE_UNAVAILABLE");
            return new("OK", document with { Nodes = document.Nodes.Select(n => n.Id == owner.Id
                ? n with { ControlTemplate = standard with { PartTemplates = new Dictionary<string, ControlTemplateUse> { [selectedRole!] = use } } } : n).ToArray() });
        }
        catch (InvalidOperationException)
        {
            return new("INVALID_PLAYGROUND_TEMPLATE");
        }
    }
}
