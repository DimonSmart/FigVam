import { t as translate } from "../../i18n/language";
import { useLayoutEffect, useRef, useState, type PointerEvent } from 'react';
import { Grip, X } from 'lucide-react';
import type { GuidedStep, GuidedView } from '../../canvas/guided-preview';
import { guidedPresentationOnly } from '../../canvas/guided-preview';
import { Button } from '../../ui/Button';
import { floatingOffset, floatingPlacement, type ToolbarPlacement } from '../../ui/toolbar-placement';

const titles:Record<GuidedStep['action'],string> = {
  note:translate("Подсказка"),banner:translate("Подсказка"),highlight:translate("Обратите внимание"),require:translate("Проверка экрана"),click:translate("Нажать элемент"),input:translate("Заполнить поле")
};
type Floating=Extract<ToolbarPlacement,{mode:'floating'}>;
type Point={x:number;y:number};

export function GuidedBanner({view,next,close}:{view:GuidedView;next():void;close():void}){
  const panel=useRef<HTMLElement>(null), closeButton=useRef<HTMLButtonElement>(null);
  const drag=useRef<{pointerId:number;offset:Point}|null>(null);
  const [placement,setPlacement]=useState<Floating>({mode:'floating',x:1,y:0});
  const [position,setPosition]=useState<Point|null>(null);
  const [dragging,setDragging]=useState(false);
  useLayoutEffect(()=>{closeButton.current?.focus({preventScroll:true});},[]);
  useLayoutEffect(()=>{
    const banner=panel.current,surface=banner?.parentElement;
    if(!banner||!surface)return;
    const measure=()=>{
      const next=floatingOffset(placement,{width:surface.clientWidth,height:surface.clientHeight},
        {width:banner.offsetWidth,height:banner.offsetHeight});
      setPosition(previous=>previous?.x===next.x&&previous.y===next.y?previous:next);
    };
    measure();
    const observer=new ResizeObserver(measure);observer.observe(banner);observer.observe(surface);
    return()=>observer.disconnect();
  },[placement]);
  function move(x:number,y:number){
    const banner=panel.current,surface=banner?.parentElement;
    if(!banner||!surface)return;
    const placement=floatingPlacement({x,y},{width:surface.clientWidth,height:surface.clientHeight},
      {width:banner.offsetWidth,height:banner.offsetHeight});
    if(placement.mode==='floating')setPlacement(placement);
  }
  function begin(event:PointerEvent<HTMLButtonElement>){
    const item=panel.current?.getBoundingClientRect();
    if(event.button!==0||!event.isPrimary||!item)return;
    drag.current={pointerId:event.pointerId,offset:{x:event.clientX-item.left,y:event.clientY-item.top}};
    event.currentTarget.setPointerCapture(event.pointerId);
    setDragging(true);
  }
  function pointerMove(event:PointerEvent<HTMLButtonElement>){
    const current=drag.current,surface=panel.current?.parentElement?.getBoundingClientRect();
    if(!current||current.pointerId!==event.pointerId||!surface)return;
    move(event.clientX-surface.left-current.offset.x,event.clientY-surface.top-current.offset.y);
  }
  function end(event:PointerEvent<HTMLButtonElement>){
    if(drag.current?.pointerId!==event.pointerId)return;
    drag.current=null;setDragging(false);
  }
  const title=view.phase==='complete'?translate("Сценарий завершён"):view.heading??(view.action?titles[view.action]:view.name);
  return <aside ref={panel} className="guided-banner" aria-label={translate("Ход сценария")} data-dragging={dragging}
    style={position?{left:position.x,top:position.y,right:'auto'}:undefined}>
    <div className="guided-banner-bar">
      <Button className="guided-grip" aria-label={translate("Переместить подсказку")} title={translate("Перетащите подсказку или переместите стрелками")}
        onPointerDown={begin} onPointerMove={pointerMove} onPointerUp={end} onPointerCancel={end} onLostPointerCapture={end}
        onKeyDown={event=>{
          if(!position)return;
          const amount=event.shiftKey?32:8;
          const delta=event.key==='ArrowLeft'?[-amount,0]:event.key==='ArrowRight'?[amount,0]:
            event.key==='ArrowUp'?[0,-amount]:event.key==='ArrowDown'?[0,amount]:null;
          if(!delta)return;
          event.preventDefault();move(position.x+(delta[0]??0),position.y+(delta[1]??0));
        }}>
        <Grip size={16} aria-hidden="true"/>
      </Button>
      <small>{translate("Шаг ")}{view.index}{translate(" из ")}{view.total}</small>
      <Button id="close-preview" className="guided-close" aria-label={translate("Закрыть показ")} title={translate("Закрыть показ (Esc)")} ref={closeButton} onClick={close}>
        <X size={16} aria-hidden="true"/>
      </Button>
    </div>
    <div className="guided-banner-copy" aria-live="polite">
      <strong>{title}</strong>
      {view.phase!=='complete'&&view.text&&view.text!==title&&<p>{view.text}</p>}
      {view.phase==='loading'&&<small>{translate("Открывается экран…")}</small>}
      {view.phase==='step'&&view.mode==='try'&&view.action==='input'&&<small>{translate("Введите текст и выйдите из поля.")}</small>}
      {view.phase==='blocked'&&<p role="alert">{view.message}</p>}
    </div>
    {view.phase==='step'&&(view.mode!=='try'||view.action!==undefined&&guidedPresentationOnly(view.action))&&
      <Button className="guided-next" disabled={view.busy} onClick={next}>{translate("Дальше")}</Button>}
  </aside>;
}
