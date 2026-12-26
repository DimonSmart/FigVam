import { t as translate } from "../../i18n/language";
import { useEffect, useState } from 'react';
import { prepareDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';
import { SizeEditor, SizeNumberField, screenSizePresets, sizeSummary } from '../../ui/SizeEditor';
import { InlineError, StatusMessage } from '../../ui/Feedback';

function ResizeView({available, visible, draft, readOnly, pending, retry, error, change, apply, cancel, repeat}: {
  available: boolean; visible:boolean; draft: Record<Axis,string>; readOnly: boolean; pending: boolean;
  retry: boolean; error: string; change(axis: Axis,value: string): void; apply(): void; cancel(): void; repeat(): void;
}) {
  const [open,setOpen]=useState(false);
  useEffect(()=>{if(!visible)setOpen(false);},[visible]);
  const feedback=<><Button id="resize-retry" hidden={!retry} onClick={repeat}>{translate("Повторить")}</Button>
    <StatusMessage id="screen-size-status">{pending?translate("Сохранение…"):''}</StatusMessage>
    <InlineError id="screen-size-error">{error}</InlineError></>;
  const field=(axis:Axis)=><SizeNumberField label={axis==='width'?translate("Ширина"):translate("Высота")} id={'resize-'+axis}
    min={0} required readOnly={readOnly} value={draft[axis]}
    onChange={event=>change(axis,event.currentTarget.value)}
    onKeyDown={event=>{
      if(event.nativeEvent.isComposing)return;
      if(event.key==='Enter'){event.preventDefault();apply();}
      if(event.key==='Escape'&&!readOnly){cancel();}
    }}/>;
  const dimensions=draft.width+'x'+draft.height;
  const preset=screenSizePresets.some(item=>item.value===dimensions)?dimensions:'custom';
  return <section aria-labelledby="screen-size-title" hidden={!visible}>
    <h2 id="screen-size-title" className="visually-hidden">{translate("Размер экрана")}</h2>
    <p id="screen-size-empty" hidden={available}>{translate("Выберите экран.")}</p>
    <form id="screen-resize" hidden={!available} noValidate onSubmit={event => {event.preventDefault(); apply();}}
      onBlur={event => {if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget)) apply();}}>
      <SizeEditor label={translate("Размер экрана")} summary={sizeSummary(draft.width,draft.height)} open={open} onOpenChange={setOpen} feedback={open?feedback:undefined} width={field('width')} height={field('height')} disabled={readOnly}
        preset={{label:translate("Стандартный размер выбранного экрана"),value:preset,options:screenSizePresets,
          onChange:value=>{const [width,height]=value.split('x');if(width&&height){change('width',width);change('height',height);apply();}}}}
        onSwap={()=>{change('width',draft.height);change('height',draft.width);apply();}}/>
      {!open&&feedback}
    </form>
  </section>;
}

import type { components } from '../../api/schema.generated';

type Axis = 'width' | 'height';
type ResizeBody = components['schemas']['ResizeScreenRequest'];
interface Operation { body: ResizeBody; mutation: DocumentCommandOperation; state: 'ready' | 'pending' | 'uncertain' | 'sync' }
interface ResizeWorkspace { isEditorVisible(): boolean; 
  documentId: string | null; documentRole: string | null; selectedScreen: string | null; hasLayerSelection:boolean;
  screensItems: { id: string; dimensions: { width: number; height: number } }[];
  generation: number; token: string | null; navigationEpoch: number; revision: number | null;
}
interface ResizeOptions {
  model:ReturnType<typeof createScreenResizeModel>;
  request(path: string, options: RequestInit): Promise<unknown>;
  refreshPages(revision?: number): Promise<unknown>;
  workspace: ResizeWorkspace;
}
export function createScreenResizeModel(){return createViewModel(ResizeView);}
export function createScreenResize({ model, request, refreshPages, workspace }: ResizeOptions) {
  const resizeOperations = new Map<string, Operation>();
  let resizeDraftScreen: string | null = null, resizeError: string | null = null, resizeTimer: ReturnType<typeof setTimeout> | undefined;
  const dirtyAxes = new Set<Axis>();
  const draft: Record<Axis, string> = { width: '', height: '' };
  function resizeKey(id: string | null, screen: string | null) { return `${id}:${screen}`; }
  function renderScreenSize() {
    const screen = workspace.screensItems.find(item => item.id === workspace.selectedScreen);
    const operation = screen && resizeOperations.get(resizeKey(workspace.documentId, screen.id));
    if (resizeDraftScreen !== (screen?.id ?? null)) {
      resizeDraftScreen = screen?.id ?? null; dirtyAxes.clear(); resizeError = null;
    }
    if (screen) {
      for (const axis of ['width', 'height'] as const) {
        const sent = operation && operation.body[axis === 'width' ? 'updateWidth' : 'updateHeight'];
        if (sent) draft[axis] = String(operation.body.dimensions[axis]);
        else if (!dirtyAxes.has(axis)) draft[axis] = String(screen.dimensions[axis]);
      }
    }
    const canEdit = ['Owner','Editor'].includes(workspace.documentRole ?? '');
    model.publish({
      available:!!screen,visible:!!screen&&!workspace.hasLayerSelection,
      draft:{...draft},readOnly:!canEdit||!!operation,pending:operation?.state==='pending',
      retry:operation?.state==='uncertain'||operation?.state==='sync',error:operation?.state==='uncertain'?translate("Не удалось определить результат сохранения. Повторите."):operation?.state==='sync'?translate("Размер сохранён, но экран не обновился. Повторите."):resizeError??'',
      change,apply:applyResize,cancel:cancelDraft,repeat
    });
  }
  function change(axis: Axis, value: string) {
    draft[axis] = value; dirtyAxes.add(axis); resizeError = null;
    clearTimeout(resizeTimer);
    const screen = workspace.selectedScreen, doc = workspace.documentId;
    resizeTimer = setTimeout(() => {
      if (screen === workspace.selectedScreen && doc === workspace.documentId) applyResize();
    }, 500);
    renderScreenSize();
  }
  function cancelDraft() {
    clearTimeout(resizeTimer); dirtyAxes.clear(); resizeError = null; renderScreenSize();
  }
  function applyResize() {
    clearTimeout(resizeTimer);
    if (!dirtyAxes.size) return;
    if (!workspace.documentId || !workspace.selectedScreen || !['Owner', 'Editor'].includes(workspace.documentRole ?? '')) return;
    const width = draft.width === '' ? NaN : Number(draft.width), height = draft.height === '' ? NaN : Number(draft.height);
    if (!Number.isFinite(width) || !Number.isFinite(height) || width < 0 || height < 0) {
      resizeError = translate("Введите конечные неотрицательные ширину и высоту."); renderScreenSize(); return;
    }
    const key = resizeKey(workspace.documentId, workspace.selectedScreen);
    if (resizeOperations.has(key)) return;
    const saved = workspace.screensItems.find(item => item.id === workspace.selectedScreen)?.dimensions;
    const updateWidth = dirtyAxes.has('width') && saved?.width !== width;
    const updateHeight = dirtyAxes.has('height') && saved?.height !== height;
    if (!updateWidth && !updateHeight) { dirtyAxes.clear(); return; }
    const body:ResizeBody={commandId:crypto.randomUUID(),screenId:workspace.selectedScreen,dimensions:{width,height},updateWidth,updateHeight};
    const operation: Operation = {body,mutation:prepareDocumentCommand(workspace.documentId,'resize-screen',body),state:'ready'};
    resizeError = null; resizeOperations.set(key, operation); sendResize(workspace.documentId, workspace.selectedScreen, operation);
  }
  function repeat() {
    const operation = resizeOperations.get(resizeKey(workspace.documentId, workspace.selectedScreen));
    if (workspace.documentId && workspace.selectedScreen && (operation?.state === 'uncertain' || operation?.state === 'sync'))
      void sendResize(workspace.documentId, workspace.selectedScreen, operation);
  }
  async function sendResize(id: string, screen: string, operation: Operation) {
    const key=resizeKey(id,screen),epoch=workspace.navigationEpoch,requestToken=workspace.token;
    if(operation.state==='pending'||resizeOperations.get(key)!==operation)return;
    const active=()=>workspace.navigationEpoch===epoch&&workspace.documentId===id&&workspace.token===requestToken&&workspace.isEditorVisible()&&resizeOperations.get(key)===operation;
    operation.state='pending';renderScreenSize();
    try{
      const result=await operation.mutation.execute({request,isCurrent:active,synchronize:async confirmation=>{
        await refreshPages(confirmation.revision);
        return active()&&(workspace.revision??-1)>=confirmation.revision;
      }});
      if(resizeOperations.get(key)!==operation)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced'){
        resizeOperations.delete(key);if(workspace.documentId===id&&workspace.selectedScreen===screen)dirtyAxes.clear();
      }else if(result.kind==='confirmed')operation.state='sync';
      else if(result.kind==='uncertain')operation.state='uncertain';
      else if(result.kind==='rejected'||result.kind==='conflict'){
        const visible=active()&&workspace.selectedScreen===screen;
        resizeOperations.delete(key);if(visible){dirtyAxes.clear();resizeError=result.error instanceof Error?result.error.message:String(result.error);}
      }
    }finally{if(workspace.token===requestToken&&workspace.documentId===id&&workspace.selectedScreen===screen&&workspace.isEditorVisible())renderScreenSize();}
  }

  renderScreenSize();
  return {
    render: renderScreenSize,
    dispose() { clearTimeout(resizeTimer); model.clear(); resizeOperations.clear(); },
    resetDraft() { clearTimeout(resizeTimer); dirtyAxes.clear(); resizeError = null; resizeDraftScreen = null; },
    discardDocument(doc:string) { clearTimeout(resizeTimer);for(const id of resizeOperations.keys())if(id.startsWith(doc+':'))resizeOperations.delete(id);dirtyAxes.clear();resizeError=null;resizeDraftScreen=null; },
    clear() { clearTimeout(resizeTimer); resizeOperations.clear(); resizeDraftScreen = null; dirtyAxes.clear(); resizeError = null; }
  };
}
