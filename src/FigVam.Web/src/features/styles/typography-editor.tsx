import { useState } from 'react';
import { Popover } from '@base-ui/react/popover';
import { Bold, Italic, Underline, Strikethrough, Link2, ChevronDown, AlignVerticalSpaceAround, ArrowLeftRight } from 'lucide-react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import { ColorPicker } from '../../ui/ColorPicker';
import { FontFamilyInput } from '../assets/font-family-input';
import { normalizedTokenType, normalizedTokenCategory } from '../../core/tokens/token-resolution';
import { isTypographyField, type DesignToken } from '../../core/tokens/token-model';
import { displayStyleValue, resolveStyleField, type FieldDraft, type StyleSample } from './style-values';

type Source = 'inherit' | 'literal' | 'alias';
export interface TypographyEditorProps {
  rows: FieldDraft[];
  tokens: DesignToken[];
  sample: StyleSample;
  parentName: string;
  invalid: Readonly<Record<string,string>>;
  change(field:string,source:Source,value?:string):void;
}

/** One source picker for every text property, including the formatting buttons. */
function SourcePicker({row,tokens,sample,parentName,change}:TypographyEditorProps&{row:FieldDraft}){
  const [open,setOpen]=useState(false),[search,setSearch]=useState('');
  const source:Source=!row.active?'inherit':row.mode;
  const effective=displayStyleValue(row.field,sample);
  const linked=source==='alias'||source==='inherit'&&!!parentName;
  const token=tokens.find(t=>t.id===row.alias);
  const sourceName=source==='alias'?('Токен: '+(token?.name??'Недоступный')):source==='inherit'?(parentName?'Наследуется: '+parentName:'По умолчанию'):'Явное значение';
  const matching=open&&row.tokenType?tokens.filter(t=>
    normalizedTokenType(t.type)===row.tokenType&&normalizedTokenCategory(t.category)===row.category||
    isTypographyField(row.field)&&normalizedTokenType(t.type)==='Typography'): [];
  const tokenMap=new Map(tokens.map(t=>[t.id,t]));
  const choose=(mode:Source,value?:string)=>{change(row.field,mode,value);setOpen(false);};
  return <Popover.Root open={open} onOpenChange={next=>{setOpen(next);if(next)setSearch('');}}>
    <Popover.Trigger type="button" className={'typography-source'+(linked?' is-linked':'')}
      title={row.label+': '+sourceName+' · '+(effective||'системный')}
      aria-label={row.label+': источник'} aria-pressed={linked} data-source={source}>
      <Link2 size={13} aria-hidden="true"/><ChevronDown size={10} aria-hidden="true"/>
    </Popover.Trigger>
    <Popover.Portal><Popover.Positioner positionMethod="fixed" side="bottom" align="end" sideOffset={4} collisionPadding={8}>
      <Popover.Popup className="typography-source-popup" aria-label={row.label+': источник значения'}>
        <Button className="typography-source-option" aria-pressed={source==='literal'} onClick={()=>choose('literal',effective)}>Явное значение</Button>
        <Button className="typography-source-option" aria-pressed={source==='inherit'} onClick={()=>choose('inherit')}>
          <Link2 size={14}/><span>{parentName?'Наследовать':'По умолчанию'}</span>
          {source==='inherit'&&<small>{effective||'системный'}</small>}
        </Button>
        {row.field==='fontWeight'&&<div className="typography-weight-options">
          {[[400,'Normal'],[500,'Medium'],[600,'Semibold'],[700,'Bold']].map(([value,label])=><Button key={value}
            aria-pressed={source==='literal'&&effective===String(value)} onClick={()=>choose('literal',String(value))}>{label}</Button>)}
          <label>Вес<TextInput aria-label="Числовой вес шрифта" defaultValue={effective}
            onKeyDown={e=>{if(e.key==='Enter'){e.preventDefault();e.stopPropagation();const value=Number(e.currentTarget.value);if(Number.isInteger(value)&&value>=1&&value<=1000)choose('literal',String(value));}}}/></label>
        </div>}
        {row.tokenType&&<><div className="typography-source-heading">Токены</div>
          <TextInput value={search} type="search" aria-label="Поиск токена" placeholder="Поиск токена" onChange={e=>setSearch(e.currentTarget.value)}/>
          <div className="typography-source-choices">{matching.filter(t=>t.name.toLocaleLowerCase().includes(search.trim().toLocaleLowerCase())).map(t=>{
            const result=resolveStyleField(row.field,{type:'token',tokenId:t.id},tokenMap,'Light');
            return <Button key={t.id} className="typography-source-option" aria-pressed={source==='alias'&&row.alias===t.id}
              disabled={!!result.error} onClick={()=>choose('alias',t.id)}><Link2 size={14}/><span>{t.name}</span>
              <small>{result.error??displayStyleValue(row.field,{[row.field]:result})}</small></Button>;
          })}{!matching.length&&<small>Нет совместимых токенов</small>}</div>
        </>}
      </Popover.Popup>
    </Popover.Positioner></Popover.Portal>
  </Popover.Root>;
}

const toggles = [
  {field:'fontWeight',Icon:Bold,enabled:(v:string)=>Number(v)>=600,values:['400','700']},
  {field:'fontStyle',Icon:Italic,enabled:(v:string)=>v==='Italic',values:['Normal','Italic']},
  {field:'underline',Icon:Underline,enabled:(v:string)=>v==='true',values:['false','true']},
  {field:'strikethrough',Icon:Strikethrough,enabled:(v:string)=>v==='true',values:['false','true']}
] as const;

/** Compact, reusable typography ribbon. Absence, literal and token sources are
 * represented by the same property controls, without a second override table. */
export function TypographyEditor(props:TypographyEditorProps){
  const {rows,sample,change,invalid}=props;
  const byField=(field:string)=>rows.find(row=>row.field===field)!;
  const source=(row:FieldDraft)=><SourcePicker {...props} row={row}/>;
  function field(field:string,unit?:string,Icon?:typeof ArrowLeftRight){
    const row=byField(field),direct=row.active&&row.mode==='literal',alias=row.active&&row.mode==='alias';
    const value=direct?row.direct:displayStyleValue(field,sample);
    const Input=field==='fontFamily'?FontFamilyInput:TextInput;
    return <div className={'typography-field typography-field--'+field} title={row.label}>
      {Icon&&<Icon size={16} aria-hidden="true" className="typography-field-icon"/>}
      <Input aria-label={row.label} aria-invalid={!!invalid[field]||undefined}
        readOnly={alias} value={value} placeholder={field==='fontFamily'?'Системный':undefined}
        onChange={e=>change(field,'literal',e.currentTarget.value)}/>
      {unit&&<span className="typography-unit" aria-hidden="true">{unit}</span>}
      {source(row)}
    </div>;
  }
  const color=byField('textColor'),colorValue=color.active&&color.mode==='literal'?color.direct:displayStyleValue('textColor',sample);
  const fallback=byField('fontFallback');
  return <div className="typography-editor" aria-label="Типографика">
    <div className="typography-ribbon">
      {field('fontFamily')}{field('fontSize','px')}
      <div className="typography-formatting" role="group" aria-label="Начертание">
        {toggles.map(({field,Icon,enabled,values})=>{
          const row=byField(field),on=enabled(displayStyleValue(field,sample));
          return <div key={field} className={'typography-toggle'+(on?' is-on':'')+(!row.active?' is-inherited':'')}>
            <Button className="typography-toggle-value" title={row.label} aria-label={row.label} aria-pressed={on}
              onClick={()=>change(field,'literal',values[on?0:1])}><Icon size={16}/></Button>
            {source(row)}
          </div>;
        })}
      </div>
      {field('lineHeight','×',AlignVerticalSpaceAround)}{field('letterSpacing','px',ArrowLeftRight)}
      <div className="typography-field typography-field--textColor">
        <ColorPicker label="Выбрать цвет текста" value={colorValue.slice(0,7)} onCommit={hex=>change('textColor','literal',hex+(/^#[0-9a-f]{8}$/i.test(colorValue)?colorValue.slice(7):'FF'))}/>
        <TextInput aria-label="Цвет текста" value={colorValue} aria-invalid={!!invalid.textColor||undefined}
          readOnly={color.active&&color.mode==='alias'} onChange={e=>change('textColor','literal',e.currentTarget.value)}/>
        {source(color)}
      </div>
    </div>
    <details className="typography-advanced"><summary>Дополнительно</summary>
      <label>Запасной шрифт <div className="typography-field">
        <select aria-label="Запасной шрифт" value={fallback.active?fallback.direct:displayStyleValue('fontFallback',sample)}
          onChange={e=>change('fontFallback','literal',e.currentTarget.value)}>
          <option value="SansSerif">Sans serif</option><option value="Serif">Serif</option><option value="Monospace">Monospace</option>
        </select>{source(fallback)}
      </div></label>
    </details>
  </div>;
}
