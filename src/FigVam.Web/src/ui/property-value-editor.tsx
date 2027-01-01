import { AppearanceEditor } from './appearance-editor';
import { t as translate } from "../i18n/language";
import { useContext, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type ReactNode } from 'react';
import { Link2, ArrowUpRight } from 'lucide-react';
import { FontFamilyInput } from '../features/assets/font-family-input';
import { StyleNavigationContext } from '../features/styles/style-navigation';
import { ImagePicker } from '../features/assets/image-picker';
import { Button } from './Button';
import { ColorPicker } from './ColorPicker';
import { Checkbox, NumberInput, TextInput } from './Inputs';
import type { RawValue } from './property-control-contract';
import { rawArray, rawText } from './property-control-contract';
import type { ValueSpec, ValueField, EditKind, ReferenceSpec, ScalarSpec, ColorSpec, GradientSpec } from './property-value';
import { shadowDimensions, weightPresets } from './property-value';
import { tokenValueText } from '../core/tokens/token-resolution';

interface EditorProps {spec:ValueSpec;raw:RawValue;baseline?:RawValue;scope?:object;disabled:boolean;ids:readonly string[];invalid?:number;describedBy?:string;displayLabel?:string;placeholder?:string;bare?:boolean;compact?:boolean;inheritedFrom?:string;inlineTokenPopup?:boolean;onEdit(raw:RawValue,kind:EditKind):void}
function propsFor(p:EditorProps,index=0){
  return {id:p.ids[index],disabled:p.disabled,'aria-invalid':p.invalid===index?true:undefined,'aria-describedby':p.describedBy};
}
function childProps(p:EditorProps,spec:ValueSpec,raw:RawValue,start:number,onEdit:EditorProps['onEdit'],baseline?:RawValue):EditorProps{
  return {...p,spec,raw,baseline,ids:p.ids.slice(start,start+spec.count),invalid:p.invalid===undefined?undefined:p.invalid-start,onEdit,displayLabel:undefined,bare:false};
}
function Labeled({label,children}:{label:string;children:ReactNode}){return <label>{label}{children}</label>;}
function replace(raw:RawValue,index:number,next:RawValue){const values=[...rawArray(raw)];values[index]=next;return values;}
function ScalarEditor(p:EditorProps&{spec:ScalarSpec}){
  const {spec,raw,onEdit}=p,value=rawText(raw),common=propsFor(p);
  const label=p.displayLabel??spec.label,ariaLabel=spec.label;
  const openStyleLibrary=useContext(StyleNavigationContext);
  let control:ReactNode;
  if(spec.type==='catalog')control=<><input {...common} list={common.id+'-catalog'} aria-label={ariaLabel}
    value={value} autoComplete="off" onChange={e=>onEdit(e.currentTarget.value,'input')} onBlur={e=>onEdit(e.currentTarget.value,'commit')}/>
    <datalist id={common.id+'-catalog'}>{spec.choices?.map(([id,name])=><option key={id} value={id}>{name}</option>)}</datalist></>;
  else if(spec.type==='image')control=<ImagePicker {...common} label={ariaLabel} value={value} choices={spec.choices} allowClear={!spec.required} change={v=>onEdit(v,'discrete')}/>;
  else if(spec.type==='select')control=<select {...common} aria-label={ariaLabel} required={spec.required} value={value} onChange={e=>onEdit(e.currentTarget.value,'discrete')}>
    {spec.placeholder&&<option value="">{spec.placeholder}</option>}
    {spec.choices?.map(([id,name])=><option key={id} value={id}>{name}</option>)}
    {value&&!spec.choices?.some(([id])=>id===value)&&<option value={value} disabled>{translate("Недоступен · ")+value}</option>}
  </select>;
  else if(spec.type==='checkbox')control=<Checkbox {...common} aria-label={ariaLabel} checked={raw===true} onChange={e=>onEdit(e.currentTarget.checked,'discrete')}/>;
  else if(spec.type==='number')control=<NumberInput {...common} aria-label={ariaLabel} required step="any" min={spec.minimum} max={spec.maximum} value={value} placeholder={p.placeholder}
    onChange={e=>onEdit(e.currentTarget.value,'input')} onBlur={e=>{const input=e.currentTarget;onEdit(spec.round&&Number.isFinite(input.valueAsNumber)&&input.validity.valid?String(Number(input.valueAsNumber.toFixed(2))):input.value,'commit');}}/>;
  else if(spec.type==='textarea')control=<textarea {...common} aria-label={ariaLabel} maxLength={spec.maxLength} value={value} onChange={e=>onEdit(e.currentTarget.value,'input')} onBlur={e=>onEdit(e.currentTarget.value,'commit')}/>;
  else {
    const Input=spec.fontFamily?FontFamilyInput:TextInput;
    control=<Input {...common} aria-label={ariaLabel} maxLength={spec.maxLength} value={value} onChange={e=>onEdit(e.currentTarget.value,'input')} onBlur={e=>onEdit(e.currentTarget.value,'commit')}/>;
  }
  if(spec.manageStyle&&openStyleLibrary&&!p.bare)return <div className={'style-property-picker'+(p.compact?' style-property-picker--compact':'')}><Labeled label={label}>{control}</Labeled><Button type="button" aria-label={translate("Управление стилями")} title={translate("Управление стилями")} onClick={()=>openStyleLibrary(value)}>{p.compact?<ArrowUpRight size={14}/>: translate("Управление стилями")}</Button></div>;
  return p.bare?control:spec.type==='checkbox'?<label className="ui-checkbox-row"><span>{label}</span>{control}</label>:<Labeled label={label}>{control}</Labeled>;
}
function ColorEditor(p:EditorProps&{spec:ColorSpec}){
  const {spec,raw,onEdit}=p,[h,a]=rawArray(raw),hex=rawText(h),alpha=rawText(a);
  const [open,setOpen]=useState(false),alphaRef=useRef<HTMLInputElement>(null);
  const validHex=/^#[0-9a-f]{6}$/i;
  const savedHex=rawText(rawArray(p.baseline??spec.initial)[0]);
  const pickerValue=validHex.test(hex)?hex:validHex.test(savedHex)?savedHex:'#000000';
  const picker=<ColorPicker {...propsFor(p)} scope={p.scope} label={spec.label+(spec.compact?translate(" — палитра"):translate(" — выбор цвета"))} value={pickerValue}
    onCommit={value=>onEdit([value,alpha],'discrete')}/>;
  const opacity=<Labeled label={translate("Альфа (0–255)")}><NumberInput {...propsFor(p,spec.compact?2:1)} ref={alphaRef} aria-label={spec.label+translate(" — альфа")} min={0} max={255} step={1} required value={alpha}
    onChange={e=>onEdit([hex,e.currentTarget.value],'input')} onBlur={e=>onEdit([hex,e.currentTarget.value],'commit')}/></Labeled>;
  useLayoutEffect(()=>{if(open)alphaRef.current?.focus();},[open]);
  if(!spec.compact)return <><div>{translate("Цвет ")}{picker}</div>{opacity}</>;
  return <div className="token-color-editor">{picker}<TextInput {...propsFor(p,1)} maxLength={7} spellCheck={false} className="token-color-hex" aria-label={spec.label} value={hex}
    onChange={e=>onEdit([e.currentTarget.value,alpha],'input')} onBlur={e=>onEdit([e.currentTarget.value,alpha],'commit')}/>
    <Button {...propsFor(p,3)} className="token-color-alpha-button" title={translate("Изменить Alpha")} aria-label={translate("Изменить Alpha")} aria-expanded={open} onClick={()=>setOpen(value=>!value)}>A</Button>
    <div className="token-color-alpha-panel" hidden={!open}>{opacity}</div>
  </div>;
}
function ReferenceEditor(p:EditorProps&{spec:ReferenceSpec}){
  const {spec,raw,onEdit}=p,[source,literal,id]=rawArray(raw),tokenId=rawText(id),linked=source==='token';
  const [open,setOpen]=useState(false),[search,setSearch]=useState('');
  const root=useRef<HTMLDivElement>(null),trigger=useRef<HTMLButtonElement>(null),popover=useRef<HTMLDivElement>(null),searchRef=useRef<HTMLInputElement>(null);
  const resolved=linked?spec.resolve(tokenId):null,item=linked?spec.getToken(tokenId):undefined;
  const name=linked?(item?.name??translate("Удалённый токен · ")+tokenId.slice(0,8)):'';
  const resultText=resolved?(resolved.error??tokenValueText(resolved.value))+' · '+spec.theme:'';
  const color=resolved&&!resolved.error&&resolved.value?.type==='color'?resolved.value:null;
  function close(focus=false){setOpen(false);if(focus)trigger.current?.focus();}
  useLayoutEffect(()=>{
    if(!open||!trigger.current||!popover.current)return;
    if(p.inlineTokenPopup){searchRef.current?.focus();return;}
    const rect=trigger.current.getBoundingClientRect(),width=Math.min(270,window.innerWidth-16);
    popover.current.style.left=Math.max(8,Math.min(rect.right-width,window.innerWidth-width-8))+'px';
    popover.current.style.top=(rect.bottom+8+260<window.innerHeight?rect.bottom+5:Math.max(8,rect.top-265))+'px';
    popover.current.style.width=width+'px';searchRef.current?.focus();
  },[open,p.inlineTokenPopup]);
  useEffect(()=>{
    if(!open)return;
    const outside=(event:PointerEvent)=>{if(!(event.target instanceof Node)||!root.current?.contains(event.target))close();};
    const escape=(event:KeyboardEvent)=>{if(event.key==='Escape'){event.preventDefault();event.stopPropagation();close(true);}};
    document.addEventListener('pointerdown',outside,true);document.addEventListener('keydown',escape,true);
    return()=>{document.removeEventListener('pointerdown',outside,true);document.removeEventListener('keydown',escape,true);};
  },[open]);
  const compatible=open?spec.getCompatible():[],matches=compatible.filter(t=>t.name.toLocaleLowerCase().includes(search.trim().toLocaleLowerCase()));
  return <div ref={root} className={'token-value-layout'+(spec.direct.kind==='shadow'?' token-value-layout--shadow':'')+(linked?' is-linked':'')+(!linked&&p.inheritedFrom?' is-inherited':'')+(resolved?.error?' is-invalid':'')}>
    <span className="token-value-label" title={(p.displayLabel??spec.displayLabel)!==spec.label?spec.label:undefined}>{p.displayLabel??spec.displayLabel}</span>
    <div className="token-value-editor">
      <div className="token-value-direct" hidden={linked}><ValueEditor {...childProps(p,spec.direct,literal??null,0,(value,kind)=>onEdit([source??spec.mode,value,tokenId],kind),rawArray(p.baseline??spec.initial)[1])} bare={(spec.mode==='number'||p.compact&&spec.direct.kind==='scalar')&&!spec.customDirect}/></div>
      <div className="token-value-reference" hidden={!linked} title={resolved?(resolved.error??(name+' · '+tokenValueText(resolved.value)+' · '+spec.theme)):undefined}>
        <span className="token-value-swatch" aria-hidden="true" hidden={!color} style={color?{backgroundColor:'rgba('+[color.red,color.green,color.blue,color.alpha/255].join(', ')+')'}:undefined}/>
        <span className="token-value-name">{name}</span><span className={'token-value-resolved'+(resolved?.error?' is-invalid':'')}>{resultText}</span>
      </div>
      <Button {...propsFor(p,spec.direct.count)} ref={trigger} disabled={false} className="token-value-link" aria-haspopup="dialog" aria-expanded={open} aria-pressed={linked}
        title={!linked&&p.inheritedFrom?translate("Наследуется: ")+p.inheritedFrom:undefined} aria-label={p.disabled?translate("Просмотреть дизайн-токен"):linked?translate("Изменить привязку токена"):translate("Привязать токен")} onClick={()=>{if(open)close(true);else{setSearch('');setOpen(true);}}}><Link2 size={14} aria-hidden="true"/></Button>
    </div>
    <div ref={popover} className={'token-value-popover'+(p.inlineTokenPopup?' token-value-popover--inline':'')} hidden={!open} role="dialog" aria-label={spec.label+translate(" — дизайн-токены")}>
      <TextInput ref={searchRef} type="search" className="token-value-search" placeholder={translate("Поиск токена")} aria-label={translate("Поиск токена")} value={search} onChange={event=>setSearch(event.currentTarget.value)}/>
      <div className="token-value-choices">
        {!matches.length&&<p className="token-value-empty">{compatible.length?translate("По запросу токены не найдены."):translate("Нет совместимых токенов.")}</p>}
        {matches.map(token=>{const result=spec.resolve(token.id),invalid=Boolean(spec.validateChoices&&result.error);return <Button key={token.id} className="token-value-option" data-invalid={String(invalid)} disabled={p.disabled||invalid} aria-pressed={linked&&token.id===tokenId}
          onClick={()=>{close(true);onEdit(['token',literal??null,token.id],'discrete');}}><span className="token-value-option-name">{token.name}</span><small className="token-value-option-preview">{result.error??tokenValueText(result.value)}</small></Button>;})}
      </div>
      <Button className="token-value-unlink" hidden={!linked||p.disabled} onClick={()=>{if(!linked||p.disabled)return;const result=spec.resolve(tokenId);close(true);onEdit([spec.mode,spec.direct.resolvedRaw?.(result)??'', ''],'discrete');}}>{translate("Отвязать токен")}</Button>
    </div>
  </div>;
}
export function GradientEditor(p:EditorProps&{spec:GradientSpec}){
  const {spec,raw,onEdit,disabled}=p,values=rawArray(raw),rows=values.slice(1);
  function update(row:number,index:number,next:RawValue,kind:EditKind){
    onEdit(replace(raw,row+1,replace(rows[row]??null,index,next)),kind);
  }
  return <section className="gradient-editor">
    <Labeled label={translate("Угол (°)")}><NumberInput {...propsFor(p)} step="any" value={rawText(values[0])}
      onChange={e=>onEdit(replace(raw,0,e.currentTarget.value),'input')} onBlur={e=>onEdit(replace(raw,0,e.currentTarget.value),'commit')}/></Labeled>
    {rows.map((row,index)=>{const [position,tokenId,hex,alpha]=rawArray(row);return <fieldset key={index} disabled={disabled}>
      <legend>{translate("Точка ")+(index+1)}</legend>
      <Labeled label={translate("Позиция (0–1)")}><NumberInput min={0} max={1} step="any" value={rawText(position)}
        onChange={e=>update(index,0,e.currentTarget.value,'input')} onBlur={e=>update(index,0,e.currentTarget.value,'commit')}/></Labeled>
      <Labeled label={translate("Источник цвета")}><select value={rawText(tokenId)} onChange={e=>update(index,1,e.currentTarget.value,'discrete')}>
        <option value="">{translate("Цвет")}</option>{spec.tokens.map(([id,name])=><option key={id} value={id}>{name}</option>)}
      </select></Labeled>
      {!tokenId&&<><ColorPicker scope={p.scope} label={translate("Цвет точки ")+(index+1)} value={rawText(hex)} disabled={disabled}
        onCommit={value=>update(index,2,value,'discrete')}/>
        <Labeled label={translate("Alpha (0–255)")}><NumberInput min={0} max={255} step={1} value={rawText(alpha)}
          onChange={e=>update(index,3,e.currentTarget.value,'input')} onBlur={e=>update(index,3,e.currentTarget.value,'commit')}/></Labeled></>}
      <Button type="button" disabled={disabled||rows.length<=2} onClick={()=>onEdit(values.filter((_,i)=>i!==index+1),'discrete')}>{translate("Удалить точку")}</Button>
    </fieldset>;})}
    <Button type="button" disabled={disabled} onClick={()=>onEdit([...values,['0.5','','#ffffff','255']],'discrete')}>{translate("Добавить точку")}</Button>
  </section>;
}
function ValueEditor(p:EditorProps){
  const {spec,raw,onEdit}=p,values=rawArray(raw),baseline=rawArray(p.baseline??spec.initial);
  switch(spec.kind){
    case 'rich-text':{
      const rows=rawArray(raw);
      const update=(i:number,j:number,next:RawValue,kind:EditKind)=>onEdit(replace(raw,i,replace(rows[i]??null,j,next)),kind);
      if(!Array.isArray(raw))return <div><label>{spec.label}<textarea {...propsFor(p)} aria-label={spec.label} value={rawText(raw)} onChange={e=>onEdit(e.currentTarget.value,'input')} onBlur={e=>onEdit(e.currentTarget.value,'commit')}/></label>
        <Button disabled={p.disabled} onClick={()=>onEdit([[rawText(raw),null,null,null,'','','']],'discrete')}>{translate("Format text")}</Button></div>;
      return <div className="rich-text-editor">{rows.map((row,i)=>{const [content,bold,italic,underline,size,color,token]=rawArray(row);return <fieldset className="rich-text-fragment" key={i} disabled={p.disabled}>
        <textarea aria-label={spec.label+' '+(i+1)} value={rawText(content)} onChange={e=>update(i,0,e.currentTarget.value,'input')} onBlur={e=>update(i,0,e.currentTarget.value,'commit')}/>
        <div className="rich-text-formatting" role="group" aria-label={translate("Начертание")}>
          {([['B',bold,translate("Жирный")],['I',italic,translate("Курсив")],['U',underline,translate("Подчёркнутый")]] as const).map(([label,v,description],j)=><Button key={label} type="button" aria-pressed={v===true} title={description} onClick={()=>update(i,j+1,v!==true,'discrete')}>{label}</Button>)}
        </div>
        <label>{translate("Font size")}<NumberInput min={1} max={512} value={rawText(size)} onChange={e=>update(i,4,e.currentTarget.value,'input')} onBlur={e=>update(i,4,e.currentTarget.value,'commit')}/></label>
        <label>{translate("Color")}<TextInput value={rawText(color)} disabled={!!token} placeholder="#112233" onChange={e=>update(i,5,e.currentTarget.value,'input')} onBlur={e=>update(i,5,e.currentTarget.value,'commit')}/></label>
        <select value={rawText(token)} onChange={e=>{const next=replace(row,5,'');onEdit(replace(raw,i,replace(next,6,e.currentTarget.value)),'discrete');}}><option value="">{translate("Color")}</option>{spec.tokens.map(([id,name])=><option key={id} value={id}>{name}</option>)}</select>
        <Button onClick={()=>onEdit(rows.filter((_,j)=>j!==i),'discrete')}>{translate("Remove")}</Button>
      </fieldset>})}
      <Button disabled={p.disabled||rows.length>=128} onClick={()=>onEdit([...rows,['New',null,null,null,'','','']],'discrete')}>{translate("Add fragment")}</Button>
      <Button disabled={p.disabled} onClick={()=>onEdit(rows.map(row=>rawText(rawArray(row)[0])).join(''),'discrete')}>{translate("Plain text")}</Button></div>;
    }
    case 'appearance':return <AppearanceEditor spec={spec} raw={raw} disabled={p.disabled} onEdit={onEdit}/>;
    case 'gradient':return <GradientEditor {...p} spec={spec}/>;
    case 'scalar':return <ScalarEditor {...p} spec={spec}/>;
    case 'color':return <ColorEditor {...p} spec={spec}/>;
    case 'reference':return <ReferenceEditor {...p} spec={spec}/>;
    case 'weight':{
      const mode=rawText(values[0]),value=rawText(values[1]);
      return <><Labeled label={spec.label}><select {...propsFor(p)} aria-label={spec.label+translate(" — пресет")} value={mode} onChange={e=>{const mode=e.currentTarget.value;onEdit([mode,mode==='Custom'?value:String(weightPresets[mode]??400)],'discrete');}}>
        {['Normal','Medium','Semibold','Bold','Custom'].map(v=><option key={v} value={v}>{v==='Custom'?translate("Числовое значение"):v}</option>)}</select></Labeled>
        <NumberInput {...propsFor(p,1)} aria-label={spec.label+translate(" — числовое значение")} hidden={mode!=='Custom'} min={1} max={1000} step={1} required value={value} onChange={e=>onEdit([mode,e.currentTarget.value],'input')} onBlur={e=>onEdit([mode,e.currentTarget.value],'commit')}/></>;
    }
    case 'shadow':return <><div className="shadow-geometry">{shadowDimensions.map(([,label,min,max],index)=><Labeled key={label} label={translate(label)}><NumberInput {...propsFor(p,index)} aria-label={spec.label===translate("Drop shadow")?translate("Drop shadow {0}",translate(label)):`${spec.label}: ${translate(label)}`} min={min} max={max} required step="any" value={rawText(values[index])} onChange={e=>onEdit(replace(raw,index,e.currentTarget.value),'input')} onBlur={e=>onEdit(replace(raw,index,e.currentTarget.value),'commit')}/></Labeled>)}</div>
      <ValueEditor {...childProps(p,spec.color,spec.nestedColor?values[4]??null:values.slice(4),4,(next,kind)=>onEdit([...values.slice(0,4),...(spec.nestedColor?[next]:rawArray(next))],kind),spec.nestedColor?baseline[4]??null:baseline.slice(4))}/></>;
    case 'token-scalar':{
      const value=rawText(raw);
      const Input=spec.fontFamily?FontFamilyInput:TextInput;
      return <div className="token-scalar-direct">
        {spec.color&&<ColorPicker {...propsFor(p,1)} scope={p.scope} label={translate("Выбрать цвет ")+spec.label} value={value.slice(0,7)}
          onCommit={hex=>onEdit(hex+(/^#[0-9a-f]{8}$/i.test(value)?value.slice(7):'FF'),'discrete')}/>}
        {spec.weight&&<select {...propsFor(p,1)} aria-label={translate("Пресет толщины ")+spec.label} value={['400','500','600','700'].includes(value)?value:''} onChange={e=>{if(e.currentTarget.value)onEdit(e.currentTarget.value,'discrete');}}>
          {[['','Custom'],['400','Normal'],['500','Medium'],['600','Semibold'],['700','Bold']].map(([v,name])=><option key={v} value={v}>{name}</option>)}</select>}
        <Input {...propsFor(p)} id={spec.inputId} autoComplete="off" aria-label={spec.inputId.startsWith('token-')?spec.label+translate(" — значение токена"):spec.label} placeholder={spec.color?'#RRGGBBAA':undefined}
          value={value} onChange={e=>onEdit(e.currentTarget.value,'input')} onBlur={e=>onEdit(e.currentTarget.value,'commit')} onKeyDown={e=>{if(e.key==='Enter'&&!e.nativeEvent.isComposing){e.preventDefault();e.currentTarget.blur();}}}/>
      </div>;
    }
    case 'composite':{
      let offset=0;return <div className="token-composite-direct" id={spec.id}>{spec.children.map((child,index)=>{const start=offset;offset+=child.count;return <ValueEditor key={index} {...childProps(p,child,values[index]??null,start,(next,kind)=>onEdit(replace(raw,index,next),kind),baseline[index])}/>;})}</div>;
    }
  }
}
export function FieldValue({field,displayLabel,describedBy,placeholder,compact,inheritedFrom,inlineTokenPopup}:{field:ValueField;displayLabel?:string;describedBy?:string;placeholder?:string;compact?:boolean;inheritedFrom?:string;inlineTokenPopup?:boolean}){
  const state=useSyncExternalStore(field.store.subscribe,field.store.getSnapshot);
  return <ValueEditor spec={field.spec} raw={state.raw} baseline={state.baseline} scope={field} disabled={state.disabled} ids={Array.from({length:field.spec.count},(_,i)=>field.inputId(i))}
    invalid={state.validation.error?state.validation.index:undefined} displayLabel={displayLabel} describedBy={describedBy} placeholder={placeholder} compact={compact} inheritedFrom={inheritedFrom} inlineTokenPopup={inlineTokenPopup} onEdit={field.edit}/>;
}
