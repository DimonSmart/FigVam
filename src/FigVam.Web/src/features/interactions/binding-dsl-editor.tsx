import { t as translate } from "../../i18n/language";
import { useState } from 'react';
import type { components } from '../../api/schema.generated';
import { Button } from '../../ui/Button';
import { ColorPicker } from '../../ui/ColorPicker';
import { ImagePicker } from '../assets/image-picker';

type S=components['schemas'];
type PropertyValue=S['NodePropertyValue'];
export type MatchEditorSource={source:string;match?:{cases:{when:PropertyValue;value?:PropertyValue|null}[];otherwise?:PropertyValue|null}|null};
type Row={key:string;value:string};
function literal(value:PropertyValue|null|undefined):string{
  if(!value)return 'none';
  switch(value.type){
    case 'string':case 'enum':return JSON.stringify(value.value);
    case 'number':case 'boolean':return String(value.value);
    case 'asset':return '@asset:'+value.assetId;
    case 'token':return '@token:'+value.tokenId;
    case 'style':return '@style:'+value.styleId;
    case 'color':return JSON.stringify('#'+[value.red,value.green,value.blue,value.alpha??255].map(n=>Number(n).toString(16).padStart(2,'0')).join(''));
    default:return 'none';
  }
}
function ValueInput({type,value,change,label}:{type:string;value:string;change(v:string):void;label:string}){
  if(type==='Asset')return <ImagePicker label={label} allowClear value={value.startsWith('@asset:')?value.slice(7):''} change={id=>change(id?'@asset:'+id:'none')}/>;
  if(type==='Boolean')return <select aria-label={label} value={value} onChange={e=>change(e.target.value)}><option value="none">{translate("Нет значения")}</option><option value="true">{translate("Да")}</option><option value="false">{translate("Нет")}</option></select>;
  const color=/^"(#[0-9a-f]{6})([0-9a-f]{2})?"$/i.exec(value);
  return <>{type==='Color'&&<ColorPicker label={label+translate(" — палитра")} value={color?.[1]??'#000000'} onCommit={hex=>change(JSON.stringify(hex+(color?.[2]??'')))}/>}<input aria-label={label} value={value} onChange={e=>change(e.target.value)} placeholder={translate("JSON value, @token:ID, none")}/></>;
}

// The visual editor emits the same bounded DSL accepted by MCP. No client-side evaluator or parser.
export function BindingDslEditor({type,saved,parameters,disabled,save,cancel,allowMatch=true}:{
  type:string;saved?:MatchEditorSource;parameters:readonly S['ComponentParameter'][];disabled:boolean;save(dsl:string):void;cancel():void;allowMatch?:boolean;
}){
  const [source,setSource]=useState(saved?.source??'');
  const [mapped,setMapped]=useState(!!saved?.match);
  const [rows,setRows]=useState<Row[]>(saved?.match?.cases.map(c=>({key:literal(c.when),value:literal(c.value)}))??[]);
  const [otherwise,setOtherwise]=useState(literal(saved?.match?.otherwise));
  const [advanced,setAdvanced]=useState(false);
  const [raw,setRaw]=useState('');
  const paramSource=(id:string)=>'param['+JSON.stringify(id)+']';
  const current=parameters.find(p=>paramSource(p.id)===source);
  const dsl=source+(mapped?' { '+rows.map(r=>r.key+': '+r.value).join(', ')+', else: '+otherwise+' }':'');
  const changeSource=(s:string)=>{setSource(s);const p=parameters.find(p=>paramSource(p.id)===s);if(mapped&&p?.enumValues?.length)setRows(p.enumValues.map(key=>({key:JSON.stringify(key),value:'none'})));};
  const mapMode=(next:boolean)=>{setMapped(next);if(next&&!rows.length)setRows(current?.enumValues?.length?current.enumValues.map(key=>({key:JSON.stringify(key),value:'none'})):[{key:'""',value:'none'}]);};
  return <fieldset disabled={disabled} className="binding-dsl-editor">
    <legend>{translate("Привязка")}</legend>
    {!advanced?<>
      {parameters.length>0&&<label>{translate("Параметр компонента ")}<select aria-label={translate("Параметр привязки")} value={current?.id??''} onChange={e=>changeSource(e.target.value?paramSource(e.target.value):'')}><option value="">{translate("Другой источник")}</option>{parameters.map(p=><option key={p.id} value={p.id}>{p.name}</option>)}</select></label>}
      <label>{translate("Источник ")}<input aria-label={translate("Источник привязки")} value={source} placeholder={'item.rank · dataset["ID"].field'} onChange={e=>changeSource(e.target.value)}/></label>
      {allowMatch&&<label>{translate("Преобразование ")}<select aria-label={translate("Преобразование привязки")} value={mapped?'match':'direct'} onChange={e=>mapMode(e.target.value==='match')}><option value="direct">{translate("Напрямую")}</option><option value="match">{translate("Таблица соответствий")}</option></select></label>}
      {allowMatch&&mapped&&<>
        {rows.map((row,i)=><div key={i} className="behavior-variable-row"><input aria-label={translate("Ключ ")+(i+1)} value={row.key} onChange={e=>setRows(old=>old.map((r,j)=>i===j?{...r,key:e.target.value}:r))}/><ValueInput label={translate("Результат ")+(i+1)} type={type} value={row.value} change={value=>setRows(old=>old.map((r,j)=>i===j?{...r,value}:r))}/><Button type="button" aria-label={translate("Удалить соответствие ")+(i+1)} onClick={()=>setRows(old=>old.filter((_,j)=>i!==j))}>×</Button></div>)}
        <Button type="button" disabled={rows.length>=64} onClick={()=>setRows(old=>[...old,{key:'""',value:'none'}])}>{translate("Добавить соответствие")}</Button>
        <label>{translate("Иначе ")}<ValueInput label={translate("Значение по умолчанию")} type={type} value={otherwise} change={setOtherwise}/></label>
      </>}
      <Button type="button" onClick={()=>{setRaw(dsl);setAdvanced(true);}}>{translate("Текст DSL")}</Button>
    </>:<label>DSL<textarea aria-label={translate("Текст привязки DSL")} rows={5} value={raw} onChange={e=>setRaw(e.target.value)} maxLength={16384}/></label>}
    <Button type="button" disabled={advanced?!raw.trim():!source.trim()||mapped&&!rows.length} onClick={()=>save(advanced?raw:dsl)}>{translate("Сохранить привязку")}</Button>
    <Button type="button" onClick={cancel}>{translate("Отмена")}</Button>
  </fieldset>;
}
