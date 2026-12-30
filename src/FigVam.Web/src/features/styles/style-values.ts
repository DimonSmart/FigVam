import { t as translate } from "../../i18n/language";
import { resolveTokenValue, normalizedTokenType } from '../../core/tokens/token-resolution';
import { typographyFields, isTypographyField } from '../../core/tokens/token-model';
import type { CSSProperties } from 'react';
import { borderSides, isBorderColor } from '../../ui/border-editor';
import type { Theme, TokenMap, ResolvableValue, NodePropertyValue, TokenType, TokenCategory } from '../../core/tokens/token-model';
export type StyleType='TextStyle'|'BorderStyle';
export interface DesignStyle {id:string;name:string;type:number|string;fields:Record<string,NodePropertyValue>;basedOnStyleId:string|null}
export const definitions:Record<StyleType,Record<string,[string,TokenType|null,TokenCategory|null]>> = {
  TextStyle: {
    fontFamily: [translate("Шрифт"), 'FontFamily', null],
    fontSize: [translate("Размер шрифта"), 'Dimension', 'FontSize'],
    fontWeight: [translate("Толщина шрифта"), 'FontWeight', null],
    lineHeight: [translate("Межстрочный интервал"), 'Number', 'LineHeight'],
    letterSpacing: [translate("Межбуквенный интервал"), 'Dimension', 'LetterSpacing'],
    textColor: [translate("Цвет текста"), 'Color', null],
    fontStyle: [translate("Курсив"), null, null],
    underline: [translate("Подчёркнутый"), null, null],
    strikethrough: [translate("Зачёркнутый"), null, null],
    fontFallback: [translate("Запасной шрифт"), null, null]
  },
  BorderStyle: {
    borderColor: [translate("Цвет рамки"), 'Color', null],
    borderWidth: [translate("Толщина рамки"), 'Dimension', 'BorderWidth'],
    ...Object.fromEntries(borderSides.flatMap(([width,color,,label])=>[
      [width,[label+' · '+translate("Толщина"),'Dimension','BorderWidth']],
      [color,[label+' · '+translate("Цвет"),'Color',null]]
    ])) as Record<string,[string,TokenType|null,TokenCategory|null]>,
    cornerRadius: [translate("Радиус углов"), 'Dimension', 'Radius'],
    radiusTopLeft: [translate("Верхний левый угол"), 'Dimension', 'Radius'],
    radiusTopRight: [translate("Верхний правый угол"), 'Dimension', 'Radius'],
    radiusBottomRight: [translate("Нижний правый угол"), 'Dimension', 'Radius'],
    radiusBottomLeft: [translate("Нижний левый угол"), 'Dimension', 'Radius'],
    borderPattern: [translate("Тип линии"), null, null]
  }
};
const defaults:Record<string,string> = {
  fontFamily:'', fontSize:'16', fontWeight:'400', lineHeight:'1.25', letterSpacing:'0',
  textColor:'#1C2028FF', fontStyle:'Normal', underline:'false', strikethrough:'false', fontFallback:'SansSerif'
};
export const defaultTextValue=(field:string)=>defaults[field]??'';
/** Convert old whole typography overrides into equivalent independent values.
 * A composite token stays a live reference for each of its members. */
export function expandStyleFields(fields:Record<string,NodePropertyValue>):Record<string,NodePropertyValue>{
  const {typography,...individual}=fields;
  if(individual.fontWeight?.type==='enum')individual.fontWeight={type:'number',value:({Normal:400,Medium:500,Semibold:600,Bold:700} as Record<string,number>)[individual.fontWeight.value]??400};
  const expanded:Record<string,NodePropertyValue>={};
  if(typography?.type==='token'){
    for(const field of typographyFields)expanded[field]=typography;
  }else if(typography?.type==='typography'){
    const value=typography.value;
    for(const field of typographyFields){
      if(value.type==='typographyFields'){
        const part=value[field];
        if(part?.expression==='alias'){expanded[field]={type:'token',tokenId:part.tokenId};continue;}
        const raw=part?.expression==='literal'&&'value' in part.value?part.value.value:field==='letterSpacing'?0:undefined;
        if(raw!==undefined)expanded[field]=field==='fontFamily'?{type:'string',value:String(raw)}:{type:'number',value:Number(raw)};
      }else if(value.type==='typography'){
        expanded[field]=field==='fontFamily'?{type:'string',value:value.fontFamily}:{type:'number',value:Number(value[field]??0)};
      }
    }
  }
  return {...expanded,...individual};
}
export const palette:Record<string,string[]> = {
  fontStyle: ['Normal', 'Italic'],
  fontFallback: ['SansSerif', 'Serif', 'Monospace'],
  borderPattern: ['Solid', 'Dashed', 'Dotted']
};
export const styleType = (style:DesignStyle|null|undefined):StyleType => !style || style.type === 0 || style.type === 'TextStyle' ? 'TextStyle' : 'BorderStyle';

export function literalOf(field:string, text:string):NodePropertyValue {
  if (field === 'textColor' || isBorderColor(field)) {
    if (!/^#[0-9a-f]{6}([0-9a-f]{2})?$/i.test(text)) throw new Error(translate("Введите цвет в формате #RRGGBB или #RRGGBBAA."));
    const hex = text.slice(1) + (text.length === 7 ? 'FF' : '');
    const [red=0, green=0, blue=0, alpha=255] = [0, 2, 4, 6].map(i => parseInt(hex.slice(i, i + 2), 16));
    return { type: 'color', red, green, blue, alpha };
  }
  if(field==='fontFamily'){
    if(text.length>128||text&&!/^[\p{L}\p{N}][\p{L}\p{M}\p{N} _-]*$/u.test(text))throw new Error(translate("Некорректное имя шрифта."));
    return {type:'string',value:text};
  }
  if(field==='underline'||field==='strikethrough')return {type:'boolean',value:text==='true'};
  const options=palette[field];
  if (options) {
    if (!options.includes(text)) throw new Error(translate("Выберите допустимое значение."));
    return { type: 'enum', value: text };
  }
  if (!text.trim() || !Number.isFinite(Number(text))) throw new Error(translate("Введите число."));
  const number = Number(text);
  const [min,max]=field==='fontSize'?[1,1024]:field==='fontWeight'?[1,1000]:field==='lineHeight'?[.1,10]:field==='letterSpacing'?[-100,100]:[0,1000000];
  if(number<min||number>max||field==='fontWeight'&&!Number.isInteger(number))throw new Error(translate("Значение вне допустимого диапазона."));
  return { type: 'number', value: number };
}

export function literalText(_field:string, value:NodePropertyValue|null|undefined) {
  if (!value) return '';
  if (value.type === 'color') return '#' + [value.red, value.green, value.blue, value.alpha]
    .map(channel => channel.toString(16).padStart(2, '0')).join('').toUpperCase();
  return String('value' in value?value.value??'':'');
}

export type ValueDraft={mode:'literal'|'alias';direct:string;alias:string};
export interface FieldDraft extends ValueDraft {field:string;label:string;active:boolean;tokenType:TokenType|null;category:TokenCategory|null;fallback:string}
export interface StyleDraft {name:string;type:StyleType;parent:string;rows:FieldDraft[]}
export function createStyleDraft(style:DesignStyle|null|undefined,type=styleType(style)):StyleDraft{
  const fields=expandStyleFields(style?.fields??{});
  const rows=Object.entries(definitions[type]).map(([field,[label,tokenType,category]]):FieldDraft=>{
    const saved=fields[field],options=palette[field];
    const direct=options?(saved?.type==='enum'?saved.value:options[0]??''):
      saved&&saved.type!=='token'?literalText(field,saved):type==='TextStyle'?defaultTextValue(field):field.endsWith('Color')?'#000000FF':field==='cornerRadius'?'6':'1';
    return {field,label,tokenType,category,active:saved!=null,mode:saved?.type==='token'?'alias':'literal',
      direct,alias:saved?.type==='token'?saved.tokenId:'',
      fallback:style?.basedOnStyleId?translate(" (наследуется при отключении)"):translate(" (значение по умолчанию)")};
  });
  return {name:style?.name??'',type,parent:style?.basedOnStyleId??'',rows};
}
export function sameStyleDraft(a:StyleDraft,b:StyleDraft):boolean{return JSON.stringify(a)===JSON.stringify(b);}
function mergeValue<T>(base:T,local:T,remote:T):T{return JSON.stringify(base)===JSON.stringify(local)?remote:local;}
/** Rebase untouched properties on the server state while preserving independent local inputs. */
export function rebaseStyleDraft(base:StyleDraft,local:StyleDraft,remote:StyleDraft):StyleDraft{
  if(local.type!==base.type)return structuredClone(local);
  const rows=remote.rows.map(row=>{
    const previous=base.rows.find(x=>x.field===row.field),edited=local.rows.find(x=>x.field===row.field);
    if(!previous||!edited)return row;
    const value=(a:ValueDraft,b:ValueDraft,c:ValueDraft):ValueDraft=>({
      mode:mergeValue(a.mode,b.mode,c.mode),direct:mergeValue(a.direct,b.direct,c.direct),alias:mergeValue(a.alias,b.alias,c.alias)
    });
    return {...row,...value(previous,edited,row),active:mergeValue(previous.active,edited.active,row.active)};
  });
  return {name:mergeValue(base.name,local.name,remote.name),type:remote.type,parent:mergeValue(base.parent,local.parent,remote.parent),rows};
}

// A field can reference an atomic token or one member of a composite Typography token.
export function resolveStyleField(field:string,value:NodePropertyValue,tokens:TokenMap,theme:Theme){
  const token=value.type==='token'?tokens.get(value.tokenId):undefined;
  if(isTypographyField(field)&&token&&normalizedTokenType(token.type)==='Typography'){
    const result=resolveTokenValue(value,tokens,theme,'Typography');
    if(result.value?.type==='typography'&&'fontFamily' in result.value){
      const member=result.value[field]??0;
      return {value:field==='fontFamily'?{type:'string' as const,value:String(member)}:{type:'number' as const,value:Number(member)},error:null};
    }
    return result;
  }
  return resolveTokenValue(value,tokens,theme);
}
export type StyleSample=Record<string,{value:ResolvableValue|null;error:string|null}>;
export function resolveStyleSample(style:DesignStyle|null|undefined,styles:ReadonlyMap<string,DesignStyle>,tokens:TokenMap,theme:Theme,seen=new Set<string>()):StyleSample{
  if(!style)return {};
  if(seen.has(style.id))return {error:{value:null,error:translate("Цикл наследования")}};
  seen.add(style.id);
  const result=style.basedOnStyleId?resolveStyleSample(styles.get(style.basedOnStyleId),styles,tokens,theme,seen):{};
  for(const [field,value] of Object.entries(expandStyleFields(style.fields??{})))result[field]=resolveStyleField(field,value,tokens,theme);
  return result;
}
export function displayStyleValue(field:string,sample:StyleSample):string{
  const value=sample[field]?.value;
  if(!value)return defaultTextValue(field);
  if(value.type==='color')return '#'+[value.red,value.green,value.blue,value.alpha].map(c=>c.toString(16).padStart(2,'0')).join('').toUpperCase();
  if('value' in value){
    if(field==='fontWeight'&&typeof value.value==='string')return String(({Normal:400,Medium:500,Semibold:600,Bold:700} as Record<string,number>)[value.value]??400);
    return String(value.value);
  }
  return defaultTextValue(field);
}
export function textStyleCss(sample:StyleSample):CSSProperties{
  const v=(field:string)=>displayStyleValue(field,sample);
  const fallback=({SansSerif:'sans-serif',Serif:'serif',Monospace:'monospace'} as Record<string,string>)[v('fontFallback')]??'sans-serif';
  return {fontFamily:v('fontFamily')?'"'+v('fontFamily')+'", '+fallback:fallback,
    fontSize:Number(v('fontSize')),fontWeight:Number(v('fontWeight')),fontStyle:v('fontStyle')==='Italic'?'italic':'normal',
    lineHeight:Number(v('lineHeight')),letterSpacing:Number(v('letterSpacing')),color:v('textColor'),
    textDecorationLine:[v('underline')==='true'?'underline':'',v('strikethrough')==='true'?'line-through':''].filter(Boolean).join(' ')||'none'};
}
