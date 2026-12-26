import { t as translate } from "../../i18n/language";
import { useState } from 'react';
import { Popover } from '@base-ui/react/popover';
import { Link2, ChevronDown } from 'lucide-react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import { isBorderProperty, borderDisplayValue } from '../../ui/border-editor';
import { normalizedTokenType, normalizedTokenCategory } from '../../core/tokens/token-resolution';
import { isTypographyField, type DesignToken } from '../../core/tokens/token-model';
import { displayStyleValue, resolveStyleField, type FieldDraft, type StyleSample } from './style-values';

export type StyleSource = 'inherit' | 'literal' | 'alias';
export interface StylePropertyEditorProps {
  rows: FieldDraft[];
  tokens: DesignToken[];
  sample: StyleSample;
  parentName: string;
  invalid: Readonly<Record<string,string>>;
  change(field:string,source:StyleSource,value?:string):void;
}

/** One source picker for explicit values, inherited values and compatible tokens. */
export function StyleSourcePicker({row,tokens,sample,parentName,change,effectiveValue,inheritedLabel}:StylePropertyEditorProps&{row:FieldDraft;effectiveValue?:string;inheritedLabel?:string}){
  const [open,setOpen]=useState(false),[search,setSearch]=useState('');
  const source:StyleSource=!row.active?'inherit':row.mode;
  const effective=effectiveValue??displayStyleValue(row.field,sample);
  const linked=source==='alias'||source==='inherit'&&!!(parentName||inheritedLabel);
  const token=tokens.find(t=>t.id===row.alias);
  const sourceName=source==='alias'?(translate("Токен: ")+(token?.name??translate("Недоступный"))):source==='inherit'?(inheritedLabel??(parentName?translate("Наследуется: ")+parentName:translate("По умолчанию"))):translate("Явное значение");
  const matching=open&&row.tokenType?tokens.filter(t=>
    normalizedTokenType(t.type)===row.tokenType&&normalizedTokenCategory(t.category)===row.category||
    isTypographyField(row.field)&&normalizedTokenType(t.type)==='Typography'||
    row.category==='Radius'&&normalizedTokenType(t.type)==='Geometry'): [];
  const tokenMap=new Map(tokens.map(t=>[t.id,t]));
  const choose=(mode:StyleSource,value?:string)=>{change(row.field,mode,value);setOpen(false);};
  return <Popover.Root open={open} onOpenChange={next=>{setOpen(next);if(next)setSearch('');}}>
    <Popover.Trigger type="button" className={'style-source'+(linked?' is-linked':'')}
      title={row.label+': '+sourceName+' · '+(effective||translate("системный"))}
      aria-label={row.label+translate(": источник")} aria-pressed={linked} data-source={source}>
      <Link2 size={13} aria-hidden="true"/><ChevronDown size={10} aria-hidden="true"/>
    </Popover.Trigger>
    <Popover.Portal><Popover.Positioner positionMethod="fixed" side="bottom" align="end" sideOffset={4} collisionPadding={8}>
      <Popover.Popup className="style-source-popup" aria-label={row.label+translate(": источник значения")}>
        <Button className="style-source-option" aria-pressed={source==='literal'} onClick={()=>choose('literal',effective)}>{translate("Явное значение")}</Button>
        <Button className="style-source-option" aria-pressed={source==='inherit'} onClick={()=>choose('inherit')}>
          <Link2 size={14}/><span>{inheritedLabel??(parentName?translate("Наследовать"):translate("По умолчанию"))}</span>
          {source==='inherit'&&<small>{effective||translate("системный")}</small>}
        </Button>
        {row.field==='fontWeight'&&<div className="typography-weight-options">
          {[[400,'Normal'],[500,'Medium'],[600,'Semibold'],[700,'Bold']].map(([value,label])=><Button key={value}
            aria-pressed={source==='literal'&&effective===String(value)} onClick={()=>choose('literal',String(value))}>{label}</Button>)}
          <label>{translate("Вес")}<TextInput aria-label={translate("Числовой вес шрифта")} defaultValue={effective}
            onKeyDown={e=>{if(e.key==='Enter'){e.preventDefault();e.stopPropagation();const value=Number(e.currentTarget.value);if(Number.isInteger(value)&&value>=1&&value<=1000)choose('literal',String(value));}}}/></label>
        </div>}
        {row.tokenType&&<><div className="style-source-heading">{translate("Токены")}</div>
          <TextInput value={search} type="search" aria-label={translate("Поиск токена")} placeholder={translate("Поиск токена")} onChange={e=>setSearch(e.currentTarget.value)}/>
          <div className="style-source-choices">{matching.filter(t=>t.name.toLocaleLowerCase().includes(search.trim().toLocaleLowerCase())).map(t=>{
            const result=resolveStyleField(row.field,{type:'token',tokenId:t.id},tokenMap,'Light');
            return <Button key={t.id} className="style-source-option" aria-pressed={source==='alias'&&row.alias===t.id}
              disabled={!!result.error} onClick={()=>choose('alias',t.id)}><Link2 size={14}/><span>{t.name}</span>
              <small>{result.error??(isBorderProperty(row.field)?borderDisplayValue(row.field,{[row.field]:result.value}):displayStyleValue(row.field,{[row.field]:result}))}</small></Button>;
          })}{!matching.length&&<small>{translate("Нет совместимых токенов")}</small>}</div>
        </>}
      </Popover.Popup>
    </Popover.Positioner></Popover.Portal>
  </Popover.Root>;
}
