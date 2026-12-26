import { t as translate } from "../../i18n/language";
import { useEffect,useState } from 'react';
import { Button } from '../../ui/Button';
import { page,requiredRecord,errorMessage } from '../../api/decode';
import type { ApiClient } from '../../api/api-client';
import type { components } from '../../api/schema.generated';
import type { NodeEdit } from './node-command';
import { TemplateEditor,TemplateParameterEditor,type TemplateDefinition } from './tab-inspector';
type S=components['schemas'];
type Definition=S['ComponentDefinition'];
type Use=S['ControlTemplateUse'];
type Config=S['ControlTemplateConfiguration'];
export interface ControlTemplateInspectorProps {
  targetRole?:string|null;showFull?:boolean;
  nodeId:string;kind:string;config?:Config;contentSlots?:readonly string[];documentId:string;revision:number;request:ApiClient;blocked:boolean;
  apply(operations:NodeEdit[]):boolean;openTemplate?(rootId:string):void;
  openPlayground?:import('./component-source-editor').ComponentSourceProps['openPlayground'];
}
const stateOptions=[['Default',0],['Hover',1],['Pressed',2],['Focused',4],['Selected',8],['Disabled',16],['Invalid',32],['Indeterminate',64],['HasValue',128],['Expanded',256],['Active',512],['Today',1024],['AdjacentMonth',2048]] as const;
export function createTemplateUse(definition:Definition,contract:S['ControlTemplateContract']):Use {
  const contextBindings=Object.fromEntries(definition.parameters.filter(p=>contract.context[p.name]===p.type).map(p=>[p.id,p.name]));
  const stateVariants=stateOptions.flatMap(([label,state])=>{
    const v=definition.variants.find(v=>v.name===label);
    return v&&(state&~contract.states)===0?[{state,variantId:v.id}]:[];
  });
  return {assignment:{definitionId:definition.id,contextBindings,stateVariants},parameterOverrides:{}};
}
export function ControlTemplateInspector(p:ControlTemplateInspectorProps){
  const [definitions,setDefinitions]=useState<Definition[]>([]),[contract,setContract]=useState<S['ControlTemplateContract']|null>(null),[error,setError]=useState('');
  useEffect(()=>{
    const abort=new AbortController();let cancelled=false;setError('');
    async function load(){
      const base='/api/v1/documents/'+encodeURIComponent(p.documentId);
      const profile=requiredRecord(await p.request(base+'/profile?revision='+p.revision,{},abort.signal));
      const items:Definition[]=[];let offset=0;
      do{
        const data=page(await p.request(base+'/components?'+new URLSearchParams({revision:String(p.revision),limit:'100',offset:String(offset)}),{},abort.signal),v=>requiredRecord(v) as unknown as Definition);
        items.push(...data.items);offset+=data.items.length;if(offset>=data.total||!data.items.length)break;
      }while(!abort.signal.aborted);
      if(!cancelled){setDefinitions(items);setContract(((profile.controlTemplates??[]) as S['ControlTemplateContract'][]).find(c=>c.controlKind===p.kind)??null);}
    }
    void load().catch(e=>{if(!cancelled)setError(errorMessage(e));});
    return()=>{cancelled=true;abort.abort();};
  },[p.documentId,p.revision,p.kind,p.request]);
  if(!contract)return <>{error&&<p role="alert">{error}</p>}</>;
  const compatible=definitions.filter(d=>d.controlTemplate?.controlKind===p.kind);
  const fulls=compatible.filter(d=>contract.parts.every(part=>{const count=Object.values(d.controlTemplate?.roles??{}).filter(r=>r===part.name).length;return count>=Number(part.minimumCount)&&count<=Number(part.maximumCount);}));
  const full=p.config&&definitions.find(d=>d.id===p.config?.full.assignment.definitionId);
  const save=(config:Config|null)=>{if(!p.apply([{action:'set-control-template',nodeId:p.nodeId,controlTemplate:config}]))setError(translate("Сначала завершите сохранение текущих изменений."));};
  const states=stateOptions.filter(([,state])=>(state&~contract.states)===0);
  const edit=(use:Use,change:(use:Use)=>void,defs:Definition[])=>{
    const choices:TemplateDefinition[]=defs;
    return <><TemplateEditor hideSelect assignment={use.assignment} definitions={choices} change={a=>change({...use,assignment:a})} blocked={p.blocked} openTemplate={p.openTemplate} stateOptions={states} contextChoices={contract.context}/>
      <TemplateParameterEditor values={use.parameterOverrides} assignment={use.assignment} definitions={choices} change={parameterOverrides=>change({...use,parameterOverrides})} blocked={p.blocked}/></>;
  };
  const open=(role:string,use:Use)=>p.openPlayground?.(use.assignment.definitionId,use.assignment.stateVariants.find(v=>v.state===0)?.variantId??null,p.kind,undefined,
    {nodeId:p.nodeId,role,assignment:use.assignment,overrides:use.parameterOverrides});
  return <>{p.config&&p.openPlayground&&<div className="node-property">
    <Button type="button" onClick={()=>open('Full',p.config!.full)}>{translate("Открыть Playground: полный шаблон")}</Button>
    {Object.entries(p.config.partTemplates).map(([role,use])=><Button key={role} type="button" onClick={()=>open(role,use)}>{translate("Открыть Playground: ")}{role}</Button>)}
  </div>}<fieldset disabled={p.blocked}><legend>{translate("Control Template")}</legend>
    <label>{translate("Template ")}<select aria-label={translate("Control Template")} value={p.config?.full.assignment.definitionId??''} onChange={e=>{
      const d=fulls.find(d=>d.id===e.target.value);save(d?{full:createTemplateUse(d,contract),partTemplates:{}}:null);
    }}><option value="">{translate("Standard template")}</option>{fulls.map(d=>{const missing=(p.contentSlots??[]).filter(name=>!d.slots.some(s=>s.name===name));return <option key={d.id} value={d.id} disabled={p.kind==='Button'&&missing.length>0}>{d.name}{missing.length>0?translate(" — missing ")+missing.join(', '):''}</option>;})}</select></label>
    <Button type="button" onClick={()=>p.apply([{action:'create-default-control-template',nodeId:p.nodeId,nodeIds:[crypto.randomUUID()]}])}>{translate("Create editable standard template")}</Button>
    {p.config&&<><Button type="button" onClick={()=>save(null)}>{translate("Restore default template")}</Button>
      <details open={p.showFull||undefined}><summary>{translate("Template parameters and states")}</summary>{edit(p.config.full,use=>save({...p.config!,full:use}),fulls)}</details>
      {p.kind==='TextInput'&&<p>{translate("Preview passwords are temporary demonstration values. Do not enter real passwords.")}</p>}
      {p.kind!=='Button'&&<strong>{translate("Control Parts")}</strong>}
      {contract.parts.filter(part=>p.kind!=='Button'&&part.supportsPartTemplate!==false&&Object.values(full?.controlTemplate?.roles??{}).includes(part.name)).map(part=>{
        const parts=compatible.filter(d=>{const roles=Object.values(d.controlTemplate?.roles??{});return roles.length===1&&roles[0]===part.name;});
        const current=p.config?.partTemplates[part.name];
        return <details key={part.name} open={p.targetRole===part.name||undefined}><summary>{part.name}</summary><label>{translate("Part Template ")}<select aria-label={part.name+translate(" template")} value={current?.assignment.definitionId??''} onChange={e=>{
          const next={...p.config!.partTemplates};const d=parts.find(d=>d.id===e.target.value);if(d)next[part.name]=createTemplateUse(d,contract);else delete next[part.name];save({...p.config!,partTemplates:next});
        }}><option value="">{translate("From full template")}</option>{parts.map(d=><option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
        {current&&edit(current,use=>save({...p.config!,partTemplates:{...p.config!.partTemplates,[part.name]:use}}),parts)}
        </details>;
      })}
    </>}
    {error&&<p role="alert">{error}</p>}
  </fieldset></>;
}
