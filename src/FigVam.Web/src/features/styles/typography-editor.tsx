import { Bold, Italic, Underline, Strikethrough, AlignVerticalSpaceAround, ArrowLeftRight } from 'lucide-react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import { ColorPicker } from '../../ui/ColorPicker';
import { FontFamilyInput } from '../assets/font-family-input';
import { displayStyleValue, type FieldDraft } from './style-values';

import { StyleSourcePicker, type StylePropertyEditorProps } from './style-source-picker';

export type TypographyEditorProps=StylePropertyEditorProps;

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
  const source=(row:FieldDraft)=><StyleSourcePicker {...props} row={row}/>;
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
