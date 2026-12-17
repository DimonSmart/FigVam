import type { ResizeHandle } from './resize-geometry';
import { handleAxes } from './resize-geometry';

const ns='http://www.w3.org/2000/svg';
type Point={x:number;y:number};
const svg=<K extends keyof SVGElementTagNameMap>(tag:K)=>document.createElementNS(ns,tag);
const cursors=['ew-resize','nwse-resize','ns-resize','nesw-resize'];
const round=(v:number)=>Math.round(v*100)/100;
export function createSelectionOverlay(viewport:HTMLElement){
  const host=svg('svg');
  host.classList.add('canvas-selection-overlay');
  host.setAttribute('aria-hidden','true');
  viewport.append(host);
  function paint(items:readonly {id:string;wrapper:HTMLElement;matrix:DOMMatrixReadOnly;handles:readonly ResizeHandle[]}[],scale:number,label?:string){
    const origin=viewport.getBoundingClientRect();
    const fragment=document.createDocumentFragment();
    for(const {id,wrapper,matrix,handles} of items){
      if(!wrapper.isConnected||!wrapper.getClientRects().length||getComputedStyle(wrapper).visibility==='hidden')continue;
      const rect=wrapper.getBoundingClientRect();
      if(rect.width<=0||rect.height<=0)continue;
      const style=getComputedStyle(wrapper),w=parseFloat(style.width),h=parseFloat(style.height);
      if(!Number.isFinite(w)||!Number.isFinite(h))continue;
      const dx={x:matrix.a*w*scale,y:matrix.b*w*scale},dy={x:matrix.c*h*scale,y:matrix.d*h*scale};
      const start={x:rect.left-origin.left-viewport.clientLeft-Math.min(0,dx.x,dy.x,dx.x+dy.x),
        y:rect.top-origin.top-viewport.clientTop-Math.min(0,dx.y,dy.y,dx.y+dy.y)};
      const p=(x:number,y:number):Point=>({x:start.x+dx.x*x+dy.x*y,y:start.y+dx.y*x+dy.y*y});
      const corners=[p(0,0),p(1,0),p(1,1),p(0,1)];
      const group=svg('g');group.dataset.selectionFor=id;
      const outline=svg('polygon');outline.classList.add('canvas-selection-outline');
      outline.setAttribute('points',corners.map(q=>round(q.x)+','+round(q.y)).join(' '));
      group.append(outline);
      // Keep screen-space hit targets at every zoom. Spread handles outward for
      // tiny objects instead of shrinking the target or stacking several targets.
      const size=7,hit=12;
      function direction(element:SVGElement,handle:ResizeHandle){
        element.dataset.resizeHandle=handle;
        const axes=handleAxes(handle),v=matrix.transformPoint(new DOMPoint(axes.x,axes.y,0,0));
        element.style.cursor=cursors[((Math.round(Math.atan2(v.y,v.x)/(Math.PI/4))%4)+4)%4]!;
      }
      for(const handle of handles){
        const {x,y}=handleAxes(handle);
        if(x&&y)continue;
        const a=p(x<0?0:x>0?1:0,y<0?0:y>0?1:0),b=p(x<0?0:x>0?1:1,y<0?0:y>0?1:1);
        const line=svg('line');line.classList.add('canvas-resize-edge');direction(line,handle);
        line.setAttribute('x1',String(a.x));line.setAttribute('y1',String(a.y));line.setAttribute('x2',String(b.x));line.setAttribute('y2',String(b.y));
        line.setAttribute('stroke-width',String(hit));group.append(line);
      }
      for(const handle of [...handles].sort((a,b)=>a.length-b.length)){
        const {x,y}=handleAxes(handle);
        const lx=Math.hypot(dx.x,dx.y),ly=Math.hypot(dy.x,dy.y);
        const q=p((x+1)/2+x*Math.max(0,34-lx)/Math.max(lx,1e-9)/2,
          (y+1)/2+y*Math.max(0,34-ly)/Math.max(ly,1e-9)/2);
        const marker=svg('rect');marker.classList.add('canvas-resize-handle');direction(marker,handle);
        marker.setAttribute('x',String(q.x-hit/2));marker.setAttribute('y',String(q.y-hit/2));
        marker.setAttribute('width',String(hit));marker.setAttribute('height',String(hit));
        group.append(marker);
        const visible=svg('rect');visible.classList.add('canvas-resize-marker');
        visible.setAttribute('x',String(q.x-size/2));visible.setAttribute('y',String(q.y-size/2));
        visible.setAttribute('width',String(size));visible.setAttribute('height',String(size));group.append(visible);
      }
      if(label&&handles.length){
        const caption=svg('text');caption.classList.add('canvas-resize-caption');const q=p(.5,1);
        caption.setAttribute('x',String(q.x));caption.setAttribute('y',String(q.y+18));caption.textContent=label;group.append(caption);
      }
      fragment.append(group);
    }
    host.replaceChildren(fragment);
  }
  return {paint,dispose:()=>host.remove()};
}
