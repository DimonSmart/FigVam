using FigVam.Domain.Documents;

namespace FigVam.Application.Documents;

/// <summary>Deterministic application of persisted document events. Tombstones are handled separately by the journal.</summary>
public sealed class DocumentEventApplier(INodeProfile profile)
{
    public DocumentStructure Apply(DocumentStructure document, DocumentEvent @event, Guid documentId, bool validateIntermediate)
    {
        switch (@event)
        {
            case AssetAdded asset:
                document = asset.Apply(document);
                break;
            case GuidesEdited guides:
                document = guides.Patch.Apply(document)
                    ?? throw new InvalidDataException("Guided scenario preconditions failed during recovery.");
                break;
            case BatchApplied batch:
                document = batch.Patch.Apply(document)
                    ?? throw new InvalidDataException("Batch preconditions failed during recovery.");
                break;
            case HistoryCompensated compensation:
                document = compensation.Patch.Apply(document)
                    ?? throw new InvalidDataException("Compensation preconditions failed during recovery.");
                break;
            case VersionRestored restored:
                if (restored.Document.Id != documentId)
                    throw new InvalidDataException("Restored document identity mismatch.");
                if (validateIntermediate) Validate(restored.Document);
                document = restored.Document;
                break;
            case VersionSaved:
                break;
            case ScenarioChanged scenario:
                document = DocumentScenarioEditor.Set(document, scenario.ScenarioId, scenario.Scenario);
                break;
            case ScreenVariantChanged variant:
                document = variant.Operation == "DELETE_SCREEN_BREAKPOINT"
                    ? ScreenVariantEditor.Remove(document, variant.ScreenId, variant.Variant.Id)
                    : ScreenVariantEditor.Set(document, variant.ScreenId, variant.Variant);
                break;
            case NodeRepeaterSet repeater:
                document = DocumentStructureEditor.SetNodeRepeater(document, repeater.NodeId, repeater.Repeater);
                break;
            case NodeDataBindingSet binding:
                if (!document.Nodes.Any(n => n.Id == binding.NodeId)) throw new InvalidDataException("Binding node does not exist.");
                document = DocumentStructureEditor.SetNodeDataBinding(document, binding.NodeId, binding.Property, binding.Binding);
                break;
            case DatasetConnectorSet dataset:
                if (!document.Datasets.Any(d => d.Id == dataset.DatasetId)) throw new InvalidDataException("Dataset does not exist.");
                document = document with { Datasets = document.Datasets.Select(d => d.Id == dataset.DatasetId ? d with { ConnectorId = dataset.ConnectorId } : d).ToArray() };
                break;
            case DatasetRenamed dataset:
                if (!document.Datasets.Any(d => d.Id == dataset.DatasetId)) throw new InvalidDataException("Dataset does not exist.");
                document = document with { Datasets = document.Datasets.Select(d => d.Id == dataset.DatasetId ? d with { Name = dataset.Name } : d).ToArray() };
                break;
            case DatasetDeleted dataset:
                if (!document.Datasets.Any(d => d.Id == dataset.DatasetId)) throw new InvalidDataException("Dataset does not exist.");
                document = document with { Datasets = document.Datasets.Where(d => d.Id != dataset.DatasetId).ToArray() };
                break;
            case DatasetAdded dataset:
                document = document with { Datasets = [.. document.Datasets, dataset.Dataset] };
                break;
            case DatasetFixtureReplaced dataset:
                if (!document.Datasets.Any(d => d.Id == dataset.DatasetId)) throw new InvalidDataException("Dataset does not exist.");
                document = document with { Datasets = document.Datasets.Select(d => d.Id == dataset.DatasetId ? d with { FixtureJson = dataset.FixtureJson } : d).ToArray() };
                break;
            case TokenValueSet token:
                var existingToken = document.Tokens.FirstOrDefault(t => t.Id == token.TokenId);
                if (existingToken is null || !Enum.IsDefined(token.Theme) || token.Value is null)
                    throw new InvalidDataException("Token value event references an invalid token or theme.");
                var values = existingToken.Values.ToDictionary(v => v.Key, v => v.Value);
                values[token.Theme] = token.Value;
                document = document with { Tokens = document.Tokens.Select(t => t.Id == token.TokenId ? t with { Values = values } : t).ToArray() };
                break;
            case TokenRenamed token:
                if (!document.Tokens.Any(t => t.Id == token.TokenId) || !FigVam.Domain.Tokens.DesignTokenValidator.IsValidName(token.Name))
                    throw new InvalidDataException("Token rename event references an invalid token or name.");
                document = document with { Tokens = document.Tokens.Select(t => t.Id == token.TokenId ? t with { Name = token.Name } : t).ToArray() };
                break;
            case ComponentDefinitionDeleted deleted:
                document = deleted.Patch.Apply(document)
                    ?? throw new InvalidDataException("Component deletion preconditions failed during recovery.");
                break;
            case ComponentInstanceDetached detached:
                document = detached.Patch.Apply(document)
                    ?? throw new InvalidDataException("Detachment preconditions failed during recovery.");
                break;
            case ComponentInstanceInserted instance:
                document = DocumentStructureEditor.InsertComponentInstance(document, instance.ParentId, instance.Position, instance.Anchor, instance.Instance);
                break;
            case ComponentSlotAdded slot:
                document = DocumentStructureEditor.AddComponentSlot(document, slot.DefinitionId, slot.Slot);
                break;
            case ComponentSlotContentSet slot:
                document = DocumentStructureEditor.SetComponentSlotContent(document, slot.NodeId, slot.SlotId, slot.ContentNodeIds);
                break;
            case ComponentVariantAdded variant:
                document = DocumentStructureEditor.AddComponentVariant(document, variant.DefinitionId, variant.Variant);
                break;
            case ComponentInstanceVariantSet variant:
                document = DocumentStructureEditor.SetComponentInstanceVariant(document, variant.NodeId, variant.VariantId);
                break;
            case ComponentVariantParameterChangeSet parameter:
                document = DocumentStructureEditor.SetComponentVariantParameterChange(document, parameter.DefinitionId, parameter.VariantId, parameter.ParameterId, parameter.Value);
                break;
            case ComponentParameterDefaultSet parameter:
                document = DocumentStructureEditor.SetComponentParameterDefault(document, parameter.DefinitionId, parameter.ParameterId, parameter.Value);
                break;
            case ComponentParameterOverrideSet parameter:
                document = DocumentStructureEditor.SetComponentParameterOverride(document, parameter.NodeId, parameter.ParameterId, parameter.Value);
                break;
            case ComponentParameterAdded parameter:
                document = DocumentStructureEditor.AddComponentParameter(document, parameter.DefinitionId, parameter.Parameter, parameter.Binding);
                break;
            case ComponentDefinitionAdded component:
                document = document with { ComponentDefinitions = [.. document.ComponentDefinitions, component.Definition] };
                break;
            case TokensImported imported:
                document = document with { Tokens = [.. document.Tokens, .. imported.Tokens] };
                break;
            case TokenAdded token:
                document = document with { Tokens = document.Tokens.Append(token.Token).ToArray() };
                break;
            case TokenDeleted token:
                if (!document.Tokens.Any(t => t.Id == token.TokenId))
                    throw new InvalidDataException("Token delete event refers to a missing token.");
                document = document with { Tokens = document.Tokens.Where(t => t.Id != token.TokenId).ToArray() };
                if (validateIntermediate) Validate(document);
                break;
            case StyleUpserted style:
                document = document with { Styles = document.Styles.Any(item => item.Id == style.Style.Id)
                    ? document.Styles.Select(item => item.Id == style.Style.Id ? style.Style : item).ToArray()
                    : [.. document.Styles, style.Style] };
                if (validateIntermediate) Validate(document);
                break;
            case StyleDeleted style:
                if (!document.Styles.Any(item => item.Id == style.StyleId))
                    throw new InvalidDataException("Style event references a missing design style.");
                document = document with { Styles = document.Styles.Where(item => item.Id != style.StyleId).ToArray() };
                if (validateIntermediate) Validate(document);
                break;
            case NodePropertiesRemoved removed:
                var resetTarget = document.Nodes.FirstOrDefault(n => n.Id == removed.NodeId);
                if (resetTarget is null || removed.Properties is not { Count: > 0 } ||
                    removed.Properties.Any(property => !resetTarget.Properties.ContainsKey(property)))
                    throw new InvalidDataException("Style reset event has invalid node or properties.");
                document = document with { Nodes = document.Nodes.Select(n => n.Id == removed.NodeId
                    ? n with { Properties = n.Properties.RemoveRange(removed.Properties) } : n).ToArray() };
                if (validateIntermediate) Validate(document);
                break;
            case DocumentRenamed renamed:
                if (!DocumentNameValidator.IsValid(renamed.Name)) throw new InvalidDataException("Invalid document rename event.");
                document = document with { Name = renamed.Name };
                break;
            case PageRenamed page:
                if (!document.Pages.Any(p => p.Id == page.PageId) || !PageNameValidator.IsValid(page.Name)) throw new InvalidDataException("Invalid page rename event.");
                document = document with { Pages = document.Pages.Select(p => p.Id == page.PageId ? p with { Name = page.Name } : p).ToArray() };
                break;
            case PageDeleted page:
                document = DocumentStructureEditor.DeletePage(document, page.PageId);
                break;
            case ScreenDeleted screen:
                document = DocumentStructureEditor.DeleteScreen(document, screen.ScreenId);
                break;
            case PageAdded page:
                if (page.Name is not null && !PageNameValidator.IsValid(page.Name)) throw new InvalidDataException("Invalid page name in creation event.");
                document = document with { Pages = document.Pages.Append(new PageStructure(page.PageId, []) { Name = page.Name ?? "Page" }).ToArray() };
                break;
            case ScreenRenamed screen:
                if (!document.Screens.Any(s => s.Id == screen.ScreenId) || !ScreenNameValidator.IsValid(screen.Name)) throw new InvalidDataException("Invalid screen rename event.");
                document = document with { Screens = document.Screens.Select(s => s.Id == screen.ScreenId ? s with { Name = screen.Name } : s).ToArray() };
                break;
            case ScreenResized screen:
                if (!document.Screens.Any(s => s.Id == screen.ScreenId) || !ScreenDimensions.IsValid(screen.Dimensions)) throw new InvalidDataException("Invalid screen resize event.");
                document = document with { Screens = document.Screens.Select(s => s.Id == screen.ScreenId ? s with { Dimensions = screen.Dimensions } : s).ToArray() };
                break;
            case ScreenAdded screen:
                if (screen.Name is not null && !ScreenNameValidator.IsValid(screen.Name)) throw new InvalidDataException("Invalid screen name in creation event.");
                if (!document.Pages.Any(p => p.Id == screen.PageId))
                    throw new InvalidDataException("Screen event references a missing page.");
                document = DocumentStructureEditor.AddScreen(document, screen.PageId, screen.ScreenId, screen.Dimensions, screen.Name);
                break;
            case ScreenDuplicated duplicate:
                document = duplicate.Patch.Apply(document)
                    ?? throw new InvalidDataException("Screen duplication preconditions failed during recovery.");
                break;
            case NodeAdded node:
                if (node.Name is not null && !NodeMetadataValidator.IsValidName(node.Name)) throw new InvalidDataException("Invalid node name in creation event.");
                if (!document.Screens.Any(s => s.Id == node.ParentId) && !document.Nodes.Any(n => n.Id == node.ParentId))
                    throw new InvalidDataException("Node event references a missing parent.");
                document = DocumentStructureEditor.AddNode(document, node.ParentId, node.NodeId, node.Kind, node.Properties, node.Name, sharedTemplatePage: false);
                if (validateIntermediate && node.Properties is not null) Validate(document);
                break;
            case NodeNameSet name:
                if (!document.Nodes.Any(n => n.Id == name.NodeId) || !NodeMetadataValidator.IsValidName(name.Name))
                    throw new InvalidDataException("Invalid node name event.");
                document = document with { Nodes = document.Nodes.Select(n => n.Id == name.NodeId ? n with { Name = name.Name } : n).ToArray() };
                break;
            case NodeSemanticKeySet key:
                if (!document.Nodes.Any(n => n.Id == key.NodeId) || !NodeMetadataValidator.IsValidSemanticKey(key.SemanticKey))
                    throw new InvalidDataException("Invalid semantic key event.");
                document = document with { Nodes = document.Nodes.Select(n => n.Id == key.NodeId ? n with { SemanticKey = key.SemanticKey } : n).ToArray() };
                break;
            case NodePropertySet property:
                var target = document.Nodes.FirstOrDefault(n => n.Id == property.NodeId);
                if (target is null || NodePropertyValidator.Validate(PortableUiProfileResolver.Require(document.Profile, profile),
                    target.Kind, property.Property, property.Value) is not null)
                    throw new InvalidDataException("Property event references a missing node or invalid property value.");
                document = DocumentStructureEditor.SetNodeProperty(document, property.NodeId, property.Property, property.Value);
                break;
            case NodePropertiesSet properties:
                if (!document.Nodes.Any(n => n.Id == properties.NodeId))
                    throw new InvalidDataException("Properties event references a missing node.");
                document = DocumentStructureEditor.SetNodeProperties(document, properties.NodeId, properties.Properties);
                if (validateIntermediate) Validate(document);
                break;
            case NodeMoved move:
                if (!document.Nodes.Any(n => n.Id == move.NodeId) ||
                    (!document.Screens.Any(s => s.Id == move.TargetParentId) && !document.Nodes.Any(n => n.Id == move.TargetParentId)))
                    throw new InvalidDataException("Move event references a missing node or parent.");
                document = DocumentStructureEditor.MoveNode(document, move.NodeId, move.TargetParentId, move.Position);
                break;
            case NodeDeleted deleted:
                if (!document.Nodes.Any(n => n.Id == deleted.NodeId))
                    throw new InvalidDataException("Delete event references a missing node.");
                document = DocumentStructureEditor.DeleteNode(document, deleted.NodeId);
                break;
            default:
                throw new InvalidDataException("Invalid document event type or payload.");
        }
        return document;
    }

    public void Validate(DocumentStructure document)
    {
        ValidateProfile(document);
        if (document.Pages is null || document.Screens is null || document.Nodes is null ||
            document.Pages.Any(p => p is null || p.ScreenIds is null) ||
            document.Screens.Any(s => s is null || s.ChildIds is null) ||
            document.Nodes.Any(n => n is null || n.Kind is null || n.ChildIds is null) ||
            DocumentStructureValidator.Validate(document, profile).Count != 0)
            throw new InvalidDataException("Document structure is invalid.");
    }

    public void ValidateProfile(DocumentStructure document)
    {
        if (PortableUiProfileResolver.Validate(document.Profile, profile) is { } error)
            throw new PortableUiProfileException(error);
    }
}
