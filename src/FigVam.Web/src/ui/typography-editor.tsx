import { t as translate } from "../i18n/language";
import { Bold, Italic, Underline, Strikethrough, AlignVerticalSpaceAround, ArrowLeftRight } from 'lucide-react';
import type { ReactNode } from 'react';
import { Button } from './Button';

export const typographyProperties = ['fontFamily','fontSize','fontWeight','fontStyle','underline','strikethrough','lineHeight','letterSpacing','textColor','fontFallback'] as const;
export type TypographyProperty=typeof typographyProperties[number];
export const formatting = [
  {field:'fontWeight',Icon:Bold,enabled:(v:string)=>Number(v)>=600,values:['400','700']},
  {field:'fontStyle',Icon:Italic,enabled:(v:string)=>v==='Italic',values:['Normal','Italic']},
  {field:'underline',Icon:Underline,enabled:(v:string)=>v==='true',values:['false','true']},
  {field:'strikethrough',Icon:Strikethrough,enabled:(v:string)=>v==='true',values:['false','true']}
] as const;
export type FormattingProperty=typeof formatting[number]['field'];

export function TypographyToggle({field,label,on,inherited=false,disabled=false,id,onToggle,source}:{field:FormattingProperty;label:string;on:boolean;inherited?:boolean;disabled?:boolean;id?:string;onToggle():void;source?:ReactNode}){
  const Icon=formatting.find(item=>item.field===field)!.Icon;
  return <div className={'typography-toggle'+(on?' is-on':'')+(inherited?' is-inherited':'')}>
    <Button id={id} type="button" className="typography-toggle-value" title={label} aria-label={label} aria-pressed={on}
      disabled={disabled} onClick={onToggle}><Icon size={16}/></Button>
    {source}
  </div>;
}

/** Shared typography presentation; adapters own values, source selection and persistence. */
export function TypographyEditor({supported,renderField,renderFormatting,heading,advanced,inspector=false}:{supported:readonly TypographyProperty[];renderField(field:TypographyProperty,unit?:string,Icon?:typeof ArrowLeftRight):ReactNode;renderFormatting(field:FormattingProperty):ReactNode;heading?:ReactNode;advanced?:ReactNode;inspector?:boolean}){
  const has=(field:TypographyProperty)=>supported.includes(field);
  const field=(name:TypographyProperty,unit?:string,Icon?:typeof ArrowLeftRight)=>has(name)?renderField(name,unit,Icon):null;
  return <div className={'typography-editor'+(inspector?' typography-editor--inspector':'')} aria-label={translate("Типографика")}>
    {heading}
    <div className="typography-ribbon">
      {field('fontFamily')}{field('fontSize','px')}
      {formatting.some(({field})=>has(field))&&<div className="typography-formatting" role="group" aria-label={translate("Начертание")}>
        {formatting.filter(({field})=>has(field)).map(({field})=>renderFormatting(field))}
      </div>}
      {field('lineHeight','×',AlignVerticalSpaceAround)}{field('letterSpacing','px',ArrowLeftRight)}
      {field('textColor')}
    </div>
    {(has('fontFallback')||advanced)&&<details className="typography-advanced"><summary>{translate("Дополнительно")}</summary>
      {field('fontFallback')}{advanced}
    </details>}
  </div>;
}
