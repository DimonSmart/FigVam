import { t as translate } from "../../i18n/language";
import { formatBytes } from '../../core/format-bytes';
import { requestConfirmation } from '../../ui/confirmation';
import { useEffect, useRef, useState } from 'react';
import { createViewModel } from '../../app/view-model';
import type { DocumentListItem } from '../../api/document-list';
import { Menu } from '@base-ui/react/menu';
import { Dialog } from '@base-ui/react/dialog';
import { Button } from '../../ui/Button';
import { Ellipsis, Info, Trash2 } from 'lucide-react';

export interface DeleteCatalogCommand {
  commandId: string;
  expectedRevision: number | null;
}

type LoadCover = (path:string, signal:AbortSignal)=>Promise<Blob>;
type DeleteDocument = (item: DocumentListItem, command: DeleteCatalogCommand) => Promise<void>;

const roleLabels: Readonly<Partial<Record<string, string>>> = {
  Owner: translate("Владелец"), Editor: translate("Редактор"), Viewer: translate("Просмотр"),
};
const compatibilityLabels: Readonly<Partial<Record<string, string>>> = {
  PROFILE_UNAVAILABLE: translate("Профиль не установлен"), INVALID_PROFILE: translate("Некорректный профиль"),
  UNSUPPORTED_STORAGE_SCHEMA: translate("Несовместимый формат хранения"), METADATA_UNAVAILABLE: translate("Метаданные недоступны"),
};

function DocumentCover({item,loadCover}:{item:DocumentListItem;loadCover:LoadCover}){
  const target=useRef<HTMLImageElement>(null);
  const [url,setUrl]=useState<string>();
  const [failed,setFailed]=useState(false);
  useEffect(()=>{
    const controller=new AbortController();
    let objectUrl:string|undefined;
    const element=target.current;
    if(!element||!item.coverAssetId||item.compatibilityIssue)return;
    const observer=new IntersectionObserver(entries=>{
      if(!entries.some(entry=>entry.isIntersecting))return;
      observer.disconnect();
      const path='/api/v1/documents/'+encodeURIComponent(item.documentId)+'/assets/'+encodeURIComponent(item.coverAssetId!)+'?thumbnail=true'+(item.revision===null?'':'&revision='+item.revision);
      void loadCover(path,controller.signal).then(blob=>{
        if(controller.signal.aborted)return;
        objectUrl=URL.createObjectURL(blob);setUrl(objectUrl);
      },()=>{if(!controller.signal.aborted)setFailed(true);});
    },{rootMargin:'100px'});
    observer.observe(element);
    return()=>{observer.disconnect();controller.abort();if(objectUrl)URL.revokeObjectURL(objectUrl);};
  },[item.documentId,item.coverAssetId,item.revision,item.compatibilityIssue,loadCover]);
  return <div className="document-art" aria-hidden="true">
    {(!url||failed)&&<div className="document-art-window"><div className="document-art-content">
      <div className="document-art-rail"/><div className="document-art-lines"><span/><span/><span/></div>
    </div></div>}
    {item.coverAssetId&&!failed&&!item.compatibilityIssue&&<img ref={target} className="document-cover-image" data-loaded={!!url} alt="" src={url} onError={()=>setFailed(true)}/>}
  </div>;
}

function DocumentCard({ item, onDelete,loadCover }: { item: DocumentListItem; onDelete: DeleteDocument;loadCover:LoadCover }) {
  const command = useRef<DeleteCatalogCommand | null>(null);
  const [busy, setBusy] = useState(false);
  const [detailsOpen, setDetailsOpen] = useState(false);
  const menuTrigger = useRef<HTMLButtonElement>(null);
  const revision = item.revision;
  const isOwner = item.role === 'Owner';
  const expectedRevision = revision !== null && Number.isSafeInteger(revision) && revision >= 0 ? revision : null;
  const role = roleLabels[item.role] ?? item.role;
  async function remove() {
    if (!isOwner || busy) return;
    if (!command.current && !(await requestConfirmation(translate("Удалить документ «{0}»?\nЭто действие нельзя отменить.",item.name),{action:translate("Удалить")}))) return;
    command.current ??= { commandId: crypto.randomUUID(), expectedRevision };
    setBusy(true);
    try { await onDelete(item, command.current); }
    finally { setBusy(false); }
  }
  return <li>
    <DocumentCover key={item.documentId+':'+item.coverAssetId+':'+item.revision} item={item} loadCover={loadCover}/>
    <div className="document-card-meta">
      {item.compatibilityIssue
        ? <span className="document-unavailable-name">{item.name}</span>
        : <a href={`/documents/${encodeURIComponent(item.documentId)}`} data-navigation="">{item.name}</a>}
      <span className="document-role">
        {!isOwner && <>{role} · </>}
        <span className="document-size" title={translate("Размер базы документа, включая историю")}>{item.storageBytes === null ? translate("Размер недоступен") : formatBytes(item.storageBytes)}</span>
      </span>
      {item.compatibilityIssue && <span className="document-compatibility">
        {item.compatibilityIssue === 'UNSUPPORTED_PROFILE_VERSION'
          ? translate("Несовместимый профиль: v{0} (текущий v{1})",item.profileVersion,item.currentProfileVersion)
          : compatibilityLabels[item.compatibilityIssue] ?? translate("Документ недоступен")}
      </span>}
    </div>
    <Menu.Root modal={false}>
      <Menu.Trigger ref={menuTrigger} className="document-card-menu-trigger" aria-label={translate("Действия с документом «{0}»",item.name)}
        title={translate("Действия с документом")} disabled={busy}><Ellipsis size={20} aria-hidden="true"/></Menu.Trigger>
      <Menu.Portal>
        <Menu.Positioner className="document-card-menu-positioner" align="end" sideOffset={4}>
          <Menu.Popup className="document-card-menu">
            <Menu.Item className="document-card-menu-item" onClick={()=>setDetailsOpen(true)}><Info size={16} aria-hidden="true"/>{translate("Сведения о документе")}</Menu.Item>
            {isOwner && <Menu.Item className="document-card-menu-delete" disabled={busy}
              onClick={() => void remove()}>
              <Trash2 size={16} aria-hidden="true"/>{translate("Удалить документ")}</Menu.Item>}
            {isOwner && expectedRevision === null && <div className="document-card-menu-note">{translate("Удаление недоступного документа без проверки ревизии")}</div>}
          </Menu.Popup>
        </Menu.Positioner>
      </Menu.Portal>
    </Menu.Root>
    <Dialog.Root open={detailsOpen} onOpenChange={setDetailsOpen}>
      <Dialog.Portal>
        <Dialog.Backdrop className="home-dialog-backdrop"/>
        <Dialog.Popup className="home-dialog" finalFocus={menuTrigger}>
          <Dialog.Title className="home-dialog-title">{item.name}</Dialog.Title>
          <dl className="document-card-details">
            <dt>{translate("Роль")}</dt><dd>{role}</dd>
            {item.profileVersion!==null&&item.profileVersion>0&&<><dt>{translate("Профиль")}</dt><dd title={item.profileId??undefined}>v{item.profileVersion}</dd></>}
            {item.storageSchemaVersion!==null&&<><dt>{translate("Хранилище")}</dt><dd>v{item.storageSchemaVersion}</dd></>}
            <dt>{translate("Размер на диске")}</dt><dd>{item.storageBytes === null ? translate("Недоступен") : formatBytes(item.storageBytes)}</dd>
            <dt>{translate("Ревизия")}</dt><dd>{revision??translate("Недоступна")}</dd>
          </dl>
          <div className="home-dialog-actions"><Dialog.Close render={<Button/>}>{translate("Закрыть")}</Dialog.Close></div>
        </Dialog.Popup>
      </Dialog.Portal>
    </Dialog.Root>
  </li>;
}

function DocumentList({items,onDelete,loadCover}:{items:DocumentListItem[];onDelete:DeleteDocument;loadCover:LoadCover}){
  return <>{items.map(item=><DocumentCard key={item.documentId} item={item} onDelete={onDelete} loadCover={loadCover}/>)}</>;
}
export function createDocumentListModel(){return createViewModel(DocumentList);}
export function createDocumentListView(model: ReturnType<typeof createDocumentListModel>, onDelete: DeleteDocument,loadCover:LoadCover) {
  const render = (items: DocumentListItem[]) => model.publish({items,onDelete,loadCover});
  return { render, clear: () => render([]) };
}
