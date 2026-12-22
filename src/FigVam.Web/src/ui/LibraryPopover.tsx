import {useEffect,useId,useRef,type ReactNode} from 'react';
import {Button} from './Button';

/** A non-modal library popup, also usable inside the modal image picker. */
export function LibraryPopover({id,triggerId,label,trigger,filtered,children}:{
  id?:string;triggerId?:string;label:string;trigger:ReactNode;filtered?:boolean;
  children:(close:()=>void)=>ReactNode;
}){
  const generated=useId(),popupId=id??generated;
  const popup=useRef<HTMLDivElement>(null),button=useRef<HTMLButtonElement>(null);
  function position(){
    const panel=popup.current,anchor=button.current;
    if(!panel?.matches(':popover-open')||!anchor)return;
    const rect=anchor.getBoundingClientRect(),margin=8;
    panel.style.left=Math.max(margin,Math.min(rect.right-panel.offsetWidth,window.innerWidth-panel.offsetWidth-margin))+'px';
    const below=window.innerHeight-rect.bottom-margin,above=rect.top-margin;
    const openAbove=below<panel.scrollHeight&&above>below;
    panel.style.maxHeight=Math.max(0,openAbove?above:below)+'px';
    panel.style.top=(openAbove?rect.top-panel.offsetHeight:rect.bottom)+'px';
  }
  useEffect(()=>{window.addEventListener('resize',position);return()=>window.removeEventListener('resize',position);},[]);
  const close=()=>{if(popup.current?.matches(':popover-open'))popup.current.hidePopover();button.current?.focus();};
  return <>
    <Button ref={button} id={triggerId} className="library-popover-trigger" data-filtered={filtered===undefined?undefined:String(filtered)} aria-label={label} title={label} popoverTarget={popupId}>{trigger}</Button>
    <div ref={popup} id={popupId} className="token-menu library-popover" popover="auto" role="group" aria-label={label} onToggle={position}>{children(close)}</div>
  </>;
}
