import { createContext,useContext,useEffect,useRef,useState } from 'react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import { ImageLibrary,Thumbnail,ThumbnailCache,type ImageLibraryContext } from './image-library';
import { assetName,imageAssets,imageGroups,inGroup,type Asset } from './catalog';

export const ImagePickerContext=createContext<ImageLibraryContext|null>(null);
type Props={id?:string;label:string;value:string;disabled?:boolean;allowClear?:boolean;choices?:readonly (readonly [string,string])[];change(id:string):void;'aria-invalid'?:boolean;'aria-describedby'?:string};
export function ImagePicker(p:Props){
  const context=useContext(ImagePickerContext);
  const [open,setOpen]=useState(false),[full,setFull]=useState(false),[items,setItems]=useState<Asset[]>([]),[search,setSearch]=useState(''),[group,setGroup]=useState(''),[error,setError]=useState('');
  const dialog=useRef<HTMLDialogElement>(null),cache=useRef<ThumbnailCache|null>(null);
  const scope=context?.scope;
  useEffect(()=>{
    const next=new ThumbnailCache();cache.current=next;
    return()=>{next.dispose();cache.current=null;};
  },[scope]);
  useEffect(()=>{setOpen(false);setFull(false);setItems([]);},[scope]);
  useEffect(()=>{
    if(!context||(!open&&!p.value))return;
    const c=new AbortController(),signal=AbortSignal.any([c.signal,context.signal]);
    void context.request('/api/v1/documents/'+encodeURIComponent(context.documentId)+'/assets?revision='+context.revision,{},signal).then(raw=>{
      if(!signal.aborted){const data=raw as {assets:Asset[];revision:number};if(Number(data.revision)!==context.revision||!Array.isArray(data.assets))throw Error('Некорректный каталог');setItems(imageAssets(data.assets));setError('');}
    }).catch(e=>{if(!signal.aborted)setError(String(e));});
    return()=>c.abort();
  },[context?.scope,context?.revision,open,p.value]);
  useEffect(()=>{if(open&&!p.disabled){if(!dialog.current?.open)dialog.current?.showModal();}else dialog.current?.close();},[open,p.disabled]);
  const allowed=p.choices?new Set(p.choices.map(([id])=>id)):undefined;
  const chosen=items.find(a=>a.id===p.value),name=chosen?assetName(chosen):p.choices?.find(([id])=>id===p.value)?.[1];
  function choose(id:string){if(p.disabled||context?.signal.aborted||(id&&allowed&&!allowed.has(id)))return;setOpen(false);p.change(id);}
  if(!context)return <select id={p.id} disabled={p.disabled} value={p.value} aria-label={p.label} onChange={e=>p.change(e.target.value)}>
    {(p.allowClear||!p.value)&&<option value="">Выберите изображение</option>}
    {p.choices?.map(([id,name])=><option key={id} value={id}>{name}</option>)}
    {p.value&&!p.choices?.some(([id])=>id===p.value)&&<option value={p.value}>{p.value}</option>}
  </select>;
  return <span className="image-picker">
    <Button id={p.id} data-asset-id={p.value} type="button" disabled={p.disabled} aria-label={p.label} aria-invalid={p['aria-invalid']} aria-describedby={p['aria-describedby']} onClick={()=>{setFull(false);setSearch('');setGroup('');setOpen(true);}}>
      {chosen&&cache.current&&<Thumbnail asset={chosen} context={context} cache={cache.current}/>}
      {name??(p.value?'Недоступное изображение':'Выберите изображение')}
    </Button>
    {p.allowClear&&p.value&&<Button type="button" disabled={p.disabled} aria-label={'Очистить '+p.label} onClick={()=>choose('')}>×</Button>}
    <dialog ref={dialog} className={'asset-picker-dialog'+(full?' asset-picker-full':'')} onCancel={e=>{e.preventDefault();setOpen(false);}}>
      {open&&<><header className="asset-toolbar"><strong>{p.label}</strong><Button type="button" onClick={()=>setFull(v=>!v)}>{full?'Компактный выбор':'Открыть библиотеку'}</Button><Button type="button" onClick={()=>setOpen(false)}>Закрыть</Button></header>
      {full?<ImageLibrary context={context} active canEdit={!!context.editable?.()&&!p.disabled} allowed={allowed} pick={choose}/>:<>
      <div className="asset-toolbar"><TextInput aria-label="Поиск изображений" value={search} onChange={e=>setSearch(e.target.value)}/><select aria-label="Группа изображений" value={group} onChange={e=>setGroup(e.target.value)}><option value="">Все группы</option>{imageGroups(items).map(g=><option key={g.path} value={g.path}>{g.path}</option>)}</select></div>
      {error&&<p role="alert">{error}</p>}
      <div className="asset-grid asset-picker-grid">{items.filter(a=>(!allowed||allowed.has(a.id))&&inGroup(a,group)&&assetName(a).toLowerCase().includes(search.toLowerCase())).map(a=><button type="button" key={a.id} className="asset-card" data-asset-id={a.id} aria-pressed={a.id===p.value} onClick={()=>choose(a.id)}>{cache.current&&<Thumbnail asset={a} context={context} cache={cache.current}/>}<strong>{assetName(a)}</strong></button>)}</div>
      </>}</>}
    </dialog>
  </span>;
}
