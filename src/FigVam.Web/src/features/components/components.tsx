import { t as translate } from "../../i18n/language";
import { memo, useContext, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { ChevronDown, ChevronRight, LayoutGrid, List, Search, X, MoreHorizontal } from 'lucide-react';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { TextInput } from '../../ui/Inputs';
import { createPanelStore } from '../../app/panel-store';
import { ComponentInspectorContext } from './component-inspector-context';
import { Menu } from '@base-ui/react/menu';
import { Button } from '../../ui/Button';
import { page, errorMessage, aborted } from '../../api/decode';
import type { ApiClient } from '../../api/api-client';
import { detail, groupCatalog, leafName, matchesFilter, mergeCatalog, readCatalog, usage, readUsageSummary, type UsageMode, type UsageSummary, type Detail, type Filter, type Group, type ResourceName, type Summary, type Usage, type ViewMode } from './catalog';
import { type LibraryEditorContext, type TemplateTarget } from './component-actions';
import { ComponentLifecyclePanel,type LifecycleMode,type ContractEdit } from './component-lifecycle';
import { ComponentDetail } from './component-detail';
import { ComponentPackagePanel } from './component-package-panel';
import { SharedLibraryPanel } from './shared-library-panel';
import { ComponentVisual } from './component-visual';
import { createComponentVisualLoader, type ComponentVisualLoader, type VisualContext } from '../../canvas/component-visual';
import type { Theme } from '../../core/tokens/token-model';

interface Context { documentId: string | null; revision: number | null; catalogRevision: number | null; theme?: Theme }
export const COMPONENT_DRAG_TYPE='application/x-figvam-component';
interface State {
  items: Summary[]; selection: string | null; query: string; filter: Filter;
  status: string; error: string; retry: boolean; loading: boolean; total: number;
  component: Detail | null; detailTitle: string; detailError: string;
  usages: Usage[]; usageStatus: string; usageError: string; usageVisible: boolean; usageOffset: number; usageTotal: number; usageSummary:UsageSummary|null;usageMode:UsageMode;
}
const initial = (): State => ({
  items: [], selection: null, query: '', filter: 'all', status: '', error: '', retry: false, loading: false, total: 0,
  component: null, detailTitle: '', detailError: '', usages: [], usageStatus: '', usageError: '', usageVisible: false, usageOffset: 0, usageTotal: 0,usageSummary:null,usageMode:'direct'
});
export interface ComponentCreationInput {name:string;description:string;fromSelection:boolean;width:number;height:number}
interface ViewProps {
  state: State; pageSize: number; resetKey: number; creationIntent?:number;
  loader: ComponentVisualLoader; visualContext: VisualContext|null; editor:LibraryEditorContext;
  insert(id:string):void; apply(target:TemplateTarget):void; findUsages(id:string):void; startDrag(id:string):boolean; endDrag():void;
  search(value: string): void; filter(value: Filter): void; select(id: string): void;
  load(): void; more(): void; loadDetail(): void; showUsages(): void; changeUsageMode(mode:UsageMode):void; navigateUsage(usage:Usage):void;goBack?():void;
  openSource(id: string): void; openPlayground?(id:string,variant:string|null,templateKind:string|null):void; resourceName: ResourceName;
  create(input:ComponentCreationInput):Promise<boolean>;
  request:ApiClient;editContract(edit:ContractEdit,revision:number):boolean;
  packageContext:{documentId:string;revision:number}|null; synchronizePackage(revision:number):Promise<boolean>;
}
function savedMode(): ViewMode {
  try { return localStorage.getItem('figvam.component-library.mode') === 'grid' ? 'grid' : 'list'; } catch { return 'list'; }
}
type RowProps=Pick<ViewProps,'state'|'select'|'openSource'|'loader'|'visualContext'|'editor'|'insert'|'findUsages'|'startDrag'|'endDrag'|'openPlayground'>&{openLifecycle(id:string,mode:LifecycleMode):void;openPackage(id:string):void};
function ComponentRow(p:RowProps&{item:Summary}){
  const {item,state}=p;
  const [menu,setMenu]=useState(false),[dragging,setDragging]=useState(false);
  return <li className="component-row" data-selected={item.id===state.selection} data-dragging={dragging}
      draggable={p.editor.canEdit&&p.editor.canInsert}
      onDragStart={e=>{
        if(!p.startDrag(item.id)){e.preventDefault();return;}
        e.dataTransfer.effectAllowed='copy';e.dataTransfer.setData(COMPONENT_DRAG_TYPE,item.id);
        const thumbnail=e.currentTarget.querySelector<HTMLElement>('.component-visual-viewport');
        if(thumbnail)e.dataTransfer.setDragImage(thumbnail,thumbnail.clientWidth/2,thumbnail.clientHeight/2);
        setDragging(true);setMenu(false);
      }}
      onDragEnd={()=>{setDragging(false);p.endDrag();}}
      onContextMenu={e=>{e.preventDefault();setMenu(value=>!value);}}
      onKeyDown={e=>{if(e.key==='ContextMenu'||e.shiftKey&&e.key==='F10'){e.preventDefault();setMenu(true);}if(e.key==='Escape')setMenu(false);}}>
    <ComponentVisual loader={p.loader} context={p.visualContext} id={item.id} visualKey={item.visualKey}/>
    <Button className="component-row-action" aria-label={item.name} title={item.name} aria-pressed={item.id===state.selection}
      onClick={()=>p.select(item.id)} onDoubleClick={()=>!item.libraryVersion&&p.openSource(item.id)}>
      <span className="component-row-label"><span>{leafName(item.name)}</span><small>{item.libraryVersion ? item.libraryName+' · '+item.libraryVersion+' · '+translate("Только чтение") : item.templateKind ? translate("Шаблон · ")+item.templateKind : translate("Компонент")}</small></span>
    </Button>
    <Button className="component-menu-toggle" aria-label={translate("Действия: ")+item.name} aria-expanded={menu} onClick={()=>setMenu(value=>!value)}><MoreHorizontal size={14}/></Button>
    {menu&&<div className="component-context-menu" aria-label={translate("Действия ")+item.name}>
      <Button disabled={!p.editor.canInsert} onClick={()=>{setMenu(false);p.insert(item.id);}}>{translate("Вставить экземпляр")}</Button>
      {item.templateKind&&<Button onClick={()=>{setMenu(false);p.select(item.id);}}>{translate("Применить шаблон…")}</Button>}
      {p.openPlayground&&<Button onClick={()=>{setMenu(false);p.openPlayground?.(item.id,null,item.templateKind??null);}}>{translate("Открыть Playground")}</Button>}
      <Button disabled={!!item.libraryVersion} onClick={()=>{setMenu(false);p.openSource(item.id);}}>{translate("Редактировать исходный компонент")}</Button>
      <Button onClick={()=>{setMenu(false);p.findUsages(item.id);}}>{translate("Найти использования")}</Button>
      <Button disabled={!p.editor.canCreate} onClick={()=>{setMenu(false);p.openPackage(item.id);}}>{translate("Экспорт пакета…")}</Button>
      {(['rename','group','description','replace','delete'] as const).map((mode,i)=><Button key={mode} disabled={!p.editor.canEdit||!!item.libraryVersion} onClick={()=>{setMenu(false);p.openLifecycle(item.id,mode);}}>{[translate("Переименовать"),translate("Переместить в группу"),translate("Изменить описание"),translate("Заменить использования…"),translate("Удалить компонент…")][i]}</Button>)}
    </div>}
  </li>;
}
function CatalogGroup(p:RowProps&{group:Group;mode:ViewMode;collapsed:ReadonlySet<string>;toggle(path:string):void}){
  const {group,mode,state,collapsed,toggle}=p;
  return <>
    {group.items.length>0&&<ul className={'component-items component-items-'+mode}>
      {group.items.map(item=><ComponentRow key={item.id} {...p} item={item}/>)}
    </ul>}
    {group.groups.map(child=>{
      const open=!!state.query.trim()||!collapsed.has(child.path);
      return <section className="component-group" key={child.path}>
        <Button className="component-group-toggle" aria-expanded={open} onClick={()=>toggle(child.path)} disabled={!!state.query.trim()}>
          {open?<ChevronDown size={14}/>:<ChevronRight size={14}/>}<span>{child.name}</span>
        </Button>
        {open&&<CatalogGroup {...p} group={child}/>}
      </section>;
    })}
  </>;
}
function View(p: ViewProps) {
  const { state } = p;
  const focusInspector=useContext(ComponentInspectorContext);
  const select=(id:string)=>focusInspector(()=>p.select(id));
  const [mode,setMode] = useState<ViewMode>(savedMode);
  const [lifecycle,setLifecycle]=useState<{id:string;mode:LifecycleMode}|null>(null);
  const [packagePanel,setPackagePanel]=useState<{mode:'export'|'import'|'publish'|'libraries';root?:string}|null>(null);
  useEffect(()=>{setLifecycle(null);setPackagePanel(null);},[p.resetKey]);
  const openLifecycle=(id:string,mode:LifecycleMode)=>focusInspector(()=>{p.select(id);setLifecycle({id,mode});});
  const [creating,setCreating]=useState(false),[name,setName]=useState(''),[description,setDescription]=useState(''),[width,setWidth]=useState('240'),[height,setHeight]=useState('160'),[fromSelection,setFromSelection]=useState(false),[saving,setSaving]=useState(false);
  const count=p.editor.selectionCount??0;
  useEffect(()=>{if(p.creationIntent){setCreating(true);setFromSelection(true);}},[p.creationIntent]);
  const valid=!!name.trim()&&(fromSelection?count>0:Number(width)>0&&Number(width)<=10000&&Number(height)>0&&Number(height)<=10000);
  async function create(){
    if(!valid||saving)return;
    setSaving(true);
    try{if(await p.create({name:name.trim(),description,fromSelection,width:Number(width),height:Number(height)})){setCreating(false);setName('');setDescription('');}}
    finally{setSaving(false);}
  }
  const [collapsed,setCollapsed] = useState<Set<string>>(new Set());
  useEffect(()=>setCollapsed(new Set()),[p.resetKey]);
  const groups = useMemo(()=>groupCatalog(state.items,state.filter),[state.items,state.filter]);
  const scroll = useRef<HTMLDivElement>(null), sentinel = useRef<HTMLDivElement>(null);
  const more = p.more;
  useEffect(()=>{
    if (state.loading || state.retry || state.items.length >= state.total || !scroll.current || !sentinel.current) return;
    const observer = new IntersectionObserver(entries=>{if(entries.some(e=>e.isIntersecting))more();},{root:scroll.current,rootMargin:'120px'});
    observer.observe(sentinel.current);
    return ()=>observer.disconnect();
  },[state.loading,state.retry,state.items.length,state.total,more]);
  function changeMode(value: ViewMode) {
    setMode(value);
    try { localStorage.setItem('figvam.component-library.mode',value); } catch { /* preference is optional */ }
  }
  return <div className="component-library">
    <h2 id="components-title" className="visually-hidden">{translate("Каталог компонентов")}</h2>
    <div className="component-catalog-actions">
      <Button type="button" aria-label={translate("Создать компонент")} aria-expanded={creating} disabled={!p.editor.canCreate||saving} onClick={()=>setCreating(v=>!v)}>{translate("+ Новый компонент")}</Button>
      <Menu.Root modal={false}>
        <Menu.Trigger id="component-catalog-menu" className="component-catalog-menu-trigger" aria-label={translate("Операции с каталогом компонентов")} title={translate("Операции с каталогом компонентов")}><MoreHorizontal size={17} aria-hidden="true"/></Menu.Trigger>
        <Menu.Portal>
          <Menu.Positioner align="end" sideOffset={4} className="file-command-positioner">
            <Menu.Popup className="file-command-menu">
              <Menu.Item disabled={!p.editor.canCreate||!p.packageContext} onClick={()=>setPackagePanel({mode:'import'})}>{translate("Импорт пакета…")}</Menu.Item>
              <Menu.Item disabled={!p.editor.canCreate||!p.packageContext} onClick={()=>setPackagePanel({mode:'export'})}>{translate("Экспорт пакета…")}</Menu.Item>
              <Menu.Item disabled={!p.editor.canCreate||!p.packageContext} onClick={()=>setPackagePanel({mode:'publish'})}>{translate("Опубликовать библиотеку")}</Menu.Item>
            </Menu.Popup>
          </Menu.Positioner>
        </Menu.Portal>
      </Menu.Root>
    </div>
    <Button className="shared-libraries-action" aria-expanded={packagePanel?.mode==='libraries'} disabled={!p.packageContext||!!packagePanel} onClick={()=>setPackagePanel({mode:'libraries'})}>{translate("Общие библиотеки")}</Button>
    {packagePanel?.mode==='libraries'&&p.packageContext&&<SharedLibraryPanel key={p.packageContext.documentId} context={p.packageContext} editable={!!p.editor.canCreate} request={p.request} synchronize={p.synchronizePackage} close={()=>setPackagePanel(null)}/>}
    {packagePanel&&packagePanel.mode!=='libraries'&&p.packageContext&&<ComponentPackagePanel key={p.packageContext.documentId+':'+packagePanel.mode+':'+(packagePanel.root??'')} mode={packagePanel.mode} initialRoot={packagePanel.root} context={p.packageContext} editable={!!p.editor.canCreate} request={p.request} synchronize={p.synchronizePackage} close={()=>setPackagePanel(null)}/>}
    {creating&&<fieldset disabled={saving||!p.editor.canCreate}><legend>{translate("Новый компонент")}</legend>
      <label>{translate("Источник ")}<select value={fromSelection?'selection':'empty'} onChange={e=>setFromSelection(e.target.value==='selection')}><option value="empty">{translate("Пустой Frame")}</option><option value="selection" disabled={!count}>{translate("Выбранные слои (")}{count})</option></select></label>
      <label>{translate("Название ")}<input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>
      <label>{translate("Описание ")}<textarea value={description} onChange={e=>setDescription(e.target.value)} maxLength={4096}/></label>
      {!fromSelection&&<><label>{translate("Ширина ")}<input type="number" min={1} max={10000} value={width} onChange={e=>setWidth(e.target.value)}/></label><label>{translate("Высота ")}<input type="number" min={1} max={10000} value={height} onChange={e=>setHeight(e.target.value)}/></label></>}
      <Button type="button" disabled={!valid} onClick={()=>void create()}>{translate("Создать и открыть")}</Button>
      <Button type="button" onClick={()=>setCreating(false)}>{translate("Отмена")}</Button>
    </fieldset>}
    <div className="component-library-toolbar">
      <div className="component-search"><Search size={16} aria-hidden="true"/>
        <TextInput id="components-query" aria-label={translate("Поиск компонентов")} placeholder={translate("Поиск компонентов")} value={state.query} maxLength={256} onChange={e=>p.search(e.target.value)}/>
        {state.query && <Button className="icon-action" aria-label={translate("Очистить поиск")} onClick={()=>p.search('')}><X size={14}/></Button>}
      </div>
      <div className="component-library-controls">
        <select aria-label={translate("Тип компонента")} value={state.filter} onChange={e=>{const value=e.target.value;if(value==='all'||value==='ordinary'||value==='template')p.filter(value);}}>
          <option value="all">{translate("Все компоненты")}</option><option value="ordinary">{translate("Компоненты")}</option><option value="template">{translate("Шаблоны контролов")}</option>
        </select>
        <Button className="icon-action" aria-label={translate("Список компонентов")} aria-pressed={mode==='list'} onClick={()=>changeMode('list')}><List size={16}/></Button>
        <Button className="icon-action" aria-label={translate("Сетка компонентов")} aria-pressed={mode==='grid'} onClick={()=>changeMode('grid')}><LayoutGrid size={16}/></Button>
      </div>
    </div>
    <StatusMessage id="components-status">{state.status}</StatusMessage>
    <InlineError id="components-error">{state.error}</InlineError>
    {state.retry && <Button id="components-retry" onClick={p.load}>{translate("Повторить загрузку каталога")}</Button>}
    <div id="components-list" className="component-catalog-scroll" ref={scroll} aria-label={translate("Компоненты документа")} aria-busy={state.loading}>
      <CatalogGroup {...p} select={select} findUsages={id=>focusInspector(()=>p.findUsages(id))} openPackage={id=>setPackagePanel({mode:'export',root:id})} openLifecycle={openLifecycle} group={groups} mode={mode} collapsed={collapsed} toggle={path=>setCollapsed(previous=>{const next=new Set(previous);if(next.has(path))next.delete(path);else next.add(path);return next;})}/>
      {!state.loading && !state.retry && state.items.length===state.total && !state.items.some(i=>matchesFilter(i,state.filter)) &&
        <p className="component-empty">{state.query || state.filter!=='all' ? translate("Нет подходящих компонентов.") : translate("Создайте первый компонент из слоя в инспекторе.")}</p>}
      <div ref={sentinel} aria-hidden="true"/>
    </div>
    {lifecycle&&state.component?.id===lifecycle.id&&p.visualContext&&<ComponentLifecyclePanel key={lifecycle.id+':'+lifecycle.mode+':'+p.visualContext.revision} source={state.component} mode={lifecycle.mode} context={p.visualContext} request={p.request} editable={p.editor.canEdit} edit={p.editContract} findUsages={()=>{setLifecycle(null);p.findUsages(lifecycle.id);}} close={()=>setLifecycle(null)}/>}
  </div>;
}
function DefinitionInspector(p:ViewProps){
  const {state}=p;
  if(!state.selection)return <p className="component-inspector-empty">{translate("Выберите компонент в каталоге.")}</p>;
  return <ComponentDetail component={state.component} title={state.detailTitle} error={state.detailError}
      usages={state.usages} usageStatus={state.usageStatus} usageError={state.usageError} usageVisible={state.usageVisible}
      usageSummary={state.usageSummary} usageMode={state.usageMode} navigateUsage={p.navigateUsage} goBack={p.goBack} resourceName={p.resourceName}
      loader={p.loader} visualContext={p.visualContext} editor={p.editor} templateKind={state.items.find(i=>i.id===state.selection)?.templateKind??null} visualKey={state.items.find(i=>i.id===state.selection)?.visualKey??''} insert={()=>{if(state.selection)p.insert(state.selection);}} apply={p.apply} openPlayground={p.openPlayground} readOnlySource={!!state.items.find(i=>i.id===state.selection)?.libraryVersion} openSource={id=>p.openSource(id)} retry={p.loadDetail} showUsages={p.showUsages} changeUsageMode={p.changeUsageMode}/>;
}

/** The catalog and definition inspector are two views of one immutable model.
 * There is one selection, one loader, and one mounted detail view. */
export function createComponentsModel(){
  const store=createPanelStore<ViewProps|null>(null);
  function Catalog(){const p=useSyncExternalStore(store.subscribe,store.getSnapshot);return p?<View {...p}/>:null;}
  function Inspector(){const p=useSyncExternalStore(store.subscribe,store.getSnapshot);return p?<DefinitionInspector {...p}/>:null;}
  return {Component:memo(Catalog),InspectorComponent:memo(Inspector),publish:store.publish,clear:()=>store.publish(null)};
}
export function createComponents({model,request,pageSize,getContext,openSource=()=>{},openPlayground,navigateUsage=()=>{},returnFromUsage,canReturnFromUsage=()=>false,resourceName=()=>undefined,getEditor=()=>({canEdit:false,canInsert:false,selected:null,reason:translate("Выберите экран")}),insertInstance=()=>false,applyTemplate=()=>false,createComponent=async()=>false,editContract=()=>false,synchronizePackage=async()=>false}:{
  model: ReturnType<typeof createComponentsModel>; request: ApiClient; pageSize: number; getContext(): Context;
  openSource?(id: string): void; openPlayground?(id:string,variant:string|null,templateKind:string|null):void; navigateUsage?(usage:Usage):void;returnFromUsage?():void;canReturnFromUsage?():boolean; resourceName?: ResourceName;
  createComponent?(input:ComponentCreationInput):Promise<boolean>;editContract?(edit:ContractEdit,revision:number):boolean;synchronizePackage?(revision:number):Promise<boolean>;
  getEditor?():LibraryEditorContext; insertInstance?(id:string):boolean; applyTemplate?(target:TemplateTarget):boolean;
}) {
  const loader=createComponentVisualLoader(request);
  let state=initial(), resetKey=0, offset=0, loaded=false,creationIntent=0;
  let catalog: AbortController|null=null, details: AbortController|null=null, usages: AbortController|null=null, navigation: AbortController|null=null;
  let debounce: ReturnType<typeof setTimeout>|undefined;
  let dragged:{id:string;documentId:string;revision:number}|null=null;
  let snapshot: {documentId:string;revision:number}|null=null;
  const isFresh=()=>snapshot?.documentId===getContext().documentId&&snapshot?.revision===getContext().revision;
  const stop = ()=>{catalog?.abort();details?.abort();usages?.abort();navigation?.abort();clearTimeout(debounce);};
  function render(patch: Partial<State> = {}) {
    state={...state,...patch};
    const ctx=getContext();
    const visualContext=snapshot&&snapshot.documentId===ctx.documentId?{...snapshot,theme:ctx.theme??'Light' as const}:null;
    const editor=getEditor();
    const currentEditor=isFresh()?editor:{...editor,canEdit:false,canInsert:false,reason:translate("Каталог обновляется.")};
    model.publish({state,pageSize,resetKey,creationIntent,loader,visualContext,editor:currentEditor,request,packageContext:ctx.documentId&&ctx.revision!==null?{documentId:ctx.documentId,revision:ctx.revision}:null,synchronizePackage,editContract:(edit,revision)=>isFresh()&&editContract(edit,revision),create:createComponent,insert,apply:target=>{if(!isFresh()||!applyTemplate(target))render({detailError:translate("Не удалось применить шаблон. Проверьте выбранный контрол и завершите другие изменения.")});},findUsages,startDrag,endDrag:()=>{dragged=null;},search,filter,select,load:()=>void (snapshot&&!isFresh()?synchronize():load()),more:()=>void more(),
      loadDetail:()=>void readDetail(),showUsages:()=>{render({usageVisible:true});void readUsages();},
      changeUsageMode:mode=>{if(state.usageMode!==mode){render({usageMode:mode,usages:[]});void readUsages();}},navigateUsage:usage=>{if(isFresh())navigateUsage(usage);},goBack:canReturnFromUsage()?returnFromUsage:undefined,
      openSource: id=>{if(state.items.some(i=>i.id===id)){void openDefinition(id);}else openSource(id);},
      openPlayground:openPlayground?(id,variant,templateKind)=>{if(isFresh())openPlayground(id,variant,templateKind);}:undefined,resourceName});
  }
  function context(controller: AbortController) {
    const {documentId,revision}=getContext();
    if (!documentId || revision===null || !Number.isSafeInteger(revision)) return null;
    const valid=()=>!controller.signal.aborted&&getContext().documentId===documentId&&getContext().revision===revision;
    return {revision,valid,base:'/api/v1/documents/'+encodeURIComponent(documentId)+'/components'};
  }
  async function openDefinition(id: string) {
    if(state.component?.id===id){openSource(state.component.rootNodeId);return;}
    navigation?.abort();const controller=new AbortController(),ctx=context(controller);navigation=controller;
    if(!ctx)return;
    try {
      const c=detail(await request(ctx.base+'/'+encodeURIComponent(id)+'?revision='+ctx.revision,{},controller.signal,ctx.valid));
      if(ctx.valid())openSource(c.rootNodeId);
    } catch { if(ctx.valid())render({error:translate("Не удалось открыть исходный компонент.")}); }
  }
  function startCreateFromSelection(){creationIntent++;render();}
  function reset(){creationIntent=0;stop();loader.reset();snapshot=null;dragged=null;resetKey++;loaded=false;offset=0;state=initial();render();}
  function search(query:string){
    stop();
    render({query,component:null,detailTitle:translate("Загрузка…"),usages:[],items:[],total:0,loading:true,status:translate("Поиск компонентов…"),error:'',retry:false});
    debounce=setTimeout(()=>void load(),180);
  }
  function filter(value:Filter){
    const selected=state.items.find(i=>i.id===state.selection);
    if(selected&&!matchesFilter(selected,value)){details?.abort();usages?.abort();render({filter:value,selection:null,component:null,usageVisible:false});}
    else render({filter:value});
    void load();
  }
  function insert(id:string){if(!isFresh()||!insertInstance(id))render({error:translate("Не удалось вставить компонент. Выберите доступный контейнер.")});}
  function startDrag(id:string){const ctx=getContext();if(!isFresh()||!ctx.documentId||ctx.revision===null||!getEditor().canInsert||!state.items.some(i=>i.id===id))return false;dragged={id,documentId:ctx.documentId,revision:ctx.revision};return true;}
  function getDrag(){const ctx=getContext();return dragged&&dragged.documentId===ctx.documentId&&dragged.revision===ctx.revision?dragged.id:null;}
  function findUsages(id:string,mode:UsageMode='direct'){if(state.selection===id){render({usageVisible:true,usageMode:mode});void readUsages();}else select(id,true,mode);}
  function select(id:string,show=false,mode:UsageMode='direct'){
    if(state.selection===id)return;
    details?.abort();usages?.abort();
    render({selection:id,component:null,detailTitle:translate("Загрузка…"),detailError:'',usageVisible:show,usageOffset:0,usageTotal:0,usageSummary:null,usageMode:mode,usages:[],usageError:''});
    void readDetail();
  }
  async function load():Promise<void>{
    stop();loaded=true;offset=0;catalog=new AbortController();
    render({items:[],total:0,loading:true,status:translate("Загрузка компонентов…"),error:'',retry:false,
      component:null,detailTitle:translate("Загрузка…"),detailError:'',usages:[]});
    await readPage(catalog);
  }
  async function more():Promise<void>{
    if(state.loading||state.retry||!catalog||offset>=state.total)return;
    render({loading:true});
    await readPage(catalog);
  }
  async function readPage(controller:AbortController):Promise<void>{
    const ctx=context(controller);
    if(!ctx){render({loading:false,status:''});return;}
    try {
      do {
        const params=new URLSearchParams({revision:String(ctx.revision),offset:String(offset),limit:String(pageSize),search:state.query.trim(),kind:state.filter});
        const data=await request(ctx.base+'/catalog?'+params,{},controller.signal,ctx.valid);
        if(!ctx.valid())return;
        const result=readCatalog(data);
        if(!result.items.length&&offset<result.total)throw new Error(translate("Не удалось загрузить полный каталог."));
        offset+=result.items.length;
        const items=mergeCatalog(state.items,result.items);
        const documentId=getContext().documentId;
        if(documentId)snapshot={documentId,revision:ctx.revision};
        render({items,total:result.total,status:result.total?translate("Компонентов: ")+result.total:translate("Компоненты не найдены.")});
        // Small catalogs are fetched automatically; large catalogs are fetched
        // progressively, including enough pages to restore an existing selection.
      } while(offset<state.total&&(state.total<=100||!!state.selection&&!state.items.some(i=>i.id===state.selection)));
      if(!ctx.valid())return;
      if(state.selection&&state.items.some(i=>i.id===state.selection)){
        if(!state.component)void readDetail();
      }else if(offset>=state.total){
        details?.abort();usages?.abort();
        render({selection:null,component:null,usageVisible:false,usageOffset:0,usageTotal:0,usages:[]});
      }
      render({loading:false});
    }catch(error){if(ctx.valid()&&!aborted(error))render({loading:false,status:'',error:errorMessage(error),retry:true});}
  }
  async function readDetail(preserve=false):Promise<void>{
    details?.abort();usages?.abort();const controller=new AbortController();details=controller;
    const id=state.selection,ctx=context(controller);
    if(!id||!ctx)return;
    const active=()=>ctx.valid()&&state.selection===id;
    render(preserve?{detailError:''}:{detailTitle:translate("Загрузка…"),detailError:'',component:null});
    try {
      const c=detail(await request(ctx.base+'/'+encodeURIComponent(id)+'?revision='+ctx.revision,{},controller.signal,active));
      if(!active())return;
      render({component:c,detailTitle:c.name});
      if(state.usageVisible)void readUsages();
    }catch(error){if(active()&&!aborted(error))render({detailTitle:translate("Компонент недоступен"),detailError:errorMessage(error)});}
  }
  async function readUsages():Promise<void>{
    usages?.abort();const controller=new AbortController();usages=controller;
    const id=state.selection,ctx=context(controller);
    if(!id||!ctx)return;
    const active=()=>ctx.valid()&&state.selection===id;
    const mode=state.usageMode;
    render({usages:[],usageStatus:translate("Загрузка использований…"),usageError:'',usageSummary:null});
    try {
      let items:Usage[]=[],total=0;
      do{
        const params=new URLSearchParams({revision:String(ctx.revision),mode,offset:String(items.length),limit:'100'});
        const data=await request(ctx.base+'/'+encodeURIComponent(id)+'/references?'+params,{},controller.signal,active);
        if(!active()||state.usageMode!==mode)return;
        const result=page(data,usage);
        total=result.total;
        if(!result.items.length&&items.length<total)throw new Error(translate("Не удалось загрузить использования."));
        items=[...items,...result.items];
        render({usages:items,usageTotal:total,usageSummary:readUsageSummary(data),usageStatus:items.length<total?translate("Загрузка использований…"):translate("Использований: ")+total});
      }while(items.length<total);
    }catch(error){if(active()&&!aborted(error))render({usageStatus:'',usageError:errorMessage(error)});}
  }
  async function synchronize():Promise<void>{
    if(!loaded)return;
    stop();const controller=new AbortController();catalog=controller;
    const ctx=context(controller);if(!ctx)return;
    const wanted=Math.max(pageSize,state.items.length);
    let items:Summary[]=[],total=0;
    render({loading:true,status:translate("Обновление компонентов…"),error:'',retry:false});
    try{
      do{
        const params=new URLSearchParams({revision:String(ctx.revision),offset:String(items.length),limit:String(pageSize),search:state.query.trim(),kind:state.filter});
        const result=readCatalog(await request(ctx.base+'/catalog?'+params,{},controller.signal,ctx.valid));
        if(!ctx.valid())return;
        total=result.total;
        if(!result.items.length&&items.length<total)throw new Error(translate("Не удалось загрузить полный каталог."));
        items=mergeCatalog(items,result.items);
      }while(items.length<total&&(items.length<wanted||!!state.selection&&!items.some(i=>i.id===state.selection)));
      if(!ctx.valid())return;
      offset=items.length;
      const documentId=getContext().documentId;
      if(documentId)snapshot={documentId,revision:ctx.revision};
      const selection=state.selection&&items.some(i=>i.id===state.selection)?state.selection:null;
      render({items,total,selection,loading:false,status:total?translate("Компонентов: ")+total:translate("Компоненты не найдены."),
        ...(!selection?{component:null,usageVisible:false,usageOffset:0,usageTotal:0,usages:[]}: {})});
      if(selection)void readDetail(true);
    }catch(error){if(ctx.valid()&&!aborted(error))render({loading:false,status:'',error:errorMessage(error),retry:true});}
  }
  function refresh(){if(loaded)void synchronize();}
  render();return {findUsages,startCreateFromSelection,reset,load,refresh,refreshView:()=>render(),getDrag,endDrag:()=>{dragged=null;}};
}
