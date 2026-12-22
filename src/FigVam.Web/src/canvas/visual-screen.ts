import { guidedExpectationError, readGuidedPause, validGuidedSpeed, guidedNeedsScreen, guidedPresentationOnly, guidedStepDelay, matchesGuidedAction, type GuidedPresentation, type GuidedMode, type GuidedScenario, type GuidedStep } from './guided-preview';
import { inheritedLock } from './visual-geometry';
import { anchor } from './parent-constraints';
import { DocumentFontRegistry } from './document-font-registry';
import { loadPreviewFonts } from './preview-fonts';
import { previewSurface, readSurfacePresentation, type SurfacePresentation } from './preview-surface';
import { previewPresentation, previewScale, clampResponsiveWidth, type ResponsiveWidth, type PreviewPresentationMode, type PreviewSize } from './preview-presentation';
import { createDesignScreenTemplate, initializeScrollContainers, reconcileScreen, renderScreen, type DemoValue, type RenderModel, type RenderOptions } from './screen-renderer.js';
import { resolvePropertyToken } from '../core/tokens/token-resolution';
import { number, kind, token, nodeProperty } from './render-model';
import { readScreenLayout, type LayoutDiagnostic, type LayoutParameters } from './screen-layout';
import { readScreenSourceNodes, type ScreenSourceNode } from './screen-source-nodes';
import { ScreenModelCache } from './screen-model-cache';
import { requiredRecord, text, array, errorMessage, aborted } from '../api/decode';
import { ApiError, type ApiClient } from '../api/api-client';
import { PreviewSessionController, type ConfirmedPreviewSession, type ControlInteraction, type PreviewOperation } from './preview-session-controller';
import type { components } from '../api/schema.generated';
import type { DesignToken, NodePropertyValue, ResolvableValue, Theme } from '../core/tokens/token-model';
import type { PreviewChromeSink as PreviewChrome, RenderFeedbackSink as RenderFeedback, PlaygroundChromeState } from './chrome-contracts';
import type { CanvasNode, CanvasKind, LayoutBox, NodeProperties } from './canvas-model';
type Schema=components['schemas'];
type PreviewAction={type:'setDemoValue';nodeId:string}|{type:'resetPreview'}|{type:'other'};
interface Scenario {nodeId:string;event:number;actions:PreviewAction[]}
const baseSurface='00000000-0000-0000-0000-000000000000';
const scopedKey=(id:string,surface?:string|null)=>surface&&surface!==baseSurface?surface+'|'+id:id;
const surfaceEntries=<T>(entries:Iterable<[string,T]>,surface?:string|null):[string,T][]=>Array.from(entries).flatMap(([key,value])=>surface&&surface!==baseSurface?key.startsWith(surface+'|')?[[key.slice(surface.length+1),value]]:[]:key.includes('|')?[]:[[key,value]]);
function readScopedValues(p:Record<string,unknown>):Record<string,string|null>{
  if(p.surfaceValues==null)return Object.fromEntries(Object.entries(requiredRecord(p.values)).map(([id,v])=>[id,v==null?null:text(v)]));
  return Object.fromEntries(Object.entries(requiredRecord(p.surfaceValues)).flatMap(([surface,values])=>Object.entries(requiredRecord(values)).map(([id,v])=>[scopedKey(id,surface),v==null?null:text(v)])));
}
interface Playback {scopedValues:Record<string,string|null>;surfaces:SurfacePresentation[];overlayInstances:{id:string;triggerNodeId:string;anchorNodeId:string|null;parentId:string|null;configuration:Record<string,unknown>|null}[];redactedValueIds:string[];selection:{screenId:string;datasetId:string|null;variantId:string|null};overlays:string[];values:Record<string,string|null>;splitRatios:Record<string,number>;canGoBack:boolean}
interface Asset {id:string;width:number;height:number;contentType?:string}
interface Style {id:string;name:string;type:number|string;fields:Record<string,NodePropertyValue>;basedOnStyleId:string|null}
interface Resources {fontFamilies?: ReadonlyMap<string,string>;kinds:Map<string,CanvasKind & {kind:string}>;assets:Map<string,Asset>;tokens:Map<string,DesignToken>;styles:Map<string,Style>}
interface DrawingModel extends Omit<RenderModel,'theme'|'assets'|'kinds'|'tokens'>, Resources {
  screen:string;revision:number;theme:Theme;scenarios:Scenario[];diagnostics:LayoutDiagnostic[];orderedNodes:CanvasNode[];sourceNodes:ScreenSourceNode[];slotVisualNodes?:Readonly<Record<string,readonly string[]>>;
}
interface DesignDrawing {
  instantiate: NonNullable<ReturnType<typeof createDesignScreenTemplate>>;
  diagnostics: string[];
}
interface View {host:HTMLElement;feedback:RenderFeedback;controller:AbortController|null;key:string|null;model:DrawingModel|null;selected:HTMLElement|null}
interface Screen {id:string;dimensions:{width:number;height:number}}
type SourceNodes = ScreenSourceNode[] | { nodes: Promise<ScreenSourceNode[]>; signal: AbortSignal };
interface InputContext {authoringSample?:number;authoringRoot?:string|null;authoringVariant?:string|null;documentId:string|null;revision:number|null;navigationEpoch:number;screen?:Screen;sourceNodes?:SourceNodes;selection?:{id:string}|null;selectedIds?:readonly string[];tokens:unknown[];styles?:unknown[];variantId:string|null}
type Context=Omit<InputContext,'documentId'|'revision'|'screen'|'sourceNodes'>&{documentId:string;revision:number;screen:Screen;sourceNodes:SourceNodes};
interface Options {chrome:PreviewChrome;publishMode(next:boolean):void;element(id:string):HTMLElement;request:ApiClient;getContext():InputContext;closeInaccessibleDocument(status:number):void;onDesignChange():void}
type Query=Record<string,string|number>;
function scenario(value:unknown):Scenario{const v=requiredRecord(value);return{nodeId:text(v.nodeId),event:number(v.event),actions:array(v.actions,a=>{const x=requiredRecord(a);return x.type==='setDemoValue'?{type:'setDemoValue',nodeId:text(x.nodeId)}:x.type==='resetPreview'?{type:'resetPreview'}:{type:'other'};})};}
function playbackValue(value:unknown,surfaces:unknown):Playback{const p=requiredRecord(value),selection=requiredRecord(p.selection);return{scopedValues:readScopedValues(p),surfaces:array(surfaces??[],readSurfacePresentation),overlayInstances:array(p.overlayInstances??[],item=>{const i=requiredRecord(item);return{id:text(i.id),triggerNodeId:text(i.triggerNodeId),anchorNodeId:i.anchorNodeId==null?null:text(i.anchorNodeId),parentId:i.parentId==null?null:text(i.parentId),configuration:i.configuration==null?null:requiredRecord(i.configuration)};}),redactedValueIds:array(p.redactedValueIds??[],text),selection:{screenId:text(selection.screenId),datasetId:selection.datasetId==null?null:text(selection.datasetId),variantId:selection.variantId==null?null:text(selection.variantId)},overlays:array(p.overlays,text),values:Object.fromEntries(Object.entries(requiredRecord(p.values)).map(([id,v])=>[id,v==null?null:text(v)])),splitRatios:Object.fromEntries(Object.entries(requiredRecord(p.splitRatios??{})).map(([id,v])=>[id,Number(v)])),canGoBack:p.canGoBack===true};}
function asset(value:unknown):Asset{const a=requiredRecord(value);return{id:text(a.id),width:number(a.width),height:number(a.height),contentType:typeof a.contentType==='string'?a.contentType:undefined};}
function style(value:unknown):Style{const a=requiredRecord(value);return{id:text(a.id),name:text(a.name),type:typeof a.type==='number'?a.type:text(a.type),fields:Object.fromEntries(Object.entries(requiredRecord(a.fields??{})).map(([key,v])=>[key,nodeProperty(v)])),basedOnStyleId:a.basedOnStyleId==null?null:text(a.basedOnStyleId)};}
function scalar(value:ResolvableValue|null|undefined):unknown{return value&&'value' in value?value.value:undefined;}
function newView(host:HTMLElement,feedback:RenderFeedback):View{return{host,feedback,controller:null,key:null,model:null,selected:null};}
function inputControl(el:Element|null):el is HTMLInputElement|HTMLTextAreaElement{return el instanceof HTMLInputElement||el instanceof HTMLTextAreaElement;}


export function createVisualScreens({ chrome, publishMode, element, request, getContext, closeInaccessibleDocument, onDesignChange }:Options) {
  const boundary = element('screen-boundary');
  const viewport = element('preview-viewport');
  const presentationHost = element('preview-presentation');
  const displayHost = element('preview-display');
  let presentationMode: PreviewPresentationMode = 'fit';
  let responsiveWidth: ResponsiveWidth = 'auto';
  let responsiveTimer: ReturnType<typeof setTimeout> | undefined;
  let requestedPresentationKey: string | null = null;
  let activeTheme:Theme = 'Light';
  function selectTheme(theme:Theme) {
    activeTheme = theme;
    chrome.patch({theme});
  }
  const design=newView(boundary,chrome.design);
  const preview=newView(viewport,chrome.preview);
  let context:Context|null=null,contextKey:string|null=null,controller:AbortController|null=null;
  let isPreview=false,playback:Playback|null=null;
  type GuidedRun={scenario:GuidedScenario;mode:GuidedMode;index:number;busy:boolean;settings:GuidedPresentation;blocked?:string};
  let guided:GuidedRun|null=null, guidedTimer:ReturnType<typeof setTimeout>|undefined;
  let guidedSource:{context:Context|null;key:string|null;cancel:AbortController;focus:HTMLElement|null}|null=null;
  let renderedGuidedScreen:string|null=null;
  let highlight:HTMLElement|null=null;
  function clearGuidedTarget(){
    highlight?.removeAttribute('data-guided-target');highlight=null;
  }
  function stopGuided(){
    clearTimeout(guidedTimer);guidedTimer=undefined;guided=null;clearGuidedTarget();chrome.patch({guided:undefined});
  }
  function guidedVisual(nodeId:string){
    const target=activePreviewOccurrences.find(({node,surface})=>surface===baseSurface&&node.id===nodeId)?.node;
    if(!target)return null;
    const visual=preview.host.querySelector<HTMLElement>('.preview-screen[data-preview-instance=""]:not([inert]) [data-visual-node="'+CSS.escape(target.id)+'"]');
    return visual?.getClientRects().length?{target,visual}:null;
  }
  function targetForStep(step:GuidedStep){
    const found=step.nodeId?guidedVisual(step.nodeId):null;
    if(!found)return null;
    const {target,visual}=found;
    const available=step.action==='note'||(step.action==='click'?target.kind==='Button'&&
      !!visual.querySelector(':scope > button:not(:disabled)'):target.kind==='TextInput'&&target.textInputPart?.enabled!==false&&
      !target.textInputPart?.isPassword&&!!visual.querySelector(':scope > :is(input,textarea):not(:disabled):not([readonly]):not([type=password])'));
    return available?found:null;
  }
  let lastGuidedView='';
  function syncGuided(){
    const run=guided;if(!run)return;
    const step=run.scenario.steps[run.index];
    const currentScreen=playback?.selection.screenId;
    const loaded=currentScreen!==undefined&&currentScreen===renderedGuidedScreen;
    let visual:HTMLElement|null=null;
    if(step&&loaded&&!run.blocked&&!run.busy){
      if(guidedNeedsScreen(step)&&currentScreen!==step.screenId)run.blocked='Для этого шага нужен другой экран. Проверьте переход в прототипе.';
      else{
        const target=step.nodeId?targetForStep(step):null;
        const marked=step.highlight?guidedVisual(step.highlight.nodeId):((run.mode==='try'||(run.scenario.implicitHighlights??!run.scenario.markdown)&&step.text)?target:null);
        if(step.nodeId&&!target||step.highlight&&!marked)run.blocked='Элемент не найден, скрыт или недоступен на этом экране.';
        else if(run.settings.highlights)visual=marked?.visual??null;
      }
    }
    if(step?.action==='require'&&loaded&&!run.blocked&&!run.busy&&sessionController.confirmed){
      settleGuided(run,step,sessionController.confirmed);return;
    }
    if(highlight!==visual){
      clearGuidedTarget();highlight=visual;
      highlight?.scrollIntoView({block:'nearest',inline:'nearest'});
    }
    if(highlight&&!highlight.hasAttribute('data-guided-target'))highlight.setAttribute('data-guided-target','');
    const phase=run.blocked?'blocked':!step?'complete':!loaded?'loading':'step';
    const current=JSON.stringify([run.scenario.id,run.mode,phase,run.index,run.blocked,run.busy,run.settings]);
    if(current!==lastGuidedView){
      lastGuidedView=current;
      const caption=step?.text?step:run.scenario.steps.slice(0,run.index).reverse().find(previous=>!!previous.text);
      chrome.patch({guided:{name:run.scenario.name,mode:run.mode,index:Math.min(run.index+1,run.scenario.steps.length),
        total:run.scenario.steps.length,text:caption?.text??'',heading:step?.heading,phase,action:step?.action,
        message:run.blocked,busy:run.busy}});
    }
    if(!step||phase!=='step'||run.mode!=='watch'||run.busy||guidedTimer!==undefined)return;
    guidedTimer=setTimeout(()=>{
      guidedTimer=undefined;
      if(guided===run&&run.scenario.steps[run.index]===step)advanceGuided();
    },guidedStepDelay(run.scenario.steps,run.index,run.settings));
  }
  function advanceGuided(){
    const run=guided,step=run?.scenario.steps[run.index],result=sessionController.confirmed;
    if(!run||!step||!result||run.blocked||run.busy||
      !renderedGuidedScreen||playback?.selection.screenId!==renderedGuidedScreen||guidedNeedsScreen(step)&&renderedGuidedScreen!==step.screenId)return;
    if(guidedPresentationOnly(step.action)||step.action==='require'){settleGuided(run,step,result);return;}
    if(run.mode==='try')return;
    if(!step.nodeId||!targetForStep(step)){run.blocked='Элемент больше недоступен.';syncGuided();return;}
    const interaction:ControlInteraction=step.action==='click'
      ?{nodeId:step.nodeId,event:'Click',targetSurfaceId:baseSurface,hasValue:false}
      :{nodeId:step.nodeId,event:'Change',targetSurfaceId:baseSurface,hasValue:true,value:step.value};
    run.busy=true;syncGuided();
    void executePreview(0,interaction,undefined,undefined,true).finally(()=>{
      if(guided!==run||!run.busy)return;
      run.busy=false;
      if(run.scenario.steps[run.index]===step&&!run.blocked)run.blocked='Preview не подтвердил действие.';
      syncGuided();
    });
  }
  function settleGuided(run:GuidedRun, step:GuidedStep, result:ConfirmedPreviewSession, rejection?:string){
    if(guided!==run||run.blocked||run.scenario.steps[run.index]!==step)return;
    clearTimeout(guidedTimer);guidedTimer=undefined;
    const snapshot=requiredRecord(result.preview.session);
    const selection=requiredRecord(snapshot.selection);
    run.busy=false;
    run.blocked=rejection??guidedExpectationError(step,text(selection.screenId),requiredRecord(snapshot.variableValues??{}));
    if(!run.blocked){run.index++;clearGuidedTarget();}
    syncGuided();
  }
  type ComponentSettings=Schema['ComponentPlaygroundStart'];
  interface Experiment {
    view:PlaygroundChromeState; initial:ComponentSettings; confirmed:ComponentSettings|null;
    session:PreviewSessionController; side:'A'|'B';
    designContext:Context|null; designKey:string|null; focus:HTMLElement|null; serial:number; running:boolean; queued:boolean; restoreQueued:boolean;
  }
  let playground:Experiment|null=null,playgroundTimer:ReturnType<typeof setTimeout>|undefined;
  let playgroundOpening=0;
  let otherExperiment:Experiment|null=null,comparisonPending=false;
  let comparisonRead:AbortController|null=null,comparisonError:string|undefined;
  let runtimeInspectionAbort:AbortController|null=null;
  function publishPlayground(p:Experiment,patch:Partial<PlaygroundChromeState>={}) {
    if(playground!==p)return;
    p.view={...p.view,...patch};
    chrome.patch({playground:{...p.view,side:p.side,comparison:otherExperiment?{
      active:p.side,other:otherExperiment.side,busy:comparisonPending,error:comparisonError
    }:comparisonPending?{active:p.side,other:'B',busy:true}:undefined}});
  }
  let sessionController = new PreviewSessionController(request);
  let previewTransition: { revision: number } | null = null;
  let previewLifetime = 0;
  const draftEpochs = new Map<string, number>();
  let draftEpoch = 0;
  const setDraft = (id:string,value:DemoValue) => { inputValues.set(id,value); draftEpochs.set(id,++draftEpoch); };
  const inputValues=new Map<string,DemoValue>();
  const localPasswordValues=new Map<string,string>();
  const designTabs=new Map<string,string>();
  let lastRevealedSelection:string|null=null;
  const headerStates=new Map<string,number>();
  let activePreviewNodes:CanvasNode[]=[];
  let activePreviewOccurrences:{node:CanvasNode;surface:string}[]=[];
  function stateSurface(surface?:string|null){return playback?.surfaces.find(s=>s.instanceId===surface)?.contentSource==='ControlTemplatePart'?playback.overlayInstances.find(o=>o.id===surface)?.parentId??baseSurface:surface??baseSurface;}
  const interactionKey=(interaction:ControlInteraction)=>scopedKey(interaction.nodeId,stateSurface(interaction.targetSurfaceId));
  let activeScenarioEvents=new Set<string>();
  // A hover scenario can replace the DOM under the pointer. Browsers then
  // report pointerover again for the replacement node even though the pointer
  // never left the logical anchor. Keep the hover active by node and surface.
  const activeScenarioHovers=new Set<string>();
  let pendingFocusRestore:{nodeId:string;parentId:string|null}|null=null;
  let pendingModalFocus=false;
  let suppressScenarioFocus=false;
  const pendingVisual=new Map<string,number>();
  const visualKey=(id:string,role:string,tabId?:string|null,partKey?:string|null,surface?:string|null)=>JSON.stringify([scopedKey(id,surface),role,tabId??null,partKey??null]);
  const controlPartStates=new Map<string,number>(),numericDrafts=new Map<string,string>();
  const numericOwners=new Set<string>(),numericEditorStates=new Map<string,string>();
  const guid=/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
  function tabParameters(previewMode:boolean,surface?:string|null):LayoutParameters {
    const values=previewMode?Object.fromEntries(surfaceEntries(Object.entries(playback?.scopedValues??{}),surface).filter(([,v])=>v===null||typeof v==='string'&&guid.test(v))):{};
    return {tabSelections:JSON.stringify({...values,...Object.fromEntries(previewMode?[]:designTabs)}),tabHeaderStates:JSON.stringify(Object.fromEntries(surfaceEntries(headerStates,surface)))};
  }
  function numericParameters(previewMode:boolean,surface?:string|null):LayoutParameters{
    if(!previewMode)return {};
    const values:Record<string,number>={};
    for(const [id] of surfaceEntries(Array.from(numericOwners,id=>[id,true] as [string,boolean]),surface)){
      if(Object.keys(values).length>=128)break;
      const raw=playback?.scopedValues[scopedKey(id,surface)];
      if((typeof raw==='number'||typeof raw==='string'&&raw.trim())&&Number.isFinite(Number(raw)))values[id]=Number(raw);
    }
    const confirmed=sessionController.confirmed;
    return {numericValues:JSON.stringify(values),...(confirmed?{previewSessionId:confirmed.sessionId,previewSessionVersion:confirmed.version}:{}),controlPartStates:JSON.stringify(Object.fromEntries(surfaceEntries(controlPartStates,surface)))};
  }
  let splitPreviewTimer:ReturnType<typeof setTimeout>|undefined;
  let previewLayoutRequest:AbortSignal|null=null;
  let splitPreviewDirty=false;
  const splitPrefix=(screen:string,variant:string|null,surface?:string|null)=>'split:'+screen+':'+(variant??'base')+':'+(surface&&surface!==baseSurface?surface+':':'');
  function splitParameters(screen:string,variant:string|null,surface?:string|null):LayoutParameters {
    const prefix=splitPrefix(screen,variant,surface);
    const entries=[...Object.entries(playback?.splitRatios??{}),...inputValues].flatMap(([key,value])=>key.startsWith(prefix)&&guid.test(key.slice(prefix.length))&&typeof value==='number'
      ?[[key.slice(prefix.length),value] as const]:[]);
    return entries.length?{splitRatios:JSON.stringify(Object.fromEntries(entries))}:{};
  }
  function changePreviewSplit(screen:string,variant:string|null,id:string,ratio:number,surface?:string|null) {
    const key=splitPrefix(screen,variant,surface)+id;
    if(inputValues.get(key)===ratio)return;
    const prefix=splitPrefix(screen,variant,surface);
    if(!inputValues.has(key)&&[...inputValues.keys()].filter(k=>k.startsWith(prefix)).length>=64)return;
    setDraft(key,ratio);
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
  type DesignGestureTarget={id:string;ratio:number}|{id:string;properties:NodeProperties};
  let splitDesignTarget:DesignGestureTarget|null=null;
  // Keep the accepted design model immutable until the atomic command succeeds.
  function setDesignSplitPreview(id:string,ratio:number|null) {
    setDesignGesturePreview(ratio===null?null:{id,ratio});
  }
  function setDesignGeometryPreview(id:string,properties:NodeProperties|null){
    setDesignGesturePreview(properties&&Object.keys(properties).length?{id,properties}:null);
  }
  function setDesignGesturePreview(target:DesignGestureTarget|null) {
    if(target===null){
      if(!splitDesignTarget&&!splitDesignRequest)return;
      splitDesignTarget=null;splitDesignRequest?.abort();splitDesignRequest=null;
      if(!isPreview&&design.model&&design.model.revision===context?.revision){
        const drawing=renderScreen(isolateDrawing(projected(design.model),context?.authoringRoot),{preview:false,report:()=>{}});
        reconcileScreen(design.host,drawing.root);syncSelection();
      }
      return;
    }
    if(!context||isPreview||!design.model)return;
    if(JSON.stringify(splitDesignTarget)===JSON.stringify(target))return;
    splitDesignTarget=target;
    if(!splitDesignRequest)void drawDesignSplit();
  }
  async function drawDesignSplit() {
    const target=splitDesignTarget,ctx=context,baseline=design.model;
    if(!target||!ctx||!baseline||isPreview)return;
    const active=splitDesignRequest=new AbortController();
    try {
      const parameters:LayoutParameters={theme:activeTheme,...tabParameters(false),...('ratio' in target?{splitRatios:JSON.stringify({[target.id]:target.ratio})}:{geometryPreview:JSON.stringify({[target.id]:Object.fromEntries(Object.entries(target.properties).flatMap(([name,value])=>value?.type==='number'?[[name,value.value]]:[]))})}),...(!ctx.authoringRoot&&showDataPreview?{designDataPreview:true}:{}),...(ctx.authoringRoot?{authoringRootId:ctx.authoringRoot,...(ctx.authoringSample!==undefined?{designSampleIndex:ctx.authoringSample}:{}),...(ctx.authoringVariant?{authoringVariantId:ctx.authoringVariant}:{})}:{})};
      if(ctx.variantId)parameters.variantId=ctx.variantId;
      const model=await readScreen(ctx.screen.id,parameters,activeTheme,active.signal);
      if(active.signal.aborted||context!==ctx||design.model!==baseline||isPreview||!splitDesignTarget)return;
      if(model.boxes.has(model.screen)&&model.boxes.has(target.id)){
        const drawing=renderScreen(isolateDrawing(projected(model),context?.authoringRoot),{preview:false,report:()=>{}});
        reconcileScreen(design.host,drawing.root);syncSelection();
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
  const previewSourceNodes=new Map<string,Promise<ScreenSourceNode[]>>(),screenScenarios=new Map<string,Promise<Scenario[]>>(),assetUrls=new Map<string,Promise<string>>();
  const screenModels = new ScreenModelCache<DrawingModel>();
  const designDrawings = new Map<DrawingModel, DesignDrawing>();
  let modelScope: string | null = null;
  let retainedDesignRevision: { previous: number; revision: number; screen: string } | null = null;
  let resources:Promise<Resources>|null=null;
  let resourceDocument: string | null = null, resourceRevision: number | null = null;
  let resourceEpoch: number | null = null;
  let resourceController = new AbortController();
  const fonts = new DocumentFontRegistry(async () => { throw new Error('No font asset loader'); });
  const propertyPreviews=new Map<string,Map<string,NodeProperties>>();
  function currentContext():Context{if(!context)throw new Error('No active screen');return context;}
  function documentSignal():AbortSignal{if(!controller)throw new Error('No active screen request');return controller.signal;}
  function sourceNodes(value: SourceNodes) { return Array.isArray(value) ? value : value.nodes; }
  function synchronizeModelScope(next: InputContext) {
    const scope = JSON.stringify([next.navigationEpoch, next.documentId, next.revision]);
    if (modelScope !== scope) {
      screenModels.clear();
      designDrawings.clear();
      modelScope = scope;
    }
  }
  /** Advance only when the server proved that other screens and shared resources
   * are unchanged. Keep the existing LRU/weight limits and discard affected drawings. */
  function advanceKnownRevision(previous: number, revision: number, affected: ReadonlySet<string>, nextTokens?: unknown[], nextStyles?: unknown[]) {
    if(playground)return; // A running experiment remains on its source revision.
    const next = getContext();
    retainedDesignRevision = null;
    if (next.revision !== previous ||
        modelScope !== JSON.stringify([next.navigationEpoch, next.documentId, previous])) return;
    if (context?.revision === previous && !affected.has(context.screen.id.toLowerCase()))
      retainedDesignRevision = { previous, revision, screen: context.screen.id };
    const retainedDrawings = new Map<DrawingModel, DesignDrawing>();
    const tokenMap = nextTokens ? new Map(nextTokens.map(token).map(t => [t.id, t])) : undefined;
    const styleMap = nextStyles ? new Map(nextStyles.map(style).map(s => [s.id, s])) : undefined;
    if (resources && (tokenMap || styleMap)) {
      const loading = resources.then(shared => ({ ...shared, tokens: tokenMap ?? shared.tokens, styles: styleMap ?? shared.styles }));
      resources = loading;
      void loading.catch(() => { if (resources === loading) resources = null; });
    }
    screenModels.advanceRevision(affected, model => {
      const rebased = { ...model, revision, tokens: tokenMap ?? model.tokens, styles: styleMap ?? model.styles };
      const drawing = designDrawings.get(model);
      if (drawing) retainedDrawings.set(rebased, drawing);
      return rebased;
    });
    designDrawings.clear();
    for (const [model, drawing] of retainedDrawings) designDrawings.set(model, drawing);
    modelScope = JSON.stringify([next.navigationEpoch, next.documentId, revision]);
  }
  function cachedSourceNodes(documentId: string, screen: string, revision: number) {
    const next = getContext();
    synchronizeModelScope(next);
    if (next.documentId === documentId && next.revision === revision) return screenModels.getNodes(screen);
  }
  function rememberSourceNodes(documentId: string, screen: string, revision: number, nodes: ScreenSourceNode[]) {
    const next = getContext();
    synchronizeModelScope(next);
    if (next.documentId === documentId && next.revision === revision) screenModels.setNodes(screen, nodes);
  }
  function clearResourceReads() {
    resourceController.abort();
    resourceController = new AbortController();
    for (const url of assetUrls.values()) void url.then(value => { if (value.startsWith('blob:')) URL.revokeObjectURL(value); }, () => {});
    assetUrls.clear();
    resources = null;
    for (const host of [design.host, preview.host])
      for (const image of host.querySelectorAll<HTMLImageElement>('img[data-loaded-asset]')) delete image.dataset.loadedAsset;
  }
  let previewFrame = 0;
  const previewKey = (documentId:string|null, screen:string, variantId:string|null|undefined) => JSON.stringify([documentId, screen, variantId ?? null]);
  const visualProperties = new Set(['visible', 'opacity', 'text', 'textColor', 'textAlignment', 'fontSize', 'fontFamily', 'fontFallback', 'fontWeight', 'fontStyle','underline','strikethrough', 'lineHeight', 'letterSpacing', 'wrap', 'enabled', 'placeholder', 'value', 'multiline', 'inputType', 'backgroundColor', 'borderColor', 'borderWidth', 'cornerRadius', 'shadow', 'altText', 'fit', 'overflow', 'scrollbarVisibility', 'rotation', 'transformScale', 'iconName', 'strokeColor', 'strokeWidth', 'lineDirection', 'startArrow', 'endArrow', 'borderPattern', 'imageClip', 'linearGradient', 'radiusTopLeft', 'radiusTopRight', 'radiusBottomRight', 'radiusBottomLeft',
    'checked', 'allowIndeterminate', 'indeterminate', 'group', 'options', 'allowEmpty', 'allowCustom', 'minimum', 'maximum', 'step',
    'orientation', 'trackColor', 'activeColor', 'invalid', 'designState', 'hoverBackgroundColor', 'pressedBackgroundColor',
    'invalidBorderColor', 'showAlpha', 'minimumDate', 'maximumDate', 'weekStartsOn', 'minimumTime', 'maximumTime', 'minuteStep', 'hourCycle', 'swatches']);

  function isolateDrawing(model:DrawingModel,rootId:string|null|undefined):DrawingModel{
    if(!rootId)return model;
    const ids=new Set<string>();
    for(const node of model.orderedNodes){
      if(node.id===rootId||ids.has(node.parentId))ids.add(node.id);
    }
    const orderedNodes=model.orderedNodes.filter(n=>ids.has(n.id)).map(n=>n.id===rootId?{...n,parentId:model.screen}:n);
    const nodes=new Map(orderedNodes.map(n=>[n.id,{...model.nodes.get(n.id)!,parentId:n.parentId}]));
    return {...model,orderedNodes,nodes};
  }

  function projected(model:DrawingModel):DrawingModel {
    if (!context || !model) return model;
    const edits = propertyPreviews.get(previewKey(context.documentId, model.screen, context.variantId));
    if (!edits?.size) return model;
    const nodes = new Map(model.nodes), boxes = new Map(model.boxes), overrides = new Map(model.overrides);
    for (const [id, properties] of edits) {
      const node = nodes.get(id), box = boxes.get(id);
      if (!node || !box) continue;
      const definitions = model.kinds.get(node.kind)?.properties ?? {};
      const appearance:NodeProperties = Object.fromEntries(Object.entries(properties).filter(([name]) => visualProperties.has(name)));
      if(properties.rotation)appearance.rotationOrigin={type:'enum',value:'Center'};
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
      const drawing = renderScreen(isolateDrawing(projected(design.model),context.authoringRoot), { preview: false, report: () => {} });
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
    delete view.host.dataset.previewSessionId;
    delete view.host.dataset.previewSessionVersion;
    view.feedback.patch({status:'',diagnostics:[],canRetry:false});
    view.model = null;
    view.selected = null;
  }

  function showMode(next:boolean) {
    cancelDesignSplit();clearSplitPreviewTimer();
    if(!next&&playground){
      const ended=playground;playground=null;clearTimeout(playgroundTimer);playgroundOpening++;
      closeComparison();
      viewport.style.removeProperty('zoom');viewport.style.removeProperty('background');
      delete viewport.dataset.playgroundBackground;viewport.removeAttribute('data-playground-inspect');
      activeTheme=ended.view.editorTheme;
      context=ended.designContext;contextKey=ended.designKey;
      chrome.patch({playground:undefined,theme:activeTheme});
      screenModels.clear();
      requestAnimationFrame(()=>{if(ended.focus?.isConnected&&getContext().documentId===ended.designContext?.documentId)ended.focus.focus();});
    }
    if(!next&&guidedSource){
      stopGuided();
      const old=guidedSource;guidedSource=null;old.cancel.abort();renderedGuidedScreen=null;
      context=old.context;contextKey=old.key;
    }
    isPreview = next;
    publishMode(next);
    onDesignChange();
    if (!next) {
      clearTimeout(responsiveTimer); responsiveTimer = undefined;
      requestedPresentationKey = null;
      viewport.style.removeProperty('transform');
      viewport.style.removeProperty('transform-origin');
      displayHost.style.removeProperty('width');
      displayHost.style.removeProperty('height');
      presentationHost.scrollTo(0, 0);
      cancelAnimationFrame(previewFrame);
      previewFrame = 0;
      previewLifetime++;
      previewTransition = null;
      sessionController.close();
      playback = null;
      draftEpochs.clear();pendingVisual.clear();activePreviewNodes=[];
      inputValues.clear();localPasswordValues.clear();headerStates.clear();controlPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear();
      resetView(preview);
    }
  }

  let authoringHighlights=new Set<string>(),authoringSlots=new Map<string,string>();
  let instanceSlotHighlight:{nodeId:string;name:string;regions:readonly {left:number;top:number;width:number;height:number}[]}|null=null;
  function paintAuthoringDecoration(){
    for(const wrapper of boundary.querySelectorAll<HTMLElement>('[data-visual-node]')){
      const id=wrapper.dataset.visualNode??'',slot=authoringSlots.get(id);
      wrapper.toggleAttribute('data-component-binding-highlight',!isPreview&&authoringHighlights.has(id));
      if(!isPreview&&slot)wrapper.dataset.componentSlot=slot;else delete wrapper.dataset.componentSlot;
      for(const existing of wrapper.querySelectorAll<HTMLElement>(':scope > .component-slot-virtual-highlight'))existing.remove();
      if(!isPreview&&instanceSlotHighlight?.nodeId===id)for(const region of instanceSlotHighlight.regions){
        const marker=document.createElement('span');marker.className='component-slot-virtual-highlight';marker.dataset.slotName=instanceSlotHighlight.name;marker.setAttribute('aria-hidden','true');
        marker.style.left=(region.left*100)+'%';marker.style.top=(region.top*100)+'%';marker.style.width=(region.width*100)+'%';marker.style.height=(region.height*100)+'%';wrapper.append(marker);
      }
    }
  }
  function decorateAuthoring(ids:readonly string[],slots:readonly {id:string;name:string}[]){
    authoringHighlights=new Set(ids);authoringSlots=new Map(slots.map(s=>[s.id,s.name]));paintAuthoringDecoration();
  }
  function decorateInstanceSlot(nodeId:string|null,name:string|null,regions:readonly {left:number;top:number;width:number;height:number}[]){
    instanceSlotHighlight=nodeId&&name&&regions.length?{nodeId,name,regions}:null;paintAuthoringDecoration();
  }
  function syncSelection() {
    paintAuthoringDecoration();
    const id = getContext().selection?.id;
    for(const wrapper of boundary.querySelectorAll<HTMLElement>('[data-visual-node]')){wrapper.removeAttribute('data-selected');wrapper.toggleAttribute('data-editor-locked',!wrapper.hasAttribute('data-design-occurrence')&&!!design.model&&inheritedLock(design.model,wrapper.dataset.visualNode??''));}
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
      void Promise.resolve(sourceNodes(ctx.sourceNodes)).then(sourceNodes=>{
        if(context!==ctx||isPreview||getContext().selection?.id!==id)return;
        const nodes=new Map(sourceNodes.map(n=>[n.id,n]));let child=nodes.get(id),changed=false;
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
    if(guidedSource&&context&&context.documentId===next.documentId&&context.navigationEpoch===next.navigationEpoch&&context.revision===next.revision)return;
    if(guidedSource)showMode(false);
    if(playground&&context&&context.documentId===next.documentId&&context.navigationEpoch===next.navigationEpoch){
      publishPlayground(playground,{sourceChanged:next.revision!==playground.view.revision});
      return;
    }
    if(playground)showMode(false);
    synchronizeModelScope(next);
    const nextContext:Context|null=next.screen&&next.documentId&&next.sourceNodes&&typeof next.revision==='number'&&Number.isSafeInteger(next.revision)?{...next,screen:next.screen,documentId:next.documentId,revision:next.revision,sourceNodes:next.sourceNodes}:null;
    const key = nextContext ?
      `${nextContext.navigationEpoch}:${nextContext.documentId}:${nextContext.screen.id}:${nextContext.revision}:${nextContext.variantId ?? "base"}:${nextContext.authoringRoot??""}:${nextContext.authoringVariant??""}:${nextContext.authoringSample??""}` : null;
    const documentChanged = next.documentId !== resourceDocument || next.navigationEpoch !== resourceEpoch;
    if (documentChanged || next.revision !== resourceRevision) {
      if (documentChanged) fonts.dispose();
      if (!nodeEdit || documentChanged) clearResourceReads();
      resourceDocument = next.documentId;
      resourceRevision = next.revision;
      resourceEpoch = next.navigationEpoch;
    }
    chrome.patch({available:!!key});
    if (contextKey === key) {
      if (!nextContext || !context || context.sourceNodes === nextContext.sourceNodes) return;
      const previous = context.sourceNodes;
      if (Array.isArray(nextContext.sourceNodes) && (Array.isArray(previous) || (!previous.signal.aborted && design.key !== null))) return;
    }
    const sameScreen = !documentChanged && next.screen?.id === context?.screen.id && next.authoringRoot===context?.authoringRoot && next.authoringVariant===context?.authoringVariant;
    const revisionChanged = key !== contextKey;
    const advancePreview = isPreview && sameScreen && context && nextContext &&
      nextContext.variantId === context.variantId && nextContext.revision > context.revision;
    contextKey = key;
    cancelDesignSplit();clearSplitPreviewTimer();
    if(nextContext?.revision!==context?.revision){
      const retainDesignTabs = retainedDesignRevision !== null && nextContext !== null && retainedDesignRevision.previous === context?.revision &&
        retainedDesignRevision.revision === nextContext?.revision && retainedDesignRevision.screen === nextContext.screen.id;
      if (!retainDesignTabs) designTabs.clear();
      lastRevealedSelection=null;
    }
    retainedDesignRevision = null;
    controller?.abort();
    controller = new AbortController();
    previewSourceNodes.clear();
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
    if (advancePreview) advancePreviewRevision(context.revision);
    else if (isPreview && revisionChanged) restartPreview();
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

  async function readScenarios(screenId:string, signal:AbortSignal):Promise<Scenario[]> {
    let total:number;
    const items:Scenario[] = [];
    do {
      const page = await readPath('scenarios', { screenId, limit: 100, offset: items.length }, signal);
      total = number(page.total);
      const values = page.items;
      if (!Array.isArray(values) || !Number.isSafeInteger(total) || total < items.length + values.length ||
        page.offset !== items.length || !values.length && items.length < total)
        throw new Error('Сервер вернул неполный список сценариев.');
      items.push(...values.map(scenario));
    } while (items.length < total);
    return items;
  }

  function readResources() {
    if (resources) return resources;
    const signal=resourceController.signal,ctx=currentContext();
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
        return { fontFamilies, kinds: new Map(array(profile.kinds,kind).map(k=>[k.kind,k])),
          assets: new Map(array(manifest.assets,asset).map(a=>[a.id,a])), tokens, styles };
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
    const current = currentContext();
    if (screen === current.screen.id) return sourceNodes(current.sourceNodes);
    const cached = screenModels.getNodes(screen);
    if (cached) return cached;
    if (!previewSourceNodes.has(screen) && previewSourceNodes.size >= 4) {
      const oldest = previewSourceNodes.keys().next().value;
      if (oldest !== undefined) previewSourceNodes.delete(oldest);
    }
    return readCached(previewSourceNodes, screen, () =>
      readScreenSourceNodes(request, current.documentId, screen, current.revision, documentSignal()));
  }

  async function readDesignModel() {
    const current = currentContext();
    const variant = current.variantId;
    const [shared, variants, nodes, authoringList] = await Promise.all([
      readResources(),
      variant ? readPath(`screens/${current.screen.id}/variants`,
        { variantId: variant, offset: 0, limit: 1 }, documentSignal()) : null,
      sourceNodes(current.sourceNodes),
      current.authoringRoot?readPath('components',{rootNodeId:current.authoringRoot,limit:1},documentSignal()):null
    ]);
    if(context!==current)throw new DOMException('Cancelled','AbortError');
    const authoringDefinition=authoringList?array(authoringList.items,requiredRecord)[0] as unknown as Schema['ComponentDefinition']|undefined:undefined;
    const authoring=authoringDefinition?await readPath('components/'+authoringDefinition.id,current.authoringVariant?{variantId:current.authoringVariant}:{},documentSignal()):null;
    const overrides = new Map<string,NodeProperties>();
    const variantItem=variants?array(variants.items,requiredRecord)[0]:null;
    for (const item of array(variantItem?.overrides??[],requiredRecord)) {
      const id=text(item.nodeId), values=overrides.get(id)??{};
      values[text(item.property)]=nodeProperty(item.value);overrides.set(id,values);
    }
    if(authoringDefinition&&authoring){const values=requiredRecord(authoring.effectiveParameters);for(const b of authoringDefinition.bindings??[]){const value=requiredRecord(requiredRecord(values[b.parameterId]).value);const type=value.valueType;const converted=nodeProperty({...value,type:type==='text'?'string':type==='bool'?'boolean':type});const fields=overrides.get(b.nodeId)??{};fields[b.property]=converted;overrides.set(b.nodeId,fields);}}
    return {
      ...shared, authoringDefinition, baseProperties: new Map(nodes.map(node=>[node.id,node.properties])), overridden: new Map([...overrides].map(([id, values]) => [id, new Set(Object.keys(values))])),
      nodes: new Map(nodes.map(node => [node.id, {
        ...node, properties: { ...node.properties, ...overrides.get(node.id) }
      }]))
    };
  }

  async function readScreen(screen:string, parameters:LayoutParameters|null, theme:Theme, signal:AbortSignal, cacheKey?:string):Promise<DrawingModel> {
    if (cacheKey !== undefined) {
      const cached = screenModels.getModel(screen, cacheKey);
      if (cached) return cached;
    }
    const start = currentContext();
    const currentSignal = documentSignal();
    const [shared, structure, layout, scenarios] = await Promise.all([
      readResources(),
      playground&&parameters?.previewSessionId ? Promise.resolve([] as ScreenSourceNode[]) : readNodes(screen),
      readScreenLayout(request, start.documentId, screen, start.revision, parameters ?? {}, signal),
      parameters?.previewWidth != null && !playground ? readCached(screenScenarios, screen, () => readScenarios(screen, currentSignal)) : null
    ]);
    signal.throwIfAborted();
    currentSignal.throwIfAborted();
    const authored=new Map(structure.map(n=>[n.id,n]));
    const orderedNodes = (layout.renderNodes ?? structure).map(node=>{
      const source=authored.get(node.id);
      return parameters?.previewWidth==null&&source&&source.parentId!==node.parentId
        ? {...node,authoredParentId:source.parentId}:node;
    });
    const overrides = new Map(layout.overrides.map(item => [item.nodeId, item.properties]));
    const model: DrawingModel = {
      ...shared, screen, revision: start.revision, theme, scenarios: scenarios ?? [], diagnostics: layout.diagnostics,
      orderedNodes, sourceNodes:structure,
      nodes: new Map(orderedNodes.map(node => [node.id, {
        ...node, properties: { ...node.properties,
          ...overrides.get(node.id) }
      }])),
      boxes: new Map(layout.items.map(box => [box.objectId, box])),
      overrides,slotVisualNodes:layout.slotVisualNodes
    };
    if (cacheKey !== undefined && model.boxes.has(screen)) {
      if (!screenModels.getNodes(screen)) screenModels.setNodes(screen, structure);
      const weight = JSON.stringify([layout, model.scenarios]).length * 2 + model.nodes.size * 128;
      screenModels.setModel(screen, cacheKey, structure, model, weight);
    }
    return model;
  }

  function readAsset(id:string) {
    const { documentId, revision } = currentContext();
    const signal = resourceController.signal;
    return readCached(assetUrls, id, async () => {
      const data = await request.readPng(`/api/v1/documents/${documentId}/assets/${id}?revision=${revision}`, {}, signal);
      if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
      // SVG data URLs have an opaque origin even if opened outside the img context.
      // Do not mint same-origin navigable SVG blob documents.
      if (data.type === 'image/svg+xml') {
        return new Promise<string>((resolve, reject) => {
          const reader = new FileReader();
          reader.onerror = () => reject(reader.error);
          reader.onload = () => signal.aborted ? reject(new DOMException('Cancelled', 'AbortError')) : resolve(String(reader.result));
          reader.readAsDataURL(data);
        });
      }
      return URL.createObjectURL(data);
    });
  }

  function displayDemo(id:string, initial:DemoValue):DemoValue {
    if(inputValues.has(id))return inputValues.get(id)??null;
    return playback && Object.hasOwn(playback.scopedValues, id) ? playback.scopedValues[id] ?? null : initial;
  }

  function applyEnvironment(host:HTMLElement,p:Experiment){
    const width=Number((p.confirmed??p.view.configuration).viewport.width);
    const available=Math.max(1,(host.parentElement?.clientWidth??width)-24);
    const zoom=p.view.zoom??'Fit';
    host.style.zoom=String(zoom==='Fit'?Math.min(1,available/Math.max(1,width)):zoom/100);
    const background=p.view.background??'Default';
    host.dataset.playgroundBackground=background==='Checker'?'checker':'solid';
    host.style.background=background==='Default'?'':background==='Light'?'#ffffff':background==='Dark'?'#20242c':background==='Checker'?'':background;
  }

  function sizePreview() {
    if(playground){
      const size=playground.confirmed?.viewport??playground.view.configuration.viewport;
      const width=Number(size.width),height=Number(size.height);
      viewport.style.width=width+'px';viewport.style.height=height+'px';
      applyEnvironment(viewport,playground);
      return {width,height};
    }
    const available = presentationHost.getBoundingClientRect();
    const mode=guidedSource?'fit':presentationMode;
    const desired = previewPresentation(mode, currentContext().screen.dimensions, available, responsiveWidth);
    if(mode === 'responsive') chrome.patch({responsiveViewportWidth: desired.viewport.width});
    // Keep the mounted geometry aligned with the last confirmed runtime viewport
    // while a Responsive transition is in flight.
    const logical: PreviewSize = playback?.surfaces[0]?.bounds ?? desired.viewport;
    const scale = previewScale(mode, logical, available);
    viewport.style.width = logical.width + 'px';
    viewport.style.height = logical.height + 'px';
    viewport.style.transformOrigin = '0 0';
    viewport.style.transform = scale === 1 ? 'none' : `scale(${scale})`;
    displayHost.style.width = logical.width * scale + 'px';
    displayHost.style.height = logical.height * scale + 'px';
    return desired.viewport;
  }

  let showDataPreview=true;
  function setShowDataPreview(next:boolean){
    if(showDataPreview===next)return;
    showDataPreview=next;
    if(!isPreview){cancelDesignSplit();cancelView(design);design.model=null;onDesignChange();renderActive();}
  }
  function renderActive() {
    if (!context) return;
    if (isPreview) {
      // A queued interaction will render its confirmed session when it settles.
      // Avoid issuing layout reads for versions already being superseded.
      // A speculative, unpinned layout can be replaced while its native scroll
      // event is still debounced. Mount interactive Preview only after the session opens.
      if (!sessionController.confirmed || previewTransition || sessionController.pending) return;
      const desired = sizePreview();
      const size = playback?.surfaces[0]?.bounds ?? desired;
      const selection = playback?.selection;
      const parameters:LayoutParameters = { previewWidth: size.width, previewHeight: size.height, theme: activeTheme };
      if (selection?.datasetId) parameters.datasetId = selection.datasetId;
      loadView(preview, playback?.surfaces.length ? playback.surfaces.map(s=>s.screenId) : [selection?.screenId ?? context.screen.id, ...(playback?.overlays ?? [])], parameters, selection ? selection.variantId : context.variantId);
    } else loadView(design, [context.screen.id], { theme: activeTheme,...(!context.authoringRoot&&showDataPreview?{designDataPreview:true}:{}),...(context.authoringRoot?{authoringRootId:context.authoringRoot,...(context.authoringSample!==undefined?{designSampleIndex:context.authoringSample}:{}),...(context.authoringVariant?{authoringVariantId:context.authoringVariant}:{})}:{}) }, context.variantId);
  }

  async function loadView(view:View, screens:string[], parameters:LayoutParameters|null, variantId:string|null) {
    const previewMode = view === preview;
    const theme = activeTheme;
    const presentations = previewMode ? playback?.surfaces ?? [] : [];
    const interactive = (index:number) => presentations[index]?.interactive ?? index===screens.length-1;
    const key = JSON.stringify([screens, presentations, parameters, variantId, theme, playback?.scopedValues, presentations.map(p=>[tabParameters(previewMode,stateSurface(p.instanceId)),numericParameters(previewMode,stateSurface(p.instanceId))]), tabParameters(previewMode), numericParameters(previewMode), previewMode?screens.map((screen,index)=>splitParameters(screen,index===0?variantId:null,stateSurface(presentations[index]?.instanceId))):null]);
    if (view.key === key) {if(previewMode)syncGuided();return;}
    cancelView(view);
    view.key = key;
    const signal = (view.controller = new AbortController()).signal;
    if(previewMode)previewLayoutRequest=signal;
    const drawingContext = context;
    const drawingPreviewLifetime = previewLifetime;
    const drawingSessionVersion = sessionController.confirmed?.version;
    const current = () => !signal.aborted && context === drawingContext && isPreview === previewMode;
    const acceptsSurfaceInteraction = (index:number) => isPreview === previewMode && !playground?.view.busy && !playground?.view.inspecting && (previewMode
      ? previewLifetime === drawingPreviewLifetime && (playback?.surfaces.length
        ? playback.surfaces.some(s=>s.instanceId===(presentations[index]?.instanceId??null) && s.screenId===screens[index] && s.interactive)
        : index===screens.length-1 && screens[index]===(playback?.overlays.at(-1) ?? playback?.selection.screenId ?? context?.screen.id))
      : context === drawingContext);
    view.feedback.patch({ ...(!view.host.hasChildNodes() ? {status:'Загрузка экрана…'} : {}),canRetry:false });
    try {
      const reads = new Map<string,Promise<DrawingModel>>();
      const models = await Promise.all(screens.map((screen, index) => {
        const variant = index === 0 ? variantId : null;
        const ratioParameters = previewMode ? splitParameters(screen, variant,stateSurface(presentations[index]?.instanceId)) : {};
        const presentation = presentations[index];
        const query = { ...parameters, ...(presentation&&index>0?{previewWidth:presentation.bounds.width,previewHeight:presentation.bounds.height}:{}),
          ...(presentation?.instanceId?{previewSurfaceId:presentation.instanceId}:{}), ...(variant ? { variantId: variant } : {}), ...ratioParameters,
          ...tabParameters(previewMode,stateSurface(presentation?.instanceId)), ...numericParameters(previewMode,stateSurface(presentation?.instanceId)) };
        const cacheKey = JSON.stringify([previewMode, query]);
        const key = JSON.stringify([screen, cacheKey]);
        if (!reads.has(key)) reads.set(key, readScreen(screen, query, theme, signal, cacheKey));
        const read=reads.get(key);if(!read)throw new Error('Missing screen read');return read;
      }));
      if (!current()) return;
      // A newer command may have arrived while these layouts were being read.
      // Never publish an older drawing over the current interactive surface.
      if(previewMode&&view.host.hasChildNodes()&&
        (sessionController.pending||sessionController.confirmed?.version!==drawingSessionVersion)){
        view.key=null;return;
      }
      if(previewMode){
        const interactiveModels=models.filter((_,index)=>interactive(index));
        activePreviewOccurrences=models.flatMap((model,index)=>interactive(index)?model.orderedNodes.map(node=>({node,surface:stateSurface(presentations[index]?.instanceId)})):[]);
        activePreviewNodes=activePreviewOccurrences.map(o=>o.node);
        const projectedEvents=playground?sessionController.confirmed?.preview.playgroundScenarioEvents:undefined;
        activeScenarioEvents=new Set(Array.isArray(projectedEvents)
          ?projectedEvents.map(raw=>{const e=requiredRecord(raw);return text(e.nodeId)+':'+String(e.event);})
          :interactiveModels.flatMap(model=>model.scenarios.map(s=>s.nodeId+':'+s.event)));
      }
      if (previewMode && (controlPartStates.size || headerStates.size)) {
        const parts = new Set<string>(), headers = new Set<string>();
        for (const [index,active] of models.entries()) if(interactive(index)) for (const node of active.orderedNodes) {
          if (!active.boxes.has(node.id)) continue;
          const scope=(id:string)=>scopedKey(id,stateSurface(presentations[index]?.instanceId));
          if (node.numericPart?.enabled) parts.add(scope(node.numericPart.stateKey));
          if (node.togglePart?.enabled) parts.add(scope(node.togglePart.stateKey));
          if (node.textInputPart?.enabled) parts.add(scope(node.textInputPart.stateKey));
          if (node.rangePart?.enabled && node.rangePart.kind==='Slider') parts.add(scope(node.rangePart.stateKey));
          if (node.disclosurePart?.enabled) parts.add(scope(node.disclosurePart.stateKey));
          if (node.kind === 'Button' && node.buttonState !== undefined && !(node.buttonState & 16)) parts.add(scope(node.id));
          if (node.tabHeader?.enabled) headers.add(scope(node.id));
        }
        for (const id of controlPartStates.keys()) if (!parts.has(id)) controlPartStates.delete(id);
        for (const id of headerStates.keys()) if (!headers.has(id)) headerStates.delete(id);
      }
      const diagnostics = new Set<string>(), content = document.createDocumentFragment();
      let shown = false;
      for (const [index, model] of models.entries()) {
        const acceptsInteraction=()=>acceptsSurfaceInteraction(index);
        const presentation=presentations[index];
        const surface=stateSurface(presentation?.instanceId);
        const scope=(id:string)=>scopedKey(id,surface);
        const { screen, boxes } = model;
        for (const item of model.diagnostics) {
          const name = model.nodes.get(item.objectId)?.name || item.objectId;
          diagnostics.add(`${name} · ${item.property}: ${item.message} (${item.code})`);
        }
        if (!boxes.has(screen)) continue;
        if(previewMode)for(const n of model.orderedNodes)if(n.numericPart){numericOwners.add(scope(n.numericPart.controlId));if(n.numericPart.role==='ValueEditor')numericEditorStates.set(scope(n.numericPart.controlId),scope(n.numericPart.stateKey));}
        const renderModel = previewMode ? model : isolateDrawing(projected(model),drawingContext?.authoringRoot);
        const canReuseDrawing = !previewMode && !view.host.hasChildNodes() && renderModel === model &&
          numericDrafts.size === 0 && model.nodes.size <= 1000;
        const renderDiagnostics: string[] = [];
        const options: RenderOptions = {
          preview: previewMode, staticPresentation:!previewMode&&model.orderedNodes.some(n=>!!n.designCollection), trigger: (id, event, role, value, partKey) => {
            if(acceptsInteraction()) trigger(id,event,role,value,presentation?.instanceId??emptyOverlayTarget,partKey);
          },
          triggerNumeric:(id,event,role,value)=>{if(acceptsInteraction())trigger(id,event,role,value,presentation?.instanceId??emptyOverlayTarget);},
          getDemo: previewMode ? (id,initial)=>displayDemo(scope(id),initial) : undefined,
          setDemo: (id, value) => { if (acceptsInteraction()) setDraft(scope(id), value); },
          getEditorDemo:(id,fallback,password)=>{
            if(password){
              // Authored values are document data. Deliver them only to the native
              // editor, never to the template context or projected render nodes.
              const source=model.sourceNodes.find(n=>n.id===id);
              const author=source?.properties.value;
              const initial=author?.type==='string'&&author.value.length===fallback.length?author.value:fallback;
              if(!previewMode)return initial;
              const draft=inputValues.get(scope(id));
              if(typeof draft==='string')return draft;
              return localPasswordValues.get(scope(id))??(playback&&Object.hasOwn(playback.scopedValues,scope(id))?fallback:initial);
            }
            if(!previewMode)return fallback;
            if(playback?.redactedValueIds.includes(id))return fallback;
            return String(displayDemo(scope(id),fallback)??'');
          },
          getNumericDraft:id=>numericDrafts.get(scope(id)),
          setNumericDraft:(id,value)=>{if(!acceptsInteraction())return;if(value===undefined){numericDrafts.delete(scope(id));const key=numericEditorStates.get(scope(id));if(key){const flags=(controlPartStates.get(key)??0)&~32;if(flags)controlPartStates.set(key,flags);else controlPartStates.delete(key);}}else numericDrafts.set(scope(id),value);},
          setNumericValue:(id,value)=>{if(!acceptsInteraction())return;numericOwners.add(scope(id));setDraft(scope(id),value);},
          setControlPartState:(id,state)=>{if(!acceptsInteraction()||!previewMode||!id||(controlPartStates.get(scope(id))??0)===state)return;
            const previous=controlPartStates.get(scope(id))??0;
            if(state===0)controlPartStates.delete(scope(id));else if(controlPartStates.size<128||controlPartStates.has(scope(id)))controlPartStates.set(scope(id),state);else return;
            const part=model.orderedNodes.find(n=>n.numericPart?.stateKey===id)?.numericPart;
            const toggle=model.orderedNodes.find(n=>n.togglePart?.stateKey===id)?.togglePart;
            const editor=model.orderedNodes.find(n=>n.textInputPart?.stateKey===id)?.textInputPart;
            const range=model.orderedNodes.find(n=>n.rangePart?.stateKey===id)?.rangePart;
            const disclosure=model.orderedNodes.find(n=>n.disclosurePart?.stateKey===id)?.disclosurePart;
            if((previous&7)!==(state&7))setVisualState(part?.controlId??toggle?.controlId??editor?.controlId??range?.controlId??disclosure?.controlId??id,
              part?.role??editor?.role??disclosure?.role??(range?'SliderSurface':'ClickSurface'),state,undefined,disclosure?.key??undefined,presentation?.instanceId);
            renderActive();},
          setTab:(id,tab)=>{
            if(!acceptsInteraction())return;
            // Document nodes can replay a typed selection through the existing session.
            // Derived component occurrences have their own transient identity and state.
            if(previewMode){
              void executePreview(0,{nodeId:id,event:'Click',role:'Header',tabId:tab,targetSurfaceId:presentation?.instanceId??emptyOverlayTarget,hasValue:false});
              return;
            }
            if(model.nodes.get(id)?.designOccurrence||model.nodes.get(id)?.designComponentOwnerId)return;
            const values=designTabs;
            if(values.get(id)===tab||values.size>=64&&!values.has(id))return;
            values.set(id,tab);renderActive();
          },
          setTabState:(id,state)=>{if(!acceptsInteraction()||!previewMode||!id||(headerStates.get(scope(id))??0)===state)return;if(state===0)headerStates.delete(scope(id));else if(headerStates.size<128||headerStates.has(scope(id)))headerStates.set(scope(id),state);else return;
            const header=model.nodes.get(id)?.tabHeader;
            if(header)setVisualState(header.controlId,'Header',state,header.tabId,undefined,presentation?.instanceId);
            renderActive();},
          setSplit: previewMode?(id,ratio)=>{if(acceptsInteraction())changePreviewSplit(screen,index===0?variantId:null,id,ratio,surface);}:undefined,
          commitScroll:previewMode?(id,x,y)=>{if(acceptsInteraction())void executePreview(0,{nodeId:id,event:'ScrollTo',pointX:x,pointY:y,targetSurfaceId:presentation?.instanceId??emptyOverlayTarget,hasValue:false});}:undefined,
          commitSplit:previewMode?(id,ratio)=>{if(acceptsInteraction())void executePreview(0,{nodeId:id,event:'Split',value:String(ratio),targetSurfaceId:presentation?.instanceId??emptyOverlayTarget,hasValue:true},splitPrefix(screen,index===0?variantId:null,surface)+id);}:undefined,
          report: (node, property, message) => renderDiagnostics.push(`${node.name || node.id} · ${property}: ${message}`)
        };
        const cached = canReuseDrawing ? designDrawings.get(model) : undefined;
        const root = cached ? cached.instantiate(options.setTab) : renderScreen(renderModel, options).root;
        if (cached) {
          designDrawings.delete(model);
          designDrawings.set(model, cached);
        } else if (canReuseDrawing) {
          const instantiate = createDesignScreenTemplate(model, root);
          if (instantiate) {
            designDrawings.set(model, { instantiate, diagnostics: renderDiagnostics });
            for (const oldest of designDrawings.keys()) {
              if (designDrawings.size <= 2) break;
              designDrawings.delete(oldest);
            }
          }
        }
        for (const item of cached?.diagnostics ?? renderDiagnostics) diagnostics.add(item);
        if (previewMode) {
          const surface = previewSurface(model, root, interactive(index)&&!playground?.view.inspecting, presentations[index]);
          surface.dataset.revision = String(model.revision);
          content.append(surface);
        } else content.append(root);
        shown = true;
      }
      const focus = view.host.contains(document.activeElement) ? document.activeElement : null;
      const focusedNode = focus?.closest<HTMLElement>('[data-visual-node]')?.dataset.visualNode;
      const focusedSurface=focus?.closest<HTMLElement>('.preview-screen');
      const focusedScrollHost = focus instanceof HTMLElement && focus.hasAttribute('data-scroll-container');
      const focusedSplitter = focus instanceof HTMLElement && focus.hasAttribute('data-splitter');
      const selection = inputControl(focus) ? [focus.selectionStart, focus.selectionEnd, focus.selectionDirection] as const : null;
      if (!previewMode && view.host.hasChildNodes()) reconcileScreen(view.host, content);
      else if (previewMode) {
        // Reconcile surviving surfaces even when a popup opens or closes. The base
        // surface must retain its DOM identity (including pointer and focus targets).
        const previous=[...view.host.children].filter((el):el is HTMLElement=>el instanceof HTMLElement);
        const next=[...content.children].filter((el):el is HTMLElement=>el instanceof HTMLElement);
        const surfaceKey=(el:HTMLElement)=>JSON.stringify([el.dataset.previewScreen,el.dataset.previewInstance]);
        const existing=new Map(previous.map(el=>[surfaceKey(el),el]));
        const wanted=new Set(next.map(surfaceKey));
        for(const root of previous)if(!wanted.has(surfaceKey(root)))root.remove();
        for(const [index,fresh] of next.entries()){
          const root=existing.get(surfaceKey(fresh))??fresh;
          if(root!==fresh){
            root.style.cssText=fresh.style.cssText;
            root.inert=fresh.inert;
            for(const attribute of [...root.attributes])if(attribute.name!=='style'&&!fresh.hasAttribute(attribute.name))root.removeAttribute(attribute.name);
            for(const attribute of fresh.attributes)if(attribute.name!=='style'&&root.getAttribute(attribute.name)!==attribute.value)root.setAttribute(attribute.name,attribute.value);
            reconcileScreen(root,fresh);
          }
          const position=view.host.children[index]??null;
          if(position!==root)view.host.insertBefore(root,position);
        }
        view.host.dataset.previewSessionId=sessionController.confirmed!.sessionId;
        view.host.toggleAttribute('data-playground-inspect',!!playground?.view.inspecting);
        view.host.dataset.previewSessionVersion=String(drawingSessionVersion??0);
        if(playground){
          publishPlayground(playground,{inspectTargets:discoverStateTargets(models,presentations),runtimeTargets:discoverRuntimeTargets(models,presentations),slotVisualNodes:models[0]?.slotVisualNodes});
          paintPlaygroundSlot();
          if(playground.view.runtimeSelected)selectPlaygroundRuntimeTarget(playground.view.runtimeSelected);
        }
      } else view.host.replaceChildren(content);
      initializeScrollContainers(view.host);
      if(previewMode&&guidedSource){renderedGuidedScreen=shown?screens[0]??null:null;syncGuided();}
      view.feedback.patch({diagnostics:[...diagnostics],status:shown ? '' : 'Геометрию экрана не удалось рассчитать.'});
      if (previewMode) {
        onDesignChange();
      }
      else {
        design.model = shown ? models[0]??null : null;
        syncSelection();
      }
      if (focusedNode && !(focus instanceof HTMLElement && (focus.getAttribute('role')==='tab'||focus.hasAttribute('data-control-part')) && focus.isConnected)) {
        const focusRoot=focusedSurface&&view.host.contains(focusedSurface)?focusedSurface:view.host;
        const selector=`[data-visual-node="${CSS.escape(focusedNode)}"] > ${focusedSplitter ? '.visual-splitter' : focusedScrollHost ? '.visual-children[data-scroll-container]' : '.visual-surface'}`;
        const control=focus instanceof HTMLElement&&focus.isConnected&&focus.matches(selector)?focus:focusRoot.querySelector<HTMLElement>(selector);
        if (control && !control.closest('[inert]') && !(('disabled' in control)&&control.disabled)) {
          if (document.activeElement !== control) control.focus({ preventScroll: true });
          if (selection && selection[0] !== null && selection[1] !== null && inputControl(control) && control.selectionStart !== null) control.setSelectionRange(selection[0],selection[1],selection[2]??undefined);
        } else if (previewMode) document.getElementById('close-preview')?.focus({ preventScroll: true });
      }
      if(previewMode&&(pendingFocusRestore||pendingModalFocus)){
        suppressScenarioFocus=true;
        try{
          const restoreSurface=pendingFocusRestore?.parentId
            ? '.preview-screen[data-preview-instance="'+CSS.escape(pendingFocusRestore.parentId)+'"]:not([inert])'
            : '.preview-screen[data-preview-instance=""]:not([inert])';
          const source=pendingFocusRestore?view.host.querySelector<HTMLElement>(restoreSurface+' [data-visual-node="'+CSS.escape(pendingFocusRestore.nodeId)+'"]'):null;
          const restored=source?.matches('button,input,select,textarea,[tabindex]')?source:source?.querySelector<HTMLElement>('button:not(:disabled),input:not(:disabled),select:not(:disabled),textarea:not(:disabled),[tabindex="0"]');
          const first=view.host.querySelector<HTMLElement>('.preview-screen:not([inert]) button:not(:disabled),.preview-screen:not([inert]) input:not(:disabled),.preview-screen:not([inert]) select:not(:disabled),.preview-screen:not([inert]) textarea:not(:disabled),.preview-screen:not([inert]) [tabindex="0"]');
          const modalRoot=view.host.querySelector<HTMLElement>('.preview-screen[data-overlay-modal="true"]:not([inert])');
          (restored??(pendingModalFocus?first??modalRoot:null))?.focus({preventScroll:true});
        }finally{suppressScenarioFocus=false;pendingFocusRestore=null;pendingModalFocus=false;}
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
      if(previewMode&&guided){guided.blocked='Не удалось показать нужный экран. '+errorMessage(error);syncGuided();}
      if (error instanceof ApiError && error.status === 403) { closeInaccessibleDocument(403); return; }
      view.key = null;
      view.feedback.patch({ ...(!view.host.hasChildNodes() ? {diagnostics:[]} : {}),status:`Не удалось показать экран. ${errorMessage(error)}`,canRetry:true });
      if (previewMode) onDesignChange();
    } finally {
      if(previewLayoutRequest===signal){previewLayoutRequest=null;scheduleSplitPreview();}
    }
  }

  function clearPreviewDrafts() {
    clearSplitPreviewTimer();
    inputValues.clear();localPasswordValues.clear();draftEpochs.clear();pendingVisual.clear();headerStates.clear();controlPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear();activeScenarioHovers.clear();
  }

  let inspectionOpen=false,inspectionSurface=baseSurface,inspectionOffset=0,inspectionAbort:AbortController|null=null;
  function refreshBehaviorInspection(result:ConfirmedPreviewSession|null=sessionController.confirmed){
    inspectionAbort?.abort();inspectionAbort=null;
    if(!inspectionOpen||!result||!context||!isPreview)return;
    const surfaces=(playback?.surfaces??[]).filter(s=>s.contentSource==='Screen').map((s,i)=>({
      id:s.instanceId??baseSurface,name:i===0?'Base screen':'Overlay '+i
    }));
    if(!surfaces.some(s=>s.id===inspectionSurface)){inspectionSurface=baseSurface;inspectionOffset=0;}
    const abort=inspectionAbort=new AbortController();
    const version=result.version,requestedSurface=inspectionSurface;
    const query=new URLSearchParams({version:String(version),surfaceId:requestedSurface,offset:String(inspectionOffset),limit:'32'});
    chrome.patch({inspectionSurfaces:surfaces,inspectionSurface:requestedSurface,inspectionLoading:true,inspectionError:undefined});
    void request('/api/v1/documents/'+context.documentId+'/preview/sessions/'+result.sessionId+'/behavior?'+query,{},abort.signal).then(raw=>{
      if(abort.signal.aborted||!sessionController.isCurrent(result)||!inspectionOpen)return;
      const data=requiredRecord(raw);
      if(Number(data.version)!==version||text(data.surfaceId)!==requestedSurface)throw Error('Stale behavior inspection');
      const items=array(data.items,item=>{const row=requiredRecord(item),value=requiredRecord(row.value);return{
        nodeId:text(row.nodeId),name:text(row.name),property:text(row.property),
        value:value.value==null?'null':String(value.value)
      };});
      const lastActions=array(data.lastActions,raw=>{const action=requiredRecord(raw);return text(action.type)+(action.branch?' · '+text(action.branch):'');});
      chrome.patch({inspection:{version,surfaceId:requestedSurface,items,total:Number(data.total),offset:Number(data.offset),limit:Number(data.limit),lastActions},inspectionLoading:false});
    }).catch(error=>{if(!abort.signal.aborted&&sessionController.isCurrent(result)&&inspectionOpen)
      chrome.patch({inspectionLoading:false,inspectionError:errorMessage(error)});});
  }
  let collectionOpen=false,collectionRepeater:string|undefined,collectionItem:string|undefined,collectionOffset=0,collectionAbort:AbortController|null=null;
  function refreshCollectionInspection(result:ConfirmedPreviewSession|null=sessionController.confirmed){
    collectionAbort?.abort();collectionAbort=null;
    if(!collectionOpen||!inspectionOpen||!result||!context||!isPreview)return;
    const abort=collectionAbort=new AbortController();
    const query=new URLSearchParams({version:String(result.version),surfaceId:inspectionSurface,offset:String(collectionOffset),limit:'32'});
    if(collectionRepeater)query.set('repeaterId',collectionRepeater);
    if(collectionItem!==undefined)query.set('itemKey',collectionItem);
    chrome.patch({collectionLoading:true,collectionError:undefined});
    void request('/api/v1/documents/'+context.documentId+'/preview/sessions/'+result.sessionId+'/collections?'+query,{},abort.signal).then(raw=>{
      if(abort.signal.aborted||!sessionController.isCurrent(result)||!collectionOpen)return;
      const data=requiredRecord(raw) as unknown as Schema['PreviewCollectionInspection'];
      if(Number(data.version)!==result.version||data.surfaceId!==inspectionSurface)throw Error('Stale collection inspection');
      chrome.patch({collectionInspection:data,collectionRepeater,collectionItem,collectionLoading:false});
    }).catch(error=>{
      if(abort.signal.aborted||!sessionController.isCurrent(result)||!collectionOpen)return;
      chrome.patch({collectionLoading:false,collectionError:errorMessage(error),collectionInspection:undefined});
    });
  }
  function inspectCollections(open:boolean,repeater?:string,item?:string,offset=0){
    collectionOpen=open;collectionRepeater=repeater;collectionItem=item;collectionOffset=Math.max(0,offset);
    chrome.patch({collectionRepeater,collectionItem,collectionInspection:undefined});
    refreshCollectionInspection();
  }
  function changeCollection(repeater:string,event:'SetCollectionView'|'SelectCollectionItem'|'SelectAllCollectionItems',value:string|null){
    if(!isPreview||!collectionOpen||sessionController.pending)return;
    if(event==='SetCollectionView'){collectionItem=undefined;collectionOffset=0;}
    void executePreview(0,{nodeId:repeater,event,value,targetSurfaceId:inspectionSurface,hasValue:value!==null});
  }
  function inspectPreview(open:boolean,surface?:string,offset?:number){
    inspectionOpen=open;
    if(surface!==undefined&&surface!==inspectionSurface){inspectionSurface=surface;inspectionOffset=0;collectionRepeater=undefined;collectionItem=undefined;collectionOffset=0;}
    if(offset!==undefined)inspectionOffset=Math.max(0,offset);
    if(!open){inspectionAbort?.abort();inspectionAbort=null;collectionAbort?.abort();collectionAbort=null;chrome.patch({inspectionLoading:false,collectionLoading:false});return;}
    refreshBehaviorInspection();refreshCollectionInspection();
  }

  function applyPlayback(result:ConfirmedPreviewSession, interaction?:ControlInteraction, submittedEpoch?:number) {
    if(!isPreview||!context||!sessionController.isCurrent(result))return;
    const nextPlayback=playbackValue(result.preview.session,result.preview.overlaySurfaces);
    const submittedKey=interaction?interactionKey(interaction):undefined;
    const previousSelection=playback?.selection;
    const previousModal=playback?.surfaces.filter(s=>s.modal).at(-1)?.instanceId;
    const nextModal=nextPlayback.surfaces.filter(s=>s.modal).at(-1)?.instanceId;
    const removed=playback?.overlayInstances.filter(o=>!nextPlayback.overlayInstances.some(n=>n.id===o.id))??[];
    const focusedSurface=document.activeElement instanceof Element
      ? document.activeElement.closest<HTMLElement>('.preview-screen') : null;
    const focusWasInsideRemoved=!!focusedSurface&&removed.some(o=>o.id===focusedSurface.dataset.previewInstance);
    if(removed.length&&(previousModal!==nextModal||focusWasInsideRemoved))
      pendingFocusRestore=removed[0]?{nodeId:removed[0].triggerNodeId,parentId:removed[0].parentId}:null;
    if(previousModal!==nextModal&&nextModal)pendingModalFocus=true;
    if((previousSelection?.screenId??context.screen.id)!==nextPlayback.selection.screenId||
       (previousSelection?previousSelection.variantId:context.variantId)!==nextPlayback.selection.variantId||
       JSON.stringify(playback?.overlayInstances.map(o=>o.id)??playback?.overlays??[])!==JSON.stringify(nextPlayback.overlayInstances.length?nextPlayback.overlayInstances.map(o=>o.id):nextPlayback.overlays)){
      headerStates.clear();controlPartStates.clear();
    }
    for(const id of localPasswordValues.keys())if(nextPlayback.scopedValues[id]!==playback?.scopedValues[id])localPasswordValues.delete(id);
    if(interaction?.hasValue&&interaction.value!=null&&submittedKey&&nextPlayback.redactedValueIds.includes(interaction.nodeId)&&nextPlayback.scopedValues[submittedKey]==='•'.repeat(interaction.value.length))
      localPasswordValues.set(submittedKey,interaction.value);
    const ids=new Set([...Object.keys(playback?.scopedValues??{}),...Object.keys(nextPlayback.scopedValues)]);
    for(const id of ids){
      if(playback?.scopedValues[id]!==nextPlayback.scopedValues[id]&&(id!==submittedKey||draftEpochs.get(id)===submittedEpoch)){
        inputValues.delete(id);draftEpochs.delete(id);numericDrafts.delete(id);
      }
    }
    if(interaction&&submittedKey&&draftEpochs.get(submittedKey)===submittedEpoch){
      inputValues.delete(submittedKey);draftEpochs.delete(submittedKey);
      if(interaction.event==='Change'||interaction.event==='Submit')numericDrafts.delete(submittedKey);
    }
    for(const overlay of removed){
      for(const map of [inputValues,localPasswordValues,draftEpochs,numericDrafts,numericEditorStates,controlPartStates,headerStates])
        for(const id of map.keys())if(id.startsWith(overlay.id+'|')||id.startsWith('split:')&&id.includes(':'+overlay.id+':'))map.delete(id);
      for(const id of numericOwners)if(id.startsWith(overlay.id+'|'))numericOwners.delete(id);
    }
    playback=nextPlayback;
    if(playground)publishPlayground(playground,{journal:result.playgroundEvents??[],inspecting:result.playgroundInspecting===true,
      forcedStates:result.playgroundInspecting?result.partStates:[],inspectControl:result.playgroundInspectControl,inspectVariant:result.playgroundInspectVariant,
      controlContext:result.preview.playgroundContext as Schema['PlaygroundControlContext']|undefined,
      anchorId:typeof result.preview.playgroundAnchorId==='string'?result.preview.playgroundAnchorId:undefined,
      contextBindings:requiredRecord(result.preview.playgroundContextBindings??{}) as Record<string,string>,
      templateContract:result.preview.playgroundTemplateContract as Schema['ControlTemplateContract']|undefined,
      templateRole:typeof result.preview.playgroundTemplateRole==='string'?result.preview.playgroundTemplateRole:undefined,
      sizeFields:Array.isArray(result.preview.playgroundSizeFields)?result.preview.playgroundSizeFields as Schema['PlaygroundContextField'][]:[],
      diagnostics:Array.isArray(result.preview.playgroundDiagnostics)?result.preview.playgroundDiagnostics as Schema['StructureError'][]:[],
      ...(playground.view.datasetTotal===undefined&&!playground.view.datasetLoading?{datasets:Array.isArray(result.preview.playgroundDatasets)?result.preview.playgroundDatasets as Schema['PlaygroundDatasetChoice'][]:[]}: {})});
    reconcileVisualStates(result);
    const sessionState=requiredRecord(result.preview.session);
    const values=requiredRecord(sessionState.variableValues??{});
    const definitions=Array.isArray(sessionState.variableDefinitions)?sessionState.variableDefinitions:[];
    const initials=requiredRecord(sessionState.initialVariables??{});
    if(playground)publishPlayground(playground,{variables:definitions.map(v=>requiredRecord(v) as unknown as Schema['PrototypeVariable']),runtimeVariables:values as Record<string,Schema['PrototypeValue']>});
    const format=(value:unknown)=>{const v=requiredRecord(value??{});return v.boolean!=null?String(v.boolean):v.string!=null?JSON.stringify(v.string):v.number!=null?String(v.number):'null';};
    const names=new Map(definitions.map(raw=>{const v=requiredRecord(raw);return [text(v.id),text(v.name)];}));
    chrome.patch({canGoBack:playback.canGoBack,behavior:Object.entries(values).map(([id,value])=>({
      id,name:names.get(id)??id,initial:format(initials[id]),current:format(value),changed:format(initials[id])!==format(value)})),
      ...(interaction?{lastAction:interaction.event,behaviorError:undefined}: {})});
    if(inspectionOpen&&!sessionController.pending){refreshBehaviorInspection(result);refreshCollectionInspection(result);}
    renderActive();
  }

  function previewError(error:unknown) {
    if(!isPreview||aborted(error))return;
    if(guided){guided.blocked='Не удалось запустить или продолжить Preview. '+errorMessage(error);syncGuided();}
    if(error instanceof ApiError&&error.status===403){closeInaccessibleDocument(403);return;}
    chrome.patch({behaviorError:errorMessage(error)});
    preview.feedback.patch({status:`Не удалось выполнить взаимодействие Preview. ${errorMessage(error)}`});
  }

  function advancePreviewRevision(revision: number) {
    const transition = previewTransition = { revision };
    void sessionController.advanceRevision(transition.revision).then(result => {
      if (previewTransition !== transition) return;
      previewTransition = null;
      applyPlayback(result);
    }).catch(error => {
      if (previewTransition !== transition) return;
      if (error instanceof ApiError && error.status === 403) { closeInaccessibleDocument(403); return; }
      restartPreview();
    });
  }

  function restartPreview(resetNotice=true) {
    previewLifetime++;
    previewTransition = null;
    clearPreviewDrafts();
    playback = null;
    activePreviewNodes = [];
    chrome.patch({canGoBack:false});
    resetView(preview);
    startPreview(resetNotice);
  }

  function startPreview(resetNotice=false) {
    if(!context||!isPreview)return;
    if(playground){void flushPlayground(playground);return;}
    const size=sizePreview();
    requestedPresentationKey = presentationKey(activeTheme, size);
    const selection:Schema['PreviewSelection']={
      screenId:context.screen.id,variantId:context.variantId,datasetId:null,theme:activeTheme==='Dark'?1:0,
      viewport:{width:Math.max(1,size.width),height:Math.max(1,size.height)}
    };
    const lifetime=previewLifetime;
    void sessionController.open(context.documentId,context.revision,selection).then(result=>{
      if(lifetime!==previewLifetime)return;
      applyPlayback(result);
      if(resetNotice&&sessionController.isCurrent(result))preview.feedback.patch({status:'Preview сброшен: изменилась конфигурация исходного экрана.'});
    }).catch(error=>{if(lifetime===previewLifetime)previewError(error);});
    syncGuided();renderActive();
  }

  async function executePreview(operation:PreviewOperation,interaction?:ControlInteraction,draftKey=interaction?interactionKey(interaction):undefined,presentation?:Schema['PreviewPresentation'], guidedAutomatic=false) {
    const run=guided,step=run?.scenario.steps[run.index];
    if(run&&run.mode!=='try'&&step&&!guidedAutomatic&&interaction&&['Click','Change','Submit'].includes(interaction.event))return;
    const observes=!!(run&&step&&interaction&&renderedGuidedScreen===step.screenId&&matchesGuidedAction(step,interaction));
    if(playground?.view.inspecting&&(operation===0||operation===1))return;
    const submittedEpoch=draftKey?draftEpochs.get(draftKey):undefined;
    const lifetime=previewLifetime;
    try {
      const result=await sessionController.execute(operation,interaction?[interaction]:undefined,presentation);
      if(lifetime!==previewLifetime||!sessionController.isCurrent(result))return;
      chrome.patch({behaviorError:undefined});
      if(operation!==0&&operation!==4&&operation!==8){clearPreviewDrafts();initializeScrollContainers(preview.host,true);}
      if(draftKey&&draftKey!==(interaction?interactionKey(interaction):undefined)&&draftEpochs.get(draftKey)===submittedEpoch){inputValues.delete(draftKey);draftEpochs.delete(draftKey);}
      // Use the confirmed engine result, not a local click or timer, to advance the guide.
      applyPlayback(result,interaction?.event==='SetState'?undefined:interaction,submittedEpoch);
      if(observes&&run&&step)settleGuided(run,step,result,result.simulation?.simulationStatus==='Rejected'
        ?result.simulation.diagnostics[0]?.message??'Действие отклонено в Preview.'
        :!result.simulation||Number(result.simulation.completedEventCount)<1?'Preview не подтвердил действие.':undefined);
      else if(step&&guidedNeedsScreen(step)&&run===guided&&interaction&&playback?.selection.screenId!==step.screenId&&guided){
        guided.blocked='Открыт другой экран. Начните сценарий заново или продолжите без подсказок.';syncGuided();
      }
      if(result.simulation?.simulationStatus==='Rejected'){
        const diagnostic=result.simulation.diagnostics[0];
        // The confirmed snapshot (including any completed prefix) has already
        // been applied. Report the simulation outcome, not a render/HTTP failure.
        chrome.patch({behaviorError:diagnostic?.message??diagnostic?.code??'Действие Preview отклонено.'});
      }
    } catch(error) {
      if(lifetime!==previewLifetime||aborted(error))return;
      if(operation===4 && presentation && requestedPresentationKey === presentationKey(presentation.theme===1?'Dark':'Light', {width:Number(presentation.viewport.width),height:Number(presentation.viewport.height)}))
        requestedPresentationKey = null;
      if(draftKey&&draftKey!==(interaction?interactionKey(interaction):undefined)&&draftEpochs.get(draftKey)===submittedEpoch){inputValues.delete(draftKey);draftEpochs.delete(draftKey);}
      if(sessionController.confirmed)applyPlayback(sessionController.confirmed,interaction?.event==='SetState'?undefined:interaction,submittedEpoch);
      if(interaction&&interaction.event!=='SetState'&&draftEpochs.get(interactionKey(interaction))===submittedEpoch){
        const key=interactionKey(interaction);inputValues.delete(key);draftEpochs.delete(key);numericDrafts.delete(key);
      }
      preview.key=null;renderActive();previewError(error);
    }
  }

  function reconcileVisualStates(result:ConfirmedPreviewSession) {
    const confirmed=new Map(result.partStates.map(p=>[visualKey(p.nodeId,p.role??'ClickSurface',p.tabId,p.partKey,p.surfaceId),
      (p.state.includes('Hover')?1:0)|(p.state.includes('Pressed')?2:0)|(p.state.includes('Focused')?4:0)]));
    for(const {node,surface} of activePreviewOccurrences) {
      const part=node.numericPart,header=node.tabHeader,toggle=node.togglePart,editor=node.textInputPart,range=node.rangePart?.kind==='Slider'?node.rangePart:undefined,
        disclosure=node.disclosurePart;
      if(!part&&!header&&!toggle&&!editor&&!range&&!disclosure&&node.kind!=='Button')continue;
      const owner=part?.controlId??header?.controlId??toggle?.controlId??editor?.controlId??range?.controlId??disclosure?.controlId??node.id;
      const key=visualKey(owner,part?.role??editor?.role??disclosure?.role??(header?'Header':range?'SliderSurface':'ClickSurface'),header?.tabId,disclosure?.key,surface);
      if(pendingVisual.has(key))continue;
      const target=header?headerStates:controlPartStates;
      const id=scopedKey(part?.stateKey??toggle?.stateKey??editor?.stateKey??range?.stateKey??disclosure?.stateKey??node.id,surface);
      const flags=(confirmed.get(key)??0)|((target.get(id)??0)&32);
      if(flags)target.set(id,flags);else target.delete(id);
    }
  }

  function setVisualState(nodeId:string,role:string,flags:number,tabId?:string,partKey?:string,targetSurfaceId?:string|null) {
    if(playground?.view.inspecting)return;
    const value=[...(flags&1?['Hover']:[]),...(flags&2?['Pressed']:[]),...(flags&4?['Focused']:[])].join(', ')||'Default';
    const key=visualKey(nodeId,role,tabId,partKey,stateSurface(targetSurfaceId));
    const sequence=++draftEpoch;
    pendingVisual.set(key,sequence);
    void executePreview(0,{nodeId,role,tabId,partKey,targetSurfaceId:targetSurfaceId??baseSurface,event:'SetState',value,hasValue:true}).finally(()=>{
      if(pendingVisual.get(key)!==sequence)return;
      pendingVisual.delete(key);
      const confirmed=sessionController.confirmed;
      if(confirmed&&isPreview){reconcileVisualStates(confirmed);renderActive();}
    });
  }

  function trigger(nodeId:string,event:number,role?:string,value?:string|number|null,surfaceId?:string|null,partKey?:string) {
    if(playground?.view.inspecting)return;
    const name=({0:'Click',1:'Change',2:'ScenarioHover',3:'Leave',4:'Submit',5:'Focus',6:'ContextMenu',7:'KeyDown'} as Record<number,string>)[event];
    if(!name)return;
    const key=scopedKey(nodeId,stateSurface(surfaceId));
    const hasValue=(event===1||event===4||event===7)&&(value!==undefined||inputValues.has(key));
    const raw=value??inputValues.get(key);
    void executePreview(0,{nodeId,event:name,role,partKey,targetSurfaceId:surfaceId??emptyOverlayTarget,hasValue,...(hasValue?{value:raw==null?null:String(raw)}:{})});
  }

  async function openComponentPlayground(id:string,variantId:string|null=null,templateKind:string|null=null,sourceInstanceId?:string,sourceTemplate?:import('./chrome-contracts').PlaygroundTemplateSource) {
    if(isPreview)return;
    const source=getContext(),doc=source.documentId,revision=source.revision;
    if(!doc||revision===null)return;
    const attempt=++playgroundOpening;
    try {
      const path=sourceInstanceId?'instances/'+sourceInstanceId:id;
      const result=requiredRecord(await request(`/api/v1/documents/${doc}/components/${path}?revision=${revision}${!sourceInstanceId&&variantId?'&variantId='+variantId:''}`,{}));
      const latest=getContext();
      if(attempt!==playgroundOpening||isPreview||latest.documentId!==doc||latest.revision!==revision||latest.navigationEpoch!==source.navigationEpoch)return;
      const definition=requiredRecord(result.component) as unknown as Schema['ComponentDefinition'];
      if(definition.id!==id||result.revision!==revision)throw new Error('Некорректный ответ компонента.');
      const sourceInstance=sourceInstanceId?requiredRecord(result.instance) as unknown as Schema['ComponentInstance']:undefined;
      if(sourceInstance&&(sourceInstance.nodeId!==sourceInstanceId||sourceInstance.definitionId!==id))throw new Error('Некорректный экземпляр.');
      const initial:ComponentSettings={definitionId:id,variantId:sourceInstance?sourceInstance.variantId:variantId,theme:activeTheme==='Dark'?1:0,viewport:{width:640,height:480},overrides:{},ignoreSourceOverrides:false,
        ...(sourceInstance?{sourceInstanceId,useSourceVariant:false}:{}),
        ...(sourceTemplate?{sourceControlId:sourceTemplate.nodeId,sourceTabId:sourceTemplate.tabId??null,templateRole:sourceTemplate.role,useSourceVariant:false}:{})};
      const current:Experiment={view:{definition,configuration:initial,sourceInstance,sourceTemplate,templateKind:sourceInstance?null:templateKind??definition.controlTemplate?.controlKind??null,
        revision,editorTheme:activeTheme,busy:true,sourceChanged:false,effective:requiredRecord(result.effectiveParameters??{}) as Schema['ComponentResponse']['effectiveParameters']},
        initial,confirmed:null,session:sessionController,side:'A',designContext:context,designKey:contextKey,focus:document.activeElement instanceof HTMLElement?document.activeElement:null,serial:0,running:false,queued:false,restoreQueued:false};
      if(!context||context.documentId!==doc||context.revision!==revision||context.navigationEpoch!==source.navigationEpoch){
        clearResourceReads();
        context={...source,documentId:doc,revision,screen:source.screen??{id,dimensions:{width:640,height:480}},sourceNodes:source.sourceNodes??[]};
        controller?.abort();controller=new AbortController();
      }
      playground=current;screenModels.clear();
      publishPlayground(current);
      showMode(true);
      startPreview();
      if(definition.slots.length)void loadPlaygroundChoices('components');
      void loadPlaygroundChoices('datasets');
      void readResources().then(resources=>publishPlayground(current,{resources:{...resources,theme:activeTheme}}),
        error=>publishPlayground(current,{error:errorMessage(error)}));
      document.getElementById('close-preview')?.focus();
    }catch(error){if(attempt===playgroundOpening&&!aborted(error))design.feedback.patch({status:'Не удалось открыть Playground. '+errorMessage(error),canRetry:false});}
  }

  async function loadPlaygroundFixture(datasetId:string):Promise<string>{
    const p=playground;
    if(!p||p.view.configuration.datasetId!==datasetId)throw new Error('Dataset не выбран.');
    const data=await readPath('datasets/'+encodeURIComponent(datasetId)+'/fixture',{},documentSignal());
    if(playground!==p||p.view.configuration.datasetId!==datasetId)throw new DOMException('Cancelled','AbortError');
    if(data.datasetId!==datasetId)throw new Error('Получен другой Dataset.');
    return text(data.fixtureJson);
  }

  async function loadPlaygroundChoices(kind:'components'|'datasets'){
    const p=playground;if(!p||!context)return;
    const source=context,component=kind==='components';
    if(component?p.view.slotComponentsLoading:p.view.datasetLoading)return;
    const old=component?p.view.slotComponents??[]:p.view.datasetTotal===undefined?[]:p.view.datasets??[];
    const total=component?p.view.slotComponentsTotal:p.view.datasetTotal;
    if(total!==undefined&&old.length>=total)return;
    const current=()=>context===source&&(playground===p||otherExperiment===p);
    const patch=(value:Partial<PlaygroundChromeState>)=>{
      if(!current())return;
      // Choices are revision-pinned metadata shared by both experiments.
      for(const experiment of [playground,otherExperiment])if(experiment){
        if(experiment===playground)publishPlayground(experiment,value);
        else experiment.view={...experiment.view,...value};
      }
    };
    patch(component?{slotComponentsLoading:true,slotComponentsError:undefined}:{datasetLoading:true,datasetError:undefined});
    try{
      const data=await readPath(kind,{offset:old.length,limit:100},documentSignal());
      const total=Number(data.total);
      if(!Array.isArray(data.items)||Number(data.offset)!==old.length||!Number.isSafeInteger(total)||
        total<old.length+data.items.length||!data.items.length&&old.length<total)
        throw new Error('Сервер вернул неполный список.');
      const rows=data.items.map(requiredRecord);
      const ids=new Set(old.map(d=>d.id));
      for(const row of rows){const id=text(row.id);if(ids.has(id))throw new Error('Повторяющийся идентификатор.');ids.add(id);}
      if(component)patch({slotComponents:[...p.view.slotComponents??[],...rows as unknown as Schema['ComponentDefinition'][]],slotComponentsTotal:total});
      else patch({datasets:[...(p.view.datasetTotal===undefined?[]:p.view.datasets??[]),...rows.map(row=>({id:text(row.id),name:text(row.name)}))],datasetTotal:total});
    }catch(error){
      if(!aborted(error))patch(component?{slotComponentsError:errorMessage(error)}:{datasetError:errorMessage(error)});
    }finally{
      patch(component?{slotComponentsLoading:false}:{datasetLoading:false});
    }
  }

  async function refreshPlaygroundSource() {
    const p=playground,latest=getContext();
    if(!p||p.view.busy||!p.view.sourceChanged||!latest.documentId||latest.revision===null||
        latest.documentId!==context?.documentId||latest.navigationEpoch!==context.navigationEpoch)return;
    const doc=latest.documentId,revision=latest.revision,epoch=latest.navigationEpoch;
    const current=()=>playground===p&&getContext().documentId===doc&&getContext().revision===revision&&getContext().navigationEpoch===epoch;
    publishPlayground(p,{busy:true,error:undefined});
    try{
      const id=p.initial.definitionId,instance=p.initial.sourceInstanceId??undefined;
      const result=requiredRecord(await request(`/api/v1/documents/${doc}/components/${instance?'instances/'+instance:id}?revision=${revision}`,{}));
      const definition=requiredRecord(result.component) as unknown as Schema['ComponentDefinition'];
      if(result.revision!==revision||definition.id!==id)throw new Error('Исходное определение больше не соответствует эксперименту.');
      let variant=p.initial.variantId,sourceTemplate=p.view.sourceTemplate;
      if(instance){
        const source=requiredRecord(result.instance) as unknown as Schema['ComponentInstance'];
        if(source.nodeId!==instance||source.definitionId!==id)throw new Error('Исходный экземпляр больше недоступен.');
        variant=source.variantId;
      }else if(sourceTemplate){
        const data=requiredRecord(await request(`/api/v1/documents/${doc}/nodes/${sourceTemplate.nodeId}?revision=${revision}&fields=kind,controlTemplate,tabControl`,{}));
        const node=(data.items as Schema['StructureItem'][]|undefined)?.[0];
        if(data.revision!==revision||node?.id!==sourceTemplate.nodeId)throw new Error('Исходный контрол больше недоступен.');
        const item=node.tabControl?.tabs.find(t=>t.contentNodeId===sourceTemplate?.tabId);
        const use=sourceTemplate.role==='Full'?node.controlTemplate?.full:node.controlTemplate?.partTemplates[sourceTemplate.role];
        const assignment=sourceTemplate.role==='Header'?node.tabControl?.headerTemplate:sourceTemplate.role==='IndividualHeader'?item?.headerTemplate:use?.assignment;
        if(!assignment||assignment.definitionId!==id)throw new Error('Исходное назначение шаблона изменилось или удалено.');
        sourceTemplate={...sourceTemplate,assignment,overrides:sourceTemplate.role==='Header'?undefined:sourceTemplate.role==='IndividualHeader'?item?.headerParameters??undefined:use?.parameterOverrides};
        variant=assignment.stateVariants.find(v=>v.state===0)?.variantId??null;
      }
      if(variant&&!definition.variants.some(v=>v.id===variant))throw new Error('Исходный вариант удалён. Откройте доступный вариант из библиотеки.');
      if(!current())return;
      // The confirmed refresh replaces both experiments, not just the active side.
      closePreview();
      await openComponentPlayground(id,variant,definition.controlTemplate?.controlKind??p.view.templateKind,instance,sourceTemplate);
    }catch(error){
      if(current()&&!aborted(error))publishPlayground(p,{error:'Не удалось обновить источник. '+errorMessage(error)});
    }finally{
      if(playground===p)publishPlayground(p,{busy:false});
    }
  }

  function structuralSettings(value:ComponentSettings){
    return JSON.stringify([value.definitionId,value.variantId,value.templateRole??null,value.datasetId??null,value.sourceInstanceId??null,value.sourceControlId??null,value.sourceTabId??null,value.ignoreSourceOverrides??false,value.useSourceVariant??false,value.overrides??{},value.slots??null,value.controlContext??null,value.tabs??null,value.datasetFixtureJson??null,value.initialVariables??null,value.rootSize??null]);
  }

  async function refreshPlaygroundParameters(p:Experiment,settings:ComponentSettings,serial:number) {
    try {
      const result=await readPath('components/'+settings.definitionId,settings.variantId?{variantId:settings.variantId}:{},documentSignal());
      if(playground===p&&p.serial===serial)publishPlayground(p,{effective:requiredRecord(result.effectiveParameters??{}) as Schema['ComponentResponse']['effectiveParameters']});
    }catch(error){if(playground===p&&p.serial===serial&&!aborted(error))publishPlayground(p,{error:errorMessage(error)});}
  }

  async function flushPlayground(p:Experiment,restore=false,retry=false) {
    if(playground!==p||!context)return;
    if(p.running){p.queued=true;p.restoreQueued=restore;return;}
    p.running=true;
    const settings=restore?p.initial:p.view.configuration,serial=++p.serial;
    publishPlayground(p,{busy:true,error:undefined});
    try{
      const changed=!p.confirmed||structuralSettings(p.confirmed)!==structuralSettings(settings)||restore;
      const opening=!sessionController.hasSession;
      let result:Awaited<ReturnType<PreviewSessionController['openComponent']>>;
      try{
        result=opening
          ? await sessionController.openComponent(context.documentId,context.revision,settings)
          : restore?await sessionController.restoreComponent()
          : changed?await sessionController.configureComponent(settings)
          : await sessionController.execute(4,undefined,{theme:settings.theme,viewport:settings.viewport});
      }catch(error){
        // Reconcile ambiguous responses on the same session. Only explicit Retry
        // after a definite expiry may start another session, and its restore
        // baseline must still be the original experiment configuration.
        if(!retry||!(error instanceof ApiError)||error.code!=='PREVIEW_SESSION_NOT_FOUND'||playground!==p||!context)throw error;
        result=await sessionController.openComponent(context.documentId,context.revision,p.initial);
        if(playground!==p)return;
        p.confirmed=p.initial;
        if(JSON.stringify(settings)!==JSON.stringify(p.initial))result=await sessionController.configureComponent(settings);
        clearPreviewDrafts();
        initializeScrollContainers(preview.host,true);
      }
      if(playground!==p)return;
      if(opening&&!p.confirmed)p.initial=settings;
      p.confirmed=settings;
      if(p.serial!==serial)return;
      if(changed){clearPreviewDrafts();initializeScrollContainers(preview.host,true);}
      selectTheme(settings.theme===1?'Dark':'Light');
      if(p.view.resources)publishPlayground(p,{resources:{...p.view.resources,theme:activeTheme}});
      publishPlayground(p,{configuration:settings,busy:false,error:undefined});
      applyPlayback(result);
      void refreshPlaygroundParameters(p,settings,serial);
    }catch(error){
      if(playground!==p||p.serial!==serial||aborted(error))return;
      // A definitive configuration rejection leaves the previous confirmed
      // experiment intact. Do not label its runtime with an unapplied draft.
      const rejected=error instanceof ApiError&&(error.status===400||error.status===413);
      publishPlayground(p,{busy:false,error:errorMessage(error),...(rejected&&p.confirmed?{configuration:p.confirmed}:{})});
      if(sessionController.confirmed){applyPlayback(sessionController.confirmed);renderActive();}
    }finally{
      p.running=false;
      if(playground===p&&p.queued){const queuedRestore=p.restoreQueued;p.queued=false;p.restoreQueued=false;void flushPlayground(p,queuedRestore);}
    }
  }

  // Both configurations own a real versioned session. Only the active one
  // accepts input; the other is rendered from its confirmed session layout.
  // Never clone DOM/input values (especially password fields) between sides.
  async function renderComparison(){
    const other=otherExperiment,host=document.getElementById('playground-compare-viewport');
    comparisonRead?.abort();comparisonRead=null;
    if(!other||!host||!context){host?.replaceChildren();return;}
    const snapshot=other.session.confirmed;
    if(!snapshot)return;
    const abort=comparisonRead=new AbortController(),signal=abort.signal;
    const current=()=>!signal.aborted&&otherExperiment===other&&other.session.isCurrent(snapshot)&&!!playground;
    try{
      const pb=playbackValue(snapshot.preview.session,snapshot.preview.overlaySurfaces);
      const settings=other.confirmed??other.view.configuration;
      const theme:Theme=settings.theme===1?'Dark':'Light';
      const size=settings.viewport;
      host.style.width=Number(size.width)+'px';host.style.height=Number(size.height)+'px';
      applyEnvironment(host,other);
      const content=document.createDocumentFragment();
      const surfaces=pb.surfaces;
      for(const surface of surfaces){
        const model=await readScreen(surface.screenId,{
          previewWidth:surface.bounds.width,previewHeight:surface.bounds.height,theme,
          previewSessionId:snapshot.sessionId,previewSessionVersion:snapshot.version,
          ...(surface.instanceId?{previewSurfaceId:surface.instanceId}:{})
        },theme,signal);
        if(!current())return;
        const scope=(id:string)=>scopedKey(id,surface.contentSource==='ControlTemplatePart'?
          pb.overlayInstances.find(o=>o.id===surface.instanceId)?.parentId??baseSurface:surface.instanceId);
        const drawing=renderScreen(model,{preview:true,staticPresentation:true,report:()=>{},
          getDemo:(id,fallback)=>Object.hasOwn(pb.scopedValues,scope(id))?pb.scopedValues[scope(id)]??null:fallback,
          getEditorDemo:(id,fallback,password)=>password?fallback:String(pb.scopedValues[scope(id)]??fallback)});
        content.append(previewSurface(model,drawing.root,false,surface));
      }
      if(!current())return;
      host.replaceChildren(content);
      host.dataset.previewSessionId=snapshot.sessionId;
      host.dataset.previewSessionVersion=String(snapshot.version);
      initializeScrollContainers(host);
      for(const img of host.querySelectorAll<HTMLImageElement>('img[data-asset-id]')){
        const id=img.dataset.assetId;if(!id)continue;
        void readAsset(id).then(url=>{if(current()&&img.isConnected)img.src=url;}).catch(()=>{});
      }
      comparisonError=undefined;
      if(playground)publishPlayground(playground);
    }catch(error){
      if(!current()||aborted(error))return;
      if(error instanceof ApiError&&error.status===403){closeInaccessibleDocument(403);return;}
      comparisonError=errorMessage(error);
      if(playground)publishPlayground(playground);
    }
  }

  async function duplicatePlayground(){
    const p=playground;if(!p||otherExperiment||comparisonPending||p.view.busy||sessionController.pending||!p.confirmed||!context)return;
    const settings=structuredClone(p.confirmed);
    const second:Experiment={...p,side:'B',session:new PreviewSessionController(request),initial:settings,confirmed:null,
      view:{...p.view,configuration:settings,journal:[],busy:true,error:undefined},serial:0,running:false,queued:false,restoreQueued:false};
    otherExperiment=second;comparisonPending=true;comparisonError=undefined;publishPlayground(p);
    try{
      await second.session.openComponent(context.documentId,context.revision,settings);
      if(otherExperiment!==second||!playground){second.session.close();return;}
      second.confirmed=settings;second.view={...second.view,busy:false};
      comparisonPending=false;publishPlayground(playground);void renderComparison();
      requestAnimationFrame(()=>{if(playground===p){applyEnvironment(viewport,p);void renderComparison();}});
    }catch(error){
      second.session.close();
      if(otherExperiment!==second)return;
      otherExperiment=null;comparisonPending=false;
      if(playground)publishPlayground(playground,{error:errorMessage(error)});
    }
  }

  function activateComparison(){
    const p=playground,next=otherExperiment;
    if(!p||!next||comparisonPending||p.view.busy||sessionController.pending||!next.session.confirmed)return;
    clearTimeout(playgroundTimer);comparisonRead?.abort();comparisonRead=null;
    previewLifetime++;cancelView(preview);clearPreviewDrafts();
    inspectionAbort?.abort();collectionAbort?.abort();
    pendingFocusRestore=null;pendingModalFocus=false;
    viewport.replaceChildren();activePreviewNodes=[];activePreviewOccurrences=[];activeScenarioEvents.clear();
    playback=null;
    otherExperiment=p;playground=next;sessionController=next.session;
    selectTheme(next.view.configuration.theme===1?'Dark':'Light');
    inspectionSurface=baseSurface;inspectionOffset=0;collectionRepeater=undefined;collectionItem=undefined;collectionOffset=0;
    chrome.patch({inspection:undefined,collectionInspection:undefined,lastAction:undefined,behaviorError:undefined});
    publishPlayground(next);applyPlayback(next.session.confirmed!);void renderComparison();
  }

  function closeComparison(){
    comparisonRead?.abort();comparisonRead=null;comparisonPending=false;comparisonError=undefined;
    otherExperiment?.session.close();otherExperiment=null;
    const host=document.getElementById('playground-compare-viewport');
    if(host){host.replaceChildren();delete host.dataset.previewSessionId;delete host.dataset.previewSessionVersion;}
    if(playground){playground.side='A';publishPlayground(playground);requestAnimationFrame(()=>{if(playground)applyEnvironment(viewport,playground);});}
  }

  function changePlaygroundEnvironment(patch:{zoom?:number|'Fit';background?:string}){
    if(!playground)return;
    publishPlayground(playground,patch);applyEnvironment(viewport,playground);
  }

  function configurePlayground(patch:Partial<ComponentSettings>) {
    const p=playground;if(!p)return;
    p.serial++;clearTimeout(playgroundTimer);
    publishPlayground(p,{configuration:{...p.view.configuration,...patch},busy:true,error:undefined});
    playgroundTimer=setTimeout(()=>void flushPlayground(p),180);
  }

  function discoverRuntimeTargets(models:DrawingModel[],presentations:SurfacePresentation[]){
    const targets:import('./chrome-contracts').PlaygroundRuntimeTarget[]=[];
    for(const [index,model] of models.entries()){
      const presentation=presentations[index];
      const visualSurfaceId=presentation?.instanceId??baseSurface;
      const surfaceId=stateSurface(presentation?.instanceId);
      for(const node of model.orderedNodes){
        const bounds=model.boxes.get(node.id)?.bounds;if(!bounds)continue;
        const part=node.numericPart??node.textInputPart??node.disclosurePart??node.disclosureVisualPart;
        const owner=part?.controlId??node.tabHeader?.controlId??node.togglePart?.controlId??node.rangePart?.controlId;
        if(node.templateVisual&&!owner)continue;
        const role=part?.role??(node.tabHeader?'Header':node.togglePart?'ClickSurface':node.rangePart?.kind==='Slider'?'SliderSurface':node.kind==='Button'&&!node.templateVisual?'ClickSurface':undefined);
        targets.push({id:JSON.stringify([visualSurfaceId,node.id]),label:(node.name||node.kind)+(role?' · '+role:''),
          visualNodeId:node.id,occurrenceId:owner??node.id,surfaceId,visualSurfaceId,role,bounds,
          tabId:node.tabHeader?.tabId,partKey:node.disclosurePart?.key??undefined});
      }
    }
    return targets;
  }

  function paintPlaygroundSlot(){
    const p=playground;
    const ids=new Set(p?.view.slotHighlight?p.view.slotVisualNodes?.[p.view.slotHighlight]??[]:[]);
    for(const element of preview.host.querySelectorAll<HTMLElement>('[data-visual-node]')){
      const surface=element.closest<HTMLElement>('.preview-screen')?.dataset.previewInstance||baseSurface;
      element.classList.toggle('playground-slot-highlight',surface===baseSurface&&ids.has(element.dataset.visualNode??''));
    }
  }

  function selectPlaygroundSlot(id:string){
    const p=playground;if(!p)return;
    publishPlayground(p,{slotHighlight:p.view.slotHighlight===id?undefined:id});
    paintPlaygroundSlot();
  }

  function selectPlaygroundRuntimeTarget(id:string){
    runtimeInspectionAbort?.abort();runtimeInspectionAbort=null;
    const p=playground;
    for(const el of preview.host.querySelectorAll('.playground-inspection-highlight'))el.classList.remove('playground-inspection-highlight');
    if(!p)return;
    const target=p.view.runtimeTargets?.find(t=>t.id===id);
    const result=sessionController.confirmed;
    if(!target||!result||!context){
      publishPlayground(p,{runtimeSelected:undefined,runtimeInspection:undefined,runtimeInspectionError:id?'Вхождение больше недоступно.':undefined,runtimeInspectionLoading:false});return;
    }
    for(const el of preview.host.querySelectorAll<HTMLElement>('[data-visual-node="'+CSS.escape(target.visualNodeId)+'"]')){
      const surface=el.closest<HTMLElement>('.preview-screen')?.dataset.previewInstance||baseSurface;
      if(surface===target.visualSurfaceId)el.classList.add('playground-inspection-highlight');
    }
    const abort=runtimeInspectionAbort=new AbortController();
    const query=new URLSearchParams({version:String(result.version),surfaceId:target.surfaceId,occurrenceId:target.occurrenceId,
      ...(target.role?{role:target.role}:{}),...(target.tabId?{tabId:target.tabId}:{}),...(target.partKey?{partKey:target.partKey}:{})});
    publishPlayground(p,{runtimeSelected:id,runtimeInspection:undefined,runtimeInspectionError:undefined,runtimeInspectionLoading:true});
    void request('/api/v1/documents/'+context.documentId+'/preview/sessions/'+result.sessionId+'/behavior?'+query,{},abort.signal).then(raw=>{
      if(abort.signal.aborted||playground!==p||!sessionController.isCurrent(result))return;
      const data=requiredRecord(raw);
      if(Number(data.version)!==result.version||text(data.surfaceId)!==target.surfaceId)throw Error('Stale runtime inspection');
      publishPlayground(p,{runtimeInspection:requiredRecord(data.effectiveNode),runtimeInspectionLoading:false});
    }).catch(error=>{if(!abort.signal.aborted&&playground===p&&sessionController.isCurrent(result))
      publishPlayground(p,{runtimeInspectionLoading:false,runtimeInspectionError:errorMessage(error)});});
  }

  function discoverStateTargets(models:DrawingModel[],presentations:SurfacePresentation[]){
    const targets:import('./chrome-contracts').PlaygroundStateTarget[]=[];
    const seen=new Set<string>();
    for(const [index,model] of models.entries()){
      const presentation=presentations[index];
      if(presentation&&!presentation.interactive)continue;
      for(const node of model.orderedNodes){
        if(!model.boxes.has(node.id))continue;
        const part=node.numericPart,header=node.tabHeader,toggle=node.togglePart,editor=node.textInputPart,
          range=node.rangePart?.kind==='Slider'?node.rangePart:undefined,disclosure=node.disclosurePart;
        if(!part&&!header&&!toggle&&!editor&&!range&&!disclosure&&(node.kind!=='Button'||node.templateVisual))continue;
        const nodeId=part?.controlId??header?.controlId??toggle?.controlId??editor?.controlId??range?.controlId??disclosure?.controlId??node.id;
        const role=part?.role??editor?.role??disclosure?.role??(header?'Header':range?'SliderSurface':'ClickSurface');
        const address:Schema['ControlPartStateOverride']={nodeId,role,state:'Default',tabId:header?.tabId??null,
          partKey:disclosure?.key??null,surfaceId:stateSurface(presentation?.instanceId)};
        const id=JSON.stringify(address);
        if(seen.has(id))continue;seen.add(id);
        const derived=['Disabled'];
        if(toggle)derived.push('Checked','Unchecked',...(toggle.kind==='Checkbox'?['Indeterminate']:[]));
        if(header)derived.push('Selected','Unselected');
        if(disclosure&&!disclosure.key)derived.push('Open','Closed');
        if(disclosure?.key)derived.length=0;
        targets.push({id,address,visualNodeId:node.id,label:(node.name||node.kind)+' · '+role+(header?' · '+header.title:disclosure?.label?' · '+disclosure.label:''),flags:['Hover','Pressed','Focused'],derived});
      }
    }
    return targets;
  }

  async function setPlaygroundVariable(id:string,value:Schema['PrototypeValue'],item?:Schema['PreviewCollectionAddress'],surface?:string){
    const p=playground;if(!p||p.view.busy||p.view.inspecting||sessionController.pending)return;
    const lifetime=previewLifetime;
    publishPlayground(p,{busy:true,error:undefined});
    try{
      const result=await p.session.setPlaygroundVariable(id,value,item,surface);
      if(playground!==p||lifetime!==previewLifetime)return;
      publishPlayground(p,{busy:false});applyPlayback(result);
    }catch(error){if(playground===p&&!aborted(error))publishPlayground(p,{busy:false,error:errorMessage(error)});}
  }

  async function setPlaygroundInspectState(states:Schema['ControlPartStateOverride'][]|null,control?:Schema['ControlPartStateOverride']|null,variant?:string|null){
    const p=playground;if(!p||p.view.busy||sessionController.pending)return;
    const lifetime=previewLifetime;
    publishPlayground(p,{busy:true,error:undefined});
    try{
      const result=await p.session.inspectState(states,control,variant);
      if(playground!==p||lifetime!==previewLifetime)return;
      clearPreviewDrafts();preview.key=null;
      publishPlayground(p,{busy:false});applyPlayback(result);
      const variantId=result.playgroundInspectVariant==='Base'?null:result.playgroundInspectVariant??p.view.configuration.variantId;
      void refreshPlaygroundParameters(p,{...p.view.configuration,variantId},++p.serial);
    }catch(error){if(playground===p&&!aborted(error))publishPlayground(p,{busy:false,error:errorMessage(error)});}
  }

  function clearPlaygroundJournal(){
    if(playground&&!playground.view.busy)void executePreview(8);
  }

  function restorePlayground() {
    const p=playground;if(!p)return;
    clearTimeout(playgroundTimer);
    publishPlayground(p,{configuration:p.initial,busy:true,error:undefined});
    void flushPlayground(p,true);
  }

  function retryPlayground() {
    const p=playground;if(p){clearTimeout(playgroundTimer);void flushPlayground(p,false,true);}
    else { updatePresentation(); renderActive(); }
  }

  function openGuidedPreview(scenario:GuidedScenario,mode:GuidedMode,screen:Screen,settings:GuidedPresentation){
    const current=getContext();
    if(isPreview||!current.documentId||current.revision===null||current.authoringRoot||screen.id!==scenario.startScreenId)return false;
    const cancel=new AbortController(), documentId=current.documentId, revision=current.revision;
    const nodes=readScreenSourceNodes(request,documentId,screen.id,revision,cancel.signal);
    void nodes.catch(()=>{}); // The layout read reports the same failure when it needs these nodes.
    guidedSource={context,key:contextKey,cancel,focus:document.activeElement instanceof HTMLElement?document.activeElement:null};
    context={...current,documentId,revision,screen,sourceNodes:{nodes,signal:cancel.signal},variantId:null};
    if(!controller||controller.signal.aborted)controller=new AbortController();
    guided={scenario,mode,index:0,busy:false,settings:{speed:validGuidedSpeed(settings.speed)?settings.speed:1,highlights:settings.highlights,pauseMs:readGuidedPause(settings.pauseMs)}};lastGuidedView='';renderedGuidedScreen=null;
    chrome.patch({canGoBack:false});
    cancelView(design);
    showMode(true);startPreview();
    document.getElementById('close-preview')?.focus();
    return true;
  }
  function openPreview() {
    if(!context||isPreview)return;
    if(design.feedback.getSnapshot().status==='Загрузка экрана…')cancelView(design);
    chrome.patch({canGoBack:false});
    showMode(true);
    startPreview();
    document.getElementById('close-preview')?.focus();
  }
  function closePreview() {
    runtimeInspectionAbort?.abort();runtimeInspectionAbort=null;
    inspectPreview(false);(document.getElementById('preview-state-inspector') as HTMLDetailsElement|null)?.removeAttribute('open');
    inspectCollections(false);(document.getElementById('preview-collection-inspector') as HTMLDetailsElement|null)?.removeAttribute('open');chrome.patch({inspection:undefined,behavior:[],lastAction:undefined,behaviorError:undefined,collectionError:undefined});
    const wasPlayground=playground!==null, guideFocus=guidedSource?.focus;
    showMode(false);
    if(wasPlayground)refresh();
    renderActive();
    if(guideFocus?.isConnected)requestAnimationFrame(()=>{if(!isPreview&&guideFocus.isConnected)guideFocus.focus();});
    else if(!wasPlayground)document.getElementById('open-preview')?.focus();
  }
  function changeTheme(theme:Theme) {
    if(playground){configurePlayground({theme:theme==='Dark'?1:0});return;}
    if(activeTheme===theme)return;
    selectTheme(theme);
    cancelView(design);
    design.model=null;
    onDesignChange();
    if(isPreview){updatePresentation();renderActive();}
    else renderActive();
  }
  function resetPreview() {
    if(guided)return;
    if(isPreview)void executePreview(2);
  }
  function goBack() {
    if(isPreview)void executePreview(1);
  }
  function presentationKey(theme: Theme, size: PreviewSize) {
    return JSON.stringify([theme, size.width, size.height]);
  }
  function changePreviewMode(mode: PreviewPresentationMode) {
    if(!isPreview || playground || guided || presentationMode===mode)return;
    presentationMode=mode;
    chrome.patch({presentationMode:mode});
    clearTimeout(responsiveTimer); responsiveTimer = undefined;
    presentationHost.scrollTo(0, 0);
    updatePresentation();
  }
  // Coalesce pointer moves while an existing command or layout transition is
  // pending. Always submit the newest requested width, never a queue of drag samples.
  function scheduleResponsivePresentation() {
    if(responsiveTimer !== undefined)return;
    responsiveTimer = setTimeout(()=>{
      responsiveTimer = undefined;
      if(!isPreview || playground || guided || presentationMode !== 'responsive')return;
      if(sessionController.pending || previewTransition){scheduleResponsivePresentation();return;}
      updatePresentation();
    }, 100);
  }
  function changeResponsiveWidth(width: ResponsiveWidth) {
    if(!isPreview || playground || guided || presentationMode !== 'responsive')return;
    if(width !== 'auto' && !Number.isFinite(width))return;
    const next = width === 'auto' ? width : clampResponsiveWidth(width);
    if(responsiveWidth === next)return;
    responsiveWidth = next;
    chrome.patch({responsiveWidth: next});
    sizePreview();
    scheduleResponsivePresentation();
  }
  function updatePresentation() {
    if(!isPreview||!context||playground)return;
    const size=sizePreview();
    const key=presentationKey(activeTheme,size);
    if(requestedPresentationKey===key || !sessionController.hasSession && !sessionController.pending)return;
    requestedPresentationKey=key;
    void executePreview(4,undefined,undefined,{theme:activeTheme==='Dark'?1:0,
      viewport:size});
  }

  const emptyOverlayTarget='00000000-0000-0000-0000-000000000000';
  function overlayKeydown(event:KeyboardEvent){
    if(!isPreview||playground?.view.inspecting||!playback?.overlayInstances.length)return;
    const hasInteractiveConfiguredOverlay=playback.overlayInstances.some(o=>o.configuration!==null&&o.configuration.interactive!==false);
    if(!hasInteractiveConfiguredOverlay)return;
    if(event.key==='Escape'){
      // Calendar navigation sends Escape to its own picker, not to the configured-overlay stack.
      if(event.target instanceof Element && event.target.closest('.preview-screen[data-content-source="ControlTemplatePart"] :is([data-control-role="PreviousMonth"],[data-control-role="NextMonth"])'))return;
      event.preventDefault();event.stopPropagation();
      void executePreview(0,{nodeId:emptyOverlayTarget,event:'Escape',hasValue:false});
      return;
    }
    if(event.key==='Tab'&&playback.surfaces.some(s=>s.modal)){
      const focusable=[...viewport.querySelectorAll<HTMLElement>('.preview-screen:not([inert]) button,.preview-screen:not([inert]) input,.preview-screen:not([inert]) select,.preview-screen:not([inert]) textarea,.preview-screen:not([inert]) [tabindex],.preview-screen:not([inert]) a[href]')]
        .filter(el=>el.tabIndex>=0&&!el.matches(':disabled')&&!el.closest('[inert]')&&el.getClientRects().length>0);
      if(!focusable.length){event.preventDefault();viewport.querySelector<HTMLElement>('.preview-screen[data-overlay-modal="true"]:not([inert])')?.focus({preventScroll:true});return;}
      const index=focusable.indexOf(document.activeElement as HTMLElement);
      if(index<0||(!event.shiftKey&&index===focusable.length-1)||(event.shiftKey&&index===0)){
        event.preventDefault();const destination=focusable[event.shiftKey?focusable.length-1:0]??focusable[0];destination?.focus({preventScroll:true});
      }
    }
  }
  function overlayOutsideClick(event:MouseEvent){
    if(!isPreview||playground?.view.inspecting||!playback?.overlayInstances.length)return;
    const top=[...playback.overlayInstances].reverse().find(o=>o.configuration?.interactive!==false);
    if(!top?.configuration||Number(top.configuration.outsideClickPolicy??0)===0)return;
    const target=event.target instanceof Element?event.target:null;
    const surface=target?.closest<HTMLElement>('.preview-screen');
    // Only a click inside the top interactive surface is an inside click.
    // Clicks on lower surfaces must reach the outside-click policy, including pass-through.
    if(surface?.dataset.previewInstance===top.id)return;
    const owner=target?.closest<HTMLElement>('[data-control-owner]')?.dataset.controlOwner;
    const visual=target?.closest<HTMLElement>('[data-visual-node]')?.dataset.visualNode;
    // Disclosure Click already routes dismissal and pass-through in the shared engine.
    // Keep its functional role instead of reducing ClearButton/Trigger to an anonymous click.
    if(target?.closest('[data-control-kind]')&&
       playback.surfaces.find(s=>s.instanceId===top.id)?.contentSource==='ControlTemplatePart')return;
    const candidate=owner??visual;
    const targetNodeId=candidate&&activePreviewNodes.some(node=>node.id===candidate)?candidate:emptyOverlayTarget;
    const targetSurfaceId=surface?(surface.dataset.previewInstance||emptyOverlayTarget):undefined;
    const outsideEvent=surface?'OutsideClick':'BackdropClick';
    event.preventDefault();event.stopPropagation();
    void executePreview(0,{nodeId:outsideEvent==='BackdropClick'?emptyOverlayTarget:targetNodeId,targetSurfaceId,event:outsideEvent,hasValue:false});
  }
  function scenarioNode(target:EventTarget|null,event:number):string|null{
    if(!(target instanceof Element)||!viewport.contains(target)||target.closest('[inert]'))return null;
    const visited=new Set<string>();
    for(let element:Element|null=target;element&&element!==viewport;element=element.parentElement){
      if(!(element instanceof HTMLElement))continue;
      const id=element.dataset.controlOwner??element.dataset.visualNode;
      if(!id||visited.has(id))continue;
      visited.add(id);
      if(activeScenarioEvents.has(id+':'+event)||event===3&&playback?.overlayInstances.some(o=>o.anchorNodeId===id&&o.configuration?.dismissOnAnchorLeave===true))
        return id;
    }
    return null;
  }
  function scenarioSurfaceId(target:EventTarget|null):string{
    const surface=target instanceof Element?target.closest<HTMLElement>('.preview-screen'):null;
    return surface?.dataset.previewInstance||emptyOverlayTarget;
  }
  function scenarioPointerOver(event:PointerEvent){
    if(!isPreview)return;
    const id=scenarioNode(event.target,2);
    if(!id||id===scenarioNode(event.relatedTarget,2))return;
    const surfaceId=scenarioSurfaceId(event.target);
    const key=surfaceId+':'+id;
    if(activeScenarioHovers.has(key))return;
    activeScenarioHovers.add(key);
    trigger(id,2,undefined,undefined,surfaceId);
  }
  function scenarioPointerOut(event:PointerEvent){
    if(!isPreview)return;
    // Ignore pointerout from a node removed during a Preview rerender. It is
    // not a real leave: the pointer may still be over the replacement anchor.
    const hoverId=scenarioNode(event.target,2);
    const leaveId=scenarioNode(event.target,3);
    if(!hoverId&&!leaveId)return;
    const related=event.relatedTarget;
    if(hoverId&&!(related instanceof Element&&related.closest('[data-visual-node="'+CSS.escape(hoverId)+'"],[data-control-owner="'+CSS.escape(hoverId)+'"]')))
      activeScenarioHovers.delete(scenarioSurfaceId(event.target)+':'+hoverId);
    if(leaveId&&!(related instanceof Element&&related.closest('[data-visual-node="'+CSS.escape(leaveId)+'"],[data-control-owner="'+CSS.escape(leaveId)+'"]')))
      trigger(leaveId,3,undefined,undefined,scenarioSurfaceId(event.target));
  }
  function scenarioFocus(event:FocusEvent){
    if(!isPreview||suppressScenarioFocus)return;
    const combo=event.target instanceof Element?event.target.closest<HTMLElement>('[data-control-kind="ComboBox"][data-control-role="InputEditor"]'):null;
    if(combo?.dataset.controlOwner&&event.target instanceof HTMLInputElement&&event.target.getAttribute('aria-expanded')!=='true'&&
       event.relatedTarget instanceof Element&& !combo.contains(event.relatedTarget)){
      trigger(combo.dataset.controlOwner,5,'InputEditor',undefined,scenarioSurfaceId(event.target));return;
    }
    const id=scenarioNode(event.target,5);
    if(id&&id!==scenarioNode(event.relatedTarget,5))trigger(id,5,undefined,undefined,scenarioSurfaceId(event.target));
  }
  function scenarioContextMenu(event:MouseEvent){
    if(!isPreview)return;
    const id=scenarioNode(event.target,6);
    if(!id)return;
    event.preventDefault();
    const rect=viewport.getBoundingClientRect();
    const logical=playback?.surfaces[0]?.bounds;
    const x=(event.clientX-rect.left)*(logical&&rect.width>0?logical.width/rect.width:1);
    const y=(event.clientY-rect.top)*(logical&&rect.height>0?logical.height/rect.height:1);
    void executePreview(0,{nodeId:id,event:'ContextMenu',pointX:x,pointY:y,targetSurfaceId:scenarioSurfaceId(event.target),hasValue:false});
  }
  viewport.addEventListener('pointerover',scenarioPointerOver);
  viewport.addEventListener('pointerout',scenarioPointerOut);
  viewport.addEventListener('focusin',scenarioFocus);
  viewport.addEventListener('contextmenu',scenarioContextMenu);
  document.addEventListener('keydown',overlayKeydown,true);
  viewport.addEventListener('click',overlayOutsideClick,true);

  const observer = new ResizeObserver(() => {
    if(playground){
      applyEnvironment(viewport,playground);const host=document.getElementById('playground-compare-viewport');if(otherExperiment&&host)applyEnvironment(host,otherExperiment);
      return;
    }
    if (!isPreview || !context) return;
    sizePreview();
    if (!guided&&presentationMode === 'responsive') scheduleResponsivePresentation();
  });
  observer.observe(viewport);
  observer.observe(presentationHost);
  function invalidateDocumentAccess() {
    controller?.abort();
    showMode(false);
    context = null;
    contextKey = null;
    resetView(design);
    screenModels.clear();
    designDrawings.clear();
    previewSourceNodes.clear();
    screenScenarios.clear();
    clearResourceReads();
    fonts.dispose();
  }
  function dispose() {
    stopGuided();guidedSource?.cancel.abort();guidedSource=null;
    closeComparison();cancelDesignSplit();clearSplitPreviewTimer();
    inspectionAbort?.abort();inspectionAbort=null;
    previewLifetime++;
    previewTransition=null;
    playgroundOpening++;clearTimeout(playgroundTimer);playground=null;
    fonts.dispose();
    viewport.removeEventListener('pointerover',scenarioPointerOver);
    viewport.removeEventListener('pointerout',scenarioPointerOut);
    viewport.removeEventListener('focusin',scenarioFocus);
    viewport.removeEventListener('contextmenu',scenarioContextMenu);
    document.removeEventListener('keydown',overlayKeydown,true);
    viewport.removeEventListener('click',overlayOutsideClick,true);
    observer.disconnect(); clearTimeout(responsiveTimer); responsiveTimer = undefined; cancelAnimationFrame(previewFrame);
    controller?.abort(); controller=null; sessionController.close();
    resetView(design); resetView(preview); context=null;contextKey=null;playback=null;draftEpochs.clear();
    clearResourceReads();
    screenModels.clear();designDrawings.clear();previewSourceNodes.clear();screenScenarios.clear();propertyPreviews.clear();inputValues.clear();localPasswordValues.clear();headerStates.clear();controlPartStates.clear();numericDrafts.clear();numericOwners.clear();numericEditorStates.clear();
  }
  return { openGuidedPreview,advanceGuided,setShowDataPreview, decorateAuthoring,decorateInstanceSlot, dispose, openPreview, openComponentPlayground, loadPlaygroundFixture, loadPlaygroundChoices, refreshPlaygroundSource, configurePlayground, restorePlayground, clearPlaygroundJournal, duplicatePlayground, activateComparison, closeComparison, changePlaygroundEnvironment, setPlaygroundVariable, setPlaygroundInspectState, selectPlaygroundRuntimeTarget, selectPlaygroundSlot, closePreview, inspectPreview, inspectCollections, changeCollection, changeTheme, changePreviewMode, changeResponsiveWidth, resetPreview, goBack, retry:retryPlayground, get currentTheme() { return playground?.view.editorTheme??activeTheme; }, refresh, syncSelection, readDesignModel, cachedSourceNodes, rememberSourceNodes, advanceKnownRevision, invalidateDocumentAccess, setPropertyPreview, setDesignSplitPreview, setDesignGeometryPreview, clearPropertyPreviews() { propertyPreviews.clear(); }, get designModel() { return !isPreview && design.model?.revision === context?.revision && design.model?.theme === activeTheme ? design.model : null; } };
}
