import { t as translate } from "../../i18n/language";
import { useRef } from 'react';
import { ChevronLeft, ChevronRight, PanelLeft, PanelRight, X } from 'lucide-react';
import { Button } from '../../ui/Button';
import type { PanelSide } from './workspace-panels';

interface Props {
  side: PanelSide;
  collapsed: boolean;
  drawer: boolean;
  width: number;
  min: number;
  max: number;
  resize(width: number): void;
  toggle(): void;
}
export function WorkspaceDivider({side, collapsed, drawer, width, min, max, resize, toggle}: Props) {
  const drag = useRef<{ x: number; width: number } | null>(null);
  const left = side === 'left';
  const direction = left ? 1 : -1;
  const panel = left ? translate("слои") : translate("инспектор");
  const controls = left ? 'workspace-layers' : 'workspace-inspector';
  const Icon = drawer ? collapsed ? left ? PanelLeft : PanelRight : X : left !== collapsed ? ChevronLeft : ChevronRight;
  return <div className={'workspace-divider workspace-divider--'+side+(collapsed?' is-collapsed':'')}>
    {!collapsed&&!drawer&&<div className="workspace-resize-handle" role="separator" aria-orientation="vertical"
      aria-label={translate("Изменить ширину: ")+panel} aria-controls={controls} aria-valuemin={min} aria-valuemax={max}
      aria-valuenow={width} aria-valuetext={width+' px'} tabIndex={0}
      onPointerDown={event=>{
        if(event.button!==0)return;
        drag.current={x:event.clientX,width};
        event.currentTarget.setPointerCapture(event.pointerId);
        event.preventDefault();
      }}
      onPointerMove={event=>{if(drag.current)resize(drag.current.width+direction*(event.clientX-drag.current.x));}}
      onPointerUp={()=>{drag.current=null;}}
      onPointerCancel={()=>{drag.current=null;}}
      onLostPointerCapture={()=>{drag.current=null;}}
      onKeyDown={event=>{
        if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
        event.preventDefault();
        resize(event.key==='Home'?min:event.key==='End'?max:width+direction*(event.key==='ArrowRight'?16:-16));
      }}/>}
    <Button className="workspace-collapse sidebar-toggle" title={(collapsed?translate("Показать "):translate("Скрыть "))+panel}
      aria-label={translate("Показать или скрыть ")+panel} aria-controls={controls} aria-expanded={!collapsed} onClick={toggle}>
      <Icon size={drawer?20:16} viewBox={drawer?undefined:'7 4 10 16'} strokeWidth={2.25} aria-hidden="true"/>
      {drawer&&<span>{left?translate("Слои"):translate("Инспектор")}</span>}
    </Button>
  </div>;
}
