import { t as translate } from "../../i18n/language";
import { useEffect,useRef,useState,useCallback,useSyncExternalStore,type ComponentType } from 'react';
import { inspectorSections } from '../../ui/inspector-schema';
import { InspectorInstanceContext } from '../../ui/inspector-context';
import { FieldValue } from '../../ui/property-value-editor';
import type { ValueField } from '../../ui/property-value';
import { createViewModel } from '../../app/view-model';
import { createPanelStore } from '../../app/panel-store';
import type { VisualAction } from './visual-tools';
import { RepeaterInspector,type RepeaterInspectorProps } from './repeater-inspector';
import { TabInspector, type TabInspectorProps } from './tab-inspector';
import { ControlTemplateInspector, type ControlTemplateInspectorProps } from './control-template-inspector';
import { ComponentInspector, type ComponentInspectorProps } from './component-instance-inspector';
import { Button } from '../../ui/Button';
import { IconButton } from '../../ui/IconButton';
import {
  AlignHorizontalJustifyStart, AlignHorizontalJustifyCenter, AlignHorizontalJustifyEnd,
  AlignVerticalJustifyStart, AlignVerticalJustifyCenter, AlignVerticalJustifyEnd,
  AlignHorizontalSpaceBetween, AlignVerticalSpaceBetween, Ellipsis, type LucideIcon
} from 'lucide-react';
interface Feedback {status:string;error:string;retryHidden:boolean;retry():void}
interface PaletteViewProps extends Feedback {hidden:boolean;formHidden:boolean;blocked:boolean;addDisabled:boolean;kind:string;kinds:string[];parent:string;parents:{value:string;text:string}[];optionalHidden:boolean;optionalOpen:boolean;loadRetryHidden:boolean;Required:ComponentType;Optional:ComponentType;changeKind(kind:string):void;changeParent(parent:string):void;toggleOptional(open:boolean):void;submit():void;loadRetry():void}
interface InspectorViewProps extends Feedback {selectionKey:string;retrySync:boolean;repeaterInspector?:RepeaterInspectorProps;tabInspector?:TabInspectorProps;controlTemplateInspector?:ControlTemplateInspectorProps;componentSource?:ComponentInspectorProps;hidden:boolean;formHidden:boolean;blocked:boolean;resetHidden:boolean;loadRetryHidden:boolean;Fields:ComponentType;submit():void;reset():void;loadRetry():void}
const commonKinds=['Frame','Text','Button','TextInput','Image','Checkbox'];
function PaletteView(p:PaletteViewProps){
  const [query,setQuery]=useState('');
  useEffect(()=>{if(p.hidden||p.formHidden)setQuery('');},[p.hidden,p.formHidden]);
  const needle=query.trim().toLocaleLowerCase();
  const matches=p.kinds.filter(kind=>kind.toLocaleLowerCase().includes(needle));
  const common=commonKinds.filter(kind=>matches.includes(kind));
  const others=matches.filter(kind=>!commonKinds.includes(kind));
  const current=p.kind&&p.kinds.includes(p.kind)&&!matches.includes(p.kind)?p.kind:null;
  return (              <section id="visual-palette" aria-labelledby="visual-palette-title" hidden={p.hidden}>
                <h2 id="visual-palette-title">{translate("Добавить элемент")}</h2>
                <form id="visual-palette-form" noValidate hidden={p.formHidden} onSubmit={event=>{event.preventDefault();p.submit();}}>
                  <input type="search" aria-label={translate("Поиск по типу элемента")} placeholder={translate("Поиск по типу элемента")}
                    value={query} disabled={p.blocked} onChange={event=>setQuery(event.currentTarget.value)}
                    onKeyDown={event=>{if(event.key==='Enter')event.preventDefault();}}/>
                  <label>
                    {translate("Вид элемента ")}
                    <select id="visual-kind" disabled={p.blocked} value={p.kind} onChange={event=>{p.changeKind(event.currentTarget.value);setQuery('');}}>
                      {current&&<optgroup label={translate("Текущий выбор")}><option>{current}</option></optgroup>}
                      {common.length>0&&<optgroup label={translate("Часто используемые")} >{common.map(kind=><option key={kind}>{kind}</option>)}</optgroup>}
                      {others.length>0&&<optgroup label={translate("Другие элементы")}>{others.map(kind=><option key={kind}>{kind}</option>)}</optgroup>}
                    </select>
                  </label>
                  {needle&&!matches.length&&<small role="status">{translate("Ничего не найдено")}</small>}
                  <label>
                    {translate("Куда добавить ")}
                    <select id="visual-parent" disabled={p.blocked} value={p.parent} onChange={event=>p.changeParent(event.currentTarget.value)}>{p.parents.map(parent=><option key={parent.value} value={parent.value}>{parent.text}</option>)}</select>
                  </label>
                  <div id="visual-required-properties"><p.Required/></div>
                  <details id="visual-optional-details" hidden={p.optionalHidden} open={p.optionalOpen} onToggle={event=>p.toggleOptional(event.currentTarget.open)}>
                    <summary>{translate("Токены и оформление")}</summary>
                    <div id="visual-optional-properties"><p.Optional/></div>
                  </details>
                  <Button id="visual-add" type="submit" disabled={p.addDisabled}>{translate("Добавить элемент")}</Button>
                </form>
                <p id="visual-palette-status" role="status">{p.status}</p>
                <p id="visual-palette-error" role="alert">{p.error}</p>
                <Button id="visual-palette-retry" type="button" hidden={p.loadRetryHidden} onClick={p.loadRetry}>{translate("Повторить загрузку палитры")}</Button>
                <Button id="visual-add-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{translate("Повторить добавление")}</Button>
              </section>);}
function InspectorView(p:InspectorViewProps){
  const [inspection,setInspection]=useState<{key:string;instance:boolean}|null>(null);
  const onInstanceState=useCallback((key:string,instance:boolean)=>setInspection(previous=>previous?.key===key&&previous.instance===instance?previous:{key,instance}),[]);
  const componentKey=p.componentSource?JSON.stringify([p.componentSource.documentId,p.componentSource.node.id]):null;
  const restricted=!!componentKey&&(inspection?.key!==componentKey||inspection.instance);
  return (              <section id="visual-inspector" aria-labelledby="visual-inspector-title" hidden={p.hidden}>
                <h3 id="visual-inspector-title" className="visually-hidden">{translate("Свойства элемента")}</h3>
                {p.componentSource&&<ComponentInspector {...p.componentSource} onInstanceState={onInstanceState} key={'component:'+(p.componentSource.authoringRoot??p.componentSource.node.id)}/>}
                <form id="visual-properties-form" noValidate hidden={p.formHidden} onSubmit={event=>{event.preventDefault();p.submit();}}>
                  <div id="visual-properties"><InspectorInstanceContext.Provider value={restricted}><p.Fields/></InspectorInstanceContext.Provider></div>
                  {!restricted&&p.repeaterInspector&&<RepeaterInspector {...p.repeaterInspector} key={'repeater:'+p.repeaterInspector.snapshotKey+':'+p.repeaterInspector.node.id}/>}
                  {!restricted&&p.tabInspector&&<TabInspector {...p.tabInspector} key={'tabs:'+p.tabInspector.nodeId}/>}
                  {!restricted&&p.controlTemplateInspector&&<ControlTemplateInspector {...p.controlTemplateInspector} key={'control:'+p.controlTemplateInspector.nodeId}/>}
                </form>
                <Button id="visual-properties-reset" type="button" hidden={p.resetHidden} disabled={p.blocked} onClick={p.reset}>{translate("Сбросить изменения свойств")}</Button>
                <p id="visual-inspector-status" role="status">{p.status}</p>
                <p id="visual-inspector-error" role="alert">{p.error}</p>
                <Button id="visual-save-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{p.retrySync?translate("Повторить обновление свойств"):translate("Повторить сохранение свойств")}</Button>
                <Button id="visual-data-retry" type="button" hidden={p.loadRetryHidden} onClick={p.loadRetry}>{translate("Повторить загрузку свойств")}</Button>
              </section>);
}
function CanvasFeedback(p:Feedback){return <>          <p id="canvas-edit-status" role="status">{p.status}</p>
          <p id="canvas-edit-error" role="alert">{p.error}</p>
          <Button id="canvas-edit-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{translate("Повторить неподтверждённую команду")}</Button>
</>;}
const actionLabels:Record<VisualAction,string>={left:translate("По левому краю"),right:translate("По правому краю"),top:translate("По верхнему краю"),bottom:translate("По нижнему краю"),centerX:translate("По центру горизонтали"),centerY:translate("По центру вертикали"),distributeX:translate("Распределить горизонтально"),distributeY:translate("Распределить вертикально"),group:translate("Сгруппировать"),ungroup:translate("Разгруппировать"),copy:translate("Копировать оформление"),paste:translate("Вставить оформление"),'duplicate-nodes':translate("Дублировать элементы"),'convert-group':translate("Преобразовать в группу"),'convert-path':translate("Преобразовать в контур"),'copy-nodes':translate("Копировать элементы"),'paste-nodes':translate("Вставить элементы")};
const alignmentActions:readonly {action:VisualAction;icon:LucideIcon}[]=[
  {action:'left',icon:AlignHorizontalJustifyStart},{action:'centerX',icon:AlignHorizontalJustifyCenter},{action:'right',icon:AlignHorizontalJustifyEnd},
  {action:'top',icon:AlignVerticalJustifyStart},{action:'centerY',icon:AlignVerticalJustifyCenter},{action:'bottom',icon:AlignVerticalJustifyEnd},
  {action:'distributeX',icon:AlignHorizontalSpaceBetween},{action:'distributeY',icon:AlignVerticalSpaceBetween}
];
const contextActions:readonly VisualAction[]=['group','ungroup','duplicate-nodes','copy-nodes','paste-nodes','copy','paste','convert-group','convert-path'];
const actionShortcuts:Partial<Record<VisualAction,string>>={group:'Ctrl+G',ungroup:'Ctrl+Shift+G','duplicate-nodes':'Ctrl+D','copy-nodes':'Ctrl+C','paste-nodes':'Ctrl+V'};
interface VisualActionsProps {
  visible:boolean;available:readonly VisualAction[];selectedIds:readonly string[];canDelete:boolean;canCreateComponent?:boolean;createComponent?():void;
  variantVisibility?:{visible:boolean;toggle():void};
  run(action:VisualAction):void;remove():void;
}
interface SelectionMenuPosition {x:number;y:number;origin:HTMLElement|null}
function createSelectionActionsModel(){
  const view=createPanelStore<VisualActionsProps|null>(null);
  const position=createPanelStore<SelectionMenuPosition|null>(null);
  const useView=()=>useSyncExternalStore(view.subscribe,view.getSnapshot);
  const usePosition=()=>useSyncExternalStore(position.subscribe,position.getSnapshot);
  const hasMenu=(p:VisualActionsProps)=>p.selectedIds.length===1||p.canDelete||p.canCreateComponent||contextActions.some(action=>p.available.includes(action));
  function place(x:number,y:number,origin:HTMLElement|null){
    position.publish({x:Math.max(8,Math.min(x,window.innerWidth-248)),y:Math.max(8,Math.min(y,window.innerHeight-340)),origin});
  }
  function close(restore=false){
    const origin=position.getSnapshot()?.origin;position.publish(null);
    if(restore&&origin?.isConnected)requestAnimationFrame(()=>origin.focus({preventScroll:true}));
  }
  function Toolbar(){
    const p=useView(),menu=usePosition();
    if(!p?.visible)return null;
    return <section className="visual-actions" aria-label={translate("Визуальное редактирование")}>
      <div className="alignment-toolbar" role="group" aria-label={translate("Выравнивание и распределение")}>
        {alignmentActions.map(({action,icon})=><IconButton key={action} icon={icon} label={actionLabels[action]} disabled={!p.available.includes(action)} onClick={()=>p.run(action)}/>)}
      </div>
      <IconButton className="selection-actions-trigger" icon={Ellipsis} label={translate("Действия с выделением")} aria-haspopup="menu" aria-expanded={Boolean(menu)}
        disabled={!hasMenu(p)} onClick={event=>{if(menu){close();return;}const rect=event.currentTarget.getBoundingClientRect();place(rect.right-232,rect.bottom+4,event.currentTarget);}}/>
    </section>;
  }
  function Menu(){
    useEffect(()=>()=>close(),[]);
    const p=useView(),menu=usePosition(),menuElement=useRef<HTMLDivElement|null>(null);
    useEffect(()=>{
      const key=(event:KeyboardEvent)=>{
        if(event.key==='Escape'&&menu){event.preventDefault();close(true);return;}
        if(menu&&['ArrowDown','ArrowUp','Home','End'].includes(event.key)){
          const items=[...menuElement.current?.querySelectorAll<HTMLElement>('[role=menuitem]:not(:disabled)')??[]];
          if(items.length){
            event.preventDefault();
            const current=items.indexOf(document.activeElement as HTMLElement);
            const next=event.key==='Home'?0:event.key==='End'?items.length-1:event.key==='ArrowDown'?(current+1+items.length)%items.length:(current-1+items.length)%items.length;
            items[next]?.focus();
          }
          return;
        }
        if(!(event.target instanceof Element)||!event.target.closest('#viewport,#layers,.visual-actions')||
          event.target.closest('[role=menu],[role=dialog],[role=alertdialog],dialog,[hidden]')||event.isComposing)return;
        if(!p?.visible||event.defaultPrevented||event.altKey||!(event.ctrlKey||event.metaKey)||(event.target instanceof Element&&event.target.closest('input,textarea,select,[contenteditable=true]')))return;
        const letter=event.key.toLowerCase();
        const action=letter==='g'?(event.shiftKey?'ungroup':'group'):letter==='d'?'duplicate-nodes':letter==='c'?'copy-nodes':letter==='v'?'paste-nodes':null;
        if(action&&p.available.includes(action)){event.preventDefault();p.run(action);}
      };
      const context=(event:MouseEvent)=>{
        if(!p?.visible||!hasMenu(p)||!(event.target instanceof Element))return;
        const surface=event.target.closest<HTMLElement>('#viewport,#layers');
        if(!surface)return;
        // Never offer destructive commands for a different layer than the selection.
        const layer=event.target.closest<HTMLElement>('[role=treeitem][data-id],[data-visual-node]');
        const targetId=layer?.dataset.id??layer?.dataset.designComponentOwner??layer?.dataset.visualNode;
        if(targetId&&!p.selectedIds.includes(targetId)){close();return;}
        event.preventDefault();
        place(event.clientX,event.clientY,surface.id==='layers'?layer??surface:surface);
      };
      const pointer=(event:PointerEvent)=>{if(!(event.target instanceof Element)||!event.target.closest('.selection-context-menu,.selection-actions-trigger'))close();};
      document.addEventListener('keydown',key);document.addEventListener('contextmenu',context);document.addEventListener('pointerdown',pointer);
      return ()=>{document.removeEventListener('keydown',key);document.removeEventListener('contextmenu',context);document.removeEventListener('pointerdown',pointer);};
    },[p,menu]);
    useEffect(()=>{if(menu)requestAnimationFrame(()=>menuElement.current?.querySelector<HTMLElement>('[role=menuitem]')?.focus());},[menu]);
    if(!p?.visible||!menu||!hasMenu(p))return null;
    const selectionId=p.selectedIds.length===1?p.selectedIds[0]:undefined;
    return <div ref={menuElement} role="menu" aria-label={translate("Действия с выделением")} className="selection-context-menu" style={{left:menu.x,top:menu.y}}>
      {contextActions.filter(action=>p.available.includes(action)).map(action=><Button key={action} role="menuitem" aria-label={actionLabels[action]} onClick={()=>{close(true);p.run(action);}}><span>{actionLabels[action]}</span>{actionShortcuts[action]&&<kbd aria-hidden="true">{actionShortcuts[action]}</kbd>}</Button>)}
      {p.canCreateComponent&&<Button role="menuitem" onClick={()=>{close();p.createComponent?.();}}>{translate("Создать компонент из выделения")}</Button>}
      {selectionId&&<><div className="selection-menu-id" role="group" aria-label={translate("Идентификатор")}><span>ID</span><code title={selectionId}>{selectionId}</code></div>
        <Button role="menuitem" onClick={()=>{close(true);void navigator.clipboard?.writeText(selectionId).catch(()=>{});}}>{translate("Копировать ID")}</Button></>}
      {p.variantVisibility&&<Button role="menuitem" onClick={()=>{close(true);p.variantVisibility?.toggle();}}>{p.variantVisibility.visible?translate("Скрыть в этом варианте"):translate("Показать в этом варианте")}</Button>}
      {p.canDelete&&<Button role="menuitem" className="selection-menu-danger" onClick={()=>{close(true);p.remove();}}>{translate("Удалить")}</Button>}
    </div>;
  }
  return {Component:Toolbar,MenuComponent:Menu,publish(next:VisualActionsProps){
    const old=view.getSnapshot();
    if(!next.visible||!old||old.selectedIds.length!==next.selectedIds.length||old.selectedIds.some((id,i)=>id!==next.selectedIds[i]))close();
    view.publish(next);
  },clear(){close();view.publish(null);}};
}
export interface CommonField {name:string;field:ValueField;mixed:boolean;finish():void;cancel():void}
function CommonProperty({entry,blocked}:{entry:CommonField;blocked:boolean}){
  const [open,setOpen]=useState(false);
  const state=useSyncExternalStore(entry.field.store.subscribe,entry.field.store.getSnapshot);
  return <div className="node-property" onBlur={event=>{
    if(!event.currentTarget.contains(event.relatedTarget))entry.finish();
  }} onKeyDown={event=>{
    if(event.nativeEvent.isComposing||!(event.target instanceof Element)||event.target.closest('.token-value-popover'))return;
    if(event.key==='Enter'&&event.target.matches('input:not([type=search])')){event.preventDefault();entry.finish();}
    if(event.key==='Escape'){entry.cancel();setOpen(false);}
  }}>
    {entry.mixed&&!open?<div><span className="mixed-value">{entry.field.spec.label}{translate(": Разные")}</span>
      <Button disabled={blocked} onClick={()=>setOpen(true)}>{translate("Изменить")}</Button></div>:
      <><FieldValue field={entry.field}/><p role="alert" className="node-property-error">{state.validation.error??''}</p></>}
  </div>;
}
function CommonProperties(p:{keyValue:string;fields:CommonField[];visible:boolean;blocked:boolean}){return <section id="common-properties" hidden={!p.visible}><h3>{translate("Общие свойства")}</h3>{inspectorSections.map(section=>{
  const names=new Set(section.groups.flatMap(g=>g.fields)),fields=p.fields.filter(entry=>names.has(entry.name));
  return fields.length?<section className="inspector-section" key={section.id} data-inspector-section={section.id}><h4>{section.title}</h4>{fields.map(entry=><CommonProperty key={p.keyValue+':'+entry.name} entry={entry} blocked={p.blocked}/>)}</section>:null;
})}</section>;}
export function createVisualEditorViews(){return {commonProperties:createViewModel(CommonProperties),visualActions:createSelectionActionsModel(),palette:createViewModel(PaletteView),inspectorPanel:createViewModel(InspectorView),canvasFeedback:createViewModel(CanvasFeedback)};}
