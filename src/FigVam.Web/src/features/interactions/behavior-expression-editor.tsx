import { t as translate } from "../../i18n/language";
import { useEffect, useState } from 'react';
import type { components } from '../../api/schema.generated';
import type { Catalog } from './interaction-catalog';
import { OpenDatasetButton } from '../datasets/dataset-navigation';
import { Button } from '../../ui/Button';
import { OverlayConfigurationEditor } from './overlay-configuration-editor';
import { actionLabels, emptyAction, type ActionDraft } from './interaction-model';

export type Variable = components['schemas']['PrototypeVariable'];
import { emptyValue, literal, type Value, type Expression } from './behavior-expression-model';
export { emptyValue, literal, expressionComplete, type Value, type Expression } from './behavior-expression-model';
type Path = components['schemas']['DataPathSegment'];
export const valueTypes = ['Boolean','String','Number'].map(translateName);
function translateName(name:string){return translate(name);}
const unary = ['Not','IsEmpty','IsNull','IsPresent','FormatNumber'];
const binary = ['And','Or','Equal','NotEqual','GreaterThan','GreaterThanOrEqual','LessThan','LessThanOrEqual','Add','Subtract','Multiply','Divide','Concat'];
const collectionFields=['SourceCount','FilteredCount','VisibleCount','SelectedCount','PageIndex','PageCount','PageSize','HasNextPage','HasPreviousPage','IsEmpty','IsItemSelected','IsAllSelected','IsPartiallySelected','SearchText','SortDirection','SelectedItem'];
const groupFields=['GroupKey','GroupLabel','GroupIndex','GroupItemCount','GroupVisibleItemCount','GroupSelectedCount','IsExpanded','IsContinuation','IsFirstGroup','IsLastGroup'];
const sources = ['literal','variable','controlValue','eventValue','datasetValue','itemValue','itemMetadata','unary','binary','if','collectionState','groupState'] as const;
type Source = typeof sources[number];
export function displayValue(value:Value|undefined):string{
  return value?.boolean!=null?String(value.boolean):value?.string!=null?JSON.stringify(value.string):value?.number!=null?String(value.number):'null';
}
export function ValueEditor({value,onChange,allowNull=false,fixedType}:{value:Value;onChange(v:Value):void;allowNull?:boolean;fixedType?:number}){
  const type=fixedType??value.type,isNull=value.boolean==null&&value.string==null&&value.number==null;
  return <div className="behavior-value">
    {fixedType===undefined&&<select aria-label={translate("Value type")} value={type} onChange={e=>onChange(emptyValue(Number(e.target.value)))}>{valueTypes.map((name,i)=><option key={i} value={i}>{name}</option>)}</select>}
    {allowNull&&<label>{translate("Null ")}<input type="checkbox" checked={isNull} onChange={e=>onChange(e.target.checked?{type}:emptyValue(type))}/></label>}
    {!isNull&&(type===0?<select aria-label={translate("Boolean value")} value={String(value.boolean??false)} onChange={e=>onChange({type,boolean:e.target.value==='true'})}><option value="false">false</option><option value="true">true</option></select>:
      type===1?<input aria-label={translate("String value")} maxLength={4096} value={value.string??''} onChange={e=>onChange({type,string:e.target.value})}/>:
      <input aria-label={translate("Number value")} type="number" step="any" value={value.number??0} onChange={e=>onChange({type,number:e.target.value===''?0:Number(e.target.value)})}/>)}
  </div>;
}
function choice(items:readonly {id:string;label:string}[],value:string,change:(id:string)=>void,label:string){
  return <select aria-label={translate(label)} value={value} onChange={e=>change(e.target.value)}><option value="">{translate("Select…")}</option>{items.map(i=><option key={i.id} value={i.id}>{i.label}</option>)}</select>;
}
export function controlType(kind:string):number|undefined {
  if(['Checkbox','RadioButton','Switch'].includes(kind))return 0;
  if(['Slider','NumericInput','ProgressBar'].includes(kind))return 2;
  if(['TextInput','ComboBox','Select','TabControl','DatePicker','TimePicker','ColorPicker'].includes(kind))return 1;
  return undefined;
}
export function expressionType(e:Expression,catalog:Catalog|null,eventNode?:string):number|undefined{
  switch(e.type){
    case 'literal':return e.value.type;
    case 'variable':return catalog?.variables?.find(v=>v.id===e.variableId)?.type;
    case 'controlValue':return controlType(catalog?.nodes.find(n=>n.id===e.nodeId)?.kind??'');
    case 'eventValue':return controlType(catalog?.nodes.find(n=>n.id===eventNode)?.kind??'');
    case 'itemValue':case 'datasetValue':return e.binding.operation===1?2:(e.binding.operation??0)>1?0:({1:1,2:2,3:0,4:3} as Record<number,number>)[e.binding.expectedType??0];
    case 'itemMetadata':return e.field===0?1:e.field<=2?2:0;
    case 'collectionState':return e.field===15?(e.selectedItemBinding?.operation===1?2:(e.selectedItemBinding?.operation??0)>1?0:({1:1,2:2,3:0,4:3} as Record<number,number>)[e.selectedItemBinding?.expectedType??0]):e.field<=6?2:e.field<=12?0:1;
    case 'groupState':return e.field<=1?1:e.field<=5?2:0;
    case 'unary':return e.operation===4?1:0;
    case 'binary':return e.operation===12?1:e.operation>=8?2:0;
    case 'if':{const t=expressionType(e.then,catalog,eventNode);return t===expressionType(e.else,catalog,eventNode)?t:undefined;}
    default:return undefined;
  }
}
function create(source:Source,type:number,catalog:Catalog|null):Expression{
  switch(source){
    case 'literal':return literal(type);
    case 'variable':return {type:source,variableId:catalog?.variables?.find(v=>v.type===type)?.id??''};
    case 'controlValue':return {type:source,nodeId:''};
    case 'eventValue':return {type:source};
    case 'datasetValue':return {type:source,datasetId:catalog?.datasets[0]?.id??'',binding:{path:[],operation:0,expectedType:type===3?4:type===0?3:type===1?1:2}};
    case 'itemValue':return {type:source,parent:false,binding:{path:[],operation:0,expectedType:type===3?4:type===0?3:type===1?1:2}};
    case 'itemMetadata':return {type:source,field:type===1?0:type===2?1:3};
    case 'collectionState':return {type:source,repeaterId:'',field:type===1?13:type===2?0:7};
    case 'groupState':return {type:source,field:type===1?1:type===2?3:6};
    case 'unary':return {type:source,operation:type===1?4:0,operand:literal(type===1?2:0)};
    case 'binary':return {type:source,operation:type===1?12:type===2?8:0,left:literal(type),right:literal(type)};
    case 'if':return {type:source,condition:literal(),then:literal(type),else:literal(type)};
  }
}
export function describeExpression(e:Expression,catalog:Catalog|null):string{
  switch(e.type){
    case 'literal':return displayValue(e.value);
    case 'variable':return catalog?.variables?.find(v=>v.id===e.variableId)?.name??'variable';
    case 'controlValue':return (catalog?.nodes.find(n=>n.id===e.nodeId)?.label??'control')+'.value';
    case 'eventValue':return 'event.value';
    case 'datasetValue':return (catalog?.datasets.find(d=>d.id===e.datasetId)?.label??'dataset')+e.binding.path.map(p=>p.type==='property'?'.'+p.name:p.type==='index'?'['+p.index+']':'').join('')+(e.binding.operation===1?'.Count'+(e.filter?'('+describeExpression(e.filter,catalog)+')':''):'');
    case 'itemValue':return (e.useBindingContext?'Context':e.parent?'ParentItem':'Item')+e.binding.path.map(p=>p.type==='property'?'.'+p.name:p.type==='index'?'['+p.index+']':'').join('');
    case 'itemMetadata':return ['ItemKey','ItemIndex','ItemCount','IsFirst','IsLast'][e.field]??'?';
    case 'collectionState':return (catalog?.nodes.find(n=>n.id===e.repeaterId)?.label??'collection')+'.'+(collectionFields[e.field]??'?')+(e.selectedItemBinding?.path.map(p=>p.type==='property'?'.'+p.name:p.type==='index'?'['+p.index+']':'').join('')??'');
    case 'groupState':return groupFields[e.field]??'?';
    case 'unary':return (unary[e.operation]??'?')+'('+describeExpression(e.operand,catalog)+')';
    case 'binary':return '('+describeExpression(e.left,catalog)+' '+(binary[e.operation]??'?')+' '+describeExpression(e.right,catalog)+')';
    case 'if':return 'If('+describeExpression(e.condition,catalog)+', '+describeExpression(e.then,catalog)+', '+describeExpression(e.else,catalog)+')';
    default:return '?';
  }
}
export function ExpressionEditor({value,onChange,catalog,expected=0,eventNode,depth=1,screenId,contextSource=false}:{value:Expression;onChange(e:Expression):void;catalog:Catalog|null;expected?:number;eventNode?:string;depth?:number;screenId?:string;contextSource?:boolean}){
  const actual=expressionType(value,catalog,eventNode);
  const child=(label:string,e:Expression,change:(e:Expression)=>void,type:number)=><div className="behavior-expression-child"><small>{label}</small><ExpressionEditor value={e} onChange={change} catalog={catalog} expected={type} eventNode={eventNode} depth={depth+1} screenId={screenId}/></div>;
  const controls=(catalog?.nodes??[]).filter(n=>(!screenId||n.screenId===screenId)&&controlType(n.kind)!==undefined&&n.properties?.inputType?.value!=='Password');
  const opOptions=(options:string[],selected:number,change:(v:number)=>void)=><select aria-label={translate("Operation")} value={selected} onChange={e=>change(Number(e.target.value))}>{options.map((op,i)=><option key={op} value={i}>{translate(op)}</option>)}</select>;
  return <div className="behavior-expression">
    <select aria-label={translate("Expression source")} value={value.type??'literal'} onChange={e=>onChange(contextSource&&e.target.value==='collectionState'?{type:'collectionState',repeaterId:'',field:15,selectedItemBinding:{path:[],operation:0,expectedType:4}}:create(e.target.value as Source,expected,catalog))}>
      {sources.filter(s=>(contextSource?['datasetValue','itemValue','collectionState'].includes(s):expected!==3||s==='datasetValue'||s==='itemValue')&&(s!=='eventValue'||!!eventNode||value.type===s)&&(depth<16||!['unary','binary','if'].includes(s)||value.type===s)).map(s=><option key={s} value={s}>{translate(s)}</option>)}
    </select>
    {value.type==='literal'&&<ValueEditor value={value.value} onChange={v=>onChange({...value,value:v})} allowNull/>}
    {value.type==='variable'&&choice((catalog?.variables??[]).map(v=>({id:v.id,label:v.name+' · '+valueTypes[v.type]})),value.variableId,id=>onChange({...value,variableId:id}),'Variable')}
    {value.type==='controlValue'&&choice(controls,value.nodeId,id=>onChange({...value,nodeId:id}),translate("Control value"))}
    {(value.type==='datasetValue'||value.type==='itemValue')&&<>
      {value.type==='datasetValue'&&<>{choice(catalog?.datasets??[],value.datasetId,id=>onChange({...value,datasetId:id}),'Dataset')}<OpenDatasetButton id={value.datasetId}/></>}
      {value.type==='itemValue'&&<><label>{translate("Binding context ")}<input type="checkbox" checked={value.useBindingContext??false} onChange={e=>onChange({...value,useBindingContext:e.target.checked?true:null,parent:false})}/></label>{!value.useBindingContext&&<label>{translate("Parent item ")}<input type="checkbox" checked={value.parent??false} onChange={e=>onChange({...value,parent:e.target.checked})}/></label>}</>}
      {expected!==3&&opOptions(['Value','Count','IsEmpty','IsPresent','IsNull'],value.binding.operation??0,operation=>onChange(value.type==='datasetValue'?{...value,binding:{...value.binding,operation},filter:operation===1?value.filter:null}:{...value,binding:{...value.binding,operation}}))}
      {(value.binding.operation??0)===0&&<select aria-label={translate("Dataset value type")} value={value.binding.expectedType??0} onChange={e=>onChange({...value,binding:{...value.binding,expectedType:Number(e.target.value)}})}>{expected===3?<option value={4}>{translate("Asset object")}</option>:<><option value={1}>{translate("String")}</option><option value={2}>{translate("Number")}</option><option value={3}>{translate("Boolean")}</option></>}</select>}
      {value.binding.path.map((part,i)=>{
        const set=(p:Path)=>onChange({...value,binding:{...value.binding,path:value.binding.path.map((old,j)=>j===i?p:old)}});
        return <div key={i}><select aria-label={translate("Path segment type")} value={part.type??'property'} onChange={e=>set(e.target.value==='index'?{type:'index',index:0}:{type:'property',name:''})}><option value="property">{translate("property")}</option><option value="index">{translate("index")}</option></select>
          {part.type==='index'?<input aria-label={translate("Index")} type="number" min={0} step={1} value={part.index} onChange={e=>set({type:'index',index:Number(e.target.value)})}/>:<input aria-label={translate("Property")} value={part.type==='property'?part.name:''} onChange={e=>set({type:'property',name:e.target.value})}/>}
          <Button type="button" onClick={()=>onChange({...value,binding:{...value.binding,path:value.binding.path.filter((_,j)=>i!==j)}})}>−</Button></div>;
      })}
      <Button type="button" disabled={value.binding.path.length>=32} onClick={()=>onChange({...value,binding:{...value.binding,path:[...value.binding.path,{type:'property',name:''}]}})}>{translate("+ Path")}</Button>
      {value.type==='datasetValue'&&value.binding.operation===1&&depth<16&&<><label>{translate("Filter records ")}<input type="checkbox" checked={!!value.filter} onChange={e=>onChange({...value,filter:e.target.checked?{type:'binary',operation:2,left:{type:'itemValue',parent:false,binding:{path:[],operation:0,expectedType:1}},right:literal(1)}:null})}/></label>
        {value.filter&&child(translate("Count filter · current record"),value.filter,filter=>onChange({...value,filter}),0)}</>}
    </>}
    {value.type==='groupState'&&opOptions(groupFields,value.field,field=>onChange({...value,field}))}
    {value.type==='collectionState'&&<>{choice((catalog?.nodes??[]).filter(n=>!!n.repeater),value.repeaterId,repeaterId=>onChange({...value,repeaterId}),'Collection')}{!contextSource&&opOptions(collectionFields,value.field,field=>onChange({...value,field,scope:[3,11,12].includes(field)?0:null,sortField:null,selectedItemBinding:field===15?{path:[],operation:0,expectedType:expected===3?4:expected===0?3:expected===1?1:2}:null}))}{[3,11,12].includes(value.field)&&opOptions([translate("Visible page"),'Filtered','All'],value.scope??0,scope=>onChange({...value,scope}))}{value.field===15&&value.selectedItemBinding&&<><SelectedItemFieldPicker catalog={catalog} repeaterId={value.repeaterId} binding={value.selectedItemBinding} contextSource={contextSource} onChange={selectedItemBinding=>onChange({...value,selectedItemBinding})}/>{!contextSource&&opOptions(['Value','Count','IsEmpty','IsPresent','IsNull'],value.selectedItemBinding.operation??0,operation=>onChange({...value,selectedItemBinding:{...value.selectedItemBinding!,operation}}))}</>}</>}
    {value.type==='itemMetadata'&&opOptions(['ItemKey','ItemIndex','ItemCount','IsFirst','IsLast'],value.field,field=>onChange({...value,field}))}
    {depth<16&&value.type==='unary'&&<>{opOptions(unary,value.operation,operation=>onChange({...value,operation}))}{child('Operand',value.operand,operand=>onChange({...value,operand}),value.operation===4?2:0)}</>}
    {depth<16&&value.type==='binary'&&<>{opOptions(binary,value.operation,operation=>onChange({...value,operation}))}{child('Left',value.left,left=>onChange({...value,left}),value.operation>=8&&value.operation<=11?2:value.operation===12?1:0)}{child('Right',value.right,right=>onChange({...value,right}),value.operation>=8&&value.operation<=11?2:value.operation===12?1:0)}</>}
    {depth<16&&value.type==='if'&&<>{child('Condition',value.condition,condition=>onChange({...value,condition}),0)}{child('Then',value.then,then=>onChange({...value,then}),expected)}{child('Else',value.else,other=>onChange({...value,else:other}),expected)}</>}
    <small role="status">{describeExpression(value,catalog)} · {actual===3?translate("Asset object"):valueTypes[actual??-1]??translate("Unknown")} / {expected===3?translate("Asset object"):valueTypes[expected]}</small>
  </div>;
}

type FieldExpression = components['schemas']['CollectionFieldExpression'];
type FieldChoice = {id:string;label:string;path:Path[];type:number};
function discoverFields(catalog:Catalog, repeaterId:string, fixture:unknown, includeKey:boolean):FieldChoice[]{
  const node=catalog.nodes.find(n=>n.id===repeaterId);
  if(!node?.repeater)return [];
  const follow=(value:unknown,path:Path[])=>path.reduce<unknown>((current,part)=>{
    if(current===null||typeof current!=='object')return undefined;
    return 'name' in part?(current as Record<string,unknown>)[part.name]:'index' in part&&Array.isArray(current)?current[Number(part.index)]:undefined;
  },value);
  const collection=(id:string,seen=new Set<string>()):unknown[]=>{
    if(seen.has(id)||seen.size>=8)return [];
    seen.add(id);
    const owner=catalog.nodes.find(n=>n.id===id),config=owner?.repeater;
    if(!owner||!config)return [];
    let parents:unknown[]=[fixture];
    if(config.useParentItem){
      let parent=catalog.nodes.find(n=>n.id===owner.parentId);
      while(parent&&!parent.repeater)parent=catalog.nodes.find(n=>n.id===parent?.parentId);
      if(!parent)return [];
      parents=collection(parent.id,seen);
    }
    return parents.flatMap(parent=>{const array=follow(parent,config.items.path);return Array.isArray(array)?array:[];});
  };
  const choices=new Map<string,FieldChoice>();
  function visit(value:unknown,path:Path[]){
    if(choices.size>=100||path.length>32||value===null||typeof value!=='object'||Array.isArray(value))return;
    for(const [name,field] of Object.entries(value)){
      if(!includeKey&&path.length===0&&name===node?.repeater?.itemKey)continue;
      const next:Path[]=[...path,{type:'property',name}];
      const type=typeof field==='boolean'?0:typeof field==='string'?1:typeof field==='number'?2:undefined;
      if(type!==undefined){
        const id=JSON.stringify(next),label=next.map(p=>p.type==='property'?p.name:'').join('.');
        if(!choices.has(id))choices.set(id,{id,label,path:next,type});
      }else visit(field,next);
    }
  }
  for(const record of collection(repeaterId))visit(record,[]);
  return [...choices.values()].sort((a,b)=>a.label.localeCompare(b.label));
}
function SelectedItemFieldPicker({catalog,repeaterId,binding,contextSource,onChange}:{catalog:Catalog|null;repeaterId:string;binding:components['schemas']['DataBinding'];contextSource:boolean;onChange(b:components['schemas']['DataBinding']):void}){
  const [fields,setFields]=useState<FieldChoice[]>([]);
  const repeater=catalog?.nodes.find(n=>n.id===repeaterId)?.repeater;
  useEffect(()=>{
    setFields([]);
    if(!catalog?.readDatasetFixture||!repeater)return;
    const abort=new AbortController();
    void catalog.readDatasetFixture(repeater.datasetId,abort.signal).then(fixture=>{
      if(!abort.signal.aborted)setFields(discoverFields(catalog,repeaterId,fixture,true));
    }).catch(()=>{});
    return()=>abort.abort();
  },[catalog,repeater,repeaterId]);
  return <div className="behavior-expression-child">
    {!contextSource&&(binding.operation??0)===0&&<><select aria-label={translate("Selected field")} value={fields.some(f=>f.id===JSON.stringify(binding.path))?JSON.stringify(binding.path):''} onChange={e=>{
      const field=fields.find(f=>f.id===e.target.value);if(field)onChange({...binding,path:field.path,expectedType:field.type===0?3:field.type===1?1:2});
    }}><option value="">{translate("Choose field or edit path")}</option>{fields.map(f=><option key={f.id} value={f.id}>{f.label} · {valueTypes[f.type]}</option>)}</select>
    <select aria-label={translate("Selected field type")} value={binding.expectedType??1} onChange={e=>onChange({...binding,expectedType:Number(e.target.value)})}><option value={1}>{translate("String")}</option><option value={2}>{translate("Number")}</option><option value={3}>{translate("Boolean")}</option></select></>}
    {binding.path.map((part,i)=>{
      const set=(p:Path)=>onChange({...binding,path:binding.path.map((old,j)=>j===i?p:old)});
      return <div key={i}><select aria-label={translate("Selected path segment type")} value={part.type??'property'} onChange={e=>set(e.target.value==='index'?{type:'index',index:0}:{type:'property',name:''})}><option value="property">{translate("property")}</option><option value="index">{translate("index")}</option></select>
        {part.type==='index'?<input aria-label={translate("Selected index")} type="number" min={0} value={part.index} onChange={e=>set({type:'index',index:Number(e.target.value)})}/>:<input aria-label={translate("Selected property")} value={part.type==='property'?part.name:''} onChange={e=>set({type:'property',name:e.target.value})}/>}
        <Button type="button" onClick={()=>onChange({...binding,path:binding.path.filter((_,j)=>i!==j)})}>−</Button></div>;
    })}
    <Button type="button" disabled={binding.path.length>=32} onClick={()=>onChange({...binding,path:[...binding.path,{type:'property',name:''}]})}>{translate("+ Selected path")}</Button>
  </div>;
}
function CollectionMutationFields({action,onChange,catalog,eventNode}:{action:ActionDraft;onChange(a:ActionDraft):void;catalog:Catalog|null;eventNode?:string}){
  const [fields,setFields]=useState<FieldChoice[]>([]),[error,setError]=useState('');
  const repeater=catalog?.nodes.find(n=>n.id===action.repeaterId)?.repeater;
  useEffect(()=>{
    setFields([]);setError('');
    if(!catalog?.readDatasetFixture||!repeater||!action.repeaterId)return;
    const abort=new AbortController();
    void catalog.readDatasetFixture(repeater.datasetId,abort.signal).then(fixture=>{
      if(!abort.signal.aborted)setFields(discoverFields(catalog,action.repeaterId!,fixture,action.operation===20));
    }).catch(()=>{if(!abort.signal.aborted)setError(translate("Could not inspect fixture fields; enter the typed property path."));});
    return()=>abort.abort();
  },[catalog,repeater,action.repeaterId,action.operation]);
  const changes=action.changes??[];
  const set=(index:number,change:FieldExpression)=>onChange({...action,changes:changes.map((old,j)=>j===index?change:old)});
  return <div className="behavior-expression-child">
    <strong>{translate("Field changes")}</strong>
    {error&&<small role="status">{error}</small>}
    {action.operation===20&&<small>{translate("Omit the stable key field to generate it automatically.")}</small>}
    {changes.map((change,i)=>{
      const known=fields.find(field=>field.id===JSON.stringify(change.path));
      const expected=known?.type??expressionType(change.expression,catalog,eventNode)??1;
      return <div key={i} className="behavior-nested-action">
        <label>{translate("Field ")}{i+1}<select aria-label={translate("Field ")+(i+1)} value={known?.id??''} onChange={event=>{
          const field=fields.find(f=>f.id===event.target.value);
          if(field)set(i,{path:field.path,expression:literal(field.type)});
        }}><option value="">{translate("Custom property path")}</option>{fields.map(field=><option key={field.id} value={field.id}>{field.label} · {valueTypes[field.type]}</option>)}</select></label>
        {!known&&<>{change.path.map((part,j)=><div key={j}><input aria-label={translate("Field path ")+(j+1)} value={part.type==='property'?part.name:''} onChange={e=>set(i,{...change,path:change.path.map((old,k)=>k===j?{type:'property',name:e.target.value}:old)})}/><Button type="button" onClick={()=>set(i,{...change,path:change.path.filter((_,k)=>k!==j)})}>−</Button></div>)}<Button type="button" disabled={change.path.length>=32} onClick={()=>set(i,{...change,path:[...change.path,{type:'property',name:''}]})}>{translate("+ Property")}</Button></>}
        <ExpressionEditor value={change.expression} expected={expected} catalog={catalog} eventNode={eventNode} onChange={expression=>set(i,{...change,expression})}/>
        {known&&expressionType(change.expression,catalog,eventNode)!==undefined&&expressionType(change.expression,catalog,eventNode)!==expected&&<small role="alert">{translate("Field value type mismatch.")}</small>}
        <Button type="button" onClick={()=>onChange({...action,changes:changes.filter((_,j)=>j!==i)})}>{translate("Remove field")}</Button>
      </div>;
    })}
    <Button type="button" disabled={changes.length>=100} onClick={()=>onChange({...action,changes:[...changes,{path:[{type:'property',name:''}],expression:literal(1)}]})}>{translate("+ Add field change")}</Button>
  </div>;
}
export function ComputedControlValueEditor({action,onChange,catalog,eventNode}:{action:ActionDraft;onChange(a:ActionDraft):void;catalog:Catalog|null;eventNode?:string}){
  const expected=controlType(catalog?.nodes.find(n=>n.id===action.nodeId)?.kind??'')??1;
  return <><label>{translate("Use expression ")}<input type="checkbox" checked={!!action.expression} onChange={e=>onChange({...action,value:e.target.checked?null:'',expression:e.target.checked?literal(expected):undefined})}/></label>
    {action.expression&&<ExpressionEditor catalog={catalog} eventNode={eventNode} expected={expected} value={action.expression} onChange={expression=>onChange({...action,expression,value:null})}/>}</>;
}

export function BehaviorActionEditor({action,onChange,catalog,sourceScreenId,eventNode,depth=1}:{action:ActionDraft;onChange(a:ActionDraft):void;catalog:Catalog|null;sourceScreenId:string;eventNode?:string;depth?:number}){
  const variable=catalog?.variables?.find(v=>v.id===action.variableId);
  const branch=(label:string,actions:ActionDraft[],set:(actions:ActionDraft[])=>void)=><div className="behavior-expression-child">
    <strong>{translate(label)}</strong>
    {actions.map((a,i)=><div key={i} className="behavior-nested-action">
      <select aria-label={translate(label==="Then"?"Then action {0}":"Else action {0}",i+1)} value={a.type} onChange={e=>set(actions.map((old,j)=>j===i?emptyAction(e.target.value):old))}>
        <option value="">{translate("Select action")}</option>{Object.entries(actionLabels).filter(([kind])=>kind!=='if'||depth<7).map(([kind,name])=><option key={kind} value={kind}>{name}</option>)}
      </select>
      <Button type="button" disabled={i===0} onClick={()=>set(actions.map((old,j)=>j===i-1?a:j===i?actions[i-1]!:old))}>↑</Button>
      <Button type="button" disabled={i===actions.length-1} onClick={()=>set(actions.map((old,j)=>j===i+1?a:j===i?actions[i+1]!:old))}>↓</Button>
      <Button type="button" onClick={()=>set(actions.filter((_,j)=>i!==j))}>−</Button>
      <BehaviorActionEditor action={a} onChange={next=>set(actions.map((old,j)=>i===j?next:old))} catalog={catalog} sourceScreenId={sourceScreenId} eventNode={eventNode} depth={depth+1}/>
    </div>)}
    <Button type="button" disabled={actions.length>=32} onClick={()=>set([...actions,emptyAction('')])}>+ {translate(label)}</Button>
  </div>;
  switch(action.type){
    case 'collectionAction':return <>
      {choice((catalog?.nodes??[]).filter(n=>n.repeater?.itemKey||n.id===action.repeaterId),action.repeaterId??'',repeaterId=>onChange({...action,repeaterId}),'Target repeater')}
      <label>{translate("Operation ")}<select value={action.operation??1} onChange={e=>{const operation=Number(e.target.value);onChange({type:'collectionAction',repeaterId:action.repeaterId,operation,...(operation===0?{view:{}}:operation===3?{sort:[]}:operation===10?{scope:0}:[2,4,7].includes(operation)?{expression:literal(operation===2?1:2)}:operation===19?{target:0,changes:[]}:operation===20?{changes:[]}:operation===21?{target:0}:operation===22?{target:0,destinationRepeaterId:action.repeaterId}:{})});}}>{[translate("Set view"),translate("Reset view"),translate("Set search"),translate("Set sort"),translate("Set page"),translate("Next page"),translate("Previous page"),translate("Set page size"),translate("Select item"),translate("Toggle item"),translate("Select all"),translate("Clear selection"),translate("Expand group"),translate("Collapse group"),translate("Toggle group"),translate("Expand all groups"),translate("Collapse all groups"),translate("Select group"),translate("Clear group selection"),translate("Update item"),translate("Insert item"),translate("Remove item"),translate("Move item"),'Reset dataset'].map((name,i)=><option key={i} value={i}>{translate(name)}</option>)}</select></label>
      {[2,4,7].includes(action.operation??-1)&&<ExpressionEditor catalog={catalog} eventNode={eventNode} expected={action.operation===2?1:2} value={action.expression??literal(action.operation===2?1:2)} onChange={expression=>onChange({...action,expression})}/>}
      {[8,9,12,13,14,17,18].includes(action.operation??-1)&&<><label>{translate("Use current item/group ")}<input type="checkbox" checked={!action.expression} onChange={e=>onChange({...action,expression:e.target.checked?undefined:literal(1)})}/></label>{action.expression&&<ExpressionEditor catalog={catalog} eventNode={eventNode} expected={1} value={action.expression} onChange={expression=>onChange({...action,expression})}/>}</>}
      {[10,11].includes(action.operation??-1)&&<label>{translate("Scope ")}<select value={action.scope??2} onChange={e=>onChange({...action,scope:Number(e.target.value)})}>{['Visible page','Filtered','All'].map((name,i)=><option key={i} value={i}>{translate(name)}</option>)}</select></label>}
      {[19,21,22].includes(action.operation??-1)&&<><label>{translate("Target ")}<select value={action.target??0} onChange={e=>{const target=Number(e.target.value);onChange({...action,target,expression:target===1?literal(1):undefined});}}>{['Current item','Explicit stable key','Selected items','Captured overlay item'].map((name,i)=>i===2&&action.operation===22?null:<option key={i} value={i}>{translate(name)}</option>)}</select></label>{action.target===1&&<ExpressionEditor catalog={catalog} expected={1} value={action.expression??literal(1)} onChange={expression=>onChange({...action,expression})}/>}</>}
      {[19,20].includes(action.operation??-1)&&<CollectionMutationFields action={action} onChange={onChange} catalog={catalog} eventNode={eventNode}/>}
      {action.operation===22&&<>{choice((catalog?.nodes??[]).filter(n=>n.repeater?.itemKey||n.id===action.destinationRepeaterId),action.destinationRepeaterId??'',destinationRepeaterId=>onChange({...action,destinationRepeaterId}),'Destination repeater')}
        <label>{translate("Specify destination parent ")}<input type="checkbox" checked={!!action.destinationParentKey} onChange={e=>onChange({...action,destinationParentKey:e.target.checked?literal(1):undefined})}/></label>{action.destinationParentKey&&<ExpressionEditor catalog={catalog} expected={1} value={action.destinationParentKey} onChange={destinationParentKey=>onChange({...action,destinationParentKey})}/>}
        <label>{translate("Insert before stable key ")}<input type="checkbox" checked={!!action.beforeKey} onChange={e=>onChange({...action,beforeKey:e.target.checked?literal(1):undefined})}/></label>{action.beforeKey&&<ExpressionEditor catalog={catalog} expected={1} value={action.beforeKey} onChange={beforeKey=>onChange({...action,beforeKey})}/>}</>}
      {action.operation===0&&<small>{translate("Full view configuration is authored through the collection API.")}</small>}
      {action.operation===3&&<small>{translate("Sort fields are authored through the collection API; an empty list clears sorting.")}</small>}
    </>;
    case 'setVariable':case 'resetVariable':return <>
      {choice((catalog?.variables??[]).map(v=>({id:v.id,label:v.name+' · '+valueTypes[v.type]})),action.variableId??'',id=>onChange({...action,variableId:id,...(action.type==='setVariable'?{expression:literal(catalog?.variables?.find(v=>v.id===id)?.type??0)}:{})}),'Target variable')}
      {action.type==='setVariable'&&<ExpressionEditor catalog={catalog} eventNode={eventNode} expected={variable?.type??0} value={action.expression??literal(variable?.type??0)} onChange={expression=>onChange({...action,expression})}/>}
    </>;
    case 'if':return depth<=8?<><ExpressionEditor catalog={catalog} eventNode={eventNode} expected={0} value={action.condition??literal()} onChange={condition=>onChange({...action,condition})}/>
      {branch('Then',action.thenActions??[],thenActions=>onChange({...action,thenActions}))}{branch('Else',action.elseActions??[],elseActions=>onChange({...action,elseActions}))}</>:null;
    case 'navigate':case 'openOverlay':return <>{choice(catalog?.screens??[],action.screenId??'',screenId=>onChange({...action,screenId}),translate("Target screen"))}{action.type==='openOverlay'&&<OverlayConfigurationEditor value={action.configuration} onChange={configuration=>onChange({...action,configuration})} anchors={catalog?.nodes.filter(n=>n.screenId===sourceScreenId)??[]} colorTokens={catalog?.colorTokens??[]}/>}</>;
    case 'showVariant':return choice([{id:'__null__',label:translate("Base")},...(catalog?.variants??[])],action.variantId===null?'__null__':action.variantId??'',variantId=>onChange({...action,variantId:variantId==='__null__'?null:variantId||undefined}),'Variant');
    case 'selectDataset':return <>{choice([{id:'__null__',label:translate("No dataset")},...(catalog?.datasets??[])],action.datasetId===null?'__null__':action.datasetId??'',datasetId=>onChange({...action,datasetId:datasetId==='__null__'?null:datasetId||undefined}),'Dataset')}<OpenDatasetButton id={action.datasetId}/></>;
    case 'resetControlValue':return choice((catalog?.nodes??[]).filter(n=>['TextInput','NumericInput','Checkbox','Switch','Slider','Select','ComboBox','DatePicker','TimePicker','ColorPicker'].includes(n.kind)),action.nodeId??'',nodeId=>onChange({...action,nodeId}),translate("Target control"));
    case 'setDemoValue':return <>{choice((catalog?.nodes??[]).filter(n=>controlType(n.kind)!==undefined),action.nodeId??'',nodeId=>onChange({...action,nodeId}),translate("Target control"))}<ComputedControlValueEditor action={action} onChange={onChange} catalog={catalog} eventNode={eventNode}/>{!action.expression&&<><label>{translate("Null ")}<input type="checkbox" checked={action.value===null} onChange={e=>onChange({...action,value:e.target.checked?null:''})}/></label>{action.value!==null&&<input aria-label={translate("Demo value")} type={catalog?.nodes.find(n=>n.id===action.nodeId)?.properties?.inputType?.value==='Password'?'password':'text'} value={action.value??''} onChange={e=>onChange({...action,value:e.target.value})}/>}</>}</>;
    default:return null;
  }
}
