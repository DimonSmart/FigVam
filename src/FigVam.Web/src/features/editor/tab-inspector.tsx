import { t as translate } from "../../i18n/language";
import { ImagePicker } from '../assets/image-picker';
import { useEffect,useState } from 'react';
import { Button } from '../../ui/Button';
import { array,requiredRecord,text,errorMessage,page } from '../../api/decode';
import type { ApiClient } from '../../api/api-client';
import type { CanvasTabs } from '../../canvas/canvas-model';
import type { NodeEdit } from './node-command';
import type { components } from '../../api/schema.generated';
type Schema=components['schemas'];
type Assignment=Schema['ControlTemplateAssignment'];
type Item=Schema['TabItem'];
type Parameter=Schema['ComponentParameter'];
type Value=Schema['ComponentValue'];
export type TemplateDefinition={id:string;name:string;rootNodeId:string;parameters:Parameter[];variants:{id:string;name:string}[]};
export interface TabInspectorProps{targetKey?:string|null;showCommon?:boolean;nodeId:string;config:CanvasTabs;documentId:string;revision:number;request:ApiClient;blocked:boolean;apply(operations:NodeEdit[]):boolean;openTemplate?(rootId:string):void;openPlayground?:import('./component-source-editor').ComponentSourceProps['openPlayground']}
const states=[['Default',0],['Hover',1],['Pressed',2],['Focused',4],['Selected',8],['Disabled',16],[translate("Selected + Hover"),9],[translate("Selected + Pressed"),10],[translate("Selected + Focused"),12]] as const;
function valueText(value:Value|undefined){if(!value)return '';if('value' in value)return String(value.value);if('assetId' in value)return value.assetId;if('tokenId' in value)return value.tokenId;if('styleId' in value)return value.styleId;return '';}
export function TemplateEditor({assignment,definitions,change,blocked,openTemplate,label='HeaderTemplate',contextChoices,stateOptions=states,hideSelect=false}:{assignment:Assignment;definitions:TemplateDefinition[];change(a:Assignment):void;blocked:boolean;openTemplate?(rootId:string):void;label?:string;contextChoices?:Record<string,number>;stateOptions?:readonly (readonly [string,number])[];hideSelect?:boolean}){
  const definition=definitions.find(d=>d.id===assignment.definitionId);
  return <div className="node-property">
    {!hideSelect&&<label>{label} <select disabled={blocked} value={assignment.definitionId} onChange={e=>change({definitionId:e.target.value,contextBindings:{},stateVariants:[]})}>
      {!definition&&<option value={assignment.definitionId}>{assignment.definitionId}</option>}{definitions.map(d=><option key={d.id} value={d.id}>{d.name}</option>)}
    </select></label>}
    {definition&&openTemplate&&<Button type="button" disabled={blocked} onClick={()=>openTemplate(definition.rootNodeId)}>{translate("Редактировать исходный компонент")}</Button>}
    {definition?.parameters.map(p=>{
      const choices=contextChoices?Object.keys(contextChoices).filter(k=>contextChoices[k]===p.type):p.type===0?['Id','Title']:p.type===3?['Index']:p.type===2?['Selected','Enabled']:[];
      return <label key={p.id}>{p.name} <select disabled={blocked} value={assignment.contextBindings[p.id]??''} onChange={e=>{const bindings={...assignment.contextBindings};if(e.target.value)bindings[p.id]=e.target.value;else delete bindings[p.id];change({...assignment,contextBindings:bindings});}}><option value="">{translate("Значение параметра")}</option>{choices.map(v=><option key={v}>{v}</option>)}</select></label>;
    })}
    {definition&&stateOptions.map(([label,state])=><label key={state}>{label} <select disabled={blocked} value={assignment.stateVariants.find(v=>v.state===state)?.variantId??''} onChange={e=>change({...assignment,stateVariants:[...assignment.stateVariants.filter(v=>v.state!==state),...(e.target.value?[{state,variantId:e.target.value}]:[])]})}><option value="">{translate("Fallback")}</option>{definition.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>)}
  </div>;
}
export function TemplateParameterEditor({values,assignment,definitions,change,blocked}:{values:Record<string,Value>|null|undefined;assignment:Assignment;definitions:TemplateDefinition[];change(values:Record<string,Value>):void;blocked:boolean}){
  const definition=definitions.find(d=>d.id===assignment.definitionId);
  return <>{definition?.parameters.filter(p=>!assignment.contextBindings[p.id]).map(p=>{
    const value=values?.[p.id],raw=valueText(value??p.defaultValue);
    function save(v:Value|undefined){const next={...values};if(v)next[p.id]=v;else delete next[p.id];change(next);}
    return <div className="node-property" key={p.id}><label>{p.name}
      {p.type===1?<ImagePicker label={p.name} value={raw} disabled={blocked} change={id=>save({valueType:'asset',assetId:id})}/>:p.type===2?<select disabled={blocked} value={raw} onChange={e=>save({valueType:'bool',value:e.target.value==='true'})}><option>true</option><option>false</option></select>:p.type===5?<select disabled={blocked} value={raw} onChange={e=>save({valueType:'enum',value:e.target.value})}>{p.enumValues?.map(v=><option key={v}>{v}</option>)}</select>:
        <input key={raw} defaultValue={raw} disabled={blocked} type={p.type===3?'number':'text'} onBlur={e=>{const v=e.target.value;if(v===raw)return;switch(p.type){case 0:save({valueType:'text',value:v});break;case 1:save({valueType:'asset',assetId:v});break;case 3:if(v.trim()&&Number.isFinite(Number(v)))save({valueType:'number',value:Number(v)});break;case 4:save({valueType:'token',tokenId:v});break;case 6:save({valueType:'style',styleId:v});break;}}}/>}
      </label>{value&&<Button type="button" disabled={blocked} onClick={()=>save(undefined)}>{translate("Сбросить")}</Button>}</div>;
  })}</>;
}
export function TabInspector({nodeId,config,documentId,revision,request,blocked,apply,openTemplate,openPlayground,targetKey,showCommon}:TabInspectorProps){
  const [definitions,setDefinitions]=useState<TemplateDefinition[]>([]),[error,setError]=useState(''),[selected,setSelected]=useState<string|null>(targetKey??null);
  useEffect(()=>{if(targetKey)setSelected(targetKey);},[targetKey]);
  useEffect(()=>{
    const controller=new AbortController();let cancelled=false;
    async function load(){
      const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/components';
      const list:TemplateDefinition[]=[];let offset=0;
      do{
        const data=page(await request(path+'?'+new URLSearchParams({revision:String(revision),offset:String(offset),limit:'100'}),{},controller.signal),v=>requiredRecord(v));
        for(const v of data.items){
          const id=text(v.id),d=v;
          list.push({id,name:text(d.name),rootNodeId:text(d.rootNodeId),parameters:array(d.parameters,p=>requiredRecord(p) as unknown as Parameter),variants:array(d.variants,v=>{const x=requiredRecord(v);return{id:text(x.id),name:text(x.name)}})});
        }
        offset+=data.items.length;if(offset>=data.total||!data.items.length)break;
      }while(!controller.signal.aborted);
      if(!cancelled)setDefinitions(list);
    }
    void load().catch(e=>{if(!cancelled)setError(errorMessage(e));});
    return()=>{cancelled=true;controller.abort();};
  },[documentId,revision,request]);
  const save=(value:CanvasTabs)=>apply([{action:'set-tab-control',nodeId,tabControl:value}]);
  const change=(item:Item)=>save({...config,tabs:config.tabs.map(t=>t.contentNodeId===item.contentNodeId?item:t)});
  const item=config.tabs.find(t=>t.contentNodeId===selected);
  const move=(index:number,delta:number)=>{const next=[...config.tabs];const from=next[index],to=next[index+delta];if(from&&to){next[index]=to;next[index+delta]=from;save({...config,tabs:next});}};
  const open=(assignment:Assignment,role:string,tabId?:string,overrides?:Record<string,Value>|null)=>
    openPlayground?.(assignment.definitionId,assignment.stateVariants.find(v=>v.state===0)?.variantId??null,'TabControl',undefined,
      {nodeId,role,tabId,assignment,overrides:overrides??undefined});
  return <>{openPlayground&&<div className="node-property">
    <Button type="button" onClick={()=>open(config.headerTemplate,'Header')}>{translate("Открыть Playground: общий заголовок")}</Button>
    {item?.headerTemplate&&<Button type="button" onClick={()=>open(item.headerTemplate!,'IndividualHeader',item.contentNodeId,item.headerParameters)}>{translate("Открыть Playground: ")}{item.title}</Button>}
  </div>}<fieldset disabled={blocked}><legend>TabControl</legend>
    <label>{translate("Положение ")}<select value={config.placement} onChange={e=>save({...config,placement:Number(e.target.value)})}>{['Top','Bottom','Left','Right'].map((p,i)=><option key={p} value={i}>{p}</option>)}</select></label>
    <label>{translate("Активная по умолчанию ")}<select value={config.defaultTabId??''} onChange={e=>save({...config,defaultTabId:e.target.value||null})}>{!config.tabs.some(t=>t.enabled)&&<option value="">{translate("Нет")}</option>}{config.tabs.filter(t=>t.enabled).map(t=><option key={t.contentNodeId} value={t.contentNodeId}>{t.title}</option>)}</select></label>
    {config.tabs.map((t,i)=><div className="node-property" key={t.contentNodeId}>
      <input aria-label={translate("Название вкладки ")+(i+1)} key={t.title} defaultValue={t.title} onBlur={e=>{const title=e.target.value.trim();if(title&&title!==t.title)change({...t,title});}}/>
      <label><input type="checkbox" checked={t.enabled??true} onChange={e=>change({...t,enabled:e.target.checked})}/>{translate("Доступна")}</label>
      <Button type="button" disabled={i===0} onClick={()=>move(i,-1)}>↑</Button><Button type="button" disabled={i===config.tabs.length-1} onClick={()=>move(i,1)}>↓</Button>
      <Button type="button" onClick={()=>setSelected(selected===t.contentNodeId?null:t.contentNodeId)}>{translate("Параметры")}</Button>
      <Button type="button" onClick={()=>apply([{action:'duplicate-tab',nodeId:crypto.randomUUID(),nodeIds:[t.contentNodeId]}])}>{translate("Копировать")}</Button>
      <Button type="button" onClick={()=>apply([{action:'delete',nodeId:t.contentNodeId}])}>{translate("Удалить")}</Button>
    </div>)}
    <Button type="button" onClick={()=>apply([{action:'add',nodeId:crypto.randomUUID(),parentId:nodeId,kind:'Frame',name:'Tab '+(config.tabs.length+1)}])}>{translate("Добавить вкладку")}</Button>
    <Button type="button" onClick={()=>apply([{action:'duplicate-tab-control',nodeId:crypto.randomUUID(),nodeIds:[nodeId]}])}>{translate("Копировать TabControl")}</Button>
    <details open={showCommon||undefined}><summary>{translate("Общий шаблон заголовков")}</summary><TemplateEditor openTemplate={openTemplate} assignment={config.headerTemplate} definitions={definitions} change={headerTemplate=>save({...config,headerTemplate,tabs:config.tabs.map(t=>t.headerTemplate||headerTemplate.definitionId===config.headerTemplate.definitionId?t:{...t,headerParameters:null})})} blocked={blocked}/></details>
    {item&&<details open><summary>{item.title}{translate(": оформление")}</summary><label><input type="checkbox" checked={!!item.headerTemplate} onChange={e=>change({...item,headerTemplate:e.target.checked?config.headerTemplate:null,headerParameters:null})}/>{translate("Свой шаблон")}</label>
      {item.headerTemplate&&<TemplateEditor openTemplate={openTemplate} assignment={item.headerTemplate} definitions={definitions} change={headerTemplate=>change({...item,headerTemplate,headerParameters:headerTemplate.definitionId===item.headerTemplate?.definitionId?item.headerParameters:null})} blocked={blocked}/>}
      <TemplateParameterEditor values={item.headerParameters} assignment={item.headerTemplate??config.headerTemplate} definitions={definitions} change={headerParameters=>change({...item,headerParameters})} blocked={blocked}/>
    </details>}
    {error&&<p role="alert">{error}</p>}
  </fieldset></>;
}
