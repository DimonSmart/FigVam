import { inheritedLock } from './visual-geometry';
import { anchor } from './parent-constraints';
import { DocumentFontRegistry } from './document-font-registry';
import { loadPreviewFonts } from './preview-fonts';
import { previewSurface } from './preview-surface';
import { initializeScrollContainers, reconcileScreen, renderScreen, type DemoValue, type RenderModel } from './screen-renderer.js';
import { resolvePropertyToken } from '../core/tokens/token-resolution';
import { number, node, kind, box, properties, token, nodeProperty } from './render-model';
import { requiredRecord, text, array, errorMessage, aborted } from '../api/decode';
import { ApiError, type ApiClient } from '../api/api-client';
import type { components } from '../api/schema.generated';
import type { DesignToken, NodePropertyValue, ResolvableValue, Theme } from '../core/tokens/token-model';
import type { PreviewChromeSink as PreviewChrome, RenderFeedbackSink as RenderFeedback } from './chrome-contracts';
import type { CanvasNode, CanvasKind, LayoutBox, NodeProperties } from './canvas-model';
type Schema=components['schemas'];
type PreviewTrigger=Schema['PreviewTrigger'];
type PreviewAction={type:'setDemoValue';nodeId:string}|{type:'resetPreview'}|{type:'other'};
interface Scenario {nodeId:string;event:number;actions:PreviewAction[]}
interface Playback {selection:{screenId:string;datasetId:string|null;variantId:string|null};overlays:string[];values:Record<string,string|null>;canGoBack:boolean}
interface Asset {id:string;width:number;height:number;contentType?:string}
interface Style {id:string;name:string;type:number|string}
interface Resources {fontFamilies?: ReadonlyMap<string,string>;kinds:Map<string,CanvasKind & {kind:string}>;assets:Map<string,Asset>;tokens:Map<string,DesignToken>;styles:Map<string,Style>}
interface DrawingModel extends Omit<RenderModel,'theme'|'assets'|'kinds'|'tokens'>, Resources {
  screen:string;revision:number;theme:Theme;scenarios:Scenario[];diagnostics:Diagnostic[];orderedNodes:CanvasNode[];sourceNodes:CanvasNode[];
}
interface Diagnostic {objectId:string;property:string;message:string;code:string}
interface View {host:HTMLElement;feedback:RenderFeedback;controller:AbortController|null;key:string|null;model:DrawingModel|null;selected:HTMLElement|null}
interface Screen {id:string;dimensions:{width:number;height:number}}
interface InputContext {documentId:string|null;revision:number|null;screen?:Screen;selection?:{id:string}|null;selectedIds?:readonly string[];tokens:unknown[];styles?:unknown[];variantId:string|null}
type Context=Omit<InputContext,'documentId'|'revision'|'screen'>&{documentId:string;revision:number;screen:Screen};
interface Options {chrome:PreviewChrome;publishMode(next:boolean):void;element(id:string):HTMLElement;request:ApiClient;getContext():InputContext;closeInaccessibleDocument(status:number):void;onDesignChange():void}
type Query=Record<string,string|number>;
interface Page<T>{items:T[];diagnostics:Diagnostic[];overrides:{nodeId:string;properties:NodeProperties}[];renderNodes?:CanvasNode[]}
function diagnostic(value:unknown):Diagnostic{const d=requiredRecord(value);return{objectId:text(d.objectId),property:text(d.property),message:text(d.message),code:text(d.code)};}
function scenario(value:unknown):Scenario{const v=requiredRecord(value);return{nodeId:text(v.nodeId),event:number(v.event),actions:array(v.actions,a=>{const x=requiredRecord(a);return x.type==='setDemoValue'?{type:'setDemoValue',nodeId:text(x.nodeId)}:x.type==='resetPreview'?{type:'resetPreview'}:{type:'other'};})};}
function playbackValue(value:unknown):Playback{const p=requiredRecord(value),selection=requiredRecord(p.selection);return{selection:{screenId:text(selection.screenId),datasetId:selection.datasetId==null?null:text(selection.datasetId),variantId:selection.variantId==null?null:text(selection.variantId)},overlays:array(p.overlays,text),values:Object.fromEntries(Object.entries(requiredRecord(p.values)).map(([id,v])=>[id,v==null?null:text(v)])),canGoBack:p.canGoBack===true};}
function asset(value:unknown):Asset{const a=requiredRecord(value);return{id:text(a.id),width:number(a.width),height:number(a.height),contentType:typeof a.contentType==='string'?a.contentType:undefined};}
function style(value:unknown):Style{const a=requiredRecord(value);return{id:text(a.id),name:text(a.name),type:typeof a.type==='number'?a.type:text(a.type)};}
function scalar(value:ResolvableValue|null|undefined):unknown{return value&&'value' in value?value.value:undefined;}
function newView(host:HTMLElement,feedback:RenderFeedback):View{return{host,feedback,controller:null,key:null,model:null,selected:null};}
function inputControl(el:Element|null):el is HTMLInputElement|HTMLTextAreaElement{return el instanceof HTMLInputElement||el instanceof HTMLTextAreaElement;}


export function createVisualScreens({ chrome, publishMode, element, request, getContext, closeInaccessibleDocument, onDesignChange }:Options) {
  const boundary = element('screen-boundary');
  const viewport = element('preview-viewport');
  let activeTheme:Theme = 'Light';
  function selectTheme(theme:Theme) {
    activeTheme = theme;
    chrome.patch({theme});
  }
  const design=newView(boundary,chrome.design);
  const preview=newView(viewport,chrome.preview);
  let context:Context|null=null,contextKey:string|null=null,controller:AbortController|null=null;
  let isPreview=false,triggers:PreviewTrigger[]=[],playback:Playback|null=null,playbackRequest:AbortController|null=null,resizeTimer:ReturnType<typeof setTimeout>|undefined;
  let activeScenarios:Scenario[]=[];
  const inputValues=new Map<string,DemoValue>();
  const designTabs=new Map<string,string>();
  let lastRevealedSelection:string|null=null;
  const previewTabs=new Map<string,string>();
  const headerStates=new Map<string,number>();
  const numericPartStates=new Map<string,number>(),numericDrafts=new Map<string,string>();
  const numericOwners=new Set<string>(),numericEditorStates=new Map<string,string>();
  const guid=/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
  function tabParameters(previewMode:boolean):Query {
    const values=previewMode?Object.fromEntries(Object.entries(playback?.values??{}).filter(([,v])=>v===null||typeof v==='string'&&guid.test(v))):{};
    return {tabSelections:JSON.stringify({...values,...Object.fromEntries(previewMode?previewTabs:designTabs)}),tabHeaderStates:JSON.stringify(Object.fromEntries(headerStates))};
  }
  function numericParameters(previewMode:boolean):Query{
    if(!previewMode)return {};
    const values:Record<string,number>={};
    for(const id of numericOwners){
      if(Object.keys(values).length>=128)break;
      const raw=inputValues.get(id)??playback?.values[id];
      if((typeof raw==='number'||typeof raw==='string'&&raw.trim())&&Number.isFinite(Number(raw)))values[id]=Number(raw);
    }
    return {numericValues:JSON.stringify(values),controlPartStates:JSON.stringify(Object.fromEntries(numericPartStates))};
  }
  let splitPreviewTimer:ReturnType<typeof setTimeout>|undefined;
  let previewLayoutRequest:AbortSignal|null=null;
  let splitPreviewDirty=false;
  const splitPrefix=(screen:string,variant:string|null)=>'split:'+screen+':'+(variant??'base')+':';
  function splitParameters(screen:string,variant:string|null):Query {
    const prefix=splitPrefix(screen,variant);
    const entries=[...inputValues].flatMap(([key,value])=>key.startsWith(prefix)&&typeof value==='number'
      ?[[key.slice(prefix.length),value] as const]:[]);
    return entries.length?{splitRatios:JSON.stringify(Object.fromEntries(entries))}:{};
  }
  function changePreviewSplit(screen:string,variant:string|null,id:string,ratio:number) {
    const key=splitPrefix(screen,variant)+id;
    if(inputValues.get(key)===ratio)return;
    const prefix=splitPrefix(screen,variant);
    if(!inputValues.has(key)&&[...inputValues.keys()].filter(k=>k.startsWith(prefix)).length>=64)return;
    inputValues.set(key,ratio);
    splitPreviewDirty=true;
    scheduleSplitPreview();
  }
  function scheduleSplitPreview(){
    if(!isPreview||!splitPreviewDirty||previewLayoutRequest||splitPreviewTimer!==undefined)return;
    splitPreviewTimer=setTimeout(()=>{
      splitPreviewTimer=undefined;
      if(isPreview&&!previewLayoutRequest&&splitPreviewDirty){splitPreviewDirty=false;renderActive();}
    },40);
  }
  function clearSplitPreviewTimer(){clearTimeout(splitPreviewTimer);splitPreviewTimer=undefined;splitPreviewDirty=false;previewLayoutRequest=null;}
  let splitDesignRequest:AbortController|null=null;
  let splitDesignTarget:{id:string;ratio:number}|null=null;
  // Keep the accepted design model immutable until the atomic command succeeds.
  function setDesignSplitPreview(id:string,ratio:number|null) {
    if(ratio===null){
      splitDesignTarget=null;splitDesignRequest?.abort();splitDesignRequest=null;
      if(!isPreview&&design.model&&design.model.revision===context?.revision){
        const drawing=renderScreen(projected(design.model),{preview:false,report:()=>{}});
        reconcileScreen(design.host,drawing.root);
      }
      return;
    }
    if(!context||isPreview||!design.model)return;
    splitDesignTarget={id,ratio};
    if(!splitDesignRequest)void drawDesignSplit();
  }
  async function drawDesignSplit() {
    const target=splitDesignTarget,ctx=context,baseline=design.model;
    if(!target||!ctx||!baseline||isPreview)return;
    const active=splitDesignRequest=new AbortController();
    try {
      const parameters:Query={theme:activeTheme,splitRatios:JSON.stringify({[target.id]:target.ratio})};
      if(ctx.variantId)parameters.variantId=ctx.variantId;
      const model=await readScreen(ctx.screen.id,parameters,activeTheme,active.signal);
      if(active.signal.aborted||context!==ctx||design.model!==baseline||isPreview||!splitDesignTarget)return;
      if(model.boxes.has(model.screen)){
        const drawing=renderScreen(projected(model),{preview:false,report:()=>{}});
        reconcileScreen(design.host,drawing.root);
      }
    } catch { /* The committed command and normal layout refresh remain authoritative. */ }
    finally {
      if(splitDesignRequest===active){
        splitDesignRequest=null;
        if(splitDesignTarget&&splitDesignTarget!==target)void drawDesignSplit();
      }
    }
  }
  function cancelDesignSplit(){splitDesignTarget=null;splitDesignRequest?.abort();splitDesignRequest=null;}
  const screenNodes=new Map<string,Promise<Page<CanvasNode>>>(),screenScenarios=new Map<string,Promise<Page<Scenario>>>(),assetUrls=new Map<string,Promise<string>>();
  let resources:Promise<Resources>|null=null,loadedResources:Resources|null=null;
  const fonts = new DocumentFontRegistry(async () => { throw new Error('No font asset loader'); });
  const propertyPreviews=new Map<string,Map<string,NodeProperties>>();
  function currentContext():Context{if(!context)throw new Error('No active screen');return context;}
  function documentSignal():AbortSignal{if(!controller)throw new Error('No active screen request');return controller.signal;}
  let previewFrame = 0;
  const previewKey = (documentId:string|null, screen:string, variantId:string|null|undefined) => JSON.stringify([documentId, screen, variantId ?? null]);
  const visualProperties = new Set(['visible', 'opacity', 'text', 'textColor', 'textAlignment', 'fontSize', 'fontFamily', 'fontFallback', 'fontWeight', 'fontStyle', 'lineHeight', 'letterSpacing', 'wrap', 'enabled', 'placeholder', 'value', 'multiline', 'inputType', 'backgroundColor', 'borderColor', 'borderWidth', 'cornerRadius', 'shadow', 'altText', 'fit', 'overflow', 'scrollbarVisibility', 'rotation', 'transformScale', 'iconName', 'strokeColor', 'strokeWidth', 'lineDirection', 'startArrow', 'endArrow', 'borderPattern', 'imageClip', 'linearGradient', 'radiusTopLeft', 'radiusTopRight', 'radiusBottomRight', 'radiusBottomLeft',
    'checked', 'allowIndeterminate', 'indeterminate', 'group', 'options', 'allowEmpty', 'allowCustom', 'minimum', 'maximum', 'step',
    'orientation', 'trackColor', 'activeColor', 'invalid', 'designState', 'hoverBackgroundColor', 'pressedBackgroundColor',
    'invalidBorderColor', 'showAlpha']);

  function projected(model:DrawingModel):DrawingModel {
    if (!context || !model) return model;
    const edits = propertyPreviews.get(previewKey(context.documentId, model.screen, context.variantId));
    if (!edits?.size) return model;
    const nodes = new Map(model.nodes), boxes = new Map(model.boxes), overrides = new Map(model.overrides);
    for (const [id, properties] of edits) {
      const node = nodes.get(id), box = boxes.get(id);
      if (!node || !box) continue;
      const definitions = model.kinds.get(node.kind)?.properties ?? {};
      const appearance = Object.fromEntries(Object.entries(properties).filter(([name]) => visualProperties.has(name)));
      nodes.set(id, { ...node, properties: { ...node.properties, ...appearance } });
      overrides.set(id, { ...overrides.get(id), ...appearance });
      const parent = nodes.get(node.parentId);
      const parentLayout = parent && scalar(parent.properties.layout ?? model.kinds.get(parent.kind)?.properties.layout?.defaultValue);
      // Do not approximate stack/auto-sizing or container geometry: server layout is authoritative.
      const autoSized=(item:CanvasNode)=>['widthMode','heightMode'].some(name=>{
        const mode=scalar(item.properties[name]??model.kinds.get(item.kind)?.properties[name]?.defaultValue);
        return mode==='Content'||mode==='Fill';
      });
      if (anchor(model,node,true)!=='Start'||anchor(model,node,false)!=='Start'||autoSized(node) || (parent && (parent.kind === 'Group' || parentLayout !== 'Free' || autoSized(parent))) || model.kinds.get(node.kind)?.canContainChildren || !boxes.has(node.parentId)) continue;
      const parentBounds = boxes.get(node.parentId)?.bounds, bounds = { ...box.bounds };
      if(!parentBounds)continue;
      for (const name of ['x', 'y', 'width', 'height'] as const) {
        const raw = properties[name];
        if (!raw) continue;
        if ((name === 'width' || name === 'height') && scalar(node.properties[name + 'Mode'] ?? definitions[name + 'Mode']?.defaultValue) !== 'Fixed') continue;
        const value = raw.type === 'token' ? resolvePropertyToken(raw, model.tokens, model.theme, definitions[name]??{}).value : raw;
        const n=scalar(value);
        if (typeof n==='number'&&Number.isFinite(n)) bounds[name] = n + (name === 'x' || name === 'y' ? parentBounds[name] : 0);
      }
      boxes.set(id, { ...box, bounds });
    }
    return { ...model, nodes, boxes, overrides };
  }

  function setPropertyPreview(target:{documentId:string|null;screen:string;variantId?:string|null;nodeId:string}, properties:NodeProperties) {
    const key = previewKey(target.documentId, target.screen, target.variantId);
    if (!propertyPreviews.has(key)) propertyPreviews.set(key, new Map());
    const edits = propertyPreviews.get(key);
    if(!edits)return;
    if (Object.keys(properties).length) edits.set(target.nodeId, properties);
    else edits.delete(target.nodeId);
    if (!edits.size) propertyPreviews.delete(key);
    if (previewFrame) return;
    previewFrame = requestAnimationFrame(() => {
      previewFrame = 0;
      if (!context || isPreview || !design.model || design.model.revision !== context.revision || design.model.theme !== activeTheme) return;
      const drawing = renderScreen({ ...projected(design.model), theme: design.model.theme }, { preview: false, report: () => {} });
      reconcileScreen(design.host, drawing.root);
    });
  }

  function cancelView(view:View) {
    view.controller?.abort();
    view.controller = null;
    view.key = null;
  }

  function resetView(view:View) {
    cancelView(view);
    view.host.replaceChildren();
    view.feedback.patch({status:'',diagnostics:[],canRetry:false});
    view.model = null;
    view.selected = null;
    if(view === preview) activeScenarios = [];
  }

  function showMode(next:boolean) {
    cancelDesignSplit();clearSplitPreviewTimer();
    isPreview = next;
    publishMode(next);
    onDesignChange();
    if (!next) {
      playbackRequest?.abort();
      playbackRequest = null;
      playback = null;
      triggers = [];
      inputValues.clear();previewTabs.clear();headerStates.clear();numericPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear();
      resetView(preview);
    }
  }

  function syncSelection() {
    const id = getContext().selection?.id;
    for(const wrapper of boundary.querySelectorAll<HTMLElement>('[data-visual-node]')){wrapper.removeAttribute('data-selected');wrapper.toggleAttribute('data-editor-locked',!!design.model&&inheritedLock(design.model,wrapper.dataset.visualNode??''));}
    design.selected = id ? boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(id)}"]`) : null;
    for(const selectedId of getContext().selectedIds??(id?[id]:[])){
      const wrapper=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(selectedId)}"]`);
      if(wrapper)wrapper.dataset.selected='true';
    }
    onDesignChange();
    const revealKey=id&&context?`${context.documentId}:${context.screen.id}:${id}`:null;
    if(id&&!isPreview&&!design.selected&&context&&lastRevealedSelection!==revealKey){
      lastRevealedSelection=revealKey;
      const ctx=context;
      void readNodes(ctx.screen.id).then(result=>{
        if(context!==ctx||isPreview||getContext().selection?.id!==id)return;
        const nodes=new Map(result.items.map(n=>[n.id,n]));let child=nodes.get(id),changed=false;
        while(child){const parent=nodes.get(child.parentId);if(!parent)break;
          if(parent.tabControl?.tabs.some(t=>t.contentNodeId===child!.id)&&designTabs.get(parent.id)!==child.id&&designTabs.size<64){designTabs.set(parent.id,child.id);changed=true;}
          child=parent;
        }
        if(changed)renderActive();
      }).catch(()=>{});
    } else if(!isPreview) lastRevealedSelection=revealKey;
  }

  function refresh(nodeEdit = false) {
    const next = getContext();
    const nextContext:Context|null=next.screen&&next.documentId&&typeof next.revision==='number'&&Number.isSafeInteger(next.revision)?{...next,screen:next.screen,documentId:next.documentId,revision:next.revision}:null;
    const key = nextContext ?
      `${nextContext.documentId}:${nextContext.screen.id}:${nextContext.revision}:${nextContext.variantId ?? "base"}` : null;
    chrome.patch({available:!!key});
    if (contextKey === key) return;
    const sameScreen = next.documentId === context?.documentId && next.screen?.id === context?.screen.id;
    if (!nextContext || nextContext.documentId !== context?.documentId) fonts.dispose();
    contextKey = key;
    cancelDesignSplit();clearSplitPreviewTimer();
    if(nextContext?.revision!==context?.revision){for(const id of inputValues.keys())if(id.startsWith('split:'))inputValues.delete(id);previewTabs.clear();headerStates.clear();numericPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear();designTabs.clear();lastRevealedSelection=null;}
    controller?.abort();
    controller = new AbortController();
    playbackRequest?.abort();
    playbackRequest = null;
    // Immutable asset IDs may reuse their loaded URL while editing this screen.
    if (!sameScreen || !key) {
      for (const url of assetUrls.values()) url.then(URL.revokeObjectURL, () => {});
      assetUrls.clear();
    }
    if (!sameScreen || !nodeEdit) loadedResources = null;
    resources = loadedResources ? Promise.resolve(loadedResources) : null;
    screenNodes.clear();
    screenScenarios.clear();
    if (!sameScreen || !key) {
      designTabs.clear();lastRevealedSelection=null;
      showMode(false);
      resetView(design);
    } else {
      cancelView(design);
      cancelView(preview);
    }
    context = nextContext;
    if (!sameScreen || !key) design.model = null;
    onDesignChange();
    if (!context) return;
    if (isPreview && triggers.length) replay(triggers, null, true);
    else renderActive();
  }

  function readPath(path:string, params:Query, signal:AbortSignal) {
    const {revision,documentId}=currentContext();
    const base = `/api/v1/documents/${documentId}`;
    const query = new URLSearchParams(Object.entries({ revision, ...params }).map(([k,v])=>[k,String(v)]));
    return request(`${base}/${path}?${query}`, {}, signal).then(value => {
      const result=requiredRecord(value);
      if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
      if (result.revision !== revision) throw new Error('Получен ответ для другой ревизии документа.');
      return result;
    });
  }

  async function readPages<T>(path:string, params:Query, field:string, signal:AbortSignal,decode:(v:unknown)=>T):Promise<Page<T>> {
    let total:number;
    let renderNodes:CanvasNode[]|undefined;
    const items:T[] = [], diagnostics:Diagnostic[] = [], overrides:Page<T>['overrides'] = [];
    do {
      const page = await readPath(path, { ...params, limit: 100, offset: items.length }, signal);
      total = number(page.total);
      const values = page[field];
      if (!Array.isArray(values) || !Number.isSafeInteger(total) || total < items.length + values.length ||
        page.offset !== items.length || !values.length && items.length < total)
        throw new Error('Сервер вернул неполный список компонентов или геометрии.');
      if (!items.length) diagnostics.push(...array(page.diagnostics??[],diagnostic));
      items.push(...values.map(decode));
      if (page.renderNodes != null) (renderNodes ??= []).push(...array(page.renderNodes,node));
      overrides.push(...array(page.overrides??[],value=>{const o=requiredRecord(value);return{nodeId:text(o.nodeId),properties:properties(o.properties)};}));
    } while (items.length < total);
    return { items, diagnostics, overrides, renderNodes };
  }

  function readResources() {
    if (resources) return resources;
    const signal=documentSignal(),ctx=currentContext();
    const tokens=new Map(ctx.tokens.map(token).map(t=>[t.id,t]));
    const styles=new Map((ctx.styles??[]).map(style).map(s=>[s.id,s]));
    const loading = Promise.all([readPath('profile', {}, signal), readPath('assets', {}, signal)])
      .then(async ([profile, manifest]) => {
        if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
        const fontFamilies = await loadPreviewFonts(fonts, ctx.documentId, manifest.fonts, manifest.assets, async (face, fontSignal) => {
          if (!request.readFont) throw new Error('Font asset loading unavailable');
          return request.readFont(`/api/v1/documents/${ctx.documentId}/assets/${face.assetId}?revision=${ctx.revision}`, face.contentType, fontSignal);
        });
        if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
        const result = { fontFamilies, kinds: new Map(array(profile.kinds,kind).map(k=>[k.kind,k])),
          assets: new Map(array(manifest.assets,asset).map(a=>[a.id,a])), tokens, styles };
        if (resources === loading) loadedResources = result;
        return result;
      }).catch(error => {
        if (resources === loading) resources = null;
        throw error;
      });
    resources = loading;
    return loading;
  }

  function readCached<T>(cache:Map<string,Promise<T>>, key:string, read:()=>Promise<T>):Promise<T> {
    if (!cache.has(key)) {
      const loading = read().catch(error => {
        if (cache.get(key) === loading) cache.delete(key);
        throw error;
      });
      cache.set(key, loading);
    }
    const result=cache.get(key);if(!result)throw new Error('Missing cached resource');return result;
  }

  function readNodes(screen:string) {
    return readCached(screenNodes, screen, () => readPages('nodes',
      { screenId: screen, fields: 'kind,properties,name,parentId,childCount,canContainChildren,tabControl,controlTemplate' }, 'items', documentSignal(),node));
  }

  async function readDesignModel() {
    const current = currentContext();
    const variant = current.variantId;
    const [shared, structure, variants] = await Promise.all([
      readResources(), readNodes(current.screen.id),
      variant ? readPath(`screens/${current.screen.id}/variants`,
        { variantId: variant, offset: 0, limit: 1 }, documentSignal()) : null
    ]);
    const overrides = new Map<string,NodeProperties>();
    const variantItem=variants?array(variants.items,requiredRecord)[0]:null;
    for (const item of array(variantItem?.overrides??[],requiredRecord)) {
      const id=text(item.nodeId), values=overrides.get(id)??{};
      values[text(item.property)]=nodeProperty(item.value);overrides.set(id,values);
    }
    return {
      ...shared, overridden: new Map([...overrides].map(([id, values]) => [id, new Set(Object.keys(values))])),
      nodes: new Map(structure.items.map(node => [node.id, {
        ...node, properties: { ...node.properties, ...overrides.get(node.id) }
      }]))
    };
  }

  async function readScreen(screen:string, parameters:Query|null, theme:Theme, signal:AbortSignal):Promise<DrawingModel> {
    const currentSignal = documentSignal();
    const [shared, structure, layout, scenarios] = await Promise.all([
      readResources(),
      readNodes(screen),
      readPages(`screens/${screen}/layout`, parameters ?? {}, 'boxes', signal,box),
      parameters?.previewWidth != null ? readCached(screenScenarios, screen, () => readPages('scenarios', { screenId: screen }, 'items', currentSignal,scenario)) : null
    ]);
    const orderedNodes = layout.renderNodes ?? structure.items;
    return {
      ...shared, screen, revision: currentContext().revision, theme, scenarios: scenarios?.items ?? [], diagnostics: layout.diagnostics,
      orderedNodes, sourceNodes:structure.items,
      nodes: new Map(orderedNodes.map(node => [node.id, {
        ...node, properties: { ...node.properties,
          ...(layout.overrides ?? []).find(item => item.nodeId === node.id)?.properties }
      }])),
      boxes: new Map(layout.items.map(box => [box.objectId, box])),
      overrides: new Map((layout.overrides ?? []).map(item => [item.nodeId, item.properties]))
    };
  }

  function readAsset(id:string) {
    const { documentId, revision } = currentContext();
    const signal = documentSignal();
    return readCached(assetUrls, id, async () => {
      const data = await request.readPng(`/api/v1/documents/${documentId}/assets/${id}?revision=${revision}`, {}, signal);
      if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
      return URL.createObjectURL(data);
    });
  }

  function displayDemo(id:string, initial:DemoValue):DemoValue {
    if(inputValues.has(id))return inputValues.get(id)??null;
    return playback && Object.hasOwn(playback.values, id) ? playback.values[id] ?? null : initial;
  }

  function sizePreview() {
    const { width, height } = currentContext().screen.dimensions;
    viewport.style.width = `min(100%, ${width}px)`;
    viewport.style.height = `min(${height}px, max(1px, calc(100dvh - 12rem)))`;
    const bounds = viewport.getBoundingClientRect();
    return { width: Math.min(width, bounds.width), height: Math.min(height, bounds.height) };
  }

  function renderActive() {
    if (!context) return;
    if (isPreview) {
      const size = sizePreview();
      const selection = playback?.selection;
      const parameters:Query = { previewWidth: size.width, previewHeight: size.height, theme: activeTheme };
      if (selection?.datasetId) parameters.datasetId = selection.datasetId;
      loadView(preview, [selection?.screenId ?? context.screen.id, ...(playback?.overlays ?? [])], parameters, selection ? selection.variantId : context.variantId);
    } else loadView(design, [context.screen.id], { theme: activeTheme }, context.variantId);
  }

  async function loadView(view:View, screens:string[], parameters:Query|null, variantId:string|null) {
    const previewMode = view === preview;
    const theme = activeTheme;
    const key = JSON.stringify([screens, parameters, variantId, theme, playback?.values, tabParameters(previewMode), numericParameters(previewMode), previewMode?screens.map((screen,index)=>splitParameters(screen,index===0?variantId:null)):null]);
    if (view.key === key) return;
    cancelView(view);
    view.key = key;
    const signal = (view.controller = new AbortController()).signal;
    if(previewMode)previewLayoutRequest=signal;
    const current = () => !signal.aborted && isPreview === previewMode;
    const drawingContext = context;
    const acceptsInteraction = () => context === drawingContext && isPreview === previewMode &&
      (!previewMode || screens.at(-1) === (playback?.overlays.at(-1) ?? playback?.selection.screenId ?? context?.screen.id));
    view.feedback.patch({ ...(!view.host.hasChildNodes() ? {status:'Загрузка экрана…'} : {}),canRetry:false });
    try {
      const reads = new Map<string,Promise<DrawingModel>>();
      const models = await Promise.all(screens.map((screen, index) => {
        const variant = index === 0 ? variantId : null;
        const key = `${screen}:${variant ?? ''}`;
        const ratioParameters=previewMode?splitParameters(screen,variant):{};
        if (!reads.has(key)) reads.set(key, readScreen(screen, {...(parameters??{}),...(variant?{variantId:variant}:{}),...ratioParameters,...tabParameters(previewMode),...numericParameters(previewMode)},theme,signal));
        const read=reads.get(key);if(!read)throw new Error('Missing screen read');return read;
      }));
      if (!current()) return;
      const diagnostics = new Set<string>(), content = document.createDocumentFragment();
      let shown = false;
      for (const [index, model] of models.entries()) {
        const { screen, boxes } = model;
        for (const item of model.diagnostics) {
          const name = model.nodes.get(item.objectId)?.name || item.objectId;
          diagnostics.add(`${name} · ${item.property}: ${item.message} (${item.code})`);
        }
        if (!boxes.has(screen)) continue;
        if(previewMode)for(const n of model.orderedNodes)if(n.numericPart){numericOwners.add(n.numericPart.controlId);if(n.numericPart.role==='ValueEditor')numericEditorStates.set(n.numericPart.controlId,n.numericPart.stateKey);}
        const drawing = renderScreen({ ...(previewMode ? model : projected(model)), theme }, {
          preview: previewMode, trigger: (id, event) => acceptsInteraction() && trigger(id, event, model.orderedNodes.some(n=>n.tabControl||n.numericTemplateOwner)&&!model.sourceNodes.some(n=>n.id===id)),
          getDemo: previewMode ? displayDemo : undefined,
          setDemo: (id, value) => { if (acceptsInteraction()) inputValues.set(id, value); },
          getNumericDraft:id=>numericDrafts.get(id),
          setNumericDraft:(id,value)=>{if(!acceptsInteraction())return;if(value===undefined){numericDrafts.delete(id);const key=numericEditorStates.get(id);if(key){const flags=(numericPartStates.get(key)??0)&~32;if(flags)numericPartStates.set(key,flags);else numericPartStates.delete(key);}}else numericDrafts.set(id,value);},
          setNumericValue:(id,value)=>{if(!acceptsInteraction())return;numericOwners.add(id);inputValues.set(id,value);renderActive();},
          setNumericState:(id,state)=>{if(!acceptsInteraction()||!previewMode||!id||(numericPartStates.get(id)??0)===state)return;
            if(state===0)numericPartStates.delete(id);else if(numericPartStates.size<128||numericPartStates.has(id))numericPartStates.set(id,state);else return;renderActive();},
          setTab:(id,tab)=>{
            if(!acceptsInteraction())return;
            // Document nodes can replay a typed selection through the existing session.
            // Derived component occurrences have their own transient identity and state.
            if(previewMode){
              if(playbackRequest)return;
              if(triggers.length>=128){preview.feedback.patch({status:'Достигнут предел истории сценария. Сбросьте Preview, чтобы продолжить.'});return;}
              void replay([...triggers,{nodeId:id,event:1,tabId:tab}],activeScenarios.filter(s=>s.nodeId===id&&s.event===1));
              return;
            }
            const values=previewMode?previewTabs:designTabs;
            if(values.get(id)===tab||values.size>=64&&!values.has(id))return;
            values.set(id,tab);renderActive();
          },
          setTabState:(id,state)=>{if(!acceptsInteraction()||!previewMode||!id||(headerStates.get(id)??0)===state)return;if(state===0)headerStates.delete(id);else if(headerStates.size<128||headerStates.has(id))headerStates.set(id,state);else return;renderActive();},
          setSplit: previewMode?(id,ratio)=>{if(acceptsInteraction())changePreviewSplit(screen,index===0?variantId:null,id,ratio);}:undefined,
          report: (node, property, message) => diagnostics.add(`${node.name || node.id} · ${property}: ${message}`)
        });
        if (previewMode) {
          const surface = previewSurface(model, drawing.root, index === models.length - 1);
          surface.dataset.revision = String(model.revision);
          content.append(surface);
        } else content.append(drawing.root);
        shown = true;
      }
      const focus = view.host.contains(document.activeElement) ? document.activeElement : null;
      const focusedNode = focus?.closest<HTMLElement>('[data-visual-node]')?.dataset.visualNode;
      const focusedScrollHost = focus instanceof HTMLElement && focus.hasAttribute('data-scroll-container');
      const focusedSplitter = focus instanceof HTMLElement && focus.hasAttribute('data-splitter');
      const selection = inputControl(focus) ? [focus.selectionStart, focus.selectionEnd, focus.selectionDirection] as const : null;
      if (!previewMode && view.host.hasChildNodes()) reconcileScreen(view.host, content);
      else if (previewMode) {
        // Reuse screen roots when only size, theme, or revision changes.
        // Replacing them can detach a focused input or an in-flight screenshot.
        const previous = [...view.host.children];
        const next = [...content.children];
        const sameStack = previous.length === next.length && previous.every((root, index) =>
          root instanceof HTMLElement && next[index] instanceof HTMLElement &&
          root.dataset.previewScreen === next[index].dataset.previewScreen);
        if (sameStack) {
          for (let index = 0; index < previous.length; index++) {
            const root = previous[index], fresh = next[index];
            if (!(root instanceof HTMLElement) || !(fresh instanceof HTMLElement)) continue;
            root.style.width = fresh.style.width;
            root.style.height = fresh.style.height;
            root.inert = fresh.inert;
            root.setAttribute('data-revision', fresh.getAttribute('data-revision') ?? '');
            reconcileScreen(root, fresh);
          }
        } else view.host.replaceChildren(content);
      } else view.host.replaceChildren(content);
      initializeScrollContainers(view.host);
      view.feedback.patch({diagnostics:[...diagnostics],status:shown ? '' : 'Геометрию экрана не удалось рассчитать.'});
      if (previewMode) {
        activeScenarios = models.at(-1)?.scenarios??[];
        onDesignChange();
      }
      else {
        design.model = shown ? models[0]??null : null;
        syncSelection();
      }
      if (focusedNode && !(focus instanceof HTMLElement && (focus.getAttribute('role')==='tab'||focus.hasAttribute('data-control-part')) && focus.isConnected)) {
        const control = (previewMode ? view.host.lastElementChild : view.host)
          ?.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(focusedNode)}"] > ${focusedSplitter ? '.visual-splitter' : focusedScrollHost ? '.visual-children[data-scroll-container]' : '.visual-surface'}`);
        if (control && !control.inert && !(('disabled' in control)&&control.disabled)) {
          if (document.activeElement !== control) control.focus({ preventScroll: true });
          if (selection && selection[0] !== null && selection[1] !== null && inputControl(control) && control.selectionStart !== null) control.setSelectionRange(selection[0],selection[1],selection[2]??undefined);
        } else if (previewMode) document.getElementById('close-preview')?.focus({ preventScroll: true });
      }
      // Existing image nodes retain their loaded asset and do not fetch it again.
      for (const surface of view.host.querySelectorAll<HTMLImageElement>('img[data-asset-id]')) {
        const assetId = surface.dataset.assetId;
        if(!assetId)continue;
        if (surface.dataset.loadedAsset === assetId) continue;
        const report = () => {
          if (current()) view.feedback.addDiagnostic(`${surface.alt || assetId} · asset: Не удалось загрузить изображение.`);
        };
        surface.onerror = report;
        readAsset(assetId).then(url => {
          if (current() && surface.isConnected && surface.dataset.assetId === assetId) {
            surface.onload = () => {
              if (surface.dataset.assetId === assetId) surface.dataset.loadedAsset = assetId;
            };
            surface.src = url;
          }
        }).catch(report);
      }
    } catch (error) {
      if (!current() || aborted(error)) return;
      if (error instanceof ApiError && error.status === 403) { closeInaccessibleDocument(403); return; }
      view.key = null;
      view.feedback.patch({ ...(!view.host.hasChildNodes() ? {diagnostics:[]} : {}),status:`Не удалось показать экран. ${errorMessage(error)}`,canRetry:true });
      if (previewMode) onDesignChange();
    } finally {
      if(previewLayoutRequest===signal){previewLayoutRequest=null;scheduleSplitPreview();}
    }
  }

  async function replay(next:PreviewTrigger[], matchingScenarios:Scenario[]|null, afterRefresh = false) {
    if (playbackRequest || !isPreview || !context) return;
    const active = playbackRequest = new AbortController();
    const { documentId, revision, screen } = context;
    const size = sizePreview();
    try {
      const body:Schema['PreviewPlaybackRequest'] = {
        revision, triggers: next, selection: {
          screenId: screen.id, variantId: context.variantId, datasetId: null, theme: activeTheme === 'Dark' ? 1 : 0,
          viewport: { width: Math.max(1, size.width), height: Math.max(1, size.height) }
        }
      };
      const result = requiredRecord(await request(`/api/v1/documents/${documentId}/preview`,
        { method: 'POST', body: JSON.stringify(body) }, active.signal));
      if (playbackRequest !== active || active.signal.aborted) return;
      if (result.revision !== revision || result.documentId !== documentId)
        throw new Error('Получен некорректный результат сценария.');
      for (const scenario of matchingScenarios ?? []) {
        for (const action of scenario.actions) {
          if (action.type === 'setDemoValue') { const changed=previewTabs.delete(action.nodeId); numericDrafts.delete(action.nodeId); if(inputValues.delete(action.nodeId)||changed)preview.key=null; }
          if (action.type === 'resetPreview') { clearSplitPreviewTimer();inputValues.clear();previewTabs.clear();headerStates.clear();numericPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear(); initializeScrollContainers(preview.host, true); preview.key = null; }
        }
      }
      triggers = next;
      const nextPlayback = playbackValue(result.session);
      for(const [id,value] of Object.entries(nextPlayback.values))if(playback?.values[id]!==value){inputValues.delete(id);numericDrafts.delete(id);}
      playback = nextPlayback;
      chrome.patch({canGoBack:playback.canGoBack});
      renderActive();
    } catch (error) {
      if (playbackRequest !== active || active.signal.aborted) return;
      if (error instanceof ApiError && error.status === 403) { closeInaccessibleDocument(403); return; }
      if (afterRefresh) {
        triggers = [];
        playback = null;
        chrome.patch({canGoBack:false});
        renderActive();
      } else preview.feedback.patch({status:`Не удалось выполнить сценарий. ${errorMessage(error)}`});
    } finally {
      if (playbackRequest === active) playbackRequest = null;
    }
  }

  function trigger(nodeId:string, event:number, occurrence=false) {
    const scenarios = activeScenarios.filter(item => item.nodeId === nodeId && item.event === event);
    if (!scenarios.length && !occurrence) return;
    if (triggers.length >= 128) {
      preview.feedback.patch({status:'Достигнут предел истории сценария. Сбросьте Preview, чтобы продолжить.'});
      return;
    }
    const raw=inputValues.get(nodeId)??playback?.values[nodeId];
    const numericValue=numericOwners.has(nodeId)&&(typeof raw==='number'||typeof raw==='string'&&raw.trim())&&Number.isFinite(Number(raw))?Number(raw):undefined;
    replay([...triggers, { nodeId, event, ...(numericValue===undefined?{}:{numericValue}) }], scenarios);
  }

  function openPreview() {
    if (!context) return;
    if (design.feedback.getSnapshot().status === 'Загрузка экрана…') cancelView(design);
    chrome.patch({canGoBack:false});
    showMode(true);
    if (context.variantId) replay([], null);
    else renderActive();
    document.getElementById('close-preview')?.focus();
  }
  function closePreview() {
    showMode(false);
    renderActive();
    document.getElementById('open-preview')?.focus();
  }
  function changeTheme(theme:Theme) {
    if (activeTheme === theme) return;
    selectTheme(theme);
    cancelView(design);
    design.model = null;
    onDesignChange();
    if (isPreview && (playbackRequest || triggers.length || context?.variantId)) {
      playbackRequest?.abort();
      playbackRequest = null;
      cancelView(preview);
      replay(triggers, null, true);
    } else renderActive();
  }
  function resetPreview() {
    clearSplitPreviewTimer();
    playbackRequest?.abort();
    playbackRequest = null;
    triggers = [];
    playback = null;
    inputValues.clear();previewTabs.clear();headerStates.clear();numericPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear();
    chrome.patch({canGoBack:false});
    resetView(preview);
    renderActive();
  }
  function goBack() {
    if (triggers.length) replay(triggers.slice(0, -1), null);
  }
  const observer = new ResizeObserver(() => {
    clearTimeout(resizeTimer);
    if (isPreview) resizeTimer = setTimeout(() => {
      if (isPreview && !playbackRequest) renderActive();
    }, 120);
  });
  observer.observe(viewport);
  function dispose() {
    cancelDesignSplit();clearSplitPreviewTimer();
    fonts.dispose();
    observer.disconnect(); clearTimeout(resizeTimer); cancelAnimationFrame(previewFrame);
    controller?.abort(); controller=null; playbackRequest?.abort(); playbackRequest=null;
    resetView(design); resetView(preview); context=null;contextKey=null;playback=null;triggers=[];
    for(const url of assetUrls.values())url.then(URL.revokeObjectURL,()=>{});
    assetUrls.clear();screenNodes.clear();screenScenarios.clear();propertyPreviews.clear();inputValues.clear();previewTabs.clear();headerStates.clear();numericPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear();resources=null;loadedResources=null;
  }
  return { dispose, openPreview, closePreview, changeTheme, resetPreview, goBack, retry:renderActive, get currentTheme() { return activeTheme; }, refresh, syncSelection, readDesignModel, setPropertyPreview, setDesignSplitPreview, clearPropertyPreviews() { propertyPreviews.clear(); }, get designSourceNodes() { return design.model?.sourceNodes??[]; }, get designModel() { return !isPreview && design.model?.revision === context?.revision && design.model?.theme === activeTheme ? design.model : null; } };
}
