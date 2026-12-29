import { t as translate } from "../../i18n/language";
import { readScreenLayout } from '../../canvas/screen-layout';
import { parseGuidedScenario, type GuidedMarkdown, type GuidedMode, type GuidedPresentation, type GuidedScenario } from '../../canvas/guided-preview';
import { readScreenSourceNodes } from '../../canvas/screen-source-nodes';
import { createDocumentCommand } from '../../api/document-commands';
import { createCommandRetrySlot } from '../../app/command-retry-slot';
import type { ApiClient } from '../../api/api-client';
import type { createDocumentQueries } from '../../api/document-queries';
import { requiredRecord, array, page } from '../../api/decode';
import { layerDisplayName } from '../../core/layer-caption';
import { readScenario } from '../interactions/scenario-codec';
import { projectTransitionGraph } from './transition-graph-model';
import { createComponentVisualLoader, mountStaticScreen } from '../../canvas/component-visual';
import type { GuideScreen, GuidedActions } from './guided-workspace';

interface Options {
  request:ApiClient;
  queries:ReturnType<typeof createDocumentQueries>;
  context():{documentId:string|null;revision:number|null;epoch:number;editable:boolean};
  synchronize(signal:AbortSignal,revision:number,current:()=>boolean):Promise<boolean|void>;
  authoring():boolean;
  editPending():boolean;
  open(scenario:GuidedScenario,mode:GuidedMode,screen:GuideScreen,settings:GuidedPresentation):boolean;
  next():void;
  togglePause():void;
  openGraphScreen(screen:GuideScreen):void;
}

/** Revision-pinned scenario reads and recoverable writes, independent of the editor shell. */
export function createGuidedDocumentController(options:Options):GuidedActions&{discard(documentId:string):void}{
  const guideWrite=createCommandRetrySlot<null>();
  const graphVisuals=createComponentVisualLoader(options.request);
  function guideDocument(signal:AbortSignal){
    const documentId=options.context().documentId,revision=options.context().revision,epoch=options.context().epoch;
    if(!documentId||revision===null)throw new Error(translate("Документ ещё не открыт."));
    const current=()=>!signal.aborted&&options.context().documentId===documentId&&options.context().revision===revision&&options.context().epoch===epoch;
    return {documentId,revision,current};
  }
  async function readGuideScreens(signal:AbortSignal){
    const {documentId,revision,current}=guideDocument(signal);
    const pages=await options.queries.readPages(documentId,signal,current,revision);
    if(!pages||!current())return [];
    const screens=[];
    for(const page of pages.items){
      const read=await options.queries.readScreens(documentId,page.id,signal,current,revision);
      if(!read||!current())return [];
      screens.push(...read.items.map(screen=>({...screen,pageId:page.id,label:(page.name?page.name+' / ':'')+(screen.name||translate("Без названия"))})));
    }
    return screens;
  }
  async function readGuideNodes(screenId:string,signal:AbortSignal){
    const {documentId,revision,current}=guideDocument(signal);
    return readScreenSourceNodes(options.request,documentId,screenId,revision,signal,current,true);
  }
  async function readGuideGeometry(screenId:string,signal:AbortSignal){
    const {documentId,revision,current}=guideDocument(signal);
    const layout=await readScreenLayout(options.request,documentId,screenId,revision,{},signal);
    if(!current())throw new DOMException('Cancelled','AbortError');
    return layout.items;
  }
  async function readGraph(signal:AbortSignal){
    const {documentId,revision,current}=guideDocument(signal);
    const screens=await readGuideScreens(signal);
    const scenarios=[];let total:number|undefined;
    do{
      const data=requiredRecord(await options.request('/api/v1/documents/'+encodeURIComponent(documentId)+'/scenarios?revision='+revision+'&limit=100&offset='+scenarios.length,{},signal,current));
      const batch=page(data,readScenario);
      if(!current())throw new DOMException('Cancelled','AbortError');
      if(data.documentId!==documentId||data.revision!==revision||data.offset!==scenarios.length||
        (total!==undefined&&batch.total!==total)||batch.items.length!==Math.min(100,batch.total-scenarios.length))
        throw new Error(translate("Inconsistent transition catalog"));
      total=batch.total;scenarios.push(...batch.items);
    }while(scenarios.length<total);
    const names=new Map<string,string>();
    const sources=[...new Set(scenarios.map(scenario=>scenario.screenId))];
    for(let i=0;i<sources.length;i+=3){
      const nodes=await Promise.all(sources.slice(i,i+3).map(screen=>readGuideNodes(screen,signal)));
      for(const node of nodes.flat()){const caption=layerDisplayName(node);names.set(node.id,caption.source==='missing'?node.kind:caption.text);}
    }
    return projectTransitionGraph(screens,scenarios,names);
  }
  async function graphPreview(screen:GuideScreen,host:HTMLElement,signal:AbortSignal){
    const {documentId,revision,current}=guideDocument(signal);
    const visual=await graphVisuals.loadScreen({documentId,revision,theme:'Light'},screen.id,signal);
    if(!current())throw new DOMException('Cancelled','AbortError');
    const diagnostics=await mountStaticScreen(host,visual,screen.dimensions.width,screen.dimensions.height,signal);
    if(!current())throw new DOMException('Cancelled','AbortError');
    return diagnostics;
  }
  async function readDocumentGuides(signal:AbortSignal){
    const {documentId,revision,current}=guideDocument(signal);
    const data=requiredRecord(await options.request('/api/v1/documents/'+encodeURIComponent(documentId)+'/guides?revision='+revision,{},signal,current));
    if(!current())throw new DOMException('Cancelled','AbortError');
    if(data.documentId!==documentId||data.revision!==revision)throw new Error(translate("Не удалось получить сценарии на текущей ревизии."));
    return array(data.items,value=>parseGuidedScenario(JSON.stringify(requiredRecord(value).definition)));
  }
  async function compileDocumentGuide(scenario:GuidedScenario,source:GuidedMarkdown,signal:AbortSignal){
    const {documentId,revision,current}=guideDocument(signal);
    const data=requiredRecord(await options.request('/api/v1/documents/'+encodeURIComponent(documentId)+'/guides/compile',
      {method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({scenarioId:scenario.id,
        startScreenId:scenario.startScreenId,markdown:source.text,bindings:source.bindings,revision})},signal,current));
    if(!current())throw new DOMException('Cancelled','AbortError');
    return parseGuidedScenario(JSON.stringify(data.definition));
  }
  async function writeDocumentGuides(changes:{id:string;definition:GuidedScenario|null;addOnly?:boolean}[],expectedRevision:number){
    const id=options.context().documentId, epoch=options.context().epoch;
    if(!id||options.context().revision===null||!options.context().editable)throw new Error(translate("Документ недоступен для записи."));
    const current=()=>options.context().documentId===id&&options.context().epoch===epoch;
    const abort=new AbortController();
    const normalized=changes.map(item=>({...item,addOnly:item.addOnly??false}));
    const entry=guideWrite.prepare(id,JSON.stringify(normalized),()=>({operation:createDocumentCommand(id,'edit-guides',{expectedRevision,changes:normalized}),value:null}));
    const result=await entry.operation.execute({request:options.request,signal:abort.signal,isCurrent:current,
      synchronize:ack=>options.synchronize(abort.signal,ack.revision,current)});
    guideWrite.settle(entry,result);
    if(result.kind==='conflict')throw new Error(translate("Документ изменился. Черновик не перезаписан. Вернитесь к списку и откройте последнюю версию."));
    if(result.kind==='rejected'||result.kind==='uncertain')throw result.error;
    if(result.kind!=='confirmed'||!current())throw new Error(translate("Сохранение сценария не подтверждено."));
    if(result.synchronization!=='synced')throw new Error(translate("Сценарий записан, но рабочая копия не обновилась. Обновите документ."));
    return result.confirmation.revision;
  }
  function startGuide(scenario:GuidedScenario,mode:GuidedMode,screen:GuideScreen,settings:GuidedPresentation){
    if(options.authoring())throw new Error(translate("Завершите редактирование компонента."));
    if(options.editPending())throw new Error(translate("Дождитесь сохранения текущей правки."));
    if(!options.open(scenario,mode,screen,settings))throw new Error(translate("Не удалось начать сценарий из текущего состояния редактора."));
  }
  return {graph:readGraph,graphPreview,openGraphScreen:options.openGraphScreen,disposeGraph:()=>graphVisuals.reset(),screens:readGuideScreens,nodes:readGuideNodes,geometry:readGuideGeometry,read:readDocumentGuides,
    compile:compileDocumentGuide,write:writeDocumentGuides,start:startGuide,next:options.next,togglePause:options.togglePause,discard:guideWrite.discard};
}
