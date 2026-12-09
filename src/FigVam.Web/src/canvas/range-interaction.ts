import type { RangePart } from './canvas-model';
import { validNumeric } from './numeric-interaction';

export interface RangeInteraction {
  part:RangePart;read():number;draft(value:number):void;change(value:number):void;state(flags:number):void;dragging?:boolean;
}
const entries=new WeakMap<HTMLElement,RangeInteraction|undefined>();
const installed=new WeakSet<HTMLElement>();
export const rangeInteraction=(el:HTMLElement)=>entries.get(el);

// Match the server's normalized interval: inset by half the thumb on
// each end and use the same minimum-origin step grid as Preview.
export function quantizeRange(raw:number,min:number,max:number,step:number):number|null{
  if(![raw,min,max,step].every(Number.isFinite)||max<=min||step<=0)return null;
  const count=Math.floor((max-min)/step+1e-9);
  const index=Math.max(0,Math.min(count,Math.round((raw-min)/step)));
  const result=min+index*step;
  const value=result>max&&result-max<=1e-12*step?max:result<min&&min-result<=1e-12*step?min:result;
  return validNumeric(value,{minimum:min,maximum:max,step})?value:null;
}
export function rangeAt(point:number,start:number,length:number,thumb:number,vertical:boolean,min:number,max:number,step:number):number|null{
  const inset=Math.min(length/2,Math.max(0,thumb/2)),span=length-2*inset;
  if(span<=0)return null;
  const ratio=Math.max(0,Math.min(1,(point-start-inset)/span));
  return quantizeRange(min+(max-min)*(vertical?1-ratio:ratio),min,max,step);
}
export function bindRangePart(el:HTMLElement,next:RangeInteraction|undefined){
  const previous=entries.get(el);
  if(next)next.dragging=previous?.dragging&&next.part.enabled;
  entries.set(el,next);
  if(!next?.part.enabled&&previous?.dragging){const event=new Event('figvam-range-cancel');el.dispatchEvent(event);}
  if(!next||installed.has(el))return;
  installed.add(el);
  let flags=0,pointer:number|null=null,last:number|null=null;
  const native=el instanceof HTMLInputElement;
  const active=()=>{const c=entries.get(el);return c?.part.enabled&&!el.closest('[inert]')?c:null;};
  const state=(flag:number,on:boolean)=>{
    const c=active();if(!c)return;
    const value=on?flags|flag:flags&~flag;
    if(flags!==value){flags=value;c.state(flags);}
  };
  function publish(value:number|null){
    const c=active();if(!c||value===null||!Number.isFinite(value))return;
    if(value===(last??c.read()))return;
    last=value;c.draft(value);c.change(value);
  }
  function point(event:PointerEvent){
    const c=active();if(!c)return;
    const p=c.part,vertical=p.orientation==='Vertical';
    const root=el.closest('[data-preview-screen]');
    const rect=(id?:string)=>id?root?.querySelector<HTMLElement>('[data-visual-node="'+CSS.escape(id)+'"]')?.getBoundingClientRect():undefined;
    const reference=rect(p.referenceId)??el.getBoundingClientRect(),thumb=rect(p.thumbId);
    publish(rangeAt(vertical?event.clientY:event.clientX,vertical?reference.top:reference.left,
      vertical?reference.height:reference.width,thumb?(vertical?thumb.height:thumb.width):0,
      vertical,p.minimum,p.maximum,p.step));
  }
  function end(){
    const c=entries.get(el);if(c)c.dragging=false;
    const id=pointer;pointer=null;last=null;
    if(id!==null&&el.hasPointerCapture(id))el.releasePointerCapture(id);
    state(2,false);
  }
  el.addEventListener('pointerenter',()=>state(1,true));
  el.addEventListener('pointerleave',()=>state(1,false));
  el.addEventListener('focus',()=>state(4,true));
  el.addEventListener('blur',()=>{state(4,false);if(pointer===null)state(2,false);});
  el.addEventListener('pointerdown',event=>{
    const c=active();if(!c||event.button!==0)return;
    last=null;state(2,true);
    if(native)return;
    event.preventDefault();el.focus({preventScroll:true});pointer=event.pointerId;c.dragging=true;
    el.setPointerCapture(pointer);point(event);
  });
  el.addEventListener('pointermove',event=>{if(pointer===event.pointerId){if(active())point(event);else end();}});
  el.addEventListener('pointerup',event=>{if(pointer===event.pointerId){point(event);end();}else if(native){state(2,false);last=null;}});
  el.addEventListener('pointercancel',end);el.addEventListener('lostpointercapture',end);el.addEventListener('figvam-range-cancel',end);
  if(native){
    el.addEventListener('input',()=>{const c=active();if(c)publish(quantizeRange(el.valueAsNumber,c.part.minimum,c.part.maximum,c.part.step));});
    el.addEventListener('change',()=>{last=null;});
    return;
  }
  el.addEventListener('keydown',event=>{
    const c=active();if(!c)return;
    const p=c.part;
    const raw=event.key==='Home'?p.minimum:event.key==='End'?p.maximum:
      event.key==='ArrowRight'||event.key==='ArrowUp'?c.read()+p.step:
      event.key==='ArrowLeft'||event.key==='ArrowDown'?c.read()-p.step:
      event.key==='PageUp'?c.read()+p.step*10:event.key==='PageDown'?c.read()-p.step*10:null;
    if(raw===null)return;
    event.preventDefault();state(2,true);last=null;publish(quantizeRange(raw,p.minimum,p.maximum,p.step));last=null;
  });
  el.addEventListener('keyup',()=>state(2,false));
}
