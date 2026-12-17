import type { Bounds } from './canvas-model';

export const resizeHandles = ['NW','N','NE','W','E','SW','S','SE'] as const;
export type ResizeHandle = typeof resizeHandles[number];
export interface ResizeCapabilities { horizontal:boolean; vertical:boolean }
export interface SizeRange { min:number; max:number }
export function resizeAxisAvailable(mode:string|undefined,stretch:boolean,inFlow:boolean,editable:{size:boolean;leading:boolean;trailing:boolean}):boolean {
  return !inFlow&&stretch?editable.leading&&editable.trailing:
    editable.size&&(!mode||mode==='Fixed')&&(inFlow||editable.leading);
}
export const handleAxes = (handle:ResizeHandle) => ({
  x: handle.includes('W') ? -1 : handle.includes('E') ? 1 : 0,
  y: handle.includes('N') ? -1 : handle.includes('S') ? 1 : 0
});
export function availableHandles(caps:ResizeCapabilities):ResizeHandle[] {
  return resizeHandles.filter(handle => {
    const {x,y}=handleAxes(handle);
    return (!x||caps.horizontal)&&(!y||caps.vertical);
  });
}
export interface ResizeRequest {
  initialBounds:Bounds; handle:ResizeHandle; deltaX:number; deltaY:number;
  preserveAspectRatio:boolean; resizeFromCenter:boolean;
  horizontal:SizeRange; vertical:SizeRange; capabilities:ResizeCapabilities;
}
const clamp=(value:number,range:SizeRange)=>Math.max(0,range.min,Math.min(range.max,value));
/** Local coordinates; clamp before moving the leading edge. Never flip a node. */
export function resizeBounds(request:ResizeRequest):Bounds {
  const {initialBounds:b,handle,deltaX,deltaY,resizeFromCenter:center,capabilities:c}=request;
  if(![b.x,b.y,b.width,b.height,deltaX,deltaY].every(Number.isFinite)||(!deltaX&&!deltaY)||request.horizontal.min>request.horizontal.max||request.vertical.min>request.vertical.max)return {...b};
  const axes=handleAxes(handle),x=c.horizontal?axes.x:0,y=c.vertical?axes.y:0;
  const multiplier=center?2:1;
  let width=x?clamp(b.width+x*deltaX*multiplier,request.horizontal):b.width;
  let height=y?clamp(b.height+y*deltaY*multiplier,request.vertical):b.height;
  const ratio=request.preserveAspectRatio&&c.horizontal&&c.vertical&&b.width>0&&b.height>0;
  if(ratio){
    const dx=x?x*deltaX*multiplier/b.width:0,dy=y?y*deltaY*multiplier/b.height:0;
    const factor=Math.max(0,request.horizontal.min/b.width,request.vertical.min/b.height,
      Math.min(request.horizontal.max/b.width,request.vertical.max/b.height,1+(Math.abs(dx)>=Math.abs(dy)?dx:dy)));
    if(!Number.isFinite(factor)||factor>request.horizontal.max/b.width||factor>request.vertical.max/b.height)return {...b};
    width=b.width*factor;height=b.height*factor;
  }
  const offset=(direction:number,old:number,next:number)=>center||direction===0?(old-next)/2:direction<0?old-next:0;
  const result={x:b.x+offset(x,b.width,width),y:b.y+offset(y,b.height,height),width,height};
  return Object.values(result).every(Number.isFinite)?result:{...b};
}
