import { t as translate } from "../../i18n/language";
import { ArrowLeftRight } from 'lucide-react';
import { TypographyEditor as TypographyLayout, TypographyToggle, formatting, typographyProperties } from '../../ui/typography-editor';
import { TextInput } from '../../ui/Inputs';
import { ColorPicker } from '../../ui/ColorPicker';
import { FontFamilyInput } from '../assets/font-family-input';
import { displayStyleValue, type FieldDraft } from './style-values';

import { StyleSourcePicker, type StylePropertyEditorProps } from './style-source-picker';

export type TypographyEditorProps=StylePropertyEditorProps;

/** Compact, reusable typography ribbon. Absence, literal and token sources are
 * represented by the same property controls, without a second override table. */
export function TypographyEditor(props:TypographyEditorProps){
  const {rows,sample,change,invalid}=props;
  const byField=(field:string)=>rows.find(row=>row.field===field)!;
  const source=(row:FieldDraft)=><StyleSourcePicker {...props} row={row}/>;
  function field(field:string,unit?:string,Icon?:typeof ArrowLeftRight){
    const row=byField(field),direct=row.active&&row.mode==='literal',alias=row.active&&row.mode==='alias';
    const value=direct?row.direct:displayStyleValue(field,sample);
    const Input=field==='fontFamily'?FontFamilyInput:TextInput;
    return <div className={'typography-field typography-field--'+field} title={row.label}>
      {Icon&&<Icon size={16} aria-hidden="true" className="typography-field-icon"/>}
      <Input aria-label={row.label} aria-invalid={!!invalid[field]||undefined}
        readOnly={alias} value={value} placeholder={field==='fontFamily'?translate("Системный"):undefined}
        onChange={e=>change(field,'literal',e.currentTarget.value)}/>
      {unit&&<span className="typography-unit" aria-hidden="true">{unit}</span>}
      {source(row)}
    </div>;
  }
  return <TypographyLayout supported={typographyProperties} renderField={(name,unit,Icon)=>{
    if(name==='textColor'){
      const color=byField(name),colorValue=color.active&&color.mode==='literal'?color.direct:displayStyleValue(name,sample);
      return <div className="typography-field typography-field--textColor">
        <ColorPicker label={translate("Выбрать цвет текста")} value={colorValue.slice(0,7)} onCommit={hex=>change(name,'literal',hex+(/^#[0-9a-f]{8}$/i.test(colorValue)?colorValue.slice(7):'FF'))}/>
        <TextInput aria-label={translate("Цвет текста")} value={colorValue} aria-invalid={!!invalid.textColor||undefined}
          readOnly={color.active&&color.mode==='alias'} onChange={e=>change(name,'literal',e.currentTarget.value)}/>
        {source(color)}
      </div>;
    }
    if(name==='fontFallback'){
      const fallback=byField(name);
      return <label>{translate("Запасной шрифт ")}<div className="typography-field">
        <select aria-label={translate("Запасной шрифт")} value={fallback.active?fallback.direct:displayStyleValue(name,sample)}
          onChange={e=>change(name,'literal',e.currentTarget.value)}>
          <option value="SansSerif">{translate("Sans serif")}</option><option value="Serif">{translate("Serif")}</option><option value="Monospace">{translate("Monospace")}</option>
        </select>{source(fallback)}
      </div></label>;
    }
    return field(name,unit,Icon);
  }} renderFormatting={name=>{
    const row=byField(name),{enabled,values}=formatting.find(x=>x.field===name)!;
    const on=enabled(displayStyleValue(name,sample));
    return <TypographyToggle key={name} field={name} label={row.label} on={on} inherited={!row.active}
      onToggle={()=>change(name,'literal',values[on?0:1])} source={source(row)}/>;
  }}/>;
}
