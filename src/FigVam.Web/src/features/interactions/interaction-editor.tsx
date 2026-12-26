import { t as translate } from "../../i18n/language";
import { actionLabels, eventLabels, noValue, clone, isActionKind, actionComplete, emptyAction, parameter, type ActionKind, type ActionDraft, type ScenarioDraft } from './interaction-model';
export { actionLabels, eventLabels, type ActionKind, type ActionDraft, type ScenarioDraft } from './interaction-model';
import type { ComponentType } from 'react';
import { flushSync } from 'react-dom';
import { createViewModel } from '../../app/view-model';
import { ChevronDown, Ellipsis } from 'lucide-react';
import { Menu } from '@base-ui/react/menu';
import { Combobox } from '@base-ui/react/combobox';
import { Button } from '../../ui/Button';
import { Checkbox, TextInput } from '../../ui/Inputs';
import type { ApiClient } from '../../api/api-client';
import { requiredRecord, array, text } from '../../api/decode';
import { BehaviorActionEditor, ComputedControlValueEditor } from './behavior-expression-editor';
import { OverlayConfigurationEditor } from './overlay-configuration-editor';
import type { Catalog } from './interaction-catalog';

export interface EditorContext {doc:string|null;screen:string|null;node:string|null;revision:number|null;token:string|null;epoch:number;editable:boolean}
type Point={id:string;name:string;nodeId:string;event:number};
interface Capability {events:number[];interactionPoints:Point[];actions:string[];potentialActions:string[];demoTargetIds:string[];resetTargetIds:string[];navigationScreenId:string|null;demoScreenId:string|null}
export interface Draft extends EditorContext {scenario:ScenarioDraft;creating:boolean;opener:HTMLElement|null;original:string;conflict:boolean;valid:boolean;capabilityCache:Map<string,Capability>;behaviorValidation?:{key:string;error:string}}
interface EditorOptions {model:ReturnType<typeof createInteractionModel>;element(id:string):HTMLElement;request:ApiClient;current():EditorContext;catalog():Catalog|null;sourceName(id:string):string;submit(draft:Draft,scenario:ScenarioDraft):void;pending():boolean;onClose():void;reload():void;canReload():boolean}
interface Choice {id:string;label:string;group?:string}
interface Values {targetId?:string;screenId?:string|null;variantId?:string|null;datasetId?:string|null;demoNodeId?:string;demoValue?:string|null}
function number(value:unknown):number{if(typeof value!=='number'||!Number.isInteger(value))throw new TypeError('Invalid event');return value;}
function capability(value:unknown):Capability{const c=requiredRecord(value);return{events:array(c.events,number),interactionPoints:c.interactionPoints==null?[]:array(c.interactionPoints,value=>{const p=requiredRecord(value);return{id:text(p.id),name:text(p.name),nodeId:text(p.nodeId),event:number(p.event)};}),actions:array(c.actions,text),potentialActions:array(c.potentialActions,text),demoTargetIds:array(c.demoTargetIds,text),resetTargetIds:c.resetTargetIds==null?[]:array(c.resetTargetIds,text),navigationScreenId:c.navigationScreenId==null?null:text(c.navigationScreenId),demoScreenId:c.demoScreenId==null?null:text(c.demoScreenId)};}
function ChoiceOptions({items,value,placeholder=translate("Выберите значение")}:{items:Choice[];value:string|null|undefined;placeholder?:string}){
  const options:Choice[]=[{id:'',label:placeholder},...items];
  if(value&&!options.some(o=>o.id===value))options.push({id:value,label:translate("Недоступное значение")});
  const groups=new Map<string,Choice[]>();
  for(const item of options)if(item.group){const group=groups.get(item.group)??[];group.push(item);groups.set(item.group,group);}
  const rendered=new Set<string>();
  return <>{options.map(item=>{
    if(!item.group)return <option key={item.id} value={item.id}>{item.label}</option>;
    if(rendered.has(item.group))return null;
    rendered.add(item.group);
    return <optgroup key={item.group} label={item.group}>{groups.get(item.group)?.map(option=><option key={option.id} value={option.id}>{option.label}</option>)}</optgroup>;
  })}</>;
}
function pickerLabel(type:ActionKind|''){
  switch(type){case 'navigate':case 'openOverlay':return translate("Целевой экран");case 'showVariant':return translate("Вариант");case 'selectDataset':return translate("Датасет");case 'resetControlValue':case 'setDemoValue':return translate("Целевой элемент");default:return null;}
}
function TargetPicker({label,items,value,onChange}:{label:string;items:Choice[];value:string;onChange(value:string):void}){
  const selected=items.find(item=>item.id===value)??(value?{id:value,label:translate("Недоступное значение")}:null);
  return <Combobox.Root items={items} value={selected} itemToStringLabel={item=>item.label} itemToStringValue={item=>item.id}
    isItemEqualToValue={(a,b)=>a.id===b.id} onValueChange={item=>onChange(item?.id??'')}>
    <Combobox.Trigger type="button" aria-label={label} className="interaction-target-trigger" title={selected?.label}>
      <span>{selected?.label??translate("Выберите значение")}</span><ChevronDown size={13} aria-hidden="true"/>
    </Combobox.Trigger>
    <Combobox.Portal><Combobox.Positioner side="bottom" align="start" sideOffset={4} collisionPadding={8} className="interaction-target-positioner">
      <Combobox.Popup className="interaction-target-popup">
        <Combobox.Input aria-label={translate("Поиск: ")+label} placeholder={translate("Поиск по имени")} autoComplete="off"/>
        <Combobox.Empty>{translate("Ничего не найдено")}</Combobox.Empty>
        <Combobox.List>{(item:Choice)=><Combobox.Item key={item.id} value={item} className="interaction-target-option">{item.label}</Combobox.Item>}</Combobox.List>
      </Combobox.Popup>
    </Combobox.Positioner></Combobox.Portal>
  </Combobox.Root>;
}
interface RowState {types:Choice[];options:Choice[];error:string;informational?:boolean;valueDraft:string}
interface InteractionRowsProps {
  actions:ActionDraft[];rows:RowState[];catalog:Catalog|null;sourceScreenId:string;eventNode?:string;showErrors:boolean;
  replaceAction(index:number,action:ActionDraft):void;
  moveAction(index:number,direction:number):void;removeAction(index:number):void;changeType(index:number,type:string):void;
  setAction<K extends keyof ActionDraft>(index:number,key:K,value:ActionDraft[K]):void;setValue(index:number,value:string):void;
}
function InteractionRows({actions,rows,catalog,sourceScreenId,eventNode,showErrors,replaceAction,moveAction,removeAction,changeType,setAction,setValue}:InteractionRowsProps){
  return <>{actions.map((action,index)=>{
      const row=rows[index];if(!row)return null;
      const label=pickerLabel(action.type);
      const value=parameter(action)??'';
      const move=(direction:number)=>moveAction(index,direction);
      const set=<K extends keyof ActionDraft>(key:K,next:ActionDraft[K])=>setAction(index,key,next);
      const pick=(next:string)=>{
        switch(action.type){
          case 'navigate':case 'openOverlay':set('screenId',next||undefined);break;
          case 'showVariant':set('variantId',next===noValue?null:next||undefined);break;
          case 'selectDataset':set('datasetId',next===noValue?null:next||undefined);break;
          case 'resetControlValue':case 'setDemoValue':set('nodeId',next||undefined);break;
        }
      };
      const secret=catalog?.nodes.find(n=>n.id===action.nodeId)?.properties?.inputType?.value==='Password';
      return <li className="interaction-action" key={index}>
        <div className="interaction-action-tools">
          <span className="interaction-action-number" aria-hidden="true">{index+1}.</span>
          <select aria-label={translate("Тип действия ")+(index+1)} data-action-type={index} value={action.type}
            onChange={event=>changeType(index,event.currentTarget.value)}>
            <ChoiceOptions items={row.types} value={action.type} placeholder={translate("Выберите действие")}/>
          </select>
          <Menu.Root modal={false}>
            <Menu.Trigger className="interaction-action-menu" aria-label={translate("Операции с действием ")+(index+1)}><Ellipsis size={15} aria-hidden="true"/></Menu.Trigger>
            <Menu.Portal><Menu.Positioner align="end" sideOffset={4} className="file-command-positioner"><Menu.Popup className="file-command-menu">
              <Menu.Item disabled={index===0} onClick={()=>move(-1)}>{translate("Поднять действие")}</Menu.Item>
              <Menu.Item disabled={index===actions.length-1} onClick={()=>move(1)}>{translate("Опустить действие")}</Menu.Item>
              <Menu.Item onClick={()=>removeAction(index)}>{translate("Удалить действие")}</Menu.Item>
            </Menu.Popup></Menu.Positioner></Menu.Portal>
          </Menu.Root>
        </div>
        <div>
          {label&&<div className="interaction-target"><span>{label}</span><TargetPicker label={label} items={row.options} value={value} onChange={pick}/></div>}
          {['setVariable','resetVariable','if','collectionAction'].includes(action.type)&&<BehaviorActionEditor action={action} onChange={next=>replaceAction(index,next)} catalog={catalog} sourceScreenId={sourceScreenId} eventNode={eventNode}/>}
          {action.type==='openOverlay'&&<OverlayConfigurationEditor value={action.configuration} onChange={next=>set('configuration',next)} anchors={catalog?.nodes.filter(n=>n.screenId===sourceScreenId)??[]} colorTokens={catalog?.colorTokens??[]} />}
          {action.type==='setDemoValue'&&<>
            <ComputedControlValueEditor action={action} onChange={next=>replaceAction(index,next)} catalog={catalog} eventNode={eventNode}/>
            {!action.expression&&<><label className="ui-checkbox-row"><span>{translate("Значение null")}</span><Checkbox aria-label={translate("Значение null")} checked={action.value===null}
              onChange={event=>set('value',event.currentTarget.checked?null:row.valueDraft)}/></label>
            <label>{translate("Демонстрационное значение")}{secret?
              <TextInput type="password" maxLength={4096} value={row.valueDraft} disabled={action.value===null}
                onChange={event=>{setValue(index,event.currentTarget.value);}}/>:
              <textarea maxLength={4096} rows={2} value={row.valueDraft} disabled={action.value===null}
                onChange={event=>{setValue(index,event.currentTarget.value);}}/>}</label></>}
          </>}
        </div>
        {row.error&&(showErrors||row.informational)&&<p className={row.informational?"interaction-action-note":"interaction-action-error"} role="status">{row.error}</p>}
      </li>;
    })}</>;

}
interface FormProps {visible:boolean;title:string;source:string;conflict:string;canReload:boolean;disabled:boolean;event:string;events:Choice[];Rows:ComponentType;addDisabled:boolean;status:string;recheckHidden:boolean;canSave:boolean;valid:boolean;cancelDisabled:boolean;reload():void;changeEvent(value:string):void;add():void;recheck():void;save():void;cancel():void}
function InteractionForm(p:FormProps){return (                <form id="scenario-edit" aria-labelledby="scenario-edit-title" hidden={!p.visible} data-valid={p.valid} onSubmit={event=>{event.preventDefault();p.save();}}>
                  <h3 id="scenario-edit-title" className="scenario-sr-only" tabIndex={-1}>{p.title}</h3>
                  <p id="scenario-edit-source" className="scenario-sr-only">{p.source}</p>
                  <p id="scenario-edit-conflict" role="alert">{p.conflict}</p>
                  <Button id="scenario-edit-reload" type="button" hidden={!p.conflict} disabled={!p.canReload} onClick={p.reload}>{translate("Загрузить актуальное взаимодействие")}</Button>
                  <fieldset id="scenario-edit-fields" disabled={p.disabled}>
                    <legend className="scenario-sr-only">{translate("Настройка события и действий")}</legend>
                    <label className="interaction-event-field">
                      <span>{translate("Событие")}</span>
                      <select id="scenario-edit-event" aria-label={translate("Событие")} value={p.event} onChange={event=>p.changeEvent(event.currentTarget.value)}><ChoiceOptions items={p.events} value={p.event} placeholder={translate("Выберите событие")}/></select>
                    </label>
                    <span className="interaction-actions-heading">{translate("Действия")}</span>
                    <ol id="scenario-edit-actions" aria-label={translate("Порядок действий")}><p.Rows/></ol>
                    <Button id="scenario-edit-add" type="button" disabled={p.addDisabled} onClick={p.add}>{translate("Добавить действие")}</Button>
                  </fieldset>
                  <p id="scenario-edit-validation" role="status" aria-live="polite">{p.status}</p>
                  <Button id="scenario-edit-recheck" type="button" hidden={p.recheckHidden} onClick={p.recheck}>{translate("Повторить проверку")}</Button>
                  <div className="interaction-form-buttons">
                    <Button id="scenario-edit-cancel" type="button" disabled={p.cancelDisabled} onClick={p.cancel}>{translate("Отмена")}</Button>
                    <Button id="scenario-edit-submit" type="submit" aria-label={translate("Сохранить взаимодействие")} disabled={!p.canSave}>{translate("Сохранить")}</Button>
                  </div>
                </form>);}
export function createInteractionModel(){return {...createViewModel(InteractionRows),form:createViewModel(InteractionForm)};}

export function createInteractionEditor({ model, element, request, current, catalog, sourceName, submit, pending, onClose, reload, canReload }:EditorOptions) {
  let draft:Draft|null=null, rows:RowState[]=[], controller:AbortController|null=null, generation=0, validationTimer:ReturnType<typeof setTimeout>|undefined;
  let status='',recheckHidden=true,events:Choice[]=[],points:Point[]=[],submitAttempted=false;
  const sameContext = (d:Draft) => draft === d && current().doc === d.doc && current().screen === d.screen && current().token === d.token;
  const active = (d:Draft) => sameContext(d) && current().revision === d.revision && current().editable && !d.conflict;
  const dirty = () => !!draft && JSON.stringify(draft.scenario) !== draft.original;
  const canSave = () => !!draft && active(draft) && draft.valid && !pending();
  const contextError = translate("Документ изменился. Загрузите актуальное состояние или откажитесь от черновика.");

  function refreshControls(){
    model.form.publish({visible:!!draft,title:draft?.creating?translate("Новое взаимодействие"):translate("Редактирование взаимодействия"),source:draft?translate("Элемент: ")+sourceName(draft.scenario.nodeId):'',
      conflict:draft?.conflict?contextError:'',canReload:canReload(),disabled:!!draft&&(!active(draft)||pending()),event:draft?.scenario.interactionPointId?'point:'+draft.scenario.interactionPointId:draft?.scenario.event==null?'':String(draft.scenario.event),events,
      Rows:model.Component,addDisabled:!!draft&&draft.scenario.actions.length>=32,status:submitAttempted||!recheckHidden?status:"",recheckHidden,canSave:!!draft&&active(draft)&&!pending(),valid:canSave(),cancelDisabled:pending(),
      reload,changeEvent,add:addAction,recheck:()=>{void validate();},save:attemptSave,cancel:()=>close(true)});
  }

  function close(restoreFocus = false) {
    const old = draft;
    controller?.abort(); clearTimeout(validationTimer); generation++;
    draft = null; rows = [];
    status='';events=[];recheckHidden=true;submitAttempted=false;refreshControls();
    model.clear();
    onClose();
    if (restoreFocus && old) {
      const target = old.creating ? element('scenario-create') : [...element('scenarios-list').querySelectorAll<HTMLElement>(':scope > *')].find(card => card.dataset.scenarioId === old.scenario.id)?.querySelector<HTMLElement>('button.scenario-row-trigger');
      (target ?? element('tab-prototype')).focus();
    }
  }

  function open(scenario:ScenarioDraft, opener:HTMLElement|null, creating = false) {
    const ctx = current();
    if (!ctx.editable || pending()) return;
    if (draft) close();
    const model = clone(scenario);
    if (creating && !model.actions.length) model.actions.push(emptyAction(''));
    draft = { ...ctx, scenario: model, creating, opener, original: JSON.stringify(model), conflict: false, valid: false, capabilityCache: new Map() };
    events=[];points=[];status='';recheckHidden=true;submitAttempted=false;
    renderRows();
    requestAnimationFrame(()=>document.getElementById('scenario-edit-title')?.focus());
    validate();
  }

  function changed(immediate = false) {
    if (!draft) return;
    draft.valid = false; submitAttempted=false; generation++; controller?.abort();renderRows(undefined,false);
    clearTimeout(validationTimer); status=translate("Проверка взаимодействия…");refreshControls();
    if (immediate) validate();
    else validationTimer = setTimeout(validate, 180);
  }

  function renderRows(focusIndex?:number,reset=true) {
    if(!draft)return;
    const actions=draft.scenario.actions;
    if(reset)rows=actions.map(action=>({types:[],options:[],error:'',valueDraft:action.value??''}));
    const props:InteractionRowsProps={
      actions:actions.map(action=>({...action})),rows:rows.map(row=>({...row})),catalog:catalog(),sourceScreenId:draft.scenario.screenId,showErrors:submitAttempted,eventNode:draft.scenario.event===1||draft.scenario.event===4?(points.find(p=>p.id===draft?.scenario.interactionPointId)?.nodeId??draft.scenario.nodeId):undefined,
      replaceAction:(index,action)=>{actions[index]=action;renderRows(undefined,false);changed();},
      moveAction:(index,direction)=>{const destination=index+direction,from=actions[index],dest=actions[destination];if(!dest||!from)return;actions[index]=dest;actions[destination]=from;renderRows(destination);changed(true);},
      removeAction:index=>{actions.splice(index,1);renderRows(Math.min(index,actions.length-1));changed(true);},
      changeType:(index,type)=>{actions[index]=emptyAction(type);renderRows(index);changed(true);},
      setAction:(index,key,value)=>{const action=actions[index];if(action){action[key]=value;renderRows(undefined,false);changed();}},
      setValue:(index,value)=>{const row=rows[index],action=actions[index];if(row&&action){row.valueDraft=value;action.value=value;renderRows(undefined,false);changed();}}
    };
    if(focusIndex!==undefined)flushSync(()=>model.publish(props));else model.publish(props);
    refreshControls();
    if(focusIndex!==undefined)(element('scenario-edit-actions').querySelector<HTMLElement>('[data-action-type="'+focusIndex+'"]')??element('scenario-edit-add')).focus();
  }

  async function capabilities(d:Draft, prefix:ActionDraft[], values:Values={}):Promise<Capability> {
    const { targetId, screenId, variantId, datasetId, demoNodeId, demoValue = null } = values;
    const q = new URLSearchParams({ revision: String(d.revision), nodeId: d.scenario.nodeId });
    for (const [key, value] of Object.entries({ targetId, screenId, variantId, datasetId, demoNodeId })) if (value) q.set(key, value);
    const body = JSON.stringify({ demoValue, sourceScreenId: d.screen, prefix });
    const cacheKey = q.toString() + '\n' + body;
    // Capability answers are immutable for this draft's document revision.
    // Reusing validated prefixes avoids exhausting the request budget while editing long action lists.
    const cached=d.capabilityCache.get(cacheKey);if(cached)return cached;
    if(!controller||!d.doc)throw new Error('No active scenario request');
    const signal=controller.signal;
    const response = requiredRecord(await request('/api/v1/documents/' + encodeURIComponent(d.doc) + '/scenario-capabilities?' + q, {
      method: 'POST', body
    }, signal));
    if (response.documentId !== d.doc || response.nodeId !== d.scenario.nodeId || response.revision !== d.revision ||
        (response.targetId ?? null) !== (targetId ?? null) || (response.screenId ?? null) !== (screenId ?? null) ||
        (response.variantId ?? null) !== (variantId ?? null) || (response.datasetId ?? null) !== (datasetId ?? null) ||
        (response.demoNodeId ?? null) !== (demoNodeId ?? null) || response.demoValue !== demoValue ||
        !Array.isArray(response.events) || !Array.isArray(response.actions) || !Array.isArray(response.potentialActions) ||
        !Array.isArray(response.demoTargetIds) || !Object.hasOwn(response, 'navigationScreenId') || !Object.hasOwn(response, 'demoScreenId'))
      throw new TypeError(translate("Некорректный ответ о возможностях"));
    const decoded=capability(response);
    if (!signal.aborted && active(d)) {
      const oldest=d.capabilityCache.keys().next().value;
      if (d.capabilityCache.size>=256&&oldest!==undefined)d.capabilityCache.delete(oldest);
      d.capabilityCache.set(cacheKey, decoded);
    }
    return decoded;
  }

  function choices(action:ActionDraft, ctx:Capability, objects:Catalog):Choice[] {
    switch (action.type) {
      case 'navigate': case 'openOverlay': return objects.screens.map(s => ({ ...s, group: s.pageName }));
      case 'showVariant': return [{ id: noValue, label: translate("Базовое состояние") }, ...objects.variants.filter(v => !ctx.navigationScreenId || v.screenId === ctx.navigationScreenId)];
      case 'selectDataset': return [{ id: noValue, label: translate("Без датасета") }, ...objects.datasets];
      case 'resetControlValue': return objects.nodes.filter(n => (!ctx.demoScreenId || n.screenId === ctx.demoScreenId) && ctx.resetTargetIds.includes(n.id));
      case 'setDemoValue': return objects.nodes.filter(n => (!ctx.demoScreenId || n.screenId === ctx.demoScreenId) && ctx.demoTargetIds.includes(n.id));
      default: return [];
    }
  }
  function exact(action:ActionDraft, ctx:Capability, objects:Catalog, d:Draft):Values {
    switch (action.type) {
      case 'navigate': case 'openOverlay': return { targetId: action.screenId };
      case 'showVariant': return { screenId: ctx.navigationScreenId ?? objects.variants.find(v => v.id === action.variantId)?.screenId ?? d.screen, variantId: action.variantId };
      case 'selectDataset': return { datasetId: action.datasetId };
      case 'resetControlValue': return { screenId: ctx.demoScreenId ?? objects.nodes.find(n => n.id === action.nodeId)?.screenId, demoNodeId: action.nodeId, demoValue: null };
      case 'setDemoValue': return { screenId: ctx.demoScreenId ?? objects.nodes.find(n => n.id === action.nodeId)?.screenId, demoNodeId: action.nodeId, demoValue: action.value };
      default: return {};
    }
  }

  async function validate() {
    const d = draft, objects = catalog();
    if (!d || !active(d) || !objects) { refreshControls(); return; }
    controller?.abort(); controller = new AbortController();
    const version = ++generation;
    const live = () => active(d) && version === generation;
    d.valid=false;status=translate("Проверка взаимодействия…");recheckHidden=true;refreshControls();
    try {
      let ctx = await capabilities(d, []);
      if (!live()) return;
      if (d.creating && d.scenario.event === null && ctx.events.length) {
        d.scenario.event = ctx.events.includes(0) ? 0 : ctx.events[0]??null;
        if (JSON.parse(d.original).event === null) {
          const initial = JSON.parse(d.original); initial.event = d.scenario.event; d.original = JSON.stringify(initial);
        }
      }
      points=ctx.interactionPoints;
      renderRows(undefined,false);
      events=[...ctx.events.map(v=>({id:String(v),label:eventLabels[v]??translate("Неизвестное событие")})),...points.map(p=>({id:'point:'+p.id,label:p.name+' · '+(eventLabels[p.event]??'')}))];refreshControls();
      const eventValid = d.scenario.event!==null && (d.scenario.interactionPointId?points.some(p=>p.id===d.scenario.interactionPointId&&p.event===d.scenario.event):ctx.events.includes(d.scenario.event));
      let valid=eventValid && d.scenario.actions.length>0;
      let prefixValid = true;
      for (let i = 0; i < d.scenario.actions.length; i++) {
        const action=d.scenario.actions[i],controls=rows[i];if(!action||!controls)throw new Error('Missing action control');
        if (i > 0 && prefixValid) {
          ctx = await capabilities(d, d.scenario.actions.slice(0, i));
          if (!live()) return;
        }
        controls.types=ctx.potentialActions.filter(isActionKind).map(t=>({id:t,label:actionLabels[t]}));
        const options = prefixValid ? choices(action, ctx, objects) : [];
        controls.options=options;
        controls.error='';controls.informational=false;
        renderRows(undefined,false);
        let error = '';
        if (!prefixValid) error = translate("Сначала исправьте предыдущее действие.");
        else if (!ctx.potentialActions.includes(action.type)) error = action.type ? translate("Действие не поддерживается профилем.") : translate("Выберите действие.");
        else if (!actionComplete(action)) error = translate("Заполните параметры действия.");
        else if (action.type==='openOverlay' && action.configuration?.useEventPoint && d.scenario.event!==6) error=translate("Координаты события доступны только для ContextMenu.");
        else if (action.type==='openOverlay' && action.configuration?.backdropTokenId && !objects.colorTokens?.some(t=>t.id===action.configuration?.backdropTokenId)) error=translate("Цветовой токен недоступен.");
        else if (pickerLabel(action.type) && !options.some(o => o.id === parameter(action))) error = translate("Цель недоступна в текущем контексте.");
        else if(['setVariable','resetVariable','if','collectionAction'].includes(action.type)||action.type==='setDemoValue'&&!!action.expression) {
          if(action.variableId&&!objects.variables?.some(v=>v.id===action.variableId))error=translate("Variable unavailable.");
          // The server validates nested expressions and branches at command commit.
        }
        else {
          const checked = await capabilities(d, d.scenario.actions.slice(0, i), exact(action, ctx, objects, d));
          if (!live()) return;
          if (!checked.actions.includes(action.type)) error = translate("Параметры не поддерживаются профилем.");
        }
        if (!error && !ctx.navigationScreenId && action.type === 'showVariant') {controls.error = translate("Экран определяется состоянием Preview.");controls.informational=true;}
        else if (!error && !ctx.demoScreenId && action.type === 'setDemoValue') {controls.error = translate("Активный экран определяется состоянием Preview.");controls.informational=true;}
        else controls.error = error;
        renderRows(undefined,false);
        if (error) { valid = false; prefixValid = false; }
      }
      if (!live()) return;
      let behaviorError='';
      if(valid&&d.scenario.actions.some(a=>['setVariable','resetVariable','if','collectionAction'].includes(a.type)||a.type==='setDemoValue'&&!!a.expression)){
        const key=JSON.stringify(d.scenario);
        if(d.behaviorValidation?.key===key)behaviorError=d.behaviorValidation.error;
        else{
          const checked=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(d.doc!)+'/behavior/validate-scenario?revision='+d.revision,
            {method:'POST',body:key},controller.signal));
          if(!live())return;
          if(Number(checked.revision)!==d.revision||checked.scenarioId!==d.scenario.id||typeof checked.valid!=='boolean'||!Array.isArray(checked.diagnostics))
            throw new TypeError('Invalid scenario validation response');
          if(!checked.valid){
            const errors=array(checked.diagnostics,item=>{const row=requiredRecord(item);return text(row.code)+': '+text(row.message);});
            behaviorError=errors[0]??translate("Invalid behavior scenario.");
          }
          d.behaviorValidation={key,error:behaviorError};
        }
        if(behaviorError)valid=false;
      }
      d.valid = valid && d.scenario.actions.length <= 32;
      status=d.valid?'':behaviorError||(!eventValid?translate("Выберите событие."):d.scenario.actions.length===0?translate("Добавьте хотя бы одно действие."):translate("Исправьте отмеченные действия."));
    } catch (error) {
      if (!live()) return;
      status=translate("Не удалось проверить взаимодействие.");recheckHidden=false;
    } finally { if (live()) refreshControls(); }
  }

  function changeEvent(value:string){if(!draft)return;const point=value.startsWith('point:')?points.find(p=>p.id===value.slice(6)):undefined;draft.scenario.interactionPointId=point?.id??null;draft.scenario.event=point?.event??(value===''?null:Number(value));renderRows(undefined,false);changed(true);}
  function addAction(){if(!draft||draft.scenario.actions.length>=32)return;draft.scenario.actions.push(emptyAction(''));renderRows(draft.scenario.actions.length-1);changed(true);}
  async function attemptSave() {
    const d=draft;
    if(!d||!active(d)||pending())return;
    submitAttempted=true;
    renderRows(undefined,false);
    if(save())return;
    clearTimeout(validationTimer);
    const validation=validate(), version=generation;
    await validation;
    if(draft===d&&generation===version&&submitAttempted)save();
  }
  function save() {
    if (!draft||!canSave()) return false;
    submit(draft, clone(draft.scenario));
    return true;
  }
  function revisionChanged() {
    if (!draft) return;
    if ((current().revision !== draft.revision || current().node !== draft.scenario.nodeId) && !pending()) {
      if (!dirty()) { close(); return; }
      draft.conflict = true; draft.valid = false; controller?.abort(); generation++;
    }
    refreshControls();
  }

  return { open, close, save, dirty, canSave, validate, refreshControls, revisionChanged,
    get draft() { return draft; } };
}
