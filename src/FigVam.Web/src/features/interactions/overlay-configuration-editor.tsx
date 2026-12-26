import { t as translate } from "../../i18n/language";
import type { ActionDraft } from './interaction-model';
import { validOverlayConfiguration } from './interaction-model';
import { Checkbox, TextInput } from '../../ui/Inputs';

type Configuration=NonNullable<ActionDraft['configuration']>;
interface Props {
  value:ActionDraft['configuration'];
  onChange(next:Configuration|null):void;
  anchors:readonly {id:string;label:string}[];
  colorTokens:readonly {id:string;label:string}[];
}
const placements=[translate("Центр"),translate("Сверху слева"),translate("Сверху"),translate("Сверху справа"),translate("Снизу слева"),translate("Снизу"),translate("Снизу справа"),translate("Слева сверху"),translate("Слева"),translate("Слева снизу"),translate("Справа сверху"),translate("Справа"),translate("Справа снизу")];
const presets:Record<string,Configuration>={
  modal:{modal:true,backdropColor:'#00000066',outsideClickPolicy:1},
  popup:{modal:false,placementMode:2,placement:4,outsideClickPolicy:1},
  tooltip:{modal:false,interactive:false,placementMode:2,placement:1,dismissOnAnchorLeave:true,dismissOnEscape:false},
  drawer:{modal:true,placementMode:1,placement:11,heightMode:2,backdropColor:'#00000066',outsideClickPolicy:1},
  sheet:{modal:true,placementMode:1,placement:5,widthMode:2,backdropColor:'#00000066',outsideClickPolicy:1}
};

export function OverlayConfigurationEditor({value,onChange,anchors,colorTokens}:Props){
  const c=value;
  const patch=(changes:Partial<Configuration>)=>onChange({...c,...changes});
  const select=(label:string,current:number,options:readonly string[],change:(n:number)=>void)=>
    <label>{label}<select aria-label={label} value={current} onChange={e=>change(Number(e.currentTarget.value))}>
      {options.map((option,i)=><option key={i} value={i}>{option}</option>)}
    </select></label>;
  const number=(label:string,key:'width'|'height'|'minWidth'|'minHeight'|'maxWidth'|'maxHeight'|'offsetX'|'offsetY'|'pointX'|'pointY',fallback:number|null=null)=>
    <label>{label}<TextInput type="number" step="any" value={c?.[key]??fallback??''}
      onChange={e=>patch({[key]:e.currentTarget.value===''?undefined:Number(e.currentTarget.value)})}/></label>;
  const check=(label:string,checked:boolean,change:(b:boolean)=>void)=>
    <label className="ui-checkbox-row"><span>{label}</span><Checkbox aria-label={label} checked={checked} onChange={e=>change(e.currentTarget.checked)}/></label>;
  const mode=c?.placementMode??0;
  return <fieldset className="overlay-configuration">
    <legend>{translate("Всплывающая поверхность")}</legend>
    {check(translate("Настроить размещение и поведение"),c!=null,b=>onChange(b?{}:null))}
    {c!=null&&<>
      <label>{translate("Шаблон настроек")}<select aria-label={translate("Шаблон настроек")} value="" onChange={e=>{
        const preset=presets[e.currentTarget.value];if(preset)onChange({...preset});
      }}>
        <option value="">{translate("Выберите шаблон")}</option><option value="modal">{translate("Modal")}</option><option value="popup">{translate("Popup")}</option>
        <option value="tooltip">{translate("Tooltip")}</option><option value="drawer">{translate("Drawer")}</option><option value="sheet">{translate("Bottom sheet")}</option>
      </select></label>
      {select(translate("Размещение"),mode,[translate("Центр"),translate("Край viewport"),translate("Относительно элемента"),translate("Точка viewport")],next=>patch({
        placementMode:next,anchorNodeId:next===2?c.anchorNodeId:undefined,
        useEventPoint:next===3&&c.useEventPoint===true,
        pointX:next===3&&!c.useEventPoint?c.pointX??0:undefined,pointY:next===3&&!c.useEventPoint?c.pointY??0:undefined,
        matchAnchorWidth:next===2&&c.matchAnchorWidth===true,dismissOnAnchorLeave:next===2&&c.dismissOnAnchorLeave===true
      }))}
      {mode!==0&&select(translate("Позиция"),c.placement??0,placements,n=>patch({placement:n}))}
      {mode===2&&<>
        <label>{translate("Anchor")}<select aria-label={translate("Anchor")} value={c.anchorNodeId??''} onChange={e=>patch({anchorNodeId:e.currentTarget.value||undefined})}>
          <option value="">{translate("Вызывающий элемент")}</option>{anchors.map(a=><option key={a.id} value={a.id}>{a.label}</option>)}
        </select></label>
        {check(translate("Ширина как у Anchor"),c.matchAnchorWidth??false,b=>patch({matchAnchorWidth:b}))}
        {check(translate("Закрыть при уходе с Anchor"),c.dismissOnAnchorLeave??false,b=>patch({dismissOnAnchorLeave:b}))}
      </>}
      {mode===3&&<>{check(translate("Координаты события ContextMenu"),c.useEventPoint??false,b=>patch({useEventPoint:b,pointX:b?undefined:0,pointY:b?undefined:0}))}{!c.useEventPoint&&<>{number(translate("Точка X"),'pointX')}{number(translate("Точка Y"),'pointY')}</>}</>}
      {number(translate("Смещение X"),'offsetX',0)}{number(translate("Смещение Y"),'offsetY',0)}
      {select(translate("Выход за границы"),c.overflowStrategy??3,['None','Shift','Flip','Flip + Shift'],n=>patch({overflowStrategy:n}))}
      {select(translate("Режим ширины"),c.widthMode??0,['Fixed','Content','Fill'],n=>patch({widthMode:n}))}
      {(c.widthMode??0)===0&&number(translate("Ширина"),'width')}
      {number(translate("Минимальная ширина"),'minWidth',0)}{number(translate("Максимальная ширина"),'maxWidth')}
      {select(translate("Режим высоты"),c.heightMode??0,['Fixed','Content','Fill'],n=>patch({heightMode:n}))}
      {(c.heightMode??0)===0&&number(translate("Высота"),'height')}
      {number(translate("Минимальная высота"),'minHeight',0)}{number(translate("Максимальная высота"),'maxHeight')}
      {check(translate("Модальная"),c.modal??true,b=>patch({modal:b,...(b?{interactive:true,outsideClickPolicy:c.outsideClickPolicy===2?1:c.outsideClickPolicy}:{})}))}
      {check(translate("Интерактивная"),c.interactive??true,b=>patch({interactive:b,...(!b?{modal:false}:{})}))}
      {check(translate("Закрыть по Escape"),c.dismissOnEscape??true,b=>patch({dismissOnEscape:b}))}
      {select(translate("Клик вне поверхности"),c.outsideClickPolicy??0,[translate("Игнорировать"),translate("Закрыть"),translate("Закрыть и передать клик")],n=>patch({outsideClickPolicy:n}))}
      <label>{translate("Backdrop token")}<select aria-label={translate("Backdrop token")} value={c.backdropTokenId??''} onChange={e=>patch({backdropTokenId:e.currentTarget.value||null,backdropColor:null})}>
        <option value="">{translate("Без токена")}</option>{colorTokens.map(t=><option key={t.id} value={t.id}>{t.label}</option>)}
      </select></label>
      {!c.backdropTokenId&&<label>{translate("Backdrop (#RRGGBBAA)")}<TextInput placeholder="#00000066" value={c.backdropColor??''} onChange={e=>patch({backdropColor:e.currentTarget.value||null})}/></label>}
      {!validOverlayConfiguration(c)&&<p role="status">{translate("Проверьте параметры размещения, размеры и модальность.")}</p>}
    </>}
  </fieldset>;
}
