import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { ArrowLeftRight, X } from 'lucide-react';
import { Button } from '../../ui/Button';
import { t as translate } from '../../i18n/language';
import { assetName, type Asset } from '../assets/catalog';
import { readDocumentAssetManifest } from '../assets/document-asset-manifest';
import { ApiError } from '../../api/api-client';
import { errorMessage } from '../../api/decode';
import type { EditorShellController } from './editor-shell';
import type { components } from '../../api/schema.generated';

export interface ComparisonSession {documentId:string;revision:number;sessionId:string;version:number}
type ReferenceSide='External'|'Preview';
type Mode='side'|'overlay'|'motion';
type ComparisonResponse=components['schemas']['PreviewComparisonResponse'];
const isScreenshot=(asset:Asset)=>['image/png','image/jpeg','image/webp'].includes(asset.contentType)&&!asset.isAnimated;
const png=(bytes:string)=>'data:image/png;base64,'+bytes;
const pixel=(value:number|string)=>{const n=Number(value);return n>0?'+'+n:String(n);};
const maxBytes=5*1024*1024;

function fileBase64(file:File,signal:AbortSignal):Promise<string>{
  return new Promise((resolve,reject)=>{
    const reader=new FileReader();
    const abort=()=>reader.abort();
    signal.addEventListener('abort',abort,{once:true});
    reader.onloadend=()=>{
      signal.removeEventListener('abort',abort);
      if(signal.aborted){reject(new DOMException('Cancelled','AbortError'));return;}
      if(reader.error||typeof reader.result!=='string'){reject(Error(translate('Не удалось прочитать изображение.')));return;}
      resolve(reader.result.slice(reader.result.indexOf(',')+1));
    };
    reader.readAsDataURL(file);
  });
}

// Mounted for ordinary Preview only. Choice stays in this component across
// dialog openings; a different document resets the chosen resource and file.
export function PreviewComparison({shell,active}:{shell:EditorShellController;active:boolean}){
  const context=useSyncExternalStore(shell.assetContext.subscribe,shell.assetContext.getSnapshot);
  const [open,setOpen]=useState(false),[assets,setAssets]=useState<Asset[]>([]);
  const [assetId,setAssetId]=useState(''),[file,setFile]=useState<File|null>(null),[source,setSource]=useState<'asset'|'file'>('asset');
  const [reference,setReference]=useState<ReferenceSide>('External'),[mode,setMode]=useState<Mode>('motion'),[opacity,setOpacity]=useState(50);
  const [busy,setBusy]=useState(false),[loading,setLoading]=useState(false),[error,setError]=useState(''),[result,setResult]=useState<ComparisonResponse|null>(null);
  const dialog=useRef<HTMLDialogElement>(null),request=useRef<AbortController|null>(null);
  const documentId=context?.documentId;
  useEffect(()=>{setAssetId('');setFile(null);setResult(null);setOpen(false);request.current?.abort();},[context?.scope]);
  useEffect(()=>{if(!active)setOpen(false);},[active]);
  useEffect(()=>{
    if(!open||!context)return;
    const c=new AbortController();const signal=AbortSignal.any([c.signal,context.signal]);
    dialog.current?.showModal();
    const session=shell.previewComparisonSession?.();
    setResult(null);setError('');setAssets([]);setLoading(true);
    if(!session||session.documentId!==context.documentId){setLoading(false);setError(translate('Дождитесь обновления Preview и повторите сравнение.'));}
    else void readDocumentAssetManifest({...context,revision:session.revision,signal}).then(manifest=>{
      if(!signal.aborted)setAssets(manifest.assets.filter(isScreenshot));
    }).catch(e=>{if(!signal.aborted)setError(errorMessage(e));}).finally(()=>{if(!signal.aborted)setLoading(false);});
    return()=>{c.abort();request.current?.abort();request.current=null;dialog.current?.close();setBusy(false);};
  // The dialog operates on the confirmed revision read on opening, not on
  // unrelated document catalog updates.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  },[open,documentId]);
  function close(){request.current?.abort();setOpen(false);}
  function resetResult(){setResult(null);setError('');}
  async function compare(){
    const session=shell.previewComparisonSession?.();
    if(!context||!session||session.documentId!==context.documentId){setError(translate('Дождитесь обновления Preview и повторите сравнение.'));return;}
    request.current?.abort();const abort=new AbortController();request.current=abort;
    const signal=AbortSignal.any([abort.signal,context.signal]);
    setBusy(true);setError('');setResult(null);
    try{
      const asset=assets.find(a=>a.id===assetId);
      const selectedFile=file;
      if(source==='asset'&&!asset||source==='file'&&!selectedFile)return;
      if(source==='file'&&selectedFile!.size>maxBytes)throw Error(translate('Снимок должен быть не больше 5 МиБ.'));
      const payload:components['schemas']['ScreenComparisonRequest']={previewSessionId:session.sessionId,previewSessionVersion:session.version,
        revision:session.revision,referenceSide:reference,
        ...(source==='asset'?{externalAssetId:asset!.id,expectedExternalSha256:asset!.sha256}:
          {externalImageBase64:await fileBase64(selectedFile!,signal),contentType:selectedFile!.type||null})};
      const response=await context.request('/api/v1/documents/'+encodeURIComponent(session.documentId)+'/preview/compare',
        {method:'POST',body:JSON.stringify(payload)},signal) as ComparisonResponse;
      if(!signal.aborted&&request.current===abort)setResult(response);
    }catch(e){
      if(!signal.aborted&&request.current===abort)setError(e instanceof ApiError&&e.code==='COMPARISON_SIZE_MISMATCH'&&e.detail?e.message+' '+e.detail:errorMessage(e));
    }finally{if(request.current===abort){request.current=null;setBusy(false);}}
  }
  if(!active)return null;
  const design=result?png(result.previewPngBase64):'',external=result?png(result.externalPngBase64):'';
  const actual=result?.comparison.referenceSide==='External'?design:external;
  const target=result?.comparison.referenceSide==='External'?external:design;
  const selectedAsset=assets.find(a=>a.id===assetId);
  const externalName=source==='file'?file?.name??translate('Внешний снимок'):selectedAsset?assetName(selectedAsset):translate('Внешний снимок');
  const c=result?.comparison;
  return <>
    <Button id="preview-compare" onClick={()=>setOpen(true)} title={translate('Сравнить Preview со снимком')}>
      <ArrowLeftRight size={16} aria-hidden="true"/>{translate('Сравнить')}
    </Button>
    <dialog ref={dialog} className="preview-compare-dialog" aria-label={translate('Сравнение экранов')} onCancel={e=>{e.preventDefault();close();}} onClose={()=>setOpen(false)}>
      {open&&<>
        <header className="preview-compare-header"><strong>{translate('Сравнение экранов')}</strong>
          <Button aria-label={translate('Закрыть')} onClick={close}><X size={16}/></Button></header>
        <div className="preview-compare-controls">
          <label>{translate('Эталон')}<select aria-label={translate('Эталон')} value={reference} disabled={busy} onChange={e=>{setReference(e.target.value as ReferenceSide);resetResult();}}>
            <option value="External">{translate('Внешний снимок')}</option><option value="Preview">{translate('Текущий Preview')}</option>
          </select></label>
          <label>{translate('Источник снимка')}<select aria-label={translate('Источник снимка')} disabled={busy} value={source} onChange={e=>{setSource(e.target.value as 'asset'|'file');resetResult();}}>
            <option value="asset">{translate('Из библиотеки')}</option><option value="file">{translate('Временный файл')}</option>
          </select></label>
          {source==='asset'?<label>{translate('Изображение')}<select aria-label={translate('Выберите снимок')} value={assetId} disabled={loading||busy} onChange={e=>{setAssetId(e.target.value);resetResult();}}>
            <option value="">{translate('Выберите снимок')}</option>{assets.map(a=><option key={a.id} value={a.id}>{assetName(a)} ({a.width}×{a.height})</option>)}
          </select></label>:<label>{translate('Снимок (не сохраняется)')}<input type="file" accept="image/png,image/jpeg,image/webp" disabled={busy}
            onChange={e=>{setFile(e.currentTarget.files?.[0]??null);resetResult();}}/>{file&&<small>{file.name}</small>}</label>}
          <Button disabled={busy||loading||source==='asset'&&!assets.some(a=>a.id===assetId)||source==='file'&&!file} onClick={()=>void compare()}>
            {busy?translate('Сравнение…'):translate('Сравнить')}
          </Button>
        </div>
        {loading&&<p role="status">{translate('Загрузка…')}</p>}
        {error&&<p role="alert" className="preview-compare-error">{error}</p>}
        {c&&result&&<>
          <div className="preview-compare-stats" role="status">
            <strong>{Number(c.exactChangedPixels)===0?translate('Точное совпадение'):translate('Строгое сравнение: отличается {0}% пикселей',(100*Number(c.exactChangedPixels)/(Number(c.width)*Number(c.height))).toFixed(2))}</strong>
            <span>{c.width}×{c.height} · {c.theme} · {translate('Ревизия {0}',c.revision)}</span>
            <span>{translate('Смещений: {0}; пикселей сглаживания: {1}',c.totalMotionRegions,c.antialiasingPixels??0)}</span>
            <strong>{translate('Остаток без смещений и сглаживания: {0} пикселей ({1}%)',c.residualPixels,(100*Number(c.residualPixels)/(Number(c.width)*Number(c.height))).toFixed(2))}</strong>
          </div>
          <div className="preview-compare-modes" role="group" aria-label={translate('Вид сравнения')}>
            {(['side','overlay','motion'] as const).map((value,i)=><Button key={value} aria-pressed={mode===value} onClick={()=>setMode(value)}>
              {translate((['Рядом','Наложение','Карта смещений'] as const)[i]!)}</Button>)}
            {mode==='overlay'&&<label>{translate('Прозрачность')} <input type="range" min="0" max="100" value={opacity} onChange={e=>setOpacity(Number(e.target.value))}/></label>}
          </div>
          {mode==='side'?<div className="preview-compare-images side">
            <figure><figcaption>{translate('Исправляемый экран')} · {result.comparison.referenceSide==='External'?translate('Текущий Preview'):externalName}</figcaption><img src={actual} alt={translate('Исправляемый экран')}/></figure>
            <figure><figcaption>{translate('Эталон')} · {result.comparison.referenceSide==='Preview'?translate('Текущий Preview'):externalName}</figcaption><img src={target} alt={translate('Эталон')}/></figure>
          </div>:mode==='overlay'?<div className="preview-compare-images">
            <figure><div className="preview-compare-overlay"><img src={actual} alt={translate('Исправляемый экран')}/><img src={target} alt={translate('Эталон')} style={{opacity:opacity/100}}/></div></figure>
          </div>:<div className="preview-compare-images">
            <figure><img src={png(result.motionPngBase64)} alt={translate('Карта смещений')}/><figcaption>{translate('Синий — смещение; жёлтый — вероятное сглаживание; оранжевый — остаточная разница. Стрелки увеличены для читаемости.')}</figcaption></figure>
          </div>}
          {c.motionAnalysisLimited&&<p role="status">{translate('Слишком много деталей для поиска смещений; показана обычная разница.')}</p>}
          {c.fontDiagnostics.length>0&&<p role="status">{translate('Обнаружены проблемы со шрифтами при рендеринге.')}</p>}
          {!!c.renderDiagnostics?.length&&<p role="status">{translate('Проблемные свойства при рендеринге: {0}',c.renderDiagnostics.map(d=>d.property).join(', '))}</p>}
          {c.motions.length>0&&<ul className="preview-compare-motions">{c.motions.map((m,i)=><li key={i}>
            <strong>{translate("Δx {0}, Δy {1} px",pixel(m.dx),pixel(m.dy))}</strong> · ({m.bounds.x}, {m.bounds.y})
            {m.previewNodes.length>0&&<small>{translate('Возможные узлы Preview: {0}',m.previewNodes.map(n=>n.name||n.nodeId).join(', '))}</small>}
          </li>)}</ul>}
        </>}
      </>}
    </dialog>
  </>;
}
