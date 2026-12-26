import { t as translate } from "../../i18n/language";
import { formatBytes } from '../../core/format-bytes';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Button } from '../../ui/Button';
import { NumberInput, TextInput } from '../../ui/Inputs';
import { prepareExternalFont,prepareFontUpload,type FontUploadContentType } from '../../api/document-commands';
import { readExternalFont,validExternalFontUrl } from '../../canvas/external-font';
import { errorMessage } from '../../api/decode';
import type { components } from '../../api/schema.generated';
import { type Asset } from './catalog';
import type { ImageLibraryContext } from './image-library';

import { assetManifestUrl,readDocumentAssetManifest,type DocumentAssetManifest } from './document-asset-manifest';

type Face=components['schemas']['DocumentFontFace'];
const cdnHost='fonts.gstatic.com';
const formats:Readonly<Partial<Record<string,FontUploadContentType>>>={woff2:'font/woff2',woff:'font/woff',ttf:'font/ttf',otf:'font/otf'};
const errorText=(e:unknown)=>errorMessage(e);

function FontSample({context,face,asset}:{context:ImageLibraryContext;face:Face;asset?:Asset}){
  const [sample,setSample]=useState<{key:string;family:string}|null>(null),[failed,setFailed]=useState('');
  const key=face.externalUrl??asset?.sha256??'';
  const ref=useRef<HTMLSpanElement>(null);
  const bytes=context.request.readFont;
  useEffect(()=>{
    if((!face.externalUrl&&(!asset||!bytes||!face.assetId))||!ref.current)return;
    const element=ref.current, abort=new AbortController();
    const observer=new IntersectionObserver(entries=>{
      if(!entries.some(entry=>entry.isIntersecting))return;
      observer.disconnect();
      const signal=AbortSignal.any([context.signal,abort.signal]);
      const name='figvam-library-'+crypto.randomUUID();
      const read=face.externalUrl?readExternalFont(face.externalUrl,signal):bytes!(assetManifestUrl(context)+'/'+encodeURIComponent(face.assetId!)+'?revision='+context.revision,asset!.contentType,signal);
      void read.then(data=>new FontFace(name,data).load()).then(font=>{
          if(signal.aborted)return;
          loaded=font;document.fonts.add(font);setSample({key,family:name});
        }).catch(()=>{if(!signal.aborted)setFailed(key);});
    });
    let loaded:FontFace|undefined;
    observer.observe(element);
    return()=>{observer.disconnect();abort.abort();if(loaded)document.fonts.delete(loaded);setSample(null);};
  },[context.scope,context.revision,face.assetId,key,bytes]);
  const ready=!!key&&sample?.key===key;
  return <span ref={ref} className="font-library-sample" style={ready?{fontFamily:sample.family}:undefined} aria-label={translate("Образец начертания")}>
    {ready?'Аа Бб · Aa Bb 0123':(!face.externalUrl&&(!asset||!bytes))||failed===key?translate("Образец недоступен"):translate("Загрузка образца…")}
  </span>;
}

export function FontLibrary({context,active,canEdit}:{context:ImageLibraryContext;active:boolean;canEdit:boolean}){
  const [manifest,setManifest]=useState<DocumentAssetManifest|null>(null),[selected,setSelected]=useState('');
  const [query,setQuery]=useState(''),[loadError,setLoadError]=useState(''),[retryRead,setRetryRead]=useState(0);
  const [upload,setUpload]=useState<'new'|'face'|null>(null),[busy,setBusy]=useState(false);
  const [source,setSource]=useState<'uploaded'|'external'>('uploaded');
  const [operation,setOperation]=useState<ReturnType<typeof prepareFontUpload>|null>(null);
  const [error,setError]=useState(''),[status,setStatus]=useState('');
  const family=manifest?.fonts?.find(item=>item.id===selected);
  const revision=Number(manifest?.revision);
  useEffect(()=>{
    if(!active)return;
    const abort=new AbortController(),signal=AbortSignal.any([context.signal,abort.signal]);
    setLoadError('');
    void readDocumentAssetManifest(context).then(result=>{
      if(!signal.aborted)setManifest(result);
    }).catch(reason=>{if(!signal.aborted)setLoadError(errorText(reason));});
    return()=>abort.abort();
  },[active,context.scope,context.revision,retryRead]);
  const families=(manifest?.fonts??[]).filter(item=>item.name.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase()));
  function openForm(kind:'new'|'face'){setError('');setStatus('');setSource('uploaded');setUpload(kind);}
  async function run(next:ReturnType<typeof prepareFontUpload>,familyId:string){
    setBusy(true);setError('');setStatus('');
    try{
      const result=await next.execute({request:context.request,signal:context.signal,
        isCurrent:()=>!context.signal.aborted&&context.editable?.()===true,
        synchronize:confirmation=>context.synchronize(confirmation.revision)});
      if(context.signal.aborted)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced'){
        setSelected(familyId);setQuery('');setUpload(null);setOperation(null);setStatus(source==='uploaded'&&upload?translate("Начертание загружено."):translate("Изменения шрифта сохранены."));
      }else if(result.kind==='uncertain'||result.kind==='confirmed'){
        setError(result.kind==='confirmed'?translate("Шрифт сохранён. Повторите обновление списка."):translate("Результат загрузки неизвестен. Повторите ту же операцию."));
      }else if(result.kind==='rejected'||result.kind==='conflict'){
        setOperation(null);setError(errorText(result.error));
      }else{setOperation(null);setError(translate("Загрузка недоступна. Проверьте права на документ."));}
    }finally{if(!context.signal.aborted)setBusy(false);}
  }
  const mutationFamily=useRef('');
  function submit(event:FormEvent<HTMLFormElement>){
    event.preventDefault();
    if(busy||operation||!canEdit||revision!==context.revision)return;
    const form=new FormData(event.currentTarget),file=form.get('file');
    const mime=file instanceof File?formats[file.name.split('.').at(-1)?.toLowerCase()??'']:undefined;
    const externalUrl=String(form.get('url')??'').trim();
    if(source==='external'&&!validExternalFontUrl(externalUrl)){setError(translate("Укажите прямой WOFF2 URL Google Fonts (fonts.gstatic.com)."));return;}
    if(source==='uploaded'){
      if(!(file instanceof File)||!file.size||!mime){setError(translate("Выберите файл WOFF2, WOFF, TTF или OTF."));return;}
      if(file.size>5*1024*1024){setError(translate("Максимальный размер файла — 5 МиБ."));return;}
    }
    const name=String(form.get('family')??'').trim(),faceName=String(form.get('face')??'').trim();
    const weightFrom=Number(form.get('weight')),weightTo=form.get('maxWeight')?Number(form.get('maxWeight')):weightFrom;
    if(!name||!faceName||weightTo<weightFrom){setError(translate("Укажите семейство, начертание и корректный диапазон веса."));return;}
    const familyId=upload==='face'&&family?family.id:crypto.randomUUID();
    const metadata={familyId,familyName:name,faceId:crypto.randomUUID(),faceName,weightFrom,weightTo,
      style:form.get('style')==='italic'?'italic' as const:'normal' as const};
    const next=source==='external'?prepareExternalFont(context.documentId,revision,externalUrl,metadata):
      prepareFontUpload(context.documentId,file as File,mime!,metadata);
    mutationFamily.current=familyId;setOperation(next);void run(next,familyId);
  }
  function removeExternal(face:Face){
    if(!family||!face.externalUrl||busy||operation||!canEdit||revision!==context.revision)return;
    const next=prepareExternalFont(context.documentId,revision,null,{familyId:family.id,familyName:family.name,
      faceId:face.id,faceName:face.name,weightFrom:Number(face.weightFrom),weightTo:Number(face.weightTo),style:Number(face.style)===1?'italic':'normal'});
    mutationFamily.current=family.id;setOperation(next);void run(next,family.id);
  }
  function select(id:string){if(operation||busy)return;setUpload(null);setError('');setSelected(id);}
  return <section className="font-library" aria-label={translate("Шрифты документа")}>
    <header className="asset-toolbar"><h2>{translate("Шрифты документа")}</h2>
      {canEdit&&<Button type="button" className="primary-action" disabled={busy||!!operation||revision!==context.revision} onClick={()=>openForm('new')}>{translate("Загрузить шрифт")}</Button>}
    </header>
    {loadError&&<div className="font-library-feedback"><p role="alert">{loadError}</p><Button onClick={()=>setRetryRead(n=>n+1)}>{translate("Повторить загрузку списка")}</Button></div>}
    {status&&<p className="font-library-feedback" role="status">{status}</p>}
    <div className="font-library-grid">
      <section className="font-library-families" aria-label={translate("Семейства шрифтов")}>
        <label>{translate("Найти семейство")}<TextInput type="search" value={query} onChange={event=>setQuery(event.currentTarget.value)}/></label>
        {!families.length&&<p>{query?translate("Нет совпадений."):manifest?translate("Загруженных семейств нет."):!loadError?translate("Загрузка шрифтов…"):''}</p>}
        {families.map(item=><Button type="button" key={item.id} aria-pressed={selected===item.id} disabled={busy||!!operation} onClick={()=>select(item.id)}>
          <strong>{item.name}</strong><small>{translate("Начертаний: ")}{item.faces.length}</small>
        </Button>)}
      </section>
      <section className="font-library-detail" aria-label={translate("Начертания и загрузка")}>
        {upload?<form className="library-font-upload" key={upload} onSubmit={submit}>
          <h3>{upload==='face'?translate("Добавить начертание"):translate("Загрузить шрифт")}</h3>
          <fieldset disabled={busy||!!operation||!canEdit}>
            <label>{translate("Семейство")}<TextInput name="family" defaultValue={upload==='face'?family?.name:''} readOnly={upload==='face'} required maxLength={128}/></label>
            <label>{translate("Начертание")}<TextInput name="face" defaultValue="Regular" required maxLength={128}/></label>
            <label>{translate("Источник шрифта")}<select name="source" value={source} onChange={event=>setSource(event.currentTarget.value==='external'?'external':'uploaded')}>
              <option value="uploaded">{translate("Загруженный файл")}</option><option value="external">{translate("Внешний (CDN)")}</option>
            </select></label>
            {source==='uploaded'?<label>{translate("Файл шрифта")}<input name="file" type="file" accept=".woff2,.woff,.ttf,.otf" required/></label>:
              <label>{translate("URL шрифта (WOFF2)")}<TextInput type="url" name="url" required maxLength={1024} placeholder={'https://'+cdnHost+'/s/…'}/>
                <small>{translate("Только разрешённый CDN Google Fonts. Файл не хранится в документе.")}</small></label>}
            <label>{translate("Наклон")}<select name="style"><option value="normal">{translate("Обычный")}</option><option value="italic">{translate("Курсив")}</option></select></label>
            <label>{translate("Вес от")}<NumberInput name="weight" min={1} max={1000} step={1} defaultValue={400} required/></label>
            <label>{translate("Вес до (для переменного шрифта)")}<NumberInput name="maxWeight" min={1} max={1000} step={1}/></label>
            <div className="library-row"><Button type="submit">{source==='uploaded'?translate("Загрузить"):translate("Добавить")}</Button><Button type="button" onClick={()=>{setUpload(null);setError('');}}>{translate("Отмена")}</Button></div>
          </fieldset>
          {busy&&<p role="status">{translate("Загрузка…")}</p>}{error&&<p role="alert">{error}</p>}
          {operation&&!busy&&canEdit&&<Button type="button" onClick={()=>void run(operation,mutationFamily.current)}>{translate("Повторить ту же операцию")}</Button>}
        </form>:family?<>{error&&<p role="alert">{error}</p>}{operation&&!busy&&canEdit&&<Button type="button" onClick={()=>void run(operation,mutationFamily.current)}>{translate("Повторить ту же операцию")}</Button>}<div className="library-row"><h3>{family.name}</h3>
          {canEdit&&<Button type="button" disabled={busy||!!operation||revision!==context.revision} onClick={()=>openForm('face')}>{translate("Добавить начертание")}</Button>}</div>
          <ul className="font-library-faces">{family.faces.map(face=>{
            const asset=manifest?.assets.find(item=>item.id===face.assetId);
            const weight=face.weightFrom===face.weightTo?String(face.weightFrom):face.weightFrom+'–'+face.weightTo;
            return <li key={face.id}><div><strong>{face.name}</strong><p>{weight} · {Number(face.style)===1?translate("Курсив"):translate("Обычный")}{asset?' · '+asset.contentType.slice(5).toUpperCase()+' · '+formatBytes(Number(asset.byteLength)):face.externalUrl?' · '+translate("Внешний (CDN)"):''}</p>
              {face.externalUrl&&<small title={face.externalUrl}>{cdnHost}</small>}</div>
              {active&&<FontSample context={context} face={face} asset={asset}/>}
              {canEdit&&face.externalUrl&&<Button type="button" disabled={busy||!!operation||revision!==context.revision} onClick={()=>removeExternal(face)}>{translate("Удалить ссылку")}</Button>}</li>;
          })}</ul>
          <p>{translate("Выберите это семейство в свойствах текста или в токене типографики.")}</p>
        </>:<p>{families.length?translate("Выберите семейство, чтобы посмотреть начертания."):translate("Добавьте шрифт, чтобы использовать его в документе.")}</p>}
      </section>
    </div>
  </section>;
}
