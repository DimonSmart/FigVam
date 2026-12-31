import { validDocumentCatalogName } from '../core/document-name';
import { t as translate } from "../i18n/language";
import { ApiError, type ApiClient } from '../api/api-client';
import { errorMessage } from '../api/decode';
import type { DocumentListItem } from '../api/document-list';
import type { DeleteCatalogCommand } from '../features/home/document-list';
import { createDocumentCommand, prepareDocumentCommand, type DocumentCommandOperation } from '../api/document-commands';
import type { SessionLifecycle } from '../core/session';
import type { ApplicationShellModel } from './application-shell-state';
import { canEditDocument, type DocumentShellModel, type DeletionViewModel } from './document-shell-state';

type Deletion = {id:string;name:string;expectedRevision:number;operation:DocumentCommandOperation;accessLossEpoch?:number};
const statusOf=(error:unknown)=>error instanceof ApiError?error.status:undefined;
interface Options {
  sessionState:SessionLifecycle; shellState:ApplicationShellModel; documentShell:DocumentShellModel; deletionView:DeletionViewModel;
  request:ApiClient; getDocumentId():string|null; getRevision():number|null;
  loadList():Promise<void>;openDocument(id:string):Promise<void>;refresh(signal:AbortSignal,current:()=>boolean,revision?:number):Promise<unknown>;
  message(status?:string,error?:string):void;setRetry(retry:()=>Promise<void>):void;
  navigateHome():void;confirmDeletion(message:string):Promise<boolean>;
}
export function createDocumentMutations({sessionState,shellState,documentShell,deletionView,request,getDocumentId,getRevision,loadList,openDocument,refresh,message,setRetry,navigateHome,confirmDeletion}:Options){
const getDocumentRole=()=>documentShell.getSnapshot().role;
let deletion: Deletion | null = null;
const catalogDeletions = new Map<string, {operation: DocumentCommandOperation; expectedRevision: number | null}>();
const renames = new Map<string, {operation:DocumentCommandOperation;name:string}>();
function resetDeletion() {
  deletion = null;
  deletionView.publish({ status: 'idle', message: '' });
}
function leaveDeletion() {
  if (!deletion) return;
  const state = deletion.operation.getSnapshot();
  // Until the original request settles, a retry would be ignored by the
  // command operation. Keep its pending state even outside the workspace.
  if (state.kind === 'pending' || (state.kind === 'confirmed' && state.synchronization === 'pending')) {
    deletionView.publish({status:'pending',message:translate("Удаление документа…")});
    return;
  }
  showDeletionOutcome(deletion, state.kind === 'confirmed');
}
function showDeletionOutcome(entry: Deletion, confirmed: boolean) {
  deletionView.publish({ status: 'uncertain', message: confirmed
    ? translate("Удаление подтверждено. Обновите список документов.")
    : translate("Результат удаления документа «{0}» неизвестен. Повторите запрос, чтобы получить подтверждение; документ мог быть удалён.",entry.name) });
}
async function deleteCatalogDocument(item: DocumentListItem, command: DeleteCatalogCommand): Promise<void> {
  const id = item.documentId, sessionEpoch = sessionState.sessionEpoch;
  let epoch = sessionState.navigationEpoch;
  const entry = catalogDeletions.get(id) ?? {operation:prepareDocumentCommand(id,'delete-document',command),expectedRevision:command.expectedRevision};
  catalogDeletions.set(id,entry);
  const active = () => sessionState.sessionEpoch === sessionEpoch && sessionState.navigationEpoch === epoch && catalogDeletions.get(id) === entry;
  const refresh = async () => {
    const loading = loadList(); epoch = sessionState.navigationEpoch; await loading;
    return active() && shellState.getSnapshot().catalog !== null;
  };
  const result = await entry.operation.execute({request,isCurrent:active,
    validate:confirmation=>{if(confirmation.revision!==(entry.expectedRevision===null?0:entry.expectedRevision+1))throw new TypeError(translate("Некорректная ревизия удаления"));},
    synchronize:refresh});
  if (!active()) {
    if(catalogDeletions.get(id)===entry&&(result.kind==='rejected'||result.kind==='conflict'))catalogDeletions.delete(id);
    return;
  }
  if (result.kind === 'confirmed' && result.synchronization === 'synced') {
    catalogDeletions.delete(id); message(translate("Документ удалён."));
  } else if (result.kind === 'conflict' || result.kind === 'rejected') {
    await refresh();
    if(active()){catalogDeletions.delete(id);message('',errorMessage(result.error));}
  } else if (result.kind === 'uncertain' || result.kind === 'confirmed') {
    setRetry(()=>deleteCatalogDocument(item,command));
    message('',result.kind==='confirmed'?translate("Удаление подтверждено. Повторите обновление списка."):translate("Результат удаления неизвестен. Повторите запрос: документ мог быть удалён."));
  }
}

async function deleteDocument() {
  if (deletion || !getDocumentId() || getDocumentRole() !== 'Owner' || getRevision() === null || !Number.isSafeInteger(getRevision()) || shellState.getSnapshot().view !== 'editor') return;
  const id = getDocumentId()!, expectedRevision = getRevision()!, epoch = sessionState.navigationEpoch, session = sessionState.sessionEpoch;
  const name = documentShell.getSnapshot().title ?? '';
  if (!(await confirmDeletion(translate("Удалить документ «{0}»?\nЭто действие нельзя отменить.",name)))) return;
  if (deletion || id !== getDocumentId() || expectedRevision !== getRevision() || epoch !== sessionState.navigationEpoch || session !== sessionState.sessionEpoch || getDocumentRole() !== 'Owner' || shellState.getSnapshot().view !== 'editor') return;
  deletion = { id, name, expectedRevision, operation: createDocumentCommand(id,'delete-document',{expectedRevision}) };
  void submitDeletion(deletion);
}
function retryDeletion() {
  if(!deletion)return;
  const state=deletion.operation.getSnapshot();
  if(state.kind==='uncertain'||state.kind==='confirmed')void submitDeletion(deletion);
}
async function submitDeletion(entry: Deletion): Promise<void> {
  const previous=entry.operation.getSnapshot();
  if (deletion !== entry || previous.kind === 'pending' ||
      (previous.kind === 'confirmed' && previous.synchronization === 'pending')) return;
  const id=entry.id,sessionEpoch=sessionState.sessionEpoch;
  let epoch=sessionState.navigationEpoch;
  const active=()=>deletion===entry&&sessionState.sessionEpoch===sessionEpoch&&
    (epoch===sessionState.navigationEpoch||entry.accessLossEpoch===sessionState.navigationEpoch);
  deletionView.publish({status:'pending',message:translate("Удаление документа…")});
  const refresh=async()=>{
    navigateHome();
    const loading=loadList();epoch=sessionState.navigationEpoch;await loading;
    return active()&&shellState.getSnapshot().catalog!==null;
  };
  const result=await entry.operation.execute({request,isCurrent:active,
    validate:confirmation=>{if(confirmation.revision!==entry.expectedRevision+1)throw new TypeError(translate("Некорректная ревизия удаления"));},
    synchronize:refresh});
  if(!active()){
    if(deletion===entry&&sessionState.sessionEpoch===sessionEpoch){
      if(result.kind==='rejected'||result.kind==='conflict')resetDeletion();
      else if(result.kind==='confirmed'||result.kind==='uncertain')showDeletionOutcome(entry,result.kind==='confirmed');
    }
    return;
  }
  if(result.kind==='confirmed'&&result.synchronization==='synced'){
    resetDeletion();message(translate("Документ удалён."));return;
  }
  if(result.kind==='confirmed'||result.kind==='uncertain'){
    if(getDocumentId()===id)shellState.patch({view:'none'});
    showDeletionOutcome(entry,result.kind==='confirmed');
    return;
  }
  if(result.kind==='conflict'||result.kind==='rejected'){
    const error=result.error,status=statusOf(error);
    resetDeletion();
    if(status===403||status===404){
      const explanation=status===403?translate("Нет прав на удаление документа или доступ к нему потерян."):translate("Документ уже удалён или больше недоступен.");
      navigateHome();const loading=loadList(),nextEpoch=sessionState.navigationEpoch;await loading;
      if(sessionState.sessionEpoch===sessionEpoch&&nextEpoch===sessionState.navigationEpoch)message('',explanation);
    }else if(result.kind==='conflict'){
      const reopening=openDocument(id),nextEpoch=sessionState.navigationEpoch;await reopening;
      if(sessionState.sessionEpoch===sessionEpoch&&nextEpoch===sessionState.navigationEpoch&&getDocumentId()===id)message('',translate("Документ изменился. Проверьте обновлённую ревизию и повторите удаление."));
    }else{message('',errorMessage(error));}
  }
}

async function renameDocument(retry=false) {
  if (documentShell.getSnapshot().renameBusy || !getDocumentId() || !canEditDocument(getDocumentRole())) return;
  const id=getDocumentId()!, epoch=sessionState.navigationEpoch, sessionEpoch=sessionState.sessionEpoch;
  const name=documentShell.getSnapshot().renameName.trim();
  if(!renames.has(id)){
    if(name===documentShell.getSnapshot().title)return;
    if(!validDocumentCatalogName(name)){
      documentShell.patch({renameError:translate("Укажите непустые части имени через /.")});return;
    }
  }
  const previous=renames.get(id);
  if(previous&&!retry){restoreRename(id);return;}
  if(!previous&&retry)return;
  const entry=previous??{operation:createDocumentCommand(id,'rename-document',{name}),name};
  const {operation}=entry;
  renames.set(id,entry);
  const active=()=>renames.get(id)===entry&&sessionState.sessionEpoch===sessionEpoch&&sessionState.navigationEpoch===epoch&&getDocumentId()===id&&canEditDocument(getDocumentRole());
  documentShell.patch({renameBusy:true,renameStatus:translate("Сохранение имени…"),renameError:''});
  try{
    const result=await operation.execute({request,isCurrent:active,synchronize:async confirmation=>{
      const synchronized=await refresh(sessionState.navigationSignal,active,confirmation.revision);
      return synchronized===true&&(getRevision()??-1)>=confirmation.revision;
    }});
    if(!active()){
      if(renames.get(id)===entry&&(result.kind==='rejected'||result.kind==='conflict'))renames.delete(id);
      return;
    }
    if(result.kind==='confirmed'&&result.synchronization==='synced'){
      renames.delete(id);documentShell.patch({renameName:documentShell.getSnapshot().title,renameRetry:false,renameStatus:translate("Имя документа изменено.")});
    }else if(result.kind==='conflict'||result.kind==='rejected'){
      renames.delete(id);documentShell.patch({renameRetry:false,renameStatus:'',renameError:errorMessage(result.error)});
    }else if(result.kind==='uncertain'||result.kind==='confirmed'){
      documentShell.patch({renameRetry:true,renameStatus:'',renameError:result.kind==='confirmed'?translate("Команда подтверждена. Повторите обновление документа."):translate("Результат неизвестен. Повторите сохранение с исходным именем.")});
    }
  }finally{
    if(sessionState.sessionEpoch===sessionEpoch&&sessionState.navigationEpoch===epoch&&getDocumentId()===id){
      documentShell.patch({renameBusy:false});
    }
  }
}

function restoreRename(id:string|null){
  const entry=id?renames.get(id):undefined;
  if(!entry)return;
  const state=entry.operation.getSnapshot();
  documentShell.patch({renameName:entry.name,renameRetry:true,renameStatus:'',
    renameError:state.kind==='confirmed'?translate("Команда подтверждена. Повторите обновление документа."):translate("Результат предыдущего переименования неизвестен. Повторите исходную операцию.")});
}
// Only an automatic loss-of-access closure may transfer a pending deletion to
// the new navigation epoch. Ordinary user navigation must not do so.
function detachDeletionOnAccessLoss(id:string,close:()=>void):boolean {
  const entry=deletion;
  if(!entry||entry.id!==id||getDocumentId()!==id)return false;
  close();
  if(deletion===entry)entry.accessLossEpoch=sessionState.navigationEpoch;
  return true;
}
return {deleteCatalogDocument,deleteDocument,retryDeletion,renameDocument,restoreRename,leaveDeletion,detachDeletionOnAccessLoss,
  get deletingId(){return deletion?.id??null;},
  discardDocument(id:string,keepDeletion=false){catalogDeletions.delete(id);renames.delete(id);if(deletion?.id===id&&!keepDeletion)resetDeletion();},
  clear(){catalogDeletions.clear();renames.clear();resetDeletion();}};
}
