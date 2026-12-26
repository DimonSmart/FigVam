import { t as translate } from "../../i18n/language";
import { useEffect,useState } from 'react';
import { schemaPaths, valueAt, parseFixture, type Json } from '../datasets/dataset-values';
import { Button } from '../../ui/Button';
import { errorMessage,page,requiredRecord } from '../../api/decode';
import type { ApiClient } from '../../api/api-client';
import type { components } from '../../api/schema.generated';
import type { CanvasKind,CanvasNode } from '../../canvas/canvas-model';
import type { NodeEdit } from './node-command';
type S=components['schemas'];type Repeater=S['NodeRepeater'];type Binding=S['DataBinding'];type View=S['CollectionView'];
export interface RepeaterInspectorProps{node:CanvasNode;nodes:ReadonlyMap<string,CanvasNode>;kinds:ReadonlyMap<string,CanvasKind>;documentId:string;revision:number;snapshotKey:string;request:ApiClient;blocked:boolean;openDataset?(id:string):void;openTemplate?(id:string,sample?:number):void;apply(operations:NodeEdit[]):boolean}
const pathText=(binding?:Binding|null)=>JSON.stringify(binding?.path??[]);
function path(value:string,type:number):Binding{
  const path=JSON.parse(value);
  if(!Array.isArray(path)||path.length>32||path.some(p=>!p||!(p.type==='property'&&typeof p.name==='string'&&p.name.length>0||p.type==='index'&&Number.isInteger(p.index)&&p.index>=0)))throw Error(translate("Use typed property/index path segments."));
  return {path,expectedType:type,operation:0};
}
export function RepeaterInspector(p:RepeaterInspectorProps){
  const children=[...p.nodes.values()].filter(n=>n.parentId===p.node.id);
  const old=p.node.repeater;
  const [opened,setOpened]=useState(false),[bindingsOpened,setBindingsOpened]=useState(false);
  const [datasets,setDatasets]=useState<{id:string;name:string}[]>([]),[error,setError]=useState('');
  const [dataset,setDataset]=useState(old?.datasetId??''),[template,setTemplate]=useState(old?.templateNodeId??children[0]?.id??''),[empty,setEmpty]=useState(old?.emptyViewNodeId??children[1]?.id??'');
  const [groupHeader,setGroupHeader]=useState(old?.groupHeaderTemplateNodeId??(children.length===3?children[2]?.id??'':''));
  const [items,setItems]=useState(pathText(old?.items)),[key,setKey]=useState(old?.itemKey??''),[parent,setParent]=useState(old?.useParentItem??false);
  const [view,setView]=useState(!!old?.view),[search,setSearch]=useState(old?.view?.searchText??''),[fields,setFields]=useState(JSON.stringify(old?.view?.searchFields??[])),[sort,setSort]=useState(JSON.stringify(old?.view?.sort??[])),[filter,setFilter]=useState(JSON.stringify(old?.view?.filter??null)),[group,setGroup]=useState(JSON.stringify(old?.view?.groupBy??null));
  const [size,setSize]=useState(old?.view?.pageSize==null?'':String(old.view.pageSize)),[initialPage,setInitialPage]=useState(String(Number(old?.view?.pageIndex??0)+1)),[selection,setSelection]=useState(old?.view?.selection??0),[bindings,setBindings]=useState(JSON.stringify(old?.bindings??[],null,2));
  const [targetId,setTargetId]=useState(''),[targetProperty,setTargetProperty]=useState(''),[field,setField]=useState('[]'),[expected,setExpected]=useState<number|null>(null);
  const templateNodes=[...p.nodes.values()].filter(node=>{
    const seen=new Set<string>();let id:string|undefined=node.id;
    while(id&&!seen.has(id)){if(id===template)return true;seen.add(id);id=p.nodes.get(id)?.parentId;}
    return false;
  });
  const selectedNode=templateNodes.find(n=>n.id===targetId)??templateNodes[0];
  const bindable=Object.entries(p.kinds.get(selectedNode?.kind??'')?.properties??{}).filter(([,d])=>!!d?.dataBindingExpectedTypes?.length);
  const selectedProperty=bindable.find(([name])=>name===targetProperty)??bindable[0];
  const definition=selectedProperty?.[1];
  const supported=definition?.dataBindingExpectedTypes??[];
  const outputType=expected!==null&&supported.includes(expected)?expected:supported[0];
  const typeNames:Record<number,string>={1:'String',2:'Number',3:'Boolean',4:'Object'};
  const addBinding=()=>{
    try{
      if(!selectedNode||!selectedProperty||outputType===undefined)throw Error(translate("Choose a compatible target property."));
      const current:unknown=JSON.parse(bindings);
      if(!Array.isArray(current))throw Error(translate("Bindings must be an array."));
      const binding:S['RepeaterItemBinding']={nodeId:selectedNode.id,property:selectedProperty[0],binding:path(field,outputType)};
      const next=current.filter(b=>b?.nodeId!==binding.nodeId||b?.property!==binding.property);
      setBindings(JSON.stringify([...next,binding],null,2));setError('');
    }catch(e){setError(errorMessage(e));}
  };
  const [fixture,setFixture]=useState<Json|undefined>(undefined);
  const [sample,setSample]=useState(0),[evaluation,setEvaluation]=useState<S['RepeaterEvaluationResponse']|null>(null);
  const base='/api/v1/documents/'+encodeURIComponent(p.documentId);
  useEffect(()=>{
    if(!opened||!old&&children.length!==2&&children.length!==3)return;
    const abort=new AbortController();let cancelled=false;
    async function load(){const result:{id:string;name:string}[]=[];let offset=0;
      do{const response=page(await p.request(base+'/datasets?'+new URLSearchParams({revision:String(p.revision),offset:String(offset),limit:'100'}),{},abort.signal),v=>requiredRecord(v) as unknown as {id:string;name:string});
        result.push(...response.items);offset+=response.items.length;if(offset>=response.total||response.items.length===0)break;
      }while(!abort.signal.aborted);
      if(!cancelled)setDatasets(result);
    }
    void load().catch(e=>{if(!cancelled)setError(errorMessage(e));});
    return()=>{cancelled=true;abort.abort();};
  },[p.documentId,p.revision,p.request,!!old,children.length,opened]);
  useEffect(()=>{
    setFixture(undefined);if(!opened||!dataset||parent)return;
    const abort=new AbortController();void p.request(base+'/datasets/'+encodeURIComponent(dataset)+'/fixture?revision='+p.revision,{},abort.signal).then(result=>{const parsed=parseFixture(String(requiredRecord(result).fixtureJson));if(!abort.signal.aborted&&parsed.valid)setFixture(parsed.value);}).catch(e=>{if(!abort.signal.aborted)setError(errorMessage(e));});
    return()=>abort.abort();
  },[opened,dataset,parent,p.documentId,p.revision,p.request]);
  let recordSet:Json|undefined;try{if(fixture!==undefined)recordSet=valueAt(fixture,JSON.parse(items));}catch{/* incomplete path */}
  const arrayPaths=fixture===undefined?[]:schemaPaths([fixture]).filter(p=>p.types.includes('array'));
  const fieldPaths=Array.isArray(recordSet)?schemaPaths(recordSet):[];
  useEffect(()=>{
    if(!opened||!old||old.useParentItem){setEvaluation(null);return;}
    const abort=new AbortController();
    void p.request(base+'/nodes/'+encodeURIComponent(p.node.id)+'/repeater?'+new URLSearchParams({revision:String(p.revision),offset:String(sample),limit:'1'}),{},abort.signal).then(result=>{
      if(!abort.signal.aborted)setEvaluation(requiredRecord(result) as unknown as S['RepeaterEvaluationResponse']);
    }).catch(e=>{if(!abort.signal.aborted)setError(errorMessage(e));});
    return()=>abort.abort();
  },[p.documentId,p.node.id,p.revision,p.request,sample,!!old,old?.useParentItem,opened]);
  if(!old&&children.length!==2&&children.length!==3)return null;
  const save=(clear=false)=>{
    try{
      const config:Repeater|null=clear?null:{...old,datasetId:dataset,templateNodeId:template,emptyViewNodeId:empty,groupHeaderTemplateNodeId:groupHeader||null,items:old&&items===pathText(old.items)?old.items:path(items,5),itemKey:key.trim()?key:null,useParentItem:parent,bindings:JSON.parse(bindings),
        view:view?{...old?.view,searchText:search===(old?.view?.searchText??'')?old?.view?.searchText??null:search,searchFields:JSON.parse(fields),sort:JSON.parse(sort),filter:JSON.parse(filter),groupBy:JSON.parse(group),pageIndex:size?Number(initialPage)-1:0,pageSize:size?Number(size):null,selection} as View:null};
      if(config&&(!dataset||template===empty||!template||!empty||view&&!key.trim()||size&&(Number(size)<1||Number(size)>1000||!Number.isInteger(Number(size)))))throw Error(translate("Choose a dataset, distinct template and empty view, stable item key for a view, and page size 1–1000."));
      if(config?.view&&size&&(!Number.isInteger(Number(initialPage))||Number(initialPage)<1||Number(initialPage)>2147483648))throw Error(translate("Choose a positive initial page number."));
      if(config&&groupHeader&&(!view||!config.view?.groupBy||!key.trim()||groupHeader===template||groupHeader===empty))
        throw Error('A group header requires a distinct child template, stable item key and group binding.');
      if(config&&children.length!==(groupHeader?3:2))throw Error(translate("The repeater must exclusively own its two or three distinct templates."));
      if(!p.apply([{action:'set-node-repeater',nodeId:p.node.id,repeater:config}]))throw Error(translate("Finish pending edits first."));
      setError('');
    }catch(e){setError(errorMessage(e));}
  };
  return <div>{old&&<div className="design-collection-actions"><Button onClick={()=>p.openTemplate?.(old.templateNodeId, sample)} disabled={!p.openTemplate}>{translate("Edit template")}</Button><Button onClick={()=>p.openDataset?.(old.datasetId)} disabled={!p.openDataset}>{translate("Edit data")}</Button><Button onClick={()=>{setOpened(true);setBindingsOpened(true);}}>{translate("Edit bindings")}</Button></div>}<details open={opened} onToggle={e=>setOpened(e.currentTarget.open)}><summary>{translate("Collection / Repeater")}</summary>{opened&&<>{p.openDataset&&<Button disabled={!datasets.some(d=>d.id===dataset)} onClick={()=>p.openDataset?.(dataset)}>{translate("Open dataset")}</Button>}<fieldset disabled={p.blocked}>
    <label>{translate("Dataset ")}<select value={dataset} onChange={e=>setDataset(e.target.value)}><option value="">{translate("Choose dataset")}</option>{datasets.map(d=><option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
    <label><input type="checkbox" checked={parent} onChange={e=>setParent(e.target.checked)}/>{translate(" Read array from parent record")}</label>
    <label>{translate("Array path ")}<input value={items} onChange={e=>setItems(e.target.value)} placeholder='[{"type":"property","name":"items"}]'/></label>
    {!!arrayPaths.length&&<label>{translate("Choose array ")}<select value={items} onChange={e=>setItems(e.target.value)}><option value="">{translate("Choose path")}</option>{arrayPaths.map(p=><option key={JSON.stringify(p.path)} value={JSON.stringify(p.path)}>{p.label}</option>)}</select></label>}
    <label>{translate("Stable key field ")}<input maxLength={256} value={key} onChange={e=>setKey(e.target.value)}/></label>
    <label>{translate("Template ")}<select value={template} onChange={e=>setTemplate(e.target.value)}>{children.map(n=><option key={n.id} value={n.id}>{n.name??n.kind}</option>)}</select></label>
    <label>{translate("Empty view ")}<select value={empty} onChange={e=>setEmpty(e.target.value)}>{children.map(n=><option key={n.id} value={n.id}>{n.name??n.kind}</option>)}</select></label>
    <label>{translate("Group header template ")}<select value={groupHeader} onChange={e=>setGroupHeader(e.target.value)}><option value="">{translate("None")}</option>{children.map(n=><option key={n.id} value={n.id} disabled={n.id===template||n.id===empty}>{n.name??n.kind}</option>)}</select></label>
    <details open={bindingsOpened} onToggle={e=>setBindingsOpened(e.currentTarget.open)}><summary>{translate("Item bindings")}</summary>
      <label>{translate("Target node ")}<select value={selectedNode?.id??''} onChange={e=>{setTargetId(e.target.value);setTargetProperty('');setExpected(null);}}>
        {templateNodes.map(n=><option key={n.id} value={n.id}>{n.name??n.kind} · {n.kind}</option>)}
      </select></label>
      <label>{translate("Target property ")}<select value={selectedProperty?.[0]??''} onChange={e=>{setTargetProperty(e.target.value);setExpected(null);}}>
        {bindable.map(([name])=><option key={name} value={name}>{name}</option>)}
      </select></label>
      <label>{translate("Dataset field path ")}<input value={field} onChange={e=>setField(e.target.value)} placeholder='[{"type":"property","name":"image"}]'/></label>
      {!!fieldPaths.length&&<label>{translate("Choose field ")}<select value={field} onChange={e=>setField(e.target.value)}><option value="">{translate("Choose path")}</option>{fieldPaths.map(p=><option key={JSON.stringify(p.path)} value={JSON.stringify(p.path)}>{p.label} · {p.types.join(' | ')}</option>)}</select></label>}
      <label>{translate("Compatible JSON type ")}<select value={outputType??''} onChange={e=>setExpected(Number(e.target.value))}>
        {supported.map(type=><option key={type} value={type}>{typeNames[type]??String(type)}</option>)}
      </select></label>
      {definition&&<small>{translate("Target: ")}{definition.type}. {definition.enumValues?.length?translate("Allowed: ")+definition.enumValues.join(', ')+'. ':''}
        {definition.type==='Asset'?translate("Object: {assetId: UUID}. "):definition.type==='Color'?translate("Color: #RRGGBB[AA] or {red, green, blue, alpha?}. "):definition.type==='StyleReference'?translate("Object: {styleId: UUID}. "):''}
        {definition.tokenType!=null?translate("Compatible token: {tokenId: UUID}. "):''}{translate("Fallback: original template value.")}</small>}
      <Button type="button" disabled={!selectedProperty||outputType===undefined} onClick={addBinding}>{translate("Add / replace binding")}</Button>
      <label>{translate("Typed bindings JSON ")}<textarea rows={5} value={bindings} onChange={e=>setBindings(e.target.value)}/></label>
      <small>{translate("Apply collection to save. A failed record binding preserves the template property.")}</small></details>
    <label><input type="checkbox" checked={view} onChange={e=>setView(e.target.checked)}/>{translate(" Collection view")}</label>
    {view&&<><label>{translate("Search ")}<input value={search} maxLength={256} onChange={e=>setSearch(e.target.value)}/></label>
    <label>{translate("Search fields (typed bindings) ")}<textarea rows={2} value={fields} onChange={e=>setFields(e.target.value)}/></label>
    <label>{translate("Page size ")}<input type="number" min={1} max={1000} value={size} onChange={e=>setSize(e.target.value)}/></label>
    <label>{translate("Initial page ")}<input type="number" min={1} max={2147483648} disabled={!size} value={size?initialPage:'1'} onChange={e=>setInitialPage(e.target.value)}/></label>
    <label>{translate("Selection ")}<select value={selection} onChange={e=>setSelection(Number(e.target.value))}><option value={0}>{translate("None")}</option><option value={1}>{translate("Single")}</option><option value={2}>{translate("Multiple")}</option></select></label>
    <details><summary>{translate("Filter, sort and group")}</summary><label>{translate("Boolean expression ")}<textarea rows={3} value={filter} onChange={e=>setFilter(e.target.value)}/></label>
    <label>{translate("Sort descriptors ")}<textarea rows={3} value={sort} onChange={e=>setSort(e.target.value)}/></label><label>{translate("Group binding ")}<textarea rows={2} value={group} onChange={e=>setGroup(e.target.value)}/></label></details></>}
    <Button type="button" onClick={()=>save()}>{translate("Apply collection")}</Button>{old&&<Button type="button" onClick={()=>save(true)}>{translate("Remove collection")}</Button>}
    {evaluation&&<details><summary>{translate("Design record · ")}{Number(evaluation.total)}{translate(" visible / ")}{String(evaluation.filteredCount??evaluation.total)}{translate(" filtered")}</summary>
      {evaluation.diagnostic?<p role="alert">{evaluation.diagnostic.message}</p>:<><label>{translate("Record ")}<input type="number" min={1} max={Math.max(1,Number(evaluation.total))} value={sample+1} onChange={e=>setSample(Math.min(999,Math.max(0,Math.floor(Number(e.target.value)||1)-1)))}/></label>{old&&<Button onClick={()=>p.openTemplate?.(old.templateNodeId,sample)} disabled={!p.openTemplate}>{translate("Preview record in template")}</Button>}<pre>{JSON.stringify({key:evaluation.itemKeys?.[0],bindings:evaluation.items?.[0]??[],diagnostics:evaluation.itemDiagnostics??[]},null,2)}</pre></>}
    </details>}
    {error&&<p role="alert">{error}</p>}
  </fieldset></>}</details></div>;
}
