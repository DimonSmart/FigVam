import { useEffect,useState } from 'react';
import { Button } from '../../ui/Button';
import { errorMessage,page,requiredRecord } from '../../api/decode';
import type { ApiClient } from '../../api/api-client';
import type { components } from '../../api/schema.generated';
import type { CanvasNode } from '../../canvas/canvas-model';
import type { NodeEdit } from './node-command';
type S=components['schemas'];type Repeater=S['NodeRepeater'];type Binding=S['DataBinding'];type View=S['CollectionView'];
export interface RepeaterInspectorProps{node:CanvasNode;nodes:ReadonlyMap<string,CanvasNode>;documentId:string;revision:number;request:ApiClient;blocked:boolean;apply(operations:NodeEdit[]):boolean}
const pathText=(binding?:Binding|null)=>JSON.stringify(binding?.path??[]);
function path(value:string,type:number):Binding{
  const path=JSON.parse(value);
  if(!Array.isArray(path)||path.length>32||path.some(p=>!p||!(p.type==='property'&&typeof p.name==='string'&&p.name.length>0||p.type==='index'&&Number.isInteger(p.index)&&p.index>=0)))throw Error('Use typed property/index path segments.');
  return {path,expectedType:type,operation:0};
}
export function RepeaterInspector(p:RepeaterInspectorProps){
  const children=[...p.nodes.values()].filter(n=>n.parentId===p.node.id);
  const old=p.node.repeater;
  const [opened,setOpened]=useState(false);
  const [datasets,setDatasets]=useState<{id:string;name:string}[]>([]),[error,setError]=useState('');
  const [dataset,setDataset]=useState(old?.datasetId??''),[template,setTemplate]=useState(old?.templateNodeId??children[0]?.id??''),[empty,setEmpty]=useState(old?.emptyViewNodeId??children[1]?.id??'');
  const [groupHeader,setGroupHeader]=useState(old?.groupHeaderTemplateNodeId??(children.length===3?children[2]?.id??'':''));
  const [items,setItems]=useState(pathText(old?.items)),[key,setKey]=useState(old?.itemKey??''),[parent,setParent]=useState(old?.useParentItem??false);
  const [view,setView]=useState(!!old?.view),[search,setSearch]=useState(old?.view?.searchText??''),[fields,setFields]=useState(JSON.stringify(old?.view?.searchFields??[])),[sort,setSort]=useState(JSON.stringify(old?.view?.sort??[])),[filter,setFilter]=useState(JSON.stringify(old?.view?.filter??null)),[group,setGroup]=useState(JSON.stringify(old?.view?.groupBy??null));
  const [size,setSize]=useState(old?.view?.pageSize==null?'':String(old.view.pageSize)),[selection,setSelection]=useState(old?.view?.selection??0),[bindings,setBindings]=useState(JSON.stringify(old?.bindings??[],null,2));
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
      const config:Repeater|null=clear?null:{datasetId:dataset,templateNodeId:template,emptyViewNodeId:empty,groupHeaderTemplateNodeId:groupHeader||null,items:path(items,5),itemKey:key.trim()||null,useParentItem:parent,bindings:JSON.parse(bindings),
        view:view?{searchText:search,searchFields:JSON.parse(fields),sort:JSON.parse(sort),filter:JSON.parse(filter),groupBy:JSON.parse(group),pageIndex:0,pageSize:size?Number(size):null,selection} as View:null};
      if(config&&(!dataset||template===empty||!template||!empty||view&&!key.trim()||size&&(Number(size)<1||Number(size)>1000||!Number.isInteger(Number(size)))))throw Error('Choose a dataset, distinct template and empty view, stable item key for a view, and page size 1–1000.');
      if(config&&groupHeader&&(!view||!config.view?.groupBy||!key.trim()||groupHeader===template||groupHeader===empty))
        throw Error('A group header requires a distinct child template, stable item key and group binding.');
      if(config&&children.length!==(groupHeader?3:2))throw Error('The repeater must exclusively own its two or three distinct templates.');
      if(!p.apply([{action:'set-node-repeater',nodeId:p.node.id,repeater:config}]))throw Error('Finish pending edits first.');
      setError('');
    }catch(e){setError(errorMessage(e));}
  };
  return <details onToggle={e=>setOpened(e.currentTarget.open)}><summary>Collection / Repeater</summary>{opened&&<fieldset disabled={p.blocked}>
    <label>Dataset <select value={dataset} onChange={e=>setDataset(e.target.value)}><option value="">Choose dataset</option>{datasets.map(d=><option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
    <label><input type="checkbox" checked={parent} onChange={e=>setParent(e.target.checked)}/> Read array from parent record</label>
    <label>Array path <input value={items} onChange={e=>setItems(e.target.value)} placeholder='[{"type":"property","name":"items"}]'/></label>
    <label>Stable key field <input maxLength={256} value={key} onChange={e=>setKey(e.target.value)}/></label>
    <label>Template <select value={template} onChange={e=>setTemplate(e.target.value)}>{children.map(n=><option key={n.id} value={n.id}>{n.name??n.kind}</option>)}</select></label>
    <label>Empty view <select value={empty} onChange={e=>setEmpty(e.target.value)}>{children.map(n=><option key={n.id} value={n.id}>{n.name??n.kind}</option>)}</select></label>
    <label>Group header template <select value={groupHeader} onChange={e=>setGroupHeader(e.target.value)}><option value="">None</option>{children.map(n=><option key={n.id} value={n.id} disabled={n.id===template||n.id===empty}>{n.name??n.kind}</option>)}</select></label>
    <details><summary>Item bindings</summary><label>Typed bindings JSON <textarea rows={5} value={bindings} onChange={e=>setBindings(e.target.value)}/></label>
    <small>Each binding contains nodeId, property and a relative typed binding.</small></details>
    <label><input type="checkbox" checked={view} onChange={e=>setView(e.target.checked)}/> Collection view</label>
    {view&&<><label>Search <input value={search} maxLength={256} onChange={e=>setSearch(e.target.value)}/></label>
    <label>Search fields (typed bindings) <textarea rows={2} value={fields} onChange={e=>setFields(e.target.value)}/></label>
    <label>Page size <input type="number" min={1} max={1000} value={size} onChange={e=>setSize(e.target.value)}/></label>
    <label>Selection <select value={selection} onChange={e=>setSelection(Number(e.target.value))}><option value={0}>None</option><option value={1}>Single</option><option value={2}>Multiple</option></select></label>
    <details><summary>Filter, sort and group</summary><label>Boolean expression <textarea rows={3} value={filter} onChange={e=>setFilter(e.target.value)}/></label>
    <label>Sort descriptors <textarea rows={3} value={sort} onChange={e=>setSort(e.target.value)}/></label><label>Group binding <textarea rows={2} value={group} onChange={e=>setGroup(e.target.value)}/></label></details></>}
    <Button type="button" onClick={()=>save()}>Apply collection</Button>{old&&<Button type="button" onClick={()=>save(true)}>Remove collection</Button>}
    {evaluation&&<details><summary>Design record · {Number(evaluation.total)} visible / {String(evaluation.filteredCount??evaluation.total)} filtered</summary>
      {evaluation.diagnostic?<p role="alert">{evaluation.diagnostic.message}</p>:<><label>Record <input type="number" min={1} max={Math.max(1,Number(evaluation.total))} value={sample+1} onChange={e=>setSample(Math.max(0,Number(e.target.value)-1))}/></label><pre>{JSON.stringify({key:evaluation.itemKeys?.[0],bindings:evaluation.items?.[0]??[]},null,2)}</pre></>}
    </details>}
    {error&&<p role="alert">{error}</p>}
  </fieldset>}</details>;
}
