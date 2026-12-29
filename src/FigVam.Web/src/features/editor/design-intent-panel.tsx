import { useEffect, useState } from 'react';
import { t as translate } from '../../i18n/language';
import { Button } from '../../ui/Button';
import type { ApiClient } from '../../api/api-client';
import { array, page, requiredRecord, text, errorMessage } from '../../api/decode';
import { prepareDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';

export type IntentTarget = { id:string; type:'document'|'screen'|'node'; name:string };
type Intent = {userIntent:string; designRationale:string};
type IntentRow = IntentTarget & Intent;
const empty:Intent={userIntent:'',designRationale:''};
export interface IntentPanelProps {
  documentId:string; screenId:string|null; selected:IntentTarget|null; revision:number;
  editable:boolean; request:ApiClient; current():boolean;
  synchronize(revision:number):Promise<boolean>;
  selectNode(id:string):boolean;
}
function decodeIntent(raw:unknown):Intent {
  if(raw==null)return empty;
  const item=requiredRecord(raw);
  return {userIntent:typeof item.userIntent==='string'?item.userIntent:'',designRationale:typeof item.designRationale==='string'?item.designRationale:''};
}
function url(doc:string,target:IntentTarget) {
  const base='/api/v1/documents/'+encodeURIComponent(doc);
  return target.type==='document'?base:base+'/'+(target.type==='screen'?'screens/':'nodes/')+encodeURIComponent(target.id);
}
function label(target:IntentTarget):string {
  return target.name|| (target.type==='document'?translate("Документ"):target.type==='screen'?translate("Экран"):translate("Элемент"));
}
function IntentEditor({target,context}: {target:IntentTarget;context:IntentPanelProps}) {
  const [baseline,setBaseline]=useState<Intent|null>(null);
  const [draft,setDraft]=useState<Intent>(empty);
  const [loadedRevision,setLoadedRevision]=useState<number|null>(null);
  const [status,setStatus]=useState('');
  const [pending,setPending]=useState(false);
  const [operation,setOperation]=useState<DocumentCommandOperation|null>(null);
  const [reload,setReload]=useState(0);
  const dirty=baseline!==null&&(baseline.userIntent!==draft.userIntent||baseline.designRationale!==draft.designRationale);
  // A new document revision must never silently discard an edited draft.
  useEffect(()=>{
    if(dirty||operation)return;
    const controller=new AbortController();
    const active=()=>!controller.signal.aborted&&context.current();
    setStatus('');
    void context.request(url(context.documentId,target)+'?fields=name,intent&revision='+context.revision,{},controller.signal,active).then(raw=>{
      if(!active())return;
      const item=array(requiredRecord(raw).items,requiredRecord)[0];
      if(!item||item.id!==target.id||requiredRecord(raw).revision!==context.revision)throw new TypeError(translate("Некорректный ответ"));
      const value=decodeIntent(item.intent);
      setBaseline(value);setDraft(value);setLoadedRevision(context.revision);
    }).catch(error=>{if(active())setStatus(errorMessage(error));});
    return ()=>controller.abort();
  },[context.documentId,target.id,target.type,context.revision,reload,dirty,operation]);
  async function save(){
    if(!context.editable||pending||loadedRevision===null)return;
    const op=operation??prepareDocumentCommand(context.documentId,'set-design-intent',{commandId:crypto.randomUUID(),targetId:target.id,
      userIntent:draft.userIntent.trim()||null,designRationale:draft.designRationale.trim()||null,expectedRevision:loadedRevision});
    setOperation(op);setPending(true);setStatus('');
    const result=await op.execute({request:context.request,isCurrent:context.current,synchronize:ack=>context.synchronize(ack.revision)});
    setPending(false);
    if(result.kind==='confirmed'&&result.synchronization==='synced'){
      setBaseline(draft);setLoadedRevision(result.confirmation.revision);setOperation(null);setStatus(translate("Сохранено"));
    }else if(result.kind==='conflict'||result.kind==='rejected'){
      setOperation(null);setStatus(errorMessage(result.error));
    }else setStatus(translate("Повторите неподтверждённую команду"));
  }
  return <div className="design-intent-editor">
    <strong>{label(target)}</strong>
    <label>{translate("Интент пользователя")}<textarea aria-label={translate("Интент пользователя")} rows={2} maxLength={1024} value={draft.userIntent}
      readOnly={!context.editable||!baseline||!!operation} onChange={e=>setDraft({...draft,userIntent:e.currentTarget.value})}/></label>
    <label>{translate("Обоснование дизайна")}<textarea aria-label={translate("Обоснование дизайна")} rows={2} maxLength={1024} value={draft.designRationale}
      readOnly={!context.editable||!baseline||!!operation} onChange={e=>setDraft({...draft,designRationale:e.currentTarget.value})}/></label>
    <div className="visual-action-buttons">
      {context.editable&&<Button type="button" disabled={pending||(!dirty&&!operation)||loadedRevision===null} onClick={()=>void save()}>{operation?translate("Повторить"):translate("Сохранить")}</Button>}
      {!operation&&dirty&&<Button type="button" onClick={()=>{setDraft(baseline??empty);setReload(n=>n+1);}}>{translate("Отмена")}</Button>}
    </div>
    <p role="status">{status}</p>
  </div>;
}
export function DesignIntentPanel(context:IntentPanelProps){
  const [open,setOpen]=useState(false);
  const [scope,setScope]=useState<'selection'|'screen'|'document'>('selection');
  const [chosen,setChosen]=useState<IntentTarget|null>(null);
  const [list,setList]=useState(false);
  const [listScope,setListScope]=useState<'document'|'screen'>('document');
  const [offset,setOffset]=useState(0);
  const [rows,setRows]=useState<IntentRow[]>([]);
  const [total,setTotal]=useState(0);
  const [error,setError]=useState('');
  const doc:IntentTarget={id:context.documentId,type:'document',name:''};
  const screen:IntentTarget|null=context.screenId?{id:context.screenId,type:'screen',name:''}:null;
  const target=chosen??(scope==='document'?doc:scope==='screen'?screen??doc:context.selected??screen??doc);
  useEffect(()=>{setChosen(null);setOffset(0);setRows([]);},[context.documentId]);
  useEffect(()=>{setChosen(null);},[context.selected?.id,context.screenId]);
  useEffect(()=>{
    if(!open||!list)return;
    const controller=new AbortController();
    const active=()=>!controller.signal.aborted&&context.current();
    setError('');
    const query=new URLSearchParams({fields:'name,kind,parentId,intent',revision:String(context.revision),offset:String(offset),limit:'25'});
    if(listScope==='screen'&&context.screenId)query.set('screenId',context.screenId);
    void context.request('/api/v1/documents/'+encodeURIComponent(context.documentId)+'/intents?'+query,{},controller.signal,active).then(raw=>{
      if(!active())return;
      const data=requiredRecord(raw);
      if(data.revision!==context.revision||data.offset!==offset)throw new TypeError(translate("Некорректный ответ"));
      const decoded=page(data,raw=>{const item=requiredRecord(raw);return {id:text(item.id),type:text(item.type) as IntentTarget['type'],name:typeof item.name==='string'?item.name:'',...decodeIntent(item.intent)};});
      setTotal(decoded.total);setRows(decoded.items);
    }).catch(e=>{if(active())setError(errorMessage(e));});
    return ()=>controller.abort();
  },[open,list,context.documentId,context.revision,context.screenId,listScope,offset]);
  return <details className="design-intent-panel" open={open} onToggle={e=>setOpen(e.currentTarget.open)}>
    <summary>{translate("Интент")}</summary>
    {open&&<>
      <label>{translate("Область")}<select value={chosen?'selection':scope} onChange={e=>{setChosen(null);setScope(e.currentTarget.value as typeof scope);}}>
        <option value="selection">{translate("Выбранный элемент")}</option>
        <option value="screen" disabled={!screen}>{translate("Экран")}</option>
        <option value="document">{translate("Документ")}</option>
      </select></label>
      <IntentEditor key={context.documentId+':'+target.id} target={target} context={context}/>
      <Button type="button" onClick={()=>{setList(v=>!v);setOffset(0);}}>{translate("Все интенты")}</Button>
      {list&&<div className="design-intent-list">
        <select aria-label={translate("Область списка")} value={listScope} onChange={e=>{setListScope(e.currentTarget.value as typeof listScope);setOffset(0);}}>
          <option value="document">{translate("Документ")}</option><option value="screen" disabled={!screen}>{translate("Экран")}</option>
        </select>
        <p role="status">{error||(!rows.length?translate("Нет интентов"):String(total))}</p>
        {rows.map(row=><button type="button" key={row.id} className="design-intent-row" onClick={()=>{setScope('selection');if(row.type==='node'&&context.selectNode(row.id))setChosen(null);else setChosen(row);}}>
          <strong>{label(row)}</strong>{row.userIntent&&<span>{row.userIntent}</span>}{row.designRationale&&<small>{row.designRationale}</small>}
        </button>)}
        <div className="visual-action-buttons">
          <Button type="button" disabled={offset===0} onClick={()=>setOffset(n=>Math.max(0,n-25))}>‹</Button>
          <Button type="button" disabled={offset+25>=total} onClick={()=>setOffset(n=>n+25)}>›</Button>
        </div>
      </div>}
    </>}
  </details>;
}
