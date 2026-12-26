import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { useEffect,useMemo,useRef,useState } from 'react';
import { ApiError } from '../../api/api-client';
import { errorMessage,requiredRecord } from '../../api/decode';
import { createDocumentCommand, prepareDocumentCommand } from '../../api/document-commands';
import { ExpressionEditor, describeExpression, expressionComplete, expressionType, literal, type Expression } from '../interactions/behavior-expression-editor';
import { readInteractionCatalog, type Catalog } from '../interactions/interaction-catalog';
import type { components } from '../../api/schema.generated';
import { Button } from '../../ui/Button';
import { ComponentVisual } from '../components/component-visual';
import { createComponentVisualLoader,type ComponentVisualData } from '../../canvas/component-visual';
import { ComponentSourceEditor,ValueEditor,type ComponentSourceProps } from './component-source-editor';
import type { NodeEdit } from './node-command';

type S=components['schemas'];
type Inspection=S['ComponentInstanceInspection'];
type Edit=Omit<S['ComponentContractEdit'],'definitionId'|'nodeId'>;
export interface ComponentInspectorProps extends ComponentSourceProps {
  openDefinition?(rootId:string):void;
  instanceOnly?:boolean;
  onInstanceState?(key:string,instance:boolean):void;

}
type Load={key:string;data:Inspection|null;error:string};
export function ComponentInspector(p:ComponentInspectorProps){
  const key=JSON.stringify([p.documentId,p.revision,p.node.id]);
  const [load,setLoad]=useState<Load|null>(null),[attempt,retry]=useState(0);
  const {request,documentId,revision,node,onInstanceState}=p;
  const selectionKey=JSON.stringify([documentId,node.id]);
  useEffect(()=>{
    const controller=new AbortController();
    const active=()=>!controller.signal.aborted;
    void request('/api/v1/documents/'+encodeURIComponent(documentId)+'/components/instances/'+encodeURIComponent(node.id)+'?revision='+revision,{},controller.signal,active)
      .then(value=>{
        if(!active())return;
        const obj=requiredRecord(value),instance=requiredRecord(obj.instance),definition=requiredRecord(obj.component);
        if(obj.documentId!==documentId||obj.revision!==revision||instance.nodeId!==node.id||instance.definitionId!==definition.id)
          throw new TypeError(translate("Некорректный ответ инспекции экземпляра."));
        setLoad({key,data:obj as unknown as Inspection,error:''});onInstanceState?.(selectionKey,true);
      }).catch(error=>{
        if(!active())return;
        const ordinary=error instanceof ApiError&&error.code==='NOT_COMPONENT_INSTANCE';
        setLoad({key,data:null,error:ordinary?'':errorMessage(error)});if(ordinary)onInstanceState?.(selectionKey,false);
      });
    return()=>controller.abort();
  },[request,documentId,revision,node.id,key,attempt,onInstanceState,selectionKey]);
  if(p.authoringRoot)return <>
    <ComponentSourceEditor {...p}/>
    {load?.key===key&&load.data&&<InstanceView key={load.data.instance.nodeId} {...p} inspection={load.data}/>}
  </>;
  if(load?.key!==key)return load?.data===null&&!load.error?(p.instanceOnly?null:<ComponentSourceEditor {...p} blocked/>):<small role="status">{translate("Загрузка сведений о компоненте…")}</small>;
  if(load.error)return <div><small role="alert">{load.error}</small><Button type="button" onClick={()=>retry(v=>v+1)}>{translate("Повторить загрузку компонента")}</Button></div>;
  if(!load.data)return p.instanceOnly?null:<ComponentSourceEditor {...p}/>;
  return <InstanceView key={load.data.instance.nodeId} {...p} inspection={load.data}/>;
}
function InstanceView(p:ComponentInspectorProps&{inspection:Inspection}){
  const {component,instance,effectiveParameters}=p.inspection;
  const [error,setError]=useState(''),[addChild,setAddChild]=useState<Record<string,string>>({});
  const [highlight,setHighlight]=useState<string|null>(null),[visual,setVisual]=useState<ComponentVisualData|null>(null);
  const loader=useMemo(()=>createComponentVisualLoader(p.request),[p.request]);
  useEffect(()=>()=>loader.reset(),[loader]);
  const slotIds=highlight?instance.slotContent[highlight]??[]:[];
  const slotName=component.slots.find(s=>s.id===highlight)?.name;
  const slotKey=slotIds.join(':');
  const slotRegions=useMemo(()=>{
    if(!highlight||!visual)return[];
    const anchor=visual.model.boxes.get(instance.nodeId)?.bounds;
    if(!anchor||anchor.width<=0||anchor.height<=0)return[];
    return (visual.slotVisualNodes[highlight]??[]).flatMap(id=>{
      const bounds=visual.model.boxes.get(id)?.bounds;
      if(!bounds||bounds.width<=0||bounds.height<=0)return[];
      const left=Math.max(0,(bounds.x-anchor.x)/anchor.width),top=Math.max(0,(bounds.y-anchor.y)/anchor.height);
      const right=Math.min(1,(bounds.x+bounds.width-anchor.x)/anchor.width),bottom=Math.min(1,(bounds.y+bounds.height-anchor.y)/anchor.height);
      return right>left&&bottom>top?[{left,top,width:right-left,height:bottom-top}]:[];
    });
  },[highlight,visual,instance.nodeId]);
  useEffect(()=>{
    if(!highlight||!slotName)return;
    const ids=slotKey?slotKey.split(':'):[];
    p.decorate?.(ids,ids.map(id=>({id,name:slotName})));
    return()=>p.decorate?.([],[]);
  },[p.decorate,highlight,slotKey,slotName]);
  useEffect(()=>{
    if(!highlight||!slotName){p.decorateInstanceSlot?.(null,null,[]);return;}
    p.decorateInstanceSlot?.(instance.nodeId,slotName,slotRegions);
    return()=>p.decorateInstanceSlot?.(instance.nodeId,null,[]);
  },[p.decorateInstanceSlot,highlight,instance.nodeId,slotName,slotRegions]);
  const [detach,setDetach]=useState<{key:string;compatible:boolean;message:string}|null>(null);
  const detachKey=JSON.stringify([p.documentId,p.revision,instance.nodeId,component.id]);
  const liveDetach=useRef<string|null>(detachKey);
  useEffect(()=>{liveDetach.current=detachKey;return()=>{liveDetach.current=null;};},[detachKey]);
  useEffect(()=>{
    const controller=new AbortController(),active=()=>!controller.signal.aborted;
    const body=JSON.stringify({action:'detach-usages',definitionId:component.id,usageKeys:['instance:'+instance.nodeId]});
    void p.request('/api/v1/documents/'+encodeURIComponent(p.documentId)+'/components/'+encodeURIComponent(component.id)+'/validate-lifecycle?revision='+p.revision,{method:'POST',body},controller.signal,active).then(v=>{
      if(!active())return;const response=requiredRecord(v),diagnostic=response.diagnostic?requiredRecord(response.diagnostic):null;
      setDetach({key:detachKey,compatible:response.compatible===true,message:typeof diagnostic?.message==='string'?diagnostic.message:''});
    }).catch(e=>{if(active())setDetach({key:detachKey,compatible:false,message:errorMessage(e)});});
    return()=>controller.abort();
  },[p.request,p.documentId,p.revision,instance.nodeId,component.id,detachKey]);
  const edit=(change:Edit,extra:NodeEdit[]=[])=>
    p.apply?.([...extra,{action:'edit-component-contract',nodeId:component.id,componentEdit:{...change,definitionId:component.id,nodeId:instance.nodeId}}])===true;
  function save(change:Edit,extra:NodeEdit[]=[]){setError(edit(change,extra)?'':translate("Не удалось начать изменение. Завершите текущую операцию."));}
  const children=[...p.nodes.values()].filter(n=>n.parentId===instance.nodeId);
  const childName=(id:string)=>{const n=p.nodes.get(id);return n?.name||n?.kind||translate("Элемент недоступен");};
  function slotChange(slotId:string,ids:string[]){save({action:'set-instance-slot',targetId:slotId,nodeIds:ids});}
  return <section className="component-instance-inspector component-properties-primary" aria-label={translate("Экземпляр компонента")}>
    <small>{translate("Экземпляр компонента")}</small><h2>{component.name}</h2>
    <div className="component-property-actions">
      <Button className="component-source-link" onClick={()=>p.openDefinition?.(component.rootNodeId)}>{translate("Перейти к исходному компоненту")}</Button>
      {p.openPlayground&&<Button onClick={()=>p.openPlayground?.(component.id,instance.variantId,null,instance.nodeId)}>{translate("Открыть Playground")}</Button>}
    </div>
    {component.variants.length>0&&<label>{translate("Вариант ")}<select aria-label={translate("Вариант экземпляра")} disabled={p.blocked} value={instance.variantId??''} onChange={e=>save({action:'set-instance-variant',variantId:e.target.value||null})}>
      <option value="">{translate("Base")}</option>{component.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}
    </select></label>}
    <fieldset className="component-instance-properties" disabled={p.blocked}>
      <legend>{translate("Параметры компонента")}</legend>
      {!component.parameters.length&&<p>{translate("У компонента нет открытых свойств.")}</p>}
      {component.parameters.map(parameter=>{
        const local=Object.hasOwn(instance.parameterOverrides,parameter.id),effective=effectiveParameters[parameter.id];
        const source=local?translate("Изменено в этом экземпляре"):effective?.source==='variant'?translate("Унаследовано: ")+(component.variants.find(v=>v.id===effective.variantId)?.name??translate("Вариант")):translate("По умолчанию");
        return <div key={parameter.id} className="component-property-row"><ValueEditor compact parameter={parameter} value={effective?.value??parameter.defaultValue} resources={p}
          source={source} bindings={[]} allowExplicitOverride={!local} save={value=>save({action:'set-instance-value',targetId:parameter.id,value})}
          clear={local?()=>save({action:'set-instance-value',targetId:parameter.id,value:null}):undefined}/>
          <details className="component-property-binding"><summary>{translate("Привязка данных")}</summary><ParameterBindingEditor {...p} parameter={parameter}/></details></div>;
      })}
      {!!Object.keys(instance.parameterOverrides).length&&<Button onClick={()=>save({action:'reset-instance-overrides'})}>{translate("Сбросить все переопределения")}</Button>}
    </fieldset>
    <details className="component-instance-extra"><summary>{translate("Дополнительные настройки")}</summary>
      <fieldset disabled={p.blocked}>

      {(component.interactionPoints??[]).length>0&&<fieldset><legend>{translate("Interaction Points")}</legend>{component.interactionPoints!.map(point=><div key={point.id}><strong>{point.name}</strong> · {point.event===0?translate("Click"):translate("Change")}{point.description&&<small> · {point.description}</small>}</div>)}<small>{translate("Назначьте реакцию на вкладке взаимодействий.")}</small></fieldset>}
      <Button onClick={()=>p.findUsages?.(component.id)}>{translate("Найти другие использования")}</Button>
      <ComponentVisual loader={loader} context={{documentId:p.documentId,revision:p.revision,theme:p.theme??'Light'}} id={component.id} instanceId={instance.nodeId} large highlightedIds={highlight?visual?.slotVisualNodes[highlight]:undefined} onData={setVisual}/>
      {component.slots.length>0&&<h4>{translate("Области содержимого")}</h4>}
      {component.slots.map(slot=>{
        const ids=instance.slotContent[slot.id]??[],available=children.filter(n=>!ids.includes(n.id));
        const selected=available.find(n=>n.id===addChild[slot.id])?.id??available[0]?.id??'';
        return <fieldset key={slot.id}><legend>{slot.name}</legend>
          <Button type="button" aria-pressed={highlight===slot.id} onClick={()=>setHighlight(v=>v===slot.id?null:slot.id)}>{translate("Показать область ")}{slot.name}</Button>
          {ids.length===0&&<small>{translate("Нет содержимого")}</small>}
          <ol>{ids.map((id,i)=><li key={id}><Button type="button" onClick={()=>p.selectLayer?.(id)}>{childName(id)}</Button>
            <Button type="button" disabled={i===0} aria-label={translate("Выше: ")+childName(id)} onClick={()=>{const next=[...ids];const before=next[i-1];if(before){next[i-1]=id;next[i]=before;slotChange(slot.id,next);}}}>↑</Button>
            <Button type="button" disabled={i===ids.length-1} aria-label={translate("Ниже: ")+childName(id)} onClick={()=>{const next=[...ids];const after=next[i+1];if(after){next[i+1]=id;next[i]=after;slotChange(slot.id,next);}}}>↓</Button>
            <Button type="button" onClick={()=>slotChange(slot.id,ids.filter(item=>item!==id))}>{translate("Исключить")}</Button></li>)}</ol>
          {available.length>0&&<><label>{translate("Существующий дочерний слой ")}<select value={selected} onChange={e=>setAddChild(v=>({...v,[slot.id]:e.target.value}))}>
            {available.map(n=><option key={n.id} value={n.id}>{n.name||n.kind}</option>)}
          </select></label><Button type="button" disabled={!selected} onClick={()=>slotChange(slot.id,[...ids,selected])}>{translate("Назначить в слот")}</Button></>}
          <Button type="button" disabled={p.node.canContainChildren!==true} onClick={()=>{const id=crypto.randomUUID();save({action:'set-instance-slot',targetId:slot.id,nodeIds:[...ids,id]},[{action:'add',nodeId:id,parentId:instance.nodeId,kind:'Frame',name:slot.name+' content'}]);}}>{translate("Добавить Frame в слот")}</Button>
        </fieldset>;
      })}
      <Button type="button" disabled={detach?.key!==detachKey||!detach.compatible} onClick={async()=>{
        if(!(await requestConfirmation(translate("Отсоединить экземпляр?\nИзменения исходного компонента больше не будут применяться."),{action:translate("Отсоединить")}))||liveDetach.current!==detachKey)return;
        if(!p.submit(createDocumentCommand(p.documentId,'detach-component-instance',{nodeId:instance.nodeId,expectedRevision:p.revision})))
          setError(translate("Не удалось начать отсоединение."));
      }}>{translate("Отсоединить экземпляр")}</Button>
      {detach?.key!==detachKey?<small role="status">{translate("Проверка возможности отсоединения…")}</small>:!detach.compatible&&<small role="status">{detach.message||translate("Отсоединение в этом контексте недоступно.")}</small>}
    </fieldset>
    </details>
    {error&&<p role="alert">{error}</p>}
  </section>;
}

function ParameterBindingEditor(p:ComponentSourceProps&{parameter:S['ComponentParameter']}){
  const key='parameter:'+p.parameter.id;
  const expected=({0:1,1:3,2:0,3:2,5:1} as Record<number,number>)[p.parameter.type];
  const [open,setOpen]=useState(false),[catalog,setCatalog]=useState<Catalog|null>(null);
  const [saved,setSaved]=useState<Expression|null>(null),[draft,setDraft]=useState<Expression|null>(null);
  const [error,setError]=useState('');
  useEffect(()=>{
    if(expected===undefined)return;
    const controller=new AbortController();
    const base='/api/v1/documents/'+encodeURIComponent(p.documentId)+'/behavior/bindings/'+encodeURIComponent(p.node.id)+'?revision='+p.revision;
    void p.request(base,{},controller.signal).then(raw=>{
      if(!controller.signal.aborted){
        const value=(raw as S['BehaviorBindingResponse']).bindings[key]??null;
        setSaved(value);setDraft(null);
      }
    }).catch(e=>{if(!controller.signal.aborted)setError(errorMessage(e));});
    return()=>controller.abort();
  },[p.request,p.documentId,p.node.id,p.revision,key,expected]);
  useEffect(()=>{
    if(!open)return;
    const controller=new AbortController();
    void readInteractionCatalog(p.request,p.documentId,p.revision,controller.signal).then(value=>{
      if(!controller.signal.aborted)setCatalog(value);
    }).catch(e=>{if(!controller.signal.aborted)setError(errorMessage(e));});
    return()=>controller.abort();
  },[open,p.request,p.documentId,p.revision]);
  if(expected===undefined)return null;
  const submit=(remove:boolean)=>{
    const payload={commandId:crypto.randomUUID(),expectedRevision:p.revision,nodeId:p.node.id,property:key};
    const operation=remove?prepareDocumentCommand(p.documentId,'remove-property-binding',payload):
      draft?prepareDocumentCommand(p.documentId,'set-property-binding',{...payload,expression:draft}):null;
    if(operation&&!p.submit(operation))setError(translate("Не удалось начать изменение."));
    else {setOpen(false);setDraft(null);}
  };
  return <div className="behavior-variable-row">
    <small>{saved?translate("Binding: ")+describeExpression(saved,catalog)+translate(" (сохранённое значение — fallback)"):translate("Без динамической привязки")}</small>
    <Button type="button" disabled={p.blocked} onClick={()=>{setOpen(v=>!v);setDraft(saved??(expected===3?{type:'itemValue',parent:false,binding:{path:[],operation:0,expectedType:4}}:literal(expected)));}}>{saved?translate("Изменить Binding"):translate("Binding")}</Button>
    {saved&&<Button type="button" disabled={p.blocked} onClick={()=>submit(true)}>{translate("Удалить Binding")}</Button>}
    {open&&draft&&catalog&&<fieldset disabled={p.blocked}><ExpressionEditor value={draft} onChange={setDraft} expected={expected} catalog={catalog} screenId={catalog.nodes.find(n=>n.id===p.node.id)?.screenId}/>
      <Button type="button" disabled={!expressionComplete(draft)||expressionType(draft,catalog)!==expected} onClick={()=>submit(false)}>{translate("Сохранить Binding")}</Button>
      <Button type="button" onClick={()=>setOpen(false)}>{translate("Отмена")}</Button></fieldset>}
    {error&&<small role="alert">{error}</small>}
  </div>;
}
