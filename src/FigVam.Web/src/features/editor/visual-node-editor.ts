import { t as translate } from "../../i18n/language";
import { isTypographyField } from '../../core/tokens/token-model';
import { typographyProperties } from '../../ui/typography-editor';
import { borderNumber, isBorderProperty } from '../../ui/border-editor';
import { resolveStyleSample, resolveStyleField, expandStyleFields, type DesignStyle } from '../styles/style-values';
import { anchor, automaticParent, positioned, planConstraintChange, type ConstraintField } from '../../canvas/parent-constraints';
import { gridValue, gridPlacementFits, planTrackChange, type GridAxis, type TrackChange } from '../../canvas/grid-edit';
import { prepareNodeOperation, type Command, type Body, type NodeEdit } from './node-command';
import { createDocumentCommand, classifyCommandFailure, type DocumentCommandOperation } from '../../api/document-commands';
import { toApiNodeProperties } from '../../api/command-value-contracts';
import type { components } from '../../api/schema.generated';
type ComponentDefinition=components['schemas']['ComponentDefinition'];
type ComponentValue=components['schemas']['ComponentValue'];
import type { ComponentPlacement } from '../../canvas/component-placement';
import type { ApiClient } from '../../api/api-client';
import { ApiError } from '../../api/api-client';
import { aborted, errorMessage } from '../../api/decode';
import { alignment, grouping, ungrouping, copyAppearance, pasteAppearance, pasteVariantAppearance, commonPropertyEligible, commonPropertyEdit, type VisualAction, type AlignAction, type AppearanceClipboard } from './visual-tools';
import type { TabInspectorProps } from './tab-inspector';
import type { ControlTemplateInspectorProps } from './control-template-inspector';
import type { ComponentInspectorProps } from './component-instance-inspector';
import type { CommonField } from './visual-editor-views';
import { proportionalSize, inheritedLock, selectionRoots } from '../../canvas/visual-geometry';
import type { CanvasModel, CanvasNode, CanvasKind, NodeProperties, PropertyDefinitions } from '../../canvas/canvas-model';
import type { NodePropertyValue, ResolvableValue, Theme } from '../../core/tokens/token-model';
import type { RawValue, PropertyModel, ControlDefinition } from '../../ui/property-control-contract';

interface Context {usageTarget?:import('../components/catalog').Usage|null;authoringRoot?:string|null;authoringVariant?:string|null;documentId:string|null;documentRole:string|null;revision:number|null;screen:string|null;variantId:string|null;selection?:{id:string;name?:string|null;kind:string}|null;selectedIds?:readonly string[];selectionIntent:number;navigationEpoch:number;token:string|null;theme:Theme}
interface Target extends Context {documentId:string;screen:string;revision:number;nodeId:string}
interface Model extends PropertyModel {baseProperties?:ReadonlyMap<string,NodeProperties>;styles?:ReadonlyMap<string,DesignStyle>;authoringDefinition?:ComponentDefinition;nodes:ReadonlyMap<string,CanvasNode>;kinds:ReadonlyMap<string,CanvasKind & {kind:string}>;overridden?:ReadonlyMap<string,ReadonlySet<string>>}
interface CommandSelection {intent:number;nodeIds:readonly string[]}
interface Options {openDataset?(id:string):void;openPlayground?:ComponentInspectorProps['openPlayground'];findComponentUsages?(id:string,mode?:import('../components/catalog').UsageMode):void;createSelectionComponent?():void;decorateAuthoring?(ids:readonly string[],slots:readonly {id:string;name:string}[]):void;decorateInstanceSlot?(nodeId:string|null,name:string|null,regions:readonly {left:number;top:number;width:number;height:number}[]):void;selectAuthoringVariant?(id:string|null,name:string):void;models:ReturnType<typeof createPropertyFieldModels>;request:ApiClient;getContext():Context;readModel():Promise<Model>;getCanvasModel():CanvasModel|null;canGroup?():boolean;synchronize(revision:number,isCurrent:()=>boolean):Promise<boolean>;selectCommandResult(nodeIds:readonly string[]):void;closeInaccessibleDocument(status:number):void;previewProperties?(target:Target,properties:NodeProperties):void;onDrawingToolsChanged?(kinds:readonly string[]):void;removeSelection?():void;openTemplate?(rootId:string,sample?:number):void}
interface Draft {linkedSize?:boolean;values:Map<string,RawValue>;error:string;status:string;coordinateParentId?:string}
interface Palette extends Draft {kind:string;parent:string|null|undefined;selectionId?:string}
interface Field extends ValueField {signature:string;valueSignature?:string;hasValue?:boolean;lastRaw?:RawValue}
interface EditValue {raw:RawValue;value:NodePropertyValue;changes?:NodeEdit[]}
interface Automatic {common:boolean;target:Target;fields:Map<string,EditValue>;due:number;rejected:boolean}
interface Operation {completion?:Promise<void>;key:string;command:Command|'component-authoring';state:'ready'|'pending'|'uncertain'|'sync';mutation?:DocumentCommandOperation;draft:Draft;documentId:string;screen:string;selection?:CommandSelection;body:Body & {commandId:string};auto?:boolean;sent:Map<string,EditValue>;canvas?:boolean;settlePreview?:((confirmed:boolean)=>void)|null}
const retryable=(op:Operation|undefined)=>op?.state==='uncertain'||op?.state==='sync';
interface GeometryCommand {nodeId:string;expectedParentId:string;expectedRevision:number;properties:NodeProperties}
function propertyValue(value:ResolvableValue|undefined):NodePropertyValue|undefined{
  if(!value)return undefined;
  switch(value.type){case 'richText':case 'fills':case 'effects':case 'color':case 'shadow':case 'linearGradient':case 'path':case 'string':case 'enum':case 'boolean':case 'asset':case 'style':case 'token':return value;case 'number':return {type:'number',value:value.value};case 'typography':if('value' in value)return value;}
  return undefined;
}
function definitionValue(value:unknown):unknown{return value&&typeof value==='object'&&'value' in value?value.value:undefined;}
import { createNodeValueSpec, createValueField, styleReferenceChoices, propertyLabel, shadowPreset, gradientPreset, type ValueField, type EditKind } from '../../ui/property-value';
import { inspectorGroups, inspectorSections, instanceInspectorFields } from '../../ui/inspector-schema';
import { createPropertyFieldModels, type FieldPresentation } from '../../ui/property-layout';

const canEdit = (role:string|null) => role === 'Owner' || role === 'Editor';
const sameRaw = (left:RawValue|undefined, right:RawValue|undefined) => JSON.stringify(left) === JSON.stringify(right);
const draft=():Draft=>({values:new Map<string,RawValue>(),error:'',status:''});
const paletteDraft=():Palette=>({...draft(),kind:'',parent:null});
const scopeKey = (context:Context) => context.documentId && context.screen && Number.isSafeInteger(context.revision) ?
  `${context.documentId}:${context.screen}` : null;

export function createVisualNodeEditor({
  models, request, getContext, readModel, getCanvasModel, synchronize, selectCommandResult, closeInaccessibleDocument, previewProperties = () => {}, onDrawingToolsChanged = () => {}, removeSelection, openTemplate, selectAuthoringVariant, decorateAuthoring, decorateInstanceSlot, createSelectionComponent, findComponentUsages, openPlayground, openDataset
}:Options) {
  let optionalOpen=false,optionalHidden=true,addDisabled=true,paletteBlocked=true;
  const textStyledFields = new Set<string>(typographyProperties);
  const borderStyledFields = new Set(['borderColor', 'borderWidth', 'cornerRadius', 'borderPattern', 'radiusTopLeft', 'radiusTopRight', 'radiusBottomRight', 'radiusBottomLeft']);
  const operations=new Map<string,Operation>(),paletteDrafts=new Map<string,Palette>(),inspectorDrafts=new Map<string,Draft>(),canvasDrafts=new Map<string,Draft>();
  let context:Context=getContext(),model:Model|null=null,modelKey:string|null=null,resolvedModelKey:string|null=null,modelScope:string|null=null,loadedKey:string|undefined,loadError='',queued=false;
  let palette:Palette|undefined,inspector:Draft|undefined,node:CanvasNode|undefined,paletteFields=new Map<string,Field>(),paletteOptionalFields=new Map<string,Field>(),inspectorFields=new Map<string,Field>();
  let paletteControlKey:string|null=null,inspectorControlKey:string|null|undefined=null;
  let loadingFocus:{id:string;key:string|undefined}|null=null;
  const automatic=new Map<Draft,Automatic>();
  let commonFields:CommonField[]=[],commonKey='';
  let commonInstances:{key:string;restricted:boolean;controller:AbortController}|undefined;
  let nodeClipboard:{documentId:string;nodeIds:string[];revision:number}|null=null;
  let appearanceClipboard:{documentId:string;properties:AppearanceClipboard}|null=null;
  let applyTimer:ReturnType<typeof setTimeout>|undefined;

  // Each entry owns a captured target and validated snapshots, not DOM references.
  // New input remains editable while a previous snapshot awaits acknowledgement.
  function gridEditModel():CanvasModel|null {
    const current=getContext(),drawing=getCanvasModel();
    if(drawing&&drawing.revision===current.revision)return drawing;
    // The inspector remains usable for repairing a document whose layout has
    // diagnostics and therefore no drawable reference boxes.
    if(!model||resolvedModelKey!==modelKey||current.revision===null||!current.screen||
      current.documentId!==context.documentId||current.revision!==context.revision||current.screen!==context.screen||current.variantId!==context.variantId)return null;
    return {screen:current.screen,revision:current.revision,theme:current.theme,nodes:model.nodes,
      orderedNodes:[...model.nodes.values()],kinds:model.kinds,boxes:new Map(),tokens:model.tokens};
  }
  function scheduleApply(state:Draft,name:string,field:ValueField|undefined,immediate=false,previewOnly=false) {
    if(!node)return;
    let entry=automatic.get(state);
    if (!entry) {
      const current = getContext();
      if(!current.documentId||!current.screen||current.revision===null)return;
      entry={common:(current.selectedIds?.length??0)>1,target:{...current,documentId:current.documentId,screen:current.screen,revision:current.revision,nodeId:node.id},fields:new Map(),due:0,rejected:false};
      automatic.set(state, entry);
    }
    const result = field?.validate(false);
    const value=propertyValue(result?.value);
    if(field&&state.values.has(name)&&value!==undefined&&!result?.error){
      const changes=entry.common&&model?commonPropertyEdit(model,entry.target.selectedIds??[],name,value):undefined;
      entry.fields.set(name,{raw:field.read(),value,changes});
    }else entry.fields.delete(name);
    entry.rejected = false;
    if(!entry.common)previewProperties(entry.target, Object.fromEntries([...entry.fields].map(([key, item]) => [key, item.value])));
    entry.due = previewOnly ? Infinity : Date.now() + (immediate ? 0 : 500);
    planApply();
  }

  function planApply() {
    clearTimeout(applyTimer);
    const current = getContext();
    if (!current.documentId || !canEdit(current.documentRole)) return;
    const ready = [...automatic.entries()].filter(([, entry]) =>
      entry.fields.size && Number.isFinite(entry.due) && !entry.rejected && entry.target.token === current.token &&
      entry.target.documentId === current.documentId &&
      ![...operations.values()].some(op => op.documentId === entry.target.documentId));
    if (!ready.length) return;
    applyTimer = setTimeout(pumpApply, Math.max(0, Math.min(...ready.map(([, entry]) => entry.due)) - Date.now()));
  }

  function commonEdits(entry:Automatic):NodeEdit[] {
    const {target}=entry;
    const merged=new Map<string,NodeEdit>();
    for(const {changes} of entry.fields.values()){
      if(!changes?.length)return [];
      for(const change of changes){
        const previous=merged.get(change.nodeId);
        merged.set(change.nodeId,{...previous,...change,properties:{...previous?.properties,...change.properties},
          ...(target.variantId?{screenId:target.screen,variantId:target.variantId}:{})});
      }
    }
    return [...merged.values()];
  }

  function pumpApply() {
    const current = getContext();
    if (!current.documentId || !canEdit(current.documentRole)) return;
    for (const [state, entry] of automatic) {
      const target = entry.target;
      if (!entry.fields.size || entry.rejected || entry.due > Date.now() || target.token !== current.token ||
          [...operations.values()].some(op => op.documentId === target.documentId)) continue;
      if (current.documentId !== target.documentId) continue;
      const sent = new Map(entry.fields);
      const properties = Object.fromEntries([...sent].map(([name, item]) => [name, item.value]));
      if(['gridRow','gridColumn','gridRowSpan','gridColumnSpan'].some(name=>Object.hasOwn(properties,name))){
        const drawing=gridEditModel(),selected=drawing?.nodes.get(target.nodeId);
        if(current.documentId!==target.documentId||!drawing||drawing.revision!==current.revision||!selected||!gridPlacementFits(drawing,selected,properties)){
          entry.rejected=true;state.error=translate("Недопустимая область Grid или устаревшая геометрия.");updateControls();continue;
        }
      }
      const expectedRevision = Number.isSafeInteger(current.revision)
        ? current.revision : target.revision;
      const body = target.variantId
        ? { screenId: target.screen, variantId: target.variantId, nodeId: target.nodeId, expectedRevision, properties }
        : { nodeId: target.nodeId, properties, expectedParentId: Object.hasOwn(properties, 'x') || Object.hasOwn(properties, 'y') ? state.coordinateParentId : undefined };
      const key=scopeKey(target);if(!key)continue;
      const changes:NodeEdit[]=entry.common?commonEdits(entry):[{action:'set',nodeId:target.nodeId,properties}];
      if(!changes.length||changes.length>128){
        entry.rejected=true;state.error=translate("Изменение несовместимо с ограничениями выбранных элементов.");updateControls();continue;
      }
      let translated:NodeEdit[]|null=entry.common?changes:null;
      if(target.authoringRoot){
        const sameComponent=current.authoringRoot===target.authoringRoot&&current.authoringVariant===target.authoringVariant;
        translated=sameComponent?authoringEdits(changes,current):null;
      }
      if(target.authoringRoot&&!translated){entry.rejected=true;state.error=translate("Изменение не разрешено в этом варианте или контекст компонента изменился.");updateControls();continue;}
      const op:Operation= { key, command: translated?'edit-nodes':target.variantId ? 'set-screen-variant-properties' : 'set-node-properties',
        state: 'ready', draft: state, documentId: target.documentId, screen: target.screen,
        body: { commandId: crypto.randomUUID(), ...body,...(translated?{expectedRevision,operations:translated}:{}) }, auto: true, sent };
      operations.set(key, op);
      send(op);
    }
    // A new edit or completed operation will wake blocked entries; do not spin.
  }

  function cancelField(state:Draft,name:string,baseline:RawValue):RawValue {
    const sent=[...operations.values()].find(op=>op.auto&&op.draft===state)?.sent.get(name);
    const queued=automatic.get(state)?.fields;
    if(sent){
      state.values.set(name,sent.raw);
      queued?.set(name,sent);
      return sent.raw;
    }
    state.values.delete(name);
    queued?.delete(name);
    return baseline;
  }

  function finishApply(state:Draft|undefined){
    if(!state)return;
    const entry=automatic.get(state);
    if (!entry || entry.rejected) return;
    if (entry.due === Infinity) return;
    entry.due = 0;
    planApply();
  }

  function refresh() {
    if (queued) return;
    queued = true;
    queueMicrotask(() => {
      queued = false;
      context = getContext();
      if(model && model.theme !== context.theme) model = {...model, theme:context.theme};
      const scope = scopeKey(context);
      const key = scope && `${scope}:${context.revision}:${context.variantId ?? "base"}:${context.navigationEpoch}:${context.authoringRoot??""}:${context.authoringVariant??""}`;
      const selectionId = context.selection?.id;
      // UI identity follows selection, not the document revision.
      const visual=selectionId?getCanvasModel()?.nodes.get(selectionId):undefined;
      const placementKey=visual&&visual.designComponentOwnerId===selectionId?JSON.stringify([...instanceInspectorFields].map(name=>visual?.properties[name])):'';
      const renderKey = `${scope}:${context.variantId ?? "base"}:${selectionId}:${context.selectedIds?.join(',')}:${context.documentRole}:${context.navigationEpoch}:${context.theme}:${context.authoringRoot??""}:${context.authoringVariant??""}:${placementKey}`;
      if (modelKey !== key) load(key, scope);
      if (loadedKey !== renderKey) {
        loadedKey = renderKey;
        render();
      } else updateControls();
    });
  }

  function load(key:string|null,scope=scopeKey(context)) {
    modelKey = key;
    loadError = '';
    if (scope !== modelScope) {
      modelScope = scope;
      model = null;
      resolvedModelKey = null;
      paletteFields = new Map(); paletteOptionalFields = new Map(); inspectorFields = new Map();
      paletteControlKey = inspectorControlKey = null;
      commonFields = [];
      commonKey = '';
    }
    if (!key) return;
    // A new pinned snapshot is loaded without blanking the existing inspector.
    readModel().then(result => {
      if (modelKey !== key) return;
      model = {...result, theme:context.theme};
      resolvedModelKey = key;
      render();
    }).catch(error => {
      if (modelKey !== key || aborted(error)) return;
      if (error instanceof ApiError && (error.status===403||error.code==='DOCUMENT_NOT_FOUND')) {
        closeInaccessibleDocument(error.status);
        return;
      }
      loadError=errorMessage(error)|| translate("Не удалось загрузить профиль и свойства.");
      updateControls();
    });
  }

  function render() {
    const focus = document.activeElement?.id;
    if (!model && focus) loadingFocus = { id: focus, key: loadedKey };
    const scope = scopeKey(context), selected = context.selection;
    const editable = canEdit(context.documentRole);
    if (scope && !paletteDrafts.has(scope)) paletteDrafts.set(scope, paletteDraft());
    palette=scope?paletteDrafts.get(scope):undefined;
    node=selected?model?.nodes.get(selected.id):undefined;
    const definition=node?model?.kinds.get(node.kind):undefined;
    const selectedIds=context.selectedIds??[];
    const selectionKey=selectedIds.length>1?[...selectedIds].sort().join(','):node?.id;
    const key = node && `${scope}:${context.variantId ?? "base"}:${context.authoringVariant??""}:${selectionKey}`;
    if (key && !inspectorDrafts.has(key)) inspectorDrafts.set(key, draft());
    inspector=key?inspectorDrafts.get(key):undefined;
    if(model?.kinds.size&&editable&&palette&&context.screen) {
      const kinds = [...model.kinds.keys()];
      if (!model.kinds.has(palette.kind)) palette.kind=kinds[0]??'';
      if (palette.selectionId !== selected?.id) {
        palette.selectionId = selected?.id;
        palette.parent = selected?.id;
      }
      renderRequiredFields();
    }
    if (inspectorControlKey !== key) {
      inspectorFields = new Map();
      inspectorControlKey = key;
    }
    inspectorFields = renderFields(models.inspector, definition?.properties, node?.properties,
      editable ? inspector : undefined, 'visual-property', inspectorFields);
    updateControls();
    const focusId = focus || (loadingFocus && loadingFocus.key === loadedKey ? loadingFocus.id : null);
    if(focusId)requestAnimationFrame(()=>{const nextFocus=document.getElementById(focusId);if(document.activeElement===document.body&&nextFocus&&!nextFocus.closest('[hidden]')&&!('disabled' in nextFocus&&nextFocus.disabled))nextFocus.focus({preventScroll:true});});
    if (model) loadingFocus = null;
  }

  function renderRequiredFields(){
    if(!palette||!model)return;
    const key = `${scopeKey(context)}:${palette.kind}`;
    if (paletteControlKey !== key) {
      paletteFields = new Map();
      paletteOptionalFields = new Map();
      optionalOpen = false;
      paletteControlKey = key;
    }
    const properties = model?.kinds.get(palette.kind)?.properties ?? {};
    // The primary image picker stays visible even when an empty Image is legal.
    const required = Object.fromEntries(Object.entries(properties).filter(([, definition]) =>
      definition?.required || definition?.type === 'Asset'));
    paletteFields = renderFields(models.required, required, null, palette, 'visual-required', paletteFields);
    const optional = Object.fromEntries(Object.entries(properties)
      .filter(([, definition]) => definition && !definition.required && definition.tokenType != null &&
        (definition.type === 'Color' || definition.type === 'Number' ||
          definition.type === 'String' || definition.type === 'Enum')));
    optionalHidden = !Object.keys(optional).length;
    paletteOptionalFields = renderFields(models.optional, optional, null, palette,
      'visual-optional', paletteOptionalFields);
    if ([...paletteOptionalFields.keys()].some(name => palette?.values.has(name)))
      optionalOpen = true;
  }

  function renderFields(view:ReturnType<typeof createPropertyFieldModels>['inspector'],definitions:PropertyDefinitions|undefined,values:NodeProperties|null|undefined,state:Draft|undefined,prefix:string,existing=new Map<string,Field>()):Map<string,Field>{
    const fields=new Map<string,Field>(),entries:FieldPresentation[]=[];
    // Read inherited border values for display without persisting an override.
    const borderStyle=prefix==='visual-property'&&values?.borderStyle?.type==='style'?model?.styles?.get(values.borderStyle.styleId):undefined;
    const inheritedBorder=borderStyle&&model?.styles?resolveStyleSample(borderStyle,model.styles,model.tokens,context.theme):{};
    const variantFields=context.variantId?model?.overridden?.get(node?.id??''):undefined;
    const baseProperties=prefix==='visual-property'?(context.variantId?model?.baseProperties?.get(node?.id??'')??values:values):undefined;
    function typographySources(source:NodeProperties|null|undefined){
      const inherited=new Map<string,{value:NodePropertyValue;label:string}>();
      if(!source||!model)return inherited;
      const style=source.textStyle?.type==='style'?model.styles?.get(source.textStyle.styleId):undefined;
      const sample=style&&model.styles?resolveStyleSample(style,model.styles,model.tokens,context.theme):{};
      const compositeFields=source.typography?expandStyleFields({typography:source.typography}):{};
      for(const name of textStyledFields){
        const composite=compositeFields[name];
        const resolved=composite?resolveStyleField(name,composite,model.tokens,context.theme).value:sample[name]?.value;
        if(!resolved)continue;
        const value=resolved.type==='fontFamily'?{type:'string' as const,value:resolved.value}:
          ['dimension','fontWeight','spacing'].includes(resolved.type)&&'value' in resolved&&typeof resolved.value==='number'?{type:'number' as const,value:resolved.value}:
          propertyValue(resolved);
        if(value)inherited.set(name,{value,label:composite?.type==='token'?model.tokens.get(composite.tokenId)?.name??translate("Токен типографики"):composite?translate("Типографика"):style?.name??translate("Стиль текста")});
      }
      return inherited;
    }
    const variantSource:NodeProperties={};
    if(variantFields?.has('textStyle')&&values?.textStyle)variantSource.textStyle=values.textStyle;
    if(variantFields?.has('typography')&&values?.typography)variantSource.typography=values.typography;
    const baseTypography=typographySources(baseProperties),variantTypography=typographySources(variantSource);
    function inheritedTypography(name:string){
      if(!textStyledFields.has(name)||!baseProperties||variantFields?.has(name))return undefined;
      // Variant resources override base literals only for the properties they supply.
      return variantTypography.get(name)??(baseProperties[name]===undefined?baseTypography.get(name):undefined);
    }
    function inheritedValue(name:string):NodePropertyValue|undefined{
      if(textStyledFields.has(name))return inheritedTypography(name)?.value;
      const variantStyleWins=variantFields?.has('borderStyle')&&!variantFields.has(name);
      if(!isBorderProperty(name)||values?.[name]!==undefined&&!variantStyleWins)return undefined;
      const resolved=inheritedBorder[name]?.value;
      const number=borderNumber(resolved);
      return number!==undefined?{type:'number',value:number}:propertyValue(resolved??undefined);
    }

    for(const [name,definition] of Object.entries(definitions??{})){
      if(name==='rotationOrigin'||name==='pathData'||!model||!definition||!definition.type)continue;
      const controlDefinition:ControlDefinition={...definition,type:definition.type};
      const choices=definition.type==='Asset'?[...model.assets.values()]:
        definition.type==='StyleReference'?styleReferenceChoices(model,definition.styleType):
        definition.type==='TokenReference'||definition.type==='Fills'||definition.type==='Effects'||definition.type==='LinearGradient'||definition.tokenType!=null?[...model.tokens.values()]:null;
      const canClearBorderStyle=prefix==='visual-property'&&name==='borderStyle'&&definition.type==='StyleReference'&&
        !definition.required&&!context.variantId&&!context.authoringRoot;
      const canClearImage=prefix==='visual-property'&&definition.type==='Asset'&&!definition.required&&
        !context.variantId&&!context.authoringVariant&&!boundParameter(node?.id,name);
      const canClearReference=canClearBorderStyle||canClearImage;
      const legacyNames=name==='fills'?['linearGradient','backgroundColor']:name==='effects'?['shadow','innerShadow','layerBlur','backgroundBlur']:[];
      const legacy=(property:string)=>values?.[property]??definitions?.[property]?.defaultValue;
      const signature=JSON.stringify([definition,choices,Boolean(state),context.theme,canClearReference,legacyNames.map(legacy),
        name==='fills'?[...model.assets.values()]:null]);
      const visual=prefix==='visual-property'&&node?getCanvasModel()?.nodes.get(node.id):undefined;
      const componentPlacement=visual&&visual.designComponentOwnerId===node?.id&&instanceInspectorFields.has(name)?visual?.properties[name]:undefined;
      const inherited=inheritedValue(name),initial=inherited??values?.[name]??componentPlacement;
      const valueSignature=JSON.stringify(initial??definition.defaultValue);
      const previous=existing.get(name);
      let field:Field;
      if(!previous||previous.signature!==signature){
        const spec=createNodeValueSpec(name,controlDefinition,model,initial,prefix,legacy);
        if(prefix==='visual-property'&&definition.type==='StyleReference'&&spec.kind==='scalar')spec.manageStyle=true;
        if(canClearBorderStyle&&spec.kind==='scalar'&&spec.choices?.length)spec.placeholder=translate("Без стиля");
        if(prefix==='visual-property'&&definition.type==='Asset'&&spec.kind==='scalar'&&!canClearImage)spec.required=true;
        field={...createValueField(spec,prefix+'-'+name,{onEdit:update,validateInitial:values?.[name]?.type==='token'}),signature,valueSignature};
        function update(kind:EditKind){
          if(!state||prefix==='visual-property'&&model&&node&&inheritedLock(model,node.id)&&name!=='editorLocked')return;
          const raw = field.read();
          const automaticField = prefix === 'visual-property';
          const discrete = kind === 'discrete' || kind === 'commit';
          if(canClearReference&&discrete&&raw===''&&field.readBaseline()&&node){
            const current=getContext();
            // The empty option removes a saved reference; it is not a literal value to autosave.
            field.write(field.lastRaw??field.readBaseline());
            if(canEdit(current.documentRole)&&begin('remove-node-properties',{
              nodeId:node.id,properties:[name],expectedRevision:current.revision
            },state)){
              automatic.get(state)?.fields.delete(name);
              state.values.delete(name);
              field.write(field.readBaseline());
              field.lastRaw=field.read();
            }
            return;
          }

          // Browsers emit both input and change, including a delayed change on blur.
          // A no-op must not clear the last acknowledgement or requeue saved values.
          if (automaticField && sameRaw(field.lastRaw, raw)) {
            const entry=automatic.get(state);
            if(discrete&&entry?.fields.has(name)){
              entry.due=0;planApply();
            }
            return;
          }
          field.lastRaw = raw;
          const inFlight = [...operations.values()].find(op => op.auto && op.draft === state)?.sent.has(name);
          if (sameRaw(field.readBaseline(), raw) && !inFlight && !((name === 'shadow' || name === 'innerShadow' || name === 'linearGradient') && !field.hasValue && state.values.has(name))) state.values.delete(name);
          else state.values.set(name, raw);
          if (state === inspector && (name === 'x' || name === 'y')) {
            if (state.values.has('x') || state.values.has('y')) state.coordinateParentId??=node?.parentId;
            else state.coordinateParentId = undefined;
          }
          state.error = state.status = '';
          field.validate();
          if (automaticField) {
            // A native color picker may emit many input events before its change event.
            if (kind === 'color-preview') {
              scheduleApply(state, name, field, false, true); updateControls(); return;
            }
            if((name==='width'||name==='height')&&isFixedAxis('width')&&isFixedAxis('height')&&node?.properties.aspectRatioLocked?.type==='boolean'&&node.properties.aspectRatioLocked.value&&model){
              state.linkedSize=true;
              const pending=automatic.get(state);
              pending?.fields.delete('width');pending?.fields.delete('height');
              const otherName=name==='width'?'height':'width',other=inspectorFields.get(otherName),defs=model.kinds.get(node.kind)?.properties;
              const visual=getCanvasModel()?.nodes.get(node.id);
              const width=node.properties.width??visual?.properties.width??defs?.width?.defaultValue,height=node.properties.height??visual?.properties.height??defs?.height?.defaultValue;
              const changed=propertyValue(field.validate(false).value);
              if(width?.type==='number'&&height?.type==='number'&&other&&changed?.type==='number'){
                const range=(key:string)=>({min:defs?.[key]?.minimum??0,max:defs?.[key]?.maximum??Infinity});
                const size=proportionalSize(width.value,height.value,name==='width'?changed.value-width.value:0,name==='height'?changed.value-height.value:0,range('width'),range('height'));
                if(size&&Math.abs(size[name==='width'?0:1]-changed.value)<1e-6){
                  const v={type:'number' as const,value:size[name==='width'?1:0]},otherDef=defs?.[otherName];
                  if(otherDef?.type){const raw=createNodeValueSpec(otherName,{...otherDef,type:otherDef.type},model,v,prefix).initial;other.write(raw);other.lastRaw=raw;
                    if(!state.values.has(name)&&sameRaw(other.readBaseline(),raw))state.values.delete(otherName);
                    else state.values.set(otherName,raw);
                    scheduleApply(state,otherName,other,discrete);}
                }else{scheduleApply(state,name,undefined);state.error=translate("Изменение нарушает ограничения пропорций.");updateControls();return;}
              }else{scheduleApply(state,name,undefined);state.error=translate("Для сохранения пропорций оба размера должны быть числовыми, без привязок к токенам.");updateControls();return;}
            }
            scheduleApply(state, name, field, discrete);
          }
          updateControls();
        }

      }else{
        field=previous;
        if(field.valueSignature!==valueSignature){
          field.setBaseline(createNodeValueSpec(name,controlDefinition,model,initial,prefix).initial);
          field.valueSignature=valueSignature;
        }
      }
      field.hasValue=values?.[name]!==undefined;
      if(state?.values.has(name)){
        const raw=state.values.get(name);if(!sameRaw(field.read(),raw))field.write(raw??null);field.validate();
      }else if(!sameRaw(field.read(),field.readBaseline())){field.write(field.readBaseline());field.validate();}
      field.lastRaw=field.read();
      const entry:FieldPresentation={name,field,inheritedFrom:inheritedTypography(name)?.label};
      if(prefix==='visual-property'&&context.authoringRoot){const binding=boundParameter(node?.id,name);entry.componentParameter=model?.authoringDefinition?.parameters.find(p=>p.id===binding?.parameterId)?.name;entry.componentVariantOnly=!!context.authoringVariant&&!binding;}
      if(state&&prefix==='visual-property'){
        entry.onLeave=()=>finishApply(state);
        entry.onKey=event=>{
          if(event.nativeEvent.isComposing||!(event.target instanceof Element))return;
          if(event.key==='Enter'&&event.target.matches('input:not([type=search])')){event.preventDefault();finishApply(state);}
          if(event.key==='Escape'&&event.target.matches('input, textarea')&&!event.target.closest('.token-value-popover, .editor-color-popup')){
            const op=[...operations.values()].find(item=>item.auto&&item.draft===state);
            const names=state.linkedSize&&(name==='width'||name==='height')?['width','height']:[name];
            if(names.every(key=>sameRaw(state.values.get(key),op?.sent.get(key)?.raw)))return;
            for(const key of names){
              const control=inspectorFields.get(key);
              if(!control)continue;
              control.write(cancelField(state,key,control.readBaseline()));
              control.lastRaw=control.read();
              control.validate();
            }
            if(names.length===2&&!op?.sent.has(name))state.linkedSize=false;
            const pending=automatic.get(state);if(pending)previewProperties(pending.target,Object.fromEntries([...pending.fields].map(([key,item])=>[key,item.value])));
            state.error='';updateControls();planApply();
          }
        };
      }
      if(prefix==='visual-property'){
        const overridden=Boolean(context.variantId&&model?.overridden?.get(node?.id??'')?.has(name));
        entry.variantOverride=overridden;
        const hasStyle=textStyledFields.has(name)?node?.properties.textStyle?.type==='style'||node?.properties.typography?.type==='token'&&isTypographyField(name):
          borderStyledFields.has(name)&&node?.properties.borderStyle?.type==='style';
        const localOverride=!context.variantId&&hasStyle&&node?.properties[name]!==undefined;
        entry.styleOverride=Boolean(localOverride);
        if(localOverride&&state)entry.resetStyle=()=>{
          const current=getContext();if(current.variantId||!node||!canEdit(current.documentRole))return;
          begin('remove-node-properties',{nodeId:node.id,properties:[name],expectedRevision:current.revision},inspector);
        };
        if(!context.variantId&&state&&node&&node.properties[name]!==undefined&&!localOverride&&
          (['fills','effects','radiusTopLeft','radiusTopRight','radiusBottomRight','radiusBottomLeft'].includes(name) ||
            node.kind==='TextInput'&&['paddingTop','paddingRight','paddingBottom','paddingLeft','placeholderColor','focusBorderColor','focusBorderWidth','lineHeight'].includes(name)))entry.resetLocal=()=>{
          const current=getContext();if(current.variantId||!node||!canEdit(current.documentRole))return;
          begin('remove-node-properties',{nodeId:node.id,properties:[name],expectedRevision:current.revision},inspector);
        };
        if(overridden&&state)entry.resetVariant=()=>{
          const current=getContext();if(!current.variantId||!node||!canEdit(current.documentRole))return;
          begin('remove-screen-variant-override',{screenId:current.screen,variantId:current.variantId,nodeId:node.id,property:name,expectedRevision:current.revision},inspector);
        };
        if(name==='shadow'||name==='innerShadow'||name==='linearGradient'){
          const active=values?.[name]!==undefined||Boolean(state?.values.has(name));
          const inherited=active&&context.variantId&&values?.[name]!==undefined&&!overridden&&!state?.values.has(name);
          entry[name==='linearGradient'?'gradient':'shadow']={active,toggle:!state||inherited?undefined:()=>{
            const current=getContext();
            if(!node||!model||!canEdit(current.documentRole)||operations.has(scopeKey(current)??'')||resolvedModelKey!==modelKey)return;
            if(!active){
              const preset=createNodeValueSpec(name,controlDefinition,model,name==='linearGradient'?gradientPreset:shadowPreset,prefix).initial;
              state.values.set(name,preset);render();scheduleApply(state,name,inspectorFields.get(name),true);
            }else if(current.variantId){
              if(model?.overridden?.get(node?.id??'')?.has(name))begin('remove-screen-variant-override',{screenId:current.screen,variantId:current.variantId,nodeId:node.id,property:name,expectedRevision:current.revision},state);
              else if(state.values.has(name)){state.values.delete(name);render();}
            }else if(values?.[name]!==undefined)begin('remove-node-properties',{nodeId:node.id,properties:[name],expectedRevision:current.revision},state);
            else{state.values.delete(name);render();}
          }};
        }
      }
      fields.set(name,field);entries.push(entry);
    }
    const gridParent=prefix==='visual-property'&&node?model?.nodes.get(node.parentId):undefined;
    const gridParentLayout=gridParent&&(gridParent.properties.layout??model?.kinds.get(gridParent.kind)?.properties.layout?.defaultValue);
    const selected=prefix==='visual-property'?node:undefined;
    const drawing=getCanvasModel();
    const geometry=selected?drawing?.boxes.get(selected.id):undefined;
    function plan(axis:GridAxis,change:TrackChange){
      const current=gridEditModel(),ctx=getContext(),parent=selected&&current?.nodes.get(selected.id);
      if(!current||!parent||ctx.revision!==current.revision||ctx.selection?.id!==parent.id)return null;
      return planTrackChange(current,parent,axis,change);
    }
    const gridActions=selected&&state?{
      rowCount:geometry?.gridRowBounds?.length??0,columnCount:geometry?.gridColumnBounds?.length??0,
      rowSizes:geometry?.gridRowBounds?.map(b=>b.height)??[],columnSizes:geometry?.gridColumnBounds?.map(b=>b.width)??[],
      canChange:(axis:GridAxis,change:TrackChange)=>!!plan(axis,change),
      change:(axis:GridAxis,change:TrackChange)=>{const ops=plan(axis,change),ctx=getContext();return !!ops&&ctx.revision!==null&&editBatch(ops.map(op=>({...op,...(ctx.variantId&&ctx.screen?{variantId:ctx.variantId,screenId:ctx.screen}:{})})),ctx.revision);},
      resetCell:()=>{const ctx=getContext();if(ctx.revision!==null&&ctx.selection?.id===selected.id)editBatch([{action:'set',nodeId:selected.id,expectedParentId:selected.parentId,properties:{gridRow:{type:'number',value:0},gridColumn:{type:'number',value:0}},...(ctx.variantId&&ctx.screen?{variantId:ctx.variantId,screenId:ctx.screen}:{})}],ctx.revision);}
    }:undefined;
    const constraintModel=selected?gridEditModel():null;
    const constraintNode=selected&&constraintModel?.nodes.get(selected.id);
    const constraintActions=constraintNode&&constraintModel?{
      automaticParent:automaticParent(constraintModel,constraintNode),positioned:positioned(constraintModel,constraintNode),
      absolute:gridValue(constraintModel,constraintNode,'positionMode')==='Absolute',
      horizontal:anchor(constraintModel,constraintNode,true),vertical:anchor(constraintModel,constraintNode,false),
      group:constraintNode.kind==='Group',groupParent:constraintModel.nodes.get(constraintNode.parentId)?.kind==='Group',
      change:(field:ConstraintField,value:string)=>{
        const current=gridEditModel(),ctx=getContext(),n=current?.nodes.get(constraintNode.id);
        if(!current||!n||ctx.selection?.id!==n.id||ctx.revision!==current.revision||inheritedLock(current,n.id))return false;
        const properties=planConstraintChange(current,n,field,value);
        if(!properties)return false;
        if(field==='positionMode'&&value==='Auto'&&gridValue(current,current.nodes.get(n.parentId)??n,'layout')==='Grid'){
          properties.gridRow={type:'number',value:0};properties.gridColumn={type:'number',value:0};
        }
        return editBatch([{action:'set',nodeId:n.id,expectedParentId:n.parentId,properties,
          ...(ctx.variantId&&ctx.screen?{variantId:ctx.variantId,screenId:ctx.screen}:{})}],current.revision);
      }
    }:undefined;
    const splitActions=selected&&model&&state&&selected.kind==='Frame'?{
      count:[...model.nodes.values()].filter(n=>n.parentId===selected.id).length,
      addPanels:()=>{
        const ctx=getContext(),current=gridEditModel(),parent=current?.nodes.get(selected.id);
        if(!current||!parent||ctx.selection?.id!==parent.id||ctx.revision!==current.revision||inheritedLock(current,parent.id)||gridValue(current,parent,'layout')!=='Split')return;
        const children=current.orderedNodes.filter(n=>n.parentId===parent.id);
        if(children.length>=2||children.some(n=>n.kind!=='Frame'))return;
        editBatch(Array.from({length:2-children.length},(_,i):NodeEdit=>({action:'add',nodeId:crypto.randomUUID(),parentId:parent.id,kind:'Frame',name:'Panel '+(children.length+i+1)})),current.revision);
      }
    }:undefined;
    view.publish({entries,inspector:prefix==='visual-property',kind:node?.kind,hasChildren:!!node&&(node.childCount!==undefined?node.childCount>0:!!model&&[...model.nodes.values()].some(child=>child.parentId===node?.id)),templateSlot:!!context.authoringRoot||gridParent?.kind==='Button'||gridParent?.kind==='TextInput'||!!node?.properties.controlSlot,borderScope:prefix==='visual-property'?JSON.stringify([node?.id,context.variantId,context.authoringVariant]):undefined,splitActions,splitChild:!!gridParentLayout&&'value' in gridParentLayout&&gridParentLayout.value==='Split',gridChild:!!gridParentLayout&&'value' in gridParentLayout&&gridParentLayout.value==='Grid'&&!constraintActions?.absolute,gridActions,constraintActions});
    return fields;
  }

  function currentParent(){return node&&palette?.parent===node.id?node.id:context.authoringRoot??context.screen??'';}
  function eligibleParent() {
    const id = currentParent();
    if(id===context.screen)return true;
    const parent=model?.nodes.get(id);
    if(!model||!parent||!model.kinds.get(parent.kind)?.canContainChildren)return false;
    const layout=parent.properties.layout??model.kinds.get(parent.kind)?.properties.layout?.defaultValue;
    return !(layout&&'value' in layout&&layout.value==='Split')||
      (palette?.kind==='Frame'&&[...model.nodes.values()].filter(n=>n.parentId===id).length<2);
  }

  function isFixedAxis(axis:string){
    const mode=inspectorFields.get(axis+'Mode')?.read();
    const a=inspectorFields.get(axis==='width'?'horizontalConstraint':'verticalConstraint')?.read();
    const drawing=gridEditModel();
    if(a==='Stretch'&&drawing&&node&&positioned(drawing,node))return false;
    return mode===undefined||mode==='Fixed';
  }

  function updateControls() {
    if (!context) return;
    const op = operations.get(scopeKey(context)??'');
    const adding = op?.command === 'add-node',
      editing = ['set-node-properties', 'set-screen-variant-properties', 'remove-screen-variant-override', 'remove-node-properties', 'component-authoring','edit-nodes'].includes(op?.command??'') && !op?.canvas;
    const canvas = canvasDrafts.get(scopeKey(context)??'');
    const editable = canEdit(context.documentRole);
    // An old inspector snapshot is visible while synchronizing, but it must not submit stale edits.
    const blocked = !editable || Boolean(op) || Boolean(modelKey && resolvedModelKey !== modelKey);
    paletteBlocked=blocked||!!context.authoringVariant||!!context.variantId;
    for (const field of paletteFields.values()) field.setDisabled(paletteBlocked);
    for (const field of paletteOptionalFields.values()) field.setDisabled(paletteBlocked);
    for (const [name, field] of inspectorFields) field.setDisabled(!editable || !!context.authoringVariant&&!boundParameter(node?.id,name) || Boolean(model&&node&&inheritedLock(model,node.id)&&name!=='editorLocked') || Boolean(op && !op.canvas && !op.auto) || ((name==='width'||name==='height')&&!isFixedAxis(name)));
    for(const [name,field] of inspectorFields)field.setActionsDisabled(blocked||!!context.authoringVariant||!!boundParameter(node?.id,name)||!!(model&&node&&inheritedLock(model,node.id)&&name!=='editorLocked'));
    const validParent = model?.kinds.size && eligibleParent();
    const requiredReady = [...paletteFields.values()].every(field => !field.validate(false).error);
    const optionalReady = [...paletteOptionalFields].every(([name, field]) =>
      !palette?.values.has(name) || field.validate(false).value !== undefined);
    addDisabled=paletteBlocked||!validParent||!requiredReady||!optionalReady;
    const autoEntry = inspector?automatic.get(inspector):undefined;
    models.canvasFeedback.publish({error:canvas?.error||'',status:op?.canvas?operationStatus(op,translate("Сохранение геометрии…")):canvas?.status||'',retryHidden:!editable||!op?.canvas||!retryable(op),retry:()=>retryOperation(false)});
    const defaults = model?.kinds.get(palette?.kind??'')?.properties;
    const geometry = ['width', 'height', 'x', 'y'].map(name => definitionValue(defaults?.[name]?.defaultValue));
    const geometryHint = geometry.every(Number.isFinite) ?
      translate("Размер {0} × {1}, положение X {2}, Y {3}.",geometry[0],geometry[1],geometry[2],geometry[3]) : '';
    const loading = scopeKey(context) && !model && !loadError ? translate("Загрузка профиля…") : '';
    const paletteStatus = !validParent && model?.kinds.size ?
      translate("Выбранный слой не допускает дочерние элементы. Укажите экран или выберите контейнер.") :
      model && !model.kinds.size ? translate("Профиль документа не содержит визуальных видов.") : geometryHint;
    const kinds=[...model?.kinds.keys()??[]],parents=context.screen?[{value:context.authoringRoot??context.screen,text:context.authoringRoot?translate("Корень компонента"):translate("Выбранный экран")}]:[];
    if(node&&context.selection&&node.id!==context.authoringRoot)parents.push({value:node.id,text:translate("Выбранный слой · {0}",context.selection.name?.trim()||context.selection.kind)});
    const hidden=!scopeKey(context)||!editable,formHidden=!model?.kinds.size;
    models.palette.publish({hidden,formHidden,blocked:paletteBlocked,addDisabled,kind:palette?.kind??'',kinds,parent:currentParent(),parents,optionalHidden,optionalOpen,
      Required:models.required.Component,Optional:models.optional.Component,changeKind,changeParent,toggleOptional:open=>{optionalOpen=open;},submit:submitPalette,
      loadRetryHidden:!loadError,loadRetry:retryLoad,retryHidden:!editable||!adding||!retryable(op),retry:()=>retryOperation(false),
      error:loadError||palette?.error||'',status:adding?operationStatus(op,translate("Добавление элемента…")):loading||[palette?.status,paletteStatus].filter(Boolean).join(' ')});
    const single=(context.selectedIds?.length??0)<=1;
    const tabInspector:TabInspectorProps|undefined = single&&node?.tabControl&&context.documentId&&context.revision!==null&&!context.variantId?{
      nodeId:node.id,config:node.tabControl,targetKey:context.usageTarget?.kind==='TabItemTemplate'?context.usageTarget.targetKey:undefined,showCommon:context.usageTarget?.kind==='TabHeaderTemplate',documentId:context.documentId,revision:context.revision,request,blocked:blocked||!!(model&&inheritedLock(model,node.id)),openTemplate,openPlayground,
      apply:operations=>editBatch(operations,context.revision!),
    }:undefined;
    const controlTemplateInspector:ControlTemplateInspectorProps|undefined = single&&node&&['NumericInput','Button','Checkbox','RadioButton','Switch','TextInput','Slider','ProgressBar','Select','ComboBox','DatePicker','TimePicker','ColorPicker'].includes(node.kind)&&context.documentId&&context.revision!==null&&!context.variantId?{
      nodeId:node.id,kind:node.kind,config:node.controlTemplate,targetRole:context.usageTarget?.kind==='ControlPartTemplate'?context.usageTarget.targetKey:undefined,showFull:context.usageTarget?.kind==='ControlFullTemplate',documentId:context.documentId,revision:context.revision,
      contentSlots:(node.kind==='Button'||node.kind==='TextInput')&&model?[...new Set([...model.nodes.values()].filter(child=>child.parentId===context.selection?.id).map(child=>child.properties.controlSlot?.type==='string'&&child.properties.controlSlot.value?child.properties.controlSlot.value:'Content'))]:[],
      request,blocked:blocked||!!(model&&inheritedLock(model,node.id)),openTemplate,openPlayground,
      apply:operations=>editBatch(operations,context.revision!),
    }:undefined;
    const componentNode=single&&node?node:context.authoringRoot?model?.nodes.get(context.authoringRoot):undefined;
    const componentSource:ComponentInspectorProps|undefined=componentNode&&model&&context.documentId&&context.revision!==null?{
      node:componentNode,instanceOnly:!!context.variantId,openDefinition:openTemplate,openPlayground,findUsages:findComponentUsages,authoringRoot:context.authoringRoot,authoringVariant:context.authoringVariant,selectVariant:selectAuthoringVariant,decorate:decorateAuthoring,decorateInstanceSlot,selectLayer:id=>selectCommandResult([id]),nodes:model.nodes,kinds:model.kinds,properties:model.kinds.get(componentNode.kind)?.properties??{},tokens:model.tokens,assets:model.assets,styles:model.styles,theme:context.theme,
      documentId:context.documentId,revision:context.revision,request,blocked:blocked||!!context.variantId||inheritedLock(model,componentNode.id),
      apply:operations=>editBatch(operations,context.revision!),
      submit:mutation=>{if([...automatic.values()].some(entry=>entry.target.documentId===context.documentId&&entry.fields.size))return false;
        const target=inspector??(context.authoringRoot?draft():undefined);
        return begin('component-authoring',{nodeId:componentNode.id,expectedRevision:context.revision},target,null,mutation);}
    }:undefined;
    const selectedNodeId=node?.id;
    // The form draft belongs to the loaded snapshot, not a revision still being synchronized.
    const repeaterInspector=single&&node&&model&&context.documentId&&context.revision!==null&&!context.variantId&&(node.repeater||model.kinds.get(node.kind)?.canContainChildren&&[2,3].includes([...model.nodes.values()].filter(child=>child.parentId===selectedNodeId).length))?{
      node,nodes:model.nodes,kinds:model.kinds,documentId:context.documentId,revision:context.revision,snapshotKey:resolvedModelKey??'',request,openDataset,openTemplate,blocked:blocked||inheritedLock(model,node.id),apply:(operations:NodeEdit[])=>editBatch(operations,context.revision!),
    }:undefined;
    models.inspectorPanel.publish({retrySync:op?.state==='sync',repeaterInspector,tabInspector,controlTemplateInspector,componentSource,hidden:!scopeKey(context)||!context.selection&&!componentSource?.authoringRoot,formHidden:!node||!model?.kinds.has(node.kind)||!single,blocked,resetHidden:!editable||!inspector?.values.size,
      Fields:models.inspector.Component,submit:()=>finishApply(inspector),reset:resetInspector,loadRetryHidden:!loadError,loadRetry:retryLoad,
      retryHidden:!editable||!(editing&&retryable(op)||autoEntry?.rejected&&autoEntry.fields.size),retry:()=>retryOperation(true),error:loadError||inspector?.error||'',
      status:editing?operationStatus(op,translate("Сохранение свойств…")):loading||(autoEntry?.fields.size&&!autoEntry.rejected?translate("Сохранение свойств…"):inspector?.status||'')});
    publishCommonProperties(!editable||Boolean(op&&!op.auto));
    publishVisualActions(blocked);
    onDrawingToolsChanged(!hidden&&!formHidden&&!paletteBlocked?kinds:[]);
  }

  function operationStatus(op:Operation|undefined,pending:string) {
    return op?.state==='sync'?translate("Команда подтверждена. Повторите обновление."):op?.state === 'uncertain' ? translate("Подтверждение не получено. Повторите ту же команду.") : pending;
  }

  function readProperties(fields:ReadonlyMap<string,Field>,names:Iterable<string>):NodeProperties|null{
    const properties:NodeProperties={};let invalid:{field:Field;index:number}|undefined;let failed=false;
    for (const name of names) {
      const field=fields.get(name);if(!field){failed=true;continue;}
      const {value,index,error}=field.validate();const parsed=propertyValue(value);
      if(error){invalid??={field,index:index??0};failed=true;}
      else if(parsed!==undefined)properties[name]=parsed;
    }
    if(invalid){const target=invalid;requestAnimationFrame(()=>target.field.focus(target.index));}
    return failed?null:properties;
  }

  function changeKind(kind:string) {
    if(!palette||palette.kind===kind||!model?.kinds.has(kind)) return;
    palette.kind = kind;
    palette.values.clear();
    palette.error = palette.status = '';
    renderRequiredFields();
    updateControls();
  }
  function changeParent(parent:string) {
    if(!palette)return;palette.parent=parent;
    palette.error = palette.status = '';
    updateControls();
  }
  function submitPalette() {
    const kind = model?.kinds.get(palette?.kind??'');
    if(context.variantId||context.authoringVariant||!palette||!kind||!eligibleParent() || !canEdit(getContext().documentRole)) return;
    const properties = readProperties(paletteFields, paletteFields.keys());
    if (!properties) return;
    const optionalNames = [...palette.values.keys()].filter(name => paletteOptionalFields.has(name));
    const selected = readProperties(paletteOptionalFields, optionalNames);
    if (!selected) return;
    begin('add-node', {
      nodeId: crypto.randomUUID(), parentId: currentParent(), kind: kind.kind,
      properties: { ...properties, ...selected }
    }, palette);
  }
  function insertImage(assetId:string):boolean {
    const current=getContext();
    if(paletteBlocked||!scopeKey(current)||!canEdit(current.documentRole)||!model?.assets.has(assetId)||!model.kinds.has('Image')||current.authoringVariant||current.variantId||!palette)return false;
    changeKind('Image');
    if(!eligibleParent()&&current.screen)changeParent(current.authoringRoot??current.screen);
    if(!eligibleParent())return false;
    const required=readProperties(paletteFields,[...paletteFields.keys()].filter(name=>name!=='asset'));
    if(!required)return false;
    return begin('add-node',{nodeId:crypto.randomUUID(),parentId:currentParent(),kind:'Image',properties:{...required,asset:{type:'asset',assetId}}},palette);
  }
  function addFromToolbar(kind:string):boolean {
    if(paletteBlocked||!scopeKey(context)||!canEdit(context.documentRole)||!model?.kinds.has(kind))return true;
    changeKind(kind);
    if(addDisabled&&context.screen)changeParent(context.authoringRoot??context.screen);
    if(addDisabled)return false;
    submitPalette();return true;
  }
  function resetInspector(){
    if (!inspector || operations.has(scopeKey(getContext())??'') || !canEdit(getContext().documentRole)) return;
    const entry = (inspector?automatic.get(inspector):undefined);
    if (entry&&!entry.common) previewProperties(entry.target, {});
    automatic.delete(inspector);
    inspector.values.clear();
    inspector.linkedSize=false;
    commonKey='';
    inspector.coordinateParentId = undefined;
    inspector.error = inspector.status = '';
    render();
    requestAnimationFrame(()=>document.getElementById('visual-properties')?.querySelector<HTMLElement>('input, select, textarea')?.focus());
  }
  function retryLoad(){load(modelKey);updateControls();}
  function retryOperation(inspectorRetry:boolean){
    const op=operations.get(scopeKey(getContext())??'');
    if(op&&retryable(op)&&canEdit(getContext().documentRole))send(op);
    else if(inspectorRetry&&inspector){const entry=automatic.get(inspector);if(entry?.rejected){entry.rejected=false;finishApply(inspector);}}
  }

  function begin(command:Operation['command'],body:Body,state:Draft|undefined,canvas:((confirmed:boolean)=>void)|null=null,mutation?:DocumentCommandOperation,selectCreated=false, selectIds?:readonly string[]) {
    const current = getContext(), key = scopeKey(current);
    if(context.variantId!==current.variantId||current.variantId&&command!=='edit-nodes'&&
        command!=='set-screen-variant-properties'&&command!=='remove-screen-variant-override')return false;
    if(current.authoringRoot&&command==='remove-node-properties'&&Array.isArray(body.properties)&&(current.authoringVariant||body.properties.some(name=>!!boundParameter(body.nodeId,name))))return false;
    if(!state||!key||!current.documentId||!current.screen||scopeKey(context)!==key || context.revision !== current.revision ||
      context.selection?.id !== current.selection?.id || context.authoringRoot!==current.authoringRoot || context.authoringVariant!==current.authoringVariant || operations.has(key) ||
      resolvedModelKey !== modelKey) return false;
    const group = body.operations?.find(item => item.action === 'group' || item.action === 'duplicate-group');
    const ungroup = body.operations?.find(item => item.action === 'ungroup');
    const pathCreated=body.operations?.find(item=>item.action==='add'&&item.kind==='Path');
    let nodeIds = selectIds ? [...selectIds] : command === 'add-node' || selectCreated ? [body.nodeId] : group ? [group.nodeId] : pathCreated?[pathCreated.nodeId]:[];
    if (ungroup) {
      const drawing = getCanvasModel();
      if (drawing?.screen === current.screen && drawing.revision === current.revision)
        nodeIds = drawing.orderedNodes.filter(item => item.parentId === ungroup.nodeId).map(item => item.id);
    }
    const op:Operation={key,command,mutation,state:'ready',draft:state,documentId:current.documentId,screen:current.screen,sent:new Map(),
      selection: nodeIds.length ? { intent: current.selectionIntent, nodeIds } : undefined,
      body: { commandId: mutation?.commandId??crypto.randomUUID(), ...body },
      canvas: Boolean(canvas), settlePreview: canvas };
    operations.set(key, op);
    send(op);
    return true;
  }

  function send(op:Operation) {
    if(op.state!=='pending')op.completion=executeOperation(op);
  }
  async function executeOperation(op:Operation) {
    const { token, navigationEpoch } = getContext(), adding = op.command === 'add-node';
    const visible = (view: Context) => view.documentId === op.documentId && view.navigationEpoch === navigationEpoch && view.token === token;
    const current = () => {
      const view = getContext();
      return operations.get(op.key) === op && view.token === token &&
        (op.auto || visible(view) && canEdit(view.documentRole));
    };
    op.state = 'pending';
    op.draft.error = op.draft.status = '';
    updateControls();
    let confirmed = false;
    try {
      if(!op.mutation){
        try{if(op.command==='component-authoring')throw new Error('Missing component command');op.mutation=prepareNodeOperation({...op,command:op.command});}
        catch(error){operations.delete(op.key);op.draft.error=errorMessage(error);const entry=automatic.get(op.draft);if(entry)entry.rejected=true;return;}
      }
      const outcome=await op.mutation.execute({request,isCurrent:current,
        validate:ack=>{if(op.command==='component-authoring')return;if(op.command==='edit-nodes' ? ack.revision!==Number(op.body.expectedRevision)+1 : ack.nodeId!==op.body.nodeId)throw new TypeError(translate("Некорректное подтверждение элемента"));},
        synchronize:async ack=>{
          const view=getContext();
          const activeDocument=visible(view)&&canEdit(view.documentRole);
          const activeSync=()=>current()&&visible(getContext());
          return !op.auto||activeDocument?synchronize(ack.revision,op.auto?activeSync:current):true;
        }});
      if(operations.get(op.key)!==op)return;
      if(outcome.kind==='rejected'||outcome.kind==='conflict')throw outcome.error;
      if(outcome.kind!=='confirmed'){op.state='uncertain';return;}
      confirmed=true;
      if(outcome.synchronization!=='synced'){op.state='sync';return;}
      const result=outcome.confirmation;
      const selection = current() ? op.selection : undefined;
      operations.delete(op.key);
      const view = getContext();
      if (selection && view.screen === op.screen && view.selectionIntent === selection.intent)
        selectCommandResult(selection.nodeIds);
      if (op.command === 'remove-node-properties' || op.command === 'remove-screen-variant-override') {
        const removed=Array.isArray(op.body.properties)?op.body.properties:op.body.property?[op.body.property]:[];
        for(const property of removed)op.draft.values.delete(property);
      } else if (op.auto) {
        const entry = automatic.get(op.draft);
        for (const [name, item] of op.sent) {
          if (sameRaw(op.draft.values.get(name), item.raw)) op.draft.values.delete(name);
          if (entry && sameRaw(entry.fields.get(name)?.raw, item.raw)) entry.fields.delete(name);
        }
        if (!op.draft.values.has('x') && !op.draft.values.has('y')) op.draft.coordinateParentId = undefined;
        if (entry) {
          if (!entry.common&&visible(view)) previewProperties(entry.target, Object.fromEntries([...entry.fields].map(([key, item]) => [key, item.value])));
          entry.target.revision = result.revision;
        }
        if(!op.draft.values.has('width')&&!op.draft.values.has('height'))op.draft.linkedSize=false;
        if (!op.draft.values.size) automatic.delete(op.draft);
      } else {
        op.draft.values.clear();
        op.draft.coordinateParentId = undefined;
      }
      op.draft.status = adding ? translate("Элемент добавлен.") : op.canvas ? translate("Геометрия сохранена.") : translate("Свойства сохранены.");
      if (visible(view) && scopeKey(view) === op.key && (!op.auto || resolvedModelKey === modelKey)) render();
    } catch (error) {
      if (!(error instanceof ApiError) || classifyCommandFailure(error,current())==='uncertain') op.state = 'uncertain';
      else {
        operations.delete(op.key);
        if (error.code === 'DOCUMENT_NOT_FOUND') {
          if(visible(getContext()))closeInaccessibleDocument(error.status);
          return;
        }
        const property = error.property ? `${propertyLabel(error.property)} · ` : '';
        const conversionError = error.code?.startsWith('FRAME_CONVERSION_');
        op.draft.error = property + (conversionError ? error.message : error.detail || error.message);
        if (op.auto && automatic.has(op.draft)) {
          const entry=automatic.get(op.draft);if(entry){entry.rejected=true;if(!entry.common&&visible(getContext()))previewProperties(entry.target,{});}
        }
      }
    } finally {
      op.settlePreview?.(confirmed);
      op.settlePreview = null;
      refresh();
      planApply();
    }
  }

  function editGeometry(body:GeometryCommand,settlePreview:(confirmed:boolean)=>void) {
    const current = getContext(), key = scopeKey(current);
    if (!key || !canEdit(current.documentRole) || current.revision !== body.expectedRevision ||
      current.selection?.id !== body.nodeId || operations.has(key)) return false;
    if(current.authoringRoot)return editBatch([{action:'set',nodeId:body.nodeId,expectedParentId:body.expectedParentId,properties:body.properties}],body.expectedRevision,settlePreview);
    if (!canvasDrafts.has(key)) canvasDrafts.set(key, draft());
    return begin(current.variantId ? 'set-screen-variant-properties' : 'set-node-properties',
      current.variantId ? {
        screenId: current.screen, variantId: current.variantId,
        nodeId: body.nodeId, properties: body.properties, expectedRevision: body.expectedRevision
      } : body,
      canvasDrafts.get(key), settlePreview);
  }

  function publishCommonProperties(blocked:boolean){
    const ids=context.selectedIds??[],identity=inspectorControlKey??'';
    const key=[identity,context.revision,context.theme].join(':');
    if(ids.length<2||!inspector){
      commonInstances?.controller.abort();commonInstances=undefined;
      commonFields=[];commonKey='';models.commonProperties.clear();return;
    }
    const checkKey=JSON.stringify([context.documentId,ids.slice().sort()]);
    if(commonInstances?.key!==checkKey&&context.documentId&&context.revision!==null){
      commonInstances?.controller.abort();
      const check={key:checkKey,restricted:true,controller:new AbortController()};
      commonInstances=check;
      const doc=context.documentId,revision=context.revision,active=()=>!check.controller.signal.aborted&&commonInstances===check;
      // The existing inspection endpoint is also the authority for multi-selection.
      // Keep geometry available while checking; never show anchor internals.
      void (async()=>{
        for(let i=0;i<ids.length;i+=8){
          const statuses=await Promise.all(ids.slice(i,i+8).map(async id=>{
            try{await request('/api/v1/documents/'+encodeURIComponent(doc)+'/components/instances/'+encodeURIComponent(id)+'?revision='+revision,{},check.controller.signal,active);return true;}
            catch(error){return !(error instanceof ApiError&&error.code==='NOT_COMPONENT_INSTANCE');}
          }));
          if(!active()||statuses.some(Boolean))return;
        }
        if(active()){check.restricted=false;commonKey='';updateControls();}
      })();
    }
    const state=inspector;
    const nodes=ids.flatMap(id=>{const n=model?.nodes.get(id);return n?[n]:[];});
    const commonBlocked=blocked||!model||nodes.length!==ids.length||nodes.some(n=>!!model&&inheritedLock(model,n.id));
    if(resolvedModelKey!==modelKey&&!commonKey.startsWith(identity+':')){
      commonFields=[];commonKey='';models.commonProperties.clear();return;
    }
    if(model&&resolvedModelKey===modelKey&&key!==commonKey){
      commonKey=key;commonFields=[];
      const first=nodes[0],data=model;
      if(first&&nodes.length===ids.length){
        const eligible=nodes.map(n=>{
          const defs=data.kinds.get(n.kind)?.properties??{},parent=data.nodes.get(n.parentId),parentLayout=parent&&(parent.properties.layout??data.kinds.get(parent.kind)?.properties.layout?.defaultValue);
          const value=(name:string)=>{const v=n.properties[name]??defs[name]?.defaultValue;
            if(name==='fills'||name==='effects')return v?.type===name?true:undefined;
            return v&&'value' in v?v.value:undefined;};
          return new Set(inspectorGroups({kind:n.kind,hasChildren:!!n.childCount,instance:commonInstances?.restricted,gridChild:parentLayout?.type==='enum'&&parentLayout.value==='Grid'&&value('positionMode')!=='Absolute',splitChild:parentLayout?.type==='enum'&&parentLayout.value==='Split',templateSlot:!!context.authoringRoot||parent?.kind==='Button'||parent?.kind==='TextInput'||!!n.properties.controlSlot,value},new Set(Object.keys(defs))).flatMap(s=>s.groups.flatMap(g=>g.fields)));
        });
        for(const name of inspectorSections.flatMap(s=>s.groups.flatMap(g=>g.fields))){
          // Stack migration and editing are deliberately per node. A bulk edit
          // must not replace several distinct legacy paints with one empty stack.
          if(name==='fills'||name==='effects')continue;
          const def=data.kinds.get(first.kind)?.properties[name];
          if(!def?.type||!eligible.every(set=>set.has(name))||!nodes.every(n=>commonPropertyEligible(data,n,name)))continue;
          const signature=(d:typeof def)=>{const {defaultValue,required,...rest}=d;return JSON.stringify(rest);};
          if(!nodes.every(n=>{const other=data.kinds.get(n.kind)?.properties[name];return !!other&&signature(other)===signature(def);}))continue;
          const values=nodes.map(n=>n.properties[name]??data.kinds.get(n.kind)?.properties[name]?.defaultValue);
          const mixed=values.some(v=>JSON.stringify(v)!==JSON.stringify(values[0]));
          const spec=createNodeValueSpec(name,{...def,type:def.type},data,values[0],'visual-common');
          let lastRaw=state.values.has(name)?state.values.get(name):spec.initial;
          const field=createValueField(spec,'visual-common-'+name,{onEdit(kind){
            if(state!==inspector||commonKey!==key)return;
            const raw=field.read(),immediate=kind==='commit'||kind==='discrete';
            if(sameRaw(lastRaw,raw)&&kind!=='discrete'){
              if(immediate)finishApply(state);
              return;
            }
            lastRaw=raw;
            const inFlight=[...operations.values()].some(op=>op.auto&&op.draft===state&&op.sent.has(name));
            if(!mixed&&!inFlight&&sameRaw(raw,spec.initial))state.values.delete(name);
            else state.values.set(name,raw);
            state.error=state.status='';
            field.validate();
            scheduleApply(state,name,field,immediate,kind==='color-preview');
            updateControls();
          }});
          if(state.values.has(name)){field.write(state.values.get(name)??null);field.validate();}
          commonFields.push({name,field,mixed:mixed&&!state.values.has(name),finish:()=>finishApply(state),cancel:()=>{
            lastRaw=cancelField(state,name,spec.initial);
            field.write(lastRaw);field.validate();state.error='';commonKey='';updateControls();planApply();
          }});
        }
      }
    }
    for(const item of commonFields){item.field.setDisabled(commonBlocked);item.field.setActionsDisabled(commonBlocked);}
    models.commonProperties.publish({keyValue:identity,visible:ids.length>1,fields:commonFields,blocked:commonBlocked});
  }
  const alignActions:AlignAction[]=['left','right','top','bottom','centerX','centerY','distributeX','distributeY'];
  function planAction(action:VisualAction,drawing:CanvasModel,ids:readonly string[]):NodeEdit[]{
    if(action==='copy'||action==='copy-nodes'||action==='paste-nodes'||action==='duplicate-nodes')return [];
    if(action==='convert-path'){
      const source=ids.length===1?drawing.nodes.get(ids[0]??''):undefined;
      return source&&['Frame','Ellipse','Line'].includes(source.kind)&&!source.designComponentOwnerId&&!source.authoredParentId&&!(source.childCount??drawing.orderedNodes.filter(n=>n.parentId===source.id).length)?[{action:'convert-path',nodeId:source.id,parentId:source.parentId}]:[];
    }
    if(action==='convert-group'){
      const source=ids.length===1?drawing.nodes.get(ids[0]??''):undefined;
      return source?.kind==='Frame'&&!source.designComponentOwnerId&&!source.authoredParentId&&(source.childCount??drawing.orderedNodes.filter(n=>n.parentId===source.id).length)>0?[{action:'convert-group',nodeId:source.id,parentId:source.parentId}]:[];
    }
    if(action==='paste'){
      if(!appearanceClipboard||appearanceClipboard.documentId!==context.documentId)return [];
      return context.variantId&&context.screen
        ?pasteVariantAppearance(drawing,ids,appearanceClipboard.properties,model?.overridden??new Map(),context.screen,context.variantId)
        :pasteAppearance(drawing,ids,appearanceClipboard.properties);
    }
    if(action==='group')return grouping(drawing,ids,crypto.randomUUID());
    if(action==='ungroup')return ids.length!==1?[]:ungrouping(drawing,ids[0]??'');
    return alignment(drawing,ids,action);
  }
  function copyableRoots(drawing:CanvasModel,ids:readonly string[]){
    const roots=new Set(selectionRoots(drawing,ids));
    return drawing.orderedNodes.filter(n=>roots.has(n.id)&&(!n.designComponentOwnerId||n.designComponentOwnerId===n.id)&&!n.designOccurrence&&!n.authoredParentId).map(n=>n.id);
  }
  function copySelection(drawing:CanvasModel,ids:readonly string[]){
    const current=getContext();
    const roots=copyableRoots(drawing,ids);
    if(!current.documentId||current.authoringRoot||current.variantId||!roots.length)return;
    nodeClipboard={documentId:current.documentId,nodeIds:roots,revision:drawing.revision};updateControls();
  }
  function copyTarget(drawing:CanvasModel,ids:readonly string[],duplicate:boolean){
    const current=getContext();if(!current.screen)return null;
    const selected=ids.length===1?drawing.nodes.get(ids[0]??''):undefined;
    const roots=ids.map(id=>drawing.nodes.get(id));
    if(duplicate&&roots.length&&roots.every(n=>n?.parentId===roots[0]?.parentId))return roots[0]?.parentId??current.screen;
    if(!duplicate&&selected&&!selected.designComponentOwnerId&&!selected.authoredParentId&&drawing.kinds.get(selected.kind)?.canContainChildren&&!inheritedLock(drawing,selected.id))return selected.id;
    return current.screen;
  }
  function pasteNodes(drawing:CanvasModel,ids:readonly string[],duplicate:boolean){
    const current=getContext(),key=scopeKey(current);
    if(!key||!current.documentId||!canEdit(current.documentRole)||current.variantId||current.authoringRoot||current.revision!==drawing.revision||
      [...automatic.values()].some(entry=>entry.target.documentId===current.documentId&&entry.fields.size>0))return;
    const roots=duplicate?copyableRoots(drawing,ids):nodeClipboard?.documentId===current.documentId?nodeClipboard.nodeIds:[];
    const parent=copyTarget(drawing,duplicate?roots:ids,duplicate);
    if(!roots.length||!parent||inheritedLock(drawing,parent))return;
    const newNodeIds=roots.map(()=>crypto.randomUUID());
    const mutation=createDocumentCommand(current.documentId,'copy-nodes',{nodeIds:roots,targetParentId:parent,newNodeIds,
      expectedRevision:drawing.revision,sourceRevision:duplicate?drawing.revision:nodeClipboard!.revision});
    if(!canvasDrafts.has(key))canvasDrafts.set(key,draft());
    begin('component-authoring',{nodeId:newNodeIds[0]!,expectedRevision:drawing.revision},canvasDrafts.get(key),()=>{},mutation,false,newNodeIds);
  }
  function publishVisualActions(blocked:boolean){
    const ids=context.selectedIds??(context.selection?[context.selection.id]:[]),drawing=getCanvasModel(),available:VisualAction[]=[];
    if(drawing&&drawing.revision===context.revision&&ids.length){
      if(ids.length===1&&!drawing.nodes.get(ids[0]??'')?.designComponentOwnerId)available.push('copy');
      if(!context.authoringRoot&&!context.variantId&&copyableRoots(drawing,ids).length){available.push('copy-nodes');if(!blocked&&!ids.some(id=>inheritedLock(drawing,id)))available.push('duplicate-nodes');}
      if(!blocked&&!context.authoringVariant&&!ids.some(id=>inheritedLock(drawing,id)))for(const action of [...alignActions,'group','ungroup','paste','convert-group','convert-path'] as VisualAction[]){
        const changes=planAction(action,drawing,ids);
        if(changes.length&&(!context.variantId||changes.every(op=>op.action==='set'||op.action==='remove')))available.push(action);
      }
    }
    if(drawing&&drawing.revision===context.revision&&!blocked&&!context.authoringRoot&&!context.variantId&&nodeClipboard?.documentId===context.documentId)available.push('paste-nodes');
    models.visualActions.publish({visible:ids.length>0||available.includes('paste-nodes'),available,selectedIds:ids,
      canCreateComponent:!!createSelectionComponent&&!blocked&&!context.authoringRoot&&!context.variantId&&ids.length>0,createComponent:createSelectionComponent,
      variantVisibility:context.variantId&&context.screen&&node&&ids.length===1&&!blocked&&model&&!inheritedLock(model,node.id)
        ?{visible:definitionValue(node.properties.visible)!==false,toggle:()=>{
          const current=getContext();
          if(!node||current.selection?.id!==node.id||!current.screen||!current.variantId||current.revision===null)return;
          editBatch([{action:'set',nodeId:node.id,screenId:current.screen,variantId:current.variantId,
            properties:{visible:{type:'boolean',value:definitionValue(node.properties.visible)===false}}}],current.revision);
        }}:undefined,
      canDelete:!context.variantId&&Boolean(removeSelection)&&!blocked&&!context.authoringVariant&&ids.length>0&&!ids.includes(context.authoringRoot??'')&&(!drawing||!ids.some(id=>inheritedLock(drawing,id))),remove:()=>removeSelection?.(),run:action=>{
      const current=getContext(),drawing=getCanvasModel(),ids=current.selectedIds??[];
      if(!drawing||drawing.revision!==current.revision||current.documentId!==context.documentId)return;
      if(action==='copy-nodes'){copySelection(drawing,ids);return;}
      if(action==='paste-nodes'||action==='duplicate-nodes'){pasteNodes(drawing,ids,action==='duplicate-nodes');return;}
      if(action==='copy'){if(ids.length===1&&current.documentId){appearanceClipboard={documentId:current.documentId,properties:copyAppearance(drawing,ids[0]??'')};updateControls();}return;}
      if(ids.some(id=>inheritedLock(drawing,id)))return;
      const ops=planAction(action,drawing,ids);
      editBatch(ops.map(op=>current.variantId&&current.screen&&op.action==='set'?{...op,variantId:current.variantId,screenId:current.screen}:op),drawing.revision);
    }});
  }

  function boundParameter(nodeId:string|undefined,property:string){
    return model?.authoringDefinition?.bindings?.find(b=>b.nodeId===nodeId&&b.property===property);
  }
  function componentValue(v:NodePropertyValue):ComponentValue|null{
    switch(v.type){
      case 'string':return {valueType:'text',value:v.value};
      case 'number':return {valueType:'number',value:v.value};
      case 'boolean':return {valueType:'bool',value:v.value};
      case 'asset':return {valueType:'asset',assetId:v.assetId};
      case 'enum':return {valueType:'enum',value:v.value};
      case 'token':return {valueType:'token',tokenId:v.tokenId};
      case 'style':return {valueType:'style',styleId:v.styleId};
      default:return null;
    }
  }
  function authoringEdits(operations:NodeEdit[],current:Context):NodeEdit[]|null{
    if(!current.authoringRoot)return operations;
    const def=model?.authoringDefinition;
    if(resolvedModelKey!==modelKey)return null;
    if(!def)return !current.authoringVariant&&model?.nodes.get(current.authoringRoot)?operations:null;
    if(def.rootNodeId!==current.authoringRoot)return null;
    const result:NodeEdit[]=[],changes=new Map<string,ComponentValue>();
    for(const op of operations){
      if(op.action==='edit-component-contract'){
        const instanceAction=op.componentEdit?.action.startsWith('set-instance-')||op.componentEdit?.action==='reset-instance-overrides';
        if(instanceAction){if(current.authoringVariant||op.componentEdit?.nodeId!==current.selection?.id)return null;result.push(op);continue;}
        if(op.componentEdit?.definitionId!==def.id)return null;
        if(current.authoringVariant&&!['edit-variant','reset-variant','delete-variant','set-value'].includes(op.componentEdit.action))return null;
        result.push(op);continue;
      }
      if(op.action==='set-control-template-roles'){if(current.authoringVariant||op.nodeId!==def.id)return null;result.push(op);continue;}
      if(op.action!=='set'){
        if(current.authoringVariant||op.action==='remove'&&op.removeProperties?.some(name=>!!boundParameter(op.nodeId,name)))return null;
        result.push(op);continue;
      }
      const ordinary:NodeProperties={};
      for(const [property,value] of Object.entries(op.properties??{})){
        const binding=boundParameter(op.nodeId,property);
        if(!binding){if(current.authoringVariant)return null;ordinary[property]=value;continue;}
        const converted=value&&componentValue(value);if(!converted)return null;
        const previous=changes.get(binding.parameterId);
        if(previous&&JSON.stringify(previous)!==JSON.stringify(converted))return null;
        changes.set(binding.parameterId,converted);
      }
      if(Object.keys(ordinary).length)result.push({...op,properties:ordinary});
    }
    for(const [targetId,value] of changes)result.push({action:'edit-component-contract',nodeId:def.id,componentEdit:{action:'set-value',definitionId:def.id,targetId,variantId:current.authoringVariant??null,value}});
    return result;
  }
  function editBatch(operations:NodeEdit[], expectedRevision:number, settle:(confirmed:boolean)=>void=()=>{}) {
    const root=getContext().authoringRoot;
    if(root){const inside=(id:string)=>{const seen=new Set<string>();let n=model?.nodes.get(id);while(n&&!seen.has(n.id)){if(n.id===root)return true;seen.add(n.id);n=model?.nodes.get(n.parentId);}return false;};
      if(operations.some(op=>{if(op.action==='edit-component-contract'||op.action==='set-control-template-roles')return false;if(op.action==='add')return !op.parentId||!inside(op.parentId);if(op.action==='group'||op.action==='duplicate-group')return !op.nodeIds?.length||op.nodeIds.some(id=>id===root||!inside(id))||!!op.parentId&&!inside(op.parentId);return !inside(op.nodeId)||(op.nodeId===root&&['delete','move','ungroup','duplicate-group','convert-group','convert-path'].includes(op.action))||!!op.parentId&&!inside(op.parentId);}))return false;
    }
    const current=getContext(),key=scopeKey(current);
    if(current.variantId!==context.variantId||current.variantId&&operations.some(op=>
      (op.action!=='set'&&op.action!=='remove')||op.screenId!==current.screen||op.variantId!==current.variantId))return false;
    const translated=authoringEdits(operations,current);if(!translated)return false;operations=translated;
    if(!key||!canEdit(current.documentRole)||current.revision!==expectedRevision||operations.length===0||operations.length>128||!current.screen||[...automatic.values()].some(entry=>entry.target.documentId===current.documentId&&entry.fields.size>0))return false;
    if(!canvasDrafts.has(key))canvasDrafts.set(key,draft());
    return begin('edit-nodes',{nodeId:current.selection?.id??current.screen,expectedRevision,operations},canvasDrafts.get(key),settle);
  }

  function editLibraryContract(edit:components['schemas']['ComponentContractEdit'],expectedRevision:number):boolean {
    const current=getContext(),key=scopeKey(current);
    if(!key||!current.documentId||!current.screen||!canEdit(current.documentRole)||current.revision!==expectedRevision||current.variantId||current.authoringVariant||
      [...automatic.values()].some(entry=>entry.target.documentId===current.documentId&&entry.fields.size>0))return false;
    if(!canvasDrafts.has(key))canvasDrafts.set(key,draft());
    return begin('edit-nodes',{nodeId:current.selection?.id??current.screen,expectedRevision,operations:[{action:'edit-component-contract',nodeId:edit.definitionId,componentEdit:edit}]},canvasDrafts.get(key),()=>{});
  }

  function insertComponent(definitionId:string,placement:ComponentPlacement,expectedRevision:number):boolean {
    const current=getContext(),key=scopeKey(current);
    if(!key||!current.documentId||!canEdit(current.documentRole)||current.revision!==expectedRevision||current.variantId||current.authoringVariant||
      [...automatic.values()].some(entry=>entry.target.documentId===current.documentId&&entry.fields.size>0))return false;
    if(!canvasDrafts.has(key))canvasDrafts.set(key,draft());
    if(current.authoringRoot){let n=model?.nodes.get(placement.parentId);const seen=new Set<string>();while(n&&n.id!==current.authoringRoot&&!seen.has(n.id)){seen.add(n.id);n=model?.nodes.get(n.parentId);}if(n?.id!==current.authoringRoot)return false;}
    const nodeId=crypto.randomUUID();
    const mutation=createDocumentCommand(current.documentId,'insert-component-instance',{nodeId,definitionId,parentId:placement.parentId,
      position:placement.position,expectedRevision,placement:toApiNodeProperties(placement.properties)});
    return begin('component-authoring',{nodeId,expectedRevision},canvasDrafts.get(key),()=>{},mutation,true);
  }
  function hasDirtyDraft(){
    const {documentId}=getContext();
    return [...inspectorDrafts].some(([key,state])=>key.startsWith(documentId+':')&&state.values.size>0)||
      [...operations.values()].some(op=>op.documentId===documentId&&op.auto);
  }

  async function flushDrafts(){
    const origin=getContext();
    while(hasDirtyDraft()){
      const current=getContext();
      if(current.documentId!==origin.documentId||current.navigationEpoch!==origin.navigationEpoch||
        current.token!==origin.token||!canEdit(current.documentRole))return 'stale';
      const operation=[...operations.values()].find(op=>op.documentId===current.documentId);
      if(operation){
        if(operation.state!=='pending'||!operation.completion)return operation.state;
        await operation.completion;
        continue;
      }
      const ready=[...automatic.values()].filter(entry=>entry.target.documentId===current.documentId&&
        entry.target.token===current.token&&!entry.rejected&&entry.fields.size&&Number.isFinite(entry.due));
      if(!ready.length)return 'unsaved';
      for(const entry of ready)entry.due=0;
      pumpApply();
      if(![...operations.values()].some(op=>op.documentId===current.documentId))return 'unsaved';
    }
    return 'saved';
  }

  return {
    hasDirtyDraft,flushDrafts,
    refresh, editGeometry, editBatch, addFromToolbar, insertImage, insertComponent, editLibraryContract,
    get editPending() { return operations.has(scopeKey(getContext())??''); },
    clearDocument(id:string) {
      clearTimeout(applyTimer);
      applyTimer = undefined;
      if (context.documentId === id) {
        model = null; modelKey = modelScope = resolvedModelKey = null; loadedKey = undefined;
        palette = undefined; inspector = undefined; node = undefined;
        paletteFields.clear(); paletteOptionalFields.clear(); inspectorFields.clear();
        paletteControlKey = inspectorControlKey = null; commonFields = []; commonKey = '';
        optionalOpen = false; optionalHidden = true;
      }
      for (const op of operations.values()) if (op.documentId === id) op.settlePreview = null;
      for(const [state,entry] of automatic)if(entry.target.documentId===id)automatic.delete(state);
      for(const map of [operations,paletteDrafts,inspectorDrafts,canvasDrafts])for(const key of map.keys())if(key.startsWith(id+':'))map.delete(key);
      if(nodeClipboard?.documentId===id)nodeClipboard=null;
      if(appearanceClipboard?.documentId===id)appearanceClipboard=null;
      planApply();
    },
    clear() { clearTimeout(applyTimer); automatic.clear(); operations.clear(); paletteDrafts.clear(); inspectorDrafts.clear(); canvasDrafts.clear(); nodeClipboard=null; appearanceClipboard=null; }
  };
}
