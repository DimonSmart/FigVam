import { t as translate } from "../../i18n/language";
import { useState,useEffect } from 'react';
import { Button } from '../../ui/Button';
import type { PlaygroundChromeState } from '../../canvas/chrome-contracts';
import type { components } from '../../api/schema.generated';
type S=components['schemas'];
type Value=S['NodePropertyValue'];
type Settings=S['ComponentPlaygroundStart'];

export function ContextField({field,value,save,clear,displayLabel}:{field:S['PlaygroundContextField'];value:Value|null;save(value:Value):void;clear?:()=>void;displayLabel?:string}){
  const scalar=value&&'value' in value?value.value:null;
  const [draft,setDraft]=useState(String(scalar??''));
  useEffect(()=>{setDraft(String(scalar??''));},[scalar]);
  const d=field.definition;
  function change(raw:string){
    setDraft(raw);
    if(d.type==='Number'){
      const number=Number(raw);if(raw.trim()&&Number.isFinite(number)&&(d.minimum==null||number>=Number(d.minimum))&&(d.maximum==null||number<=Number(d.maximum)))save({type:'number',value:number});
    }else if(d.type==='Enum')save({type:'enum',value:raw});
    else if(d.type==='String')save({type:'string',value:raw});
  }
  const label=field.name;
  return <div className="node-property">
    <label>{displayLabel??label}{field.readOnly?<small>{scalar===null?translate("Недоступно"):String(scalar)}{translate(" · только чтение")}</small>:
      d.type==='Boolean'?<input aria-label={label} type="checkbox" checked={scalar===true} onChange={e=>save({type:'boolean',value:e.target.checked})}/>:
      d.type==='Enum'?<select aria-label={label} value={draft} onChange={e=>change(e.target.value)}>{d.enumValues?.map(v=><option key={v}>{v}</option>)}</select>:
      field.name==='options'||field.name==='swatches'?<textarea aria-label={label} value={draft} maxLength={Number(d.maxLength??4096)} onChange={e=>change(e.target.value)}/>:
      <input aria-label={label} type={d.type==='Number'?'number':'text'} step="any" min={d.minimum??undefined} max={d.maximum??undefined}
        maxLength={d.maxLength==null?4096:Number(d.maxLength)} value={draft} onChange={e=>change(e.target.value)}/>}</label>
    {clear&&<Button onClick={clear}>{translate("Исходное значение")}</Button>}
  </div>;
}
export function PlaygroundContextPanel({state,configure}:{state:PlaygroundChromeState;configure(patch:Partial<Settings>):void}){
  const context=state.controlContext;if(!context)return null;
  const c=state.configuration,tabs=c.tabs??context.tabs;
  function edit(name:string,value:Value|null){
    const fields={...c.controlContext};if(value)fields[name]=value;else delete fields[name];configure({controlContext:fields});
  }
  function changeTab(index:number,patch:Partial<S['PlaygroundTabItem']>){
    if(!tabs)return;
    const items=tabs.items.map((item,i)=>i===index?{...item,...patch}:item);
    const previous=tabs.selectedIndex==null?-1:Number(tabs.selectedIndex);
    const selected=items[previous]?.enabled?previous:items.findIndex(i=>i.enabled);
    configure({tabs:{...tabs,items,selectedIndex:selected<0?null:selected}});
  }
  function resizeTabs(count:number){
    if(!tabs||state.sourceTemplate||!Number.isInteger(count)||count<(c.templateRole==='IndividualHeader'?2:1)||count>32)return;
    const items=Array.from({length:count},(_,i)=>tabs.items[i]??{title:'Tab '+(i+1),enabled:true});
    const old=tabs.selectedIndex==null?-1:Number(tabs.selectedIndex);
    const selected=items[old]?.enabled?old:items.findIndex(i=>i.enabled);
    configure({tabs:{...tabs,items,selectedIndex:selected<0?null:selected}});
  }
  return <fieldset><legend>{translate("Контекст · ")}{context.kind}</legend>
    <small>{translate("Начальные значения реального контрола. Изменение переинициализирует текущую конфигурацию.")}</small>
    {context.fields.map(field=><ContextField key={field.name} field={field} value={c.controlContext?.[field.name]??field.value}
      save={value=>edit(field.name,value)} clear={Object.hasOwn(c.controlContext??{},field.name)?()=>edit(field.name,null):undefined}/>)}
    {tabs&&<fieldset><legend>{translate("Вкладки")}</legend>
      <label>{translate("Количество вкладок")}<input aria-label={translate("Количество вкладок Playground")} type="number" min={c.templateRole==='IndividualHeader'?2:1} max={32}
        disabled={!!state.sourceTemplate} value={tabs.items.length} onChange={e=>resizeTabs(Number(e.target.value))}/></label>
      {state.sourceTemplate&&<small>{translate("Количество исходных вкладок сохранено; изменяйте названия, доступность и выбранную вкладку.")}</small>}
      <label>{translate("Положение")}<select aria-label={translate("Положение вкладок Playground")} value={tabs.placement} onChange={e=>configure({tabs:{...tabs,placement:Number(e.target.value)}})}>{['Top','Bottom','Left','Right'].map((name,i)=><option key={i} value={i}>{name}</option>)}</select></label>
      {tabs.items.map((tab,i)=><div key={i} className="node-property"><label>{translate("Название ")}{i+1}<input value={tab.title} maxLength={256} onChange={e=>{if(e.target.value.trim())changeTab(i,{title:e.target.value});}}/></label><label>{translate("Доступна")}<input type="checkbox" checked={tab.enabled} onChange={e=>changeTab(i,{enabled:e.target.checked})}/></label></div>)}
      <label>{translate("Начальная вкладка")}<select value={tabs.selectedIndex??''} onChange={e=>configure({tabs:{...tabs,selectedIndex:e.target.value===''?null:Number(e.target.value)}})}>
        {!tabs.items.some(t=>t.enabled)&&<option value="">{translate("Нет")}</option>}{tabs.items.map((t,i)=><option key={i} value={i} disabled={!t.enabled}>{t.title}</option>)}</select></label>
    </fieldset>}
    <Button onClick={()=>configure({controlContext:null,tabs:null})}>{translate("Восстановить контекст")}</Button>
  </fieldset>;
}
