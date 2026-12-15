import { useEffect, useRef, useState, type MouseEvent, type KeyboardEvent } from 'react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import type { ApiClient } from '../../api/api-client';
import { prepareAssetUpload, prepareAssetImport, type AssetUploadOperation } from '../../api/document-commands';
import { assetName, imageFormat, imageAssets, visibleAssets, selectAsset, formatBytes, maxAssets, maxDocumentBytes, type Asset, type SortKey } from './catalog';
export interface ImageLibraryContext {documentId:string;revision:number;scope:string;signal:AbortSignal;request:ApiClient;synchronize(revision:number):Promise<boolean>}
type Item={name:string;operation:AssetUploadOperation;state:'ready'|'pending'|'done'|'retry'|'error';message?:string};
const assetPath=(c:ImageLibraryContext,a?:Asset)=>'/api/v1/documents/'+encodeURIComponent(c.documentId)+'/assets'+(a?'/'+encodeURIComponent(a.id):'')+'?revision='+c.revision;
const errorText=(e:unknown)=>e instanceof Error?e.message:String(e);
class ThumbnailCache {
  private entries=new Map<string,Promise<string>>();
  private running=0;
  private waiting:(()=>void)[]=[];
  private closed=false;
  private controller=new AbortController();
  get(a:Asset,c:ImageLibraryContext){
    const key=a.sha256;
    const existing=this.entries.get(key);if(existing)return existing;
    const signal=AbortSignal.any([c.signal,this.controller.signal]);
    const task=new Promise<string>((resolve,reject)=>{
      const start=()=>{
        if(signal.aborted){reject(new DOMException('Cancelled','AbortError'));return;}
        this.running++;
        void (async()=>{
          const blob=await c.request.readPng(assetPath(c,a),{},signal);
          let thumb=blob;
          if(a.contentType!=='image/svg+xml'){
            const bitmap=await createImageBitmap(blob);
            try{
              const scale=Math.min(1,256/Math.max(bitmap.width,bitmap.height));
              const canvas=document.createElement('canvas');
              canvas.width=Math.max(1,Math.round(bitmap.width*scale));canvas.height=Math.max(1,Math.round(bitmap.height*scale));
              const ctx=canvas.getContext('2d');if(!ctx)throw new Error('Миниатюра недоступна');
              ctx.drawImage(bitmap,0,0,canvas.width,canvas.height);
              thumb=await new Promise<Blob>((ok,no)=>canvas.toBlob(b=>b?ok(b):no(new Error('Миниатюра недоступна')),'image/png'));
            }finally{bitmap.close();}
          }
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
  private drain(){while(this.running<4&&this.waiting.length)this.waiting.shift()?.();}
  dispose(){this.closed=true;this.controller.abort();for(const task of this.entries.values())void task.then(URL.revokeObjectURL,()=>{});this.entries.clear();this.drain();}
}
function Thumbnail({asset,context,cache}:{asset:Asset;context:ImageLibraryContext;cache:ThumbnailCache}){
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
  },[asset.sha256,context.scope,cache,retry]);
  return <span ref={element} className="asset-thumbnail">{url?<img alt="" src={url}/>:error?<span title="Не удалось загрузить миниатюру" onClick={e=>{e.stopPropagation();setRetry(v=>v+1);}}>Повторить</span>:<small>…</small>}</span>;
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
    <header className="asset-toolbar"><strong>{assetName(asset)}</strong><Button onClick={()=>setZoom('fit')}>Fit</Button><Button onClick={()=>setZoom(100)}>100%</Button><input aria-label="Масштаб изображения" type="range" min="10" max="300" value={zoom==='fit'?100:zoom} onChange={e=>setZoom(Number(e.currentTarget.value))}/><Button onClick={close}>Закрыть</Button></header>
    <div className="asset-preview-body">{error?<p role="alert">{error}</p>:url?<img alt={assetName(asset)} src={url} style={zoom==='fit'?{maxWidth:'100%',maxHeight:'100%',objectFit:'contain'}:{width:Number(asset.width)*zoom/100,height:Number(asset.height)*zoom/100,maxWidth:'none'}}/>:<p>Загрузка…</p>}</div>
  </dialog>;
}
export function ImageLibrary({context,active,canEdit}:{context:ImageLibraryContext;active:boolean;canEdit:boolean}){
  const [items,setItems]=useState<Asset[]>([]),[loading,setLoading]=useState(false),[error,setError]=useState(''),[retry,setRetry]=useState(0);
  const [search,setSearch]=useState(''),[format,setFormat]=useState(''),[sort,setSort]=useState<SortKey>('added'),[descending,setDescending]=useState(false),[list,setList]=useState(false),[size,setSize]=useState(160);
  const [selection,setSelection]=useState<Set<string>>(new Set()),anchor=useRef<string|null>(null);
  const [preview,setPreview]=useState<string|null>(null),[importOpen,setImportOpen]=useState(false),[mode,setMode]=useState<'Files'|'URL'|'SVG source'>('Files'),[source,setSource]=useState('');
  const [jobs,setJobs]=useState<Item[]>([]),[busy,setBusy]=useState(false);
  const importDialog=useRef<HTMLDialogElement>(null);
  const scope=useRef(context);scope.current=context;
  const cache=useRef<ThumbnailCache|null>(null);if(!cache.current)cache.current=new ThumbnailCache();
  const thumbnails=cache.current;
  useEffect(()=>()=>thumbnails.dispose(),[thumbnails]);
  useEffect(()=>{
    if(!active)return;
    const controller=new AbortController(),signal=AbortSignal.any([controller.signal,context.signal]);
    setLoading(true);setError('');
    void context.request(assetPath(context),{},signal).then(raw=>{
      if(signal.aborted)return;
      const response=raw as {documentId:string;revision:number;assets:Asset[]};
      if(response.documentId.toLowerCase()!==context.documentId.toLowerCase()||Number(response.revision)!==context.revision||!Array.isArray(response.assets))throw new Error('Некорректный каталог ресурсов');
      setItems(response.assets);const ids=new Set(response.assets.map(a=>a.id));
      setSelection(old=>new Set([...old].filter(id=>ids.has(id))));
    }).catch(e=>{if(!signal.aborted)setError(errorText(e));}).finally(()=>{if(!signal.aborted)setLoading(false);});
    return()=>controller.abort();
  },[active,context.scope,context.revision,retry]);
  useEffect(()=>{if(importOpen&&active&&canEdit)importDialog.current?.showModal();else importDialog.current?.close();},[importOpen,active,canEdit]);
  const images=imageAssets(items),visible=visibleAssets(items,search,format,sort,descending),ids=visible.map(a=>a.id),selected=images.filter(a=>selection.has(a.id)),single=selected.length===1?selected[0]:undefined;
  const previewAsset=images.find(a=>a.id===preview);
  const bytes=items.reduce((sum,a)=>sum+Number(a.byteLength),0);
  function choose(e:MouseEvent,id:string){setSelection(old=>selectAsset(old,ids,id,anchor.current,e.shiftKey,e.ctrlKey||e.metaKey));if(!e.shiftKey)anchor.current=id;}
  function keys(e:KeyboardEvent){if((e.target as HTMLElement).closest('input,textarea,select,[contenteditable=true],dialog'))return;if(e.key==='Escape'){setSelection(new Set());anchor.current=null;}else if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='a'){e.preventDefault();setSelection(new Set(ids));}}
  async function runJobs(next:Item[]){
    if(busy||!canEdit)return;
    setBusy(true);setJobs([...next]);
    const original=context.scope,signal=context.signal;
    const current=()=>!signal.aborted&&scope.current.scope===original;
    try{
      for(const item of next){
        if(!current())return;if(item.state!=='ready'&&item.state!=='retry')continue;
        item.state='pending';setJobs([...next]);
        try{
          const result=await item.operation.execute({request:context.request,signal,isCurrent:current,synchronize:ack=>context.synchronize(ack.revision)});
          if(result.kind==='confirmed'&&result.synchronization==='synced'){item.state='done';item.message=undefined;}
          else if(result.kind==='confirmed'||result.kind==='uncertain'){item.state='retry';item.message='Повторите подтверждение операции.';}
          else {item.state='error';item.message='error' in result?errorText(result.error):'Импорт отклонён';}
        }catch(e){item.state='retry';item.message=errorText(e);}
        if(current())setJobs([...next]);
      }
    }finally{if(current()){setBusy(false);setRetry(v=>v+1);}}
  }
  function files(files:FileList|File[]){
    if(!canEdit||busy||!files.length)return;
    setImportOpen(true);setMode('Files');
    const next=Array.from(files).map(file=>({name:file.name,state:'ready' as const,operation:prepareAssetUpload(context.documentId,crypto.randomUUID(),file,undefined,file.type||(file.name.toLowerCase().endsWith('.apng')?'image/apng':'application/octet-stream'))}));
    void runJobs(next);
  }
  function importSource(){
    const value=source.trim();if(!value||!canEdit||busy)return;
    const id=crypto.randomUUID();
    const operation=mode==='URL'?prepareAssetImport(context.documentId,id,value):prepareAssetUpload(context.documentId,id,new Blob([value],{type:'image/svg+xml'}));
    void runJobs([{name:mode,state:'ready',operation}]);
  }
  async function download(a:Asset){
    try{
      const blob=await context.request.readPng(assetPath(context,a),{},context.signal);
      if(context.signal.aborted)return;
      const url=URL.createObjectURL(blob),link=document.createElement('a');
      link.href=url;link.download=assetName(a)+'.'+(a.contentType==='image/jpeg'?'jpg':imageFormat(a).toLowerCase());link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
    }catch(e){if(!context.signal.aborted)setError(errorText(e));}
  }
  const info=(a:Asset)=><><strong>{assetName(a)}</strong><small>{imageFormat(a)} · {a.width} × {a.height}</small></>;
  return <section id="image-workspace" className="token-workspace image-workspace" aria-label="Изображения" hidden={!active} onKeyDown={keys}
    onPaste={e=>{if(!(e.target as HTMLElement).closest('input,textarea,[contenteditable=true]')&&canEdit&&!busy&&e.clipboardData.files.length){e.preventDefault();files(e.clipboardData.files);}}}>
    <header className="asset-toolbar"><h2>Изображения</h2><span>{images.length} · {items.length}/{maxAssets} ресурсов · {formatBytes(bytes)} / 64 МиБ</span><meter aria-label="Квота ресурсов" max={maxDocumentBytes} value={bytes}/>
      <Button disabled={!canEdit||busy} onClick={()=>setImportOpen(true)}>Импортировать</Button>
      <TextInput aria-label="Поиск изображений" placeholder="Поиск" value={search} onChange={e=>setSearch(e.currentTarget.value)}/>
      <select aria-label="Формат" value={format} onChange={e=>setFormat(e.currentTarget.value)}><option value="">Все форматы</option>{[...new Set(images.map(a=>a.contentType))].sort().map(f=><option key={f} value={f}>{f.split('/')[1]}</option>)}</select>
      <select aria-label="Сортировка" value={sort} onChange={e=>setSort(e.currentTarget.value as SortKey)}>{[['name','Имя'],['added','Добавление'],['size','Размер файла'],['format','Формат'],['width','Ширина'],['height','Высота']].map(([value,label])=><option key={value} value={value}>{label}</option>)}</select>
      <Button aria-label="Обратный порядок" aria-pressed={descending} onClick={()=>setDescending(v=>!v)}>{descending?'↓':'↑'}</Button>
      <Button aria-pressed={!list} onClick={()=>setList(false)}>Grid</Button><Button aria-pressed={list} onClick={()=>setList(true)}>List</Button>
      <input type="range" aria-label="Размер миниатюр" min="100" max="260" value={size} onChange={e=>setSize(Number(e.currentTarget.value))}/>
    </header>
    {error&&<p role="alert">{error} <Button onClick={()=>setRetry(v=>v+1)}>Повторить</Button></p>}{loading&&<small role="status">Обновление каталога…</small>}
    <div className="token-workspace-grid">
      <aside className="asset-side"><strong>Коллекция</strong><Button onClick={()=>{setSearch('');setFormat('');setSort('added');setDescending(false);}}>Все изображения · {images.length}</Button><Button onClick={()=>{setSort('added');setDescending(true);}}>Недавно добавленные</Button></aside>
      <div className="asset-gallery" tabIndex={0} aria-label="Галерея изображений" onDragOver={e=>{if(canEdit&&!busy&&e.dataTransfer.types.includes('Files'))e.preventDefault();}} onDrop={e=>{if(canEdit&&!busy&&e.dataTransfer.files.length){e.preventDefault();files(e.dataTransfer.files);}}}>
        {!visible.length&&!loading?<div className="asset-empty"><strong>{images.length?'Изображения не найдены':'В документе ещё нет изображений'}</strong>{canEdit&&!images.length&&<Button onClick={()=>setImportOpen(true)}>Импортировать или перетащить файлы сюда</Button>}</div>:
        list?<table className="asset-list"><thead><tr>{['Миниатюра','Имя','Формат','Размеры','Размер файла'].map(h=><th key={h}>{h}</th>)}</tr></thead><tbody>{visible.map(a=><tr key={a.id} aria-selected={selection.has(a.id)} onClick={e=>choose(e,a.id)} onDoubleClick={()=>setPreview(a.id)}><td><Thumbnail asset={a} context={context} cache={thumbnails}/></td><td><button type="button" onClick={e=>{e.stopPropagation();choose(e,a.id);}}>{assetName(a)}</button></td><td>{imageFormat(a)}</td><td>{a.width} × {a.height}</td><td>{formatBytes(Number(a.byteLength))}</td></tr>)}</tbody></table>:
        <div className="asset-grid" style={{gridTemplateColumns:'repeat(auto-fill,minmax('+size+'px,1fr))'}}>{visible.map(a=><button type="button" key={a.id} className="asset-card" aria-pressed={selection.has(a.id)} onClick={e=>choose(e,a.id)} onDoubleClick={()=>setPreview(a.id)}><Thumbnail asset={a} context={context} cache={thumbnails}/>{info(a)}</button>)}</div>}
      </div>
      <aside className="asset-side" aria-label="Свойства изображения"><strong>Свойства</strong>{single?<><dl><dt>Имя</dt><dd>{assetName(single)}</dd><dt>Формат</dt><dd>{imageFormat(single)}</dd><dt>Ширина</dt><dd>{single.width}</dd><dt>Высота</dt><dd>{single.height}</dd><dt>Размер файла</dt><dd>{formatBytes(Number(single.byteLength))}</dd></dl><Button onClick={()=>setPreview(single.id)}>Открыть изображение</Button><Button onClick={()=>void download(single)}>Скачать оригинал</Button><Button onClick={()=>void navigator.clipboard.writeText(single.id)}>Копировать Asset ID</Button></>:selected.length?<p>{selected.length} изображений · {formatBytes(selected.reduce((sum,a)=>sum+Number(a.byteLength),0))}</p>:<p>Выберите изображение</p>}</aside>
    </div>
    <dialog ref={importDialog} className="asset-import-dialog" onCancel={e=>{e.preventDefault();setImportOpen(false);}}>
      <header className="asset-toolbar"><h2>Импорт изображений</h2><Button onClick={()=>setImportOpen(false)}>Закрыть</Button></header>
      <div className="asset-toolbar">{(['Files','URL','SVG source'] as const).map(m=><Button key={m} disabled={busy} aria-pressed={mode===m} onClick={()=>{setMode(m);setSource('');}}>{m}</Button>)}</div>
      {mode==='Files'?<div className="asset-empty" onDragOver={e=>e.preventDefault()} onDrop={e=>{e.preventDefault();files(e.dataTransfer.files);}}><label>Выбрать или перетащить файлы<input type="file" multiple accept="image/png,image/apng,image/jpeg,image/gif,image/webp,image/svg+xml,.apng" disabled={busy||!canEdit} onChange={e=>{if(e.currentTarget.files)files(e.currentTarget.files);e.currentTarget.value='';}}/></label></div>:<><textarea aria-label={mode} rows={mode==='URL'?2:8} value={source} disabled={busy} onChange={e=>setSource(e.currentTarget.value)}/><Button disabled={!canEdit||busy||!source.trim()} onClick={importSource}>Импортировать</Button></>}
      <ul>{jobs.map(job=><li key={job.operation.commandId}>{job.name}: {({ready:'Ожидание',pending:'Загрузка',done:'Импортировано',retry:'Требуется повтор',error:'Ошибка'})[job.state]} {job.message}</li>)}</ul>
      {jobs.some(j=>j.state==='retry')&&<Button disabled={busy||!canEdit} onClick={()=>void runJobs(jobs)}>Повторить неподтверждённые операции</Button>}
    </dialog>
    {active&&previewAsset&&<ImagePreview key={previewAsset.sha256} asset={previewAsset} context={context} close={()=>setPreview(null)}/>}
  </section>;
}
