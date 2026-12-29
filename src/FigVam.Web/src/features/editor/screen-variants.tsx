import { t as translate } from "../../i18n/language";
import { prepareDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { TextInput } from '../../ui/Inputs';
import { createViewModel } from '../../app/view-model';
import { createContext, useContext, useState } from 'react';
import { Popover } from '@base-ui/react/popover';
import { ChevronDown } from 'lucide-react';
import { Button } from '../../ui/Button';
import { Pagination } from '../../ui/Pagination';
import type { ApiClient } from '../../api/api-client';
import { requiredRecord, text, page, aborted, errorMessage } from '../../api/decode';
import type { components } from '../../api/schema.generated';
type VariantCommand=components['schemas']['AddScreenVariantRequest'];
type WidthRange = {minWidth:number|null;maxWidth:number|null};
interface Variant {id:string;name:string;empty:boolean;widthRange?:WidthRange}
const widthLabel = (range:WidthRange) => (range.minWidth??0)+' ≤ W'+(range.maxWidth===null?'':' < '+range.maxWidth);
const sampleWidth = (range:WidthRange) => range.maxWidth===null
  ? Math.max(390,range.minWidth??0) : Math.max(Number.EPSILON,((range.minWidth??0)+range.maxWidth)/2);
function decodeVariant(value:unknown):Variant {
  const item=requiredRecord(value),range=item.widthRange==null?null:requiredRecord(item.widthRange);
  return {id:text(item.id),name:text(item.name),empty:Array.isArray(item.overrides)&&item.overrides.length===0,
    ...(range?{widthRange:{minWidth:typeof range.minWidth==='number'?range.minWidth:null,maxWidth:typeof range.maxWidth==='number'?range.maxWidth:null}}:{})};
}
function parseRange(form:HTMLFormElement):WidthRange {
  const values=new FormData(form), min=String(values.get('minWidth')??''),max=String(values.get('maxWidth')??'');
  return {minWidth:min===''?null:Number(min),maxWidth:max===''?null:Number(max)};
}
interface Workspace {isEditorVisible(): boolean; documentId:string|null;documentRole:string|null;selectedScreen:string|null;revision:number|null;catalogRevision:number|null;token:string|null;navigationEpoch:number}
interface Options {model:ReturnType<typeof createScreenVariantsModel>;request:ApiClient;refreshPages(revision?: number): Promise<unknown>;onSelectionChanged?():void;onStructureAvailabilityChanged?():void;pageSize:number;workspace:Workspace}
type EditCommand=components['schemas']['EditScreenBreakpointRequest'];
interface Operation {body:VariantCommand|EditCommand;kind:'create'|'edit'|'delete';mutation:DocumentCommandOperation;selectionEpoch:number;state:'ready'|'pending'|'uncertain'|'sync'}
interface State {items:Variant[];status:string;error:string;retry:boolean;offset:number;total:number;formKey:number;hasBase:boolean}
export const ScreenVariantManagementContext=createContext(true);
const initial=():State=>({items:[],status:translate("Выберите экран."),error:'',retry:false,offset:0,total:0,formKey:0,hasBase:false});
function View({state,selected,selectedName,breakpoint,designWidth,editable,enabled,op,pageSize,select,selectBreakpoint,setDesignWidth,create,editBreakpoint,retry,retryCommand,move}:{state:State;selected:string|null;selectedName:string;breakpoint:Variant|null;designWidth:number|null;editable:boolean;enabled:boolean;op:Operation|undefined;pageSize:number;select(id:string|null):void;selectBreakpoint(item:Variant|null):void;setDesignWidth(width:number|null):void;create(name:string,range?:WidthRange):void;editBreakpoint(name:string|null,range:WidthRange|null):void;retry():void;retryCommand():void;move(delta:number):void}){
  const [open,setOpen]=useState(false);
  const [confirmDelete,setConfirmDelete]=useState<string|null>(null);
  const management=useContext(ScreenVariantManagementContext);
  const manage=management&&editable;
  const displayed=selected?selectedName||translate("Сохранённый"):translate("Базовый");
  const choose=(id:string|null)=>{select(id);setOpen(false);};
  return <div className={'screen-variant-bar'+(management?'':' compact-variant')}>
    <Popover.Root open={open} onOpenChange={setOpen}>
      <Popover.Trigger id="screen-variants-trigger" type="button" aria-label={translate("Вариант экрана: ")+displayed+(breakpoint?' · '+breakpoint.name:'')} data-variant-active={!!selected||!!breakpoint}>
        {management?translate("Вариант: "):''}{displayed}{breakpoint?' · '+breakpoint.name:''} <ChevronDown size={management?14:11} aria-hidden="true"/>
      </Popover.Trigger>
      <Popover.Portal>
        <Popover.Positioner align={management?'start':'end'} side={management?'bottom':'top'} sideOffset={6} className="screen-variants-positioner">
          <Popover.Popup className="screen-variants-popup" aria-labelledby="screen-variants-title">
    <h2 id="screen-variants-title">{translate("Варианты экрана")}</h2>
    <StatusMessage id="screen-variants-status">{state.status}</StatusMessage><InlineError id="screen-variants-error">{state.error}</InlineError>
    <Button id="screen-variants-retry" hidden={!state.retry} onClick={retry}>{translate("Повторить загрузку вариантов")}</Button>
    <ul id="screen-variants-list" aria-label={translate("Варианты экрана")}>
      {state.hasBase&&<li><Button data-variant-id="" aria-pressed={selected===null} onClick={()=>choose(null)}>{translate("Базовое состояние (Base)")}</Button></li>}
      {state.items.filter(item=>!item.widthRange).map(item=><li key={item.id}><Button data-variant-id={item.id} aria-pressed={selected===item.id} onClick={()=>choose(item.id)}>{item.name}</Button></li>)}
    </ul>
    <Pagination prefix="screen-variants" label={translate("Навигация по вариантам экрана")} previousLabel={translate("Предыдущие варианты")} nextLabel={translate("Следующие варианты")} offset={enabled?state.offset:0} total={enabled?state.total:0} pageSize={pageSize} previous={()=>move(-1)} next={()=>move(1)}/>
    <form id="screen-variant-create" hidden={!manage} key={state.formKey} onSubmit={e=>{e.preventDefault();const field=e.currentTarget.elements.namedItem('name');if(field instanceof HTMLInputElement)create(field.value);}}>
      <label htmlFor="screen-variant-name">{translate("Имя нового варианта")}</label><TextInput id="screen-variant-name" name="name" maxLength={256} required readOnly={!!op}/><Button type="submit" disabled={!!op}>{translate("Создать пустой вариант")}</Button>
    </form>
    {management&&<>
      <h2>{translate("Диапазоны ширины")}</h2>
      <ul className="screen-breakpoints-list" aria-label={translate("Диапазоны ширины")}>
        <li><Button data-breakpoint-id="" aria-pressed={!breakpoint} onClick={()=>selectBreakpoint(null)}>{translate("Без диапазона (Base)")}</Button></li>
        {state.items.filter(item=>item.widthRange).map(item=><li key={item.id}><Button data-breakpoint-id={item.id} aria-pressed={breakpoint?.id===item.id} onClick={()=>selectBreakpoint(item)}>{item.name} · {widthLabel(item.widthRange!)}</Button></li>)}
      </ul>
      {state.hasBase&&<label>{translate("Тестовая ширина")} <TextInput key={(breakpoint?.id??"base")+':'+designWidth} type="number" step="any" min={0.000001} max={10000} defaultValue={designWidth??undefined}
        onBlur={e=>{const width=e.currentTarget.valueAsNumber;if(e.currentTarget.value==='')setDesignWidth(null);else if(Number.isFinite(width)&&width>0&&width<=10000)setDesignWidth(width);}} /></label>}
      {breakpoint&&manage&&<form className="screen-breakpoint-create" key={breakpoint.id+':'+breakpoint.name+':'+widthLabel(breakpoint.widthRange!)} onSubmit={e=>{e.preventDefault();const f=e.currentTarget,field=f.elements.namedItem('name');if(field instanceof HTMLInputElement)editBreakpoint(field.value,parseRange(f));}}>
        <label>{translate("Имя диапазона")} <TextInput name="name" required maxLength={256} defaultValue={breakpoint.name} disabled={!!op}/></label>
        <div className="screen-breakpoint-bounds"><label>{translate("От (включая)")} <TextInput name="minWidth" type="number" min={0} step="any" defaultValue={breakpoint.widthRange?.minWidth??undefined} disabled={!!op}/></label>
        <label>{translate("До (исключая)")} <TextInput name="maxWidth" type="number" min={0} step="any" defaultValue={breakpoint.widthRange?.maxWidth??undefined} disabled={!!op}/></label></div>
        <Button type="submit" disabled={!!op}>{translate("Сохранить диапазон")}</Button>
        <Button type="button" disabled={!!op} onClick={()=>{if(confirmDelete===breakpoint.id){editBreakpoint(null,null);setConfirmDelete(null);}else setConfirmDelete(breakpoint.id);}}>
          {confirmDelete===breakpoint.id?translate("Удалить диапазон и его переопределения"):translate("Удалить диапазон")}</Button>
      </form>}
      <form className="screen-breakpoint-create" hidden={!manage} key={'range-'+state.formKey} onSubmit={e=>{e.preventDefault();const f=e.currentTarget;const field=f.elements.namedItem('name');if(field instanceof HTMLInputElement)create(field.value,parseRange(f));}}>
        <label>{translate("Имя диапазона")} <TextInput name="name" required maxLength={256} disabled={!!op}/></label>
        <div className="screen-breakpoint-bounds"><label>{translate("От (включая)")} <TextInput name="minWidth" type="number" min={0} step="any" disabled={!!op}/></label>
        <label>{translate("До (исключая)")} <TextInput name="maxWidth" type="number" min={0} step="any" disabled={!!op}/></label></div>
        <Button type="submit" disabled={!!op}>{translate("Создать диапазон")}</Button>
      </form>
    </>}
    <Button id="screen-variant-command-retry" hidden={!manage||!(op?.state==='uncertain'||op?.state==='sync')} onClick={retryCommand}>{translate("Повторить создание варианта")}</Button>
          </Popover.Popup>
        </Popover.Positioner>
      </Popover.Portal>
    </Popover.Root>
  </div>;
}
export function createScreenVariantsModel(){return createViewModel(View);}
export function createScreenVariants({model,request,refreshPages,onSelectionChanged,onStructureAvailabilityChanged,pageSize,workspace}:Options){
  const operations=new Map<string,Operation>();
  let readController:AbortController|null=null,selectionEpoch=0;
  let checkedRevision:number|null=null,structureSafe=false;
  let selectedName='';
  let breakpoint:Variant|null=null, designWidth:number|null=null;
  let state=initial(),generation=0,screenId:string|null=null,selected:string|null=null,commandError:{key:string;message:string}|null=null;
  const key=(doc:string|null,screen:string|null)=>doc+'/'+screen;
  const currentKey=()=>key(workspace.documentId,workspace.selectedScreen);
  const canEdit=()=>!!workspace.selectedScreen&&['Owner','Editor'].includes(workspace.documentRole??'');
  function render(patch:Partial<State>={}){
    state={...state,...patch};
    const op=operations.get(currentKey()),error=op?.state==='uncertain'?translate("Результат создания неизвестен. Повторите ту же команду."):op?.state==='sync'?translate("Создание подтверждено. Повторите обновление."):commandError?.key===currentKey()?commandError.message:state.error;
    if(selected)selectedName=state.items.find(item=>item.id===selected)?.name??selectedName;
    model.publish({state:{...state,error},selected,selectedName,breakpoint,designWidth,editable:canEdit(),enabled:!!workspace.selectedScreen,op,pageSize,
      select:selectVariant,selectBreakpoint,setDesignWidth,create:(name,range)=>void create(name,range),editBreakpoint:(name,range)=>void changeBreakpoint(name,range),retry:()=>void load(),retryCommand:()=>{const doc=workspace.documentId,screen=workspace.selectedScreen;if(doc&&screen&&(op?.state==='uncertain'||op?.state==='sync'))void send(doc,screen,op);},
      move:delta=>{state.offset=Math.max(0,state.offset+delta*pageSize);void load();}});
  }
  function selectVariant(id:string|null,name=''){if(id===selected)return;selectionEpoch++;selected=id;selectedName=name;render();onSelectionChanged?.();}
  function selectBreakpoint(item:Variant|null){if(item?.id===breakpoint?.id)return;selectionEpoch++;breakpoint=item;designWidth=item?.widthRange?sampleWidth(item.widthRange):null;render();onSelectionChanged?.();}
  function setDesignWidth(width:number|null){if(designWidth===width)return;selectionEpoch++;designWidth=width;render();onSelectionChanged?.();}
  function reset(){breakpoint=null;designWidth=null;checkedRevision=null;structureSafe=false;readController?.abort();readController=null;generation++;selectionEpoch++;screenId=null;commandError=null;state={...initial(),formKey:state.formKey+1};if(selected!==null)selectVariant(null);else render();}
  async function load():Promise<void>{
    readController?.abort();const controller=new AbortController();readController=controller;
    const screen=workspace.selectedScreen,doc=workspace.documentId,revision=workspace.revision,catalogRevision=workspace.catalogRevision,current=++generation;
    if(screenId!==screen){state.offset=state.total=0;screenId=screen;commandError=null;breakpoint=null;designWidth=null;selectVariant(null);}
    checkedRevision=null;structureSafe=false;
    render({items:[],hasBase:false,error:'',retry:false});
    onStructureAvailabilityChanged?.();
    if(!screen||!doc||revision===null||!Number.isSafeInteger(revision)){render({status:translate("Выберите экран.")});return;}
    const valid=()=>!controller.signal.aborted&&current===generation&&doc===workspace.documentId&&screen===workspace.selectedScreen&&catalogRevision===workspace.catalogRevision;
    render({status:translate("Загрузка вариантов…")});
    try{
      const response=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(doc)+'/screens/'+encodeURIComponent(screen)+'/variants?revision='+revision+'&offset='+state.offset+'&limit='+pageSize,{},controller.signal,valid));
      if(!valid())return;
      if(response.revision!==revision||text(response.screenId).toLowerCase()!==screen.toLowerCase()||text(response.documentId).toLowerCase()!==doc.toLowerCase())throw new TypeError(translate("Некорректный ответ"));
      const result=page(response,decodeVariant);
      if(state.offset&&!result.items.length){state.offset=Math.max(0,state.offset-pageSize);return load();}
      if(breakpoint){
        const updated=result.items.find(item=>item.id===breakpoint!.id);
        if(updated?.widthRange)breakpoint=updated;
        else if(state.offset===0&&result.items.length===result.total){breakpoint=null;designWidth=null;onSelectionChanged?.();}
      }
      checkedRevision=revision;
      structureSafe=result.total===0||(state.offset===0&&result.items.length===result.total&&result.items.every(item=>item.empty));
      render({items:result.items,total:result.total,hasBase:true,status:translate("Сохранённых вариантов: ")+result.total+translate(" · ревизия ")+revision});
      onStructureAvailabilityChanged?.();
    }catch(error){if(valid()&&!aborted(error))render({status:'',error:errorMessage(error),retry:true});}
  }
  async function selectFromSearch(id:string,signal:AbortSignal,isCurrent:()=>boolean){
    const doc=workspace.documentId,screen=workspace.selectedScreen,revision=workspace.revision;
    if(!doc||!screen||revision===null||!isCurrent())return;
    // Resolve the exact variant, including breakpoints and entries off the current catalog page.
    if(screenId!==screen)void load();
    const epoch=selectionEpoch;
    const valid=()=>!signal.aborted&&isCurrent()&&doc===workspace.documentId&&screen===workspace.selectedScreen&&revision===workspace.revision&&epoch===selectionEpoch;
    const response=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(doc)+'/screens/'+encodeURIComponent(screen)+'/variants?variantId='+encodeURIComponent(id)+'&revision='+revision,{},signal,valid));
    if(!valid())return;
    const item=page(response,decodeVariant).items[0];
    if(response.revision!==revision||text(response.documentId).toLowerCase()!==doc.toLowerCase()||text(response.screenId).toLowerCase()!==screen.toLowerCase()||item?.id.toLowerCase()!==id.toLowerCase())throw new TypeError(translate("Некорректный ответ"));
    selectionEpoch++;
    selected=item.widthRange?null:item.id;selectedName=item.widthRange?'':item.name;
    breakpoint=item.widthRange?item:null;designWidth=item.widthRange?sampleWidth(item.widthRange):null;
    render();onSelectionChanged?.();
  }
  async function send(doc:string,screen:string,op:Operation){
    const k=key(doc,screen),token=workspace.token,epoch=workspace.navigationEpoch;
    if(op.state==='pending'||!canEdit()||operations.get(k)!==op)return;
    const active=()=>doc===workspace.documentId&&workspace.token===token&&epoch===workspace.navigationEpoch&&workspace.isEditorVisible()&&canEdit()&&operations.get(k)===op;
    const visible=()=>active()&&screen===workspace.selectedScreen;
    op.state='pending';if(visible()){commandError=null;render({error:''});}
    try{
      const result=await op.mutation.execute({request,isCurrent:active,synchronize:async confirmation=>{
        if(visible()){render({formKey:state.formKey+1});if(selectionEpoch===op.selectionEpoch){
          if(op.kind==='delete')selectBreakpoint(null);
          else if(op.body.widthRange){
            const item={id:op.body.variantId,name:op.body.name??'',empty:true,widthRange:op.body.widthRange as WidthRange};
            if(op.kind==='edit'&&breakpoint?.id===item.id){breakpoint=item;designWidth=sampleWidth(item.widthRange);render();onSelectionChanged?.();}
            else selectBreakpoint(item);
          }else selectVariant(op.body.variantId,op.body.name??'');
        }}
        await refreshPages(confirmation.revision);
        return active()&&(workspace.revision??-1)>=confirmation.revision;
      }});
      if(operations.get(k)!==op)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced')operations.delete(k);
      else if(result.kind==='confirmed')op.state='sync';
      else if(result.kind==='uncertain')op.state='uncertain';
      else if(result.kind==='conflict'||result.kind==='rejected'){
        const show=visible();operations.delete(k);
        if(show){commandError={key:k,message:errorMessage(result.error)};render({error:commandError.message});}
      }
    }finally{if(doc===workspace.documentId&&screen===workspace.selectedScreen&&workspace.token===token&&epoch===workspace.navigationEpoch)render();}
  }
  async function create(name:string,range?:WidthRange){
    const doc=workspace.documentId,screen=workspace.selectedScreen,k=currentKey();
    if(!doc||!screen||!canEdit()||operations.has(k))return;
    const body:VariantCommand={commandId:crypto.randomUUID(),screenId:screen,variantId:crypto.randomUUID(),name,...(range?{widthRange:range}:{})};
    const op:Operation={body,kind:'create',mutation:prepareDocumentCommand(doc,'add-screen-variant',body),selectionEpoch,state:'ready'};
    operations.set(k,op);await send(doc,screen,op);
  }
  async function changeBreakpoint(name:string|null,range:WidthRange|null){
    const doc=workspace.documentId,screen=workspace.selectedScreen,k=currentKey(),revision=workspace.revision;
    if(!doc||!screen||!breakpoint||revision===null||!canEdit()||operations.has(k))return;
    const body:EditCommand={commandId:crypto.randomUUID(),screenId:screen,variantId:breakpoint.id,name,widthRange:range,expectedRevision:revision};
    const op:Operation={body,kind:range?'edit':'delete',mutation:prepareDocumentCommand(doc,'edit-screen-breakpoint',body),selectionEpoch,state:'ready'};
    operations.set(k,op);await send(doc,screen,op);
  }
  render();return{reset,load,selectFromSearch,clearCommands:()=>operations.clear(),discardDocument(doc:string){for(const id of operations.keys())if(id.startsWith(doc+'/'))operations.delete(id);},get selectedVariantId(){return breakpoint?.id??selected;},get selectedManualVariantId(){return selected;},get selectedBreakpointId(){return breakpoint?.id??null;},get designWidth(){return designWidth;},get canChangeStructure(){return state.hasBase&&screenId===workspace.selectedScreen&&checkedRevision===workspace.revision&&structureSafe;}};
}
