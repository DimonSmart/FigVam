import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { createLayersModel, type LayerItem, type MetadataKind } from './layer-views';
export { createLayersModel } from './layer-views';
import { prepareDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import { flushSync } from 'react-dom';
import type { ApiClient } from '../../api/api-client';
import { ApiError } from '../../api/api-client';
import { requiredRecord, array, text, errorMessage, aborted } from '../../api/decode';
import type { LayerContext } from '../../canvas/layer-drag';
import { readScreenSourceNodes, type ScreenSourceNode } from '../../canvas/screen-source-nodes';
import type { components } from '../../api/schema.generated';
type Schema=components['schemas'];
interface Workspace { isEditorVisible(): boolean; documentId:string|null;documentRole:string|null;selectedScreen:string|null;revision:number|null;navigationEpoch:number;token:string|null}
type Work=(signal:AbortSignal,current:()=>boolean)=>Promise<unknown>;
interface Options {editLayerProperties(id:string,properties:Record<string,{type:'boolean';value:boolean}>):boolean;deleteMultiple(ids:string[]):boolean;setMoveEnabled(enabled:boolean):void;model:ReturnType<typeof createLayersModel>;element(id:string):HTMLElement;request:ApiClient;workspace:Workspace;runPageRefresh(work:Work):Promise<unknown>;readCurrentPages(signal:AbortSignal,isCurrent:()=>boolean,reveal?:string[],revision?:number):Promise<unknown>;closeInaccessibleDocument(status:number):void;message(status?:string,error?:string):void;onSelectionIntent():void;onSelectionCleared():void;onLayerSelected():void;beforeSelectionChange?(next:()=>void):boolean;cachedSourceNodes(documentId:string,screen:string,revision:number):ScreenSourceNode[]|undefined}
type State='ready'|'pending'|'uncertain'|'sync'|'rejected';
interface Metadata {id?:string;name?:string|null;semanticKey?:string|null;error?:string}
type MetadataOperation=({kind:'name';body:{commandId:string;nodeId:string;name:string};state:State}|{kind:'key';body:{commandId:string;nodeId:string;semanticKey:string|null};state:State}) & {mutation?:DocumentCommandOperation};
interface DeleteOperation {doc:string;screen:string;name:string;body:{commandId:string;nodeId:string};state:State;error?:string;mutation?:DocumentCommandOperation}
interface MoveOperation {doc:string;screen:string;name:string;reveal:string[];body:Schema['MoveNodeRequest'] & {position:number;expectedRevision:number};state:State;mutation?:DocumentCommandOperation}
interface Snapshot {documentId:string;screen:string|null;revision:number;nodes:ScreenSourceNode[];reveal:string[]}
interface SnapshotOptions {documentId:string;screen:string|null;revision:number;signal:AbortSignal;isCurrent:()=>boolean;reveal:string[];shouldReportFailure:()=>boolean}
const retryable=(op:{state:State}|undefined)=>op?.state==='uncertain'||op?.state==='sync';
import { createLayerDrag, resolveLayerDrop } from '../../canvas/layer-drag';

import { layerDisplayName } from '../../core/layer-caption';
export { layerDisplayName };
export function createLayers({
  editLayerProperties,deleteMultiple,setMoveEnabled, model, element, request, workspace, runPageRefresh, readCurrentPages,
  closeInaccessibleDocument, message, onSelectionIntent, onSelectionCleared, onLayerSelected, cachedSourceNodes, beforeSelectionChange = () => true
}:Options) {
  let layerGeneration=0,layerSelection:LayerItem|null=null;
  let authoringRoot:string|null=null;
  const setLayerStatus=(text:string)=>model.status.publish({text});
  const setCaption=(text:string)=>model.caption.publish({text});
  let selectedIds=new Set<string>();
  let nodeReadGeneration=0,nodeMetadata:Metadata|null=null;
  const nodeOperations=new Map<string,MetadataOperation>();
  const metadataDrafts=new Map<string,Map<MetadataKind,string>>();
  let metadataTimer:ReturnType<typeof setTimeout>|undefined;
  const nodeDeletions=new Map<string,DeleteOperation>();
  const nodeMoves=new Map<string,MoveOperation>();
  const nodeMoveNotices=new Map<string,string>();
  let pageRefreshPending = false;
  let layerSelectionEpoch = 0;
  let screenContextEpoch = 0;
  let layerRoots:LayerItem[]=[],layerExpanded=new Set<string>(),layerChildren=new Map<string,LayerItem[]>();
  let snapshot:Snapshot|null=null;
  let layersById=new Map<string,LayerItem>();
  let interactiveNodes=new Set<string>();
  const tree = element('layers');
  const lifetime = new AbortController();

  function reset() {
    drag.cancel(); clearTimeout(metadataTimer);
    layerGeneration++; snapshot = null; layersById.clear();
    layerSelection = null; selectedIds.clear(); interactiveNodes = new Set(); layerRoots = []; layerExpanded = new Set(); layerChildren = new Map();
    onSelectionCleared();
    renderLayers();
    setLayerStatus(translate("Выберите экран."));
    setCaption(translate("Выберите слой."));
    nodeReadGeneration++; nodeMetadata = null; renderNodeMetadata();
  }

  function selectLayer(item:LayerItem, preserve=false) {
    const changed = layerSelection?.id !== item.id || (!preserve && selectedIds.size!==1);
    if(!preserve)selectedIds=new Set([item.id]);else selectedIds.add(item.id);
    if (changed && layerSelection && nodeMetadata?.id === layerSelection.id) {
      const drafts = metadataDrafts.get(nodeOperationKey(workspace.documentId, layerSelection.id));
      if(drafts?.size===1){const kind=drafts.keys().next().value;if(kind)submitNodeMetadata(kind);}
    }
    if (changed) layerSelectionEpoch++;
    layerSelection = item;
    if (changed || nodeMetadata?.id !== item.id) loadNodeMetadata();
    if (changed) onLayerSelected();
    if (!changed && nodeMetadata?.id === item.id && nodeMetadata.name !== item.name) {
      nodeMetadata.name = item.name??'';
      renderNodeMetadata();
    }
    const caption = translate("Слой: {0} · {1}",item.name?.trim() || 'Без имени',item.kind);
    setCaption(selectedIds.size>1?translate("Выбрано слоёв: ")+selectedIds.size:caption);
    renderNodeOrder();
    renderLayers();
  }

  function nodeOperationKey(doc:string|null,node:string) { return `${doc}:${node}`; }
  function renderNodeDeletion() {
    renderNodeOrder();
    let op = nodeDeletions.get(`${workspace.documentId}:${workspace.selectedScreen}`);
    const editable = ['Owner', 'Editor'].includes(workspace.documentRole??'');
    model.deletion.publish({hidden:!layerSelection||!editable,
      disabled:[...selectedIds].some(id=>locked(id)||id===authoringRoot) || !!op && op.state !== 'rejected' || !!(layerSelection && nodeOperations.get(nodeOperationKey(workspace.documentId, layerSelection.id))),
      retryHidden:!editable || !retryable(op),
      status:op?.state === 'pending' ? translate("Удаление слоя…") : op?.state === 'sync' ? translate("Удаление подтверждено. Повторите обновление.") : op?.state === 'uncertain' ? translate("Результат удаления слоя «{0}» неизвестен. Повторите ту же команду.",op.name) : op?.error || '',
      remove:deleteNode,retry:retryNodeDeletion});
  }
  function renderNodeMetadata() {
    renderNodeDeletion();
    const selected=layerSelection,op=selected?nodeOperations.get(nodeOperationKey(workspace.documentId, selected.id)):undefined;
    const visible = !!selected && selectedIds.size===1;
    const editable = ['Owner', 'Editor'].includes(workspace.documentRole??'');
    const ready = !!selected && nodeMetadata?.id === selected.id;
    const drafts = selected ? metadataDrafts.get(nodeOperationKey(workspace.documentId, selected.id)) : undefined;
    const name = (editable ? drafts?.get('name') : undefined) ?? (ready ? (editable && op?.kind === 'name' ? op.body.name : nodeMetadata?.name) : '') ?? '';
    const keyValue = (editable ? drafts?.get('key') : undefined) ?? (ready ? (editable && op?.kind === 'key' ? op.body.semanticKey : nodeMetadata?.semanticKey) : '') ?? '';
    model.metadata.publish({visible,readOnly:!editable||!ready||!!op||locked(selected?.id),name,keyValue,
      status:op?.state === 'pending' ? translate("Ожидание подтверждения…") : (!ready && !nodeMetadata?.error ? translate("Загрузка слоя…") : ''),
      error:op?.state === 'sync' ? translate("Изменение подтверждено. Повторите обновление.") : op?.state === 'uncertain' ? translate("Результат неизвестен. Повторите ту же команду.") : (nodeMetadata?.error ?? ''),
      retryHidden:!editable||!retryable(op),change:changeNodeMetadata,submit:submitNodeMetadata,cancel:cancelNodeMetadata,retry:retryNodeMetadata});
  }
  async function loadNodeMetadata() {
    const current = ++nodeReadGeneration, doc = workspace.documentId, screen = workspace.selectedScreen, node = layerSelection?.id, atRevision = workspace.revision, epoch = workspace.navigationEpoch, requestToken = workspace.token;
    nodeMetadata = null; renderNodeMetadata();
    if (!doc || !node || !Number.isSafeInteger(atRevision)) return;
    const active = () => current === nodeReadGeneration && doc === workspace.documentId && screen === workspace.selectedScreen && node === layerSelection?.id && atRevision === workspace.revision && epoch === workspace.navigationEpoch && requestToken === workspace.token && workspace.isEditorVisible();
    try {
      const result=requiredRecord(await request(`/api/v1/documents/${encodeURIComponent(doc)}/nodes/${encodeURIComponent(node)}?fields=name,semanticKey&revision=${atRevision}`,{},undefined,active));
      if (!active()) return;
      const item=array(result.items,requiredRecord)[0];
      if (result.revision !== atRevision || item?.id !== node || typeof item.name !== 'string') throw new TypeError(translate("Некорректный ответ"));
      nodeMetadata = { id: node, name: item.name, semanticKey:item.semanticKey==null?null:text(item.semanticKey) };
      renderNodeMetadata();
    } catch (error) {
      if (!active()) return;
      if (error instanceof ApiError && error.status === 403) { closeInaccessibleDocument(error.status); return; }
      nodeMetadata = { error: errorMessage(error) || translate("Не удалось загрузить слой.") }; renderNodeMetadata();
    }
  }
  function submitNodeMetadata(kind:MetadataKind) {
    const doc = workspace.documentId, screen = workspace.selectedScreen, node = layerSelection?.id;
    if (!doc || !screen || !node || nodeMetadata?.id !== node || !['Owner', 'Editor'].includes(workspace.documentRole??'')) return;
    const key = nodeOperationKey(doc, node); if (nodeOperations.has(key)) return;
    clearTimeout(metadataTimer);
    const drafts = metadataDrafts.get(key);
    const value = drafts?.get(kind);
    if (value === undefined) return;
    if (value === ((kind === 'name' ? nodeMetadata.name : nodeMetadata.semanticKey) ?? '')) {
      drafts?.delete(kind); return;
    }
    if (value.length > 256 || /[\u0000-\u001f\u007f-\u009f]/.test(value) || (kind === 'key' && value !== '' && !value.trim())) {
      nodeMetadata.error = kind === 'key'
        ? translate("Метка: не более 256 символов, без управляющих символов. Метка не может состоять из одних пробелов.")
        : translate("Имя: не более 256 символов, без управляющих символов."); renderNodeMetadata(); return;
    }
    const body={commandId:crypto.randomUUID(),nodeId:node};
    const op:MetadataOperation=kind==='name'?{kind,body:{...body,name:value},state:'pending'}:{kind,body:{...body,semanticKey:value===''?null:value},state:'pending'};
    nodeOperations.set(key, op); sendNodeMetadata(doc, screen, node, op);
  }
  function changeNodeMetadata(kind:MetadataKind,value:string) {
    if (!layerSelection || nodeMetadata?.id !== layerSelection.id || !['Owner','Editor'].includes(workspace.documentRole??'')) return;
    const key = nodeOperationKey(workspace.documentId, layerSelection.id);
    if (nodeOperations.has(key)) return;
    if (!metadataDrafts.has(key)) metadataDrafts.set(key, new Map());
    metadataDrafts.get(key)?.set(kind,value);
    clearTimeout(metadataTimer);
    metadataTimer = setTimeout(() => {
      if (layerSelection && key === nodeOperationKey(workspace.documentId, layerSelection.id)) submitNodeMetadata(kind);
    }, 500);
    renderNodeMetadata();
  }
  function cancelNodeMetadata(kind:MetadataKind) {
    if(!layerSelection)return;
    clearTimeout(metadataTimer);
    metadataDrafts.get(nodeOperationKey(workspace.documentId, layerSelection.id))?.delete(kind);
    renderNodeMetadata();
  }
  function retryNodeMetadata() {
    const op = layerSelection && nodeOperations.get(nodeOperationKey(workspace.documentId, layerSelection.id));
    if(op&&retryable(op)&&workspace.documentId&&workspace.selectedScreen&&layerSelection)void sendNodeMetadata(workspace.documentId,workspace.selectedScreen,layerSelection.id,op);
  }
  async function sendNodeMetadata(doc:string,screen:string,node:string,op:MetadataOperation) {
    const key = nodeOperationKey(doc, node), epoch = workspace.navigationEpoch, requestToken = workspace.token, selectionEpoch = layerSelectionEpoch;
    const active = () => nodeOperations.get(key) === op && workspace.documentId === doc && workspace.selectedScreen === screen && workspace.navigationEpoch === epoch && workspace.token === requestToken && workspace.isEditorVisible();
    op.state = 'pending'; if (active()) renderNodeMetadata();
    try {
      op.mutation??=op.kind==='name'?prepareDocumentCommand(doc,'set-node-name',op.body):prepareDocumentCommand(doc,'set-node-semantic-key',op.body);
      const result=await op.mutation.execute({request,isCurrent:active,synchronize:async ack=>{
        let synced=false;
        await runPageRefresh(async signal=>{synced=await readCurrentPages(signal,active,undefined,ack.revision)===true;});
        return synced;
      }});
      if(nodeOperations.get(key)!==op)return;
      if(result.kind==='rejected'||result.kind==='conflict')throw result.error;
      if(result.kind!=='confirmed'){op.state='uncertain';return;}
      if(result.synchronization!=='synced'){op.state='sync';return;}
      nodeOperations.delete(key);metadataDrafts.get(key)?.delete(op.kind);
      if(nodeMetadata?.id===node){if(op.kind==='name')nodeMetadata.name=op.body.name;else nodeMetadata.semanticKey=op.body.semanticKey;}
      if(activeContext())renderNodeMetadata();
      function activeContext(){return workspace.documentId===doc&&workspace.selectedScreen===screen&&workspace.navigationEpoch===epoch&&workspace.token===requestToken&&workspace.isEditorVisible();}
    } catch (error) {
      if (nodeOperations.get(key) !== op) return;
      if (!(error instanceof ApiError)) op.state = 'uncertain';
      else {
        const stillActive=active();
        nodeOperations.delete(key);
        if (error instanceof ApiError && error.status === 403) { if(stillActive)closeInaccessibleDocument(error.status); return; }
        if(!stillActive)return;
        if (error.code === 'NODE_NOT_FOUND') {
          const currentContext = () => workspace.documentId === doc && workspace.selectedScreen === screen && layerSelection?.id === node && layerSelectionEpoch === selectionEpoch && workspace.navigationEpoch === epoch && workspace.token === requestToken && workspace.isEditorVisible();
          await runPageRefresh(signal => readCurrentPages(signal, currentContext));
          if (workspace.documentId === doc && workspace.selectedScreen === screen && workspace.navigationEpoch === epoch && workspace.token === requestToken && workspace.isEditorVisible() && !layerSelection) setLayerStatus(translate("Слой больше не существует."));
          return;
        }
        if (nodeMetadata?.id === node && layerSelection?.id === node) { nodeMetadata.error = error.message; renderNodeMetadata(); }
        return;
      }
    } finally { if (nodeOperations.get(key) === op && workspace.documentId === doc && workspace.selectedScreen === screen && layerSelection?.id === node && workspace.navigationEpoch === epoch && workspace.token === requestToken && workspace.isEditorVisible()) renderNodeMetadata(); }
  }

  function locked(id:string|undefined,includeSelf=true):boolean {
    if(!id)return false;const item=findLayer(id);if(!item)return false;
    return (includeSelf&&item.properties?.editorLocked?.value===true)||locked(item.parentId);
  }
  async function deleteNode() {
    if(!['Owner','Editor'].includes(workspace.documentRole??'')||[...selectedIds].some(id=>locked(id)||id===authoringRoot))return;
    const ids = [...selectedIds], epoch = workspace.navigationEpoch, screenEpoch = screenContextEpoch, token = workspace.token;
    const current = () => epoch === workspace.navigationEpoch && screenEpoch === screenContextEpoch && token === workspace.token && workspace.isEditorVisible() && ['Owner','Editor'].includes(workspace.documentRole??'') && ids.length === selectedIds.size && ids.every(id=>selectedIds.has(id)&&!locked(id)&&id!==authoringRoot);
    if(ids.length>1){if(await requestConfirmation(translate("Удалить выбранные слои и их поддеревья?"),{action:translate("Удалить")})&&current())deleteMultiple(ids);return;}
    const node = layerSelection, doc = workspace.documentId, screen = workspace.selectedScreen, key = `${doc}:${screen}`;
    if (!doc || !screen || !node || !['Owner', 'Editor'].includes(workspace.documentRole??'') || (nodeDeletions.has(key) && nodeDeletions.get(key)?.state !== 'rejected') || nodeOperations.has(nodeOperationKey(doc, node.id))) return;
    const name = node.name?.trim() || translate("Без имени");
    if (!(await requestConfirmation(translate("Удалить слой «{0}»?\nБудет удалено всё его поддерево.",name),{action:translate("Удалить")}))) return;
    if (!current() || layerSelection?.id !== node.id || workspace.documentId !== doc || workspace.selectedScreen !== screen || (nodeDeletions.has(key) && nodeDeletions.get(key)?.state !== 'rejected') || nodeOperations.has(nodeOperationKey(doc,node.id))) return;
    const op:DeleteOperation = { doc, screen, name, body: { commandId: crypto.randomUUID(), nodeId: node.id }, state: 'ready' };
    nodeDeletions.set(key, op); sendNodeDeletion(op);
  }
  function retryNodeDeletion() {
    const op = nodeDeletions.get(`${workspace.documentId}:${workspace.selectedScreen}`);
    if (op&&retryable(op)) sendNodeDeletion(op);
  }
  async function sendNodeDeletion(op:DeleteOperation) {
    const key = `${op.doc}:${op.screen}`;
    if (nodeDeletions.get(key) !== op || op.state === 'pending') return;
    const epoch = workspace.navigationEpoch, screenEpoch = screenContextEpoch, requestToken = workspace.token;
    const active = () => screenEpoch === screenContextEpoch && nodeDeletions.get(key) === op && workspace.documentId === op.doc && workspace.selectedScreen === op.screen && workspace.navigationEpoch === epoch && workspace.token === requestToken && workspace.isEditorVisible();
    op.state = 'pending'; renderNodeDeletion();
    try {
      op.mutation??=prepareDocumentCommand(op.doc,'delete-node',op.body);
      const result=await op.mutation.execute({request,isCurrent:active,synchronize:async ack=>{
        let synced=false;
        await runPageRefresh(async signal=>{synced=await readCurrentPages(signal,active,undefined,ack.revision)===true;});
        return synced;
      }});
      if(result.kind==='rejected'||result.kind==='conflict')throw result.error;
      if(result.kind!=='confirmed'){op.state='uncertain';return;}
      if(result.synchronization==='synced'&&nodeDeletions.get(key)===op){nodeDeletions.delete(key);if(workspace.documentId===op.doc&&workspace.selectedScreen===op.screen)renderNodeDeletion();}
      else op.state='sync';
    } catch (error) {
      if (!(error instanceof ApiError)) { op.state = 'uncertain'; return; }
      if (error instanceof ApiError && error.status === 403) { const stillActive=active();nodeDeletions.delete(key);if(stillActive)closeInaccessibleDocument(403);return; }
      if(!active()){nodeDeletions.delete(key);return;}
      if (error.code === 'NODE_NOT_FOUND') {
        await runPageRefresh(signal => readCurrentPages(signal, active));
        if (!active()) { op.state = 'rejected'; return; }
        op.error = translate("Слой уже удалён другим участником.");
      } else op.error = ({ SCENARIO_IN_USE: translate("Слой или его поддерево используется в сценариях. Сначала удалите ссылки сценариев."), SCREEN_VARIANT_IN_USE: translate("Слой или его поддерево используется в вариантах. Сначала удалите ссылки вариантов."), INVALID_REPEATER: translate("Слой используется повторителем. Сначала удалите зависимость."), INVALID_COMPONENT: translate("Слой используется компонентом. Сначала удалите зависимость.") } as Record<string,string>)[error.code??''] || error.message;
      op.state = 'rejected';
    } finally { if (nodeDeletions.get(key) === op && workspace.documentId === op.doc && workspace.selectedScreen === op.screen && workspace.token === requestToken && workspace.isEditorVisible()) renderNodeDeletion(); }
  }

  function siblingContext(id:string|undefined):LayerContext|null {
    const item = findLayer(id);
    if (!item) return null;
    const siblings = layerChildren.get(item.parentId) ?? [];
    return {parent: item.parentId, index: siblings.indexOf(item), count: siblings.length,
      ancestors: ancestorsOf(item).reverse(), item};
  }
  const moveKey = () => `${workspace.documentId}:${workspace.selectedScreen}`;
  const canMove = () => !pageRefreshPending && ['Owner', 'Editor'].includes(workspace.documentRole??'') && !nodeMoves.has(moveKey()) && workspace.isEditorVisible();
  function renderNodeOrder() {
    const op = nodeMoves.get(moveKey());
    const editable = ['Owner', 'Editor'].includes(workspace.documentRole??'');
    setMoveEnabled(canMove());
    const context=siblingContext(layerSelection?.id),free=!!context&&(context.parent===workspace.selectedScreen||(findLayer(context.parent)?.properties?.layout?.value??'Free')==='Free');
    const enabled=canMove()&&free&&selectedIds.size===1&&layerSelection?.id!==authoringRoot&&!locked(layerSelection?.id);
    model.order.publish({up:!!(enabled&&context&&context.index>0),down:!!(enabled&&context&&context.index<context.count-1),move:(delta,extreme)=>{if(enabled)beginNodeMove(delta,extreme);},retryHidden:!editable||!retryable(op),retry:retryNodeOrder,status:!editable ? '' : op?.state === 'pending' ? translate("Перемещение слоя…") : op?.state === 'sync' ? translate("Перемещение подтверждено. Повторите обновление.") : op?.state === 'uncertain' ? translate("Результат перемещения неизвестен. Повторите ту же команду для слоя «{0}».",op.name) : nodeMoveNotices.get(moveKey()) || ''});
  }

  const drag = createLayerDrag({
    tree: element('layers'), canMove, context: siblingContext,
    stamp: () => [workspace.documentId, workspace.selectedScreen, workspace.revision, layerGeneration, workspace.navigationEpoch, layerSelectionEpoch].join(':'),
    resolve: (source, target, zone) => resolveLayerDrop(siblingContext(source), siblingContext(target), zone),
    expand: id => {
      if (!layerExpanded.has(id) && layerChildren.has(id)) {
        layerExpanded.add(id);
        renderLayers();
      }
    },
    commit: (id, plan) => {
      const item = findLayer(id);
      if (!item || !canMove()||locked(item.id)||locked(plan.targetParentId)||authoringRoot&&(id===authoringRoot||!findLayer(plan.targetParentId))) return;
      // A dirty inspector draft must be resolved before moving, never during a gesture.
      if (layerSelection?.id !== id && !beforeSelectionChange(() => { onSelectionIntent(); selectLayer(item); })) return;
      onSelectionIntent();
      selectLayer(item);
      renderLayers(id);
      startNodeMove(plan.expectedParentId, plan.targetParentId, plan.position, plan.reveal);
    }
  });

  function beginNodeMove(delta:number, extreme=false) {
    const context = siblingContext(layerSelection?.id);
    if (!context||!layerSelection||selectedIds.size!==1||locked(layerSelection.id)) return;
    // Extreme z-order operations apply only to a free parent; stack order is layout order.
    if (extreme && context.parent !== workspace.selectedScreen) {
      const parent=findLayer(context.parent);
      if(!parent || (parent.properties?.layout?.value ?? 'Free')!=='Free')return;
    }
    const position = extreme ? (delta < 0 ? 0 : context.count-1) : context.index + delta;
    if (position === context.index || position < 0 || position >= context.count) return;
    renderLayers(layerSelection.id);
    startNodeMove(context.parent, context.parent, position, context.ancestors);
  }
  function startNodeMove(expectedParentId:string,targetParentId:string,position:number,reveal:string[]=[]) {
    const key = `${workspace.documentId}:${workspace.selectedScreen}`;
    if (authoringRoot&&(layerSelection?.id===authoringRoot||!findLayer(targetParentId)))return;
    if (!workspace.documentId || !workspace.selectedScreen || workspace.revision===null || !layerSelection || !['Owner', 'Editor'].includes(workspace.documentRole??'') || nodeMoves.has(key)) return;
    const body = { commandId: crypto.randomUUID(), nodeId: layerSelection.id, expectedParentId, targetParentId, position, expectedRevision: workspace.revision };
    const op:MoveOperation = { doc: workspace.documentId, screen: workspace.selectedScreen, name: layerSelection.name?.trim() || layerSelection.kind, reveal, body, state: 'ready' };
    nodeMoveNotices.delete(key);
    nodeMoves.set(key, op);
    sendNodeMove(op);
  }
  function retryNodeOrder() {
    const op = nodeMoves.get(`${workspace.documentId}:${workspace.selectedScreen}`);
    if (op&&retryable(op)) sendNodeMove(op);
  }
  async function refreshNodeMoveTree(active:()=>boolean,reveal:string[]=[]) {
    let synced = false;
    await runPageRefresh(async (signal, current) => {
      try {
        synced = await readCurrentPages(signal, active, reveal) === true;
      } catch (error) {
        if (active() && error instanceof ApiError && (error.status === 403 || error.code === 'DOCUMENT_NOT_FOUND')) closeInaccessibleDocument(error.status);
        else throw error;
      } finally {
        if (current()) message();
      }
    });
    return synced;
  }

  async function sendNodeMove(op:MoveOperation) {
    const key = `${op.doc}:${op.screen}`;
    if (nodeMoves.get(key) !== op || op.state === 'pending' || !['Owner', 'Editor'].includes(workspace.documentRole??'')) return;
    const epoch = workspace.navigationEpoch, screenEpoch = screenContextEpoch, requestToken = workspace.token;
    const context = () => nodeMoves.get(key) === op && workspace.documentId === op.doc && workspace.selectedScreen === op.screen && screenContextEpoch === screenEpoch && workspace.navigationEpoch === epoch && workspace.token === requestToken && workspace.isEditorVisible();
        const restoreFocus = element('layers').contains(document.activeElement) || document.activeElement === element('node-order-retry');
    op.state = 'pending'; renderNodeOrder();
    try {
      op.mutation??=prepareDocumentCommand(op.doc,'move-node',op.body);
      const result=await op.mutation.execute({request,isCurrent:context,
        synchronize:()=>refreshNodeMoveTree(context,layerSelection?.id===op.body.nodeId?op.reveal:[])});
      if(result.kind==='rejected'||result.kind==='conflict')throw result.error;
      if(result.kind!=='confirmed'){op.state='uncertain';return;}
      const synced=result.synchronization==='synced';
      if (context() && synced) {
        nodeMoves.delete(key);
        nodeMoveNotices.set(key, (op.body.expectedParentId !== op.body.targetParentId ? translate("Слой перемещён к новому родителю.") : translate("Порядок слоёв изменён.")) + translate(" Позиция: {0}.",op.body.position + 1));
        if (layerSelection?.id === op.body.nodeId && restoreFocus &&
            (element('layers').contains(document.activeElement) || document.activeElement === document.body || document.activeElement === element('node-order-retry'))) {
          renderLayers(op.body.nodeId);
          element('layers').querySelector('[role=treeitem][aria-selected=true]')?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }
      } else op.state = 'sync';
    } catch (error) {
      if (!(error instanceof ApiError)) { op.state = 'uncertain'; return; }
      if (error.status === 403 || error.code === 'DOCUMENT_NOT_FOUND') { const stillActive=context();nodeMoves.delete(key);if(stillActive)closeInaccessibleDocument(error.status);return; }
      if(!context()){nodeMoves.delete(key);return;}
      const explanations:Record<string,string> = {
        NODE_NOT_FOUND: translate("Слой уже удалён другим участником."),
        PARENT_NOT_FOUND: translate("Новый родитель уже удалён другим участником."),
        INVALID_LAYOUT_CONTEXT: translate("Родитель слоя изменился."),
        INVALID_POSITION: translate("Эта позиция больше недоступна."),
        REVISION_CONFLICT: translate("Структура документа изменилась. Повторите жест."),
        CHILDREN_NOT_ALLOWED: translate("Новый родитель не может содержать дочерние слои."),
        CYCLE_NOT_ALLOWED: translate("Нельзя переместить слой внутрь его собственного поддерева."),
        INVALID_COMPONENT: translate("Перемещение нарушит структуру компонента."),
        INVALID_REPEATER: translate("Перемещение нарушит структуру повторителя."),
        SCENARIO_IN_USE: translate("Перемещение нарушит ссылки сценария."),
        SCREEN_VARIANT_IN_USE: translate("Перемещение нарушит ссылки варианта экрана.")
      };
      const notice = explanations[error.code??''] ?? error.message;
      const refresh = ['NODE_NOT_FOUND', 'PARENT_NOT_FOUND', 'INVALID_LAYOUT_CONTEXT', 'INVALID_POSITION', 'CYCLE_NOT_ALLOWED', 'REVISION_CONFLICT'].includes(error.code??'');
      const synced = refresh && await refreshNodeMoveTree(context);
      if (context())
        nodeMoveNotices.set(key, notice + (synced ? translate(" Дерево обновлено.") : ''));
      if (nodeMoves.get(key) === op) nodeMoves.delete(key);
    } finally {
      if (workspace.documentId === op.doc && workspace.selectedScreen === op.screen && workspace.token === requestToken && (workspace.navigationEpoch === epoch || nodeMoves.get(key) === op) && workspace.isEditorVisible())
        renderNodeOrder();
    }
  }

  function publishIntentContext() {
    const doc=workspace.documentId,screen=workspace.selectedScreen,revision=workspace.revision,epoch=workspace.navigationEpoch,token=workspace.token;
    if(!doc||revision===null){model.intent.clear();return;}
    const current=()=>workspace.documentId===doc&&workspace.navigationEpoch===epoch&&workspace.token===token&&workspace.isEditorVisible();
    model.intent.publish({documentId:doc,screenId:screen,revision,selected:layerSelection&&selectedIds.size===1?
      {id:layerSelection.id,type:'node',name:layerSelection.name??''}:null,
      editable:['Owner','Editor'].includes(workspace.documentRole??''),request,current,
      synchronize:async ack=>{let synced=false;await runPageRefresh(async signal=>{synced=await readCurrentPages(signal,current,undefined,ack)===true;});return synced;},
      selectNode:id=>selectFromCanvas(id,'replace')});
  }
  function renderLayers(focusId?:string) {
    publishIntentContext();
    renderNodeDeletion();
    const focusedId = document.activeElement?.closest<HTMLElement>('[role=treeitem]')?.dataset.id;
    const visible: string[] = [];
    function collect(items: LayerItem[]) {
      for (const item of items) {
        visible.push(item.id);
        if (item.childCount && layerExpanded.has(item.id)) collect(layerChildren.get(item.id) ?? []);
      }
    }
    collect(layerRoots);
    const focus = [focusId, focusedId, layerSelection?.id, visible[0]].find(id => id && visible.includes(id));
    const onSelect = (id:string, row:HTMLElement|null, toggle=false) => {
      const latest = findLayer(id);
      if (!latest) return;
      const select = () => { onSelectionIntent(); if(toggle)toggleSelection(latest);else selectLayer(latest); row?.focus(); if (!toggle && latest.childCount) void toggleLayer(latest); };
      if (layerSelection?.id === latest.id || beforeSelectionChange(select)) select();
    };
    // Keyboard navigation and drag/drop read the committed tree geometry immediately.
    flushSync(() => model.publish({layerRoots, layerChildren: new Map(layerChildren),
      layerExpanded: new Set(layerExpanded), interactiveNodes, selectedIds:new Set(selectedIds), focus, onSelect,editable:['Owner','Editor'].includes(workspace.documentRole??''),onProperty:(id,name,value)=>{if(name!=='editorLocked'&&locked(id)||locked(id,false))return;editLayerProperties(id,{[name]:{type:'boolean',value}});}}));
    if (focusId || (focusedId && focus)) {
      const row = [...tree.querySelectorAll<HTMLElement>('[role=treeitem]')].find(item => item.dataset.id === focus);
      if (row && document.activeElement !== row) row.focus({preventScroll: true});
    }
  }

  function toggleSelection(item:LayerItem){
    if(!selectedIds.has(item.id)){selectLayer(item,true);return;}
    selectedIds.delete(item.id);
    const next=findLayer([...selectedIds].at(-1));
    if(next){selectLayer(next,true);onLayerSelected();setCaption(selectedIds.size>1?translate("Выбрано слоёв: ")+selectedIds.size:translate("Слой: {0} · {1}",next.name?.trim()||'Без имени',next.kind));}
    else {layerSelection=null;nodeReadGeneration++;nodeMetadata=null;renderNodeMetadata();setCaption(translate("Выберите слой."));onSelectionCleared();renderLayers();}
  }

  function layerFailure(error:unknown,current:number) {
    if (aborted(error) || current !== layerGeneration) return;
    if (error instanceof ApiError && error.status === 403) { closeInaccessibleDocument(403); return; }
    reset();
    setLayerStatus(error instanceof TypeError ? translate("Не удалось загрузить слои. Проверьте соединение и обновите страницы.") : translate("{0} Обновите страницы.",errorMessage(error)));
  }

  function findLayer(id:string|undefined):LayerItem|undefined {
    return id === undefined ? undefined : layersById.get(id);
  }

  function ancestorsOf(item:LayerItem) {
    const ids:string[] = [];
    for (let parent = findLayer(item.parentId); parent; parent = findLayer(parent.parentId)) ids.push(parent.id);
    return ids;
  }

  function toggleLayer(item:LayerItem) {
    if (layerExpanded.has(item.id)) layerExpanded.delete(item.id);
    else layerExpanded.add(item.id);
    renderLayers(item.id);
  }

  element('layers').addEventListener('keydown', event => {
    const row=event.target instanceof Element?event.target.closest<HTMLElement>('[role=treeitem]'):null;
    if (!row || event.target instanceof Element&&event.target.closest('button')) return;
    const rows = [...element('layers').querySelectorAll<HTMLElement>('[role=treeitem]')], index = rows.indexOf(row);
    let target:HTMLElement|null|undefined;
    if ((event.ctrlKey || event.metaKey) && !event.altKey && ['ArrowUp', 'ArrowDown'].includes(event.key)) {
      event.preventDefault(); event.stopPropagation();
      if (canMove() && layerSelection) beginNodeMove(event.key === 'ArrowUp' ? -1 : 1, event.shiftKey);
      return;
    }
    if (event.key === 'ArrowDown') target = rows[index + 1];
    else if (event.key === 'ArrowUp') target = rows[index - 1];
    else if (event.key === 'Home') target = rows[0];
    else if (event.key === 'End') target = rows.at(-1);
    else if (event.key === 'ArrowLeft') {
      if (layerExpanded.has(row.dataset.id??'')) { layerExpanded.delete(row.dataset.id??''); renderLayers(row.dataset.id); }
      else target = row.parentElement?.closest<HTMLElement>('[role=treeitem]');
    } else if (event.key === 'ArrowRight') {
      const item = findLayer(row.dataset.id);
      if (item?.childCount && !layerExpanded.has(item.id)) void toggleLayer(item);
      else if (item?.childCount && layerExpanded.has(item.id)) target = row.querySelector<HTMLElement>('[role=treeitem]');
    } else if (event.key === 'Enter' || event.key === ' ') {
      const item = findLayer(row.dataset.id);
      if (item) {
        const select = () => {
          onSelectionIntent();
          if (event.ctrlKey || event.metaKey || event.shiftKey) toggleSelection(item);
          else selectLayer(item);
        };
        if (layerSelection?.id === item.id || beforeSelectionChange(select)) select();
      }
    } else return;
    event.preventDefault();
    if (target) { row.tabIndex = -1; target.tabIndex = 0; target.focus(); }
  }, {signal:lifetime.signal});

  async function readSnapshot({documentId,screen,revision,signal,isCurrent,reveal,shouldReportFailure}:SnapshotOptions):Promise<Snapshot> {
    try {
      signal.throwIfAborted();
      if (!isCurrent()) throw new DOMException('Cancelled', 'AbortError');
      const nodes = screen ? cachedSourceNodes(documentId, screen, revision) ??
        await readScreenSourceNodes(request, documentId, screen, revision, signal, isCurrent) : [];
      return { documentId, screen, revision, nodes, reveal };
    } catch (error) {
      if (isCurrent() && shouldReportFailure()) layerFailure(error, layerGeneration);
      throw error;
    }
  }

  function currentSnapshot(): Snapshot | undefined {
    if (snapshot && snapshot.documentId === workspace.documentId && snapshot.screen === workspace.selectedScreen && snapshot.revision === workspace.revision)
      return snapshot;
  }
  function rebaseSnapshot(next: Snapshot) {
    // The synchronizer checked the previous revision, identity and selection.
    // Retaining the tree also retains expansion, selection and local edit state.
    snapshot = next;
    publishIntentContext();
  }
  function applySnapshot(next:Snapshot,selection:{id:string}|null|undefined) {
    drag.cancel();
    layerGeneration++;
    const { documentId, screen, nodes, reveal } = next;
    const expanded = snapshot?.screen === screen && snapshot?.documentId === documentId ? layerExpanded : [];
    snapshot = next;
    const byId=new Map(nodes.map(n=>[n.id,n]));
    const visibleNodes=authoringRoot?nodes.filter(node=>{const seen=new Set<string>();let id:string|undefined=node.id;while(id&&!seen.has(id)){if(id===authoringRoot)return true;seen.add(id);id=byId.get(id)?.parentId;}return false;}):nodes;
    layersById = new Map(visibleNodes.map(node => [node.id, node]));
    layerChildren = new Map();
    for (const item of visibleNodes) {
      const siblings = layerChildren.get(item.parentId);
      if (siblings) siblings.push(item);
      else layerChildren.set(item.parentId, [item]);
    }
    layerRoots = authoringRoot ? (layersById.has(authoringRoot)?[layersById.get(authoringRoot)!]:[]) : screen ? layerChildren.get(screen) ?? [] : [];
    layerExpanded = new Set([...expanded, ...reveal].filter(id => layersById.has(id)));
    const selected = selection && findLayer(selection.id);
    if (selected) {selectedIds=new Set([...selectedIds].filter(id=>!!findLayer(id)));selectLayer(selected,selectedIds.has(selected.id));}
    else if (layerSelection) {
      layerSelection = null; selectedIds.clear();
      layerSelectionEpoch++;
      nodeReadGeneration++;
      nodeMetadata = null;
      renderNodeMetadata();
      setCaption(translate("Выберите слой."));
      onSelectionCleared();
    }
    renderLayers();
    setLayerStatus(screen ? (layerRoots.length ? translate("Стрелки перемещают выбор, Enter выбирает слой.") : translate("На экране нет слоёв.")) : translate("Выберите экран."));
  }

  function selectFromCanvas(id:string,mode:'replace'|'toggle'|'preserve'='replace',confirmed=false) {
    const item = findLayer(id);
    if (!item) return false;
    if (!confirmed && layerSelection?.id !== id && !beforeSelectionChange(() => selectFromCanvas(id, mode, true))) return false;
    onSelectionIntent();
    drag.cancel();
    for (const parent of ancestorsOf(item)) layerExpanded.add(parent);
    if(mode==='toggle')toggleSelection(item);else selectLayer(item,mode==='preserve');
    renderLayers();
    return true;
  }

  function selectRegion(ids:string[],add:boolean,confirmed=false){
    if(!confirmed&&!beforeSelectionChange(()=>selectRegion(ids,add,true)))return;
    onSelectionIntent();
    const selected = new Set(ids);
    const items = snapshot?.nodes.filter(item => selected.has(item.id)&&layersById.has(item.id)) ?? [];
    if(!items.length){if(!add&&layerSelection){layerSelection=null;selectedIds.clear();nodeMetadata=null;nodeReadGeneration++;renderNodeMetadata();setCaption(translate("Выберите слой."));onSelectionCleared();renderLayers();}return;}
    if(!add)selectedIds.clear();
    for(const item of items){selectedIds.add(item.id);for(const parent of ancestorsOf(item))layerExpanded.add(parent);}
    const item=items.at(-1);if(item){selectLayer(item,true);onLayerSelected();}
  }

  function selectCommandResult(ids:readonly string[]) {
    if (!currentSnapshot()) return;
    const items = ids.map(findLayer).filter(item => item !== undefined);
    const primary = items.at(-1);
    if (!primary) return;
    selectedIds = new Set(items.map(item => item.id));
    for (const item of items)
      for (const ancestor of ancestorsOf(item)) layerExpanded.add(ancestor);
    selectLayer(primary, true);
  }
  function clearCommands() {
    clearTimeout(metadataTimer); metadataDrafts.clear(); nodeOperations.clear(); nodeDeletions.clear(); nodeMoves.clear(); nodeMoveNotices.clear();
  }

  return {
    setAuthoringRoot(root:string|null){authoringRoot=root;if(snapshot)applySnapshot(snapshot,layerSelection);},
    reset, clearCommands, discardDocument(doc:string){clearTimeout(metadataTimer);for(const map of [metadataDrafts,nodeOperations,nodeDeletions,nodeMoves,nodeMoveNotices])for(const key of map.keys())if(key.startsWith(doc+':'))map.delete(key);}, dispose(){lifetime.abort();drag.dispose();clearCommands();}, deleteNode, readSnapshot, currentSnapshot, rebaseSnapshot, applySnapshot, findLayer, selectFromCanvas,selectRegion,
    get sourceNodes() {
      return currentSnapshot()?.nodes;
    },
    selectCommandResult,
    selectById(id:string){const item=findLayer(id);if(!item)return;const select=()=>{onSelectionIntent();selectLayer(item);if(item.childCount)void toggleLayer(item);renderLayers(id);};if(layerSelection?.id===id||beforeSelectionChange(select))select();},
    refreshMoveAvailability() { if (!canMove()) drag.cancel(); renderNodeOrder(); },
    setPageRefreshPending(pending:boolean) {
      pageRefreshPending = pending;
      if (pending) drag.cancel();
      renderNodeOrder();
    },
    refreshEditingAccess(){drag.cancel();renderNodeMetadata();renderNodeOrder();renderLayers();},
    setInteractiveNodes(ids:string[]) { interactiveNodes = new Set(ids); renderLayers(); },
    clearSelection() {
      if (!layerSelection) return;
      layerSelection = null; selectedIds.clear(); layerSelectionEpoch++; nodeReadGeneration++; nodeMetadata = null;
      drag.cancel(); renderNodeMetadata(); renderNodeOrder(); renderLayers();
      setCaption(translate("Выберите слой."));
      onSelectionCleared();
    },
    onScreenContextChanged: () => { drag.cancel(); screenContextEpoch++; },
    get selection() { return layerSelection; },
    get selectedIds() { return [...selectedIds]; },
    get hasLayers() { return layerRoots.length > 0; }
  };
}
