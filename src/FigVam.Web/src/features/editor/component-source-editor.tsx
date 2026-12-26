import { t as translate } from "../../i18n/language";
import { ImagePicker } from '../assets/image-picker';
import { BindingDslEditor } from '../interactions/binding-dsl-editor';
import { useEffect,useMemo,useRef,useState } from 'react';
import { Crosshair, Plus } from 'lucide-react';
import { useComponentPropertyPicker } from './component-property-picker';
import type { NodeEdit } from './node-command';
import { ComponentVisual } from '../components/component-visual';
import { createComponentVisualLoader } from '../../canvas/component-visual';
import { Button } from '../../ui/Button';
import { page, requiredRecord, errorMessage } from '../../api/decode';
import { createDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import type { ApiClient } from '../../api/api-client';
import type { components } from '../../api/schema.generated';
import type { CanvasNode, PropertyDefinitions } from '../../canvas/canvas-model';
import { tokenTypes,tokenCategories } from '../../core/tokens/token-model';
import { resolveTokenValue, tokenColorHex, tokenValueText } from '../../core/tokens/token-resolution';
import type { PropertyModel } from '../../ui/property-control-contract';
import { propertyLabel } from '../../ui/property-value';
import { parameterTypes } from '../components/catalog';
type S=components['schemas'];
type Definition=S['ComponentDefinition'];
type Parameter=S['ComponentParameter'];
type Value=S['ComponentValue'];
type GeometryBinding=S['NormalizedGeometryBinding'];
type RangeBinding=S['RangeTextBinding'];
type AddParameter=Omit<S['AddComponentParameterRequest'],'commandId'|'definitionId'|'parameterId'|'name'|'nodeId'|'property'>;
export interface ComponentSourceProps extends PropertyModel {
  openPlayground?(id:string,variant:string|null,templateKind:string|null,sourceInstanceId?:string,sourceTemplate?:import('../../canvas/chrome-contracts').PlaygroundTemplateSource):void;
  findUsages?(definitionId:string,mode?:import('../components/catalog').UsageMode):void;
  decorate?(ids:readonly string[],slots:readonly {id:string;name:string}[]):void;
  decorateInstanceSlot?(nodeId:string|null,name:string|null,regions:readonly {left:number;top:number;width:number;height:number}[]):void;
  authoringRoot?:string|null;authoringVariant?:string|null;selectVariant?(id:string|null,name:string):void;selectLayer?(id:string):void;
  node:CanvasNode;nodes:ReadonlyMap<string,CanvasNode>;kinds?:ReadonlyMap<string,{properties:PropertyDefinitions}>;properties:PropertyDefinitions;
  documentId:string;revision:number;request:ApiClient;blocked:boolean;apply?(operations:NodeEdit[]):boolean;submit(operation:DocumentCommandOperation):boolean;
}
function numericEnum(value:string|number|null|undefined, names:readonly string[]):number|undefined {
  if(typeof value==='number')return value;
  if(typeof value!=='string')return undefined;
  const index=names.indexOf(value);return index>=0?index:undefined;
}
function candidate(p:ComponentSourceProps,key:string,node=p.node,properties=p.properties):AddParameter|null {
  const definition=properties[key],v=node.properties[key]??definition?.defaultValue;
  if(!v||!definition)return null;
  switch(v.type){
    case 'string':return{type:0,defaultValue:{valueType:'text',value:v.value}};
    case 'asset':return{type:1,defaultValue:{valueType:'asset',assetId:v.assetId}};
    case 'boolean':return{type:2,defaultValue:{valueType:'bool',value:v.value}};
    case 'number':return{type:3,defaultValue:{valueType:'number',value:v.value}};
    case 'token':{
      const t=p.tokens.get(v.tokenId),type=numericEnum(t?.type,tokenTypes),category=numericEnum(t?.category,tokenCategories);
      if(type===undefined)return null;
      return{type:4,tokenType:type,tokenCategory:category??null,defaultValue:{valueType:'token',tokenId:v.tokenId}};
    }
    case 'enum':return definition.enumValues?.length?{type:5,enumValues:definition.enumValues,defaultValue:{valueType:'enum',value:v.value}}:null;
    case 'style':{
      const type=definition.styleType;
      return typeof type==='number'?{type:6,styleType:type,defaultValue:{valueType:'style',styleId:v.styleId}}:null;
    }
    default:return null;
  }
}
function raw(v:Value):string{
  if('value' in v)return String(v.value);
  if('assetId' in v)return v.assetId;
  if('tokenId' in v)return v.tokenId;
  if('styleId' in v)return v.styleId;
  return '';
}
function parse(p:Parameter,v:string):Value|null{
  switch(p.type){
    case 0:return{valueType:'text',value:v};
    case 1:return v?{valueType:'asset',assetId:v}:null;
    case 2:return{valueType:'bool',value:v==='true'};
    case 3:return v.trim()&&Number.isFinite(Number(v))?{valueType:'number',value:Number(v)}:null;
    case 4:return v?{valueType:'token',tokenId:v}:null;
    case 5:return p.enumValues?.includes(v)?{valueType:'enum',value:v}:null;
    case 6:return v?{valueType:'style',styleId:v}:null;
    default:return null;
  }
}
export function ValueEditor({parameter,value,save,clear,resources,source,bindings,allowExplicitOverride=false,autoApply=false,compact=false}:{parameter:Parameter;value:Value;save(value:Value):void;clear?:()=>void;resources:PropertyModel;source:string;bindings:readonly string[];allowExplicitOverride?:boolean;autoApply?:boolean;compact?:boolean}){
  const [input,setInput]=useState(raw(value));
  useEffect(()=>setInput(raw(value)),[value]);
  const options=parameter.type===2?[{id:'false',name:'false'},{id:'true',name:'true'}]:
    parameter.type===5?(parameter.enumValues??[]).map(v=>({id:v,name:v})):
    parameter.type===1?[...resources.assets.values()].filter(a=>a.width>0&&a.height>0).map((a,i)=>({id:a.id,name:translate("Изображение {0} · {1} {2} × {3}",i+1,a.contentType?.split('/')[1]?.toUpperCase()??'Image',a.width,a.height)})):
    parameter.type===4?[...resources.tokens.values()].filter(t=>numericEnum(t.type,tokenTypes)===parameter.tokenType&&(numericEnum(t.category,tokenCategories)??null)===(parameter.tokenCategory??null)).map(t=>({id:t.id,name:t.name+' · '+tokenValueText(resolveTokenValue({type:'token',tokenId:t.id},resources.tokens,resources.theme).value)})):
    parameter.type===6?[...resources.styles?.values()??[]].filter(s=>s.type===parameter.styleType).map(s=>({id:s.id,name:s.name})):null;
  const next=parse(parameter,input);
  const token=parameter.type===4?resolveTokenValue({type:'token',tokenId:input},resources.tokens,resources.theme).value:null;
  const missing=options!==null&&!options.some(o=>o.id===input);
  function change(rawValue:string){
    setInput(rawValue);
    if(autoApply){const parsed=parse(parameter,rawValue);if(parsed&&(!options||options.some(o=>o.id===rawValue)))save(parsed);}
  }
  const dirty=input!==raw(value);
  function applyValue(){if(next&&!missing&&(dirty||allowExplicitOverride))save(next);}
  return <div className={'node-property'+(compact?' component-property-value':'')}><label>{parameter.name} <small>{compact?componentPropertyLabel(parameter.type):parameterTypes[parameter.type]} · {source}</small>
    {parameter.type===1?<ImagePicker label={parameter.name} value={input} choices={options?.map(o=>[o.id,o.name])} change={change}/>:parameter.type===2?<input type="checkbox" checked={input==='true'} onChange={e=>change(String(e.target.checked))}/>:options?<select value={input} onChange={e=>change(e.target.value)}>{missing&&<option value={input} disabled>{translate("Значение недоступно")}</option>}{options.map(o=><option key={o.id} value={o.id}>{o.name}</option>)}</select>:
    <input type={parameter.type===3?'number':'text'} value={input} onChange={e=>change(e.target.value)} onKeyDown={e=>{if(compact&&e.key==='Enter'&&!e.nativeEvent.isComposing){e.preventDefault();applyValue();}}}/>}
    </label>
    {token?.type==='color'&&<span className="component-color-sample" style={{background:tokenColorHex(token)}} aria-label={tokenValueText(token)}/>}
    {missing&&<small role="status">{translate("Выберите доступное совместимое значение.")}</small>}
    {!autoApply&&(!compact||dirty)&&<Button type="button" disabled={!next||missing||!dirty&&!allowExplicitOverride} onClick={applyValue}>{translate("Применить")}</Button>}
    {clear&&<Button type="button" onClick={clear}>{translate("Наследовать")}</Button>}
    {compact&&allowExplicitOverride&&!dirty&&<details><summary>{translate("Дополнительно")}</summary><Button disabled={!next||missing} onClick={applyValue}>{translate("Зафиксировать текущее значение")}</Button></details>}
    {(!compact||bindings.length>0)&&<details><summary>{translate("Привязки (")}{bindings.length})</summary>{bindings.length?<ul>{bindings.map((binding,i)=><li key={i}>{binding}</li>)}</ul>:<small>{translate("Нет привязок")}</small>}</details>}
    </div>;
}
type ContractEdit=Omit<S['ComponentContractEdit'],'definitionId'>;
function NameEditor({label,value,save}:{label:string;value:string;save(name:string):void}){
  const [name,setName]=useState(value);
  useEffect(()=>setName(value),[value]);
  return <div className="node-property"><label>{label}<input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>
    <Button type="button" disabled={!name.trim()||name.trim()===value} onClick={()=>save(name.trim())}>{translate("Сохранить имя")}</Button></div>;
}
function InteractionPointEditor({definition,nodeId,nodeKind,save,select}:{definition:Definition;nodeId:string;nodeKind:string;save(edit:ContractEdit):void;select(id:string):void}){
  const [name,setName]=useState(''),[event,setEvent]=useState(0),[description,setDescription]=useState('');
  const points=definition.interactionPoints??[];
  // The server validates exact profile support, definition ownership and conflicting scenarios.
  const allowed=nodeKind==='Button'?[0]:['Checkbox','RadioButton','Switch','TextInput','NumericInput','Slider','ComboBox','Select','TabControl','DatePicker','TimePicker','ColorPicker'].includes(nodeKind)?[1]:[];
  const savePoint=(point:S['ComponentInteractionPoint'],nextName:string)=>save({action:'set-interaction-point',targetId:point.id,nodeId:point.nodeId,name:nextName,description:point.description,interactionEvent:point.event});
  return <fieldset><legend>{translate("Interaction Points")}</legend>
    {points.map(point=><div key={point.id}><strong>{point.name}</strong> · {point.event===0?translate("Click"):translate("Change")}
      <Button type="button" onClick={()=>select(point.nodeId)}>{translate("Исходный контрол")}</Button>
      <NameEditor label={translate("Имя взаимодействия")} value={point.name} save={value=>savePoint(point,value)}/>
      <Button type="button" onClick={()=>save({action:'delete-interaction-point',targetId:point.id})}>{translate("Удалить")}</Button>
    </div>)}
    {allowed.length>0&&<><label>{translate("Имя ")}<input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>
      <label>{translate("Событие ")}<select value={allowed.includes(event)?event:allowed[0]} onChange={e=>setEvent(Number(e.target.value))}>{allowed.map(v=><option key={v} value={v}>{v===0?translate("Click"):translate("Change")}</option>)}</select></label>
      <label>{translate("Описание ")}<input value={description} onChange={e=>setDescription(e.target.value)} maxLength={1024}/></label>
      <Button type="button" disabled={!name.trim()} onClick={()=>{save({action:'set-interaction-point',targetId:crypto.randomUUID(),nodeId,name:name.trim(),description,interactionEvent:allowed.includes(event)?event:allowed[0]});setName('');setDescription('');}}>{translate("Expose interaction")}</Button>
    </>}
  </fieldset>;
}
function DefinitionMetadataEditor({definition,save}:{definition:Definition;save(edit:ContractEdit):void}){
  const [name,setName]=useState(definition.name),[description,setDescription]=useState(definition.description);
  useEffect(()=>{setName(definition.name);setDescription(definition.description)},[definition.name,definition.description]);
  return <fieldset><legend>{translate("Метаданные")}</legend>
    <label>{translate("Название и группа (через /) ")}<input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>
    <label>{translate("Описание ")}<textarea value={description} onChange={e=>setDescription(e.target.value)} maxLength={4096}/></label>
    <Button type="button" disabled={!name.trim()||name.trim()===definition.name&&description===definition.description} onClick={()=>save({action:'metadata',name:name.trim(),description})}>{translate("Сохранить метаданные")}</Button>
  </fieldset>;
}
function VariantContractEditor({variant,variants,save}:{variant:Definition['variants'][number];variants:Definition['variants'];save(edit:ContractEdit):void}){
  const [name,setName]=useState(variant.name),[base,setBase]=useState(variant.baseVariantId??'');
  useEffect(()=>{setName(variant.name);setBase(variant.baseVariantId??'')},[variant.id,variant.name,variant.baseVariantId]);
  const descendants=new Set([variant.id]);
  let added=true;
  while(added){added=false;for(const v of variants)if(v.baseVariantId&&descendants.has(v.baseVariantId)&&!descendants.has(v.id)){descendants.add(v.id);added=true;}}
  return <fieldset><legend>{translate("Настройки варианта")}</legend>
    <label>{translate("Имя варианта ")}<input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>
    <label>{translate("Базовый вариант ")}<select value={base} onChange={e=>setBase(e.target.value)}><option value="">{translate("Base")}</option>{variants.filter(v=>!descendants.has(v.id)).map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>
    <Button type="button" disabled={!name.trim()||name.trim()===variant.name&&base===(variant.baseVariantId??'')} onClick={()=>save({action:'edit-variant',targetId:variant.id,name:name.trim(),baseVariantId:base||null})}>{translate("Сохранить вариант")}</Button>
    <Button type="button" disabled={!Object.keys(variant.parameterChanges).length} onClick={()=>save({action:'reset-variant',targetId:variant.id})}>{translate("Сбросить все переопределения")}</Button>
    <Button type="button" onClick={()=>save({action:'delete-variant',targetId:variant.id})}>{translate("Удалить вариант")}</Button>
  </fieldset>;
}
function EnumValuesEditor({parameter,save}:{parameter:Parameter;save(edit:ContractEdit):void}){
  const [values,setValues]=useState((parameter.enumValues??[]).join('\n'));
  useEffect(()=>setValues((parameter.enumValues??[]).join('\n')),[parameter.enumValues]);
  const next=values.split('\n').map(s=>s.trim()).filter(Boolean);
  return <div className="node-property"><label>{translate("Допустимые значения (по одному на строку)")}<textarea value={values} onChange={e=>setValues(e.target.value)}/></label>
    <Button type="button" disabled={!next.length||new Set(next).size!==next.length||JSON.stringify(next)===JSON.stringify(parameter.enumValues)} onClick={()=>save({action:'set-enum-values',targetId:parameter.id,enumValues:next})}>{translate("Сохранить значения Enum")}</Button></div>;
}
function TemplateGeometryEditor({definition,contract,node,save}:{definition:Definition;contract:S['ControlTemplateContract'];node:CanvasNode;save(metadata:S['ControlTemplateMetadata']):void}){
  const metadata=definition.controlTemplate!;
  const role=metadata.roles[node.id]??'';
  const geometry=contract.normalizedGeometry;
  const bindings=metadata.geometryBindings??[],texts=metadata.textBindings??[];
  const binding=bindings.find(b=>b.targetNodeId===node.id),textBinding=texts.find(b=>b.targetNodeId===node.id);
  const related=bindings.find(b=>b.targetNodeId!==node.id);
  const operation=geometry?.targets[role];
  const references=geometry?[...Object.entries(metadata.roles).filter(([id,r])=>id!==node.id&&geometry.referenceRoles.includes(r)),
    ...(geometry.allowRootReference&&!geometry.referenceRoles.includes(metadata.roles[definition.rootNodeId]??'')&&definition.rootNodeId!==node.id?[[definition.rootNodeId,'Root']]:[])]:[];
  const update=(patch:Partial<GeometryBinding>)=>{
    const ref=binding?.referenceNodeId??related?.referenceNodeId??references[0]?.[0];
    if(!geometry||operation===undefined||!ref)return;
    const axis=binding?.axis??related?.axis??(geometry.axes.includes(2)?2:geometry.axes[0]??0);
    const next:GeometryBinding={contextField:geometry.contextField??'NormalizedValue',targetNodeId:node.id,referenceNodeId:ref,operation,axis,...patch};
    // Slider has one working interval. Changing the reference/axis also
    // updates the other geometry target, in the same document command.
    save({...metadata,geometryBindings:[...bindings.filter(b=>b.targetNodeId!==node.id).map(b=>({...b,referenceNodeId:next.referenceNodeId,axis:next.axis})),next]});
  };
  const format=textBinding?.format===1?'percent':textBinding?.contextField==='NormalizedValue'?'normalized':textBinding?'number':'none';
  function changeFormat(value:string){
    const next:RangeBinding[] = texts.filter(b=>b.targetNodeId!==node.id);
    if(value!=='none')next.push({targetNodeId:node.id,contextField:value==='number'?'Value':'NormalizedValue',format:value==='percent'?1:0});
    save({...metadata,textBindings:next});
  }
  return <>
    {contract.supportsOmitEmptyLabel&&role==='Label'&&<label><input type="checkbox" checked={metadata.omitEmptyLabel===true} onChange={e=>save({...metadata,omitEmptyLabel:e.target.checked})}/>{translate(" Remove Label from layout when Text is empty")}</label>}
    {geometry&&operation!==undefined&&<fieldset><legend>{translate("Normalized geometry")}</legend>
      <p>{operation===0?translate("Position the center"):translate("Fill from the beginning of the range")} · {geometry.contextField??'NormalizedValue'}</p>
      {!binding?<Button type="button" disabled={!references.length} onClick={()=>update({})}>{translate("Add geometry binding")}</Button>:<>
        <label>{translate("Reference ")}<select value={binding.referenceNodeId} onChange={e=>update({referenceNodeId:e.target.value})}>{references.map(([id,r])=><option key={id} value={id}>{r}</option>)}</select></label>
        <label>{translate("Axis ")}<select value={binding.axis} onChange={e=>update({axis:Number(e.target.value)})}>{geometry.axes.map(axis=><option key={axis} value={axis}>{['Horizontal','Vertical','Orientation'][axis]}</option>)}</select></label>
        <Button type="button" onClick={()=>save({...metadata,geometryBindings:bindings.filter(b=>b.targetNodeId!==node.id)})}>{translate("Remove geometry binding")}</Button>
      </>}
      {!references.length&&<p role="status">{translate("Assign a reference role first.")}</p>}
    </fieldset>}
    {geometry&&role==='ValueLabel'&&<label>{translate("Range label format ")}<select value={format} onChange={e=>changeFormat(e.target.value)}>
      <option value="none">{translate("Ordinary component binding")}</option>
      {geometry.textFormats.includes(0)&&<><option value="number">{translate("Value (number)")}</option><option value="normalized">NormalizedValue (number)</option></>}
      {geometry.textFormats.includes(1)&&<option value="percent">NormalizedValue (percent)</option>}
    </select></label>}
  </>;
}

const simplePropertyTypes=[
  {id:0,label:translate("Текст"),hint:translate("Выберите текстовый слой")},
  {id:1,label:translate("Изображение"),hint:translate("Выберите слой с изображением")},
  {id:2,label:translate("Да / нет"),hint:translate("Выберите слой с переключаемым свойством")},
  {id:3,label:translate("Число"),hint:translate("Выберите слой с числовым свойством")},
] as const;
const componentPropertyLabel=(type:number)=>simplePropertyTypes.find(item=>item.id===type)?.label??parameterTypes[type]??translate("Другое");
const commonFields:Readonly<Record<number,readonly string[]>>={
  0:['text','value','placeholder','label','caption'],1:['asset','image','icon'],
  2:['visible','enabled','checked','indeterminate','multiline'],3:['value','fontSize','min','max','minimum','maximum','step','opacity','width','height','cornerRadius','gap'],
};
type PickDraft={name:string;type:number;targetId:string;property:string;picking:boolean;replace?:Parameter;old?:{nodeId:string;property:string}};

function ComponentPropertyTargetForm({p,definition,draft,change,finish,cancel,highlight,blocked}:{
  p:ComponentSourceProps;definition:Definition;draft:PickDraft;change(value:PickDraft):void;
  finish(nodeId:string,property:string,value:AddParameter):void;cancel():void;highlight(ids:readonly string[]):void;blocked:boolean;
}){
  const [notice,setNotice]=useState('');
  const nameInput=useRef<HTMLInputElement>(null);
  useEffect(()=>{nameInput.current?.focus();},[]);
  const types=commonFields[draft.type];
  const eligible=useMemo(()=>{
    const occupied=new Set((definition.bindings??[]).map(b=>b.nodeId+'|'+b.property));
    const children=new Map<string,CanvasNode[]>();
    for(const node of p.nodes.values()){const items=children.get(node.parentId)??[];items.push(node);children.set(node.parentId,items);}
    const matches=new Map<string,{name:string;fields:{key:string;value:AddParameter}[]}>();
    const root=p.nodes.get(definition.rootNodeId);
    const visited=new Set<string>(),queue=root?[root]:[];
    for(let i=0;i<queue.length;i++){
      const node=queue[i];if(!node||visited.has(node.id))continue;
      visited.add(node.id);
      if(node.properties.editorLocked?.type==='boolean'&&node.properties.editorLocked.value)continue;
      const properties=p.kinds?.get(node.kind)?.properties??(node.id===p.node.id?p.properties:{});
      const fields=Object.keys(properties).flatMap(key=>{
        if(occupied.has(node.id+'|'+key))return[];
        const value=candidate(p,key,node,properties),existing=draft.replace;
        if(!value||value.type!==draft.type||existing&&((value.tokenType??null)!==(existing.tokenType??null)||
          (value.tokenCategory??null)!==(existing.tokenCategory??null)||(value.styleType??null)!==(existing.styleType??null)||
          existing.enumValues?.some(option=>!value.enumValues?.includes(option))))return[];
        return [{key,value}];
      });
      const quick=fields.filter(field=>types?.includes(field.key));
      if((quick.length?quick:fields).length)matches.set(node.id,{name:node.name||node.kind,fields:quick.length?quick:fields});
      queue.push(...children.get(node.id)??[]);
    }
    return matches;
  },[p.nodes,p.kinds,p.tokens,p.properties,p.node.id,definition.rootNodeId,definition.bindings,draft.type,draft.replace,types]);
  const match=eligible.get(draft.targetId);
  const fields=match?.fields??[];
  const picked=fields.find(field=>field.key===draft.property);
  const highlighted=draft.picking?match?[draft.targetId]:[...eligible.keys()]:[];
  const highlightKey=highlighted.join('|');
  useEffect(()=>{highlight(highlightKey?highlightKey.split('|'):[]);return()=>highlight([]);},[highlight,highlightKey]);
  function pick(id:string){
    const target=eligible.get(id);
    if(!target){setNotice(translate("Этот слой не подходит. Выберите подсвеченный слой."));return;}
    setNotice('');
    change({...draft,targetId:id,property:target.fields.length===1?(target.fields[0]?.key??''):''});
  }
  const label=simplePropertyTypes.find(item=>item.id===draft.type);
  useComponentPropertyPicker(draft.picking&&!blocked,match?translate("Выбран: ")+match.name:label?.hint??translate("Выберите совместимый слой"),pick,cancel);
  const value=picked?.value.defaultValue;
  const defaultLabel=value&&'value' in value?(typeof value.value==='boolean'?(value.value?translate("Да"):translate("Нет")):String(value.value)):value?translate("Из слоя"):'';
  return <section className="component-property-target" aria-label={draft.replace?translate("Привязка свойства"):translate("Новое свойство")}>
    <h4>{draft.replace?translate("Привязка: ")+draft.name:translate("Новое свойство")}</h4>
    {!draft.replace&&<>
      <label>{translate("Имя")}<input ref={nameInput} aria-label={translate("Имя нового свойства")} value={draft.name} maxLength={256} onChange={event=>change({...draft,name:event.currentTarget.value})}/></label>
      <label>{translate("Тип")}<select aria-label={translate("Тип нового свойства")} value={draft.type} onChange={event=>{setNotice('');change({...draft,type:Number(event.currentTarget.value),targetId:'',property:''});}}>
        {simplePropertyTypes.map(type=><option key={type.id} value={type.id}>{type.label}</option>)}
      </select></label>
    </>}
    {draft.picking?<><p role="status">{match?translate("Выбран слой: ")+match.name:label?.hint??translate("Выберите совместимый слой")}</p>
      {!eligible.size&&<p>{translate("Нет доступных слоёв с таким свойством.")}</p>}
      <label>{translate("Слой")}<select aria-label={translate("Слой для свойства")} value={match?draft.targetId:''} onChange={event=>pick(event.currentTarget.value)}>
        <option value="">{translate("Выберите на холсте или из списка")}</option>{[...eligible].map(([id,node])=><option key={id} value={id}>{node.name}</option>)}
      </select></label>
    </>:<Button disabled={blocked} onClick={()=>change({...draft,picking:true})}><Crosshair size={15} aria-hidden="true"/>{translate("Указать на холсте")}</Button>}
    {notice&&<p role="status">{notice}</p>}
    {fields.length>1&&<label>{translate("Свойство слоя")}<select aria-label={translate("Свойство выбранного слоя")} value={picked?.key??''} onChange={event=>change({...draft,property:event.currentTarget.value})}>
      <option value="">{translate("Выберите свойство")}</option>{fields.map(field=><option key={field.key} value={field.key}>{propertyLabel(field.key)}</option>)}
    </select></label>}
    {!draft.replace&&picked&&<p>{translate("По умолчанию: ")}{defaultLabel||translate("пустой текст")}</p>}
    <div className="component-property-actions">
      <Button className="primary-action" disabled={blocked||!draft.name.trim()||!picked||!match} onClick={()=>{if(picked&&match)finish(draft.targetId,picked.key,picked.value);}}>{translate("Готово")}</Button>
      <Button onClick={cancel}>{translate("Отмена")}</Button>
    </div>
  </section>;
}

export function ComponentSourceEditor(p:ComponentSourceProps){
  const [open,setOpen]=useState(false),[definitions,setDefinitions]=useState<Definition[]>([]),[loaded,setLoaded]=useState(false),[error,setError]=useState('');
  const loader=useMemo(()=>createComponentVisualLoader(p.request),[p.request]);
  useEffect(()=>()=>loader.reset(),[loader]);
  const showComponentProperties=Boolean(p.authoringRoot);
  const discover=open||showComponentProperties;
  const [highlight,setHighlight]=useState<string|null>(null),[pickHighlights,setPickHighlights]=useState<readonly string[]>([]);
  const [propertyDraft,setPropertyDraft]=useState<PickDraft|null>(null);
  const [contracts,setContracts]=useState<S['ControlTemplateContract'][]>([]);
  const [slotName,setSlotName]=useState('');
  const [bindingParameterId,setBindingParameterId]=useState('');
  const [matchProperty,setMatchProperty]=useState('');
  const [resolved,setResolved]=useState<{key:string;parameters:NonNullable<S['ComponentResponse']['effectiveParameters']>}|null>(null);
  const [resolutionError,setResolutionError]=useState<{key:string;message:string}|null>(null);
  const [name,setName]=useState(p.node.name||p.node.kind),[property,setProperty]=useState(''),[parameterName,setParameterName]=useState(''),[variantName,setVariantName]=useState(''),[variantKind,setVariantKind]=useState(4),[baseVariant,setBaseVariant]=useState(''),[localVariant,setLocalVariant]=useState('');
  const variantId=p.authoringRoot?p.authoringVariant??'':localVariant;
  const setVariantId=(id:string)=>{if(p.authoringRoot)p.selectVariant?.(id||null,definitions.find(d=>d.rootNodeId===p.authoringRoot)?.variants.find(v=>v.id===id)?.name??translate('Base'));else setLocalVariant(id);};
  useEffect(()=>{
    if(!discover)return;
    const controller=new AbortController();let cancelled=false;setLoaded(false);setError('');
    async function load(){
      const items:Definition[]=[];let offset=0;
      do{
        const data=page(await p.request('/api/v1/documents/'+encodeURIComponent(p.documentId)+'/components?'+new URLSearchParams({revision:String(p.revision),limit:'100',offset:String(offset),...(p.authoringRoot?{rootNodeId:p.authoringRoot}:{})}),{},controller.signal),v=>requiredRecord(v) as unknown as Definition);
        items.push(...data.items);offset+=data.items.length;if(offset>=data.total||!data.items.length)break;
      }while(!controller.signal.aborted);
      const profile=requiredRecord(await p.request('/api/v1/documents/'+encodeURIComponent(p.documentId)+'/profile?revision='+p.revision,{},controller.signal));
      if(!cancelled){setDefinitions(items);setContracts((profile.controlTemplates??[]) as S['ControlTemplateContract'][]);setLoaded(true);}
    }
    void load().catch(e=>{if(!cancelled)setError(errorMessage(e));});
    return()=>{cancelled=true;controller.abort();};
  },[discover,p.documentId,p.revision,p.request,p.authoringRoot]);
  let definition:Definition|undefined;
  const ancestors=new Set<string>();
  for(let n:CanvasNode|undefined=p.node;n&&!ancestors.has(n.id);n=p.nodes.get(n.parentId)){
    ancestors.add(n.id);definition??=definitions.find(d=>d.rootNodeId===n!.id);
  }
  if(p.authoringRoot)definition=definitions.find(d=>d.rootNodeId===p.authoringRoot);
  const highlightedNodes=definition?.bindings?.filter(b=>b.parameterId===highlight).map(b=>b.nodeId)??[];
  const highlightKey=[...new Set([...highlightedNodes,...pickHighlights])].join(':');
  const slotsKey=(definition?.slots??[]).map(s=>s.containerNodeId+':'+s.name).join('|');
  useEffect(()=>{
    if(!p.authoringRoot)return;
    p.decorate?.(highlightKey?highlightKey.split(':'):[],open?definition?.slots.map(s=>({id:s.containerNodeId,name:s.name}))??[]:[]);
    return()=>p.decorate?.([],[]);
  },[p.authoringRoot,p.revision,highlightKey,slotsKey,p.decorate,open]);
  const metadata=definition?.controlTemplate;
  const contract=contracts.find(c=>c.controlKind===metadata?.controlKind);
  const role=metadata?.roles[p.node.id]??'';
  const saveRoles=(next:S['ControlTemplateMetadata']|null)=>{if(variantId)return;if(definition&&!p.apply?.([{action:'set-control-template-roles',nodeId:definition.id,controlTemplateRoles:next}]))setError(translate("Сначала завершите сохранение текущих изменений."));};
  const available=Object.keys(p.properties).filter(k=>candidate(p,k)&&!definition?.bindings?.some(b=>b.nodeId===p.node.id&&b.property===k)).sort();
  const selected=available.includes(property)?property:available[0]??'';
  const parameter=candidate(p,selected);
  const variant=definition?.variants.find(v=>v.id===variantId);
  useEffect(()=>{if(loaded&&variantId&&!variant)setVariantId('');},[loaded,variantId,variant?.id]);
  useEffect(()=>{if(variantId)setPropertyDraft(null);},[variantId]);
  const compatible=definition?.parameters.filter(p=>parameter&&p.type===parameter.type&&
    (p.tokenType??null)===(parameter.tokenType??null)&&(p.tokenCategory??null)===(parameter.tokenCategory??null)&&
    (p.styleType??null)===(parameter.styleType??null)&&(!p.enumValues||p.enumValues.every(v=>parameter.enumValues?.includes(v))))??[];
  const bindingParameter=compatible.find(p=>p.id===bindingParameterId)??compatible[0];
  const editContract=(edit:ContractEdit)=>{
    if(!definition||!p.apply?.([{action:'edit-component-contract',nodeId:definition.id,componentEdit:{...edit,definitionId:definition.id}}]))
      setError(translate("Сначала завершите сохранение текущих изменений."));
    else setError('');
  };
  const definitionId=definition?.id;
  const selectedVariantId=variant?.id;
  const resolutionKey=JSON.stringify([p.documentId,p.revision,definitionId,selectedVariantId]);
  useEffect(()=>{
    if(!discover||!loaded||!definitionId||!selectedVariantId)return;
    const controller=new AbortController();
    const query=new URLSearchParams({revision:String(p.revision),variantId:selectedVariantId});
    void p.request('/api/v1/documents/'+encodeURIComponent(p.documentId)+'/components/'+encodeURIComponent(definitionId)+'?'+query,{},controller.signal)
      .then(raw=>{
        if(controller.signal.aborted)return;
        const response=requiredRecord(raw);
        if(response.revision!==p.revision||requiredRecord(response.component).id!==definitionId)throw new Error(translate("Устаревшие значения параметров"));
        setResolved({key:resolutionKey,parameters:requiredRecord(response.effectiveParameters) as NonNullable<S['ComponentResponse']['effectiveParameters']>});
        setResolutionError(null);
      }).catch(e=>{if(!controller.signal.aborted)setResolutionError({key:resolutionKey,message:errorMessage(e)});});
    return()=>controller.abort();
  },[discover,loaded,definitionId,selectedVariantId,p.documentId,p.revision,p.request,resolutionKey]);
  const effective=resolved?.key===resolutionKey?resolved.parameters:null;
  const kindLabels=['Default','Hover','Disabled','Selected','Custom'];
  const blocked=p.blocked||!loaded;
  const submit=(op:DocumentCommandOperation)=>{
    if(!p.submit(op)){setError(translate("Сначала завершите сохранение текущих изменений."));return false;}
    setError('');return true;
  };
  function editTarget(nodeId:string,key:string,value:AddParameter){
    const draft=propertyDraft;
    if(!draft||!definition||blocked||variant)return;
    const name=draft.name.trim();
    if(!draft.replace){
      if(definition.parameters.some(param=>param.name.toLocaleLowerCase()===name.toLocaleLowerCase())){
        setError(translate("Свойство с таким именем уже есть."));return;
      }
      if(submit(createDocumentCommand(p.documentId,'add-component-parameter',{...value,definitionId:definition.id,
        parameterId:crypto.randomUUID(),nodeId,property:key,name})))setPropertyDraft(null);
      return;
    }
    const contractOperation=(change:ContractEdit):NodeEdit=>({
      action:'edit-component-contract',nodeId:definition.id,componentEdit:{...change,definitionId:definition.id}
    });
    const targetId=draft.replace.id;
    const operations=[contractOperation({action:'set-binding',targetId,nodeId,property:key})];
    if(draft.old)operations.push(contractOperation({action:'remove-binding',targetId,...draft.old}));
    if(p.apply?.(operations)){setPropertyDraft(null);setError('');}
    else setError(translate("Сначала завершите сохранение текущих изменений."));
  }
  function changeBinding(param:Parameter,old?:{nodeId:string;property:string}){
    setError('');
    setPropertyDraft({name:param.name,type:param.type,targetId:'',property:'',picking:true,replace:param,old});
  }

  return <>
    {showComponentProperties&&<section className="component-properties-primary" aria-label={translate("Свойства компонента")}>
      <small>{translate("Исходный компонент")}</small>
      <h2>{definition?.name??p.nodes.get(p.authoringRoot!)?.name??translate("Компонент")}</h2>
      <h3>{translate("Свойства компонента")}</h3>
      <p>{translate("Что можно менять у экземпляров.")}</p>
      {!definition&&!error&&<p role="status">{translate("Загрузка свойств…")}</p>}
      {definition&&<>
        {variant&&<p>{translate("Вариант: ")}<strong>{variant.name}</strong>{translate(". Добавить свойство можно в базовом варианте.")}</p>}
        {!definition.parameters.length&&<p>{translate("Нет открытых свойств. Добавьте то, что нужно менять у экземпляров.")}</p>}
        {definition.parameters.map(param=>{
          const inherited=effective?.[param.id];
          const local=!!variant&&Object.hasOwn(variant.parameterChanges,param.id);
          const bindings=(definition.bindings??[]).filter(binding=>binding.parameterId===param.id);
          const source=!variant?translate("По умолчанию"):local?translate("Задано в варианте"):translate("Унаследовано");
          return <div className="component-property-row" key={param.id}>
            {variant&&!inherited?<p role="status">{param.name}: {resolutionError?.key===resolutionKey?resolutionError.message:translate("загрузка значения…")}</p>:
            <fieldset disabled={blocked||!!propertyDraft}>
              <ValueEditor compact parameter={param} value={inherited?.value??param.defaultValue} resources={p} source={source} bindings={[]} allowExplicitOverride={!!variant&&!local}
                save={value=>submit(variant?createDocumentCommand(p.documentId,'set-component-variant-parameter-change',{definitionId:definition.id,variantId:variant.id,parameterId:param.id,value}):
                  createDocumentCommand(p.documentId,'set-component-parameter-default',{definitionId:definition.id,parameterId:param.id,value}))}
                clear={local&&variant?()=>submit(createDocumentCommand(p.documentId,'remove-component-variant-parameter-change',{definitionId:definition.id,variantId:variant.id,parameterId:param.id})):undefined}/>
              <details className="component-property-binding">
                <summary>{translate("Привязки и настройки (")}{bindings.length})</summary>
                {bindings.length?<ul>{bindings.map(binding=><li key={binding.nodeId+':'+binding.property}>
                  <Button onClick={()=>p.selectLayer?.(binding.nodeId)}>{p.nodes.get(binding.nodeId)?.name||p.nodes.get(binding.nodeId)?.kind||translate("Недоступный слой")} · {propertyLabel(binding.property)}</Button>
                  {!variant&&<div className="component-property-actions">
                    <Button onClick={()=>changeBinding(param,binding)}>{translate("Переназначить")}</Button>
                    <Button onClick={()=>editContract({action:'remove-binding',targetId:param.id,nodeId:binding.nodeId,property:binding.property})}>{translate("Разорвать связь")}</Button>
                  </div>}
                </li>)}</ul>:<p>{translate("Пока ни к чему не привязано.")}</p>}
                {!!bindings.length&&<Button aria-pressed={highlight===param.id} onClick={()=>setHighlight(highlight===param.id?null:param.id)}>{translate("Показать связанные слои: ")}{param.name}</Button>}
                {!variant&&<>
                  <Button onClick={()=>changeBinding(param)}>{translate("Добавить привязку")}</Button>
                  <NameEditor label={translate("Имя свойства")} value={param.name} save={name=>editContract({action:'rename-parameter',targetId:param.id,name})}/>
                  {param.type===5&&<EnumValuesEditor parameter={param} save={editContract}/>}
                  <Button onClick={()=>p.findUsages?.(definition.id,`parameter:${param.id}`)}>{translate("Зависимости параметра")}</Button>
                  {definition.variants.filter(v=>Object.hasOwn(v.parameterChanges,param.id)).map(v=><Button key={v.id} onClick={()=>setVariantId(v.id)}>{translate("Переопределение: ")}{v.name}</Button>)}
                  {!bindings.length&&<Button onClick={()=>editContract({action:'delete-parameter',targetId:param.id})}>{translate("Удалить свойство")}</Button>}
                </>}
              </details>
            </fieldset>}
          </div>;
        })}
        {!variant&&(propertyDraft?<ComponentPropertyTargetForm p={p} definition={definition} draft={propertyDraft} change={setPropertyDraft}
          finish={editTarget} cancel={()=>{setPropertyDraft(null);setError('');}} highlight={setPickHighlights} blocked={blocked}/>:
          <Button className="component-property-add" disabled={blocked} onClick={()=>{setError('');setHighlight(null);setPropertyDraft({name:'',type:0,targetId:'',property:'',picking:false});}}><Plus size={16} aria-hidden="true"/>{translate("Добавить свойство")}</Button>)}
      </>}
      {error&&<p role="alert">{error}</p>}
    </section>}
    <details open={open} onToggle={e=>setOpen(e.currentTarget.open)}>
    <summary>{showComponentProperties?translate("Варианты и дополнительные настройки"):translate("Компонент / визуальный шаблон")}</summary>
        {open&&loaded&&p.authoringRoot&&definition&&<fieldset><legend>{translate("Варианты оформления")}</legend>
          <div className="component-authoring-variants">
            {[{id:'',name:translate('Base')},...definition.variants].map(v=><button type="button" className="component-variant-tile" key={v.id} aria-label={v.name} aria-pressed={(variant?.id??'')===v.id} onClick={()=>setVariantId(v.id)}>
              <ComponentVisual loader={loader} context={{documentId:p.documentId,revision:p.revision,theme:p.theme??'Light'}} id={definition.id} variant={v.id||null}/>
              <span>{v.name}</span></button>)}
          </div>
        </fieldset>}
    {open&&definition&&p.openPlayground&&<Button type="button" disabled={!loaded} onClick={()=>p.openPlayground?.(definition.id,variant?.id??null,definition.controlTemplate?.controlKind??null)}>{translate("Открыть Playground")}</Button>}
    {open&&<fieldset disabled={blocked}><legend>{translate("Исходный компонент")}</legend>
      {!definition?<><label>{translate("Название ")}<input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>
        <Button type="button" disabled={!name.trim()} onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-definition',{componentId:crypto.randomUUID(),rootNodeId:p.node.id,name:name.trim(),description:''}))}>{translate("Создать компонент из слоя")}</Button></>:<>
        <strong>{definition.name}</strong>
        <p>{translate("Редактирование исходного определения · ")}{variant?.name??translate("Base")}</p>
        {!variant&&<DefinitionMetadataEditor key={definition.id} definition={definition} save={editContract}/>}
        {!variant&&!definition.controlTemplate&&<InteractionPointEditor definition={definition} nodeId={p.node.id} nodeKind={p.node.kind} save={editContract} select={id=>p.selectLayer?.(id)}/>}
        <fieldset><legend>{translate("Области содержимого (")}{definition.slots.length})</legend>
          {definition.slots.map(slot=><div key={slot.id}><strong>{slot.name}</strong> · {p.nodes.get(slot.containerNodeId)?.name||p.nodes.get(slot.containerNodeId)?.kind||translate("Контейнер недоступен")}{slot.containerNodeId===p.node.id&&translate(" (выбранный слой)")} <Button type="button" onClick={()=>p.selectLayer?.(slot.containerNodeId)}>{translate("Перейти к контейнеру")}</Button>
          {!variant&&<><NameEditor label={translate("Имя области")} value={slot.name} save={name=>editContract({action:'edit-slot',targetId:slot.id,name,nodeId:slot.containerNodeId})}/>
            <Button type="button" disabled={slot.containerNodeId===p.node.id||definition.slots.some(s=>s.containerNodeId===p.node.id)||!(p.node.kind==='Frame'||p.node.kind==='Button'||p.node.canContainChildren===true)} onClick={()=>editContract({action:'edit-slot',targetId:slot.id,name:slot.name,nodeId:p.node.id})}>{translate("Переназначить выбранному слою")}</Button>
            <Button type="button" onClick={()=>p.findUsages?.(definition.id,`slot:${slot.id}`)}>{translate("Зависимости области")}</Button>
            <Button type="button" onClick={()=>editContract({action:'delete-slot',targetId:slot.id})}>{translate("Удалить область")}</Button></>}
          </div>)}
          {!definition.slots.some(s=>s.containerNodeId===p.node.id)&&(p.node.kind==='Frame'||p.node.kind==='Button'||p.node.canContainChildren===true)&&!variant&&<>
            <label>{translate("Имя области ")}<input maxLength={256} value={slotName} onChange={e=>setSlotName(e.target.value)}/></label>
            <Button type="button" disabled={!slotName.trim()||definition.slots.some(s=>s.name===slotName.trim())} onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-slot',{definitionId:definition.id,slotId:crypto.randomUUID(),containerNodeId:p.node.id,name:slotName.trim()}))}>{translate("Сделать областью содержимого")}</Button>
          </>}
        </fieldset>
        <label>{translate("Control Template ")}<select disabled={!!variant} value={metadata?.controlKind??''} onChange={e=>saveRoles(e.target.value?{controlKind:e.target.value,roles:{}}:null)}>
          <option value="">{translate("Обычный компонент")}</option>{contracts.filter(c=>c.controlKind!=='TabControl').map(c=><option key={c.controlKind}>{c.controlKind}</option>)}</select></label>
        {contract&&metadata&&<><label>{translate("Control Role ")}<select disabled={!!variant} value={role} onChange={e=>{const roles={...metadata.roles};if(e.target.value)roles[p.node.id]=e.target.value;else delete roles[p.node.id];saveRoles({...metadata,roles,geometryBindings:metadata.geometryBindings?.filter(b=>b.targetNodeId!==p.node.id&&b.referenceNodeId!==p.node.id),textBindings:metadata.textBindings?.filter(b=>b.targetNodeId!==p.node.id),omitEmptyLabel:role==='Label'&&e.target.value!=='Label'?false:metadata.omitEmptyLabel});}}>
          <option value="">{translate("Декоративный слой")}</option>{contract.parts.map(part=><option key={part.name} value={part.name} disabled={(part.allowedKinds.length>0&&!part.allowedKinds.includes(p.node.kind))||Object.entries(metadata.roles).filter(([id,r])=>id!==p.node.id&&r===part.name).length>=Number(part.maximumCount)}>{part.name}{part.isFunctional===false?translate(" (visual)"):''}</option>)}</select></label>
          {contract.parts.filter(part=>Object.values(metadata.roles).filter(r=>r===part.name).length<Number(part.minimumCount)).map(part=><p key={part.name} role="status">{translate("Для полного шаблона требуется ")}{part.name}</p>)}</>}
        {contract&&metadata&&role&&!variant&&<Button type="button" onClick={()=>p.findUsages?.(definition.id,`role:${p.node.id}`)}>{translate("Зависимости роли ")}{role}</Button>}
        {contract&&metadata&&!variant&&<TemplateGeometryEditor definition={definition} contract={contract} node={p.node} save={saveRoles}/>}
        {!variant&&contract?.contentSlots?.map(slot=><div key={slot.name}>
          <span>{slot.name}: {definition.slots.find(s=>s.name===slot.name)?.containerNodeId===p.node.id?translate("этот слой"):definition.slots.some(s=>s.name===slot.name)?translate("назначен"):translate("не назначен")}</span>
          {!definition.slots.some(s=>s.name===slot.name)&&(p.node.kind==='Frame'||p.node.kind==='Button'||p.node.canContainChildren===true)&&<Button type="button" onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-slot',{definitionId:definition.id,slotId:crypto.randomUUID(),containerNodeId:p.node.id,name:slot.name}))}>{translate("Назначить ")}{slot.name}</Button>}
        </div>)}
        <p>{translate("Параметр связывает свойство выбранного слоя с оформлением экземпляров и вкладок. Цвет можно связать через цветовой токен.")}</p>
        <label>{translate("Свойство ")}<select value={selected} onChange={e=>{setProperty(e.target.value);setParameterName('')}}>{available.map(k=><option key={k} value={k}>{propertyLabel(k)}</option>)}</select></label>
        <label>{translate("Имя параметра ")}<input value={parameterName||selected} onChange={e=>setParameterName(e.target.value)} maxLength={256}/></label>
        <Button type="button" disabled={!parameter||!selected||!!variant} onClick={()=>{if(parameter)submit(createDocumentCommand(p.documentId,'add-component-parameter',{...parameter,definitionId:definition.id,parameterId:crypto.randomUUID(),nodeId:p.node.id,property:selected,name:parameterName.trim()||selected}))}}>{translate("Связать параметр")}</Button>
        {!variant&&bindingParameter&&<div className="node-property"><label>{translate("Существующий совместимый параметр ")}<select value={bindingParameter.id} onChange={e=>setBindingParameterId(e.target.value)}>{compatible.map(p=><option key={p.id} value={p.id}>{p.name}</option>)}</select></label>
          <Button type="button" onClick={()=>editContract({action:'set-binding',targetId:bindingParameter.id,nodeId:p.node.id,property:selected})}>{translate("Добавить привязку")}</Button></div>}
        {!variant&&<details><summary>{translate("Привязка с преобразованием")}</summary>
          <label>{translate("Свойство ")}<select aria-label={translate("Свойство преобразования")} value={matchProperty} onChange={e=>setMatchProperty(e.target.value)}><option value="">{translate("Выберите свойство")}</option>{Object.entries(p.properties).filter(([,v])=>v&&['Asset','String','Number','Boolean','Enum','Color','StyleReference','TokenReference'].includes(v.type??'')).map(([key])=><option key={key} value={key}>{propertyLabel(key)}</option>)}</select></label>
          {matchProperty&&p.properties[matchProperty]&&(()=>{const existing=definition.bindings?.find(b=>b.nodeId===p.node.id&&b.property===matchProperty);return <BindingDslEditor key={p.node.id+':'+matchProperty+':'+p.revision} type={p.properties[matchProperty]!.type??''} parameters={definition.parameters} disabled={p.blocked} saved={existing?{source:'param['+JSON.stringify(existing.parameterId)+']',match:existing.match}:undefined} save={dsl=>p.submit(createDocumentCommand(p.documentId,'set-property-binding',{nodeId:p.node.id,property:matchProperty,expression:null,dsl,expectedRevision:p.revision}))} cancel={()=>setMatchProperty('')}/>})()}
        </details>}
        <label>{translate("Вариант ")}<select value={variant?.id??''} onChange={e=>setVariantId(e.target.value)}><option value="">{translate("Base")}</option>{definition.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>
        {variant&&<><VariantContractEditor key={variant.id} variant={variant} variants={definition.variants} save={editContract}/><Button type="button" onClick={()=>p.findUsages?.(definition.id,`variant:${variant.id}`)}>{translate("Зависимости варианта")}</Button>{definition.variants.filter(v=>v.baseVariantId===variant.id).map(v=><Button key={v.id} type="button" onClick={()=>setVariantId(v.id)}>{translate("Наследующий вариант: ")}{v.name}</Button>)}</>}
        {variant&&!effective&&<p role={resolutionError?.key===resolutionKey?'alert':'status'}>{resolutionError?.key===resolutionKey?resolutionError.message:translate("Загрузка эффективных значений…")}</p>}
        {!showComponentProperties&&<fieldset><legend>{translate("Публичные параметры (")}{definition.parameters.length})</legend>
        {definition.parameters.map(param=>{
          const inherited=effective?.[param.id];
          if(variant&&!inherited)return null;
          const local=!!variant&&Object.hasOwn(variant.parameterChanges,param.id);
          const source=!variant?translate('Base'):local?translate("Переопределено"):inherited?.variantId?translate("Унаследовано: ")+(definition.variants.find(v=>v.id===inherited.variantId)?.name??translate("базовый вариант")):translate("Унаследовано: Base");
          const bindings=(definition.bindings??[]).filter(b=>b.parameterId===param.id).map(b=>(p.nodes.get(b.nodeId)?.name||p.nodes.get(b.nodeId)?.kind||translate("Недоступный слой"))+' → '+propertyLabel(b.property));
          return <div key={resolutionKey+param.id}>{p.authoringRoot&&<Button type="button" aria-pressed={highlight===param.id} onClick={()=>setHighlight(highlight===param.id?null:param.id)}>{translate("Показать связанные слои: ")}{param.name}</Button>}<ValueEditor parameter={param} value={inherited?.value??param.defaultValue} resources={p} source={source} bindings={bindings} allowExplicitOverride={!!variant&&!local}
          save={value=>submit(variant?createDocumentCommand(p.documentId,'set-component-variant-parameter-change',{definitionId:definition.id,variantId:variant.id,parameterId:param.id,value}):createDocumentCommand(p.documentId,'set-component-parameter-default',{definitionId:definition.id,parameterId:param.id,value}))}
          clear={local&&variant?()=>submit(createDocumentCommand(p.documentId,'remove-component-variant-parameter-change',{definitionId:definition.id,variantId:variant.id,parameterId:param.id})):undefined}/>
          {!variant&&<><NameEditor label={translate("Имя параметра")} value={param.name} save={name=>editContract({action:'rename-parameter',targetId:param.id,name})}/>
            {param.type===5&&<EnumValuesEditor parameter={param} save={editContract}/>}
            {(definition.bindings??[]).filter(b=>b.parameterId===param.id).map(b=><div key={b.nodeId+':'+b.property}>
              <Button type="button" onClick={()=>p.selectLayer?.(b.nodeId)}>{p.nodes.get(b.nodeId)?.name||p.nodes.get(b.nodeId)?.kind||translate("Недоступный слой")} · {propertyLabel(b.property)}</Button>
              <Button type="button" onClick={()=>editContract({action:'remove-binding',targetId:param.id,nodeId:b.nodeId,property:b.property})}>{translate("Разорвать связь")}</Button></div>)}
            <Button type="button" onClick={()=>p.findUsages?.(definition.id,`parameter:${param.id}`)}>{translate("Зависимости параметра")}</Button>
            {definition.variants.filter(v=>Object.hasOwn(v.parameterChanges,param.id)).map(v=><Button key={v.id} type="button" onClick={()=>setVariantId(v.id)}>{translate("Переопределение: ")}{v.name}</Button>)}
            <Button type="button" disabled={bindings.length>0} onClick={()=>editContract({action:'delete-parameter',targetId:param.id})}>{translate("Удалить параметр")}</Button>
          </>}</div>;
        })}
        </fieldset>}
        <label>{translate("Название нового варианта ")}<input value={variantName} onChange={e=>setVariantName(e.target.value)} maxLength={256}/></label>
        <label>{translate("Тип ")}<select value={variantKind} onChange={e=>setVariantKind(Number(e.target.value))}>{kindLabels.map((label,i)=><option key={i} value={i} disabled={i!==4&&definition.variants.some(v=>v.kind===i)}>{translate(label)}</option>)}</select></label>
        <label>{translate("Наследовать ")}<select value={baseVariant} onChange={e=>setBaseVariant(e.target.value)}><option value="">{translate("Базовые значения")}</option>{definition.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>
        <Button type="button" disabled={!variantName.trim()||variantKind!==4&&definition.variants.some(v=>v.kind===variantKind)} onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-variant',{definitionId:definition.id,variantId:crypto.randomUUID(),name:variantName.trim(),kind:variantKind,baseVariantId:baseVariant||null,parameterChanges:{}}))}>{translate("Создать вариант")}</Button>
      </>}
    </fieldset>}
    {!showComponentProperties&&error&&<p role="alert">{error}</p>}
  </details></>;
}
