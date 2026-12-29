import { t as translate } from "../../i18n/language";
import { useEffect, useRef, useState } from 'react';
import { Button } from '../../ui/Button';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { array, errorMessage, requiredRecord, text } from '../../api/decode';
import type { ApiClient } from '../../api/api-client';
import { prepareComponentPackageImport } from '../../api/document-commands';
import { readCatalog, type Summary } from './catalog';

type Entry={id:string;category:string;name:string;root:boolean};
type ReuseCandidate={sourceId:string;targetId:string;contentType:string;byteLength:number};
type Analysis={assetReuseCandidates:ReuseCandidate[];code:string;revision:number|null;roots:string[];name:string;entries:Entry[];diagnostics:string[];conflicts:string[];estimatedBytes:number};
function decode(raw:unknown):Analysis{
  const v=requiredRecord(raw),pkg=v.package==null?null:requiredRecord(v.package);
  return {code:text(v.code),revision:typeof v.revision==='number'?v.revision:null,
    roots:pkg?array(pkg.rootComponentIds,text):[],name:pkg?text(pkg.name):'',
    entries:array(v.entries??[],item=>{const e=requiredRecord(item);return {id:text(e.id),category:text(e.category),name:text(e.name),root:e.root===true};}),
    diagnostics:array(v.diagnostics??[],item=>{const d=requiredRecord(item);return text(d.code)+': '+text(d.message);}),
    conflicts:array(v.conflicts??[],item=>{const c=requiredRecord(item);return text(c.sourceName)+' → '+text(c.targetName);}),
    assetReuseCandidates:array(v.assetReuseCandidates??[],item=>{const c=requiredRecord(item);return {sourceId:text(c.sourceId),targetId:text(c.targetId),contentType:text(c.contentType),byteLength:typeof c.byteLength==='number'?c.byteLength:0};}),
    estimatedBytes:typeof v.estimatedBytes==='number'?v.estimatedBytes:0};
}
type Props={mode:'export'|'import'|'publish';initialRoot?:string;context:{documentId:string;revision:number};editable:boolean;
  request:ApiClient;synchronize(revision:number):Promise<boolean>;close():void};
export function ComponentPackagePanel(p:Props){
  const [catalog,setCatalog]=useState<Summary[]>([]),[loaded,setLoaded]=useState(false);
  const [selected,setSelected]=useState<string[]>(p.initialRoot?[p.initialRoot]:[]),[roots,setRoots]=useState<Entry[]>([]);
  const [name,setName]=useState('Components'),[description,setDescription]=useState(''),[version,setVersion]=useState('1.0');
  const [file,setFile]=useState<File|null>(null),[analysis,setAnalysis]=useState<Analysis|null>(null);
  const [busy,setBusy]=useState(false),[error,setError]=useState(''),[status,setStatus]=useState('');
  const [reuse,setReuse]=useState<Record<string,string>>({}),[reuseCandidates,setReuseCandidates]=useState<ReuseCandidate[]>([]);
  const [operation,setOperation]=useState<ReturnType<typeof prepareComponentPackageImport>|null>(null);
  const alive=useRef(true);
  useEffect(()=>{alive.current=true;return()=>{alive.current=false;};},[]);
  const {documentId,revision}=p.context,base='/api/v1/documents/'+encodeURIComponent(documentId)+'/component-packages';
  const publishing=p.mode==='publish',exporting=p.mode!=='import';
  const heading=publishing?translate('Опубликовать библиотеку'):exporting?translate('Экспорт пакета'):translate('Импорт пакета');
  useEffect(()=>{
    if(!exporting)return;
    const controller=new AbortController(),active=()=>!controller.signal.aborted;
    setLoaded(false);setAnalysis(null);
    async function read(){
      try{
        let items:Summary[]=[],total=0;
        do{
          const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/components/catalog?revision='+revision+'&offset='+items.length+'&limit=100';
          const result=readCatalog(await p.request(path,{},controller.signal,active));total=result.total;
          if(!result.items.length&&items.length<total)throw Error(translate("Неполный каталог."));
          items.push(...result.items);
        }while(items.length<total&&active());
        if(active()){setCatalog(items);setSelected(old=>old.filter(id=>items.some(i=>i.id===id)));setLoaded(true);}
      }catch(e){if(active())setError(errorMessage(e));}
    }
    void read();return()=>controller.abort();
  },[p.request,documentId,revision,exporting]);
  const available=exporting?catalog.map(i=>({id:i.id,name:i.name})):roots;
  const valid=exporting?loaded&&selected.length>0&&!!name.trim():!!file&&(roots.length===0||selected.length>0);
  const currentAnalysis=analysis?.revision===revision&&analysis.code==='OK';
  function toggle(id:string){setSelected(old=>old.includes(id)?old.filter(x=>x!==id):[...old,id]);setAnalysis(null);setReuse({});setReuseCandidates([]);}
  const packageBody=()=>JSON.stringify({formatVersion:1,name:name.trim(),description:description||null,rootComponentIds:selected});
  async function analyze(){
    if(!valid||busy||!p.editable||operation)return;
    setBusy(true);setError('');setStatus('');
    try{
      const query=new URLSearchParams();
      if(!exporting&&roots.length>0)for(const id of selected)query.append('selectedRoots',id);
      if(!exporting)for(const [source,target] of Object.entries(reuse))query.append('reuseAsset',source+':'+target);
      const raw=exporting?await p.request(base+'/analyze-export?revision='+revision,{method:'POST',body:packageBody()}):
        await p.request(base+'/analyze-import?'+query,{method:'POST',headers:{'Content-Type':'application/zip'},body:file});
      const a=decode(raw);
      if(!alive.current)return;
      setAnalysis(a);setReuseCandidates(a.assetReuseCandidates);
      if(!exporting&&roots.length===0&&a.roots.length){setRoots(a.entries.filter(e=>e.root));setSelected(a.roots);}
    }catch(e){if(alive.current)setError(errorMessage(e));}
    finally{if(alive.current)setBusy(false);}
  }
  async function download(){
    if(!currentAnalysis||busy||!p.request.readZip)return;
    setBusy(true);setError('');
    try{
      const blob=await p.request.readZip(base+'/export?revision='+revision,{method:'POST',body:packageBody()});
      if(!alive.current)return;
      const url=URL.createObjectURL(blob),link=document.createElement('a');
      link.href=url;link.download=name.trim().replace(/[^\p{L}\p{N}_. -]/gu,'_')+'.figvamlib';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
      setStatus(translate("Пакет экспортирован."));
    }catch(e){if(alive.current)setError(errorMessage(e));}
    finally{if(alive.current)setBusy(false);}
  }
  async function publish(){
    if(!currentAnalysis||busy||!p.editable||!version.trim())return;
    setBusy(true);setError('');setStatus('');
    try{
      await p.request('/api/v1/documents/'+encodeURIComponent(documentId)+'/libraries/publish',{method:'POST',body:JSON.stringify({version:version.trim(),revision,package:JSON.parse(packageBody())})});
      if(alive.current)setStatus(translate('Версия библиотеки опубликована.'));
    }catch(e){if(alive.current)setError(errorMessage(e));}
    finally{if(alive.current)setBusy(false);}
  }
  async function submit(){
    if(busy||!p.editable||!file||(!operation&&!currentAnalysis))return;
    const op=operation??prepareComponentPackageImport(documentId,file,revision,selected,reuse);
    setOperation(op);setBusy(true);setError('');
    try{
      const result=await op.execute({request:p.request,isCurrent:()=>alive.current,synchronize:ack=>p.synchronize(ack.revision)});
      if(!alive.current)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced'){setOperation(null);setAnalysis(null);setFile(null);setRoots([]);setSelected([]);setReuse({});setReuseCandidates([]);setStatus(translate("Компоненты импортированы."));}
      else if(result.kind==='rejected'||result.kind==='conflict'){setOperation(null);setAnalysis(null);setError(errorMessage(result.error));}
      else if(result.kind==='confirmed')setError(translate("Импорт подтверждён. Повторите синхронизацию, не создавая новый импорт."));
      else if(result.kind==='uncertain')setError(translate("Результат неизвестен. Повторите исходную операцию с тем же идентификатором."));
    }catch(e){if(alive.current)setError(errorMessage(e));}
    finally{if(alive.current)setBusy(false);}
  }
  const categories=analysis?[...new Set(analysis.entries.map(e=>e.category))]:[];
  return <section className="component-lifecycle" aria-label={heading}>
    <h3>{heading}</h3>
    <fieldset disabled={busy||!p.editable||!!operation}>
      {exporting?<>{publishing&&<label>{translate("Версия библиотеки")}<input value={version} maxLength={64} onChange={e=>setVersion(e.target.value)}/></label>}<label>{translate("Имя пакета ")}<input value={name} maxLength={256} onChange={e=>{setName(e.target.value);setAnalysis(null);}}/></label><label>{translate("Описание ")}<textarea value={description} maxLength={4096} onChange={e=>{setDescription(e.target.value);setAnalysis(null);}}/></label></>:
        <label>{translate("Файл .figvamlib ")}<input type="file" accept=".figvamlib,application/zip" onChange={e=>{setFile(e.target.files?.[0]??null);setRoots([]);setSelected([]);setReuse({});setReuseCandidates([]);setAnalysis(null);setStatus('');}}/></label>}
      {!exporting&&analysis?.name&&<p>{analysis.name}</p>}
      {available.length>0&&<fieldset><legend>{translate("Компоненты (")}{selected.length})</legend>
        <Button type="button" onClick={()=>{setSelected(available.map(i=>i.id));setAnalysis(null);setReuse({});setReuseCandidates([]);}}>{translate("Выбрать все")}</Button>
        <Button type="button" onClick={()=>{setSelected([]);setAnalysis(null);setReuse({});setReuseCandidates([]);}}>{translate("Снять выбор")}</Button>
        <div style={{maxHeight:180,overflow:'auto'}}>{available.map(i=><label key={i.id}><input type="checkbox" checked={selected.includes(i.id)} onChange={()=>toggle(i.id)}/>{i.name}</label>)}</div>
      </fieldset>}
      {!exporting&&reuseCandidates.length>0&&<fieldset><legend>{translate("Совпадающие ресурсы")}</legend>{[...new Set(reuseCandidates.map(c=>c.sourceId))].map(id=><label key={id}>{translate("Ассет ")}{id}<select value={reuse[id]??''} onChange={e=>{const next={...reuse};if(e.target.value)next[id]=e.target.value;else delete next[id];setReuse(next);setAnalysis(null);}}><option value="">{translate("Независимая копия")}</option>{reuseCandidates.filter(c=>c.sourceId===id).map(c=><option key={c.targetId} value={c.targetId}>{translate("Использовать ")}{c.targetId} ({c.contentType}, {c.byteLength} B)</option>)}</select></label>)}</fieldset>}
      <Button type="button" disabled={!valid} onClick={()=>void analyze()}>{translate("Анализировать")}</Button>
    </fieldset>
    {analysis&&<div aria-label={translate("Состав пакета")}><p>{analysis.code==='OK'?(translate("Объектов: ")+analysis.entries.length):analysis.code}</p>
      {exporting&&analysis.estimatedBytes>0&&<p>{translate("Примерный размер: ")}{Math.ceil(analysis.estimatedBytes/1024)}{translate(" КиБ")}</p>}
      {analysis.revision!==null&&analysis.revision!==revision&&<p>{translate("Ревизия изменилась. Повторите анализ.")}</p>}
      <div style={{maxHeight:220,overflow:'auto'}}>{categories.map(category=><details key={category}><summary>{category} ({analysis.entries.filter(e=>e.category===category).length})</summary><ul>{analysis.entries.filter(e=>e.category===category).map(e=><li key={e.id}>{e.name||e.id}{e.root?translate(" · выбранный компонент"):''}</li>)}</ul></details>)}</div>
      {analysis.conflicts.length>0&&<><h4>{translate("Конфликты имён — независимые копии")}</h4><ul>{analysis.conflicts.map((c,i)=><li key={i}>{c}</li>)}</ul></>}
      {analysis.diagnostics.length>0&&<ul>{analysis.diagnostics.map((d,i)=><li key={i}>{d}</li>)}</ul>}
    </div>}
    <InlineError>{error}</InlineError><StatusMessage>{status}</StatusMessage>
    {publishing?<Button type="button" disabled={!currentAnalysis||busy||!p.editable||!version.trim()} onClick={()=>void publish()}>{translate("Опубликовать версию")}</Button>:exporting?<Button type="button" disabled={!currentAnalysis||busy||!p.request.readZip||!p.editable} onClick={()=>void download()}>{translate("Скачать пакет")}</Button>:
      <Button type="button" disabled={busy||!p.editable||(!currentAnalysis&&!operation)} onClick={()=>void submit()}>{operation?translate("Повторить исходную операцию"):translate("Импортировать копии")}</Button>}
    <Button type="button" disabled={busy||!!operation} onClick={p.close}>{translate("Закрыть")}</Button>
  </section>;
}
