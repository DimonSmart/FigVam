import { t as translate } from "../../i18n/language";
import { BorderEditor, borderDisplayValue, borderProperties, borderCorners, isBorderSide, isBorderColor, type BorderProperty, type BorderValues } from '../../ui/border-editor';
import { ColorPicker } from '../../ui/ColorPicker';
import { TextInput } from '../../ui/Inputs';
import { StyleSourcePicker, type StylePropertyEditorProps } from './style-source-picker';

/** The style adapter keeps missing properties absent until a literal or token is selected. */
export function BorderStyleEditor(props:StylePropertyEditorProps&{scope:string}){
  const {rows,sample,change,invalid}=props;
  const values:BorderValues=Object.fromEntries(borderProperties.map(name=>[name,sample[name]?.value]));
  function renderField(name:BorderProperty){
    const row=rows.find(r=>r.field===name);
    if(!row)return null;
    const direct=row.active&&row.mode==='literal',alias=row.active&&row.mode==='alias';
    const effective=borderDisplayValue(name,values);
    const value=direct?row.direct:effective;
    const corner=borderCorners.some(([field])=>field===name);
    const source=<StyleSourcePicker {...props} row={row} effectiveValue={effective}
      inheritedLabel={(corner||isBorderSide(name))&&(!props.parentName||!sample[name]?.value)?corner?translate("Общий радиус"):translate("Общая граница"):undefined}/>;
    return <div className={'border-style-value border-style-value--'+name} title={row.label}>
      {isBorderColor(name)?<>
        <ColorPicker label={translate("Выбрать цвет рамки")} value={value.slice(0,7)} onCommit={hex=>change(name,'literal',hex+(/^#[0-9a-f]{8}$/i.test(value)?value.slice(7):'FF'))}/>
        <TextInput aria-label={row.label+translate(": значение")} value={value} aria-invalid={!!invalid[name]||undefined}
          readOnly={alias} onChange={e=>change(name,'literal',e.currentTarget.value)}/>
      </>:name==='borderPattern'?<>
        <select aria-label={row.label} value={value} onChange={e=>change(name,'literal',e.currentTarget.value)}>
          <option value="Solid">{translate("Сплошная")}</option><option value="Dashed">{translate("Штриховая")}</option><option value="Dotted">{translate("Точечная")}</option>
        </select>
      </>:<>
        <TextInput aria-label={row.label+translate(": значение")} inputMode="decimal" value={value}
          aria-invalid={!!invalid[name]||undefined} readOnly={alias} onChange={e=>change(name,'literal',e.currentTarget.value)}/>
        {!corner&&<span className="border-unit" aria-hidden="true">px</span>}
      </>}
      {source}
    </div>;
  }
  return <BorderEditor key={props.scope} values={values} supported={borderProperties}
    hasIndividual={borderCorners.some(([name])=>!!sample[name]?.value||rows.some(row=>row.field===name&&row.active))}
    renderField={renderField}/>;
}
