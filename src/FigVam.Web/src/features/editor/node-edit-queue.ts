import { t as translate } from '../../i18n/language';
import { ApiError, type ApiClient } from '../../api/api-client';
import { classifyCommandFailure, type DocumentCommandOperation } from '../../api/document-commands';
import { errorMessage } from '../../api/decode';
import { prepareNodeOperation, type Body, type Command, type NodeEdit } from './node-command';
import type { NodeProperties } from '../../canvas/canvas-model';
import type { NodePropertyValue, Theme } from '../../core/tokens/token-model';
import type { RawValue } from '../../ui/property-control-contract';
import { propertyLabel } from '../../ui/property-value';

export interface Context {usageTarget?:import('../components/catalog').Usage|null;authoringRoot?:string|null;authoringVariant?:string|null;documentId:string|null;documentRole:string|null;revision:number|null;screen:string|null;variantId:string|null;selection?:{id:string;name?:string|null;kind:string}|null;selectedIds?:readonly string[];selectionIntent:number;navigationEpoch:number;token:string|null;theme:Theme}
export interface Target extends Context {documentId:string;screen:string;revision:number;nodeId:string}
interface CommandSelection {intent:number;nodeIds:readonly string[]}
export interface Draft {linkedSize?:boolean;values:Map<string,RawValue>;error:string;status:string;coordinateParentId?:string}
export interface EditValue {raw:RawValue;value:NodePropertyValue;changes?:NodeEdit[]}
export interface Automatic {common:boolean;target:Target;fields:Map<string,EditValue>;due:number;rejected:boolean}
export interface Operation {completion?:Promise<void>;key:string;command:Command|'component-authoring';state:'ready'|'pending'|'uncertain'|'sync';mutation?:DocumentCommandOperation;draft:Draft;documentId:string;screen:string;selection?:CommandSelection;body:Body & {commandId:string};auto?:boolean;sent:Map<string,EditValue>;canvas?:boolean;settlePreview?:((confirmed:boolean)=>void)|null}
export const retryable=(op:Operation|undefined)=>op?.state==='uncertain'||op?.state==='sync';
export const canEdit = (role:string|null) => role === 'Owner' || role === 'Editor';
export const sameRaw = (left:RawValue|undefined, right:RawValue|undefined) => JSON.stringify(left) === JSON.stringify(right);
export const draft=():Draft=>({values:new Map<string,RawValue>(),error:'',status:''});
export const scopeKey = (context:Context) => context.documentId && context.screen && Number.isSafeInteger(context.revision) ?
  `${context.documentId}:${context.screen}` : null;

export function operationStatus(op:Operation|undefined,pending:string) {
    return op?.state==='sync'?translate("Команда подтверждена. Повторите обновление."):op?.state === 'uncertain' ? translate("Подтверждение не получено. Повторите ту же команду.") : pending;
  }


interface Options {
  request: ApiClient;
  getContext(): Context;
  prepareAutomatic(state: Draft, entry: Automatic, current: Context): Operation | {error:string} | null;
  synchronize(revision: number, isCurrent: () => boolean): Promise<boolean>;
  selectCommandResult(nodeIds: readonly string[]): void;
  closeInaccessibleDocument(status: number): void;
  previewProperties(target: Target, properties: NodeProperties): void;
  isModelReady(): boolean;
  updateControls(): void;
  render(): void;
  refresh(): void;
}

// Owns pending/uncertain writes, their captured targets, the autosave timer, and
// the edit drafts awaiting acknowledgement. It never reads or writes UI fields.
export function createNodeEditQueue({ request, getContext, prepareAutomatic, synchronize,
  selectCommandResult, closeInaccessibleDocument, previewProperties, isModelReady, updateControls, render, refresh }: Options) {
  const operations = new Map<string, Operation>();
  const automatic = new Map<Draft, Automatic>();
  let applyTimer: ReturnType<typeof setTimeout> | undefined;

  function schedule(state: Draft, target: Target, name: string, value: EditValue | undefined, immediate: boolean, previewOnly: boolean) {
    let entry = automatic.get(state);
    if (!entry) {
      entry = { common: (target.selectedIds?.length ?? 0) > 1, target, fields: new Map(), due: 0, rejected: false };
      automatic.set(state, entry);
    }
    if (value) entry.fields.set(name, value); else entry.fields.delete(name);
    entry.rejected = false;
    if (!entry.common) previewDraft(state);
    entry.due = previewOnly ? Infinity : Date.now() + (immediate ? 0 : 500);
    planApply();
  }
  function previewDraft(state: Draft) {
    const entry = automatic.get(state);
    if (entry) previewProperties(entry.target, Object.fromEntries([...entry.fields].map(([key, item]) => [key, item.value])));
  }
  function resetDraft(state: Draft) {
    const entry = automatic.get(state);
    if (entry && !entry.common) previewProperties(entry.target, {});
    automatic.delete(state);
  }
  function dropFields(state: Draft, ...names: string[]) {
    const entry = automatic.get(state);
    for (const name of names) entry?.fields.delete(name);
  }
  function commitField(state: Draft, name: string) {
    const entry = automatic.get(state);
    if (entry?.fields.has(name)) { entry.due = 0; planApply(); }
  }
  function retry(state: Draft | undefined) {
    const op = operations.get(scopeKey(getContext()) ?? '');
    if (op && retryable(op) && canEdit(getContext().documentRole)) send(op);
    else if (state) {
      const entry = automatic.get(state);
      if (entry?.rejected) { entry.rejected = false; finishApply(state); }
    }
  }
  function enqueue(op: Operation) { operations.set(op.key, op); send(op); }

  function planApply() {
    clearTimeout(applyTimer);
    const current = getContext();
    if (!current.documentId || !canEdit(current.documentRole)) return;
    const ready = [...automatic.entries()].filter(([, entry]) =>
      entry.fields.size && Number.isFinite(entry.due) && !entry.rejected && entry.target.token === current.token &&
      entry.target.documentId === current.documentId &&
      ![...operations.values()].some(op => op.documentId === entry.target.documentId));
    if (!ready.length) return;
    applyTimer = setTimeout(pumpApply, Math.max(0, Math.min(...ready.map(([, entry]) => entry.due)) - Date.now()));
  }

  function pumpApply() {
    const current = getContext();
    if (!current.documentId || !canEdit(current.documentRole)) return;
    for (const [state, entry] of automatic) {
      const target = entry.target;
      if (!entry.fields.size || entry.rejected || entry.due > Date.now() || target.token !== current.token ||
          [...operations.values()].some(op => op.documentId === target.documentId)) continue;
      if (current.documentId !== target.documentId) continue;
      const op = prepareAutomatic(state, entry, current);
      if (!op) continue;
      if ('error' in op) { entry.rejected=true;state.error=op.error;updateControls();continue; }
      operations.set(op.key, op);
      send(op);
    }
    // A new edit or completed operation will wake blocked entries; do not spin.
  }

  function cancelField(state:Draft,name:string,baseline:RawValue):RawValue {
    const sent=[...operations.values()].find(op=>op.auto&&op.draft===state)?.sent.get(name);
    const queued=automatic.get(state)?.fields;
    if(sent){
      state.values.set(name,sent.raw);
      queued?.set(name,sent);
      return sent.raw;
    }
    state.values.delete(name);
    queued?.delete(name);
    return baseline;
  }

  function finishApply(state:Draft|undefined){
    if(!state)return;
    const entry=automatic.get(state);
    if (!entry || entry.rejected) return;
    if (entry.due === Infinity) return;
    entry.due = 0;
    planApply();
  }

  function send(op:Operation) {
    if(op.state!=='pending')op.completion=executeOperation(op);
  }
  async function executeOperation(op:Operation) {
    const { token, navigationEpoch } = getContext(), adding = op.command === 'add-node';
    const visible = (view: Context) => view.documentId === op.documentId && view.navigationEpoch === navigationEpoch && view.token === token;
    const current = () => {
      const view = getContext();
      return operations.get(op.key) === op && view.token === token &&
        (op.auto || visible(view) && canEdit(view.documentRole));
    };
    op.state = 'pending';
    op.draft.error = op.draft.status = '';
    updateControls();
    let confirmed = false;
    try {
      if(!op.mutation){
        try{if(op.command==='component-authoring')throw new Error('Missing component command');op.mutation=prepareNodeOperation({...op,command:op.command});}
        catch(error){operations.delete(op.key);op.draft.error=errorMessage(error);const entry=automatic.get(op.draft);if(entry)entry.rejected=true;return;}
      }
      const outcome=await op.mutation.execute({request,isCurrent:current,
        validate:ack=>{if(op.command==='component-authoring')return;if(op.command==='edit-nodes' ? ack.revision!==Number(op.body.expectedRevision)+1 : ack.nodeId!==op.body.nodeId)throw new TypeError(translate("Некорректное подтверждение элемента"));},
        synchronize:async ack=>{
          const view=getContext();
          const activeDocument=visible(view)&&canEdit(view.documentRole);
          const activeSync=()=>current()&&visible(getContext());
          return !op.auto||activeDocument?synchronize(ack.revision,op.auto?activeSync:current):true;
        }});
      if(operations.get(op.key)!==op)return;
      if(outcome.kind==='rejected'||outcome.kind==='conflict')throw outcome.error;
      if(outcome.kind!=='confirmed'){op.state='uncertain';return;}
      confirmed=true;
      if(outcome.synchronization!=='synced'){op.state='sync';return;}
      const result=outcome.confirmation;
      const selection = current() ? op.selection : undefined;
      operations.delete(op.key);
      const view = getContext();
      if (selection && view.screen === op.screen && view.selectionIntent === selection.intent)
        selectCommandResult(selection.nodeIds);
      if (op.command === 'remove-node-properties' || op.command === 'remove-screen-variant-override') {
        const removed=Array.isArray(op.body.properties)?op.body.properties:op.body.property?[op.body.property]:[];
        for(const property of removed)op.draft.values.delete(property);
      } else if (op.auto) {
        const entry = automatic.get(op.draft);
        for (const [name, item] of op.sent) {
          if (sameRaw(op.draft.values.get(name), item.raw)) op.draft.values.delete(name);
          if (entry && sameRaw(entry.fields.get(name)?.raw, item.raw)) entry.fields.delete(name);
        }
        if (!op.draft.values.has('x') && !op.draft.values.has('y')) op.draft.coordinateParentId = undefined;
        if (entry) {
          if (!entry.common&&visible(view)) previewProperties(entry.target, Object.fromEntries([...entry.fields].map(([key, item]) => [key, item.value])));
          entry.target.revision = result.revision;
        }
        if(!op.draft.values.has('width')&&!op.draft.values.has('height'))op.draft.linkedSize=false;
        if (!op.draft.values.size) automatic.delete(op.draft);
      } else {
        op.draft.values.clear();
        op.draft.coordinateParentId = undefined;
      }
      op.draft.status = adding ? translate("Элемент добавлен.") : op.canvas ? translate("Геометрия сохранена.") : translate("Свойства сохранены.");
      if (visible(view) && scopeKey(view) === op.key && (!op.auto || isModelReady())) render();
    } catch (error) {
      if (!(error instanceof ApiError) || classifyCommandFailure(error,current())==='uncertain') op.state = 'uncertain';
      else {
        operations.delete(op.key);
        if (error.code === 'DOCUMENT_NOT_FOUND') {
          if(visible(getContext()))closeInaccessibleDocument(error.status);
          return;
        }
        const property = error.property ? `${propertyLabel(error.property)} · ` : '';
        const conversionError = error.code?.startsWith('FRAME_CONVERSION_');
        op.draft.error = property + (conversionError ? error.message : error.detail || error.message);
        if (op.auto && automatic.has(op.draft)) {
          const entry=automatic.get(op.draft);if(entry){entry.rejected=true;if(!entry.common&&visible(getContext()))previewProperties(entry.target,{});}
        }
      }
    } finally {
      op.settlePreview?.(confirmed);
      op.settlePreview = null;
      refresh();
      planApply();
    }
  }

  async function flushDrafts(hasDirtyDraft:()=>boolean){
    const origin=getContext();
    while(hasDirtyDraft()){
      const current=getContext();
      if(current.documentId!==origin.documentId||current.navigationEpoch!==origin.navigationEpoch||
        current.token!==origin.token||!canEdit(current.documentRole))return 'stale';
      const operation=[...operations.values()].find(op=>op.documentId===current.documentId);
      if(operation){
        if(operation.state!=='pending'||!operation.completion)return operation.state;
        await operation.completion;
        continue;
      }
      const ready=[...automatic.values()].filter(entry=>entry.target.documentId===current.documentId&&
        entry.target.token===current.token&&!entry.rejected&&entry.fields.size&&Number.isFinite(entry.due));
      if(!ready.length)return 'unsaved';
      for(const entry of ready)entry.due=0;
      pumpApply();
      if(![...operations.values()].some(op=>op.documentId===current.documentId))return 'unsaved';
    }
    return 'saved';
  }

  function clearDocument(id: string) {
    clearTimeout(applyTimer);
    applyTimer = undefined;
    for (const op of operations.values()) if (op.documentId === id) op.settlePreview = null;
    for (const [state, entry] of automatic) if (entry.target.documentId === id) automatic.delete(state);
    for (const key of operations.keys()) if (key.startsWith(id + ':')) operations.delete(key);
    planApply();
  }
  function clear() { clearTimeout(applyTimer); automatic.clear(); operations.clear(); }
  return { schedule, enqueue, retry, finishApply, cancelField, previewDraft, resetDraft, dropFields, commitField, planApply, flushDrafts, clearDocument, clear,
    getAutomatic: (state: Draft) => automatic.get(state),
    getOperation: (key: string) => operations.get(key),
    findAutomatic: (state: Draft) => [...operations.values()].find(op => op.auto && op.draft === state),
    hasAutomatic: (documentId: string | null) => [...automatic.values()].some(entry => entry.target.documentId === documentId && entry.fields.size > 0),
    hasDirtyOperation: (documentId: string | null) => [...operations.values()].some(op => op.documentId === documentId && op.auto) };
}
