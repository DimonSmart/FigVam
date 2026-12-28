import type {PathAnchor, PathPoint, PathValue} from '../core/tokens/token-model';

const mix = (a:PathPoint,b:PathPoint,t:number):PathPoint=>({x:a.x+(b.x-a.x)*t,y:a.y+(b.y-a.y)*t});
const near = (a:PathPoint,b:PathPoint)=>Math.hypot(a.x-b.x,a.y-b.y)<1e-10;
const clamp=(v:number,min:number,max:number)=>Math.max(min,Math.min(max,v));
const control=(p:PathPoint):PathPoint=>({x:clamp(p.x,-8,9),y:clamp(p.y,-8,9)});
export const anchor=(p:PathPoint):PathPoint=>({x:clamp(p.x,0,1),y:clamp(p.y,0,1)});
export const pointLimit=256;
export const canClose=(path:PathValue)=>path.points.length>=3;
export const canDelete=(path:PathValue)=>path.points.length>(path.closed?3:2);
export const segmentCount=(path:PathValue)=>path.points.length-(path.closed?0:1);
export const cubic=(a:PathAnchor,b:PathAnchor)=>!!(a.outgoing||b.incoming);
export function segmentAt(path:PathValue,index:number):readonly [PathAnchor,PathAnchor] {
  return [path.points[index]!,path.points[(index+1)%path.points.length]!];
}
export function segmentPoint(a:PathAnchor,b:PathAnchor,t:number):PathPoint {
  if(!cubic(a,b))return mix(a,b,t);
  const c=a.outgoing??a,d=b.incoming??b;
  return mix(mix(mix(a,c,t),mix(c,d,t),t),mix(mix(c,d,t),mix(d,b,t),t),t);
}
export function segmentData(a:PathAnchor,b:PathAnchor,map:(p:PathPoint)=>PathPoint):string {
  const format=(p:PathPoint)=>{const v=map(p);return `${v.x} ${v.y}`;};
  return cubic(a,b)?`C ${format(a.outgoing??a)} ${format(b.incoming??b)} ${format(b)}`:`L ${format(b)}`;
}
export function pathData(path:PathValue,map:(p:PathPoint)=>PathPoint=p=>p):string {
  const first=path.points[0];if(!first)return '';
  const start=map(first);let d=`M ${start.x} ${start.y}`;
  for(let i=0;i<segmentCount(path);i++){
    const [a,b]=segmentAt(path,i);
    if(path.closed&&i===path.points.length-1&&!cubic(a,b))break;
    d+=' '+segmentData(a,b,map);
  }
  return d+(path.closed?' Z':'');
}
export function replacePoint(path:PathValue,index:number,point:PathAnchor):PathValue {
  return {...path,points:path.points.map((p,i)=>i===index?point:p)};
}
export function moveAnchor(path:PathValue,index:number,target:PathPoint):PathValue {
  const p=path.points[index];if(!p)return path;
  const q=anchor(target),dx=q.x-p.x,dy=q.y-p.y;
  // Constrain the actual delta rather than clamping handles independently;
  // the tangent vectors and their alignment remain unchanged.
  const handles=[p.incoming,p.outgoing].filter((h):h is PathPoint=>!!h);
  const x=clamp(dx,Math.max(-p.x,...handles.map(h=>-8-h.x)),Math.min(1-p.x,...handles.map(h=>9-h.x)));
  const y=clamp(dy,Math.max(-p.y,...handles.map(h=>-8-h.y)),Math.min(1-p.y,...handles.map(h=>9-h.y)));
  const shift=(h:PathPoint|null|undefined)=>h?{x:h.x+x,y:h.y+y}:null;
  return replacePoint(path,index,{...p,x:p.x+x,y:p.y+y,incoming:shift(p.incoming),outgoing:shift(p.outgoing)});
}
function fitHandle(p:PathPoint,dx:number,dy:number,length:number):PathPoint {
  const factor=Math.min(length,dx>0?(9-p.x)/dx:dx<0?(-8-p.x)/dx:Infinity,dy>0?(9-p.y)/dy:dy<0?(-8-p.y)/dy:Infinity);
  return {x:p.x+dx*factor,y:p.y+dy*factor};
}
export function moveHandle(path:PathValue,index:number,side:'incoming'|'outgoing',target:PathPoint,independent=false):PathValue {
  const p=path.points[index];if(!p)return path;
  const q=control(target),other=side==='incoming'?'outgoing':'incoming',op=p[other];
  const dx=q.x-p.x,dy=q.y-p.y,d=Math.hypot(dx,dy);
  if(d<1e-6)return replacePoint(path,index,{...p,[side]:null,smooth:false});
  if(!p.smooth||independent)return replacePoint(path,index,{...p,[side]:q,smooth:false});
  const length=op?Math.hypot(op.x-p.x,op.y-p.y):d;
  return replacePoint(path,index,{...p,[side]:q,[other]:fitHandle(p,-dx/d,-dy/d,length),smooth:true});
}
export function makeSmooth(path:PathValue,index:number):PathValue {
  const p=path.points[index];if(!p)return path;
  if(p.smooth)return replacePoint(path,index,{...p,smooth:false});
  const prev=path.points[index-1]??(path.closed?path.points.at(-1):undefined), next=path.points[index+1]??(path.closed?path.points[0]:undefined);
  const from=prev??p,to=next??p;
  let dx=(p.outgoing?.x??to.x)-(p.outgoing?p.x:from.x),dy=(p.outgoing?.y??to.y)-(p.outgoing?p.y:from.y);
  if(Math.hypot(dx,dy)<1e-6){dx=1;dy=0;}
  const len=Math.hypot(dx,dy);
  const inLen=p.incoming?Math.max(.01,Math.hypot(p.incoming.x-p.x,p.incoming.y-p.y)):Math.max(.04,Math.hypot(p.x-from.x,p.y-from.y)/3);
  const outLen=p.outgoing?Math.max(.01,Math.hypot(p.outgoing.x-p.x,p.outgoing.y-p.y)):Math.max(.04,Math.hypot(p.x-to.x,p.y-to.y)/3);
  return replacePoint(path,index,{...p,incoming:fitHandle(p,-dx/len,-dy/len,inLen),outgoing:fitHandle(p,dx/len,dy/len,outLen),smooth:true});
}
export function removePoint(path:PathValue,index:number):PathValue {
  return canDelete(path)?{...path,points:path.points.filter((_,i)=>i!==index)}:path;
}
export function splitSegment(path:PathValue,index:number,t:number):PathValue {
  if(path.points.length>=pointLimit||index<0||index>=segmentCount(path)||t<=.005||t>=.995)return path;
  const [a,b]=segmentAt(path,index),newPoint=segmentPoint(a,b,t);
  if(newPoint.x<0||newPoint.x>1||newPoint.y<0||newPoint.y>1)return path;
  const points=[...path.points],end=(index+1)%points.length;
  if(!cubic(a,b)){points.splice(index+1,0,newPoint);return {...path,points};}
  const c=a.outgoing??a,d=b.incoming??b,p01=mix(a,c,t),p12=mix(c,d,t),p23=mix(d,b,t),q01=mix(p01,p12,t),q12=mix(p12,p23,t);
  const inControl=near(q01,newPoint)?null:q01,outControl=near(q12,newPoint)?null:q12;
  points[index]={...a,outgoing:near(a,p01)?null:p01};points[end]={...b,incoming:near(b,p23)?null:p23};
  points.splice(index+1,0,{...newPoint,incoming:inControl,outgoing:outControl,smooth:!!inControl&&!!outControl});
  return {...path,points};
}
export function closestParameter(a:PathAnchor,b:PathAnchor,target:PathPoint,map:(p:PathPoint)=>PathPoint):number {
  const distance=(t:number)=>{const p=map(segmentPoint(a,b,t));return (p.x-target.x)**2+(p.y-target.y)**2;};
  let best=0;for(let i=1;i<=40;i++)if(distance(i/40)<distance(best))best=i/40;
  let lo=Math.max(0,best-.025),hi=Math.min(1,best+.025);
  for(let i=0;i<14;i++){const l=(2*lo+hi)/3,r=(lo+2*hi)/3;if(distance(l)<distance(r))hi=r;else lo=l;}
  return (lo+hi)/2;
}
export function normalizeDraft(points:readonly PathAnchor[],closed:boolean):{path:PathValue;x:number;y:number;width:number;height:number} {
  const all=points.flatMap(p=>[p,...(p.incoming?[p.incoming]:[]),...(p.outgoing?[p.outgoing]:[])]);
  const x=Math.min(...all.map(p=>p.x)),y=Math.min(...all.map(p=>p.y));
  const width=Math.max(1,Math.max(...all.map(p=>p.x))-x),height=Math.max(1,Math.max(...all.map(p=>p.y))-y);
  const map=(point:PathPoint)=>({x:(point.x-x)/width,y:(point.y-y)/height});
  return {x,y,width,height,path:{type:'path',closed,points:points.map(p=>({...map(p),incoming:p.incoming?map(p.incoming):null,outgoing:p.outgoing?map(p.outgoing):null,smooth:p.smooth}))}};
}
