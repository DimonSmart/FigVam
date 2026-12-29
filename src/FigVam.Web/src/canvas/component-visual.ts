import { t as translate } from "../i18n/language";
import { VisualWorkQueue } from './component-visual-queue';
import type { ApiClient } from '../api/api-client';
import { array, page, requiredRecord, text } from '../api/decode';
import type { components } from '../api/schema.generated';
import { DocumentFontRegistry } from './document-font-registry';
import { loadPreviewFonts } from './preview-fonts';
import { readRenderModel, token, nodeProperty, kind } from './render-model';
import { readScreenLayout } from './screen-layout';
import { readScreenSourceNodes } from './screen-source-nodes';
import { renderScreen, type RenderModel } from './screen-renderer';
import type { DesignStyle } from '../features/styles/style-values';
import type { Theme } from '../core/tokens/token-model';

type Schema=components['schemas'];
export interface VisualContext { documentId: string; revision: number; theme: Theme }
export interface StaticVisualData {
  model: RenderModel;
  diagnostics: readonly string[];
  assetBlob(id:string,signal:AbortSignal):Promise<Blob>;
}
export interface ComponentVisualData extends StaticVisualData {
  parameters: Schema['ComponentVisualResponse']['parameters'];
  slotNames: Readonly<Record<string,string>>;
  slotVisualNodes: Readonly<Record<string,readonly string[]>>;
  contracts: readonly Schema['ControlTemplateContract'][];
}
const cancelError=()=>new DOMException('Cancelled','AbortError');
export function createComponentVisualLoader(request:ApiClient) {
  let stamp='', currentDocument='', lifetime=new AbortController();
  let fonts:DocumentFontRegistry|undefined;
  let shared:Promise<{kinds:unknown[];assets:unknown[];tokens:unknown[];fontFamilies:ReadonlyMap<string,string>;contracts:readonly Schema['ControlTemplateContract'][];diagnostics:string[]}>|undefined;
  const images=new Map<string,{blob:Blob;size:number}>();
  const pendingImages=new Map<string,Promise<Blob>>();
  let imageBytes=0;
  const cache=new Map<string,ComponentVisualData>();
  const projections=new Map<string,Record<string,unknown>>();
  const queue=new VisualWorkQueue<ComponentVisualData>(2);
  function reset(keepProjections=false){
    lifetime.abort();lifetime=new AbortController();
    pendingImages.clear();cache.clear();shared=undefined;stamp='';
    if(!keepProjections){images.clear();imageBytes=0;fonts?.dispose();fonts=undefined;projections.clear();currentDocument='';}
  }
  function ensureContext(ctx:VisualContext){
    const next=ctx.documentId+':'+ctx.revision;
    if(next!==stamp){reset(currentDocument===ctx.documentId);stamp=next;currentDocument=ctx.documentId;}
  }
  function resources(ctx:VisualContext,signal:AbortSignal){
    if(shared)return shared;
    const base='/api/v1/documents/'+encodeURIComponent(ctx.documentId);
    const query='?revision='+ctx.revision;
    const readTokens=async()=>{
      const items:unknown[]=[];let total=0;
      do{
        const result=page(await request(base+'/tokens'+query+'&limit=100&offset='+items.length,{},signal),requiredRecord);
        if(!result.items.length&&items.length<result.total)throw new Error(translate("Неполный каталог токенов"));
        items.push(...result.items);total=result.total;
      }while(items.length<total);
      return items;
    };
    const pending=Promise.all([request(base+'/profile'+query,{},signal),request(base+'/assets'+query,{},signal),readTokens()])
      .then(async([rawProfile,rawAssets,tokens])=>{
        signal.throwIfAborted();
        const profile=requiredRecord(rawProfile),manifest=requiredRecord(rawAssets),assets=array(manifest.assets,requiredRecord);
        fonts??=new DocumentFontRegistry(async()=>{throw new Error('Font loader unavailable');});
        const diagnostics:string[]=[];
        const fontFamilies=await loadPreviewFonts(fonts,ctx.documentId,manifest.fonts,assets,async(face,fontSignal)=>{
          if(!request.readFont)throw new Error('Font loader unavailable');
          return request.readFont(base+'/assets/'+encodeURIComponent(face.assetId)+query,face.contentType,fontSignal);
        },(name)=>diagnostics.push(translate("Не удалось загрузить шрифт: ")+name));
        signal.throwIfAborted();
        return {diagnostics,kinds:array(profile.kinds,requiredRecord),assets,tokens,fontFamilies,contracts:array(profile.controlTemplates??[],requiredRecord) as unknown as Schema['ControlTemplateContract'][]};
      }).catch(error=>{if(shared===pending)shared=undefined;throw error;});
    shared=pending;return pending;
  }
  function assetBlob(ctx:VisualContext,id:string,assets:unknown[],signal:AbortSignal):Promise<Blob>{
    signal.throwIfAborted();
    const meta=assets.map(requiredRecord).find(a=>a.id===id);
    const key=ctx.documentId+':'+id+':'+(typeof meta?.sha256==='string'?meta.sha256:ctx.revision);
    const hit=images.get(key);if(hit){images.delete(key);images.set(key,hit);return Promise.resolve(hit.blob);}
    const scope=lifetime.signal;
    let pending=pendingImages.get(key);
    if(!pending){
      pending=request.readPng('/api/v1/documents/'+encodeURIComponent(ctx.documentId)+'/assets/'+encodeURIComponent(id)+'?revision='+ctx.revision,{},scope)
        .then(blob=>{
          scope.throwIfAborted();
          if(blob.size<=32*1024*1024){
            images.set(key,{blob,size:blob.size});imageBytes+=blob.size;
            while(images.size>128||imageBytes>32*1024*1024){const oldest=images.keys().next().value;if(oldest===undefined)break;imageBytes-=images.get(oldest)!.size;images.delete(oldest);}
          }
          return blob;
        }).finally(()=>{if(pendingImages.get(key)===pending)pendingImages.delete(key);});
      pendingImages.set(key,pending);
    }
    return new Promise((resolve,reject)=>{
      const abort=()=>reject(cancelError());signal.addEventListener('abort',abort,{once:true});
      pending!.then(blob=>{signal.removeEventListener('abort',abort);if(signal.aborted)reject(cancelError());else resolve(blob);},
        error=>{signal.removeEventListener('abort',abort);reject(error);});
    });
  }
  function load(ctx:VisualContext,id:string,variant:string|null,signal:AbortSignal,priority:number|boolean=1,visualKey='',instanceId?:string):Promise<ComponentVisualData>{
    ensureContext(ctx);
    const scope=lifetime.signal,key=JSON.stringify([ctx.theme,id,variant,instanceId??null,visualKey||ctx.revision]);
    const found=cache.get(key);
    if(found){cache.delete(key);cache.set(key,found);return Promise.resolve(found);}
    return queue.enqueue(stamp+':'+key,typeof priority==='boolean'?(priority?3:1):priority,AbortSignal.any([signal,scope]),async jobSignal=>{
        const combined=AbortSignal.any([jobSignal,scope]);
        combined.throwIfAborted();
        const hit=cache.get(key);if(hit)return hit;
        const params=new URLSearchParams({revision:String(ctx.revision),theme:ctx.theme});
        if(instanceId)params.set('instanceId',instanceId);else if(variant)params.set('variantId',variant);
        const projectionKey=visualKey&&!instanceId?[ctx.theme,id,variant??'',visualKey].join(':'):'';
        const cachedProjection=projectionKey?projections.get(projectionKey):undefined;
        const [raw,sharedData]=await Promise.all([
          cachedProjection??request('/api/v1/documents/'+encodeURIComponent(ctx.documentId)+'/components/'+encodeURIComponent(id)+'/visual?'+params,{},combined),
          resources(ctx,scope)
        ]);
        combined.throwIfAborted();
        const data=requiredRecord(raw),layout=requiredRecord(data.layout);
        if((!cachedProjection&&layout.revision!==ctx.revision)||layout.documentId!==ctx.documentId)throw new Error(translate("Устаревшее представление компонента"));
        if(projectionKey){projections.delete(projectionKey);projections.set(projectionKey,data);while(projections.size>64){const oldest=projections.keys().next().value;if(oldest===undefined)break;projections.delete(oldest);}}
        const model=readRenderModel({screen:layout.screenId,theme:ctx.theme,nodes:layout.renderNodes,boxes:layout.boxes,
          overrides:layout.overrides,...sharedData});
        const result:ComponentVisualData={model:{...model,fontFamilies:sharedData.fontFamilies},
          parameters:requiredRecord(data.parameters) as Schema['ComponentVisualResponse']['parameters'],contracts:sharedData.contracts,
          diagnostics:[...sharedData.diagnostics,...array(layout.diagnostics??[],requiredRecord).map(d=>typeof d.message==='string'?d.message:String(d.code??translate("Ошибка layout")))],
          slotNames:Object.fromEntries(Object.entries(requiredRecord(data.slotNames)).map(([k,v])=>[k,text(v)])),
          slotVisualNodes:Object.fromEntries(Object.entries(requiredRecord(data.slotVisualNodes??{})).map(([k,v])=>[k,array(v,text)])),
          assetBlob:(assetId,consumer)=>assetBlob(ctx,assetId,sharedData.assets,consumer)};
        if(!sharedData.diagnostics.length)cache.set(key,result);
        while(cache.size>64){const oldest=cache.keys().next().value;if(oldest===undefined)break;cache.delete(oldest);}
        return result;
    });
  }
  const screenQueue=new VisualWorkQueue<StaticVisualData>(2);
  function loadScreen(ctx:VisualContext,id:string,signal:AbortSignal):Promise<StaticVisualData>{
    ensureContext(ctx);
    const scope=lifetime.signal;
    return screenQueue.enqueue(stamp+':'+ctx.theme+':'+id,1,AbortSignal.any([signal,scope]),async job=>{
      const combined=AbortSignal.any([job,scope]);
      const [layout,sharedData]=await Promise.all([
        readScreenLayout(request,ctx.documentId,id,ctx.revision,{theme:ctx.theme},combined),
        resources(ctx,scope)
      ]);
      const nodes=layout.renderNodes??await readScreenSourceNodes(request,ctx.documentId,id,ctx.revision,combined);
      combined.throwIfAborted();
      const overrides=new Map(layout.overrides.map(item=>[item.nodeId,item.properties]));
      const model:RenderModel={screen:id,theme:ctx.theme,overrides,
        nodes:new Map(nodes.map(node=>[node.id,{...node,properties:{...node.properties,...overrides.get(node.id)}}])),
        boxes:new Map(layout.items.map(box=>[box.objectId,box])),
        kinds:new Map(sharedData.kinds.map(value=>{const parsed=kind(value);return [parsed.kind,parsed] as const;})),
        tokens:new Map(sharedData.tokens.map(value=>{const parsed=token(value);return [parsed.id,parsed] as const;})),
        assets:new Map(sharedData.assets.map(value=>{const asset=requiredRecord(value);return [text(asset.id),asset] as const;})),
        fontFamilies:sharedData.fontFamilies};
      return {model,diagnostics:[...sharedData.diagnostics,...layout.diagnostics.map(item=>item.message)],
        assetBlob:(assetId,consumer)=>assetBlob(ctx,assetId,sharedData.assets,consumer)};
    });
  }
  async function readParameters(ctx:VisualContext,id:string,variant:string|null,signal:AbortSignal){
    const params=new URLSearchParams({revision:String(ctx.revision)});
    if(variant)params.set('variantId',variant);
    const data=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(ctx.documentId)+'/components/'+encodeURIComponent(id)+'?'+params,{},signal));
    return requiredRecord(data.effectiveParameters) as Schema['ComponentVisualResponse']['parameters'];
  }
  async function readResourceInfo(ctx:VisualContext,signal:AbortSignal){
    const base='/api/v1/documents/'+encodeURIComponent(ctx.documentId),query='?revision='+ctx.revision;
    async function readAll(path:string){
      const items:Record<string,unknown>[]=[];let total=0;
      do{const result=page(await request(base+path+query+'&offset='+items.length+'&limit=100',{},signal),requiredRecord);
        if(!result.items.length&&items.length<result.total)throw new Error(translate("Неполный каталог ресурсов"));
        items.push(...result.items);total=result.total;
      }while(items.length<total);
      return items;
    }
    const [tokens,assets,styles]=await Promise.allSettled([readAll('/tokens'),request(base+'/assets'+query,{},signal).then(raw=>array(requiredRecord(raw).assets,requiredRecord)),readAll('/styles')]);
    signal.throwIfAborted();
    const records=(result:PromiseSettledResult<Record<string,unknown>[]>)=>result.status==='fulfilled'?result.value:[];
    const names=(items:Record<string,unknown>[])=>new Map(items.map(item=>[text(item.id),typeof item.name==='string'?item.name:undefined]));
    return {tokens:new Map(records(tokens).map(item=>{const t=token(item);return [t.id,t] as const;})),assets:names(records(assets)),styles:new Map(records(styles).map(item=>{const style:DesignStyle={id:text(item.id),name:text(item.name),type:typeof item.type==='number'?item.type:text(item.type),fields:Object.fromEntries(Object.entries(requiredRecord(item.fields)).map(([k,v])=>[k,nodeProperty(v)])),basedOnStyleId:item.basedOnStyleId==null?null:text(item.basedOnStyleId)};return [style.id,style] as const;})),partial:[tokens,assets,styles].some(item=>item.status==='rejected')};
  }
  function readAsset(ctx:VisualContext,id:string,signal:AbortSignal){
    return request.readPng('/api/v1/documents/'+encodeURIComponent(ctx.documentId)+'/assets/'+encodeURIComponent(id)+'?revision='+ctx.revision,{},signal);
  }
  return {load,loadScreen,reset,readParameters,readResourceInfo,readAsset};
}
export type ComponentVisualLoader=ReturnType<typeof createComponentVisualLoader>;

// React owns the empty host only. All document DOM is produced and owned by
// the same renderer as the editor; no document-specific controls are recreated.
export async function mountComponentVisual(host:HTMLElement,data:ComponentVisualData,signal:AbortSignal){
  signal.throwIfAborted();
  const {surface,content,diagnostics}=await mountStaticVisual(host,data,signal);
  const bounds=visualBounds(surface);
  const width=Math.max(1,bounds?bounds.right-bounds.left:1),height=Math.max(1,bounds?bounds.bottom-bounds.top:1);
  content.style.width=width+'px';content.style.height=height+'px';
  surface.style.left=-(bounds?.left??0)+'px';surface.style.top=-(bounds?.top??0)+'px';
  return {width,height,content,empty:!bounds,diagnostics};
}

/** The graph uses the authored screen bounds, not the component paint bounds. */
export async function mountStaticScreen(host:HTMLElement,data:StaticVisualData,width:number,height:number,signal:AbortSignal){
  const {content,surface,diagnostics}=await mountStaticVisual(host,data,signal);
  content.style.width=width+'px';content.style.height=height+'px';
  surface.style.width=width+'px';surface.style.height=height+'px';
  surface.style.overflow='hidden';
  return diagnostics;
}
async function mountStaticVisual(host:HTMLElement,data:StaticVisualData,signal:AbortSignal){
  const diagnostics=new Set(data.diagnostics);
  const drawing=renderScreen(data.model,{preview:false,staticPresentation:true,report:(node,name,message)=>diagnostics.add((node.name||node.kind)+' · '+name+': '+message)});
  const surface=document.createElement('div');
  surface.className='component-visual-surface';surface.inert=true;surface.append(drawing.root);
  surface.style.left='0px';surface.style.top='0px';
  const content=document.createElement('div');content.className='component-visual-content';
  content.append(surface);host.replaceChildren(content);
  await Promise.all(drawing.images.map(async image=>{
    let url:string|undefined;
    try{
      const blob=await data.assetBlob(image.assetId,signal);signal.throwIfAborted();
      if(blob.type==='image/svg+xml'){
        image.surface.src=await new Promise<string>((resolve,reject)=>{const reader=new FileReader();reader.onerror=()=>reject(reader.error);reader.onload=()=>resolve(String(reader.result));reader.readAsDataURL(blob);});
        signal.throwIfAborted();
      }else{url=URL.createObjectURL(blob);image.surface.src=url;}
      await image.surface.decode();
    }
    catch(error){if(signal.aborted)throw error;image.surface.removeAttribute('src');image.report('asset',translate("Не удалось загрузить изображение."));}
    finally{if(url)URL.revokeObjectURL(url);}
  }));
  signal.throwIfAborted();
  return {surface,content,diagnostics:[...diagnostics]};
}

// Measure the actual DOM produced by the common renderer. DOM rectangles include
// nested transforms; CSS box shadows extend the paint bounds beyond those rectangles.
// AABB intersections are conservative for rotated clipping ancestors: clipping itself
// is still performed by the renderer and never removed for the library.
interface PaintBounds {left:number;top:number;right:number;bottom:number}
function visualBounds(surface:HTMLElement):PaintBounds|null {
  const origin=surface.getBoundingClientRect();
  let union:PaintBounds|null=null;
  for(const node of surface.querySelectorAll<HTMLElement>('[data-visual-node]')){
    const rect=node.getBoundingClientRect(),style=getComputedStyle(node);
    if(style.visibility==='hidden'||style.display==='none'||rect.width<=0||rect.height<=0)continue;
    let visible=true;
    let bounds:PaintBounds={left:rect.left,top:rect.top,right:rect.right,bottom:rect.bottom};
    let matrix=new DOMMatrix();
    for(let ancestor:HTMLElement|null=node;ancestor&&ancestor!==surface;ancestor=ancestor.parentElement){
      const computed=getComputedStyle(ancestor);
      if(computed.display==='none'||Number(computed.opacity)===0){visible=false;break;}
      if(computed.transform!=='none')matrix=new DOMMatrix(computed.transform).multiply(matrix);
    }
    if(!visible)continue;
    const shadow=node.style.boxShadow;
    if(shadow&&shadow!=='none'){
      const [x=0,y=0,blur=0,spread=0]=[...shadow.matchAll(/(-?[\d.]+)px/g)].map(match=>Number(match[1]));
      const padding=Math.max(0,blur*1.5+spread);
      const dx=matrix.a*x+matrix.c*y,dy=matrix.b*x+matrix.d*y;
      const ex=padding*(Math.abs(matrix.a)+Math.abs(matrix.c)),ey=padding*(Math.abs(matrix.b)+Math.abs(matrix.d));
      bounds={left:Math.min(bounds.left,rect.left+dx-ex),right:Math.max(bounds.right,rect.right+dx+ex),
        top:Math.min(bounds.top,rect.top+dy-ey),bottom:Math.max(bounds.bottom,rect.bottom+dy+ey)};
    }else if(node.hasAttribute('data-group'))continue;
    for(let ancestor=node.parentElement;ancestor&&ancestor!==surface;ancestor=ancestor.parentElement){
      if(!ancestor.classList.contains('visual-children'))continue;
      const computed=getComputedStyle(ancestor),clip=ancestor.getBoundingClientRect();
      if(computed.overflowX!=='visible'){bounds.left=Math.max(bounds.left,clip.left);bounds.right=Math.min(bounds.right,clip.right);}
      if(computed.overflowY!=='visible'){bounds.top=Math.max(bounds.top,clip.top);bounds.bottom=Math.min(bounds.bottom,clip.bottom);}
    }
    if(bounds.right<=bounds.left||bounds.bottom<=bounds.top)continue;
    const relative={left:bounds.left-origin.left,top:bounds.top-origin.top,right:bounds.right-origin.left,bottom:bounds.bottom-origin.top};
    union=union?{left:Math.min(union.left,relative.left),top:Math.min(union.top,relative.top),right:Math.max(union.right,relative.right),bottom:Math.max(union.bottom,relative.bottom)}:relative;
  }
  return union;
}

export function clearComponentVisual(host:HTMLElement){host.replaceChildren();}
export function fitComponentVisual(host:HTMLElement,viewport:HTMLElement,geometry:{width:number;height:number;content:HTMLElement},actual:boolean){
  const scale=actual?1:Math.min(1,Math.max(1,viewport.clientWidth-8)/geometry.width,Math.max(1,viewport.clientHeight-8)/geometry.height);
  geometry.content.style.transform='scale('+scale+')';
  host.style.width=geometry.width*scale+'px';
  host.style.height=geometry.height*scale+'px';
}
