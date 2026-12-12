import { useEffect,useState } from 'react';
import type { NodeEdit } from './node-command';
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
  node:CanvasNode;nodes:ReadonlyMap<string,CanvasNode>;properties:PropertyDefinitions;
  documentId:string;revision:number;request:ApiClient;blocked:boolean;apply?(operations:NodeEdit[]):boolean;submit(operation:DocumentCommandOperation):boolean;
}
function numericEnum(value:string|number|null|undefined, names:readonly string[]):number|undefined {
  if(typeof value==='number')return value;
  if(typeof value!=='string')return undefined;
  const index=names.indexOf(value);return index>=0?index:undefined;
}
function candidate(p:ComponentSourceProps,key:string):AddParameter|null {
  const definition=p.properties[key],v=p.node.properties[key]??definition?.defaultValue;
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
function ValueEditor({parameter,value,save,clear,resources,source,bindings,allowExplicitOverride=false}:{parameter:Parameter;value:Value;save(value:Value):void;clear?:()=>void;resources:PropertyModel;source:string;bindings:readonly string[];allowExplicitOverride?:boolean}){
  const [input,setInput]=useState(raw(value));
  useEffect(()=>setInput(raw(value)),[value]);
  const options=parameter.type===2?[{id:'false',name:'false'},{id:'true',name:'true'}]:
    parameter.type===5?(parameter.enumValues??[]).map(v=>({id:v,name:v})):
    parameter.type===1?[...resources.assets.values()].filter(a=>a.width>0&&a.height>0).map((a,i)=>({id:a.id,name:`Изображение ${i+1} · ${a.contentType?.split('/')[1]?.toUpperCase()??'Image'} ${a.width} × ${a.height}`})):
    parameter.type===4?[...resources.tokens.values()].filter(t=>numericEnum(t.type,tokenTypes)===parameter.tokenType&&(numericEnum(t.category,tokenCategories)??null)===(parameter.tokenCategory??null)).map(t=>({id:t.id,name:t.name+' · '+tokenValueText(resolveTokenValue({type:'token',tokenId:t.id},resources.tokens,resources.theme).value)})):
    parameter.type===6?[...resources.styles?.values()??[]].filter(s=>s.type===parameter.styleType).map(s=>({id:s.id,name:s.name})):null;
  const next=parse(parameter,input);
  const token=parameter.type===4?resolveTokenValue({type:'token',tokenId:input},resources.tokens,resources.theme).value:null;
  const missing=options!==null&&!options.some(o=>o.id===input);
  return <div className="node-property"><label>{parameter.name} <small>{parameterTypes[parameter.type]} · {source}</small>
    {parameter.type===2?<input type="checkbox" checked={input==='true'} onChange={e=>setInput(String(e.target.checked))}/>:options?<select value={input} onChange={e=>setInput(e.target.value)}>{missing&&<option value={input} disabled>Значение недоступно</option>}{options.map(o=><option key={o.id} value={o.id}>{o.name}</option>)}</select>:
    <input type={parameter.type===3?'number':'text'} value={input} onChange={e=>setInput(e.target.value)}/>}
    </label>
    {token?.type==='color'&&<span className="component-color-sample" style={{background:tokenColorHex(token)}} aria-label={tokenValueText(token)}/>}
    {missing&&<small role="status">Выберите доступное совместимое значение.</small>}
    <Button type="button" disabled={!next||missing||raw(value)===input&&!allowExplicitOverride} onClick={()=>{if(next)save(next)}}>Применить</Button>{clear&&<Button type="button" onClick={clear}>Наследовать</Button>}
    <details><summary>Привязки ({bindings.length})</summary>{bindings.length?<ul>{bindings.map((binding,i)=><li key={i}>{binding}</li>)}</ul>:<small>Нет привязок</small>}</details>
    </div>;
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
    {contract.supportsOmitEmptyLabel&&role==='Label'&&<label><input type="checkbox" checked={metadata.omitEmptyLabel===true} onChange={e=>save({...metadata,omitEmptyLabel:e.target.checked})}/> Remove Label from layout when Text is empty</label>}
    {geometry&&operation!==undefined&&<fieldset><legend>Normalized geometry</legend>
      <p>{operation===0?'Position the center':'Fill from the beginning of the range'} · {geometry.contextField??'NormalizedValue'}</p>
      {!binding?<Button type="button" disabled={!references.length} onClick={()=>update({})}>Add geometry binding</Button>:<>
        <label>Reference <select value={binding.referenceNodeId} onChange={e=>update({referenceNodeId:e.target.value})}>{references.map(([id,r])=><option key={id} value={id}>{r}</option>)}</select></label>
        <label>Axis <select value={binding.axis} onChange={e=>update({axis:Number(e.target.value)})}>{geometry.axes.map(axis=><option key={axis} value={axis}>{['Horizontal','Vertical','Orientation'][axis]}</option>)}</select></label>
        <Button type="button" onClick={()=>save({...metadata,geometryBindings:bindings.filter(b=>b.targetNodeId!==node.id)})}>Remove geometry binding</Button>
      </>}
      {!references.length&&<p role="status">Assign a reference role first.</p>}
    </fieldset>}
    {geometry&&role==='ValueLabel'&&<label>Range label format <select value={format} onChange={e=>changeFormat(e.target.value)}>
      <option value="none">Ordinary component binding</option>
      {geometry.textFormats.includes(0)&&<><option value="number">Value (number)</option><option value="normalized">NormalizedValue (number)</option></>}
      {geometry.textFormats.includes(1)&&<option value="percent">NormalizedValue (percent)</option>}
    </select></label>}
  </>;
}

export function ComponentSourceEditor(p:ComponentSourceProps){
  const [open,setOpen]=useState(false),[definitions,setDefinitions]=useState<Definition[]>([]),[loaded,setLoaded]=useState(false),[error,setError]=useState('');
  const [contracts,setContracts]=useState<S['ControlTemplateContract'][]>([]);
  const [slotName,setSlotName]=useState('');
  const [resolved,setResolved]=useState<{key:string;parameters:NonNullable<S['ComponentResponse']['effectiveParameters']>}|null>(null);
  const [resolutionError,setResolutionError]=useState<{key:string;message:string}|null>(null);
  const [name,setName]=useState(p.node.name||p.node.kind),[property,setProperty]=useState(''),[parameterName,setParameterName]=useState(''),[variantName,setVariantName]=useState(''),[variantKind,setVariantKind]=useState(4),[baseVariant,setBaseVariant]=useState(''),[variantId,setVariantId]=useState('');
  useEffect(()=>{
    if(!open)return;
    const controller=new AbortController();let cancelled=false;setLoaded(false);setError('');
    async function load(){
      const items:Definition[]=[];let offset=0;
      do{
        const data=page(await p.request('/api/v1/documents/'+encodeURIComponent(p.documentId)+'/components?'+new URLSearchParams({revision:String(p.revision),limit:'100',offset:String(offset)}),{},controller.signal),v=>requiredRecord(v) as unknown as Definition);
        items.push(...data.items);offset+=data.items.length;if(offset>=data.total||!data.items.length)break;
      }while(!controller.signal.aborted);
      const profile=requiredRecord(await p.request('/api/v1/documents/'+encodeURIComponent(p.documentId)+'/profile?revision='+p.revision,{},controller.signal));
      if(!cancelled){setDefinitions(items);setContracts((profile.controlTemplates??[]) as S['ControlTemplateContract'][]);setLoaded(true);}
    }
    void load().catch(e=>{if(!cancelled)setError(errorMessage(e));});
    return()=>{cancelled=true;controller.abort();};
  },[open,p.documentId,p.revision,p.request]);
  let definition:Definition|undefined;
  const ancestors=new Set<string>();
  for(let n:CanvasNode|undefined=p.node;n&&!ancestors.has(n.id);n=p.nodes.get(n.parentId)){
    ancestors.add(n.id);definition??=definitions.find(d=>d.rootNodeId===n!.id);
  }
  const metadata=definition?.controlTemplate;
  const contract=contracts.find(c=>c.controlKind===metadata?.controlKind);
  const role=metadata?.roles[p.node.id]??'';
  const saveRoles=(next:S['ControlTemplateMetadata']|null)=>{if(definition&&!p.apply?.([{action:'set-control-template-roles',nodeId:definition.id,controlTemplateRoles:next}]))setError('Сначала завершите сохранение текущих изменений.');};
  const available=Object.keys(p.properties).filter(k=>candidate(p,k)&&!definition?.bindings?.some(b=>b.nodeId===p.node.id&&b.property===k)).sort();
  const selected=available.includes(property)?property:available[0]??'';
  const parameter=candidate(p,selected);
  const variant=definition?.variants.find(v=>v.id===variantId);
  const definitionId=definition?.id;
  const selectedVariantId=variant?.id;
  const resolutionKey=JSON.stringify([p.documentId,p.revision,definitionId,selectedVariantId]);
  useEffect(()=>{
    if(!open||!loaded||!definitionId||!selectedVariantId)return;
    const controller=new AbortController();
    const query=new URLSearchParams({revision:String(p.revision),variantId:selectedVariantId});
    void p.request('/api/v1/documents/'+encodeURIComponent(p.documentId)+'/components/'+encodeURIComponent(definitionId)+'?'+query,{},controller.signal)
      .then(raw=>{
        if(controller.signal.aborted)return;
        const response=requiredRecord(raw);
        if(response.revision!==p.revision||requiredRecord(response.component).id!==definitionId)throw new Error('Устаревшие значения параметров');
        setResolved({key:resolutionKey,parameters:requiredRecord(response.effectiveParameters) as NonNullable<S['ComponentResponse']['effectiveParameters']>});
        setResolutionError(null);
      }).catch(e=>{if(!controller.signal.aborted)setResolutionError({key:resolutionKey,message:errorMessage(e)});});
    return()=>controller.abort();
  },[open,loaded,definitionId,selectedVariantId,p.documentId,p.revision,p.request,resolutionKey]);
  const effective=resolved?.key===resolutionKey?resolved.parameters:null;
  const kindLabels=['Default','Hover','Disabled','Selected','Custom'];
  const blocked=p.blocked||!loaded;
  const submit=(op:DocumentCommandOperation)=>{if(!p.submit(op))setError('Сначала завершите сохранение текущих изменений.');else setError('');};
  return <details open={open} onToggle={e=>setOpen(e.currentTarget.open)}>
    <summary>Компонент / визуальный шаблон</summary>
    {open&&<fieldset disabled={blocked}><legend>Исходный компонент</legend>
      {!definition?<><label>Название <input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>
        <Button type="button" disabled={!name.trim()} onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-definition',{componentId:crypto.randomUUID(),rootNodeId:p.node.id,name:name.trim(),description:''}))}>Создать компонент из слоя</Button></>:<>
        <strong>{definition.name}</strong>
        <p>Редактирование исходного определения · {variant?.name??'Base'}</p>
        <fieldset><legend>Области содержимого ({definition.slots.length})</legend>
          {definition.slots.map(slot=><div key={slot.id}><strong>{slot.name}</strong> · {p.nodes.get(slot.containerNodeId)?.name||p.nodes.get(slot.containerNodeId)?.kind||'Контейнер недоступен'}{slot.containerNodeId===p.node.id&&' (выбранный слой)'}</div>)}
          {!definition.slots.some(s=>s.containerNodeId===p.node.id)&&(p.node.kind==='Frame'||p.node.kind==='Button'||p.node.canContainChildren===true)&&!variant&&<>
            <label>Имя области <input maxLength={256} value={slotName} onChange={e=>setSlotName(e.target.value)}/></label>
            <Button type="button" disabled={!slotName.trim()||definition.slots.some(s=>s.name===slotName.trim())} onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-slot',{definitionId:definition.id,slotId:crypto.randomUUID(),containerNodeId:p.node.id,name:slotName.trim()}))}>Сделать областью содержимого</Button>
          </>}
        </fieldset>
        <label>Control Template <select value={metadata?.controlKind??''} onChange={e=>saveRoles(e.target.value?{controlKind:e.target.value,roles:{}}:null)}>
          <option value="">Обычный компонент</option>{contracts.filter(c=>c.controlKind!=='TabControl').map(c=><option key={c.controlKind}>{c.controlKind}</option>)}</select></label>
        {contract&&metadata&&<><label>Control Role <select value={role} onChange={e=>{const roles={...metadata.roles};if(e.target.value)roles[p.node.id]=e.target.value;else delete roles[p.node.id];saveRoles({...metadata,roles,geometryBindings:metadata.geometryBindings?.filter(b=>b.targetNodeId!==p.node.id&&b.referenceNodeId!==p.node.id),textBindings:metadata.textBindings?.filter(b=>b.targetNodeId!==p.node.id),omitEmptyLabel:role==='Label'&&e.target.value!=='Label'?false:metadata.omitEmptyLabel});}}>
          <option value="">Декоративный слой</option>{contract.parts.map(part=><option key={part.name} disabled={(part.allowedKinds.length>0&&!part.allowedKinds.includes(p.node.kind))||Object.entries(metadata.roles).filter(([id,r])=>id!==p.node.id&&r===part.name).length>=Number(part.maximumCount)}>{part.name}{part.isFunctional===false?' (visual)':''}</option>)}</select></label>
          {contract.parts.filter(part=>Object.values(metadata.roles).filter(r=>r===part.name).length<Number(part.minimumCount)).map(part=><p key={part.name} role="status">Для полного шаблона требуется {part.name}</p>)}</>}
        {contract&&metadata&&<TemplateGeometryEditor definition={definition} contract={contract} node={p.node} save={saveRoles}/>}
        {contract?.contentSlots?.map(slot=><div key={slot.name}>
          <span>{slot.name}: {definition.slots.find(s=>s.name===slot.name)?.containerNodeId===p.node.id?'этот слой':definition.slots.some(s=>s.name===slot.name)?'назначен':'не назначен'}</span>
          {!definition.slots.some(s=>s.name===slot.name)&&(p.node.kind==='Frame'||p.node.kind==='Button'||p.node.canContainChildren===true)&&<Button type="button" onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-slot',{definitionId:definition.id,slotId:crypto.randomUUID(),containerNodeId:p.node.id,name:slot.name}))}>Назначить {slot.name}</Button>}
        </div>)}
        <p>Параметр связывает свойство выбранного слоя с оформлением экземпляров и вкладок. Цвет можно связать через цветовой токен.</p>
        <label>Свойство <select value={selected} onChange={e=>{setProperty(e.target.value);setParameterName('')}}>{available.map(k=><option key={k} value={k}>{propertyLabel(k)}</option>)}</select></label>
        <label>Имя параметра <input value={parameterName||selected} onChange={e=>setParameterName(e.target.value)} maxLength={256}/></label>
        <Button type="button" disabled={!parameter||!selected||!!variant} onClick={()=>{if(parameter)submit(createDocumentCommand(p.documentId,'add-component-parameter',{...parameter,definitionId:definition.id,parameterId:crypto.randomUUID(),nodeId:p.node.id,property:selected,name:parameterName.trim()||selected}))}}>Связать параметр</Button>
        <label>Вариант <select value={variant?.id??''} onChange={e=>setVariantId(e.target.value)}><option value="">Base</option>{definition.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>
        {variant&&!effective&&<p role={resolutionError?.key===resolutionKey?'alert':'status'}>{resolutionError?.key===resolutionKey?resolutionError.message:'Загрузка эффективных значений…'}</p>}
        <fieldset><legend>Публичные параметры ({definition.parameters.length})</legend>
        {definition.parameters.map(param=>{
          const inherited=effective?.[param.id];
          if(variant&&!inherited)return null;
          const local=!!variant&&Object.hasOwn(variant.parameterChanges,param.id);
          const source=!variant?'Base':local?'Переопределено':inherited?.variantId?'Унаследовано: '+(definition.variants.find(v=>v.id===inherited.variantId)?.name??'базовый вариант'):'Унаследовано: Base';
          const bindings=(definition.bindings??[]).filter(b=>b.parameterId===param.id).map(b=>(p.nodes.get(b.nodeId)?.name||p.nodes.get(b.nodeId)?.kind||'Недоступный слой')+' → '+propertyLabel(b.property));
          return <ValueEditor key={resolutionKey+param.id} parameter={param} value={inherited?.value??param.defaultValue} resources={p} source={source} bindings={bindings} allowExplicitOverride={!!variant&&!local}
          save={value=>submit(variant?createDocumentCommand(p.documentId,'set-component-variant-parameter-change',{definitionId:definition.id,variantId:variant.id,parameterId:param.id,value}):createDocumentCommand(p.documentId,'set-component-parameter-default',{definitionId:definition.id,parameterId:param.id,value}))}
          clear={local&&variant?()=>submit(createDocumentCommand(p.documentId,'remove-component-variant-parameter-change',{definitionId:definition.id,variantId:variant.id,parameterId:param.id})):undefined}/>;
        })}
        </fieldset>
        <label>Название нового варианта <input value={variantName} onChange={e=>setVariantName(e.target.value)} maxLength={256}/></label>
        <label>Тип <select value={variantKind} onChange={e=>setVariantKind(Number(e.target.value))}>{kindLabels.map((label,i)=><option key={i} value={i} disabled={i!==4&&definition.variants.some(v=>v.kind===i)}>{label}</option>)}</select></label>
        <label>Наследовать <select value={baseVariant} onChange={e=>setBaseVariant(e.target.value)}><option value="">Базовые значения</option>{definition.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>
        <Button type="button" disabled={!variantName.trim()||variantKind!==4&&definition.variants.some(v=>v.kind===variantKind)} onClick={()=>submit(createDocumentCommand(p.documentId,'add-component-variant',{definitionId:definition.id,variantId:crypto.randomUUID(),name:variantName.trim(),kind:variantKind,baseVariantId:baseVariant||null,parameterChanges:{}}))}>Создать вариант</Button>
      </>}
    </fieldset>}
    {error&&<p role="alert">{error}</p>}
  </details>;
}
