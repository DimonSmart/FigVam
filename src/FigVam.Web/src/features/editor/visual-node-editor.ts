import { anchor, automaticParent, positioned, planConstraintChange, type ConstraintField } from '../../canvas/parent-constraints';
import { gridValue, gridPlacementFits, planTrackChange, type GridAxis, type TrackChange } from '../../canvas/grid-edit';
import { prepareNodeOperation, type Command, type Body, type NodeEdit } from './node-command';
import { createDocumentCommand, prepareAssetUpload, prepareAssetImport, classifyCommandFailure, type DocumentCommandOperation, type AssetUploadOperation } from '../../api/document-commands';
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
import { proportionalSize, inheritedLock } from '../../canvas/visual-geometry';
import type { CanvasModel, CanvasNode, CanvasKind, NodeProperties, PropertyDefinitions } from '../../canvas/canvas-model';
import type { NodePropertyValue, ResolvableValue, Theme } from '../../core/tokens/token-model';
import type { RawValue, PropertyModel, ControlDefinition } from '../../ui/property-control-contract';

interface Context {usageTarget?:import('../components/catalog').Usage|null;authoringRoot?:string|null;authoringVariant?:string|null;documentId:string|null;documentRole:string|null;revision:number|null;screen:string|null;variantId:string|null;selection?:{id:string;name?:string|null;kind:string}|null;selectedIds?:readonly string[];selectionIntent:number;navigationEpoch:number;token:string|null;theme:Theme}
interface Target extends Context {documentId:string;screen:string;revision:number;nodeId:string}
interface Model extends PropertyModel {authoringDefinition?:ComponentDefinition;nodes:ReadonlyMap<string,CanvasNode>;kinds:ReadonlyMap<string,CanvasKind & {kind:string}>;overridden?:ReadonlyMap<string,ReadonlySet<string>>}
interface CommandSelection {intent:number;nodeIds:readonly string[]}
interface Options {openPlayground?:ComponentInspectorProps['openPlayground'];findComponentUsages?(id:string,mode?:import('../components/catalog').UsageMode):void;createSelectionComponent?():void;decorateAuthoring?(ids:readonly string[],slots:readonly {id:string;name:string}[]):void;decorateInstanceSlot?(nodeId:string|null,name:string|null,regions:readonly {left:number;top:number;width:number;height:number}[]):void;selectAuthoringVariant?(id:string|null,name:string):void;models:ReturnType<typeof createPropertyFieldModels>;request:ApiClient;getContext():Context;readModel():Promise<Model>;getCanvasModel():CanvasModel|null;canGroup?():boolean;synchronize(revision:number,isCurrent:()=>boolean):Promise<boolean>;selectCommandResult(nodeIds:readonly string[]):void;closeInaccessibleDocument(status:number):void;previewProperties?(target:Target,properties:NodeProperties):void;onDrawingToolsChanged?(kinds:readonly string[]):void;removeSelection?():void;openTemplate?(rootId:string):void}
interface Draft {values:Map<string,RawValue>;error:string;status:string;coordinateParentId?:string}
interface Palette extends Draft {kind:string;parent:string|null|undefined;selectionId?:string;uploadStatus?:string;uploadError?:string}
interface Field extends ValueField {baseline:RawValue;signature:string;valueSignature?:string;hasValue?:boolean;lastRaw?:RawValue}
interface EditValue {raw:RawValue;value:NodePropertyValue}
interface Automatic {target:Target;fields:Map<string,EditValue>;due:number;rejected:boolean}
interface Operation {key:string;command:Command|'component-authoring';state:'ready'|'pending'|'uncertain'|'sync';mutation?:DocumentCommandOperation;draft:Draft;documentId:string;screen:string;selection?:CommandSelection;body:Body & {commandId:string};auto?:boolean;sent:Map<string,EditValue>;canvas?:boolean;settlePreview?:((confirmed:boolean)=>void)|null}
const retryable=(op:Operation|undefined)=>op?.state==='uncertain'||op?.state==='sync';
interface Upload {documentId:string;assetId:string;mutation:AssetUploadOperation;draft:Palette;state:'ready'|'pending'|'uncertain'|'sync';controller?:AbortController}
interface GeometryCommand {nodeId:string;expectedParentId:string;expectedRevision:number;properties:NodeProperties}
function propertyValue(value:ResolvableValue|undefined):NodePropertyValue|undefined{
  if(!value)return undefined;
  switch(value.type){case 'color':case 'shadow':case 'linearGradient':case 'string':case 'enum':case 'boolean':case 'asset':case 'style':case 'token':return value;case 'number':return {type:'number',value:value.value};case 'typography':if('value' in value)return value;}
  return undefined;
}
function definitionValue(value:unknown):unknown{return value&&typeof value==='object'&&'value' in value?value.value:undefined;}
import { createNodeValueSpec, createValueField, propertyLabel, shadowPreset, gradientPreset, type ValueField, type EditKind } from '../../ui/property-value';
import { createPropertyFieldModels, type FieldPresentation } from '../../ui/property-layout';

const canEdit = (role:string|null) => role === 'Owner' || role === 'Editor';
const sameRaw = (left:RawValue|undefined, right:RawValue|undefined) => JSON.stringify(left) === JSON.stringify(right);
const draft=():Draft=>({values:new Map<string,RawValue>(),error:'',status:''});
const paletteDraft=():Palette=>({...draft(),kind:'',parent:null});
const scopeKey = (context:Context) => context.documentId && context.screen && Number.isSafeInteger(context.revision) ?
  `${context.documentId}:${context.screen}` : null;

export function createVisualNodeEditor({
  models, request, getContext, readModel, getCanvasModel, synchronize, selectCommandResult, closeInaccessibleDocument, previewProperties = () => {}, onDrawingToolsChanged = () => {}, removeSelection, openTemplate, selectAuthoringVariant, decorateAuthoring, decorateInstanceSlot, createSelectionComponent, findComponentUsages, openPlayground
}:Options) {
  let assetFile:File|null=null,fileReset=0,optionalOpen=false,optionalHidden=true,addDisabled=true,paletteBlocked=true;
  function resetAssetFile(){assetFile=null;fileReset++;}
  const textStyledFields = new Set(['textColor', 'fontFamily', 'fontSize', 'fontWeight',
    'lineHeight', 'letterSpacing', 'fontStyle', 'fontFallback']);
  const borderStyledFields = new Set(['borderColor', 'borderWidth', 'cornerRadius', 'borderPattern', 'radiusTopLeft', 'radiusTopRight', 'radiusBottomRight', 'radiusBottomLeft']);
  const operations=new Map<string,Operation>(),paletteDrafts=new Map<string,Palette>(),inspectorDrafts=new Map<string,Draft>(),canvasDrafts=new Map<string,Draft>();
  let context:Context=getContext(),model:Model|null=null,modelKey:string|null=null,resolvedModelKey:string|null=null,modelScope:string|null=null,loadedKey:string|undefined,loadError='',queued=false;
  let palette:Palette|undefined,inspector:Draft|undefined,node:CanvasNode|undefined,paletteFields=new Map<string,Field>(),paletteOptionalFields=new Map<string,Field>(),inspectorFields=new Map<string,Field>();
  let paletteControlKey:string|null=null,inspectorControlKey:string|null|undefined=null;
  let loadingFocus:{id:string;key:string|undefined}|null=null,uploadDocument:string|null|undefined;
  const uploads=new Map<string,Upload>();
  const automatic=new Map<Draft,Automatic>();
  let commonFields:CommonField[]=[],commonKey='';
  let groupClipboard:{documentId:string;nodeId:string}|null=null;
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
  function scheduleApply(state:Draft,name:string,field:Field|undefined,immediate=false,previewOnly=false) {
    if(!field||!node)return;
    let entry=automatic.get(state);
    if (!entry) {
      const current = getContext();
      if(!current.documentId||!current.screen||current.revision===null)return;
      entry={target:{...current,documentId:current.documentId,screen:current.screen,revision:current.revision,nodeId:node.id},fields:new Map(),due:0,rejected:false};
      automatic.set(state, entry);
    }
    const result = field.validate(false);
    const value=propertyValue(result.value);
    if(state.values.has(name)&&value!==undefined&&!result.error)entry.fields.set(name,{raw:field.read(),value});
    else entry.fields.delete(name);
    entry.rejected = false;
    previewProperties(entry.target, Object.fromEntries([...entry.fields].map(([key, item]) => [key, item.value])));
    entry.due = previewOnly ? Infinity : Date.now() + (immediate ? 0 : 500);
    planApply();
  }

  function planApply() {
    clearTimeout(applyTimer);
    const current = getContext();
    if (!current.documentId || !canEdit(current.documentRole)) return;
    const ready = [...automatic.entries()].filter(([state, entry]) =>
      entry.fields.size && Number.isFinite(entry.due) && !entry.rejected && entry.target.token === current.token &&
      entry.target.documentId === current.documentId &&
      ![...operations.values()].some(op => op.documentId === entry.target.documentId));
    if (!ready.length) return;
    applyTimer = setTimeout(pumpApply, Math.max(0, Math.min(...ready.map(([, entry]) => entry.due)) - Date.now()));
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
          entry.rejected=true;state.error='Недопустимая область Grid или устаревшая геометрия.';updateControls();continue;
        }
      }
      const expectedRevision = Number.isSafeInteger(current.revision)
        ? current.revision : target.revision;
      const body = target.variantId
        ? { screenId: target.screen, variantId: target.variantId, nodeId: target.nodeId, expectedRevision, properties }
        : { nodeId: target.nodeId, properties, expectedParentId: Object.hasOwn(properties, 'x') || Object.hasOwn(properties, 'y') ? state.coordinateParentId : undefined };
      const key=scopeKey(target);if(!key)continue;
      const translated=target.authoringRoot&&current.authoringRoot===target.authoringRoot&&current.authoringVariant===target.authoringVariant?authoringEdits([{action:'set',nodeId:target.nodeId,properties}],current):null;
      if(target.authoringRoot&&!translated){entry.rejected=true;state.error='Изменение не разрешено в этом варианте или контекст компонента изменился.';updateControls();continue;}
      const op:Operation= { key, command: translated?'edit-nodes':target.variantId ? 'set-screen-variant-properties' : 'set-node-properties',
        state: 'ready', draft: state, documentId: target.documentId, screen: target.screen,
        body: { commandId: crypto.randomUUID(), ...body,...(translated?{expectedRevision,operations:translated}:{}) }, auto: true, sent };
      operations.set(key, op);
      send(op);
    }
    // A new edit or completed operation will wake blocked entries; do not spin.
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
      if (uploadDocument !== context.documentId) {
        resetAssetFile();
        uploadDocument = context.documentId;
      }
      const scope = scopeKey(context);
      const key = scope && `${scope}:${context.revision}:${context.variantId ?? "base"}:${context.navigationEpoch}:${context.authoringRoot??""}:${context.authoringVariant??""}`;
      const selectionId = context.selection?.id;
      // UI identity follows selection, not the document revision.
      const renderKey = `${scope}:${context.variantId ?? "base"}:${selectionId}:${context.selectedIds?.join(',')}:${context.documentRole}:${context.navigationEpoch}:${context.theme}:${context.authoringRoot??""}:${context.authoringVariant??""}`;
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
      loadError=errorMessage(error)|| 'Не удалось загрузить профиль и свойства.';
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
    const key = node && `${scope}:${context.variantId ?? "base"}:${context.authoringVariant??""}:${node.id}`;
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
    const required = Object.fromEntries(Object.entries(properties).filter(([, definition]) => definition?.required));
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
    for(const [name,definition] of Object.entries(definitions??{})){
      if(!model||!definition||!definition.type)continue;
      const controlDefinition:ControlDefinition={...definition,type:definition.type};
      const choices=definition.type==='Asset'?[...model.assets.values()]:definition.type==='TokenReference'||definition.type==='LinearGradient'||definition.tokenType!=null?[...model.tokens.values()]:null;
      const signature=JSON.stringify([definition,choices,Boolean(state),context.theme]);
      const valueSignature=JSON.stringify(values?.[name]??definition.defaultValue);
      const previous=existing.get(name);
      let field:Field;
      if(!previous||previous.signature!==signature){
        const spec=createNodeValueSpec(name,controlDefinition,model,values?.[name],prefix);
        field={...createValueField(spec,prefix+'-'+name,{onEdit:update,validateInitial:values?.[name]?.type==='token'}),baseline:spec.initial,signature,valueSignature};
        function update(kind:EditKind){
          if(!state||prefix==='visual-property'&&model&&node&&inheritedLock(model,node.id)&&name!=='editorLocked')return;
          const raw = field.read();
          const automaticField = prefix === 'visual-property';
          const discrete = kind === 'discrete' || kind === 'commit';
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
          if (sameRaw(field.baseline, raw) && !inFlight && !((name === 'shadow' || name === 'linearGradient') && !field.hasValue && state.values.has(name))) state.values.delete(name);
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
              const otherName=name==='width'?'height':'width',other=inspectorFields.get(otherName),defs=model.kinds.get(node.kind)?.properties;
              const width=node.properties.width??defs?.width?.defaultValue,height=node.properties.height??defs?.height?.defaultValue;
              const changed=propertyValue(field.validate(false).value);
              if(width?.type==='number'&&height?.type==='number'&&other&&changed?.type==='number'){
                const range=(key:string)=>({min:defs?.[key]?.minimum??0,max:defs?.[key]?.maximum??Infinity});
                const size=proportionalSize(width.value,height.value,name==='width'?changed.value-width.value:0,name==='height'?changed.value-height.value:0,range('width'),range('height'));
                if(size&&Math.abs(size[name==='width'?0:1]-changed.value)<1e-6){
                  const v={type:'number' as const,value:size[name==='width'?1:0]},otherDef=defs?.[otherName];
                  if(otherDef?.type){const raw=createNodeValueSpec(otherName,{...otherDef,type:otherDef.type},model,v,prefix).initial;other.write(raw);other.lastRaw=raw;state.values.set(otherName,raw);scheduleApply(state,otherName,other,discrete);}
                }else{state.error='Изменение нарушает ограничения пропорций.';updateControls();return;}
              }else{state.error='Для сохранения пропорций оба размера должны быть числовыми, без привязок к токенам.';updateControls();return;}
            }
            scheduleApply(state, name, field, discrete);
          }
          updateControls();
        }

      }else{
        field=previous;
        if(field.valueSignature!==valueSignature){
          field.baseline=createNodeValueSpec(name,controlDefinition,model,values?.[name],prefix).initial;
          field.valueSignature=valueSignature;
        }
      }
      field.hasValue=values?.[name]!==undefined;
      if(state?.values.has(name)){
        const raw=state.values.get(name);if(!sameRaw(field.read(),raw))field.write(raw??null);field.validate();
      }else if(!sameRaw(field.read(),field.baseline)){field.write(field.baseline);field.validate();}
      field.lastRaw=field.read();
      const entry:FieldPresentation={name,field};
      if(prefix==='visual-property'&&context.authoringRoot){const binding=boundParameter(node?.id,name);entry.componentParameter=model?.authoringDefinition?.parameters.find(p=>p.id===binding?.parameterId)?.name;entry.componentVariantOnly=!!context.authoringVariant&&!binding;}
      if(state&&prefix==='visual-property'){
        entry.onLeave=()=>finishApply(state);
        entry.onKey=event=>{
          if(event.nativeEvent.isComposing||!(event.target instanceof Element))return;
          if(event.key==='Enter'&&event.target.matches('input:not([type=search])')){event.preventDefault();finishApply(state);}
          if(event.key==='Escape'&&event.target.matches('input, textarea')&&!event.target.closest('.token-value-popover')){
            const op=[...operations.values()].find(item=>item.auto&&item.draft===state);
            if(op?.sent.has(name))return;
            state.values.delete(name);automatic.get(state)?.fields.delete(name);
            const pending=automatic.get(state);if(pending)previewProperties(pending.target,Object.fromEntries([...pending.fields].map(([key,item])=>[key,item.value])));
            field.write(field.baseline);field.lastRaw=field.read();field.validate();state.error='';updateControls();planApply();
          }
        };
      }
      if(prefix==='visual-property'){
        const overridden=Boolean(context.variantId&&model?.overridden?.get(node?.id??'')?.has(name));
        entry.variantOverride=overridden;
        const hasStyle=textStyledFields.has(name)?node?.properties.textStyle?.type==='style'||node?.properties.typography?.type==='token'&&name!=='textColor':
          borderStyledFields.has(name)&&node?.properties.borderStyle?.type==='style';
        const localOverride=!context.variantId&&hasStyle&&node?.properties[name]!==undefined;
        entry.styleOverride=Boolean(localOverride);
        if(localOverride&&state)entry.resetStyle=()=>{
          const current=getContext();if(current.variantId||!node||!canEdit(current.documentRole))return;
          begin('remove-node-properties',{nodeId:node.id,properties:[name],expectedRevision:current.revision},inspector);
        };
        if(!context.variantId&&state&&node&&node.properties[name]!==undefined&&!localOverride&&
          (['radiusTopLeft','radiusTopRight','radiusBottomRight','radiusBottomLeft'].includes(name) ||
            node.kind==='TextInput'&&['paddingTop','paddingRight','paddingBottom','paddingLeft','placeholderColor','focusBorderColor','focusBorderWidth','lineHeight'].includes(name)))entry.resetLocal=()=>{
          const current=getContext();if(current.variantId||!node||!canEdit(current.documentRole))return;
          begin('remove-node-properties',{nodeId:node.id,properties:[name],expectedRevision:current.revision},inspector);
        };
        if(overridden&&state)entry.resetVariant=()=>{
          const current=getContext();if(!current.variantId||!node||!canEdit(current.documentRole))return;
          begin('remove-screen-variant-override',{screenId:current.screen,variantId:current.variantId,nodeId:node.id,property:name,expectedRevision:current.revision},inspector);
        };
        if(name==='shadow'||name==='linearGradient'){
          const active=values?.[name]!==undefined||Boolean(state?.values.has(name));
          const inherited=active&&context.variantId&&values?.[name]!==undefined&&!overridden&&!state?.values.has(name);
          entry[name==='shadow'?'shadow':'gradient']={active,toggle:!state||inherited?undefined:()=>{
            const current=getContext();
            if(!node||!model||!canEdit(current.documentRole)||operations.has(scopeKey(current)??'')||resolvedModelKey!==modelKey)return;
            if(!active){
              const preset=createNodeValueSpec(name,controlDefinition,model,name==='shadow'?shadowPreset:gradientPreset,prefix).initial;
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
    const selected=prefix==='visual-property'&&state?node:undefined;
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
    view.publish({entries,inspector:prefix==='visual-property',splitActions,splitChild:!!gridParentLayout&&'value' in gridParentLayout&&gridParentLayout.value==='Split',gridChild:!!gridParentLayout&&'value' in gridParentLayout&&gridParentLayout.value==='Grid'&&!constraintActions?.absolute,gridActions,constraintActions});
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
    const upload = uploads.get(context.documentId??'');
    const uploading = upload?.state === 'pending';
    models.asset.publish({disabled:!editable||!!upload,fileReset,uploading,cancel:()=>upload?.controller?.abort(),dismiss:()=>{if(upload?.state==='uncertain'){uploads.delete(upload.documentId);resetAssetFile();if(palette)palette.uploadStatus='Новый импорт доступен. Проверьте список ресурсов: отменённая команда могла быть зафиксирована.';updateControls();}},dismissHidden:upload?.state!=='uncertain',choose:file=>{assetFile=file;if(palette)palette.uploadError=palette.uploadStatus='';updateControls();},submit:submitAsset,retry:retryAsset,retryHidden:!editable||(upload?.state!=='uncertain'&&upload?.state!=='sync'),
      status:uploading?'Загрузка изображения…':upload?.state==='uncertain'?'Подтверждение не получено. Повторите загрузку.':upload?.state==='sync'?'Загрузка подтверждена. Повторите обновление документа.':palette?.uploadStatus||'',error:palette?.uploadError||''});
    paletteBlocked=blocked||!!context.authoringVariant;
    for (const field of paletteFields.values()) field.setDisabled(blocked);
    for (const field of paletteOptionalFields.values()) field.setDisabled(blocked);
    for (const [name, field] of inspectorFields) field.setDisabled(!editable || !!context.authoringVariant&&!boundParameter(node?.id,name) || Boolean(model&&node&&inheritedLock(model,node.id)&&name!=='editorLocked') || Boolean(op && !op.canvas && !op.auto) || ((name==='width'||name==='height')&&!isFixedAxis(name)));
    for(const [name,field] of inspectorFields)field.setActionsDisabled(blocked||!!context.authoringVariant||!!boundParameter(node?.id,name)||!!(model&&node&&inheritedLock(model,node.id)&&name!=='editorLocked'));
    const validParent = model?.kinds.size && eligibleParent();
    const requiredReady = [...paletteFields.values()].every(field => field.validate(false).value !== undefined);
    const optionalReady = [...paletteOptionalFields].every(([name, field]) =>
      !palette?.values.has(name) || field.validate(false).value !== undefined);
    addDisabled=paletteBlocked||!validParent||!requiredReady||!optionalReady;
    const autoEntry = inspector?automatic.get(inspector):undefined;
    models.canvasFeedback.publish({error:canvas?.error||'',status:op?.canvas?operationStatus(op,'Сохранение геометрии…'):canvas?.status||'',retryHidden:!editable||!op?.canvas||!retryable(op),retry:()=>retryOperation(false)});
    const defaults = model?.kinds.get(palette?.kind??'')?.properties;
    const geometry = ['width', 'height', 'x', 'y'].map(name => definitionValue(defaults?.[name]?.defaultValue));
    const geometryHint = geometry.every(Number.isFinite) ?
      `Размер ${geometry[0]} × ${geometry[1]}, положение X ${geometry[2]}, Y ${geometry[3]}.` : '';
    const loading = scopeKey(context) && !model && !loadError ? 'Загрузка профиля…' : '';
    const paletteStatus = !validParent && model?.kinds.size ?
      'Выбранный слой не допускает дочерние элементы. Укажите экран или выберите контейнер.' :
      model && !model.kinds.size ? 'Профиль документа не содержит визуальных видов.' : geometryHint;
    const kinds=[...model?.kinds.keys()??[]],parents=context.screen?[{value:context.authoringRoot??context.screen,text:context.authoringRoot?'Корень компонента':'Выбранный экран'}]:[];
    if(node&&context.selection&&node.id!==context.authoringRoot)parents.push({value:node.id,text:`Выбранный слой · ${context.selection.name?.trim()||context.selection.kind}`});
    const hidden=!scopeKey(context)||!editable,formHidden=!model?.kinds.size;
    models.palette.publish({hidden,formHidden,blocked,addDisabled,kind:palette?.kind??'',kinds,parent:currentParent(),parents,optionalHidden,optionalOpen,
      Required:models.required.Component,Optional:models.optional.Component,changeKind,changeParent,toggleOptional:open=>{optionalOpen=open;},submit:submitPalette,
      loadRetryHidden:!loadError,loadRetry:retryLoad,retryHidden:!editable||!adding||!retryable(op),retry:()=>retryOperation(false),
      error:loadError||palette?.error||'',status:adding?operationStatus(op,'Добавление элемента…'):loading||[palette?.status,paletteStatus].filter(Boolean).join(' ')});
    const tabInspector:TabInspectorProps|undefined = node?.tabControl&&context.documentId&&context.revision!==null&&!context.variantId?{
      nodeId:node.id,config:node.tabControl,targetKey:context.usageTarget?.kind==='TabItemTemplate'?context.usageTarget.targetKey:undefined,showCommon:context.usageTarget?.kind==='TabHeaderTemplate',documentId:context.documentId,revision:context.revision,request,blocked:blocked||!!(model&&inheritedLock(model,node.id)),openTemplate,openPlayground,
      apply:operations=>editBatch(operations,context.revision!),
    }:undefined;
    const controlTemplateInspector:ControlTemplateInspectorProps|undefined = node&&['NumericInput','Button','Checkbox','RadioButton','Switch','TextInput','Slider','ProgressBar','Select','ComboBox','DatePicker','TimePicker','ColorPicker'].includes(node.kind)&&context.documentId&&context.revision!==null&&!context.variantId?{
      nodeId:node.id,kind:node.kind,config:node.controlTemplate,targetRole:context.usageTarget?.kind==='ControlPartTemplate'?context.usageTarget.targetKey:undefined,showFull:context.usageTarget?.kind==='ControlFullTemplate',documentId:context.documentId,revision:context.revision,
      contentSlots:(node.kind==='Button'||node.kind==='TextInput')&&model?[...new Set([...model.nodes.values()].filter(child=>child.parentId===context.selection?.id).map(child=>child.properties.controlSlot?.type==='string'&&child.properties.controlSlot.value?child.properties.controlSlot.value:'Content'))]:[],
      request,blocked:blocked||!!(model&&inheritedLock(model,node.id)),openTemplate,openPlayground,
      apply:operations=>editBatch(operations,context.revision!),
    }:undefined;
    const componentSource:ComponentInspectorProps|undefined=node&&model&&context.documentId&&context.revision!==null&&!context.variantId?{
      node, openDefinition:openTemplate,openPlayground,findUsages:findComponentUsages,authoringRoot:context.authoringRoot, authoringVariant:context.authoringVariant, selectVariant:selectAuthoringVariant, decorate:decorateAuthoring,decorateInstanceSlot, selectLayer:id=>selectCommandResult([id]), nodes:model.nodes, properties:model.kinds.get(node.kind)?.properties??{}, tokens:model.tokens, assets:model.assets,styles:model.styles,theme:context.theme,
      documentId:context.documentId,revision:context.revision,request,blocked:blocked||inheritedLock(model,node.id),
      apply:operations=>editBatch(operations,context.revision!),
      submit:mutation=>{if([...automatic.values()].some(entry=>entry.target.documentId===context.documentId&&entry.fields.size))return false;return begin('component-authoring',{nodeId:node!.id,expectedRevision:context.revision},inspector,null,mutation);}
    }:undefined;
    const selectedNodeId=node?.id;
    const repeaterInspector=node&&model&&context.documentId&&context.revision!==null&&!context.variantId&&(node.repeater||model.kinds.get(node.kind)?.canContainChildren&&[2,3].includes([...model.nodes.values()].filter(child=>child.parentId===selectedNodeId).length))?{
      node,nodes:model.nodes,kinds:model.kinds,documentId:context.documentId,revision:context.revision,request,blocked:blocked||inheritedLock(model,node.id),apply:(operations:NodeEdit[])=>editBatch(operations,context.revision!),
    }:undefined;
    models.inspectorPanel.publish({repeaterInspector,tabInspector,controlTemplateInspector,componentSource,hidden:!scopeKey(context)||!context.selection,formHidden:!node||!model?.kinds.has(node.kind)||(context.selectedIds?.length??0)>1,blocked,resetHidden:!editable||!inspector?.values.size,
      Fields:models.inspector.Component,submit:()=>finishApply(inspector),reset:resetInspector,loadRetryHidden:!loadError,loadRetry:retryLoad,
      retryHidden:!editable||!(editing&&retryable(op)||autoEntry?.rejected&&autoEntry.fields.size),retry:()=>retryOperation(true),error:loadError||inspector?.error||'',
      status:editing?operationStatus(op,'Сохранение свойств…'):loading||(autoEntry?.fields.size&&!autoEntry.rejected?'Сохранение свойств…':inspector?.status||'')});
    publishCommonProperties(blocked);
    publishVisualActions(blocked);
    onDrawingToolsChanged(!hidden&&!formHidden&&!paletteBlocked?kinds:[]);
  }

  function operationStatus(op:Operation|undefined,pending:string) {
    return op?.state==='sync'?'Команда подтверждена. Повторите обновление.':op?.state === 'uncertain' ? 'Подтверждение не получено. Повторите ту же команду.' : pending;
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

  function submitAsset(source?:{mode:'URL'|'SVG source';value:string}){
    const current=getContext(),file=assetFile;
    const scope = scopeKey(current);
    if((!source&&!file)||!scope||!current.documentId||!canEdit(current.documentRole)||uploads.has(current.documentId)) return;
    // Uploads may start before the async palette render finishes. Bind the
    // operation to its scoped draft rather than the potentially unset UI field.
    if (!paletteDrafts.has(scope))
      paletteDrafts.set(scope, paletteDraft());
    const currentDraft=paletteDrafts.get(scope);if(!currentDraft)return;
    if(source?.mode==='SVG source'){
      const value=source.value.replace(/^\uFEFF/,'');
      const declaration=/^<\?xml\s+[^?]*?\bencoding\s*=\s*['"]([^'"]+)['"]/i.exec(value);
      if(declaration?.[1]&&declaration[1].toLowerCase()!=='utf-8'){
        currentDraft.uploadError='SVG source должен использовать UTF-8.';updateControls();return;
      }
      source={...source,value};
    }
    const assetId=crypto.randomUUID();
    const mutation=source?.mode==='URL'?prepareAssetImport(current.documentId,assetId,source.value):
      source?.mode==='SVG source'?prepareAssetUpload(current.documentId,assetId,new Blob([source.value],{type:'image/svg+xml'})):
      prepareAssetUpload(current.documentId,assetId,file!,undefined,file!.type || (file!.name.toLowerCase().endsWith('.apng') ? 'image/apng' : undefined));
    const op:Upload={documentId:current.documentId,assetId,mutation,draft:currentDraft,state:'ready'};
    uploads.set(op.documentId, op);
    sendUpload(op);
  }
  function retryAsset(){
    const op = uploads.get(getContext().documentId??'');
    if ((op?.state === 'uncertain'||op?.state==='sync') && canEdit(getContext().documentRole)) sendUpload(op);
  }

  async function sendUpload(op:Upload) {
    if(op.state==='pending'||uploads.get(op.documentId)!==op)return;
    const view=getContext();
    const visible=()=>getContext().documentId===op.documentId&&getContext().token===view.token&&getContext().navigationEpoch===view.navigationEpoch;
    const current=()=>uploads.get(op.documentId)===op&&visible()&&canEdit(getContext().documentRole);
    op.state='pending';op.controller=new AbortController();op.draft.uploadError=op.draft.uploadStatus='';
    updateControls();
    try {
      const result=await op.mutation.execute({request,isCurrent:current,signal:op.controller.signal,
        validate:ack=>{if(!ack.affectedIds.includes(op.assetId))throw new TypeError('Некорректное подтверждение загрузки');},
        synchronize:ack=>synchronize(ack.revision,current)});
      if(uploads.get(op.documentId)!==op)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced'){
        uploads.delete(op.documentId);
        if(visible())resetAssetFile();
        op.draft.uploadStatus='Изображение загружено. Выберите его в поле «Ассет».';
      }else if(result.kind==='confirmed')op.state='sync';
      else if(result.kind==='uncertain'){op.state='uncertain';if(op.controller?.signal.aborted)op.draft.uploadError='Загрузка отменена; команда могла быть зафиксирована. Повторите её для проверки или закройте сообщение.';}
      else if(result.kind==='rejected'||result.kind==='conflict'){
        uploads.delete(op.documentId);
        const error=result.error;
        if(error instanceof ApiError){
          if(error.code==='DOCUMENT_NOT_FOUND'){if(visible())closeInaccessibleDocument(error.status);return;}
          op.draft.uploadError=error.code==='ASSET_LIMIT_EXCEEDED'?'Достигнут лимит ассетов документа.':
            error.status===413?'Файл превышает 5 МиБ.':
            error.code?.startsWith('ASSET_DOWNLOAD')||error.code==='ASSET_URL_FORBIDDEN'||error.code==='INVALID_ASSET_URL'||error.code==='ASSET_CONTENT_TYPE_MISMATCH'?error.message:
            error.status===400||error.status===415?'Сервер отклонил изображение. Выберите допустимый PNG, APNG, JPEG, GIF, WebP или SVG.':error.message;
        }else op.draft.uploadError=errorMessage(error);
      }
    }finally{
      op.controller=undefined;
      if(visible())refresh();
    }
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
    if(context.authoringVariant||!palette||!kind||!eligibleParent() || !canEdit(getContext().documentRole)) return;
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
    const required=readProperties(paletteFields,paletteFields.keys());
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
    if (entry) previewProperties(entry.target, {});
    automatic.delete(inspector);
    inspector.values.clear();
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

  function begin(command:Operation['command'],body:Body,state:Draft|undefined,canvas:((confirmed:boolean)=>void)|null=null,mutation?:DocumentCommandOperation,selectCreated=false) {
    const current = getContext(), key = scopeKey(current);
    if(current.authoringRoot&&command==='remove-node-properties'&&Array.isArray(body.properties)&&(current.authoringVariant||body.properties.some(name=>!!boundParameter(body.nodeId,name))))return false;
    if(!state||!key||!current.documentId||!current.screen||scopeKey(context)!==key || context.revision !== current.revision ||
      context.selection?.id !== current.selection?.id || context.authoringRoot!==current.authoringRoot || context.authoringVariant!==current.authoringVariant || operations.has(key) ||
      resolvedModelKey !== modelKey) return false;
    const group = body.operations?.find(item => item.action === 'group' || item.action === 'duplicate-group');
    const ungroup = body.operations?.find(item => item.action === 'ungroup');
    let nodeIds = command === 'add-node' || selectCreated ? [body.nodeId] : group ? [group.nodeId] : [];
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

  async function send(op:Operation) {
    const { token, navigationEpoch } = getContext(), adding = op.command === 'add-node';
    const visible = (view: Context) => view.documentId === op.documentId && view.navigationEpoch === navigationEpoch && view.token === token;
    const current = () => {
      const view = getContext();
      return operations.get(op.key) === op && view.token === token &&
        (op.auto || visible(view) && canEdit(view.documentRole));
    };
    if(op.state==='pending')return;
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
        validate:ack=>{if(op.command==='component-authoring')return;if(op.command==='edit-nodes' ? ack.revision!==Number(op.body.expectedRevision)+1 : ack.nodeId!==op.body.nodeId)throw new TypeError('Некорректное подтверждение элемента');},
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
          if (visible(view)) previewProperties(entry.target, Object.fromEntries([...entry.fields].map(([key, item]) => [key, item.value])));
          entry.target.revision = result.revision;
        }
        if (!op.draft.values.size) automatic.delete(op.draft);
      } else {
        op.draft.values.clear();
        op.draft.coordinateParentId = undefined;
      }
      op.draft.status = adding ? 'Элемент добавлен.' : op.canvas ? 'Геометрия сохранена.' : 'Свойства сохранены.';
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
        op.draft.error = property + (error.detail || error.message);
        if (op.auto && automatic.has(op.draft)) {
          const entry=automatic.get(op.draft);if(entry){entry.rejected=true;if(visible(getContext()))previewProperties(entry.target,{});}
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
    const ids=context.selectedIds??[],key=[context.documentId,context.revision,context.variantId,context.theme,...ids].join(':');
    const nodes=ids.flatMap(id=>{const n=model?.nodes.get(id);return n?[n]:[];});
    const commonBlocked=blocked||key!==commonKey&&resolvedModelKey!==modelKey||!model||nodes.length!==ids.length||nodes.some(n=>!!model&&inheritedLock(model,n.id));
    if(model&&resolvedModelKey===modelKey&&(key!==commonKey||(!commonFields.length&&nodes.length===ids.length&&ids.length>1))){
      commonKey=key;commonFields=[];
      const first=nodes[0],data=model;
      if(first&&data&&ids.length>1&&nodes.length===ids.length){
        for(const [name,def] of Object.entries(data.kinds.get(first.kind)?.properties??{})){
          if(!def?.type||!nodes.every(n=>commonPropertyEligible(data,n,name)))continue;
          const signature=(d:typeof def)=>{const {defaultValue,required,...rest}=d;return JSON.stringify(rest);};
          if(!nodes.every(n=>{const other=data.kinds.get(n.kind)?.properties[name];return !!other&&signature(other)===signature(def);}))continue;
          const values=nodes.map(n=>n.properties[name]??data.kinds.get(n.kind)?.properties[name]?.defaultValue);
          const mixed=values.some(v=>JSON.stringify(v)!==JSON.stringify(values[0]));
          const field=createValueField(createNodeValueSpec(name,{...def,type:def.type},data,values[0],'visual-common'),'visual-common-'+name);
          commonFields.push({name,field,mixed,apply:()=>{
            const current=getContext();if(current.revision!==context.revision||key!==commonKey||!current.screen||current.revision===null||JSON.stringify(current.selectedIds)!==JSON.stringify(ids))return;
            const validation=field.validate(),value=propertyValue(validation.value);if(validation.error||!value)return;
            const operations=commonPropertyEdit(data,ids,name,value);
            if(!operations.length){const scope=scopeKey(current);if(scope){if(!canvasDrafts.has(scope))canvasDrafts.set(scope,draft());const feedback=canvasDrafts.get(scope);if(feedback)feedback.error='Изменение несовместимо с ограничениями выбранных элементов.';updateControls();}return;}
            editBatch(operations.map(op=>({...op,...(current.variantId?{screenId:current.screen??undefined,variantId:current.variantId}:{})})),current.revision);
          }});
        }
      }
    }
    for(const item of commonFields){item.field.setDisabled(commonBlocked);item.field.setActionsDisabled(commonBlocked);}
    models.commonProperties.publish({keyValue:key,visible:ids.length>1,fields:commonFields,blocked:commonBlocked});
  }
  const alignActions:AlignAction[]=['left','right','top','bottom','centerX','centerY','distributeX','distributeY'];
  function planAction(action:VisualAction,drawing:CanvasModel,ids:readonly string[]):NodeEdit[]{
    if(action==='copy'||action==='copy-group')return [];
    if(action==='duplicate-group'||action==='paste-group'){
      const id=action==='paste-group'&&groupClipboard?.documentId===context.documentId?groupClipboard.nodeId:action==='duplicate-group'&&ids.length===1?ids[0]:undefined;
      const source=id?drawing.nodes.get(id):undefined;
      return source?.kind==='Group'?[{action:'duplicate-group',nodeId:crypto.randomUUID(),nodeIds:[source.id],parentId:source.parentId}]:[];
    }
    if(action==='convert-group'){
      const source=ids.length===1?drawing.nodes.get(ids[0]??''):undefined;
      return source?.kind==='Frame'&&source.properties.editorGroup?.type==='boolean'&&source.properties.editorGroup.value?[{action:'convert-group',nodeId:source.id,parentId:source.parentId}]:[];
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
  function publishVisualActions(blocked:boolean){
    const ids=context.selectedIds??(context.selection?[context.selection.id]:[]),drawing=getCanvasModel(),available:VisualAction[]=[];
    if(drawing&&drawing.revision===context.revision&&ids.length){
      if(ids.length===1){available.push('copy');if(drawing.nodes.get(ids[0]??'')?.kind==='Group')available.push('copy-group');}
      if(!blocked&&!context.authoringVariant&&!ids.some(id=>inheritedLock(drawing,id)))for(const action of [...alignActions,'group','ungroup','paste','duplicate-group','convert-group','paste-group'] as VisualAction[]){
        if(planAction(action,drawing,ids).length)available.push(action);
      }
    }
    models.visualActions.publish({visible:ids.length>0,available,selectedIds:ids,
      canCreateComponent:!!createSelectionComponent&&!blocked&&!context.authoringRoot&&!context.variantId&&ids.length>0,createComponent:createSelectionComponent,
      canDelete:Boolean(removeSelection)&&!blocked&&!context.authoringVariant&&ids.length>0&&!ids.includes(context.authoringRoot??'')&&(!drawing||!ids.some(id=>inheritedLock(drawing,id))),remove:()=>removeSelection?.(),run:action=>{
      const current=getContext(),drawing=getCanvasModel(),ids=current.selectedIds??[];
      if(!drawing||drawing.revision!==current.revision||current.documentId!==context.documentId)return;
      if(action==='copy-group'){const source=ids.length===1?drawing.nodes.get(ids[0]??''):undefined;if(current.documentId&&source?.kind==='Group'){groupClipboard={documentId:current.documentId,nodeId:source.id};updateControls();}return;}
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
    if(!def||def.rootNodeId!==current.authoringRoot||resolvedModelKey!==modelKey)return null;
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
      if(operations.some(op=>{if(op.action==='edit-component-contract'||op.action==='set-control-template-roles')return false;if(op.action==='add')return !op.parentId||!inside(op.parentId);if(op.action==='group'||op.action==='duplicate-group')return !op.nodeIds?.length||op.nodeIds.some(id=>id===root||!inside(id))||!!op.parentId&&!inside(op.parentId);return !inside(op.nodeId)||(op.nodeId===root&&['delete','move','ungroup','duplicate-group','convert-group'].includes(op.action))||!!op.parentId&&!inside(op.parentId);}))return false;
    }
    const current=getContext(),key=scopeKey(current);
    const translated=authoringEdits(operations,current);if(!translated)return false;operations=translated;
    if(!key||!canEdit(current.documentRole)||current.revision!==expectedRevision||operations.length===0||operations.length>128||!current.screen||[...automatic.values()].some(entry=>entry.target.documentId===current.documentId&&entry.fields.size>0)||uploads.has(current.documentId??''))return false;
    if(!canvasDrafts.has(key))canvasDrafts.set(key,draft());
    return begin('edit-nodes',{nodeId:current.selection?.id??current.screen,expectedRevision,operations},canvasDrafts.get(key),settle);
  }

  function editLibraryContract(edit:components['schemas']['ComponentContractEdit'],expectedRevision:number):boolean {
    const current=getContext(),key=scopeKey(current);
    if(!key||!current.documentId||!current.screen||!canEdit(current.documentRole)||current.revision!==expectedRevision||current.variantId||current.authoringVariant||
      [...automatic.values()].some(entry=>entry.target.documentId===current.documentId&&entry.fields.size>0)||uploads.has(current.documentId))return false;
    if(!canvasDrafts.has(key))canvasDrafts.set(key,draft());
    return begin('edit-nodes',{nodeId:current.selection?.id??current.screen,expectedRevision,operations:[{action:'edit-component-contract',nodeId:edit.definitionId,componentEdit:edit}]},canvasDrafts.get(key),()=>{});
  }

  function insertComponent(definitionId:string,placement:ComponentPlacement,expectedRevision:number):boolean {
    const current=getContext(),key=scopeKey(current);
    if(!key||!current.documentId||!canEdit(current.documentRole)||current.revision!==expectedRevision||current.variantId||current.authoringVariant||
      [...automatic.values()].some(entry=>entry.target.documentId===current.documentId&&entry.fields.size>0)||uploads.has(current.documentId))return false;
    if(!canvasDrafts.has(key))canvasDrafts.set(key,draft());
    if(current.authoringRoot){let n=model?.nodes.get(placement.parentId);const seen=new Set<string>();while(n&&n.id!==current.authoringRoot&&!seen.has(n.id)){seen.add(n.id);n=model?.nodes.get(n.parentId);}if(n?.id!==current.authoringRoot)return false;}
    const nodeId=crypto.randomUUID();
    const mutation=createDocumentCommand(current.documentId,'insert-component-instance',{nodeId,definitionId,parentId:placement.parentId,
      position:placement.position,expectedRevision,placement:toApiNodeProperties(placement.properties)});
    return begin('component-authoring',{nodeId,expectedRevision},canvasDrafts.get(key),()=>{},mutation,true);
  }
  return {
    refresh, editGeometry, editBatch, addFromToolbar, insertImage, insertComponent, editLibraryContract,
    get editPending() { return operations.has(scopeKey(getContext())??''); },
    clearDocument(id:string) {
      clearTimeout(applyTimer);
      applyTimer = undefined;
      resetAssetFile();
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
      uploads.get(id)?.controller?.abort();uploads.delete(id);
      if(groupClipboard?.documentId===id)groupClipboard=null;
      if(appearanceClipboard?.documentId===id)appearanceClipboard=null;
      planApply();
    },
    clear() { clearTimeout(applyTimer); automatic.clear(); operations.clear(); for(const upload of uploads.values())upload.controller?.abort(); uploads.clear(); paletteDrafts.clear(); inspectorDrafts.clear(); canvasDrafts.clear(); groupClipboard=null; appearanceClipboard=null; }
  };
}
