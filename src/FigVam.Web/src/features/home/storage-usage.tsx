import { t as translate } from "../../i18n/language";
import { useEffect, useState } from 'react';
import { AlertTriangle, HardDrive } from 'lucide-react';
import { Dialog } from '@base-ui/react/dialog';
import { Button } from '../../ui/Button';
import type { UserStorageUsage } from '../../api/document-list';
import { formatBytes } from '../../core/format-bytes';
import { errorMessage } from '../../api/decode';

export function quotaState(usage: UserStorageUsage | null): 'normal' | 'near' | 'exceeded' {
  if (usage?.readOnly) return 'exceeded';
  if (!usage || usage.ownedStorageBytes === null || usage.userQuotaBytes === null) return 'normal';
  const ratio = usage.ownedStorageBytes / usage.userQuotaBytes;
  return ratio >= 1 ? 'exceeded' : ratio >= .8 ? 'near' : 'normal';
}

function quotaMessage(usage: UserStorageUsage, state: 'near' | 'exceeded') {
  if (usage.ownedStorageBytes === null) return translate("Хранилище владельца заполнено. Только чтение.");
  const title = state === 'near' ? translate("Хранилище почти заполнено") : translate("Квота хранилища достигнута");
  return translate("{0}: {1} из {2}.{3}",title,formatBytes(usage.ownedStorageBytes),formatBytes(usage.userQuotaBytes!),state === 'exceeded' ? ' Только чтение.' : '');
}

export function CatalogStorageUsage({usage}: {usage: UserStorageUsage}) {
  const state = quotaState(usage);
  return <div className="home-storage" title={translate("Размер файлов вашего хранилища, включая историю и ещё не очищенные удалённые документы")}>
    <p id="home-storage">{translate("Мои документы: ")}{usage.ownedStorageBytes === null ? translate("размер недоступен") : formatBytes(usage.ownedStorageBytes)}
      {usage.userQuotaBytes !== null && <> / {formatBytes(usage.userQuotaBytes)}</>}</p>
    {state !== 'normal' && <p className="storage-quota-warning" data-severity={state} role="status"><AlertTriangle size={15} aria-hidden="true"/>{quotaMessage(usage,state)}</p>}
  </div>;
}

export type MaintenanceResult = {beforeBytes:number; afterBytes:number; compacted:boolean};
export type StorageControls = {
  read(signal:AbortSignal):Promise<UserStorageUsage>;
  maintain(clearHistory:boolean,deleteSavedVersions:boolean):Promise<MaintenanceResult>;
};

/** The status row reads independently of foreground editing. */
export function EditorStorageIndicator({active,controls}: {active:boolean;controls:StorageControls}) {
  const [usage,setUsage]=useState<UserStorageUsage|null>(null);
  const [open,setOpen]=useState(false),[clearHistory,setClearHistory]=useState(false),[deleteVersions,setDeleteVersions]=useState(false);
  const [busy,setBusy]=useState(false),[feedback,setFeedback]=useState('');
  const [refreshVersion,refresh]=useState(0);
  useEffect(()=>{
    if(!active){setUsage(null);setOpen(false);return;}
    const controller=new AbortController();
    let timer:ReturnType<typeof setTimeout>|undefined;
    async function read(){
      try{const value=await controls.read(controller.signal);if(!controller.signal.aborted)setUsage(value);}
      catch{if(!controller.signal.aborted)setUsage(null);}
      finally{if(!controller.signal.aborted)timer=setTimeout(read,15000);}
    }
    void read();
    return()=>{controller.abort();clearTimeout(timer);};
  },[active,controls,refreshVersion]);
  const state=quotaState(usage);
  if(!active||!usage||(!usage.canMaintain&&state==='normal'))return null;
  const amount=usage.ownedStorageBytes===null?translate("Только чтение"):formatBytes(usage.ownedStorageBytes)+(usage.userQuotaBytes===null?'':' / '+formatBytes(usage.userQuotaBytes));
  const title=state==='normal'?translate("Занятое место"):quotaMessage(usage,state);
  async function maintain(){
    setBusy(true);setFeedback('');
    try{
      const result=await controls.maintain(clearHistory,deleteVersions);
      setFeedback(result.compacted
        ? translate("Размер до: {0}. После: {1}.",formatBytes(result.beforeBytes),formatBytes(result.afterBytes))
        : translate("Освобождённые страницы будут сжаты позже, когда база доступна."));
      setClearHistory(false);setDeleteVersions(false);refresh(v=>v+1);
    }catch(error){setFeedback(errorMessage(error));}
    finally{setBusy(false);}
  }
  return <span className="editor-storage-indicator" data-severity={state}>
    {!usage.canMaintain?<span id="editor-storage-warning" title={title} role="status"><AlertTriangle size={13} aria-hidden="true"/>{translate(" Только чтение")}</span>:
      <Dialog.Root open={open} onOpenChange={next=>{if(!busy){setOpen(next);if(next)setFeedback('');}}}>
        <Dialog.Trigger render={<Button id="editor-storage-warning" title={title} aria-label={title+' '+amount}/>}>
          {state==='normal'?<HardDrive size={13}/>:<AlertTriangle size={13}/>} <span>{state==='exceeded'?translate("Только чтение · "):''}{amount}</span>
        </Dialog.Trigger>
        <Dialog.Portal>
          <Dialog.Backdrop className="home-dialog-backdrop"/>
          <Dialog.Popup className="home-dialog">
            <Dialog.Title className="home-dialog-title">{translate("Освободить место")}</Dialog.Title>
            <Dialog.Description>{translate("Компактизация освобождает пустые страницы базы. Текущий документ сохраняется.")}</Dialog.Description>
            <p>{translate("Хранилище: ")}{amount}</p>
            {usage.documentBytes!==undefined&&<p>{translate("Размер этого документа: ")}{formatBytes(usage.documentBytes)}{translate(". Свободные страницы: ")}{formatBytes(usage.freePageBytes??0)}{translate(". Сохранённых версий: ")}{usage.savedVersionCount??0}.</p>}
            <label className="storage-maintenance-option"><input type="checkbox" checked={clearHistory} disabled={busy} onChange={event=>{setClearHistory(event.target.checked);if(!event.target.checked)setDeleteVersions(false);}}/>{translate(" Очистить историю изменений и Undo/Redo этого документа. Старые ревизии восстановить будет нельзя.")}</label>
            <label className="storage-maintenance-option"><input type="checkbox" checked={deleteVersions} disabled={!clearHistory||busy} onChange={event=>setDeleteVersions(event.target.checked)}/>{translate(" Также удалить все сохранённые версии. По умолчанию версии сохраняются.")}</label>
            <p role="status">{feedback}</p>
            <div className="home-dialog-actions"><Dialog.Close render={<Button disabled={busy}/>}>{translate("Закрыть")}</Dialog.Close><Button className="home-primary" onClick={()=>void maintain()} disabled={busy}>{busy?translate("Обслуживание…"):clearHistory?translate("Очистить и сжать"):translate("Сжать базу")}</Button></div>
          </Dialog.Popup>
        </Dialog.Portal>
      </Dialog.Root>}
  </span>;
}
