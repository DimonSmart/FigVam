import { useEffect,useRef,useState,useSyncExternalStore,type ComponentType } from 'react';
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
interface AssetViewProps extends Feedback {disabled:boolean;uploading:boolean;fileReset:number;choose(file:File|null):void;submit(source?:{mode:'URL'|'SVG source';value:string}):void;cancel():void;dismiss():void;dismissHidden:boolean}
interface PaletteViewProps extends Feedback {hidden:boolean;formHidden:boolean;blocked:boolean;addDisabled:boolean;kind:string;kinds:string[];parent:string;parents:{value:string;text:string}[];optionalHidden:boolean;optionalOpen:boolean;loadRetryHidden:boolean;Required:ComponentType;Optional:ComponentType;changeKind(kind:string):void;changeParent(parent:string):void;toggleOptional(open:boolean):void;submit():void;loadRetry():void}
interface InspectorViewProps extends Feedback {repeaterInspector?:RepeaterInspectorProps;tabInspector?:TabInspectorProps;controlTemplateInspector?:ControlTemplateInspectorProps;componentSource?:ComponentInspectorProps;hidden:boolean;formHidden:boolean;blocked:boolean;resetHidden:boolean;loadRetryHidden:boolean;Fields:ComponentType;submit():void;reset():void;loadRetry():void}
function AssetView(p:AssetViewProps){
  const [mode,setMode]=useState<'File'|'URL'|'SVG source'>('File');
  const [url,setUrl]=useState(''),[svg,setSvg]=useState('');
  useEffect(()=>{setUrl('');setSvg('');},[p.fileReset]);
  return <>
    <form id="asset-upload-form" onSubmit={event=>{event.preventDefault();p.submit(mode==='File'?undefined:{mode,value:mode==='URL'?url.trim():svg});}}>
      <div role="group" aria-label="Import image source">
        {(['File','URL','SVG source'] as const).map(value=><Button key={value} type="button" disabled={p.disabled} aria-pressed={mode===value}
          onClick={()=>{if(mode!==value){setMode(value);p.choose(null);}}}>{value}</Button>)}
      </div>
      {mode==='File'?<label>
        {"Изображение PNG / APNG / JPEG / GIF / WebP / SVG "}
        <input key={p.fileReset} id="asset-upload-file" disabled={p.disabled} onChange={event=>p.choose(event.currentTarget.files?.[0]??null)} type="file" accept="image/png,image/apng,image/jpeg,image/gif,image/webp,image/svg+xml,.apng" required/>
      </label>:mode==='URL'?<label>Image URL
        <input type="url" required maxLength={8192} disabled={p.disabled} value={url} placeholder="https://example.com/logo.svg" onChange={event=>setUrl(event.currentTarget.value)}/>
      </label>:<label>SVG source
        <textarea required disabled={p.disabled} value={svg} rows={5} onChange={event=>setSvg(event.currentTarget.value)}/>
      </label>}
      <Button id="asset-upload" type="submit" disabled={p.disabled}>{"Загрузить изображение"}</Button>
      {p.uploading&&<Button type="button" onClick={p.cancel}>{"Отменить"}</Button>}
    </form>
    <p>{mode==='URL'?"Изображение будет загружено и сохранено в документе.":"PNG, APNG, JPEG, GIF, WebP или SVG; анимация сохраняется."} До 5 МиБ.</p>
    <p id="asset-upload-status" role="status">{p.status}</p>
    <p id="asset-upload-error" role="alert">{p.error}</p>
    <Button id="asset-upload-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{"Повторить загрузку изображения"}</Button>
    <Button type="button" hidden={p.dismissHidden} onClick={p.dismiss}>{"Закрыть сообщение и начать новый импорт"}</Button>
  </>;
}
function PaletteView(p:PaletteViewProps){return (              <section id="visual-palette" aria-labelledby="visual-palette-title" hidden={p.hidden}>
                <h2 id="visual-palette-title">{"Добавить элемент"}</h2>
                <form id="visual-palette-form" noValidate hidden={p.formHidden} onSubmit={event=>{event.preventDefault();p.submit();}}>
                  <label>
                    {"Вид элемента "}
                    <select id="visual-kind" disabled={p.blocked} value={p.kind} onChange={event=>p.changeKind(event.currentTarget.value)}>{p.kinds.map(kind=><option key={kind}>{kind}</option>)}</select>
                  </label>
                  <label>
                    {"Куда добавить "}
                    <select id="visual-parent" disabled={p.blocked} value={p.parent} onChange={event=>p.changeParent(event.currentTarget.value)}>{p.parents.map(parent=><option key={parent.value} value={parent.value}>{parent.text}</option>)}</select>
                  </label>
                  <div id="visual-required-properties"><p.Required/></div>
                  <details id="visual-optional-details" hidden={p.optionalHidden} open={p.optionalOpen} onToggle={event=>p.toggleOptional(event.currentTarget.open)}>
                    <summary>{"Токены и оформление"}</summary>
                    <div id="visual-optional-properties"><p.Optional/></div>
                  </details>
                  <Button id="visual-add" type="submit" disabled={p.addDisabled}>{"Добавить элемент"}</Button>
                </form>
                <p id="visual-palette-status" role="status">{p.status}</p>
                <p id="visual-palette-error" role="alert">{p.error}</p>
                <Button id="visual-palette-retry" type="button" hidden={p.loadRetryHidden} onClick={p.loadRetry}>{"Повторить загрузку палитры"}</Button>
                <Button id="visual-add-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{"Повторить добавление"}</Button>
              </section>);}
function InspectorView(p:InspectorViewProps){return (              <section id="visual-inspector" aria-labelledby="visual-inspector-title" hidden={p.hidden}>
                <h3 id="visual-inspector-title">{"Свойства элемента"}</h3>
                <form id="visual-properties-form" noValidate hidden={p.formHidden} onSubmit={event=>{event.preventDefault();p.submit();}}>
                  <div id="visual-properties"><p.Fields/></div>
                  {p.repeaterInspector&&<RepeaterInspector {...p.repeaterInspector} key={p.repeaterInspector.node.id+':'+p.repeaterInspector.revision}/>}
                  {p.tabInspector&&<TabInspector {...p.tabInspector} key={p.tabInspector.nodeId}/>}
                  {p.controlTemplateInspector&&<ControlTemplateInspector {...p.controlTemplateInspector} key={p.controlTemplateInspector.nodeId}/>}
                  {p.componentSource&&<ComponentInspector {...p.componentSource} key={p.componentSource.authoringRoot??p.componentSource.node.id}/>}
                  <Button id="visual-properties-reset" type="button" hidden={p.resetHidden} disabled={p.blocked} onClick={p.reset}>{"Сбросить изменения свойств"}</Button>
                </form>
                <p id="visual-inspector-status" role="status">{p.status}</p>
                <p id="visual-inspector-error" role="alert">{p.error}</p>
                <Button id="visual-save-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{"Повторить сохранение свойств"}</Button>
                <Button id="visual-data-retry" type="button" hidden={p.loadRetryHidden} onClick={p.loadRetry}>{"Повторить загрузку свойств"}</Button>
              </section>);}
function CanvasFeedback(p:Feedback){return <>          <p id="canvas-edit-status" role="status">{p.status}</p>
          <p id="canvas-edit-error" role="alert">{p.error}</p>
          <Button id="canvas-edit-retry" type="button" hidden={p.retryHidden} onClick={p.retry}>{"Повторить неподтверждённую команду"}</Button>
</>;}
const actionLabels:Record<VisualAction,string>={left:'По левому краю',right:'По правому краю',top:'По верхнему краю',bottom:'По нижнему краю',centerX:'По центру горизонтали',centerY:'По центру вертикали',distributeX:'Распределить горизонтально',distributeY:'Распределить вертикально',group:'Сгруппировать',ungroup:'Разгруппировать',copy:'Копировать оформление',paste:'Вставить оформление','duplicate-group':'Дублировать группу','convert-group':'Преобразовать старую группу','copy-group':'Копировать группу','paste-group':'Вставить группу'};
const alignmentActions:readonly {action:VisualAction;icon:LucideIcon}[]=[
  {action:'left',icon:AlignHorizontalJustifyStart},{action:'centerX',icon:AlignHorizontalJustifyCenter},{action:'right',icon:AlignHorizontalJustifyEnd},
  {action:'top',icon:AlignVerticalJustifyStart},{action:'centerY',icon:AlignVerticalJustifyCenter},{action:'bottom',icon:AlignVerticalJustifyEnd},
  {action:'distributeX',icon:AlignHorizontalSpaceBetween},{action:'distributeY',icon:AlignVerticalSpaceBetween}
];
const contextActions:readonly VisualAction[]=['group','ungroup','duplicate-group','copy-group','paste-group','copy','paste','convert-group'];
const actionShortcuts:Partial<Record<VisualAction,string>>={group:'Ctrl+G',ungroup:'Ctrl+Shift+G','duplicate-group':'Ctrl+D','copy-group':'Ctrl+C','paste-group':'Ctrl+V'};
interface VisualActionsProps {
  visible:boolean;available:readonly VisualAction[];selectedIds:readonly string[];canDelete:boolean;canCreateComponent?:boolean;createComponent?():void;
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
    return <section className="visual-actions" aria-label="Визуальное редактирование">
      <div className="alignment-toolbar" role="group" aria-label="Выравнивание и распределение">
        {alignmentActions.map(({action,icon})=><IconButton key={action} icon={icon} label={actionLabels[action]} disabled={!p.available.includes(action)} onClick={()=>p.run(action)}/>)}
      </div>
      <IconButton className="selection-actions-trigger" icon={Ellipsis} label="Действия с выделением" aria-haspopup="menu" aria-expanded={Boolean(menu)}
        disabled={!hasMenu(p)} onClick={event=>{if(menu){close();return;}const rect=event.currentTarget.getBoundingClientRect();place(rect.right-232,rect.bottom+4,event.currentTarget);}}/>
    </section>;
  }
  function Menu(){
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
        if(!p?.visible||event.defaultPrevented||event.altKey||!(event.ctrlKey||event.metaKey)||(event.target instanceof Element&&event.target.closest('input,textarea,select,[contenteditable=true]')))return;
        const letter=event.key.toLowerCase();
        const action=letter==='g'?(event.shiftKey?'ungroup':'group'):letter==='d'?'duplicate-group':letter==='c'?'copy-group':letter==='v'?'paste-group':null;
        if(action&&p.available.includes(action)){event.preventDefault();p.run(action);}
      };
      const context=(event:MouseEvent)=>{
        if(!p?.visible||!hasMenu(p)||!(event.target instanceof Element))return;
        const surface=event.target.closest<HTMLElement>('#viewport,#layers');
        if(!surface)return;
        // Never offer destructive commands for a different layer than the selection.
        const layer=event.target.closest<HTMLElement>('[role=treeitem][data-id],[data-visual-node]');
        const targetId=layer?.dataset.id??layer?.dataset.visualNode;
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
    return <div ref={menuElement} role="menu" aria-label="Действия с выделением" className="selection-context-menu" style={{left:menu.x,top:menu.y}}>
      {contextActions.filter(action=>p.available.includes(action)).map(action=><Button key={action} role="menuitem" aria-label={actionLabels[action]} onClick={()=>{close(true);p.run(action);}}><span>{actionLabels[action]}</span>{actionShortcuts[action]&&<kbd aria-hidden="true">{actionShortcuts[action]}</kbd>}</Button>)}
      {p.canCreateComponent&&<Button role="menuitem" onClick={()=>{close();p.createComponent?.();}}>Создать компонент из выделения</Button>}
      {selectionId&&<><div className="selection-menu-id" role="group" aria-label="Идентификатор"><span>ID</span><code title={selectionId}>{selectionId}</code></div>
        <Button role="menuitem" onClick={()=>{close(true);void navigator.clipboard?.writeText(selectionId).catch(()=>{});}}>Копировать ID</Button></>}
      {p.canDelete&&<Button role="menuitem" className="selection-menu-danger" onClick={()=>{close(true);p.remove();}}>Удалить</Button>}
    </div>;
  }
  return {Component:Toolbar,MenuComponent:Menu,publish(next:VisualActionsProps){
    const old=view.getSnapshot();
    if(!next.visible||!old||old.selectedIds.length!==next.selectedIds.length||old.selectedIds.some((id,i)=>id!==next.selectedIds[i]))close();
    view.publish(next);
  },clear(){close();view.publish(null);}};
}
export interface CommonField {name:string;field:ValueField;mixed:boolean;apply():void}
function CommonProperty({entry,blocked}:{entry:CommonField;blocked:boolean}){const [open,setOpen]=useState(!entry.mixed);const state=useSyncExternalStore(entry.field.store.subscribe,entry.field.store.getSnapshot);return <div className="node-property"><div>{entry.mixed&&<span className="mixed-value">{entry.field.spec.label}: Mixed</span>}{!open&&<Button disabled={blocked} onClick={()=>setOpen(true)}>Изменить</Button>}</div>{open&&<><FieldValue field={entry.field}/><p role="alert" className="node-property-error">{state.validation.error??''}</p><Button disabled={blocked} onClick={entry.apply}>Применить</Button></>}</div>;}
function CommonProperties(p:{keyValue:string;fields:CommonField[];visible:boolean;blocked:boolean}){return <section id="common-properties" hidden={!p.visible}><h3>Общие свойства</h3>{p.fields.map(entry=><CommonProperty key={p.keyValue+':'+entry.name} entry={entry} blocked={p.blocked}/>)}</section>;}
export function createVisualEditorViews(){return {commonProperties:createViewModel(CommonProperties),visualActions:createSelectionActionsModel(),asset:createViewModel(AssetView),palette:createViewModel(PaletteView),inspectorPanel:createViewModel(InspectorView),canvasFeedback:createViewModel(CanvasFeedback)};}
