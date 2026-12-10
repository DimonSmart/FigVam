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
const placements=['Центр','Сверху слева','Сверху','Сверху справа','Снизу слева','Снизу','Снизу справа','Слева сверху','Слева','Слева снизу','Справа сверху','Справа','Справа снизу'];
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
    <legend>Всплывающая поверхность</legend>
    {check('Настроить размещение и поведение',c!=null,b=>onChange(b?{}:null))}
    {c!=null&&<>
      <label>Шаблон настроек<select aria-label="Шаблон настроек" value="" onChange={e=>{
        const preset=presets[e.currentTarget.value];if(preset)onChange({...preset});
      }}>
        <option value="">Выберите шаблон</option><option value="modal">Modal</option><option value="popup">Popup</option>
        <option value="tooltip">Tooltip</option><option value="drawer">Drawer</option><option value="sheet">Bottom sheet</option>
      </select></label>
      {select('Размещение',mode,['Центр','Край viewport','Относительно элемента','Точка viewport'],next=>patch({
        placementMode:next,anchorNodeId:next===2?c.anchorNodeId:undefined,
        useEventPoint:next===3&&c.useEventPoint===true,
        pointX:next===3&&!c.useEventPoint?c.pointX??0:undefined,pointY:next===3&&!c.useEventPoint?c.pointY??0:undefined,
        matchAnchorWidth:next===2&&c.matchAnchorWidth===true,dismissOnAnchorLeave:next===2&&c.dismissOnAnchorLeave===true
      }))}
      {mode!==0&&select('Позиция',c.placement??0,placements,n=>patch({placement:n}))}
      {mode===2&&<>
        <label>Anchor<select aria-label="Anchor" value={c.anchorNodeId??''} onChange={e=>patch({anchorNodeId:e.currentTarget.value||undefined})}>
          <option value="">Вызывающий элемент</option>{anchors.map(a=><option key={a.id} value={a.id}>{a.label}</option>)}
        </select></label>
        {check('Ширина как у Anchor',c.matchAnchorWidth??false,b=>patch({matchAnchorWidth:b}))}
        {check('Закрыть при уходе с Anchor',c.dismissOnAnchorLeave??false,b=>patch({dismissOnAnchorLeave:b}))}
      </>}
      {mode===3&&<>{check('Координаты события ContextMenu',c.useEventPoint??false,b=>patch({useEventPoint:b,pointX:b?undefined:0,pointY:b?undefined:0}))}{!c.useEventPoint&&<>{number('Точка X','pointX')}{number('Точка Y','pointY')}</>}</>}
      {number('Смещение X','offsetX',0)}{number('Смещение Y','offsetY',0)}
      {select('Выход за границы',c.overflowStrategy??3,['None','Shift','Flip','Flip + Shift'],n=>patch({overflowStrategy:n}))}
      {select('Режим ширины',c.widthMode??0,['Fixed','Content','Fill'],n=>patch({widthMode:n}))}
      {(c.widthMode??0)===0&&number('Ширина','width')}
      {number('Минимальная ширина','minWidth',0)}{number('Максимальная ширина','maxWidth')}
      {select('Режим высоты',c.heightMode??0,['Fixed','Content','Fill'],n=>patch({heightMode:n}))}
      {(c.heightMode??0)===0&&number('Высота','height')}
      {number('Минимальная высота','minHeight',0)}{number('Максимальная высота','maxHeight')}
      {check('Модальная',c.modal??true,b=>patch({modal:b,...(b?{interactive:true,outsideClickPolicy:c.outsideClickPolicy===2?1:c.outsideClickPolicy}:{})}))}
      {check('Интерактивная',c.interactive??true,b=>patch({interactive:b,...(!b?{modal:false}:{})}))}
      {check('Закрыть по Escape',c.dismissOnEscape??true,b=>patch({dismissOnEscape:b}))}
      {select('Клик вне поверхности',c.outsideClickPolicy??0,['Игнорировать','Закрыть','Закрыть и передать клик'],n=>patch({outsideClickPolicy:n}))}
      <label>Backdrop token<select aria-label="Backdrop token" value={c.backdropTokenId??''} onChange={e=>patch({backdropTokenId:e.currentTarget.value||null,backdropColor:null})}>
        <option value="">Без токена</option>{colorTokens.map(t=><option key={t.id} value={t.id}>{t.label}</option>)}
      </select></label>
      {!c.backdropTokenId&&<label>Backdrop (#RRGGBBAA)<TextInput placeholder="#00000066" value={c.backdropColor??''} onChange={e=>patch({backdropColor:e.currentTarget.value||null})}/></label>}
      {!validOverlayConfiguration(c)&&<p role="status">Проверьте параметры размещения, размеры и модальность.</p>}
    </>}
  </fieldset>;
}
