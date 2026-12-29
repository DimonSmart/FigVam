import { t as translate } from "../i18n/language";
import type { ApiClient } from '../api/api-client';
import { ApiError } from '../api/api-client';
import { requiredRecord, array, text } from '../api/decode';
import type { createDocumentQueries } from '../api/document-queries';
import type { createWorkspaceSelection } from './workspace-selection';
import type { createRequestRunner } from './request-runner';
import type { createDocumentSync } from './document-sync';
import type { createCanvasChrome } from './canvas-chrome';
import type { createCanvasViewport } from '../canvas/canvas-viewport';
import type { createVisualScreens } from '../canvas/visual-screen';
import type { createLayers } from '../features/editor/layers';
import type { createEditorShell } from '../features/editor/editor-shell';
import type { Usage } from '../features/components/catalog';
import type { DatasetUsage } from '../features/datasets/datasets';

interface Options {
  request:ApiClient;queries:ReturnType<typeof createDocumentQueries>;
  selection:ReturnType<typeof createWorkspaceSelection>;
  chrome:ReturnType<typeof createCanvasChrome>;
  shell:ReturnType<typeof createEditorShell>;
  layers():ReturnType<typeof createLayers>;
  viewport():ReturnType<typeof createCanvasViewport>;
  designModel():ReturnType<typeof createVisualScreens>['designModel'];
  run:ReturnType<typeof createRequestRunner>['run'];
  refreshWorkspace:ReturnType<typeof createDocumentSync>['refreshForegroundWorkspace'];
  documentId():string|null;revision():number|null;editPending():boolean;
  requestLeave(next:()=>void):boolean;
  resetPanels():void;refreshComponents():void;bumpSelection():void;renderCanvas():void;
  selectScreenVariant(id:string,signal:AbortSignal,isCurrent:()=>boolean):Promise<void>;
}

/** Owns component authoring navigation and the reversible jump to a usage. */
export function createComponentNavigation(options:Options) {
  let authoringRoot:string|null=null,authoringVariant:string|null=null;
  const authoringSamples=new Map<string,number>();
  function selectAuthoringVariant(id:string|null,name:string){if(!authoringRoot||options.editPending())return;authoringVariant=id;const state=options.chrome.getSnapshot().authoring;if(state)options.chrome.patch({authoring:{...state,variantName:name}});options.layers().refreshMoveAvailability();options.renderCanvas();}
  const authoringStack:{root:string|null;variant:string|null;variantName?:string;page:string|null;screen:string|null;selection:string[];viewport:{scale:number;x:number;y:number}}[]=[];
  let authoringFit=false;
  let usageReturn:(typeof authoringStack)[number]|null=null;
  let usageFocus:string|null=null;
  let usageTarget:Usage|null=null;
  function clearAuthoring(render=true){authoringRoot=null;authoringVariant=null;authoringStack.length=0;authoringFit=false;options.chrome.patch({authoring:undefined});options.layers().setAuthoringRoot(null);if(render)options.renderCanvas();}
  async function leaveComponentAuthoring(){
    const previous=authoringStack.pop();if(!previous){clearAuthoring();return;}
    const id=options.documentId();if(!id)return;
    authoringRoot=null;authoringVariant=null;options.layers().setAuthoringRoot(null);options.chrome.patch({authoring:undefined});
    await options.run(null,async(signal,current)=>{
      options.layers().onScreenContextChanged();options.layers().reset();
      if(previous.page)options.selection.selectPage(previous.page);if(previous.screen)options.selection.selectScreen(previous.screen);
      const nav=options.selection.navigationSignal,valid=()=>current()&&!nav.aborted&&options.documentId()===id;
      const ancestors=new Set<string>();
      const rev=options.revision();
      if(previous.screen&&rev!==null){
        for(const nodeId of [...previous.selection,...(previous.root?[previous.root]:[])]){
          let cursor=nodeId;const seen=new Set<string>();
          while(cursor!==previous.screen&&seen.size<128&&!seen.has(cursor)&&valid()){
            seen.add(cursor);
            try{
              const data=requiredRecord(await options.request('/api/v1/documents/'+encodeURIComponent(id)+'/nodes/'+encodeURIComponent(cursor)+'?fields=parentId&revision='+rev,{},signal,valid));
              const item=array(data.items,requiredRecord)[0];
              if(!item||item.parentId==null)break;
              cursor=text(item.parentId);
              if(cursor!==previous.screen)ancestors.add(cursor);
            }catch(error){if(!valid())return;if(error instanceof ApiError&&error.status===404)break;throw error;}
          }
        }
      }
      const synced=await options.refreshWorkspace(signal,0,valid,[...ancestors]);
      if(!synced||!valid())return;
      if(previous.root&&options.layers().findLayer(previous.root)){authoringRoot=previous.root;authoringVariant=previous.variant;options.layers().setAuthoringRoot(previous.root);options.chrome.patch({authoring:{rootId:previous.root,name:options.layers().findLayer(previous.root)?.name||translate("Компонент"),depth:authoringStack.length,variantName:previous.variantName,sampleIndex:authoringSamples.get(previous.root)}});}
      options.layers().selectCommandResult(previous.selection);options.renderCanvas();options.viewport().restore(previous.viewport);
    });
  }
  async function navigateToComponentUsage(usage:Usage|DatasetUsage,screenVariantId?:string):Promise<void>{
    if(!usage.pageId||!usage.screenId||options.editPending())return;
    if(!options.requestLeave(()=>{void navigateToComponentUsage(usage,screenVariantId);}))return;
    const id=options.documentId(),revision=options.revision(),page=usage.pageId,screen=usage.screenId;
    if(!id||revision===null)return;
    const previous={root:authoringRoot,variant:authoringVariant,variantName:options.chrome.getSnapshot().authoring?.variantName,page:options.selection.selectedPage,screen:options.selection.selectedScreen,selection:[...options.layers().selectedIds],viewport:options.viewport().capture()};
    options.bumpSelection();
    await options.run(()=>navigateToComponentUsage(usage,screenVariantId),async(signal,current)=>{
      const original=options.selection.navigationSignal;
      const valid=()=>current()&&!original.aborted&&options.documentId()===id&&options.revision()===revision;
      const base='/api/v1/documents/'+encodeURIComponent(id);
      let root:string|null=null;
      if(usage.ownerComponentId){
        const response=requiredRecord(await options.request(base+'/components/'+encodeURIComponent(usage.ownerComponentId)+'?revision='+revision,{},signal,valid));
        root=text(requiredRecord(response.component).rootNodeId);
      }
      const ancestors:string[]=[],seen=new Set<string>();
      let cursor=usage.nodeId;
      while(cursor!==screen){
        if(!valid())return;
        if(seen.has(cursor)||seen.size>128)throw new Error(translate("Не удалось определить путь к использованию."));
        seen.add(cursor);
        const response=requiredRecord(await options.request(base+'/nodes/'+encodeURIComponent(cursor)+'?fields=parentId&revision='+revision,{},signal,valid));
        if(!valid())return;
        const item=array(response.items,requiredRecord)[0];
        if(!item||item.parentId==null)throw new Error(translate("Использование больше недоступно."));
        cursor=text(item.parentId);
        if(cursor!==screen)ancestors.push(cursor);
      }
      if(!valid())return;
      authoringRoot=null;authoringVariant=null;authoringFit=false;options.layers().setAuthoringRoot(null);options.chrome.patch({authoring:undefined});
      options.layers().onScreenContextChanged();options.layers().reset();options.selection.selectPage(page);options.selection.selectScreen(screen);
      options.resetPanels();
      const nav=options.selection.navigationSignal,active=()=>current()&&!nav.aborted&&options.documentId()===id;
      const synced=await options.refreshWorkspace(signal,0,active,ancestors);
      if(!synced||!active()||!options.layers().findLayer(usage.nodeId))return;
      if(screenVariantId){await options.selectScreenVariant(screenVariantId,signal,active);if(!active())return;}
      usageReturn='usageKey' in usage?previous:null;
      if(root&&options.layers().findLayer(root)){
        authoringRoot=root;options.layers().setAuthoringRoot(root);
        options.chrome.patch({authoring:{rootId:root,name:usage.ownerComponentName??translate("Компонент"),depth:authoringStack.length}});
      }
      usageTarget='usageKey' in usage?usage:null;options.layers().selectCommandResult([usage.nodeId]);options.shell.inspectorTarget.publish('layer');options.shell.showEditor();options.shell.rightTab.publish('design');
      usageFocus=usage.nodeId;options.renderCanvas();
      const bounds=options.designModel()?.boxes.get(usage.nodeId)?.bounds;
      if(bounds){usageFocus=null;options.viewport().focusBounds(bounds);}
      options.refreshComponents();
    });
  }
  async function returnFromComponentUsage(){
    const previous=usageReturn;if(!previous||options.editPending())return;
    usageReturn=null;usageFocus=null;usageTarget=null;
    authoringStack.push(previous);
    await leaveComponentAuthoring();
    options.refreshComponents();
  }
  async function openTemplateSource(rootId:string,sample?:number):Promise<void>{
    if(authoringRoot===rootId){if(sample!==undefined){authoringSamples.set(rootId,sample);const state=options.chrome.getSnapshot().authoring;if(state)options.chrome.patch({authoring:{...state,sampleIndex:sample}});options.renderCanvas();}options.layers().selectById(rootId);return;}
    const previous={root:authoringRoot,variant:authoringVariant,variantName:options.chrome.getSnapshot().authoring?.variantName,page:options.selection.selectedPage,screen:options.selection.selectedScreen,selection:[...options.layers().selectedIds],viewport:options.viewport().capture()};
    if(!options.requestLeave(()=>{void openTemplateSource(rootId,sample);}))return;
    const id=options.documentId(),revision=options.revision();
    if(!id||revision===null)return;
    options.bumpSelection();
    await options.run(()=>openTemplateSource(rootId,sample),async(signal,current)=>{
      const originalSelection=options.selection.navigationSignal;
      const valid=()=>current()&&!originalSelection.aborted&&options.documentId()===id&&options.revision()===revision;
      const pages=await options.queries.readPages(id,signal,valid,revision);
      if(!pages||!valid())return;
      const screenPages=new Map<string,string>();
      for(const page of pages.items){
        const screens=await options.queries.readScreens(id,page.id,signal,valid,revision);
        if(!screens||!valid())return;
        for(const screen of screens.items)screenPages.set(screen.id,page.id);
      }
      const ancestors:string[]=[],seen=new Set<string>();
      let cursor=rootId;
      while(!screenPages.has(cursor)){
        if(seen.has(cursor)||seen.size>128)throw new Error(translate("Не удалось определить экран шаблона."));
        seen.add(cursor);
        const response=requiredRecord(await options.request('/api/v1/documents/'+encodeURIComponent(id)+'/nodes/'+encodeURIComponent(cursor)+'?fields=parentId&revision='+revision,{},signal,valid));
        if(!valid())return;
        const item=array(response.items,requiredRecord)[0];
        if(!item||item.parentId==null)throw new Error(translate("Исходный слой шаблона не найден."));
        cursor=text(item.parentId);
        if(!screenPages.has(cursor))ancestors.push(cursor);
      }
      const pageId=screenPages.get(cursor);
      if(!pageId||!valid())return;
      authoringRoot=null;authoringVariant=null;options.layers().setAuthoringRoot(null);
      options.layers().onScreenContextChanged();options.layers().reset();
      options.selection.selectPage(pageId);options.selection.selectScreen(cursor);
      options.resetPanels();
      const templateSelection=options.selection.navigationSignal;
      const active=()=>current()&&!templateSelection.aborted;
      const synced=await options.refreshWorkspace(signal,0,active,ancestors);
      if(synced&&active()&&options.selection.selectedScreen===cursor&&options.layers().findLayer(rootId)){
        authoringStack.push(previous);authoringRoot=rootId;authoringVariant=null;authoringFit=true;
        if(sample!==undefined)authoringSamples.set(rootId,sample);else authoringSamples.delete(rootId);
        options.chrome.patch({authoring:{rootId,name:options.layers().findLayer(rootId)?.name||translate("Компонент"),depth:authoringStack.length,sampleIndex:sample}});
        options.layers().setAuthoringRoot(rootId);options.layers().selectById(rootId);options.shell.showEditor();options.shell.rightTab.publish('design');options.renderCanvas();
      }
    });
  }

  function reset(){
    clearAuthoring(false);authoringSamples.clear();usageReturn=null;usageFocus=null;usageTarget=null;
  }
  function selectSample(index:number){
    if(!authoringRoot)return;
    authoringSamples.set(authoringRoot,index);
    const state=options.chrome.getSnapshot().authoring;
    if(state)options.chrome.patch({authoring:{...state,sampleIndex:index}});
    options.renderCanvas();
  }
  function onDesignChange(){
    if(usageFocus){const bounds=options.designModel()?.boxes.get(usageFocus)?.bounds;if(bounds){usageFocus=null;options.viewport().focusBounds(bounds);}}
    if(authoringFit&&authoringRoot&&options.designModel()?.boxes.has(authoringRoot)){authoringFit=false;options.viewport().scheduleFit();}
  }
  return {get root(){return authoringRoot;},get variant(){return authoringVariant;},
    get sample(){return authoringRoot?authoringSamples.get(authoringRoot):undefined;},
    get usageTarget(){return usageTarget;},get canReturn(){return usageReturn!==null;},
    clear:clearAuthoring,reset,selectSample,selectVariant:selectAuthoringVariant,onDesignChange,
    open:openTemplateSource,leave:leaveComponentAuthoring,navigateUsage:navigateToComponentUsage,returnFromUsage:returnFromComponentUsage};
}
