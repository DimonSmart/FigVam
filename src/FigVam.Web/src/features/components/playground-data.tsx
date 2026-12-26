import { t as translate } from "../../i18n/language";
import { useState,useEffect } from 'react';
import { Button } from '../../ui/Button';
import type { PlaygroundChromeState } from '../../canvas/chrome-contracts';
import type { components } from '../../api/schema.generated';
type S=components['schemas'];
type Value=S['PrototypeValue'];

export function PlaygroundFixtureEditor({datasetId,value,load,apply}:{datasetId:string;value:string|null;load(id:string):Promise<string>;apply(value:string|null):void}){
  const [draft,setDraft]=useState(value??''),[busy,setBusy]=useState(false),[error,setError]=useState('');
  useEffect(()=>{setDraft(value??'');setError('');},[value]);
  async function read(){
    setBusy(true);setError('');
    try{setDraft(await load(datasetId));}catch(e){if(!(e instanceof DOMException&&e.name==='AbortError'))setError(e instanceof Error?e.message:String(e));}
    finally{setBusy(false);}
  }
  function save(){
    try{
      JSON.parse(draft);
      if(new TextEncoder().encode(draft).length>64*1024)throw new Error(translate("Размер fixture превышает 64 KiB."));
      setError('');apply(draft);
    }catch(e){setError(e instanceof Error?e.message:String(e));}
  }
  return <details><summary>{translate("Временный fixture ")}{value!==null?translate("· изменён"):''}</summary>
    <p>{translate("Применяется только к выбранному Dataset в эксперименте. Лимит 64 KiB действует на всю сериализованную конфигурацию, включая JSON-экранирование fixture. Удалите строки массива для проверки пустого состояния.")}</p>
    <Button disabled={busy} onClick={()=>void read()}>{translate("Загрузить исходный fixture")}</Button>
    <label>{translate("JSON fixture")}<textarea aria-label={translate("JSON fixture Playground")} rows={6} maxLength={65536} value={draft} onChange={e=>setDraft(e.target.value)}/></label>
    {error&&<p role="alert">{error}</p>}
    <Button disabled={!draft.trim()||busy} onClick={save}>{translate("Применить fixture")}</Button>
    <Button disabled={value===null} onClick={()=>apply(null)}>{translate("Восстановить fixture")}</Button>
  </details>;
}
export function VariableEditor({variable,value,apply,clear,label=translate("Начальное значение")}:{label?:string;variable:S['PrototypeVariable'];value:Value;apply(v:Value):void;clear?:()=>void}){
  const raw=value.boolean??value.string??value.number??null;
  const [draft,setDraft]=useState(String(raw??'')),[isNull,setNull]=useState(raw===null);
  useEffect(()=>{setDraft(String(raw??''));setNull(raw===null);},[raw]);
  const valid=variable.type!==2||draft.trim()!==''&&Number.isFinite(Number(draft));
  function save(){
    const type=variable.type;
    if(isNull){if(variable.allowNull)apply({type});return;}
    if(type===0)apply({type,boolean:draft==='true'});
    else if(type===1)apply({type,string:draft});
    else if(valid)apply({type,number:Number(draft)});
  }
  return <div className="node-property">
    <strong>{variable.name}{variable.scope===1?translate(" · Item"):''}</strong>
    {variable.allowNull&&<label>{translate("Null")}<input type="checkbox" checked={isNull} onChange={e=>setNull(e.target.checked)}/></label>}
    <label>{label} {variable.name}{variable.type===0?
      <select disabled={isNull} value={draft==='true'?'true':'false'} onChange={e=>setDraft(e.target.value)}><option>true</option><option>false</option></select>:
      <input disabled={isNull} type={variable.type===2?'number':'text'} step="any" value={draft} maxLength={4096} onChange={e=>setDraft(e.target.value)}/>}</label>
    <Button disabled={!isNull&&!valid} onClick={save}>{translate("Применить")}</Button>{clear&&<Button onClick={clear}>{translate("Исходное значение")}</Button>}
  </div>;
}
export function PlaygroundVariablesPanel({state,configure,setRuntime}:{state:PlaygroundChromeState;configure(patch:Partial<S['ComponentPlaygroundStart']>):void;setRuntime(id:string,value:Value):void}){
  const values=state.configuration.initialVariables??{};
  function change(id:string,value:Value|null){
    const next={...values};if(value)next[id]=value;else delete next[id];
    configure({initialVariables:next});
  }
  return <><fieldset disabled={state.busy}><legend>{translate("Начальные переменные")}</legend>
    <small>{translate("Изменение начального значения перезапускает runtime текущей конфигурации.")}</small>
    {state.variables?.map(v=><VariableEditor key={v.id} variable={v} value={values[v.id]??v.initialValue}
      apply={value=>change(v.id,value)} clear={Object.hasOwn(values,v.id)?()=>change(v.id,null):undefined}/>)}
    <Button disabled={!Object.keys(values).length} onClick={()=>configure({initialVariables:null})}>{translate("Восстановить начальные переменные")}</Button>
  </fieldset><fieldset disabled={state.busy||state.inspecting}><legend>{translate("Текущие переменные runtime")}</legend>
    <small>{translate("Не изменяют конфигурацию, исходный документ и историю переходов.")}</small>
    {state.variables?.filter(v=>v.scope!==1&&state.runtimeVariables?.[v.id]!==undefined).map(v=><VariableEditor key={v.id} label={translate("Текущее значение")} variable={v} value={state.runtimeVariables![v.id]!} apply={value=>setRuntime(v.id,value)}/>)}
  </fieldset></>;
}
