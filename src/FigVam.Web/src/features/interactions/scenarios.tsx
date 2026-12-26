import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { BehaviorInspector } from './behavior-inspector';
import { describeExpression } from './behavior-expression-editor';
import { toApiScenario, readScenario } from './scenario-codec';
import { prepareDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import { useLayoutEffect,useRef,type ComponentType } from 'react';
import { ChevronLeft,ChevronRight,ChevronDown,Ellipsis } from 'lucide-react';
import { Menu } from '@base-ui/react/menu';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';
import type { ApiClient } from '../../api/api-client';
import { ApiError } from '../../api/api-client';
import { requiredRecord } from '../../api/decode';
import type { Catalog } from './interaction-catalog';
import type { ActionDraft, ScenarioDraft, EditorContext } from './interaction-editor';
import type { LayerCaptionSource } from '../../core/layer-caption';
type Node=LayerCaptionSource & {id:string;screenId?:string;label?:string};
interface Workspace { isEditorVisible(): boolean; documentId:string|null;selectedScreen:string|null;layerSelection:Node|null;revision:number|null;documentRole:string|null;token:string;navigationEpoch:number}
interface Options {models:ReturnType<typeof createScenarioModels>;element(id:string):HTMLElement;request:ApiClient;pageSize:number;workspace:Workspace;findLayer(id:string):Node|undefined|null;setInteractiveNodes(ids:string[]):void;selectSource(id:string):void;reloadPages(revision:number|null,active:()=>boolean):Promise<unknown>;findRole(doc:string,signal?:AbortSignal):Promise<string|null|undefined>;setDocumentRole(role:string):void;closeInaccessibleDocument(status:number):void;prototypeVisible():boolean;subscribePrototype(listener:()=>void):()=>void}
type CommandKind='create'|'update'|'delete';
type Operation={kind:CommandKind;body:{commandId:string;expectedRevision:number;scenarioId?:string;scenario?:ScenarioDraft};state:'ready'|'pending'|'uncertain'|'sync';mutation:DocumentCommandOperation;token:string|null;doc:string;screen:string};
const retryable=(op:Operation|undefined)=>op?.state==='uncertain'||op?.state==='sync';
import { layerDisplayName } from '../../core/layer-caption';
import { readInteractionCatalog, interactionObjectName } from './interaction-catalog';
import { createInteractionEditor, createInteractionModel, eventLabels, actionLabels } from './interaction-editor';

interface ScenarioListProps {
  items:(ScenarioDraft|[string,ScenarioDraft[]])[];c:EditorContext;catalog:Catalog|null;
  collapsedGroups:ReadonlySet<string>;blocked:boolean;activeId:string|null;Form:ComponentType;close():void;
  name(kind:Exclude<keyof Catalog,'readDatasetFixture'>,id:string|null|undefined):string;sourceName(id:string):string;description(scenario:ScenarioDraft):string;actionText(action:ActionDraft):string;
  selectSource(id:string):void;edit(scenario:ScenarioDraft,opener:HTMLElement):void;remove(scenario:ScenarioDraft):void;toggle(id:string,open:boolean):void;
}
function ScenarioList({items,c,catalog,collapsedGroups,blocked,activeId,Form,close,sourceName,description,actionText,selectSource,edit,remove,toggle}:ScenarioListProps){
  function renderScenario(scenario:ScenarioDraft,c:EditorContext) {
    const event = (scenario.interactionPointId?translate("Interaction Point · "):'')+(eventLabels[scenario.event??-1] ?? translate("Неизвестное событие"));
    const source = !c.node && catalog?.nodes.find(n => n.id === scenario.nodeId && n.screenId === c.screen);
    const expanded=activeId===scenario.id;
    const count=scenario.actions.length;
    const action=scenario.actions[0];
    const target=count===1&&action?.type==='navigate'?catalog?.screens.find(screen=>screen.id===action.screenId):undefined;
    const targetName=target&&(catalog?.screens.filter(screen=>screen.name===target.name).length===1?target.name??target.label:target.label);
    const summary=count===1?(targetName??actionText(action!)):count+' '+(count%10===1&&count%100!==11?translate("действие"):count%10>=2&&count%10<=4&&(count%100<12||count%100>14)?translate("действия"):translate("действий"));
    const details=event+' → '+scenario.actions.map(actionText).join('; ');
    const caption=<span className="scenario-row-caption"><strong>{event}</strong><span aria-hidden="true"> → </span>{summary}</span>;
    return <li key={scenario.id} className="scenario-entry" data-scenario-id={scenario.id}>
      <div className="scenario-row">
        {source?<Button className="scenario-row-trigger" aria-label={description(scenario)} title={details} onClick={()=>selectSource(source.id)}>{caption}</Button>:
          c.editable&&c.node?<Button className="scenario-row-trigger" aria-label={translate("Изменить взаимодействие ")+description(scenario)+' → '+summary} title={details}
            aria-expanded={expanded} aria-controls={expanded?'scenario-edit':undefined} disabled={blocked&&!expanded}
            onClick={e=>expanded?close():edit(scenario,e.currentTarget)}>{caption}<ChevronDown size={14} aria-hidden="true"/></Button>:
          <span className="scenario-row-readonly" title={details}>{caption}</span>}
        {c.editable&&c.node&&<Menu.Root modal={false}>
          <Menu.Trigger className="scenario-row-menu" aria-label={translate("Операции с взаимодействием ")+description(scenario)} disabled={blocked}><Ellipsis size={15} aria-hidden="true"/></Menu.Trigger>
          <Menu.Portal><Menu.Positioner align="end" sideOffset={4} className="file-command-positioner"><Menu.Popup className="file-command-menu">
            <Menu.Item onClick={()=>remove(scenario)}>{translate("Удалить взаимодействие")}</Menu.Item>
          </Menu.Popup></Menu.Positioner></Menu.Portal>
        </Menu.Root>}
      </div>
      {expanded&&<Form/>}
    </li>;
  }

  function renderGroup(nodeId:string,entries:ScenarioDraft[],c:EditorContext) {
    return <li key={nodeId} className="scenario-group" data-node-id={nodeId}>
      <details open={!collapsedGroups.has(nodeId)} onToggle={event=>{
        if (!event.currentTarget.isConnected) return;
        toggle(nodeId,event.currentTarget.open);
      }}>
        <summary><span className="scenario-group-name">{sourceName(nodeId)}</span>
          <span className="scenario-group-count" aria-label={translate("Взаимодействий: ") + entries.length}>{entries.length}</span></summary>
        <ul className="scenario-group-items">{entries.map(scenario=>renderScenario(scenario,c))}</ul>
      </details>
    </li>;
  }


  return <>{items.map(item=>Array.isArray(item)?renderGroup(item[0],item[1],c):renderScenario(item,c))}</>;
}
interface PanelProps {title:string;context:string;count:number|null;status:string;error:string;createHidden:boolean;blocked:boolean;commandStatus:string;commandError:string;retryHidden:boolean;retryTitle:string;pagination:boolean;pageNumber:string;previousDisabled:boolean;nextDisabled:boolean;List:ComponentType;Form:ComponentType;formInList:boolean;Dialog:ComponentType;Behavior:ComponentType;load():void;create(opener:HTMLElement):void;retry():void;previous():void;next():void}
function ScenarioPanel(p:PanelProps){return (              <section aria-labelledby="scenarios-title">
                <div className="scenarios-heading">
                  <h2 id="scenarios-title">{p.title}</h2>
                  <span id="scenarios-count" role="status" hidden={p.count===null} aria-label={p.count===null?undefined:translate("Взаимодействий: ")+p.count}>{p.count}</span>
                </div>
                <p id="scenarios-context">{p.context}</p>
                <p id="scenarios-status" role="status" aria-live="polite">{p.status}</p>
                <p id="scenarios-error" role="alert">{p.error}</p>
                <Button id="scenarios-retry" type="button" hidden={!p.error} onClick={p.load}>{translate("Повторить загрузку взаимодействий")}</Button>
                <p id="scenario-command-status" role="status" aria-live="polite">{p.commandStatus}</p>
                <p id="scenario-command-error" role="alert">{p.commandError}</p>
                <Button id="scenario-command-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{p.retryTitle}</Button>
                <ul id="scenarios-list" aria-label={translate("Взаимодействия")}><p.List/></ul>
                {!p.formInList&&<p.Form/>}
                <Button id="scenario-create" type="button" hidden={p.createHidden} disabled={p.blocked} onClick={event=>p.create(event.currentTarget)}>{translate("Добавить взаимодействие")}</Button>
                <p.Behavior/>
                <div id="scenarios-pagination" role="group" aria-label={translate("Страницы взаимодействий")} hidden={!p.pagination}>
                  <Button id="scenarios-previous" type="button" aria-label={translate("Предыдущие взаимодействия")} title={translate("Предыдущая страница")} disabled={p.previousDisabled} onClick={p.previous}><ChevronLeft size={14} strokeWidth={1.8} aria-hidden="true"/></Button>
                  <span id="scenarios-number" aria-live="polite">{p.pageNumber}</span>
                  <Button id="scenarios-next" type="button" aria-label={translate("Следующие взаимодействия")} title={translate("Следующая страница")} disabled={p.nextDisabled} onClick={p.next}><ChevronRight size={14} strokeWidth={1.8} aria-hidden="true"/></Button>
                </div>
                <p.Dialog/>
              </section>);}
interface LeaveProps {open:boolean;canSave:boolean;save():void;discard():void;stay():void}
function LeaveDialog(p:LeaveProps){const ref=useRef<HTMLDialogElement>(null);useLayoutEffect(()=>{const node=ref.current;if(!node)return;if(p.open&&!node.open)node.showModal();else if(!p.open&&node.open)node.close();},[p.open]);return (                <dialog ref={ref} onCancel={event=>{event.preventDefault();p.stay();}} id="scenario-leave-dialog" aria-labelledby="scenario-leave-title">
                  <h3 id="scenario-leave-title">{translate("Несохранённое взаимодействие")}</h3>
                  <p>{translate("Сохранить изменения перед сменой контекста?")}</p>
                  <Button type="button" id="scenario-leave-save" disabled={!p.canSave} onClick={p.save}>{translate("Сохранить")}</Button>
                  <Button type="button" id="scenario-leave-discard" onClick={p.discard}>{translate("Отбросить изменения")}</Button>
                  <Button type="button" id="scenario-leave-stay" onClick={p.stay}>{translate("Продолжить редактирование")}</Button>
                </dialog>);}
export function createScenarioModels(){return {list:createViewModel(ScenarioList),actions:createInteractionModel(),panel:createViewModel(ScenarioPanel),behavior:createViewModel(BehaviorInspector),dialog:createViewModel(LeaveDialog)};}

export function createScenarios({
  models, element, request, pageSize, workspace, findLayer, setInteractiveNodes, selectSource,
  reloadPages, findRole, setDocumentRole, closeInaccessibleDocument, prototypeVisible, subscribePrototype
}:Options) {
  let controller:AbortController|null=null,generation=0,offset=0,catalog:Catalog|null=null,scenarios:ScenarioDraft[]|null=null,key:string|null=null;
  let loadState:'empty'|'loading'|'ready'|'error'='empty',notice='',errorNotice='',leave:(()=>void)|null=null,catalogLoading=false;
  const operations = new Map<string,Operation>();
  const collapsedGroups = new Set<string>();
  const context = ():EditorContext => ({
    doc: workspace.documentId, screen: workspace.selectedScreen, node: workspace.layerSelection?.id ?? null,
    revision: workspace.revision, token: workspace.token, epoch: workspace.navigationEpoch,
    editable: !!workspace.token && ['Owner', 'Editor'].includes(workspace.documentRole??'') && workspace.isEditorVisible()
  });
  const operationKey = (c:{doc:string|null;screen:string|null}) => c.doc + '/' + c.screen;
  const currentOperation = () => operations.get(operationKey(context()));
  const opPending = () => ['pending', 'uncertain','sync'].includes(currentOperation()?.state??'');
  const sameScreen = (c:EditorContext) => c.doc === workspace.documentId && c.screen === workspace.selectedScreen && c.token === workspace.token &&
    c.epoch === workspace.navigationEpoch && workspace.isEditorVisible();
  const name = (kind:Exclude<keyof Catalog,'readDatasetFixture'>,id:string|null|undefined)=>interactionObjectName(catalog,kind,id??'');
  function sourceName(id:string) {
    const node = catalog?.nodes.find(n => n.id === id) ?? findLayer(id);
    if (!node) return translate("Элемент недоступен");
    const display = layerDisplayName(node);
    const caption = display.source === 'missing' ? node.kind : display.text;
    const duplicates = catalog?.nodes.filter(n => n.screenId === node.screenId && n.kind === node.kind && (layerDisplayName(n).source === 'missing' ? n.kind : layerDisplayName(n).text) === caption) ?? [];
    return duplicates.length > 1 ? (node.label ?? caption) : caption;
  }
  const description = (scenario:ScenarioDraft) => sourceName(scenario.nodeId) + ' · ' + (eventLabels[scenario.event??-1] ?? translate("Неизвестное событие"));
  function actionText(action:ActionDraft) {
    const label = (action.type?actionLabels[action.type]:undefined) ?? translate("Неизвестное действие");
    switch (action.type) {
      case 'navigate': case 'openOverlay': return label + ' · ' + name('screens', action.screenId);
      case 'showVariant': return label + ' · ' + (action.variantId === null ? translate("Базовое состояние") : name('variants', action.variantId));
      case 'selectDataset': return label + ' · ' + (action.datasetId === null ? translate("Без датасета") : name('datasets', action.datasetId));
      case 'setVariable': return label+' · '+name('variables',action.variableId)+' = '+(action.expression?describeExpression(action.expression,catalog):'?');
      case 'resetVariable':return label+' · '+name('variables',action.variableId);
      case 'if':return 'If '+(action.condition?describeExpression(action.condition,catalog):'?')+' · Then '+(action.thenActions?.length??0)+' / Else '+(action.elseActions?.length??0);
      case 'resetControlValue': return label + ' · ' + name('nodes',action.nodeId);
      case 'setDemoValue': return label + ' · ' + name('nodes', action.nodeId) + ' · ' + (action.value === null ? 'null' : action.value === '' ? translate("Пустая строка") : translate("Значение задано"));
      default: return label;
    }
  }
  const editor = createInteractionEditor({
    model:models.actions,element, request, current: context, catalog: () => catalog, sourceName,
    submit: (draft, scenario) => begin(draft.creating ? 'create' : 'update', scenario, draft.revision),
    pending: opPending, onClose: () => render(),reload:reloadDraft,canReload:()=>loadState==='ready'
  });
  let dialogOpen=false;
  function publishDialog(){models.dialog.publish({open:dialogOpen,canSave:editor.canSave(),save:()=>{if(editor.save())closeDialog();},discard:()=>{const next=leave;leave=null;closeDialog();editor.close();next?.();},stay:()=>{leave=null;closeDialog();}});}
  function closeDialog(){dialogOpen=false;publishDialog();}
  function requestLeave(next:()=>void) {
    if (!editor.draft) return true;
    if (opPending()) {
      // The immutable command is kept independently of the inspector and may be retried on return.
      leave = null; editor.close(); return true;
    }
    if (!editor.dirty()) { editor.close(); return true; }
    leave = next;
    dialogOpen=true;publishDialog();return false;
  }

  function render() {
    const c = context(), op = currentOperation(), selected = workspace.layerSelection;
    const base:PanelProps={title:selected?sourceName(selected.id):translate("Взаимодействия"),context:selected?selected.kind:c.screen?translate("Экран ")+(catalog?.screens.find(s=>s.id===c.screen)?.name||''):'',
      count:null,status:loadState==='loading'?translate("Загрузка взаимодействий…"):loadState==='error'?translate("Не удалось загрузить взаимодействия."):translate("Выберите экран."),
      error:loadState==='error'?translate("Не удалось загрузить взаимодействия. Повторите запрос."):'',createHidden:!c.editable||!c.node||loadState!=='ready'||!!editor.draft,blocked:opPending(),
      commandStatus:op?.state==='pending'?translate("Сохранение изменений…"):notice,commandError:op?.state==='sync'?translate("Команда подтверждена. Повторите обновление."):op?.state==='uncertain'?translate("Результат команды неизвестен. Повторите ту же команду."):errorNotice,
      retryHidden:!c.editable||!retryable(op),retryTitle:op?.kind==='delete'?translate("Повторить удаление взаимодействия"):translate("Повторить сохранение взаимодействия"),
      pagination:false,pageNumber:'',previousDisabled:true,nextDisabled:true,List:models.list.Component,Form:models.actions.form.Component,formInList:false,Dialog:models.dialog.Component,Behavior:models.behavior.Component,
      load:()=>{void load();},create:createDraft,retry:retryCommand,previous:()=>{offset=Math.max(0,offset-pageSize);render();},next:()=>{offset+=pageSize;render();}};
    publishDialog();
    if(catalog&&c.doc&&c.screen&&c.revision!==null&&prototypeVisible()&&loadState==='ready')
      models.behavior.publish({documentId:c.doc,screenId:c.screen,nodeId:c.node,revision:c.revision,editable:c.editable&&!opPending()&&!editor.draft,
        catalog,request,isCurrent:()=>sameScreen(c)&&workspace.revision===c.revision&&workspace.layerSelection?.id===(c.node??undefined),
        synchronize:async(revision,active)=>{await reloadPages(revision,active);}});
    else models.behavior.clear();
    if(loadState!=='ready'){models.list.clear();models.panel.publish(base);editor.refreshControls();return;}
    const visible = c.node ? (scenarios??[]).filter(s=>s.nodeId===c.node) : scenarios??[];
    const groups = new Map<string,ScenarioDraft[]>();
    if (!c.node) for (const scenario of visible) {
      if (!groups.has(scenario.nodeId)) groups.set(scenario.nodeId, []);
      groups.get(scenario.nodeId)?.push(scenario);
    }
    // Overview pages contain whole element groups. Selected-element pages contain scenarios.
    const rows = c.node ? visible : [...groups.entries()];
    if (offset >= rows.length) offset = Math.max(0, Math.floor((rows.length - 1) / pageSize) * pageSize);
    const items = rows.slice(offset, offset + pageSize);
    const activeId=editor.draft&&!editor.draft.creating?editor.draft.scenario.id:null;
    const formInList=!!activeId&&!!c.node&&items.some(item=>!Array.isArray(item)&&item.id===activeId);
    models.panel.publish({...base,formInList,count:visible.length,status:visible.length||editor.draft?'':c.node?translate("Нет взаимодействий."):translate("Нет взаимодействий на выбранном экране."),
      pagination:rows.length>pageSize,pageNumber:rows.length>pageSize?(offset+1)+'–'+(offset+items.length)+translate(" из ")+rows.length:'',previousDisabled:offset===0||!!editor.draft,nextDisabled:offset+items.length>=rows.length||!!editor.draft});
    models.list.publish({items,c,catalog,collapsedGroups:new Set(collapsedGroups),blocked:opPending()||!!editor.draft,activeId:formInList?activeId:null,Form:models.actions.form.Component,close:()=>{if(!opPending()&&requestLeave(()=>render()))render();},name,sourceName,description,actionText,selectSource,
      edit:(scenario,opener)=>{editor.open(scenario,opener);render();},
      remove:async scenario=>{if(await requestConfirmation(translate("Удалить взаимодействие «")+description(scenario)+'»?',{action:translate("Удалить")})&&sameScreen(c))begin('delete',scenario,c.revision);},
      toggle:(id,open)=>{if(open)collapsedGroups.delete(id);else collapsedGroups.add(id);}});
    editor.refreshControls();
  }

  async function readAll(c:EditorContext, signal:AbortSignal):Promise<ScenarioDraft[]> {
    if(!c.doc||!c.screen)throw new Error('Missing scenario context');
    const items:ScenarioDraft[]=[];
    let total:number|undefined;
    do {
      const query = new URLSearchParams({ screenId: c.screen, revision: String(c.revision), offset: String(items.length), limit: String(pageSize) });
      const result=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(c.doc)+'/scenarios?'+query,{},signal));
      if (result.documentId !== c.doc || result.revision !== c.revision || result.offset !== items.length ||
          result.limit !== pageSize || typeof result.total!=='number'||!Number.isSafeInteger(result.total) || !Array.isArray(result.items) ||
          result.total < items.length + result.items.length || (!result.items.length && items.length < result.total) ||
          (total !== undefined && total !== result.total)) throw new TypeError(translate("Некорректный ответ о сценариях"));
      const decoded=result.items.map(readScenario);
      for (const s of decoded) {
        if (s.screenId !== c.screen || typeof s.id !== 'string' || typeof s.nodeId !== 'string' ||
            !Number.isInteger(s.event) || !eventLabels[s.event??-1] || !Array.isArray(s.actions))
          throw new TypeError(translate("Некорректное взаимодействие"));
      }
      items.push(...decoded); total = result.total;
    } while (items.length < total);
    return items;
  }

  async function loadFailed(error:unknown,c:EditorContext,valid:()=>boolean,signal:AbortSignal) {
    if (!valid()) return;
    if (error instanceof ApiError && c.doc && (error.status===403||error.code==='DOCUMENT_NOT_FOUND')) {
      const role = await findRole(c.doc, signal).catch(() => undefined);
      if (!valid()) return;
      if (role === null || error.code === 'DOCUMENT_NOT_FOUND') { closeInaccessibleDocument(error.status); return; }
    }
    loadState = 'error'; render();
  }
  async function ensureCatalog() {
    if (!prototypeVisible() || !scenarios || catalog || catalogLoading || !controller || loadState === 'error') return;
    const c = context(), version = generation, signal = controller.signal;
    const valid = () => version === generation && !signal.aborted && sameScreen(c) && workspace.revision === c.revision;
    catalogLoading = true; loadState = 'loading'; render();
    try {
      if(!c.doc||c.revision===null)return;
      const objects=await readInteractionCatalog(request,c.doc,c.revision,signal);
      if (!valid()) return;
      catalog = objects; loadState = 'ready'; render();
    } catch (error) {
      await loadFailed(error, c, valid, signal);
    } finally {
      if (valid()) catalogLoading = false;
    }
  }
  const unsubscribePrototype = subscribePrototype(()=>{void ensureCatalog();});
  async function load() {
    controller?.abort(); controller = new AbortController();
    const c = context(), version = ++generation, signal = controller.signal;
    if (!c.doc || !c.screen || !Number.isSafeInteger(c.revision)) { reset(); return; }
    key = c.doc + ':' + c.screen + ':' + c.revision;
    const valid = () => version === generation && !signal.aborted && sameScreen(c) && workspace.revision === c.revision;
    scenarios=null;catalog=null; catalogLoading = false; loadState = 'loading';
    setInteractiveNodes([]); render();
    try {
      const items = await readAll(c, signal);
      if (!valid()) return;
      scenarios = items;
      setInteractiveNodes(items.map(s => s.nodeId));
      await ensureCatalog();
    } catch (error) {
      await loadFailed(error, c, valid, signal);
    }
  }

  function reset() {
    controller?.abort(); generation++; controller = null;
    collapsedGroups.clear();
    key = null; catalog=null;scenarios=null; catalogLoading = false; offset = 0; loadState = 'empty'; notice = errorNotice = '';
    leave = null; closeDialog(); editor.close(); setInteractiveNodes([]); render();
  }
  function refresh(screen:string|null|undefined) {
    if (!screen) { reset(); return; }
    const next = workspace.documentId + ':' + screen + ':' + workspace.revision;
    if (next === key) { editor.revisionChanged(); render(); return; }
    notice = errorNotice = '';
    editor.revisionChanged();
    load();
  }
  function onSelectionChanged() {
    offset = 0;
    if (editor.draft && editor.draft.scenario.nodeId !== context().node) editor.revisionChanged();
    render();
  }
  function createDraft(opener:HTMLElement){
    const c = context();
    if (!c.editable || !c.node || !c.screen || loadState !== 'ready' || opPending()) return;
    editor.open({ id: crypto.randomUUID(), screenId: c.screen, nodeId: c.node, event: null, actions: [] }, opener, true);
    render();
  }
  function reloadDraft(){
    const old = editor.draft;
    if (!old || loadState !== 'ready') return;
    const latest = scenarios?.find(s => s.id === old.scenario.id);
    editor.close();
    if (latest && context().node === latest.nodeId && context().editable) editor.open(latest, null);
    else if (!old.creating) errorNotice = translate("Взаимодействие больше недоступно.");
    render();
  }

  function begin(kind:CommandKind,scenario:ScenarioDraft,revision:number|null) {
    const c = context(), k = operationKey(c);
    if (!c.editable || !c.doc || !c.screen || revision===null || c.revision !== revision || operations.has(k)) return;
    const body = { commandId: crypto.randomUUID(), expectedRevision: revision,
      ...(kind === 'delete' ? { scenarioId: scenario.id } : { scenario: structuredClone(scenario) }) };
    let mutation:DocumentCommandOperation;
    try{
      const base={commandId:body.commandId,expectedRevision:revision};
      mutation=kind==='delete'?prepareDocumentCommand(c.doc,'delete-scenario',{...base,scenarioId:scenario.id})
        :prepareDocumentCommand(c.doc,kind==='create'?'create-scenario':'update-scenario',{...base,scenario:toApiScenario(scenario)});
    }catch(error){errorNotice=String(error);render();return;}
    const op:Operation = { kind, body, mutation, state: 'ready', token: c.token, doc: c.doc, screen: c.screen };
    operations.set(k, op); notice = errorNotice = ''; send(op);
  }
  const commandMessages = { create: translate("Создание взаимодействия подтверждено."), update: translate("Изменение взаимодействия подтверждено."), delete: translate("Удаление взаимодействия подтверждено.") };
  const sanitize = (value:unknown) => String(value ?? '').replace(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, translate("объект"));
  async function send(op:Operation) {
    const c = context(), k = operationKey(op);
    if (!c.editable || op.token !== workspace.token || op.doc !== c.doc || op.screen !== c.screen || operations.get(k) !== op || op.state === 'pending') return;
    const active = () => sameScreen(c) && operations.get(k) === op;
    op.state = 'pending'; render();
    try {
      const result=await op.mutation.execute({request,isCurrent:active,
        validate:ack=>{if(ack.revision<=op.body.expectedRevision)throw new TypeError(translate("Некорректное подтверждение"));},
        synchronize:async ack=>{await reloadPages(Math.max(workspace.revision??0,ack.revision),active);return active()&&(workspace.revision??0)>=ack.revision;}});
      if(operations.get(k)!==op)return;
      if(result.kind==='rejected'||result.kind==='conflict')throw result.error;
      if(result.kind!=='confirmed'){op.state='uncertain';return;}
      if(result.synchronization!=='synced'){op.state='sync';return;}
      operations.delete(k);
      const next = leave; leave = null; closeDialog(); editor.close();
      notice = commandMessages[op.kind]; errorNotice = '';
      render(); next?.();
    } catch (error) {
      if (operations.get(k) !== op) return;
      if (!(error instanceof ApiError)) { op.state = 'uncertain'; return; }
      operations.delete(k); leave = null; closeDialog();
      if (error.code === 'REVISION_CONFLICT') {
        await reloadPages(null, () => sameScreen(c));
        if (!sameScreen(c)) return;
        editor.revisionChanged();
        errorNotice = translate("Документ изменился. Черновик не сохранён.");
      } else if (error.status === 403 || error.code === 'DOCUMENT_NOT_FOUND') {
        const role = error.code === 'DOCUMENT_NOT_FOUND' ? null : await findRole(op.doc).catch(() => undefined);
        if (!sameScreen(c)) return;
        if (role === null) { closeInaccessibleDocument(error.status); return; }
        if (role === 'Viewer') setDocumentRole(role);
        errorNotice = translate("Доступ к документу утрачен или недостаточен.");
      } else {
        errorNotice = translate("Команда отклонена: ") + sanitize(error.message);
        if (!editor.draft && op.kind !== 'delete' && op.body.scenario && c.node === op.body.scenario.nodeId && workspace.revision === op.body.expectedRevision)
          editor.open(op.body.scenario, null, op.kind === 'create');
      }
      render();
    } finally {
      if (sameScreen(c)) render();
    }
  }
  function retryCommand(){
    const op = currentOperation(); if (op&&retryable(op)) send(op);
  }
  return {
    reset, dispose(){unsubscribePrototype();controller?.abort();operations.clear();}, refresh, retainAfterNodeEdit: refresh, clearLayerSelection: onSelectionChanged, onLayerSelected: onSelectionChanged,
    requestLeave, hasDirtyDraft: editor.dirty,
    clearDocumentCommands(doc:string) { for (const [key, op] of operations) if (op.doc === doc) operations.delete(key); },
    clearCommands() { operations.clear(); editor.close(); }
  };
}
