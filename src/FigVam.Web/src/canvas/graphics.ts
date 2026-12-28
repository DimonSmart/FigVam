import catalog from 'virtual:figvam-lucide';
import type {PathValue} from '../core/tokens/token-model';
import {pathData} from './path-geometry';
import type { Bounds } from './canvas-model';

const ns = 'http://www.w3.org/2000/svg';
function svgElement<K extends keyof SVGElementTagNameMap>(name: K, attrs: Record<string, string | number>): SVGElementTagNameMap[K] {
  const element = document.createElementNS(ns, name);
  for (const [key, value] of Object.entries(attrs)) element.setAttribute(key, String(value));
  return element;
}

export function renderIcon(name: string, stroke: string, thickness: number): SVGElement | null {
  const markup = Object.hasOwn(catalog, name) ? catalog[name] : undefined;
  if (!markup) return null;
  const icon = new DOMParser().parseFromString(markup, 'image/svg+xml').documentElement;
  if (icon.namespaceURI !== ns || icon.localName !== 'svg') return null;
  const svg = document.importNode(icon, true) as unknown as SVGElement;
  svg.setAttribute('stroke', stroke);
  svg.setAttribute('stroke-width', String(thickness));
  return svg;
}

export function renderLine(bounds: Bounds, direction: string, stroke: string, thickness: number,
  pattern: string, start: string, end: string): SVGSVGElement {
  const w = Math.max(0.001, bounds.width), h = Math.max(0.001, bounds.height);
  const svg = svgElement('svg', { width: '100%', height: '100%', viewBox: `0 0 ${w} ${h}`, preserveAspectRatio: 'none', overflow: 'visible' });
  const [x1,y1,x2,y2] = direction === 'Vertical' ? [w/2,0,w/2,h] :
    direction === 'Descending' ? [0,0,w,h] : direction === 'Ascending' ? [0,h,w,0] : [0,h/2,w,h/2];
  const length = Math.hypot(x2!-x1!, y2!-y1!);
  const ux = (x2!-x1!)/length, uy = (y2!-y1!)/length;
  const line = svgElement('line', { x1:x1!, y1:y1!, x2:x2!, y2:y2!, stroke, 'stroke-width':thickness, 'vector-effect':'non-scaling-stroke' });
  if (pattern === 'Dashed') line.setAttribute('stroke-dasharray', `${thickness*4} ${thickness*2}`);
  if (pattern === 'Dotted') {
    line.setAttribute('stroke-linecap','round');
    line.setAttribute('stroke-dasharray', `0 ${thickness*2.5}`);
  }
  svg.append(line);
  function arrow(style: string, x: number, y: number, dx: number, dy: number) {
    if (style !== 'Open' && style !== 'Filled') return;
    const size = Math.min(length/3, thickness*4);
    const bx = x-dx*size, by = y-dy*size;
    const points = `${bx-dy*size/2},${by+dx*size/2} ${x},${y} ${bx+dy*size/2},${by-dx*size/2}`;
    svg.append(svgElement(style === 'Filled' ? 'polygon' : 'polyline', { points, stroke, fill:style === 'Filled' ? stroke : 'none',
      'stroke-width':thickness, 'stroke-linejoin':'round', 'vector-effect':'non-scaling-stroke' }));
  }
  arrow(start,x1!,y1!,-ux,-uy);
  arrow(end,x2!,y2!,ux,uy);
  return svg;
}

export interface PathAppearance {fill:string;stroke:string;thickness:number;pattern:string;inside:boolean;gradient?:{angle:number;stops:{position:number;color:string}[]}}
let pathId=0;
export function renderPath(bounds:Bounds,geometry:PathValue,appearance:PathAppearance):SVGSVGElement {
  const w=Math.max(.001,bounds.width),h=Math.max(.001,bounds.height);
  const svg=svgElement('svg',{width:'100%',height:'100%',viewBox:`0 0 ${w} ${h}`,preserveAspectRatio:'none',overflow:'visible','data-path-geometry':''});
  const id=`figvam-path-${++pathId}`;
  const defs=svgElement('defs',{});svg.append(defs);
  let fill=geometry.closed?appearance.fill:'none';
  if(geometry.closed&&appearance.gradient){
    const angle=appearance.gradient.angle*Math.PI/180,dx=Math.sin(angle),dy=-Math.cos(angle),extent=(Math.abs(dx)*w+Math.abs(dy)*h)/2;
    const gradient=svgElement('linearGradient',{id:id+'-gradient',gradientUnits:'userSpaceOnUse',x1:w/2-dx*extent,y1:h/2-dy*extent,x2:w/2+dx*extent,y2:h/2+dy*extent});
    for(const stop of appearance.gradient.stops)gradient.append(svgElement('stop',{offset:stop.position,'stop-color':stop.color}));
    defs.append(gradient);fill=`url(#${id}-gradient)`;
  }
  const d=pathData(geometry,p=>({x:p.x*w,y:p.y*h})),inside=geometry.closed&&appearance.inside;
  if(inside){const clip=svgElement('clipPath',{id:id+'-clip'});clip.append(svgElement('path',{d,'data-path-outline':''}));defs.append(clip);}
  const shape=svgElement('path',{d,fill,stroke:appearance.stroke,'stroke-width':Math.max(0,appearance.thickness)*(inside?2:1),'vector-effect':'non-scaling-stroke','data-path-outline':''});
  if(inside)shape.setAttribute('clip-path',`url(#${id}-clip)`);
  if(appearance.pattern==='Dashed')shape.setAttribute('stroke-dasharray',`${appearance.thickness*4} ${appearance.thickness*2}`);
  if(appearance.pattern==='Dotted'){shape.setAttribute('stroke-linecap','round');shape.setAttribute('stroke-dasharray',`0 ${appearance.thickness*2.5}`);}
  svg.append(shape);return svg;
}
