import { t as translate } from "../i18n/language";
import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from 'react';
import { Scan, Square } from 'lucide-react';
import { Button } from './Button';
import type { ResolvableValue } from '../core/tokens/token-model';

export const borderCorners = [
  ['radiusTopLeft','tl',translate("Верхний левый угол")],
  ['radiusTopRight','tr',translate("Верхний правый угол")],
  ['radiusBottomLeft','bl',translate("Нижний левый угол")],
  ['radiusBottomRight','br',translate("Нижний правый угол")]
] as const;
export type BorderCorner = typeof borderCorners[number][0];
export const borderSides = [
  ['borderTopWidth','borderTopColor','Top',translate("Верхняя сторона")],
  ['borderRightWidth','borderRightColor','Right',translate("Правая сторона")],
  ['borderBottomWidth','borderBottomColor','Bottom',translate("Нижняя сторона")],
  ['borderLeftWidth','borderLeftColor','Left',translate("Левая сторона")]
] as const;
export type BorderSideField = typeof borderSides[number][0|1];
export const borderProperties = ['borderColor','borderWidth','borderPattern','cornerRadius',...borderCorners.map(([name])=>name),...borderSides.flatMap(([width,color])=>[width,color])] as const;
export const isBorderSide=(name:string):name is BorderSideField=>borderSides.some(([w,c])=>name===w||name===c);
export const isBorderColor=(name:string)=>name==='borderColor'||borderSides.some(([,c])=>name===c);
export type BorderProperty = typeof borderProperties[number];
export const isBorderProperty=(name:string):name is BorderProperty=>borderProperties.includes(name as BorderProperty);
export type BorderValues = Partial<Record<BorderProperty,ResolvableValue|null>>;
export function borderNumber(value:ResolvableValue|null|undefined):number|undefined {
  const number=value?.type==='geometry'?value.radius:value&&'value' in value?value.value:undefined;
  return typeof number==='number'&&Number.isFinite(number)&&number>=0?number:undefined;
}
export function borderPattern(value:ResolvableValue|null|undefined):'Solid'|'Dashed'|'Dotted' {
  return value?.type==='enum'&&(value.value==='Dashed'||value.value==='Dotted')?value.value:'Solid';
}
export function borderRadius(values:BorderValues,corner?:BorderCorner):number {
  return (corner?borderNumber(values[corner]):undefined)??borderNumber(values.cornerRadius)??0;
}
export function borderHex(value:ResolvableValue|null|undefined):string {
  return value?.type==='color'?'#'+[value.red,value.green,value.blue,value.alpha].map(c=>c.toString(16).padStart(2,'0')).join('').toUpperCase():'#000000FF';
}
export function borderAppearance(values:BorderValues):CSSProperties {
  const sides:CSSProperties={};
  for(const [width,color] of borderSides){
    if(values[width]!=null)sides[width]=borderNumber(values[width]);
    if(values[color]!=null)sides[color]=borderHex(values[color]);
  }
  return {borderColor:borderHex(values.borderColor),borderWidth:borderNumber(values.borderWidth)??1,
    borderStyle:borderPattern(values.borderPattern).toLowerCase() as CSSProperties['borderStyle'],
    borderTopLeftRadius:borderRadius(values,'radiusTopLeft'),borderTopRightRadius:borderRadius(values,'radiusTopRight'),
    borderBottomLeftRadius:borderRadius(values,'radiusBottomLeft'),borderBottomRightRadius:borderRadius(values,'radiusBottomRight'),...sides};
}
export function borderDisplayValue(field:BorderProperty,values:BorderValues):string {
  if(isBorderColor(field))return borderHex(values[field]??values.borderColor);
  if(field==='borderPattern')return borderPattern(values.borderPattern);
  if(field==='borderWidth'||isBorderSide(field))return String(borderNumber(values[field])??borderNumber(values.borderWidth)??1);
  if(field==='cornerRadius')return String(borderRadius(values));
  return String(borderRadius(values,field as BorderCorner));
}
interface BorderEditorProps {
  values:BorderValues;
  showHeading?:boolean;
  hasIndividual:boolean;
  supported:readonly BorderProperty[];
  renderField(name:BorderProperty):ReactNode;
}
/** Reusable spatial layout. Adapters keep their existing property editors,
 * validation, persistence and token/override semantics. Expanding is UI-only. */
export function BorderEditor({values,hasIndividual,supported,renderField,showHeading=true}:BorderEditorProps){
  const [expanded,setExpanded]=useState(hasIndividual);
  useEffect(()=>{if(hasIndividual)setExpanded(true);},[hasIndividual]);
  const [hovered,setHovered]=useState<BorderCorner|null>(null);
  const root=useRef<HTMLElement>(null);
  const corners=borderCorners.filter(([name])=>supported.includes(name));
  const hasCorners=corners.length>0;
  const sides=borderSides.filter(([width,color])=>supported.includes(width)&&supported.includes(color));
  function focusCorner(name:BorderCorner){
    const slot=root.current?.querySelector<HTMLElement>('[data-border-field="'+name+'"]');
    const linked=slot?.querySelector('.token-value-layout.is-linked');
    const input=slot?.querySelector<HTMLInputElement>('input:not(:disabled):not([readonly])');
    const target=!linked&&input&&!input.closest('[hidden]')?input:slot?.querySelector<HTMLElement>('.token-value-link:not(:disabled), .style-source:not(:disabled), input:not(:disabled)');
    target?.focus({preventScroll:true});
  }
  const appearance=borderAppearance(values),width=Number(appearance.borderWidth);
  const invisible=borderSides.every(([w,c])=>
    (borderNumber(values[w])??width)===0||borderHex(values[c]??values.borderColor).endsWith('00'));
  const miniature:CSSProperties={...appearance,borderWidth:invisible?1:Math.min(width,10)};
  for(const [w] of borderSides)if(typeof miniature[w]==='number')miniature[w]=Math.min(miniature[w],10);
  return <section ref={root} className="border-editor" aria-label={translate("Граница")}>
    {showHeading&&<strong className="border-editor-heading">{translate("Граница")}</strong>}
    <div className="border-main-row">
      {(['borderColor','borderWidth','borderPattern'] as const).filter(n=>supported.includes(n)).map(name=>
        <div key={name} data-border-field={name} className="border-main-field">{name==='borderPattern'&&<span className="border-pattern-sample" aria-hidden="true" style={{borderTopStyle:borderPattern(values.borderPattern).toLowerCase() as "solid"|"dashed"|"dotted"}}/>}<div className="border-main-value">{renderField(name)}</div></div>)}
    </div>
    {sides.length>0&&<details className="border-sides-editor" open={sides.some(([w,c])=>values[w]!=null||values[c]!=null)||undefined}>
      <summary>{translate("Границы по сторонам")}</summary>
      {sides.map(([width,color,side,label])=><div key={side} className="border-side-row" role="group" aria-label={label}>
        <span>{label}</span>
        <div data-border-field={width}>{renderField(width)}</div>
        <div data-border-field={color}>{renderField(color)}</div>
      </div>)}
    </details>}
    {supported.includes('cornerRadius')&&<div className="border-radius-row">
      <Square size={15} aria-hidden="true" className="border-radius-icon"/><span className="border-radius-label" title={translate("Общий радиус для углов без отдельного значения")}>{translate("Радиус")}</span>
      <div data-border-field="cornerRadius" className="border-radius-value">{renderField('cornerRadius')}</div>
      {hasCorners&&<Button className={'border-corners-toggle'+(hasIndividual?' has-individual':'')} aria-label={translate("Отдельные радиусы углов")} aria-expanded={expanded}
        aria-pressed={expanded} title={expanded?translate("Свернуть отдельные углы"):hasIndividual?translate("Есть отдельные радиусы. Развернуть"):translate("Настроить отдельные углы")} onClick={()=>setExpanded(v=>!v)}><Scan size={17}/></Button>}
    </div>}
    {hasCorners&&<div className="border-corners-editor" hidden={!expanded}>
      <div className="border-corner-grid" role="group" aria-label={translate("Радиусы отдельных углов")}>
        {corners.map(([name,position,label])=><div key={name} className="border-corner-field" data-border-field={name} data-corner={position}
          onPointerEnter={()=>setHovered(name)} onPointerLeave={()=>setHovered(null)}
          onFocus={()=>setHovered(name)} onBlur={e=>{if(!e.currentTarget.contains(e.relatedTarget))setHovered(null);}} title={label}>
          <span className={'border-corner-icon border-corner-icon--'+position} aria-hidden="true"/>
          <div className="border-corner-value">{renderField(name)}</div>
        </div>)}
      </div>
      <div className="border-mini-diagram" role="group" aria-label={translate("Схема границы и углов")}
        title={invisible?translate("Контур не виден; показана схема скругления"):translate("Схема скруглений")}>
        <div className="border-mini-shape" style={{...miniature,
          ...(invisible?{borderStyle:'dashed',borderColor:'var(--ui-muted)'}:{})}}/>
        {corners.map(([name,position,label])=><Button key={name} className={'border-mini-corner border-mini-corner--'+position}
          aria-label={translate("Перейти к полю: ")+label} title={label+': '+borderRadius(values,name)+' px'}
          data-active={hovered===name} style={{borderRadius:position==='tl'?borderRadius(values,name)+'px 0 0 0':
            position==='tr'?'0 '+borderRadius(values,name)+'px 0 0':position==='bl'?'0 0 0 '+borderRadius(values,name)+'px':'0 0 '+borderRadius(values,name)+'px 0'}}
          onPointerEnter={()=>setHovered(name)} onPointerLeave={()=>setHovered(null)}
          onFocus={()=>setHovered(name)} onBlur={()=>setHovered(null)} onClick={()=>focusCorner(name)}/>)}
      </div>
    </div>}
  </section>;
}
