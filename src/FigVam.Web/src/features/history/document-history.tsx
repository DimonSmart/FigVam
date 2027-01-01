import { applicationLanguage, t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { prepareDocumentCommand, type DocumentCommandOperation, type CommandState } from '../../api/document-commands';
import { Fragment, useState } from 'react';
import { Undo2, Redo2, Ellipsis } from 'lucide-react';
import { IconButton } from '../../ui/IconButton';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';
import { Menu } from '@base-ui/react/menu';
import { ApiError, type ApiClient } from '../../api/api-client';
import { requiredRecord, text, array, errorMessage, aborted } from '../../api/decode';
import type { components } from '../../api/schema.generated';

type Action='undo'|'redo';
type Status='pending'|'uncertain'|'sync'|'failed'|'success';
type Schema=components['schemas'];
interface Operation {state:Status;error?:string;mutation:DocumentCommandOperation}
interface SaveOperation extends Operation {body:Schema['SaveDocumentRequest'];versionId?:string}
interface RestoreOperation extends Operation {body:Schema['RestoreDocumentRequest']}
interface HistoryOperation extends Operation {action:Action;commandId:string;sending?:boolean}
interface Workspace { isEditorVisible(): boolean; documentId:string|null;documentRole:string|null;navigationEpoch:number;token:string|null;revision:number|null}
interface Options {models:ReturnType<typeof createDocumentHistoryModels>;request:ApiClient;pageSize:number;refreshPages(revision?: number):Promise<boolean>;workspace:Workspace}
interface Version {id:string;name:string|null;authorId:string;timestamp:string;revision:number}
function versionAuthor(id:string,names:ReadonlyMap<string,string>){return names.get(id)??(id.startsWith('google:')?translate("Пользователь Google · ")+id.slice(-6):id);}
interface ListState {versions:Version[];authors:ReadonlyMap<string,string>;status:string;error:string;next:number|null;loading:boolean;loaded:boolean}
const initial=():ListState=>({versions:[],authors:new Map(),status:'',error:'',next:null,loading:false,loaded:false});
const retryable=(op:Operation|undefined)=>op?.state==='uncertain'||op?.state==='sync';
const blocked=(op:Operation|undefined)=>op?.state==='pending'||retryable(op);
function updateOperation(op:Operation,result:CommandState){
  if(result.kind==='confirmed'){op.state=result.synchronization==='synced'?'success':'sync';op.error=op.state==='sync'?translate("Команда подтверждена. Повторите только обновление документа."):'';}
  else if(result.kind==='uncertain'){op.state='uncertain';op.error=translate("Результат неизвестен. Повторите ту же команду: она могла выполниться.");}
  else if(result.kind==='conflict'||result.kind==='rejected'){op.state='failed';op.error=errorMessage(result.error);}
}
function number(value:unknown):number{if(typeof value!=='number'||!Number.isSafeInteger(value))throw new TypeError(translate("Некорректная ревизия"));return value;}
function decodeVersion(value:unknown):Version{const v=requiredRecord(value);return{id:text(v.id),name:v.name==null?null:text(v.name),authorId:text(v.authorId),timestamp:text(v.timestamp),revision:number(v.revision)};}
function VersionForm({operation,draft,setDraft}:{operation:SaveOperation|undefined;draft:string;setDraft(value:string):void}){
  return <>
    <label htmlFor="version-name">{translate("Имя версии (необязательно)")}</label><input id="version-name" maxLength={256} autoComplete="off" value={draft} readOnly={blocked(operation)} onChange={e=>setDraft(e.target.value)}/>
    <Button type="submit" disabled={operation?.state==='pending'}>{operation?.state==='sync'?translate("Повторить обновление"):operation?.state==='uncertain'?translate("Повторить создание версии"):translate("Создать версию")}</Button>
    <StatusMessage id="version-result">{(operation?.state==='success'||operation?.state==='sync')&&operation.versionId?translate("Версия создана: ")+(operation.body.name?.trim()||translate("Без имени")):operation?.state==='pending'?translate("Создание версии…"):''}</StatusMessage>
    <InlineError id="version-error">{operation?.error??''}</InlineError>
  </>;
}
function VersionList({state,operation,canEdit,restore,refresh,next,retry}:{state:ListState;operation:RestoreOperation|undefined;canEdit:boolean;restore(v:Version):void;refresh():void;next():void;retry():void}){
  return <>
    <div className="operation-panel-header"><h3 id="versions-title">{translate("Сохранённые версии")}</h3><Button id="versions-refresh" onClick={refresh}>{translate("Обновить историю")}</Button></div>
    <small>{translate("Изменения сохраняются автоматически. Версия — именованная точка возврата.")}</small>
    <StatusMessage id="versions-status">{state.status}</StatusMessage><InlineError id="versions-error">{state.error}</InlineError>
    <ul id="versions-list" aria-label={translate("История сохранённых версий")}>{state.versions.map((v,index)=>{
      const date=new Date(v.timestamp),name=v.name?.trim()||translate("Без имени");
      const day=Number.isNaN(date.valueOf())?v.timestamp:date.toLocaleDateString(applicationLanguage);
      const previous=index>0?new Date(state.versions[index-1]!.timestamp).toLocaleDateString(applicationLanguage):null;
      return <Fragment key={v.id}>{day!==previous&&<li className="version-day">{day}</li>}<li><div className="version-entry"><strong>{name}</strong><span>{(Number.isNaN(date.valueOf())?v.timestamp:date.toLocaleTimeString(applicationLanguage, {hour:'2-digit',minute:'2-digit'}))+translate(" · Ревизия ")+v.revision}</span><span className="version-author" title={v.authorId}>{translate("Автор: ")}{versionAuthor(v.authorId,state.authors)}</span></div>
        {canEdit&&<Menu.Root modal={false}><Menu.Trigger className="version-row-menu" aria-label={translate("Действия с версией ")+name}><Ellipsis size={18}/></Menu.Trigger><Menu.Portal><Menu.Positioner className="file-command-positioner" align="end" sideOffset={4}><Menu.Popup className="file-command-menu"><Menu.Item disabled={blocked(operation)} aria-label={translate("Восстановить версию ")+(v.name?.trim()||translate("без имени"))+translate(", ревизия ")+v.revision} onClick={()=>restore(v)}>{translate("Восстановить")}</Menu.Item></Menu.Popup></Menu.Positioner></Menu.Portal></Menu.Root>}</li></Fragment>;
    })}</ul>
    <Button id="versions-next" hidden={state.next===null} disabled={state.loading} onClick={next}>{translate("Загрузить ещё")}</Button>
    <StatusMessage id="restore-status">{operation?.state==='pending'?translate("Восстановление версии…"):operation?.state==='success'||operation?.state==='sync'?translate("Версия восстановлена в общий черновик."):''}</StatusMessage>
    <InlineError id="restore-error">{operation?.error??''}</InlineError>
    <Button id="restore-retry" hidden={!canEdit||!retryable(operation)} onClick={retry}>{translate("Повторить восстановление")}</Button>
  </>;
}
function VersionSaveView({documentId,...props}:{documentId:string|null;visible:boolean;save():void}&Parameters<typeof VersionForm>[0]){return <VersionSavePanel key={documentId??''} {...props}/>;}
function VersionSavePanel({visible,save,...props}:{visible:boolean;save():void}&Parameters<typeof VersionForm>[0]){
  const [expanded,setExpanded]=useState(false);
  const open=expanded||blocked(props.operation);
  return <div hidden={!visible}><Button id="open-version-form" type="button" aria-expanded={open} onClick={()=>setExpanded(!open)} disabled={blocked(props.operation)}>{translate("Создать версию…")}</Button><form id="version-save" hidden={!open} onSubmit={event=>{event.preventDefault();save();}}><VersionForm {...props}/></form></div>;
}
interface HistoryActionsViewProps {disabled:boolean;access:string;status:string;error:string;retryVisible:boolean;begin(action:Action):void;retry():void}
function HistoryToolbar({disabled,begin}:Pick<HistoryActionsViewProps,'disabled'|'begin'>){
  return <><IconButton id="undo" className="icon-action" icon={Undo2} iconSize={18} label={translate("Отменить действие")} title={translate("Отменить действие (Ctrl/⌘+Z)")} disabled={disabled} onClick={()=>begin('undo')}/><IconButton id="redo" className="icon-action" icon={Redo2} iconSize={18} label={translate("Повторить действие")} title={translate("Повторить действие (Ctrl/⌘+Shift+Z или Ctrl+Y)")} disabled={disabled} onClick={()=>begin('redo')}/></>;
}
function HistoryFeedback({access,status,error,retryVisible,retry}:Omit<HistoryActionsViewProps,'disabled'|'begin'>){
  return <><span id="history-access">{access}</span><StatusMessage id="history-action-status">{status}</StatusMessage><InlineError id="history-action-error">{error}</InlineError><Button id="history-action-retry" hidden={!retryVisible} onClick={retry}>{translate("Повторить операцию")}</Button></>;
}
export function createDocumentHistoryModels(){return {form:createViewModel(VersionSaveView),list:createViewModel(VersionList),toolbar:createViewModel(HistoryToolbar),feedback:createViewModel(HistoryFeedback)};}
export function createDocumentHistory({models,request,pageSize,refreshPages,workspace}:Options){
  const versionOperations=new Map<string,SaveOperation>(),restoreOperations=new Map<string,RestoreOperation>(),historyActions=new Map<string,HistoryOperation>();
  let visible=false;
  let state=initial(),draft='',generation=0,controller:AbortController|null=null;
  let versionRefresh: {revision:number; result:Promise<boolean>} | undefined;
  const canEdit=()=>['Owner','Editor'].includes(workspace.documentRole??'');
  const get=<T,>(map:Map<string,T>):T|undefined=>workspace.documentId?map.get(workspace.documentId):undefined;
  const active=(id:string,token:string|null,epoch:number)=>workspace.documentId===id&&workspace.token===token&&workspace.navigationEpoch===epoch;
  function renderForm(){
    const operation=get(versionOperations);
    models.form.publish({documentId:visible?workspace.documentId:null,visible,operation,draft,setDraft:value=>{draft=value;renderForm();},save:()=>void save()});
  }
  function renderList(patch:Partial<ListState>={}){
    state={...state,...patch};
    const operation=get(restoreOperations);
    models.list.publish({state,operation,canEdit:canEdit(),restore:beginRestore,
      refresh:()=>void loadVersions(),
      next:()=>{if(!state.loading&&state.next!==null)void loadVersions(state.next);},
      retry:()=>{if(workspace.documentId&&operation&&retryable(operation)&&canEdit())void submitRestore(workspace.documentId,operation);}});
  }
  async function save(){
    const id=workspace.documentId,token=workspace.token,epoch=workspace.navigationEpoch;
    if(!id||!canEdit())return;
    let operation=versionOperations.get(id);
    if(operation?.state==='pending')return;
    if(!operation||!retryable(operation)){const body={commandId:crypto.randomUUID(),name:draft||null};operation={body,mutation:prepareDocumentCommand(id,'save',body),state:'pending'};versionOperations.set(id,operation);}
    const op=operation;
    const current=()=>versionOperations.get(id)===op&&active(id,token,epoch)&&canEdit();
    op.state='pending';op.error='';renderForm();
    const result=await op.mutation.execute({request,isCurrent:current,
      validate:ack=>{if(!ack.versionId)throw new TypeError(translate("Отсутствует идентификатор версии"));},
      synchronize:async ack=>{
        op.versionId=ack.versionId??undefined;
        return await refreshPages(ack.revision)&&current()&&await refreshVersions(ack.revision);
      }});
    if(result.kind==='confirmed')op.versionId=result.confirmation.versionId??undefined;
    updateOperation(op,result);
    if(get(versionOperations)===op&&workspace.isEditorVisible()){
      renderForm();if(!current()&&result.kind==='confirmed'&&result.synchronization!=='synced')void load();
    }
  }
  function renderAction(){
    const op=get(historyActions),writable=canEdit();
    models.toolbar.publish({disabled:!writable||blocked(op),begin:beginAction});
    models.feedback.publish({access:writable?'':translate("Только просмотр: отмена и повтор недоступны."),
      status:op?.state==='pending'?translate("Ожидание подтверждения…"):op?.state==='success'?translate("Действие подтверждено."):'',error:op?.error??'',
      retryVisible:writable&&retryable(op),retry:retryAction});
  }
  function beginAction(action:Action){
    const id=workspace.documentId;if(!id||!workspace.isEditorVisible()||!canEdit()||blocked(historyActions.get(id)))return;
    const commandId=crypto.randomUUID();
    const operation:HistoryOperation={action,commandId,mutation:prepareDocumentCommand(id,action,{commandId}),state:'pending'};
    historyActions.set(id,operation);void sendAction(id,operation);
  }
  async function sendAction(id:string,operation:HistoryOperation){
    if(operation.state==='pending'&&operation.sending)return;
    const token=workspace.token,epoch=workspace.navigationEpoch,current=()=>active(id,token,epoch)&&workspace.isEditorVisible();
    operation.sending=true;operation.state='pending';operation.error='';renderAction();
    try{
      const result=await operation.mutation.execute({request,isCurrent:()=>current()&&historyActions.get(id)===operation&&canEdit(),synchronize:ack=>refreshPages(ack.revision)});
      updateOperation(operation,result);
      if(result.kind==='rejected'||result.kind==='conflict'){
        const code=result.error instanceof ApiError?result.error.code:undefined;
        if(code==='UNDO_NOT_APPLICABLE')operation.error=translate("Отмена неприменима к текущему состоянию: возможно, изменения несовместимы с последующими правками.");
        if(code==='REDO_NOT_APPLICABLE')operation.error=translate("Повтор неприменим к текущему состоянию: необходимые условия больше не выполняются.");
      }
    }finally{operation.sending=false;if(historyActions.get(id)===operation&&workspace.documentId===id&&workspace.token&&workspace.isEditorVisible())renderAction();}
  }
  function retryAction(){const op=get(historyActions);if(workspace.documentId&&op&&retryable(op)&&canEdit())void sendAction(workspace.documentId,op);}
  const lifetime=new AbortController();
  document.addEventListener('keydown',event=>{
    if(event.defaultPrevented||event.isComposing||event.altKey||!(event.ctrlKey||event.metaKey))return;
    const target=event.target;
    if(target instanceof Element&&(target.closest('input, textarea, select, [contenteditable]:not([contenteditable="false"])')||(target instanceof HTMLElement&&target.isContentEditable)))return;
    const key=event.key.toLowerCase(),action=key==='z'?(event.shiftKey?'redo':'undo'):key==='y'&&!event.shiftKey?'redo':null;
    if(!action||!workspace.documentId||!workspace.isEditorVisible()||!canEdit())return;
    event.preventDefault();beginAction(action);
  },{signal:lifetime.signal});
  function reset(){
    controller?.abort();controller=null;versionRefresh=undefined;generation++;visible=false;state=initial();draft='';renderForm();renderList();renderAction();
  }
  function refreshVersions(revision:number):Promise<boolean>{
    if(versionRefresh&&versionRefresh.revision>=revision)return versionRefresh.result;
    const result=loadVersions();
    versionRefresh={revision,result};
    void result.then(loaded=>{if(!loaded&&versionRefresh?.result===result)versionRefresh=undefined;});
    return result;
  }
  async function loadVersions(cursor:number|null=null){
    const id=workspace.documentId,token=workspace.token,epoch=workspace.navigationEpoch;if(!id||!token)return false;
    controller?.abort();const operation=new AbortController();controller=operation;
    const current=++generation,valid=()=>current===generation&&active(id,token,epoch)&&!operation.signal.aborted;
    renderList({status:translate("Загрузка истории…"),error:'',loading:true});
    try{
      const query=new URLSearchParams({limit:String(pageSize)});if(cursor!==null)query.set('beforeRevision',String(cursor));
      const result=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(id)+'/versions?'+query,{},operation.signal));
      if(!valid())return false;
      const versions=array(result.versions,decodeVersion),next=result.nextBeforeRevision==null?null:number(result.nextBeforeRevision);
      const combined=cursor===null?versions:[...state.versions,...versions.filter(v=>!state.versions.some(existing=>existing.id===v.id))];
      renderList({versions:combined,next,loaded:true,loading:false,status:combined.length?translate("Загружено версий: ")+combined.length:translate("Сохранённых версий нет.")});
      if(combined.some(v=>v.authorId.startsWith('google:')&&!state.authors.has(v.authorId)))void resolveAuthors(operation.signal,valid);
      return true;
    }catch(error){if(valid()&&!aborted(error))renderList({...(cursor===null?{versions:[],next:null,loaded:false}:{}),status:'',loading:false,error:error instanceof TypeError?translate("Не удалось загрузить историю. Проверьте соединение и обновите историю."):errorMessage(error)});return false;}
  }
  async function resolveAuthors(signal:AbortSignal,valid:()=>boolean){
    try{
      const directory=requiredRecord(await request('/api/users/lookup',{},signal,valid));
      const users=array(directory.users,entry=>{const user=requiredRecord(entry);return {id:text(user.id),name:typeof user.name==='string'?user.name.trim():''};});
      if(valid())renderList({authors:new Map(users.filter(user=>user.name).map(user=>[user.id,user.name]))});
    }catch{ /* History is available even when the optional user directory is unavailable. */ }
  }
  async function beginRestore(version:Version){
    const id=workspace.documentId,token=workspace.token,epoch=workspace.navigationEpoch;if(!id||!canEdit()||blocked(restoreOperations.get(id)))return;
    if(!(await requestConfirmation(translate("Восстановить версию «")+(version.name?.trim()||translate("Без имени"))+translate("» (ревизия ")+version.revision+translate(")?\nБудет создана новая ревизия общего черновика; история сохранённых версий не удалится."),{action:translate("Восстановить")})))return;
    if(!active(id,token,epoch)||!workspace.isEditorVisible()||!canEdit()||blocked(restoreOperations.get(id)))return;
    const body={versionId:version.id,commandId:crypto.randomUUID()};
    const op:RestoreOperation={state:'pending',body,mutation:prepareDocumentCommand(id,'restore',body)};
    restoreOperations.set(id,op);void submitRestore(id,op);
  }
  async function submitRestore(id:string,op:RestoreOperation){
    const token=workspace.token,epoch=workspace.navigationEpoch;op.state='pending';op.error='';if(workspace.documentId===id)renderList();
    const current=()=>restoreOperations.get(id)===op&&active(id,token,epoch)&&canEdit();
    const result=await op.mutation.execute({request,isCurrent:current,synchronize:async ack=>{
      if(!await refreshPages(ack.revision)||!current())return false;
      return loadVersions();
    }});
    updateOperation(op,result);
    if(result.kind==='conflict')op.error=translate("Восстановление конфликтует с текущим состоянием документа. Обновите документ перед повтором.");
    if(get(restoreOperations)===op&&workspace.isEditorVisible()){
      renderList();if(!current()&&result.kind==='confirmed'&&result.synchronization!=='synced')void load();
    }
  }
  function clearCommands(){versionOperations.clear();restoreOperations.clear();historyActions.clear();}
  function prepare(){visible=canEdit();draft=get(versionOperations)?.body.name??'';renderForm();renderAction();}
  async function load(){
    const id=workspace.documentId,token=workspace.token,epoch=workspace.navigationEpoch;
    renderForm();renderList();renderAction();
    const loaded=await loadVersions();
    if(!loaded||!id||!active(id,token,epoch)||!canEdit())return loaded;
    const saved=versionOperations.get(id),restored=restoreOperations.get(id);
    // Reopening has already read a current structure and version history. Reconcile
    // confirmed operations with these reads, without sending the write again.
    for(const op of [saved,restored]){
      if(!op||op.state!=='sync')continue;
      const ack=op.mutation.getSnapshot();
      if(ack.kind!=='confirmed'||(op===restored&&(workspace.revision??-1)<ack.confirmation.revision))continue;
      const current=()=>active(id,token,epoch)&&canEdit()&&(op===saved?versionOperations.get(id)===op:restoreOperations.get(id)===op);
      const result=await op.mutation.execute({request,isCurrent:current,synchronize:async()=>true});
      if(current())updateOperation(op,result);
    }
    if(active(id,token,epoch)){renderForm();renderList();}
    return loaded;
  }
  renderForm();renderList();return {reset,refreshVersions,clearCommands,discardDocument(doc:string){versionOperations.delete(doc);restoreOperations.delete(doc);historyActions.delete(doc);},prepare,load,dispose(){lifetime.abort();controller?.abort();clearCommands();}};
}
