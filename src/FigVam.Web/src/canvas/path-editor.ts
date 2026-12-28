import {t} from '../i18n/language';
import type {PathAnchor, PathPoint, PathValue} from '../core/tokens/token-model';
import type {CanvasModel} from './canvas-model';
import {authoredParent,isComponentVisual} from './canvas-model';
import {inheritedLock} from './visual-geometry';
import type {NodeEdit} from '../features/editor/node-command';
import {canClose,canDelete,closestParameter,makeSmooth,moveAnchor,moveHandle,normalizeDraft,pathData,pointLimit,removePoint,segmentAt,segmentCount,segmentData,splitSegment} from './path-geometry';

export interface PathEditingState {mode:'draw'|'edit'|'selected';closed:boolean;selected:boolean;smooth:boolean;canClose:boolean;canDelete:boolean;canFinish:boolean}
export type PathEditingAction='edit'|'finish'|'cancel'|'close'|'smooth'|'delete';
interface Context {screenId?:string|null;documentId?:string|null;authoringRoot?:string|null;variantId?:string|null;authoringVariant?:string|null;preview?:boolean;documentRole:string|null;revision:number|null;selection?:{id:string}|null;selectedIds?:readonly string[]}
interface Options {viewport:HTMLElement;boundary:HTMLElement;getContext():Context;getModel():CanvasModel|null;getScale():number;editBatch(ops:NodeEdit[],revision:number,settle:(confirmed:boolean)=>void):boolean;isEditPending():boolean;setHint(hint:string):void;onState(state:PathEditingState|null):void}
type Drag={pointer:number;start:PathPoint;revision:number;scale:number;initial:PathValue;path:PathValue;index:number;side:'anchor'|'incoming'|'outgoing'|'pen';moved:boolean};
const ns='http://www.w3.org/2000/svg';
const svg=<K extends keyof SVGElementTagNameMap>(tag:K,attrs:Record<string,string|number>={})=>{
  const element=document.createElementNS(ns,tag);for(const [key,value] of Object.entries(attrs))element.setAttribute(key,String(value));return element;
};
const numeric=(value:number)=>({type:'number' as const,value});
const coord=(event:PointerEvent):PathPoint=>({x:event.clientX,y:event.clientY});

// Owns only the transient, screen-space vector authoring overlay. The persisted
// geometry is always sent through the ordinary revision-aware node edit pipeline.
export function createPathEditor({viewport,boundary,getContext,getModel,getScale,editBatch,isEditPending,setHint,onState}:Options){
  const host=svg('svg',{'aria-hidden':'true','data-path-editor':''});host.classList.add('canvas-path-overlay');viewport.append(host);
  let mode:'draw'|'edit'|null=null,screen:string|null=null,documentId:string|null=null,revision:number|null=null,nodeId:string|null=null,selected=-1;
  let draft:PathValue={type:'path',closed:false,points:[]},drag:Drag|null=null;
  let published='';
  const writable=()=>{const context=getContext();return !context.preview&&!context.authoringVariant&&['Owner','Editor'].includes(context.documentRole??'');};
  function modelReady(){const model=getModel();return writable()&&model&&model.revision===getContext().revision?model:null;}
  function target(id:string|null=nodeId,fresh=true){
    const model=fresh?modelReady():getModel(),node=id?model?.nodes.get(id):undefined;
    if(!model||!node||node.kind!=='Path'||node.designOccurrence||isComponentVisual(node)||inheritedLock(model,node.id))return null;
    const geometry=node.properties.pathData??model.kinds.get('Path')?.properties.pathData?.defaultValue;
    const pathSvg=boundary.querySelector<SVGSVGElement>(`[data-visual-node="${CSS.escape(node.id)}"] > .visual-surface > svg[data-path-geometry]`);
    if(geometry?.type!=='path'||!pathSvg||!pathSvg.getClientRects().length)return null;
    return {model,node,geometry,pathSvg};
  }
  function geometry(){return mode==='draw'?draft:drag?.path??target(nodeId,false)?.geometry??null;}
  function publish(){const available=!mode&&getContext().selection?.id&&(getContext().selectedIds?.length??1)===1?target(getContext().selection!.id):null;
    const path=geometry()??available?.geometry,point=mode?path?.points[selected]:undefined,displayMode=mode??(available?'selected':null);
    const value:PathEditingState|null=displayMode&&path?{mode:displayMode,closed:path.closed,selected:!!point,smooth:!!point?.smooth,canClose:canClose(path),canDelete:mode==='edit'&&!!point&&canDelete(path),canFinish:path.points.length>=2}:null;
    const key=JSON.stringify(value);if(key!==published){published=key;onState(value);}}
  function hint(){if(mode==='draw')setHint(t('Перо: клик — угол, протягивание — гладкая точка. Enter — завершить, первая точка — замкнуть, Esc — отменить.'));
    else if(mode==='edit')setHint(t('Контур: перетаскивайте точки и ручки; клик по сегменту вставляет точку; Alt — независимая ручка; Esc — выйти.'));}
  function mapViewport(p:PathPoint):PathPoint{const r=viewport.getBoundingClientRect();return {x:p.x-r.left-viewport.clientLeft,y:p.y-r.top-viewport.clientTop};}
  function drawToClient(p:PathPoint):PathPoint{const r=boundary.getBoundingClientRect(),scale=getScale();return {x:r.left+p.x*scale,y:r.top+p.y*scale};}
  function clientToDraw(p:PathPoint):PathPoint{const r=boundary.getBoundingClientRect(),scale=getScale();return {x:(p.x-r.left)/scale,y:(p.y-r.top)/scale};}
  function mapEdit(p:PathPoint):PathPoint|null{const item=target(nodeId,false);if(!item)return null;const m=item.pathSvg.getScreenCTM(),vb=item.pathSvg.viewBox.baseVal;if(!m)return null;const q=new DOMPoint(p.x*vb.width,p.y*vb.height).matrixTransform(m);return {x:q.x,y:q.y};}
  function clientToEdit(p:PathPoint):PathPoint|null{const item=target(nodeId,false);if(!item)return null;const m=item.pathSvg.getScreenCTM(),vb=item.pathSvg.viewBox.baseVal;if(!m||!vb.width||!vb.height)return null;const q=new DOMPoint(p.x,p.y).matrixTransform(m.inverse());return {x:q.x/vb.width,y:q.y/vb.height};}
  function restoreSurface(value:PathValue){const item=target();if(!item)return;const vb=item.pathSvg.viewBox.baseVal,d=pathData(value,p=>({x:p.x*vb.width,y:p.y*vb.height}));for(const outline of item.pathSvg.querySelectorAll('[data-path-outline]'))outline.setAttribute('d',d);}
  function paint(){
    const path=geometry();host.replaceChildren();if(!mode||!path){publish();return false;}
    const scene=mode==='draw'?drawToClient:mapEdit;
    const map=(point:PathPoint)=>mapViewport(scene(point)??{x:0,y:0});
    if(path.points.length){const outline=svg('path',{d:pathData(path,map),class:'canvas-path-outline'});host.append(outline);}
    if(mode==='edit')for(let i=0;i<segmentCount(path);i++){
      const [a,b]=segmentAt(path,i),p=map(a);
      host.append(svg('path',{d:`M ${p.x} ${p.y} ${segmentData(a,b,map)}`,class:'canvas-path-segment','data-path-segment':i}));
    }
    const point=path.points[selected];
    if(point){const p=map(point);for(const side of ['incoming','outgoing'] as const){
      const handle=point[side];if(!handle)continue;const q=map(handle);
      host.append(svg('line',{x1:p.x,y1:p.y,x2:q.x,y2:q.y,class:'canvas-path-tangent'}),svg('circle',{cx:q.x,cy:q.y,r:8,class:'canvas-path-hit','data-path-point':selected,'data-path-side':side}),svg('circle',{cx:q.x,cy:q.y,r:4,class:'canvas-path-handle','data-path-point':selected,'data-path-side':side}));
    }}
    path.points.forEach((point,index)=>{const p=map(point),attrs={class:'canvas-path-anchor'+(index===selected?' selected':''),'data-path-point':index,'data-path-side':'anchor'};
      host.append(svg('circle',{cx:p.x,cy:p.y,r:8,class:'canvas-path-hit','data-path-point':index,'data-path-side':'anchor'}));
      host.append(point.smooth?svg('circle',{...attrs,cx:p.x,cy:p.y,r:5}):svg('rect',{...attrs,x:p.x-4,y:p.y-4,width:8,height:8}));});
    publish();return true;
  }
  function release(){const old=drag;drag=null;if(old&&viewport.hasPointerCapture(old.pointer))viewport.releasePointerCapture(old.pointer);return old;}
  function cancelGesture(){const old=release();if(old){if(mode==='draw')draft=old.initial;else restoreSurface(old.initial);paint();}}
  function exit(){cancelGesture();mode=null;nodeId=null;screen=null;documentId=null;revision=null;selected=-1;draft={type:'path',closed:false,points:[]};host.replaceChildren();setHint('');publish();}
  function sync(){
    const model=modelReady(),context=getContext();
    // During command acknowledgement there can briefly be an old rendered
    // revision. Stay in point-edit mode until the new confirmed model arrives.
    if(mode&&(!writable()||context.documentId!==documentId||context.screenId!==screen||
      mode==='edit'&&(context.selection?.id!==nodeId||(context.selectedIds?.length??1)>1||!!model&&!target())||
      mode==='draw'&&context.revision!==revision)){exit();return;}
    if(drag&&(drag.revision!==context.revision||drag.scale!==getScale()))cancelGesture();
    if(mode==='edit'){const path=geometry();if(path&&selected>=path.points.length)selected=path.points.length-1;}
    if(mode)hint();else if(context.selection?.id&&target(context.selection.id))setHint(t('Двойной клик или Enter — редактировать контур.'));paint();
  }
  function startPen(){const model=modelReady();if(!model||getContext().authoringRoot||getContext().variantId||isEditPending()||!model.kinds.has('Path'))return false;
    exit();mode='draw';screen=model.screen;documentId=getContext().documentId??null;revision=model.revision;viewport.focus({preventScroll:true});hint();paint();return true;}
  function startEdit(id:string){const item=target(id);if(!item||isEditPending()||getContext().selection?.id!==id)return false;
    exit();mode='edit';nodeId=id;screen=getContext().screenId??item.model.screen;documentId=getContext().documentId??null;selected=-1;viewport.focus({preventScroll:true});hint();paint();return true;}
  function commit(value:PathValue){const item=target();if(!item||isEditPending())return false;
    if(JSON.stringify(item.geometry)===JSON.stringify(value))return true;
    return editBatch([{action:'set',nodeId:item.node.id,expectedParentId:authoredParent(item.node),properties:{pathData:value}}],item.model.revision,()=>{sync();});}
  function finishDrawing(closed:boolean){const model=modelReady();if(mode!=='draw'||!model||model.revision!==revision||draft.points.length<(closed?3:2)||isEditPending())return false;
    const d=normalizeDraft(draft.points,closed),id=crypto.randomUUID();
    const ok=editBatch([{action:'add',nodeId:id,parentId:model.screen,kind:'Path',properties:{x:numeric(d.x),y:numeric(d.y),width:numeric(d.width),height:numeric(d.height),pathData:d.path,borderWidth:numeric(2),borderColor:{type:'color',red:28,green:32,blue:40,alpha:255}}}],model.revision,confirmed=>{if(confirmed)startEdit(id);});
    if(ok)exit();return ok;}
  function action(value:PathEditingAction){if(value==='edit'){const id=getContext().selection?.id;if(id)startEdit(id);return;}if(value==='cancel'){exit();return;}
    if(mode==='draw'){if(value==='finish'||value==='close')finishDrawing(value==='close');return;}
    if(mode!=='edit')return;const path=geometry();if(!path)return;
    if(value==='finish'){exit();return;}
    if(value==='close'&&(path.closed||canClose(path)))commit({...path,closed:!path.closed});
    if(value==='smooth'&&selected>=0)commit(makeSmooth(path,selected));
    if(value==='delete'&&selected>=0&&canDelete(path)){const next=removePoint(path,selected);selected=Math.min(selected,next.points.length-1);commit(next);}
    viewport.focus({preventScroll:true});paint();}
  function begin(event:PointerEvent):boolean {
    if(!mode||!event.isPrimary||event.button!==0||event.target instanceof Element&&event.target.closest('[data-guide-id]'))return false;
    if(!modelReady()||isEditPending()){event.preventDefault();event.stopPropagation();return true;}
    const marker=event.target instanceof Element?event.target.closest<SVGElement>('[data-path-point]'):null;
    const raw=coord(event);const current=geometry();if(!current)return false;
    if(mode==='draw'){
      const r=boundary.getBoundingClientRect();if(raw.x<r.left||raw.x>r.right||raw.y<r.top||raw.y>r.bottom)return false;
      event.preventDefault();event.stopPropagation();viewport.focus({preventScroll:true});
      const first=current.points[0]?drawToClient(current.points[0]):null;
      if(first&&current.points.length>=3&&Math.hypot(raw.x-first.x,raw.y-first.y)<=10){finishDrawing(true);return true;}
      if(current.points.length>=pointLimit)return true;
      const point=clientToDraw(raw);selected=current.points.length;
      draft={...current,points:[...current.points,point]};
      drag={pointer:event.pointerId,start:raw,revision:revision!,scale:getScale(),initial:current,path:draft,index:selected,side:'pen',moved:false};
    }else{
      if(marker){
        event.preventDefault();event.stopPropagation();viewport.focus({preventScroll:true});
        const index=Number(marker.dataset.pathPoint),side=marker.dataset.pathSide;
        if(!current.points[index]||(side!=='anchor'&&side!=='incoming'&&side!=='outgoing'))return true;
        selected=index;drag={pointer:event.pointerId,start:raw,revision:getContext().revision!,scale:getScale(),initial:current,path:current,index,side,moved:false};
      }else{
        const segment=event.target instanceof Element?event.target.closest<SVGElement>('[data-path-segment]'):null;
        if(segment){event.preventDefault();event.stopPropagation();viewport.focus({preventScroll:true});
          const i=Number(segment.dataset.pathSegment),[a,b]=segmentAt(current,i),parameter=closestParameter(a,b,raw,p=>mapEdit(p)??raw),next=splitSegment(current,i,parameter);
          if(next!==current){selected=i+1;commit(next);}paint();return true;
        }
        if(event.target instanceof Element&&event.target.closest('[data-visual-node]')?.getAttribute('data-visual-node')===nodeId){event.preventDefault();event.stopPropagation();selected=-1;paint();return true;}
        exit();return false;
      }
    }
    viewport.setPointerCapture(event.pointerId);paint();return true;
  }
  function move(event:PointerEvent):boolean{
    const g=drag;if(!g||event.pointerId!==g.pointer)return false;event.preventDefault();
    if(!modelReady()||g.revision!==getContext().revision||g.scale!==getScale()){cancelGesture();return true;}
    const raw=coord(event);if(!g.moved&&Math.hypot(raw.x-g.start.x,raw.y-g.start.y)<3)return true;g.moved=true;
    if(g.side==='pen'){
      const a=clientToDraw(g.start),h=clientToDraw(raw),point:PathAnchor={...a,incoming:{x:2*a.x-h.x,y:2*a.y-h.y},outgoing:h,smooth:Math.hypot(raw.x-g.start.x,raw.y-g.start.y)>3};
      draft={...g.initial,points:[...g.initial.points,point]};g.path=draft;
    }else{
      const origin=clientToEdit(g.start),p=clientToEdit(raw),anchor=g.initial.points[g.index];if(!origin||!p||!anchor)return true;
      const start=g.side==='anchor'?anchor:anchor[g.side];if(!start)return true;
      const at={x:start.x+p.x-origin.x,y:start.y+p.y-origin.y};
      g.path=g.side==='anchor'?moveAnchor(g.initial,g.index,at):moveHandle(g.initial,g.index,g.side,at,event.altKey);restoreSurface(g.path);
    }
    paint();return true;
  }
  function finish(event:PointerEvent):boolean {if(!drag||drag.pointer!==event.pointerId)return false;move(event);const g=release();if(!g)return true;
    if(mode==='edit'&&g.moved){restoreSurface(g.initial);commit(g.path);}paint();return true;}
  function key(event:KeyboardEvent):boolean {
    if(event.ctrlKey||event.metaKey)return false;
    if(!mode){if(event.key==='Enter'&&getContext().selection?.id&&startEdit(getContext().selection!.id)){event.preventDefault();return true;}return false;}
    if(event.key==='Escape'){event.preventDefault();if(drag)cancelGesture();else exit();return true;}
    if(event.key==='Enter'){event.preventDefault();action('finish');return true;}
    if(event.key==='Delete'||event.key==='Backspace'){event.preventDefault();if(mode==='draw'&&draft.points.length){draft={...draft,points:draft.points.slice(0,-1)};selected=draft.points.length-1;paint();}else action('delete');return true;}
    if(event.key.toLowerCase()==='s'&&mode==='edit'){event.preventDefault();action('smooth');return true;}
    const delta:Record<string,[number,number]>={ArrowLeft:[-1,0],ArrowRight:[1,0],ArrowUp:[0,-1],ArrowDown:[0,1]};
    const d=delta[event.key];if(d&&mode==='edit'){event.preventDefault();const p=geometry(),point=p?.points[selected],item=target();if(p&&point&&item){const vb=item.pathSvg.viewBox.baseVal,k=event.shiftKey?10:1;commit(moveAnchor(p,selected,{x:point.x+d[0]*k/vb.width,y:point.y+d[1]*k/vb.height}));}return true;}
    return false;
  }
  return {startPen,startEdit,action,sync,paint,begin,move,finish,key,exit,cancelGesture,onCancel(event:PointerEvent){if(drag?.pointer===event.pointerId)cancelGesture();},get active(){return mode!==null;},get dragging(){return drag!==null;},dispose(){exit();host.remove();}};
}
