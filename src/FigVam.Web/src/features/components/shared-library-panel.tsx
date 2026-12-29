import { t as translate } from '../../i18n/language';
import { useEffect, useRef, useState } from 'react';
import { Button } from '../../ui/Button';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { array, errorMessage, requiredRecord, text } from '../../api/decode';
import type { ApiClient } from '../../api/api-client';
import { prepareSharedLibraryMutation } from '../../api/document-commands';

type Installed={sourceDocumentId:string;name:string;version:string};
type Release={sourceDocumentId:string;name:string;version:string;description:string};
type Analysis={code:string;revision:number;messages:string[]};
type Props={context:{documentId:string;revision:number};editable:boolean;request:ApiClient;synchronize(revision:number):Promise<boolean>;close():void};
function release(raw:unknown):Release{
  const v=requiredRecord(raw);return {sourceDocumentId:text(v.sourceDocumentId),name:text(v.name),version:text(v.version),description:typeof v.description==='string'?v.description:''};
}
export function SharedLibraryPanel(p:Props){
  const [installed,setInstalled]=useState<Installed[]>([]),[available,setAvailable]=useState<Release[]>([]);
  const [chosen,setChosen]=useState(''),[analysis,setAnalysis]=useState<Analysis|null>(null);
  const [error,setError]=useState(''),[status,setStatus]=useState(''),[busy,setBusy]=useState(false),[reload,setReload]=useState(0);
  const [operation,setOperation]=useState<ReturnType<typeof prepareSharedLibraryMutation>|null>(null);
  const alive=useRef(true);
  useEffect(()=>{alive.current=true;return()=>{alive.current=false;};},[]);
  const {documentId,revision}=p.context,base='/api/v1/documents/'+encodeURIComponent(documentId)+'/libraries';
  const key=(r:Release)=>r.sourceDocumentId+':'+r.version, selected=available.find(r=>key(r)===chosen);
  const current=selected&&installed.find(i=>i.sourceDocumentId===selected.sourceDocumentId);
  useEffect(()=>{
    const controller=new AbortController(),active=()=>!controller.signal.aborted;
    setAnalysis(null);
    async function read(){
      try{
        const result=requiredRecord(await p.request(base,{},controller.signal,active));
        const items=array(result.items,raw=>{const i=requiredRecord(raw);return {sourceDocumentId:text(i.sourceDocumentId),name:text(i.name),version:text(i.version)};});
        const list:Release[]=[];let cursor:string|null=null;
        do{
          const q='/api/v1/libraries?limit=100'+(cursor?'&cursor='+encodeURIComponent(cursor):'');
          const response=requiredRecord(await p.request(q,{},controller.signal,active));
          list.push(...array(response.items,raw=>array(requiredRecord(raw).versions,release)).flat());
          cursor=typeof response.nextCursor==='string'?response.nextCursor:null;
        }while(cursor&&active());
        if(active()){setInstalled(items);setAvailable(list.filter(r=>r.sourceDocumentId!==documentId));}
      }catch(e){if(active())setError(errorMessage(e));}
    }
    void read();return()=>controller.abort();
  },[p.request,base,documentId,revision,reload]);
  async function analyze(){
    if(!selected||busy||!p.editable)return;
    setBusy(true);setError('');setStatus('');
    try{
      const data=requiredRecord(await p.request(base+'/analyze?'+new URLSearchParams({sourceDocumentId:selected.sourceDocumentId,version:selected.version})));
      if(alive.current)setAnalysis({code:text(data.code),revision:Number(data.revision),messages:[
        ...array(data.diagnostics??[],raw=>text(requiredRecord(raw).message)),
        ...array(data.conflicts??[],raw=>{const v=requiredRecord(raw);return text(v.sourceName)+' → '+text(v.targetName);})]});
    }catch(e){if(alive.current)setError(errorMessage(e));}
    finally{if(alive.current)setBusy(false);}
  }
  async function mutate(action:'install'|'detach',source:string,version?:string){
    if(busy||!p.editable)return;
    const op=operation??prepareSharedLibraryMutation(documentId,action,source,revision,version);
    setOperation(op);setBusy(true);setError('');
    try{
      const result=await op.execute({request:p.request,isCurrent:()=>alive.current,synchronize:ack=>p.synchronize(ack.revision)});
      if(!alive.current)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced'){setOperation(null);setAnalysis(null);setReload(v=>v+1);setStatus(translate('Библиотеки обновлены.'));}
      else if(result.kind==='rejected'||result.kind==='conflict'){setOperation(null);setAnalysis(null);setError(errorMessage(result.error));}
      else setError(translate('Результат неизвестен. Повторите исходную операцию с тем же идентификатором.'));
    }catch(e){if(alive.current)setError(errorMessage(e));}
    finally{if(alive.current)setBusy(false);}
  }
  return <section className="component-lifecycle" aria-label={translate('Общие библиотеки')}>
    <h3>{translate('Общие библиотеки')}</h3>
    <p>{translate('Версии хранятся внутри документа. Обновления применяются явно.')}</p>
    <h4>{translate('Установленные библиотеки')}</h4>
    {installed.length===0&&<p>{translate('Нет установленных библиотек.')}</p>}
    <ul>{installed.map(i=><li key={i.sourceDocumentId}>{i.name} · {i.version} <Button disabled={busy||!p.editable||!!operation} onClick={()=>void mutate('detach',i.sourceDocumentId)}>{translate('Отсоединить библиотеку')}</Button></li>)}</ul>
    <label>{translate('Доступные версии')}<select value={chosen} disabled={busy||!!operation} onChange={e=>{setChosen(e.target.value);setAnalysis(null);}}>
      <option value="">{translate('Выберите версию')}</option>{available.map(r=><option key={key(r)} value={key(r)}>{r.name} · {r.version}</option>)}
    </select></label>
    {selected?.description&&<p>{selected.description}</p>}
    {current&&<p>{translate('Установленная версия')}: {current.version}</p>}
    <Button disabled={!selected||busy||!p.editable||!!operation||current?.version===selected.version} onClick={()=>void analyze()}>{translate('Анализировать')}</Button>
    {analysis&&<><p>{analysis.code==='OK'?translate('Версия совместима.'):translate('Версия несовместима.')}</p><ul>{analysis.messages.map((m,i)=><li key={i}>{m}</li>)}</ul></>}
    <Button disabled={!selected||busy||!p.editable||!!operation||analysis?.code!=='OK'||analysis.revision!==revision}
      onClick={()=>selected&&void mutate('install',selected.sourceDocumentId,selected.version)}>{current?translate('Обновить библиотеку'):translate('Подключить библиотеку')}</Button>
    {operation&&<Button disabled={busy} onClick={()=>void mutate('install','')}>{translate('Повторить исходную операцию')}</Button>}
    <InlineError>{error}</InlineError><StatusMessage>{status}</StatusMessage>
    <Button disabled={busy||!!operation} onClick={p.close}>{translate('Закрыть')}</Button>
  </section>;
}
