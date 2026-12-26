import { t as translate } from "../../i18n/language";
import { formatBytes } from '../../core/format-bytes';
import { assetManifestIsCurrent,readDocumentAssetManifest } from './document-asset-manifest';
import { confirmation, requestConfirmation } from '../../ui/confirmation';
import {ResourceFolderTree,startResourceDrag,endResourceDrag} from '../../ui/ResourceFolderTree';
import {buildResourceFolders,folderPath,pathSegments,findResourceFolder,relativeResourceName,resourceNameDiagnostics,type FolderEdit} from '../../core/resource-folders';
import {readResourceFolders} from '../../api/resource-folders';
import { useEffect, useRef, useState, type MouseEvent, type KeyboardEvent, type DragEvent, type CSSProperties } from 'react';
import {Ellipsis, Upload} from 'lucide-react';
import {LibraryPopover} from '../../ui/LibraryPopover';
import { Button } from '../../ui/Button';
import type { components } from '../../api/schema.generated';
import { TextInput } from '../../ui/Inputs';
import type { ApiClient } from '../../api/api-client';
import { createDocumentCommand, prepareAssetUpload, prepareAssetImport, prepareAssetMetadata, prepareAssetDeletion, prepareAssetReplacement, type AssetUploadOperation } from '../../api/document-commands';
import { assetName, imageFormat, imageAssets, visibleAssets, selectAsset, maxAssets, maxDocumentBytes, groupOf, leafName, inGroup, type Asset, type SortKey } from './catalog';
export interface ImageLibraryContext {documentId:string;revision:number;scope:string;signal:AbortSignal;request:ApiClient;synchronize(revision:number):Promise<boolean>;editable?():boolean;navigateUsage?(target:components['schemas']['ImageAssetUsageTarget']):void}
type UsageReport=components['schemas']['ImageAssetUsageReport'];
type Mutation=ReturnType<typeof prepareAssetMetadata>|ReturnType<typeof createDocumentCommand>;
type Item={name:string;assetId:string;operation:AssetUploadOperation;state:'ready'|'pending'|'done'|'retry'|'error';message?:string};
const assetPath=(c:ImageLibraryContext,a?:Asset)=>'/api/v1/documents/'+encodeURIComponent(c.documentId)+'/assets'+(a?'/'+encodeURIComponent(a.id):'')+'?revision='+c.revision;
const errorText=(e:unknown)=>e instanceof Error?e.message:String(e);
export class ThumbnailCache {
  private entries=new Map<string,Promise<string>>();
  private running=0;
  private waiting:(()=>void)[]=[];
  private closed=false;
  private controller=new AbortController();
  get(a:Asset,c:ImageLibraryContext){
    const key=a.contentType+':'+a.sha256;
    const existing=this.entries.get(key);if(existing)return existing;
    const signal=AbortSignal.any([c.signal,this.controller.signal]);
    const task=new Promise<string>((resolve,reject)=>{
      const start=()=>{
        if(signal.aborted){reject(new DOMException('Cancelled','AbortError'));return;}
        this.running++;
        void (async()=>{
          let thumb=await c.request.readPng(assetPath(c,a)+'&thumbnail=true',{},signal);
          if(a.contentType==='image/svg+xml'&&a.isAnimated)thumb=await snapshotSvg(thumb,a,signal);
          if(signal.aborted||this.closed)throw new DOMException('Cancelled','AbortError');
          return URL.createObjectURL(thumb);
        })().then(resolve,reject).finally(()=>{this.running--;this.drain();});
      };
      this.waiting.push(start);this.drain();
    });
    this.entries.set(key,task);
    void task.catch(()=>{if(this.entries.get(key)===task)this.entries.delete(key);});
    return task;
  }
  retain(assets:Asset[]){
    const keep=new Set(assets.map(a=>a.contentType+':'+a.sha256));
    for(const [key,task] of this.entries){if(!keep.has(key)){this.entries.delete(key);void task.then(URL.revokeObjectURL,()=>{});}}
  }
  private drain(){while(this.running<4&&this.waiting.length)this.waiting.shift()?.();}
  dispose(){this.closed=true;this.controller.abort();for(const task of this.entries.values())void task.then(URL.revokeObjectURL,()=>{});this.entries.clear();this.drain();}
}
// The navigation signal owns the cache across the gallery and every picker.
const documentThumbnails=new WeakMap<AbortSignal,ThumbnailCache>();
export function sharedThumbnailCache(context:ImageLibraryContext):ThumbnailCache {
  let cache=documentThumbnails.get(context.signal);
  if(!cache){
    cache=new ThumbnailCache();documentThumbnails.set(context.signal,cache);
    const owned=cache;
    if(context.signal.aborted)owned.dispose();
    else context.signal.addEventListener('abort',()=>owned.dispose(),{once:true});
  }
  return cache;
}
export async function readImageManifest(context:ImageLibraryContext):Promise<Asset[]>{
  const {assets}=await readDocumentAssetManifest(context);
  if(!context.signal.aborted&&assetManifestIsCurrent(context))sharedThumbnailCache(context).retain(assets);
  return assets;
}
async function snapshotSvg(blob:Blob,asset:Asset,signal:AbortSignal):Promise<Blob>{
  const url=URL.createObjectURL(blob);
  try{
    const img=new Image();
    const scale=Math.min(1,256/Math.max(Number(asset.width),Number(asset.height)));
    img.src=url;await img.decode();
    signal.throwIfAborted();
    const canvas=document.createElement('canvas');
    canvas.width=Math.max(1,Math.round(Number(asset.width)*scale));
    canvas.height=Math.max(1,Math.round(Number(asset.height)*scale));
    const ctx=canvas.getContext('2d');
    if(!ctx)throw Error(translate("Миниатюра недоступна"));
    ctx.drawImage(img,0,0,canvas.width,canvas.height);
    return await new Promise<Blob>((resolve,reject)=>canvas.toBlob(value=>value?resolve(value):reject(Error(translate("Миниатюра недоступна"))),'image/png'));
  }finally{URL.revokeObjectURL(url);}
}
export function Thumbnail({asset,context,cache}:{asset:Asset;context:ImageLibraryContext;cache:ThumbnailCache}){
  const element=useRef<HTMLSpanElement>(null);
  const [url,setUrl]=useState<string>(),[error,setError]=useState(false),[retry,setRetry]=useState(0);
  useEffect(()=>{
    let active=true;setUrl(undefined);setError(false);
    const target=element.current;if(!target)return;
    const observer=new IntersectionObserver(entries=>{
      if(!entries.some(e=>e.isIntersecting))return;
      observer.disconnect();
      void cache.get(asset,context).then(value=>{if(active)setUrl(value);},()=>{if(active)setError(true);});
    },{rootMargin:'100px'});
    observer.observe(target);return()=>{active=false;observer.disconnect();};
  },[asset.contentType,asset.sha256,context.scope,cache,retry]);
  return <span ref={element} className="asset-thumbnail">{url?<img alt="" src={url}/>:error?<span title={translate("Не удалось загрузить миниатюру")} onClick={e=>{e.stopPropagation();setRetry(v=>v+1);}}>{translate("Повторить")}</span>:<small>…</small>}</span>;
}
function ImagePreview({asset,context,close}:{asset:Asset;context:ImageLibraryContext;close():void}){
  const [url,setUrl]=useState<string>(),[error,setError]=useState(''),[zoom,setZoom]=useState<number|'fit'>('fit');
  const dialog=useRef<HTMLDialogElement>(null);
  useEffect(()=>{dialog.current?.showModal();},[]);
  useEffect(()=>{
    const controller=new AbortController();let objectUrl:string|undefined;
    void context.request.readPng(assetPath(context,asset),{},AbortSignal.any([context.signal,controller.signal])).then(blob=>{
      if(controller.signal.aborted)return;objectUrl=URL.createObjectURL(blob);setUrl(objectUrl);
    },e=>{if(!controller.signal.aborted)setError(errorText(e));});
    return()=>{controller.abort();if(objectUrl)URL.revokeObjectURL(objectUrl);};
  },[asset.sha256,context.scope]);
  return <dialog ref={dialog} className="asset-preview-dialog" onCancel={e=>{e.preventDefault();close();}}>
    <header className="asset-toolbar"><strong>{assetName(asset)}</strong><Button onClick={()=>setZoom('fit')}>{translate("Fit")}</Button><Button onClick={()=>setZoom(100)}>100%</Button><input aria-label={translate("Масштаб изображения")} type="range" min="10" max="300" value={zoom==='fit'?100:zoom} onChange={e=>setZoom(Number(e.currentTarget.value))}/><Button onClick={close}>{translate("Закрыть")}</Button></header>
    <div className="asset-preview-body">{error?<p role="alert">{error}</p>:url?<img alt={assetName(asset)} src={url} style={zoom==='fit'?{maxWidth:'100%',maxHeight:'100%',objectFit:'contain'}:{width:Number(asset.width)*zoom/100,height:Number(asset.height)*zoom/100,maxWidth:'none'}}/>:<p>{translate("Загрузка…")}</p>}</div>
  </dialog>;
}
export function ImageLibrary({context,active,canEdit,pick,allowed,insert,canInsert=false}:{context:ImageLibraryContext;active:boolean;canEdit:boolean;pick?:(id:string)=>void;allowed?:ReadonlySet<string>;insert?:(id:string)=>boolean;canInsert?:boolean}){
  const [items,setItems]=useState<Asset[]>([]),[loading,setLoading]=useState(false),[error,setError]=useState(''),[retry,setRetry]=useState(0);
  const [search,setSearch]=useState(''),[format,setFormat]=useState(''),[sort,setSort]=useState<SortKey>('added'),[descending,setDescending]=useState(false),[list,setList]=useState(false),[size,setSize]=useState(160);
  const [folderPaths,setFolderPaths]=useState<string[]>([]);
  const [group,setGroup]=useState(''),[collapsed,setCollapsed]=useState<Set<string>>(new Set()),[usageFilter,setUsageFilter]=useState<'all'|'used'|'unused'>('all');
  const [reports,setReports]=useState<Record<string,UsageReport>>({}),[usageBusy,setUsageBusy]=useState(false),[showUsages,setShowUsages]=useState(false);
  const [editRetry,setEditRetry]=useState<Mutation>(),[editBusy,setEditBusy]=useState(false),[editError,setEditError]=useState('');
  const [targetGroup,setTargetGroup]=useState('');
  const [selection,setSelection]=useState<Set<string>>(new Set()),anchor=useRef<string|null>(null);
  const [preview,setPreview]=useState<string|null>(null),[importOpen,setImportOpen]=useState(false),[mode,setMode]=useState<'Files'|'URL'|'SVG source'>('Files'),[source,setSource]=useState('');
  const [jobs,setJobs]=useState<Item[]>([]),[busy,setBusy]=useState(false);
  const importDialog=useRef<HTMLDialogElement>(null),replacementFile=useRef<HTMLInputElement>(null);
  const scope=useRef(context);scope.current=context;
  const thumbnails=sharedThumbnailCache(context);
  const importController=useRef<AbortController|null>(null);
  const preparing=useRef(false);
  useEffect(()=>()=>importController.current?.abort(),[]);
  useEffect(()=>{
    if(!active)return;
    const controller=new AbortController(),signal=AbortSignal.any([controller.signal,context.signal]);
    setLoading(true);setError('');
    void Promise.all([readImageManifest(context),readResourceFolders(context.request,'/api/v1/documents/'+encodeURIComponent(context.documentId),context.revision,'images',signal)]).then(([assets,folders])=>{
      if(signal.aborted)return;
      setItems(assets);setFolderPaths(folders);setGroup(old=>findResourceFolder(buildResourceFolders(imageAssets(assets).map(a=>({id:a.id,name:assetName(a)})),'images',folders),pathSegments(old))?old:'');const ids=new Set(assets.map(a=>a.id));
      setSelection(old=>new Set([...old].filter(id=>ids.has(id))));
    }).catch(e=>{if(!signal.aborted)setError(errorText(e));}).finally(()=>{if(!signal.aborted)setLoading(false);});
    return()=>controller.abort();
  },[active,context.scope,context.revision,retry]);
  useEffect(()=>{
    const dialog=importDialog.current;
    if(!dialog||!importOpen||!active||!canEdit)return;
    dialog.showModal();
    return ()=>{
      if(confirmation.getSnapshot()?.container===dialog)confirmation.cancel();
      dialog.close();
    };
  },[importOpen,active,canEdit]);
  const images=imageAssets(items),namedImages=images.map(a=>({id:a.id,name:assetName(a)})),tree=buildResourceFolders(namedImages,'images',folderPaths),visible=visibleAssets(items,search,format,sort,descending)
    .filter(a=>inGroup(a,group)&&(usageFilter==='all'||(usageFilter==='used'?(reports[a.id]?.usages.length??0)>0:reports[a.id]?.complete===true&&!reports[a.id]?.usages.length))),ids=visible.map(a=>a.id),selected=images.filter(a=>selection.has(a.id)),single=selected.length===1?selected[0]:undefined;
  const singleReport=single?reports[single.id]:undefined;
  const nameDiagnostics=resourceNameDiagnostics(namedImages,'images',folderPaths);
  useEffect(()=>{setReports({});setShowUsages(false);setUsageFilter('all');},[context.revision]);
  useEffect(()=>{if(!active||!single)return;const controller=new AbortController();void readUsage(single.id,controller.signal).then(report=>{if(!controller.signal.aborted)setReports(old=>({...old,[single.id]:report}));},()=>{});return()=>controller.abort();},[active,single?.id,context.revision]);
  async function readUsage(id:string,signal:AbortSignal=context.signal):Promise<UsageReport>{
    return await context.request('/api/v1/documents/'+encodeURIComponent(context.documentId)+'/assets/'+encodeURIComponent(id)+'/usages?revision='+context.revision,{},AbortSignal.any([signal,context.signal])) as UsageReport;
  }
  async function filterUsages(filter:'used'|'unused'){
    const original=context.revision;setUsageBusy(true);setEditError('');
    try{
      const data:Record<string,UsageReport>={};
      for(const a of images){if(context.signal.aborted||scope.current.revision!==original)return;data[a.id]=await readUsage(a.id);}
      if(scope.current.revision===original&&!context.signal.aborted){setReports(data);setUsageFilter(filter);}
    }catch(e){if(!context.signal.aborted)setEditError(errorText(e));}finally{setUsageBusy(false);}
  }
  async function mutate(op:Mutation){
    if(!canEdit||editBusy||busy||preparing.current)return;
    setEditBusy(true);setEditError('');
    try{
      const result=await op.execute({request:context.request,signal:context.signal,isCurrent:()=>!context.signal.aborted&&scope.current.scope===context.scope,synchronize:ack=>context.synchronize(ack.revision)});
      if(result.kind==='confirmed'&&result.synchronization==='synced'){setEditRetry(undefined);setRetry(v=>v+1);}
      else if(result.kind==='confirmed'||result.kind==='uncertain'){setEditRetry(op);setEditError(translate("Повторите подтверждение операции."));}
      else {setEditRetry(undefined);setEditError('error' in result?errorText(result.error):translate("Операция отклонена"));}
    }catch(e){setEditError(errorText(e));setEditRetry(op);}finally{setEditBusy(false);}
  }
  function rename(names:Record<string,string>){
    if(!Object.keys(names).length||!canEdit||editRetry)return;
    void mutate(prepareAssetMetadata(context.documentId,context.revision,names));
  }
  function editFolder(operation:FolderEdit){
    if(!canEdit||editBusy||busy||editRetry)return;
    void mutate(createDocumentCommand(context.documentId,'edit-resource-folders',{...operation,kind:'images',expectedRevision:context.revision}));
  }
  function dragAsset(event:DragEvent,a:Asset){
    const dragged=selection.has(a.id)?[...selection]:[a.id];
    startResourceDrag(event,{scope:context.scope,kind:'images',ids:dragged},dragged.length===1?assetName(a):dragged.length+translate(" изображений"));
  }
  async function removeSelected(){
    if(!canEdit||editBusy||busy||editRetry||preparing.current||!selected.length)return;
    const original=context.revision;setEditError('');setEditBusy(true);
    let allowed:string[]=[];
    try{
      const data:Record<string,UsageReport>={};
      for(const a of selected){if(context.signal.aborted||scope.current.revision!==original)return;data[a.id]=await readUsage(a.id);}
      if(context.signal.aborted||scope.current.revision!==original)return;
      setReports(old=>({...old,...data}));allowed=selected.filter(a=>data[a.id]?.complete===true&&!data[a.id]?.usages.length).map(a=>a.id);
      if(!allowed.length){setShowUsages(true);setEditError(translate("Нет изображений с подтверждённым отсутствием зависимостей."));return;}
      if(!(await requestConfirmation(translate("Удалить ")+allowed.length+translate(" из ")+selected.length+translate(" выбранных изображений?\nБудут удалены только ресурсы без подтверждённых зависимостей."),{action:translate("Удалить")})))return;
    }catch(e){setEditError(errorText(e));return;}finally{setEditBusy(false);}
    if(allowed.length&&!context.signal.aborted&&scope.current.revision===original)void mutate(prepareAssetDeletion(context.documentId,original,allowed));
  }
  async function replace(a:Asset,file:File){
    try{
      const original=context.revision,report=await readUsage(a.id);
      if(context.signal.aborted||scope.current.revision!==original)return;
      if(await requestConfirmation(translate("Заменить содержимое?\nИзменение затронет ")+report.usages.length+translate(" известных ссылок")+(report.complete?'':translate("; внешние использования могут быть не учтены"))+'.',{action:translate("Заменить")})&&!context.signal.aborted&&scope.current.revision===original)
        void mutate(prepareAssetReplacement(context.documentId,original,a.id,file));
    }catch(e){setEditError(errorText(e));}
  }
  const previewAsset=images.find(a=>a.id===preview);
  const bytes=items.reduce((sum,a)=>sum+Number(a.byteLength),0);
  function resetFilters(){setGroup('');setUsageFilter('all');setSearch('');setFormat('');setSort('added');setDescending(false);}
  function choose(e:MouseEvent,id:string){setSelection(old=>selectAsset(old,ids,id,anchor.current,e.shiftKey,e.ctrlKey||e.metaKey));if(!e.shiftKey)anchor.current=id;}
  function keys(e:KeyboardEvent){if((e.target as HTMLElement).closest('input,textarea,select,[contenteditable=true],dialog,.resource-folder-tree,.library-popover')||e.currentTarget.querySelector('.library-popover:popover-open'))return;if(e.key==='Delete'&&canEdit){e.preventDefault();void removeSelected();}else if(e.key==='Escape'){setSelection(new Set());anchor.current=null;}else if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='a'){e.preventDefault();setSelection(new Set(ids));}}
  async function runJobs(next:Item[]){
    if(busy||!canEdit||importController.current)return;
    const controller=new AbortController();importController.current=controller;
    setBusy(true);setJobs([...next]);
    const original=context.scope,signal=AbortSignal.any([controller.signal,context.signal]);
    const visible=()=>!context.signal.aborted&&scope.current.scope===original;
    const current=()=>visible()&&!signal.aborted&&scope.current.editable?.()!==false;
    try{
      for(const item of next){
        if(!current())return;if(item.state!=='ready'&&item.state!=='retry')continue;
        item.state='pending';setJobs([...next]);
        try{
          const result=await item.operation.execute({request:context.request,signal,isCurrent:current,validate:ack=>{if(!ack.affectedIds.includes(item.assetId))throw Error(translate("Некорректное подтверждение загрузки"));},synchronize:ack=>context.synchronize(ack.revision)});
          if(result.kind==='confirmed'&&result.synchronization==='synced'){item.state='done';item.message=undefined;}
          else if(result.kind==='confirmed'||result.kind==='uncertain'){item.state='retry';item.message=translate("Повторите подтверждение операции.");}
          else {item.state='error';item.message='error' in result?errorText(result.error):translate("Импорт отклонён");}
        }catch(e){item.state='retry';item.message=errorText(e);}
        if(visible())setJobs([...next]);
      }
    }finally{if(importController.current===controller)importController.current=null;if(visible()){setBusy(false);setRetry(v=>v+1);}}
  }
  async function files(files:FileList|File[],destination=targetGroup){
    if(!canEdit||busy||editBusy||editRetry||preparing.current||!files.length)return;
    preparing.current=true;
    setImportOpen(true);setMode('Files');setTargetGroup(destination);
    try{
    const next:Item[]=[];const known=new Map(images.map(a=>[a.sha256.toLowerCase(),a.id]));
    for(const file of Array.from(files)){
      if(context.signal.aborted)return;
      let hash:string|undefined;
      if(file.size<=5*1024*1024&&crypto.subtle){hash=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',await file.arrayBuffer())),b=>b.toString(16).padStart(2,'0')).join('');
        const existing=known.get(hash);
        if(existing){
          const dialog=importDialog.current;
          if(!dialog||context.signal.aborted)return;
          const copy=await requestConfirmation(translate("Такое изображение уже есть. Импортировать отдельную копию?"),{
            container:dialog,action:translate("Создать копию"),cancelLabel:translate("Использовать существующее"),destructive:false
          });
          if(!dialog.open||context.signal.aborted||scope.current.editable?.()===false)return;
          if(!copy){setSelection(new Set([existing]));continue;}
        }
      }
      if(context.signal.aborted||scope.current.editable?.()===false)return;
      const assetId=crypto.randomUUID();if(hash)known.set(hash,assetId);next.push({name:file.name,assetId,state:'ready',operation:prepareAssetUpload(context.documentId,assetId,file,undefined,file.type||({'apng':'image/apng','png':'image/png','jpg':'image/jpeg','jpeg':'image/jpeg','webp':'image/webp','gif':'image/gif','svg':'image/svg+xml'} as Record<string,string>)[file.name.split('.').at(-1)?.toLowerCase()??'']||'application/octet-stream',(destination?destination+'/':'')+file.name.replace(/\.[^.]+$/,''))});
    }
    if(next.length)void runJobs(next);
    }catch(e){if(!context.signal.aborted)setEditError(errorText(e));}finally{preparing.current=false;}
  }
  function importSource(){
    const value=source.trim();if(!value||!canEdit||busy||editBusy||editRetry||preparing.current)return;
    const id=crypto.randomUUID();
    const operation=mode==='URL'?prepareAssetImport(context.documentId,id,value,undefined,targetGroup?targetGroup+'/'+(value.split('/').at(-1)?.split('?')[0]?.replace(/\.[^.]+$/,'')||'Image'):undefined):prepareAssetUpload(context.documentId,id,new Blob([value],{type:'image/svg+xml'}),undefined,undefined,(targetGroup?targetGroup+'/':'')+'SVG');
    void runJobs([{name:mode,assetId:id,state:'ready',operation}]);
  }
  async function download(a:Asset){
    try{
      const blob=await context.request.readPng(assetPath(context,a),{},context.signal);
      if(context.signal.aborted)return;
      const url=URL.createObjectURL(blob),link=document.createElement('a');
      link.href=url;link.download=leafName(a)+'.'+(a.contentType==='image/jpeg'?'jpg':imageFormat(a).toLowerCase());link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
    }catch(e){if(!context.signal.aborted)setError(errorText(e));}
  }
  const info=(a:Asset)=><><strong title={assetName(a)}>{relativeResourceName(assetName(a),'images',pathSegments(group))}</strong>{nameDiagnostics.has(a.id)&&<small role="status" title={nameDiagnostics.get(a.id)}>{translate("Конфликт пути")}</small>}<small>{imageFormat(a)} · {a.width} × {a.height}{a.isAnimated?translate(" · Animation"):''}</small></>;
  return <section id={pick?undefined:"image-workspace"} className="token-workspace image-workspace" aria-label={translate("Изображения")} hidden={!active} onKeyDown={keys}
    onPaste={e=>{if(!(e.target as HTMLElement).closest('input,textarea,[contenteditable=true]')&&canEdit&&!busy&&e.clipboardData.files.length){e.preventDefault();void files(e.clipboardData.files,group);}}}>
    <h2 className="visually-hidden">{translate("Изображения")}</h2>
    <header className="asset-toolbar library-toolbar">
      <Button className="primary-action" disabled={!canEdit||busy} onClick={()=>{setTargetGroup(group);setImportOpen(true);}}><Upload size={15}/>{translate("Импортировать")}</Button>
      <TextInput aria-label={translate("Поиск изображений")} placeholder={translate("Поиск изображений")} value={search} onChange={e=>setSearch(e.currentTarget.value)}/>
      <select aria-label={translate("Использование")} value={usageFilter} disabled={usageBusy} onChange={e=>{const value=e.currentTarget.value;if(value==='all')setUsageFilter('all');else if(value==='used'||value==='unused')void filterUsages(value);}}>
        <option value="all">{translate("Использование: все")}</option><option value="used">{translate("Используемые")}</option><option value="unused">{translate("Неиспользуемые")}</option>
      </select>
      <select aria-label={translate("Формат")} value={format} onChange={e=>setFormat(e.currentTarget.value)}><option value="">{translate("Все форматы")}</option>{[...new Set(images.map(a=>a.contentType))].sort().map(f=><option key={f} value={f}>{imageFormat(images.find(a=>a.contentType===f)!)}</option>)}</select>
      <select aria-label={translate("Сортировка")} value={sort+':'+descending} onChange={e=>{const [key,reverse]=e.currentTarget.value.split(':');setSort(key as SortKey);setDescending(reverse==='true');}}>
        {([['added',translate("Сначала старые"),translate("Сначала новые")],['name',translate("Имя: А → Я"),translate("Имя: Я → А")],['size',translate("Размер файла ↑"),translate("Размер файла ↓")],['format',translate("Формат ↑"),translate("Формат ↓")],['width',translate("Ширина ↑"),translate("Ширина ↓")],['height',translate("Высота ↑"),translate("Высота ↓")]] as const).flatMap(([key,asc,desc])=>[<option key={key+':false'} value={key+':false'}>{asc}</option>,<option key={key+':true'} value={key+':true'}>{desc}</option>])}
      </select>
      <label className="asset-thumbnail-size">{translate("Размер миниатюр ")}<input type="range" aria-label={translate("Размер миниатюр")} min="100" max="260" value={size} onChange={e=>setSize(Number(e.currentTarget.value))}/></label>
      <select aria-label={translate("Вид")} value={list?'list':'grid'} onChange={e=>setList(e.currentTarget.value==='list')}><option value="grid">{translate("Сетка")}</option><option value="list">{translate("Список")}</option></select>
      <span className="library-toolbar-spacer"/>
      <LibraryPopover label={translate("Управление изображениями")} trigger={<Ellipsis size={16}/>}>
        {close=><><Button onClick={()=>{close();resetFilters();}}>{translate("Сбросить фильтры")}</Button><hr/>
          <div className="asset-quota"><strong>{translate("Хранилище документа")}</strong><small>{images.length}{translate(" изображений · ")}{items.length}/{maxAssets}{translate(" ресурсов")}</small><small>{formatBytes(bytes)}{translate(" / 64 МиБ")}</small><meter aria-label={translate("Квота ресурсов")} max={maxDocumentBytes} value={bytes}/></div>
        </>}
      </LibraryPopover>
    </header>
    {(bytes>=maxDocumentBytes*.9||items.length>=maxAssets*.9)&&<small className="asset-quota-warning" role="status">{translate("Хранилище почти заполнено: ")}{items.length}/{maxAssets}{translate(" ресурсов · ")}{formatBytes(bytes)}{translate(" / 64 МиБ")}</small>}
    {editError&&<p role="alert">{editError} {editRetry&&<Button disabled={editBusy||!canEdit} onClick={()=>void mutate(editRetry)}>{translate("Повторить")}</Button>}</p>}{error&&<p role="alert">{error} <Button onClick={()=>setRetry(v=>v+1)}>{translate("Повторить")}</Button></p>}{loading&&<small role="status">{translate("Обновление каталога…")}</small>}
    <div className="token-workspace-grid">
      <aside className="asset-side">
      <ResourceFolderTree tree={tree} group={pathSegments(group)} collapsed={collapsed}
        toggle={key=>setCollapsed(old=>{const next=new Set(old);if(next.has(key))next.delete(key);else next.add(key);return next;})}
        select={parts=>{setGroup(folderPath(parts));setSelection(new Set());anchor.current=null;}}
        rootLabel={translate("Все изображения")} kind="images" scope={context.scope} readOnly={!canEdit||busy||editBusy||!!editRetry}
        items={namedImages} explicitPaths={folderPaths} edit={editFolder}
        importFiles={(incoming,parts)=>void files(incoming,folderPath(parts))}/></aside>
      <div className="asset-gallery" tabIndex={0} aria-label={translate("Галерея изображений")} onDragOver={e=>{if(canEdit&&!busy&&e.dataTransfer.types.includes('Files'))e.preventDefault();}} onDrop={e=>{if(canEdit&&!busy&&e.dataTransfer.files.length){e.preventDefault();files(e.dataTransfer.files,group);}}}>
        {!visible.length&&!loading?<div className="asset-empty"><strong>{images.length?translate("Изображения не найдены"):translate("В документе ещё нет изображений")}</strong>{canEdit&&!images.length&&<Button onClick={()=>{setTargetGroup(group);setImportOpen(true);}}>{translate("Импортировать или перетащить файлы сюда")}</Button>}</div>:
        list?<table className="asset-list" style={{'--asset-list-thumbnail-width':size/2+'px'} as CSSProperties}><thead><tr>{[translate("Миниатюра"),translate("Имя"),translate("Папка"),translate("Формат"),translate("Размеры"),translate("Размер файла")].map(h=><th key={h}>{h}</th>)}</tr></thead><tbody>{visible.map(a=><tr key={a.id} draggable={canEdit&&!editBusy&&!busy&&!editRetry} onDragStart={e=>dragAsset(e,a)} onDragEnd={endResourceDrag} aria-selected={selection.has(a.id)} onClick={e=>choose(e,a.id)} onDoubleClick={()=>setPreview(a.id)}><td><Thumbnail asset={a} context={context} cache={thumbnails}/></td><td><button type="button" title={assetName(a)} onClick={e=>{e.stopPropagation();choose(e,a.id);}}>{relativeResourceName(assetName(a),'images',pathSegments(group))}</button></td><td>{groupOf(a)||'—'}</td><td>{imageFormat(a)}</td><td>{a.width} × {a.height}</td><td>{formatBytes(Number(a.byteLength))}</td></tr>)}</tbody></table>:
        <div className="asset-grid" style={{gridTemplateColumns:'repeat(auto-fill,minmax('+size+'px,1fr))'}}>{visible.map(a=><button type="button" key={a.id} className="asset-card" data-asset-id={a.id} draggable={canEdit&&!editBusy&&!busy&&!editRetry} onDragStart={e=>dragAsset(e,a)} onDragEnd={endResourceDrag} aria-pressed={selection.has(a.id)} onClick={e=>choose(e,a.id)} onDoubleClick={()=>setPreview(a.id)}><Thumbnail asset={a} context={context} cache={thumbnails}/>{info(a)}</button>)}</div>}
      </div>
      <aside className="asset-side asset-properties" aria-label={translate("Свойства изображения")}>
        <div className="asset-properties-heading"><strong>{translate("Свойства")}</strong>{selected.length>0&&<LibraryPopover label={translate("Действия с выбранными изображениями")} trigger={<Ellipsis size={16}/>}>
          {close=><>
            {single&&<><Button onClick={()=>{close();void download(single);}}>{translate("Скачать оригинал")}</Button>
              {canEdit&&<Button disabled={editBusy||busy||!!editRetry} onClick={()=>{close();replacementFile.current?.click();}}>{translate("Заменить содержимое")}</Button>}
              <Button onClick={()=>{close();void navigator.clipboard.writeText(single.id);}}>{translate("Копировать Asset ID")}</Button>
            </>}
            {canEdit&&<Button disabled={editBusy||busy||!!editRetry} onClick={()=>{close();void removeSelected();}}>{translate("Удалить")}</Button>}
          </>}
        </LibraryPopover>}</div>
        {single?<><div className="asset-name"><label>{translate("Имя")}{canEdit?<TextInput key={single.id+assetName(single)} defaultValue={assetName(single)} disabled={editBusy||!!editRetry} onBlur={e=>{const next=e.currentTarget.value.trim();if(next&&next!==assetName(single))rename({[single.id]:next});}} onKeyDown={e=>{if(e.key==='Enter')e.currentTarget.blur();if(e.key==='Escape'){e.currentTarget.value=assetName(single);e.currentTarget.blur();}}}/>:<strong>{assetName(single)}</strong>}</label></div>
          <dl><dt>{translate("Папка")}</dt><dd>{groupOf(single)||translate("Все изображения")}</dd>
            {nameDiagnostics.has(single.id)&&<><dt>{translate("Диагностика")}</dt><dd role="alert">{nameDiagnostics.get(single.id)}</dd></>}
            <dt>{translate("Формат")}</dt><dd>{imageFormat(single)}</dd><dt>{translate("Размеры")}</dt><dd>{single.width} × {single.height} px</dd>
            <dt>{translate("Размер файла")}</dt><dd>{formatBytes(Number(single.byteLength))}</dd><dt>{translate("Анимация")}</dt><dd>{single.isAnimated?translate("Да"):single.isAnimated===false?translate("Нет"):translate("Не определена")}</dd>
          </dl>
          {pick&&<Button className="primary-action" disabled={!!allowed&&!allowed.has(single.id)} onClick={()=>pick(single.id)}>{translate("Выбрать изображение")}</Button>}
          {!pick&&insert&&canEdit&&<Button className="primary-action" disabled={!canInsert||busy||editBusy||!!editRetry} onClick={()=>{if(!insert(single.id))setEditError(translate("Выберите редактируемый экран для вставки изображения."));}}>{translate("Вставить на холст")}</Button>}
          <Button onClick={()=>setPreview(single.id)}>{translate("Открыть изображение")}</Button>
          <Button aria-label={translate("Найти использования")} aria-expanded={showUsages} onClick={()=>setShowUsages(v=>!v)}>{translate("Использования · ")}{singleReport?singleReport.usages.length+(singleReport.complete?'':'+'):'…'}</Button>
          {showUsages&&singleReport&&<><small>{singleReport.complete?translate("Сохранённые ссылки"):translate("Неполный список: возможны динамические ссылки")}</small><ul>{singleReport.usages.map((u,i)=><li key={i}>{u.label} · {u.kind} {u.property} {singleReport.targets?.[i]&&(singleReport.targets[i]?.nodeId||singleReport.targets[i]?.datasetId)&&!pick&&<Button onClick={()=>context.navigateUsage?.(singleReport.targets[i]!)}>{translate("Перейти")}</Button>}</li>)}</ul></>}
          {canEdit&&<input hidden ref={replacementFile} aria-label={translate("Заменить содержимое")} disabled={editBusy||busy||!!editRetry} type="file" accept="image/*,.apng,.svg" onChange={e=>{const file=e.currentTarget.files?.[0];if(file)void replace(single,file);e.currentTarget.value='';}}/>}
        </>:selected.length?<p>{selected.length}{translate(" изображений · ")}{formatBytes(selected.reduce((sum,a)=>sum+Number(a.byteLength),0))}</p>:<p>{translate("Выберите изображение")}</p>}
      </aside>
    </div>
    <dialog ref={importDialog} className="asset-import-dialog" onCancel={e=>{
      // A file chooser's cancel event bubbles; only Escape on this dialog should close it.
      if(e.target!==e.currentTarget)return;
      e.preventDefault();setImportOpen(false);
    }}>
      <header className="asset-toolbar"><h2>{translate("Импорт изображений")}</h2><Button onClick={()=>setImportOpen(false)}>{translate("Закрыть")}</Button>{busy&&<Button onClick={()=>importController.current?.abort()}>{translate("Отменить загрузку")}</Button>}</header>
      <label>{translate("Целевая папка ")}<TextInput value={targetGroup} disabled={busy} onChange={e=>setTargetGroup(e.currentTarget.value)}/></label>
      <div className="asset-toolbar">{(['Files','URL','SVG source'] as const).map(m=><Button key={m} disabled={busy} aria-pressed={mode===m} onClick={()=>{setMode(m);setSource('');}}>{translate(m)}</Button>)}</div>
      {mode==='Files'?<div className="asset-empty" onDragOver={e=>e.preventDefault()} onDrop={e=>{e.preventDefault();files(e.dataTransfer.files);}}><label>{translate("Выбрать или перетащить файлы")}<input type="file" multiple accept="image/png,image/apng,image/jpeg,image/gif,image/webp,image/svg+xml,.apng" disabled={busy||!canEdit} onChange={e=>{if(e.currentTarget.files)files(e.currentTarget.files);e.currentTarget.value='';}}/></label></div>:<><textarea aria-label={translate(mode)} rows={mode==='URL'?2:8} value={source} disabled={busy} onChange={e=>setSource(e.currentTarget.value)}/><Button disabled={!canEdit||busy||!source.trim()} onClick={importSource}>{translate("Импортировать")}</Button></>}
      <ul aria-label={translate("Результаты импорта")}>{jobs.map(job=><li data-upload-status={job.state} key={job.operation.commandId}>{job.name}: {({ready:translate("Ожидание"),pending:translate("Загрузка"),done:translate("Импортировано"),retry:translate("Требуется повтор"),error:translate("Ошибка")})[job.state]} {job.message}</li>)}</ul>
      {jobs.some(j=>j.state==='retry'||j.state==='ready')&&<Button disabled={busy||!canEdit} onClick={()=>void runJobs(jobs)}>{translate("Повторить неподтверждённые операции")}</Button>}
    </dialog>
    {active&&previewAsset&&<ImagePreview key={previewAsset.sha256} asset={previewAsset} context={context} close={()=>setPreview(null)}/>}
  </section>;
}
