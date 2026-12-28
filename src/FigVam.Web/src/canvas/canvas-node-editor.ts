import { t as translate } from "../i18n/language";
import { authoredParent, isComponentVisual } from './canvas-model';
import { nodeTransform, rotatesAroundCenter } from './node-transform';
import { planComponentDrop, type ComponentPlacement } from './component-placement';
import { resolvePropertyToken } from '../core/tokens/token-resolution.js';
import { anchor, positioned, offsetsForBounds } from './parent-constraints';
import type { CanvasModel, CanvasNode, Bounds, PropertyDefinitions } from './canvas-model';
import { splitRatioAfterDelta } from './split-interaction';
import { planGridDrop, planTrackResize, gridTracks, gridValue, type GridAxis } from './grid-edit';
import type { NodeEdit } from '../features/editor/node-command';
import { prioritizedSnap, selectionRoots, inheritedLock, type GridSettings } from './visual-geometry';
import { availableHandles, handleAxes, resizeAxisAvailable, resizeBounds, type ResizeHandle, type ResizeCapabilities } from './resize-geometry';
import {createPathEditor,type PathEditingState} from './path-editor';
import { createSelectionOverlay } from './selection-overlay';

type Axis = keyof Bounds;
type Geometry = Partial<Record<Axis|'transformScale'|'rightOffset'|'bottomOffset', { type: 'number'; value: number }>>;
type GeometryStyle = 'left' | 'top' | 'width' | 'height';
interface GeometryCommand { nodeId: string; expectedParentId: string; expectedRevision: number; properties: Geometry }
interface NodeEditorOptions {
  element(id: string): HTMLElement;
  getContext(): { screenId?:string|null;documentId?:string|null;authoringRoot?:string|null;authoringVariant?:string|null;variantId?:string|null;preview?:boolean;documentRole: string | null; revision: number | null; selection?: { id: string } | null;selectedIds?:readonly string[] };
  getModel(): CanvasModel | null;
  getScale(): number;
  getGrid(): GridSettings;
  selectLayer(node: CanvasNode, orderedNodes: CanvasNode[],mode?:'replace'|'toggle'|'preserve'): boolean | void;
  selectRegion(nodes:CanvasNode[],orderedNodes:CanvasNode[],add:boolean):void;
  editBatch(operations:NodeEdit[],revision:number,settle:(confirmed:boolean)=>void):boolean;
  editGeometry(command: GeometryCommand, settle: (confirmed: boolean) => void): boolean;
  isEditPending(): boolean;
  previewSplit?(id:string,ratio:number|null):void;
  previewGeometry?(id:string,properties:Geometry|null):void;
  setHint(hint:string):void;
  onPathState?(state:PathEditingState|null):void;
  deleteSelected():void;
  editCollectionTemplate?(id:string):void;
  componentDrag?():string|null;
  insertComponent?(id:string,placement:ComponentPlacement,revision:number):boolean;
  finishComponentDrag?():void;
}
interface Target { model: CanvasModel; node: CanvasNode; bounds: Bounds; parentBounds: Bounds; definitions: PropertyDefinitions; inStack: boolean }
interface Edit extends Target {
  wrapper: HTMLElement; screenBounds:Bounds; matrix:DOMMatrixReadOnly; handle:ResizeHandle|null; names: Axis[]; initial: Partial<Record<Axis, number>>; revision: number;
  properties: Geometry; style: Partial<Record<GeometryStyle|'transform', string>>;
}
interface SnapTargets { x:number[]; y:number[] }
interface GestureTargets { objects:SnapTargets; manual:SnapTargets; bounds:Bounds }
interface Gesture extends Edit { others:Edit[]; pointer: number; x: number; y: number; scale: number; moved: boolean; targets:GestureTargets }


const arrows: Record<string, [number, number] | undefined> = {
  ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1]
};
const geometryStyles: Record<Axis, GeometryStyle> = { x: 'left', y: 'top', width: 'width', height: 'height' };

export function createCanvasNodeEditor({
  element, getContext, getModel, getScale, getGrid, selectLayer, selectRegion, editGeometry, editBatch, isEditPending, previewSplit=()=>{}, previewGeometry=()=>{}, setHint, onPathState=()=>{}, deleteSelected, editCollectionTemplate=()=>{}, componentDrag=()=>null, insertComponent=()=>false, finishComponentDrag=()=>{}
}: NodeEditorOptions) {
  const listeners = new AbortController();
  const signal = listeners.signal;
  const viewport = element('viewport'), boundary = element('screen-boundary');
  const selectionOverlay=createSelectionOverlay(viewport);
  const paths=createPathEditor({viewport,boundary,getContext,getModel,getScale,editBatch,isEditPending,setHint,onState:onPathState});
  let resizeLabel:string|undefined;
  let gesture: Gesture | null = null, selectedWrapper: HTMLElement | null = null;
  const marquee=document.createElement('div');marquee.className='canvas-marquee';marquee.hidden=true;viewport.append(marquee);
  let region:{pointer:number;x:number;y:number;model:CanvasModel;scale:number;add:boolean}|null=null;
  function regionBounds(event:PointerEvent){if(!region)return null;return {left:Math.min(region.x,event.clientX),top:Math.min(region.y,event.clientY),right:Math.max(region.x,event.clientX),bottom:Math.max(region.y,event.clientY)};}
  function cancelRegion(){const old=region;region=null;marquee.hidden=true;if(old&&viewport.hasPointerCapture(old.pointer))viewport.releasePointerCapture(old.pointer);}
  type GridGesture={pointer:number;model:CanvasModel;parent:CanvasNode;wrapper:HTMLElement;startX:number;startY:number;scale:number;operations:NodeEdit[]|null;kind:'resize'|'drop';axis?:GridAxis;index?:number;node?:CanvasNode;moved:boolean};
  let gridGesture:GridGesture|null=null;
  let splitGesture:{pointer:number;model:CanvasModel;parent:CanvasNode;wrapper:HTMLElement;
    x:number;y:number;scale:number;horizontal:boolean;ratio:number|null}|null=null;
  function startSplit(event:PointerEvent,id:string){
    const model=getModel(),parent=model?.nodes.get(id),wrapper=gridWrapper(id),box=model?.boxes.get(id);
    if(!model||!parent||!wrapper||!box?.splitAvailableLength||!writable()||isEditPending()||
      model.revision!==getContext().revision||parent.designComponentOwnerId||inheritedLock(model,id))return;
    const [x,y]=gridLocal(wrapper,event.clientX,event.clientY,getScale());
    viewport.focus({preventScroll:true});
    splitGesture={pointer:event.pointerId,model,parent,wrapper,x,y,scale:getScale(),
      horizontal:gridValue(model,parent,'splitOrientation')!=='Vertical',ratio:null};
    viewport.setPointerCapture(event.pointerId);
  }
  function trackSplit(event:PointerEvent){
    const g=splitGesture;if(!g||g.pointer!==event.pointerId)return false;
    if(g.model!==getModel()||g.scale!==getScale()||g.model.revision!==getContext().revision||!writable()){
      finishSplit(false);return true;
    }
    const [x,y]=gridLocal(g.wrapper,event.clientX,event.clientY,g.scale);
    const box=g.model.boxes.get(g.parent.id);
    if(!box)return true;
    const delta=g.horizontal?x-g.x:y-g.y;
    if(Math.abs(delta)<1&&g.ratio===null)return true;
    const ratio=splitRatioAfterDelta(box,delta);
    if(ratio!==null&&ratio!==g.ratio){g.ratio=ratio;previewSplit(g.parent.id,ratio);}
    return true;
  }
  function finishSplit(commit:boolean){
    const g=splitGesture;if(!g)return;
    splitGesture=null;
    if(viewport.hasPointerCapture(g.pointer))viewport.releasePointerCapture(g.pointer);
    previewSplit(g.parent.id,null);
    if(commit&&g.ratio!==null&&g.ratio!==g.model.boxes.get(g.parent.id)?.splitActualRatio&&
      g.model===getModel()&&g.model.revision===getContext().revision&&writable())
      editBatch([{action:'set',nodeId:g.parent.id,expectedParentId:authoredParent(g.parent),
        properties:{splitRatio:{type:'number',value:g.ratio}}}],g.model.revision,()=>{});
  }
  const gridOverlay=document.createElement('div');gridOverlay.className='canvas-grid-overlay';
  const dropHighlight=document.createElement('div');dropHighlight.className='canvas-grid-drop';dropHighlight.hidden=true;
  function gridWrapper(id:string){return boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(id)}"]`);}
  function gridGeometry(model:CanvasModel,parent:CanvasNode){
    if(parent.designComponentOwnerId)return null;
    const box=model.boxes.get(parent.id);
    return box?.gridColumnBounds&&box.gridRowBounds?{columns:box.gridColumnBounds,rows:box.gridRowBounds}:null;
  }
  function drawGrid(model:CanvasModel,parent:CanvasNode,handles:boolean){
    const geometry=gridGeometry(model,parent),wrapper=gridWrapper(parent.id);
    if(!geometry||!wrapper){gridOverlay.remove();return;}
    gridOverlay.replaceChildren();
    function draw(axis:GridAxis,items:Bounds[]){
      const tracks=gridTracks(model,parent,axis);
      items.forEach((rect,index)=>{
        const border=document.createElement('div');border.className='canvas-grid-track';
        border.dataset.gridTrack=axis+'-'+index;
        Object.assign(border.style,{left:rect.x+'px',top:rect.y+'px',width:rect.width+'px',height:rect.height+'px'});
        gridOverlay.append(border);
        const track=tracks[index];
        if(!handles||!track||!planTrackResize(model,parent,axis,index,0))return;
        const handle=document.createElement('div');handle.className='canvas-grid-track-handle';
        handle.dataset.gridAxis=axis;handle.dataset.gridIndex=String(index);
        handle.title=axis==='row'?translate("Изменить размер строки"):translate("Изменить размер столбца");
        const scale=getScale();
        const thickness=8/scale;
        Object.assign(handle.style,axis==='row'
          ?{left:rect.x+'px',top:rect.y+rect.height-thickness/2+'px',width:Math.max(rect.width,20)+'px',height:thickness+'px',cursor:'ns-resize'}
          :{left:rect.x+rect.width-thickness/2+'px',top:rect.y+'px',width:thickness+'px',height:Math.max(rect.height,20)+'px',cursor:'ew-resize'});
        gridOverlay.append(handle);
      });
    }
    draw('column',geometry.columns);draw('row',geometry.rows);
    gridOverlay.append(dropHighlight);dropHighlight.hidden=true;
    if(gridOverlay.parentElement!==wrapper)wrapper.append(gridOverlay);
  }
  function gridLocal(wrapper:HTMLElement,x:number,y:number,scale:number):[number,number]{
    const rect=wrapper.getBoundingClientRect(),matrix=localMatrix(wrapper,true);
    const width=wrapper.offsetWidth,height=wrapper.offsetHeight;
    const points=[transform(matrix,0,0),transform(matrix,width,0),transform(matrix,0,height),transform(matrix,width,height)];
    return transform(matrix.inverse(),(x-rect.left)/scale+Math.min(...points.map(p=>p[0])),
      (y-rect.top)/scale+Math.min(...points.map(p=>p[1])));
  }
  function startGrid(event:PointerEvent,model:CanvasModel,parent:CanvasNode,details:{kind:'resize';axis:GridAxis;index:number}|{kind:'drop';node:CanvasNode}){
    const wrapper=gridWrapper(parent.id);
    if(!wrapper||parent.designComponentOwnerId||!writable()||isEditPending()||model.revision!==getContext().revision)return false;
    gridGesture={...details,pointer:event.pointerId,model,parent,wrapper,startX:event.clientX,startY:event.clientY,scale:getScale(),operations:null,moved:false};
    drawGrid(model,parent,false);
    viewport.setPointerCapture(event.pointerId);
    return true;
  }
  function trackGrid(event:PointerEvent){
    const g=gridGesture;
    if(!g||g.pointer!==event.pointerId)return false;
    if(g.model!==getModel()||g.scale!==getScale()||g.model.revision!==getContext().revision||!writable()){finishGrid(false);return true;}
    if(!g.moved&&Math.hypot(event.clientX-g.startX,event.clientY-g.startY)<3)return true;
    g.moved=true;
    const geometry=gridGeometry(g.model,g.parent);
    if(!geometry)return true;
    const [x,y]=gridLocal(g.wrapper,event.clientX,event.clientY,g.scale);
    if(g.kind==='resize'&&g.axis!==undefined&&g.index!==undefined){
      const [sx,sy]=gridLocal(g.wrapper,g.startX,g.startY,g.scale);
      const delta=g.axis==='row'?y-sy:x-sx;
      g.operations=planTrackResize(g.model,g.parent,g.axis,g.index,delta);
      const rect=(g.axis==='row'?geometry.rows:geometry.columns)[g.index];
      if(rect){
        dropHighlight.hidden=false;dropHighlight.dataset.valid=String(!!g.operations);
        Object.assign(dropHighlight.style,g.axis==='row'
          ?{left:rect.x+'px',top:Math.max(rect.y,rect.y+rect.height+delta)+'px',width:rect.width+'px',height:2/g.scale+'px'}
          :{left:Math.max(rect.x,rect.x+rect.width+delta)+'px',top:rect.y+'px',width:2/g.scale+'px',height:rect.height+'px'});
      }
    }else if(g.node){
      const r=geometry.rows.findIndex(t=>y>=t.y&&y<t.y+t.height),c=geometry.columns.findIndex(t=>x>=t.x&&x<t.x+t.width);
      g.operations=r<0||c<0?null:planGridDrop(g.model,g.node,r+1,c+1);
      const firstRow=geometry.rows[r],firstCol=geometry.columns[c];
      const lastRow=geometry.rows[Math.min(geometry.rows.length-1,r+Number(gridValue(g.model,g.node,'gridRowSpan')??1)-1)];
      const lastCol=geometry.columns[Math.min(geometry.columns.length-1,c+Number(gridValue(g.model,g.node,'gridColumnSpan')??1)-1)];
      dropHighlight.hidden=false;dropHighlight.dataset.valid=String(!!g.operations);
      Object.assign(dropHighlight.style,firstRow&&firstCol&&lastRow&&lastCol
        ?{left:firstCol.x+'px',top:firstRow.y+'px',width:lastCol.x+lastCol.width-firstCol.x+'px',height:lastRow.y+lastRow.height-firstRow.y+'px'}
        :{left:x-6+'px',top:y-6+'px',width:'12px',height:'12px'});
    }
    return true;
  }
  function finishGrid(commit:boolean){
    const g=gridGesture;if(!g)return;
    gridGesture=null;dropHighlight.hidden=true;gridOverlay.remove();
    if(viewport.hasPointerCapture(g.pointer))viewport.releasePointerCapture(g.pointer);
    if(commit&&g.moved&&g.operations?.length&&getContext().revision===g.model.revision&&g.model===getModel())
      editBatch(g.operations,g.model.revision,()=>{});
    sync();
  }
  const guideX=element('canvas-snap-x'),guideY=element('canvas-snap-y');
  function guides(x?:number,y?:number) {
    guideX.hidden=x===undefined;guideY.hidden=y===undefined;
    if(x!==undefined)guideX.style.left=x+'px';
    if(y!==undefined)guideY.style.top=y+'px';
    guideX.parentElement?.style.setProperty('--canvas-scale',String(getScale()));
  }

  function target(id: string | undefined): Target | null {
    const model = getModel();
    if (!id || !model) return null;
    const node = model.nodes.get(id);
    if (!node || node.designOccurrence || isComponentVisual(node) || inheritedLock(model,id)) return null;
    const definitions = model.kinds.get(node.kind)?.properties;
    const bounds = model.boxes.get(id)?.bounds, parentBounds = model.boxes.get(node.parentId)?.bounds;
    if (!definitions || !bounds || !parentBounds) return null;
    return { model, node, bounds, parentBounds, definitions, inStack: !positioned(model,node) };
  }

  function resizeCapabilities(selected:Target):ResizeCapabilities {
    const {node,model,definitions,inStack}=selected;
    const raw=(name:string)=>node.properties[name]??definitions[name]?.defaultValue;
    const unbound=(name:string)=>!!definitions[name]&&raw(name)?.type!=='token';
    if(node.kind==='Group'){
      const allowed=selected.bounds.width>0&&selected.bounds.height>0&&unbound('transformScale')&&(inStack||unbound('x')&&unbound('y'));
      return {horizontal:allowed,vertical:allowed};
    }
    function axis(horizontal:boolean){
      const size=horizontal?'width':'height',coordinate=horizontal?'x':'y',trailing=horizontal?'rightOffset':'bottomOffset';
      const constraint=anchor(model,node,horizontal);
      const mode=raw(size+'Mode');
      return resizeAxisAvailable(mode?.type==='enum'?mode.value:mode?'Unavailable':undefined,constraint==='Stretch',inStack,
        {size:unbound(size),leading:unbound(coordinate),trailing:unbound(trailing)});
    }
    // A Split's flow children are sized by its splitter, not by dormant fixed dimensions.
    const parent=model.nodes.get(node.parentId);
    if(inStack&&parent&&gridValue(model,parent,'layout')==='Split')return {horizontal:false,vertical:false};
    return {horizontal:axis(true),vertical:axis(false)};
  }
  function handlesFor(selected:Target|null):ResizeHandle[]{
    return selected&&writable()&&!isEditPending()&&selected.model.revision===getContext().revision&&
      (getContext().selectedIds?.length??0)<=1?availableHandles(resizeCapabilities(selected)):[];
  }
  function paintOverlay(){
    const model=getModel(),id=getContext().selection?.id;
    if(paths.active){selectionOverlay.paint([],getScale());paths.paint();return;}
    const items=(model?getContext().selectedIds??(id?[id]:[]):[]).flatMap(selectedId=>{
      const wrapper=gridWrapper(selectedId),box=model?.boxes.get(selectedId);
      if(!wrapper||!box||box.clip&&(box.clip.width<=0||box.clip.height<=0))return [];
      return [{id:selectedId,wrapper,matrix:localMatrix(wrapper,true),handles:selectedId===id?handlesFor(target(id)):[]}];
    });
    selectionOverlay.paint(items,getScale(),resizeLabel);
  }
  viewport.addEventListener('scroll',paintOverlay,{capture:true,signal});

  function writable() {
    return ['Owner', 'Editor'].includes(getContext().documentRole ?? '');
  }

  function sync() {
    const id = getContext().selection?.id, selected = target(id);
    if(splitGesture&&(splitGesture.model!==getModel()||splitGesture.scale!==getScale()||!writable()))finishSplit(false);
    if(region&&(region.model!==getModel()||region.scale!==getScale()))cancelRegion();
    if (gesture && (!(getContext().selectedIds??(id?[id]:[])).includes(gesture.node.id) || gesture.model !== selected?.model || !writable())) cancel();
    selectedWrapper?.removeAttribute('data-canvas-editable');
    selectedWrapper = id ? boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(id)}"]`) : null;
    const stack = writable() && selected?.inStack;
    if(gridGesture&&(gridGesture.model!==getModel()||!writable())){finishGrid(false);return;}
    if(!gridGesture){gridOverlay.remove();const model=getModel(),parent=id?model?.nodes.get(id):undefined;if(model&&parent&&gridGeometry(model,parent))drawGrid(model,parent,!!selected&&writable()&&!isEditPending());}
    setHint(stack ? translate("Положение слоя задаёт стек. Размер можно изменить по доступным осям.") : '');
    if (selectedWrapper && selected && !stack && writable()) selectedWrapper.dataset.canvasEditable = '';
    paths.sync();
    paintOverlay();
  }

  function begin(id: string | undefined, wrapper: HTMLElement, handle: ResizeHandle|null): Edit | null {
    const revision = getContext().revision;
    if (revision === null) return null;
    const selected = target(id);
    if (!selected || (selected.inStack && !handle) || !writable() || isEditPending()) return null;
    if(handle&&!handlesFor(selected).includes(handle))return null;
    const names: Axis[] = handle ? ['width', 'height'] : ['x', 'y'];
    const initial: Edit['initial'] = {};
    if(handle) {
      initial.width=selected.bounds.width;initial.height=selected.bounds.height;
    }else for (const name of names) {
      const definition = selected.definitions[name];
      if (!definition) return null;
      const value = selected.node.properties[name] ?? definition.defaultValue;
      const resolved = value?.type === 'token'
        ? resolvePropertyToken(value, selected.model.tokens, selected.model.theme ?? 'Light', definition)
        : { value, error: null };
      if (resolved.error || resolved.value?.type !== (value?.type === 'token' ? 'dimension' : 'number') || !('value' in resolved.value) || typeof resolved.value.value !== 'number') return null;
      initial[name] = resolved.value.value;
    }
    return {
      ...selected, wrapper,screenBounds:screenBounds(wrapper),matrix:localMatrix(wrapper,!!handle),handle, names, initial, revision, properties: {},
      style: {left:wrapper.style.left,top:wrapper.style.top,width:wrapper.style.width,height:wrapper.style.height,transform:wrapper.style.transform}
    };
  }

  function screenBounds(wrapper:HTMLElement):Bounds{
    const rect=wrapper.getBoundingClientRect(),origin=boundary.getBoundingClientRect(),scale=getScale();
    return {x:(rect.left-origin.left)/scale,y:(rect.top-origin.top)/scale,width:rect.width/scale,height:rect.height/scale};
  }
  function localMatrix(element:HTMLElement,resize:boolean){
    let matrix=new DOMMatrixReadOnly(),wrapper:HTMLElement|null=resize?element:element.parentElement;
    while(wrapper&&wrapper!==boundary){
      if(wrapper.hasAttribute('data-visual-node')){
        const transform=getComputedStyle(wrapper).transform;
        if(transform!=='none')matrix=new DOMMatrixReadOnly(transform).multiply(matrix);
      }
      wrapper=wrapper.parentElement;
    }
    return matrix;
  }
  function transform(matrix:DOMMatrixReadOnly,x:number,y:number):[number,number]{
    const result=matrix.transformPoint(new DOMPoint(x,y,0,0));return [result.x,result.y];
  }
  function collectObjectTargets(edits:Edit[]):SnapTargets{
    const x:number[]=[],y:number[]=[];
    const excluded=new Set(edits.map(e=>e.node.id)),parents=new Set(edits.map(e=>e.node.parentId));
    const first=edits[0];if(!first)return {x,y};
    const add=(b:Bounds)=>{x.push(b.x,b.x+b.width/2,b.x+b.width);y.push(b.y,b.y+b.height/2,b.y+b.height);};
    for(const parent of parents){const wrapper=parent===first.model.screen?boundary:boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(parent)}"]`);if(wrapper)add(screenBounds(wrapper));}
    for(const node of first.model.orderedNodes){if(excluded.has(node.id)||isComponentVisual(node)||!parents.has(node.parentId))continue;
      const wrapper=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(node.id)}"]`);
      if(wrapper&&wrapper.getClientRects().length&&getComputedStyle(wrapper).visibility!=='hidden')add(screenBounds(wrapper));
    }
    return {x,y};
  }
  function collectTargets(edits:Edit[]):GestureTargets{
    const edit=edits[0]!,grid=getGrid(),manual:SnapTargets={x:[],y:[]};
    const bounds=edit.model.boxes.get(edit.model.screen)?.bounds;
    for(const guide of grid.guides){
      const limit=bounds?.[guide.axis==='x'?'width':'height'];
      if(limit!==undefined&&guide.position<=limit)manual[guide.axis].push(guide.position);
    }
    const x=Math.min(...edits.map(e=>e.screenBounds.x)),y=Math.min(...edits.map(e=>e.screenBounds.y));
    return {objects:collectObjectTargets(edits),manual,bounds:{x,y,width:Math.max(...edits.map(e=>e.screenBounds.x+e.screenBounds.width))-x,height:Math.max(...edits.map(e=>e.screenBounds.y+e.screenBounds.height))-y}};
  }
  function snapTargets(cached:GestureTargets){
    const grid=getGrid(),step=grid.snap?grid.step:null,tolerance=6/getScale();
    return {tolerance,find:(axis:'x'|'y',anchors:number[])=>prioritizedSnap(anchors,grid.snapGuides!==false&&grid.guidesVisible!==false?cached.manual[axis]:[],grid.snapObjects?cached.objects[axis]:[],step,tolerance)};
  }
  function snapTranslation(edit:Gesture,dx:number,dy:number):[number,number]{
    const targets=snapTargets(edit.targets),{x,y,width,height}=edit.targets.bounds;
    const right=x+width,bottom=y+height;
    const sx=targets.find('x',[x+dx,(x+right)/2+dx,right+dx]);
    const sy=targets.find('y',[y+dy,(y+bottom)/2+dy,bottom+dy]);
    guides(sx?.guide,sy?.guide);
    return [dx+(sx?.delta??0),dy+(sy?.delta??0)];
  }
  function previewResize(edit:Edit,deltaX:number,deltaY:number,keepRatio:boolean,targets:ReturnType<typeof snapTargets>|null,fromCenter:boolean){
    const handle=edit.handle!;
    const axes=handleAxes(handle),caps=resizeCapabilities(edit),b=edit.bounds;
    const center=fromCenter&&!edit.inStack;
    const ratio=caps.horizontal&&caps.vertical&&(edit.node.kind==='Group'||keepRatio||edit.node.properties.aspectRatioLocked?.type==='boolean'&&edit.node.properties.aspectRatioLocked.value);
    const rawNumber=(name:string,fallback:number)=>{
      const def=edit.definitions[name],raw=edit.node.properties[name]??def?.defaultValue;
      const value=raw?.type==='token'&&def?resolvePropertyToken(raw,edit.model.tokens,edit.model.theme??'Light',def).value:raw;
      return value&&'value' in value&&typeof value.value==='number'?value.value:fallback;
    };
    const range=(name:'width'|'height')=>({min:Math.max(edit.definitions[name]?.minimum??0,rawNumber(name==='width'?'minWidth':'minHeight',0)),max:Math.min(edit.definitions[name]?.maximum??Infinity,rawNumber(name==='width'?'maxWidth':'maxHeight',Infinity))});
    const oldScale=rawNumber('transformScale',1),group=edit.node.kind==='Group';
    const groupRange=(size:number)=>({min:size*(edit.definitions.transformScale?.minimum??.000001)/oldScale,max:size*(edit.definitions.transformScale?.maximum??1e6)/oldScale});
    const initial={x:0,y:0,width:b.width,height:b.height};
    const request={initialBounds:initial,handle,deltaX,deltaY,preserveAspectRatio:ratio,resizeFromCenter:center,capabilities:caps,horizontal:group?groupRange(b.width):range('width'),vertical:group?groupRange(b.height):range('height')};
    let desired=resizeBounds(request);
    if(targets&&(deltaX||deltaY)){
      // Snap the dragged point, not the opposite edge. Convert corrections back
      // through the same local transform used for the pointer.
      const m=edit.matrix,[wx,wy]=transform(m,b.width,0),[hx,hy]=transform(m,0,b.height);
      const originX=edit.screenBounds.x-Math.min(0,wx,hx,wx+hx),originY=edit.screenBounds.y-Math.min(0,wy,hy,wy+hy);
      const point=(r:Bounds)=>transform(m,r.x+(axes.x+1)*r.width/2,r.y+(axes.y+1)*r.height/2);
      const [px,py]=point(desired);
      const sx=targets.find('x',[originX+px]),sy=targets.find('y',[originY+py]);
      let correction:[number,number]=[0,0];
      if(ratio||!axes.x||!axes.y){
        const vx=ratio?(axes.x||0)*b.width:axes.x,vy=ratio?(axes.y||0)*b.height:axes.y;
        const [tx,ty]=transform(m,vx,vy);
        const fx=sx&&Math.abs(tx)>1e-8?sx.delta/tx:null,fy=sy&&Math.abs(ty)>1e-8?sy.delta/ty:null;
        const useX=fx!==null&&(fy===null||sx!.priority<sy!.priority||sx!.priority===sy!.priority&&Math.abs(fx)<=Math.abs(fy));
        const f=useX?fx:fy;
        if(f!==null&&Math.hypot(tx*f,ty*f)<=targets.tolerance){
          if(ratio){
            const factor=desired.width/b.width+f*(center?2:1);
            correction=[axes.x?(factor-1)*b.width/(center?2:1)*axes.x-deltaX:0,axes.y?(factor-1)*b.height/(center?2:1)*axes.y-deltaY:0];
          }else correction=[vx*f,vy*f];
        }
      }else correction=transform(m.inverse(),sx?.delta??0,sy?.delta??0);
      desired=resizeBounds({...request,deltaX:deltaX+correction[0],deltaY:deltaY+correction[1]});
      const [actualX,actualY]=point(desired);
      guides(sx&&Math.abs(originX+actualX-sx.guide)<.01?sx.guide:undefined,sy&&Math.abs(originY+actualY-sy.guide)<.01?sy.guide:undefined);
    }
    const num=(value:number)=>({type:'number' as const,value:Math.round(value*1000000)/1000000});
    let unavailable=false;
    const change=(name:keyof Geometry,value:number,old:number)=>{
      if(Math.abs(value-old)<=1e-6)return;
      // Rotating a resize's local origin can affect the other coordinate.
      // Never replace a token reference through that secondary adjustment.
      const raw=edit.node.properties[name]??edit.definitions[name]?.defaultValue;
      if(!edit.definitions[name]||raw?.type==='token'||!Number.isFinite(value)){unavailable=true;return;}
      edit.properties[name]=num(value);
    };
    edit.properties={};
    Object.assign(edit.wrapper.style,edit.style);
    const own=getComputedStyle(edit.wrapper).transform;
    const ownMatrix=own==='none'?new DOMMatrixReadOnly():new DOMMatrixReadOnly(own);
    let [shiftX,shiftY]=transform(ownMatrix,desired.x,desired.y);
    const centered=rotatesAroundCenter(edit.node.properties.rotationOrigin);
    if(centered&&!group){
      const dx=(b.width-desired.width)/2,dy=(b.height-desired.height)/2;
      const scale=Math.hypot(ownMatrix.a,ownMatrix.b);
      const [rx,ry]=transform(ownMatrix,dx,dy);
      shiftX+=scale*dx-rx;shiftY+=scale*dy-ry;
    }
    // In a flow, layout owns position; only the fixed axis size may be edited.
    const targetBounds={x:b.x+(edit.inStack?0:shiftX),y:b.y+(edit.inStack?0:shiftY),width:desired.width,height:desired.height};
    if(group){
      const value=oldScale*desired.width/Math.max(b.width,1e-10);
      const box=edit.model.boxes.get(edit.node.id);
      const originX=box?.originX??0,originY=box?.originY??0;
      const cx=centered?b.width/2:originX,cy=centered?b.height/2:originY;
      const [ox,oy]=transform(ownMatrix,cx*(value/oldScale-1),cy*(value/oldScale-1));
      if(!edit.inStack){
        targetBounds.x+=ox-(cx-originX)*(value-oldScale);
        targetBounds.y+=oy-(cy-originY)*(value-oldScale);
      }
      change('transformScale',value,oldScale);
      // Group geometry is derived from children; scale and translate, never edit width/height.
      const angle=rawNumber('rotation',0);
      edit.wrapper.style.transform=edit.properties.transformScale&&box?nodeTransform(box,angle,value,centered):edit.style.transform??'';
      targetBounds.width=b.width;targetBounds.height=b.height;
    }
    for(const horizontal of [true,false]){
      const size=horizontal?'width':'height',coordinate=horizontal?'x':'y',trailing=horizontal?'rightOffset':'bottomOffset';
      const mode=anchor(edit.model,edit.node,horizontal),delta=targetBounds[coordinate]-b[coordinate];
      const resized=!group&&Math.abs(targetBounds[size]-b[size])>1e-6;
      if(!resized&&Math.abs(delta)<1e-6)continue;
      if(resized&&(edit.inStack||mode!=='Stretch'))change(size,targetBounds[size],rawNumber(size,b[size]));
      if(!edit.inStack){
        if(mode==='Start'){
          const old=rawNumber(coordinate,0);change(coordinate,old+delta,old);
        }else{
          const offsets=offsetsForBounds(edit.model,edit.node,targetBounds,horizontal,mode);
          if(!offsets){restore(edit);edit.properties={};return;}
          for(const name of [coordinate,trailing] as const){const value=offsets[name];if(value?.type==='number')change(name,value.value,rawNumber(name,0));}
        }
        edit.wrapper.style[geometryStyles[coordinate]]=(parseFloat(edit.style[geometryStyles[coordinate]]??'0')+delta)+'px';
      }
      if(resized)edit.wrapper.style[geometryStyles[size]]=targetBounds[size]+'px';
    }
    if(unavailable){edit.properties={};guides();resizeLabel=undefined;restore(edit);return;}
    if(!Object.keys(edit.properties).length)restore(edit);
    resizeLabel=`${Math.round(desired.width*100)/100} × ${Math.round(desired.height*100)/100}`;
  }
  function preview(edit: Edit, deltaX: number, deltaY: number, keepRatio=false, targets:ReturnType<typeof snapTargets>|null=null,fromCenter=false) {
    [deltaX,deltaY]=transform(edit.matrix.inverse(),deltaX,deltaY);
    if(edit.handle){previewResize(edit,deltaX,deltaY,keepRatio,targets,fromCenter);return;}
    const resizing=false;
    edit.properties = {};
    for (const [index, name] of edit.names.entries()) {
      const { minimum = -Infinity, maximum = Infinity } = edit.definitions[name] ?? {};
      // Ignore subpixel noise introduced by the inverse viewport transform.
      const delta = Math.round((index ? deltaY : deltaX) * 1000) / 1000;
      const initial = edit.initial[name];
      if (initial === undefined) continue;
      const axisMinimum=resizing?Number(gridValue(edit.model,edit.node,name==='width'?'minWidth':'minHeight')??0):-Infinity;
      const axisMaximum=resizing?Number(gridValue(edit.model,edit.node,name==='width'?'maxWidth':'maxHeight')??Infinity):Infinity;
      const value = Math.max(minimum ?? -Infinity,axisMinimum, Math.min(maximum ?? Infinity,axisMaximum, initial + delta));
      const style = geometryStyles[name];
      if (value === initial) {
        edit.wrapper.style[style] = edit.style[style] ?? '';
        continue;
      }
      edit.properties[name] = { type: 'number', value };
      const parentOrigin = name === 'x' || name === 'y' ? edit.parentBounds[name] : 0;
      edit.wrapper.style[style] = `${edit.bounds[name] - parentOrigin + value - initial}px`;
    }
    if(!edit.inStack){
      // Convert the visual gesture to the existing anchors, never to a new mode.
      const desired={...edit.bounds};
      for(const name of edit.names){
        const change=edit.properties[name],initial=edit.initial[name];
        if(change&&initial!==undefined)desired[name]+=change.value-initial;
      }
      for(const horizontal of [true,false]){
        const coordinate=horizontal?'x':'y',size=horizontal?'width':'height';
        if(!edit.properties[coordinate]&&!edit.properties[size])continue;
        const mode=anchor(edit.model,edit.node,horizontal);
        if(mode==='Start')continue;
        const offsets=offsetsForBounds(edit.model,edit.node,desired,horizontal,mode);
        if(!offsets){restore(edit);edit.properties={};return;}
        for(const [name,value] of Object.entries(offsets)){
          if(value?.type==='number'&&(name==='x'||name==='y'||name==='rightOffset'||name==='bottomOffset'))edit.properties[name]=value;
        }
        if(mode==='Stretch')delete edit.properties[size];
      }
    }
  }

  function restore(edit: Edit) {
    Object.assign(edit.wrapper.style, edit.style);
    paintOverlay();
  }

  function commit(edit: Edit,others:Edit[]=[]) {
    if(others.length||(getContext().selectedIds?.length??0)>1){const edits=[edit,...others];const operations=edits.filter(e=>Object.keys(e.properties).length).map(e=>({action:'set' as const,nodeId:e.node.id,expectedParentId:authoredParent(e.node),properties:e.properties}));if(!operations.length)return;const settle=(confirmed:boolean)=>{if(!confirmed)edits.forEach(restore);};if(!editBatch(operations,edit.revision,settle))settle(false);return;}
    if (!Object.keys(edit.properties).length) return;
    const accepted = editGeometry({
      nodeId: edit.node.id, expectedParentId: authoredParent(edit.node),
      expectedRevision: edit.revision, properties: edit.properties
    }, confirmed => { if (!confirmed) restore(edit); });
    if (!accepted) restore(edit);
  }

  function release(edit: Gesture): Gesture {
    gesture = null;
    guides();resizeLabel=undefined;
    if(edit.handle)previewGeometry(edit.node.id,null);
    paintOverlay();
    if (viewport.hasPointerCapture(edit.pointer)) viewport.releasePointerCapture(edit.pointer);
    return edit;
  }

  function cancel() {
    if (gesture) {const edit=release(gesture);[edit,...edit.others].forEach(restore);}
  }

  function groupPath(wrapper:HTMLElement):HTMLElement[]{
    const path=[wrapper];
    for(let parent=wrapper.parentElement;parent&&parent!==boundary;parent=parent.parentElement)
      if(parent.hasAttribute('data-group'))path.push(parent);
    return path;
  }
  const componentDropMarker=document.createElement('div');
  componentDropMarker.className='component-drop-marker';componentDropMarker.hidden=true;
  viewport.append(componentDropMarker);
  function clearComponentDrop(){componentDropMarker.hidden=true;setHint('');}
  function componentDropPlan(event:DragEvent){
    const id=componentDrag(),model=getModel(),scale=getScale();
    if(!id||!model||!writable()||isEditPending()||model.revision!==getContext().revision||scale<=0)return null;
    const rect=boundary.getBoundingClientRect();
    const placement=planComponentDrop(model,(event.clientX-rect.left)/scale,(event.clientY-rect.top)/scale);
    return placement?{id,model,placement,scale,rect}:null;
  }
  viewport.addEventListener('dragover',event=>{
    if(!componentDrag()||!event.dataTransfer?.types.includes('application/x-figvam-component'))return;
    event.preventDefault();
    const plan=componentDropPlan(event);
    event.dataTransfer.dropEffect=plan?'copy':'none';
    if(!plan){componentDropMarker.hidden=true;setHint(translate("Вставка в эту область недоступна."));return;}
    const b=plan.placement.bounds;
    const origin=viewport.getBoundingClientRect();
    Object.assign(componentDropMarker.style,{left:(plan.rect.left-origin.left+b.x*plan.scale)+'px',
      top:(plan.rect.top-origin.top+b.y*plan.scale)+'px',width:Math.max(3,b.width*plan.scale)+'px',height:Math.max(3,b.height*plan.scale)+'px'});
    componentDropMarker.hidden=false;
    setHint(translate("Вставка: ")+(plan.model.nodes.get(plan.placement.parentId)?.name||translate("Экран")));
  },{signal});
  viewport.addEventListener('dragleave',event=>{if(!(event.relatedTarget instanceof Node)||!viewport.contains(event.relatedTarget))clearComponentDrop();},{signal});
  viewport.addEventListener('drop',event=>{
    if(!componentDrag()||!event.dataTransfer?.types.includes('application/x-figvam-component'))return;
    event.preventDefault();const plan=componentDropPlan(event);
    clearComponentDrop();finishComponentDrag();
    if(!plan||!insertComponent(plan.id,plan.placement,plan.model.revision))setHint(translate("Не удалось вставить компонент в выбранную область."));
  },{signal});
  window.addEventListener('dragend',()=>{if(!componentDropMarker.hidden)clearComponentDrop();finishComponentDrag();},{signal});
  function authoredWrapper(wrapper:HTMLElement|null):HTMLElement|null {
    const node=wrapper?.dataset.visualNode?getModel()?.nodes.get(wrapper.dataset.visualNode):undefined;
    return node&&isComponentVisual(node)?gridWrapper(node.designComponentOwnerId!):wrapper;
  }
  function collectionTarget(element:Element|null){
    const model=getModel();
    if(!model||!element||!boundary.contains(element))return null;
    const wrapper=element.closest<HTMLElement>('[data-visual-node]');
    let node=wrapper?.dataset.visualNode?model.nodes.get(wrapper.dataset.visualNode):undefined;
    // Nested projected repeaters are not authored independently in this screen.
    if(node?.designComponentOwnerId||!node?.designOccurrence&&!node?.designCollection)return null;
    const root=getContext().authoringRoot;
    if(root&&node.designOccurrence){
      const target=model.nodes.get(root),owner=model.nodes.get(node.designOccurrence.repeaterId);
      if(target&&owner?.designCollection)return {model,node:target,collection:{...owner.designCollection,templateNodeId:root}};
    }
    while(node?.designOccurrence)node=model.nodes.get(node.designOccurrence.repeaterId);
    return node?.designCollection?{model,node,collection:node.designCollection}:null;
  }
  viewport.addEventListener('dblclick',event=>{
    const collection=collectionTarget(event.target instanceof Element?event.target:null);
    if(collection){event.preventDefault();event.stopPropagation();editCollectionTemplate(collection.collection.templateNodeId);return;}
    const wrapper=authoredWrapper(document.elementFromPoint(event.clientX,event.clientY)?.closest<HTMLElement>('[data-visual-node]')??null);
    if(!wrapper||!boundary.contains(wrapper)||wrapper.hasAttribute('data-template-visual'))return;
    const path=groupPath(wrapper),index=path.findIndex(item=>item.dataset.visualNode===getContext().selection?.id);
    const next=target((path[Math.max(0,index-1)]??wrapper).dataset.visualNode);
    if(next?.node.kind==='Path'&&!paths.active){selectLayer(next.node,next.model.orderedNodes,'replace');if(paths.startEdit(next.node.id)){event.preventDefault();paintOverlay();return;}}
    if(path.length>1&&next){event.preventDefault();selectLayer(next.node,next.model.orderedNodes,'replace');}
  },{signal});
  viewport.addEventListener('pointerdown', event => {
    if(paths.begin(event))return;
    const markerHandle=event.target instanceof Element?event.target.closest<SVGElement>('[data-resize-handle]'):null;
    const resize=markerHandle?.dataset.resizeHandle as ResizeHandle|undefined;
    if (!event.isPrimary || (event.button !== 0 && event.button !== 2) || event.altKey&&!resize || event.target instanceof Element&&event.target.closest('[data-guide-id]')) return;
    const collection=collectionTarget(event.target instanceof Element?event.target:null);
    if(collection&&!resize&&event.target instanceof Element&&event.target.closest('[data-design-occurrence]')){
      event.preventDefault();event.stopPropagation();viewport.focus({preventScroll:true});
      selectLayer(collection.node,collection.model.orderedNodes,event.shiftKey||event.ctrlKey||event.metaKey?'toggle':'replace');return;
    }
    const hit=event.target instanceof Element?event.target.closest<HTMLElement>('[data-visual-node]'):null;
    const privateVisual=!!hit&&authoredWrapper(hit)!==hit;
    const splitter=!privateVisual&&event.target instanceof Element?event.target.closest<HTMLElement>('[data-splitter]'):null;
    if(splitter&&event.button===0){
      event.preventDefault();event.stopPropagation();
      if(splitter.dataset.splitter)startSplit(event,splitter.dataset.splitter);
      return;
    }
    const marker=event.target instanceof HTMLElement?event.target.closest<HTMLElement>('[data-grid-axis]'):null;
    if(marker&&event.button===0){
      const model=getModel(),id=getContext().selection?.id,parent=id?model?.nodes.get(id):undefined;
      const axis=marker.dataset.gridAxis,index=Number(marker.dataset.gridIndex);
      if(model&&parent&&(axis==='row'||axis==='column')&&planTrackResize(model,parent,axis,index,0)){
        event.preventDefault();event.stopPropagation();startGrid(event,model,parent,{kind:'resize',axis,index});
      }
      return;
    }
    let wrapper = resize?selectedWrapper:authoredWrapper(hit);
    if (!wrapper || !boundary.contains(wrapper)) {
      if(event.button!==0)return;
      const model=getModel();
      if(model&&event.shiftKey&&!(event.target instanceof Element&&event.target.closest('[data-guide-id]'))){event.preventDefault();viewport.focus({preventScroll:true});region={pointer:event.pointerId,x:event.clientX,y:event.clientY,model,scale:getScale(),add:event.ctrlKey||event.metaKey};viewport.setPointerCapture(event.pointerId);}
      return;
    }
    if(wrapper.hasAttribute('data-template-visual'))return;
    event.preventDefault();
    viewport.focus({ preventScroll: true });
    const chain=groupPath(wrapper),active=getContext().selection?.id;
    if(!resize)wrapper=chain.find(item=>item.dataset.visualNode===active)??chain.at(-1)??wrapper;
    const id = wrapper.dataset.visualNode, selected = target(id);
    if (!selected || gesture) return;
    if(event.button===2){if(!(getContext().selectedIds??[]).includes(selected.node.id))selectLayer(selected.node,selected.model.orderedNodes,'replace');return;}
    if(!resize&&(event.shiftKey||event.ctrlKey||event.metaKey)){selectLayer(selected.node,selected.model.orderedNodes,'toggle');return;}
    const ids=getContext().selectedIds??[];
    if (getContext().selection?.id !== id && selectLayer(selected.node, selected.model.orderedNodes,ids.includes(selected.node.id)?'preserve':'replace') === false) return;
    const gridParent=selected.model.nodes.get(selected.node.parentId);
    const cell=selected.model.boxes.get(selected.node.id);
    if(!resize&&gridParent&&!gridParent.designComponentOwnerId&&cell?.gridRow!==undefined&&cell.gridColumn!==undefined&&(getContext().selectedIds?.length??0)<=1){
      startGrid(event,selected.model,gridParent,{kind:'drop',node:selected.node});return;
    }
    const roots=selectionRoots(selected.model,getContext().selectedIds??[selected.node.id]);
    const edits=roots.map(nodeId=>{const el=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(nodeId)}"]`);return el?begin(nodeId,el,resize??null):null;});
    if(edits.some(e=>!e))return;
    const edit=edits.find(e=>e?.node.id===id)??edits[0];
    if (!edit) return;
    const others=edits.filter((e):e is Edit=>!!e&&e!==edit);
    gesture = { ...edit, others, pointer: event.pointerId, x: event.clientX, y: event.clientY, scale: getScale(), moved: false, targets:collectTargets([edit,...others]) };
    viewport.setPointerCapture(event.pointerId);
  }, { capture: true, signal });

  function track(event: PointerEvent) {
    if(paths.move(event))return;
    if(trackSplit(event)||trackGrid(event))return;
    if(region?.pointer===event.pointerId){const b=regionBounds(event),v=viewport.getBoundingClientRect();if(b){marquee.hidden=false;Object.assign(marquee.style,{left:b.left-v.left+'px',top:b.top-v.top+'px',width:b.right-b.left+'px',height:b.bottom-b.top+'px'});}return;}
    if (gesture?.pointer !== event.pointerId) return;
    if (gesture.scale !== getScale() || gesture.revision !== getContext().revision || gesture.model !== getModel() || !writable()) {
      cancel();
      return;
    }
    const dx = event.clientX - gesture.x, dy = event.clientY - gesture.y;
    if (!gesture.moved && Math.hypot(dx, dy) < 3) return;
    gesture.moved = true;
    guides();
    let deltaX=dx/gesture.scale,deltaY=dy/gesture.scale;
    const grid=getGrid(),snap=(grid.snap||grid.snapObjects||grid.snapGuides!==false&&grid.guidesVisible!==false)&&!event.ctrlKey&&!event.metaKey;
    if(snap&&!gesture.names.includes('width'))[deltaX,deltaY]=snapTranslation(gesture,deltaX,deltaY);
    preview(gesture,deltaX,deltaY,event.shiftKey,snap&&gesture.handle?snapTargets(gesture.targets):null,event.altKey);
    for(const edit of gesture.others)preview(edit,deltaX,deltaY);
    if(gesture.handle){
      const parent=gesture.model.nodes.get(gesture.node.parentId);
      const automaticSize=(node:CanvasNode)=>['widthMode','heightMode'].some(name=>['Content','Fill'].includes(String(gridValue(gesture!.model,node,name))));
      const needsLayout=gesture.inStack||gesture.node.kind==='Group'||!!gesture.node.childCount||
        automaticSize(gesture.node)||!!parent&&(automaticSize(parent)||parent.kind==='Group');
      if(needsLayout)previewGeometry(gesture.node.id,gesture.properties);
    }
    paintOverlay();
  }

  viewport.addEventListener('pointermove', track, { signal });
  viewport.addEventListener('pointerup', event => {
    if(paths.finish(event))return;
    track(event);
    if(splitGesture?.pointer===event.pointerId){finishSplit(true);return;}
    if(gridGesture?.pointer===event.pointerId){finishGrid(true);return;}
    if(region?.pointer===event.pointerId){const current=region,b=regionBounds(event);cancelRegion();if(b&&current.model===getModel()&&current.scale===getScale()){const items=current.model.orderedNodes.filter(node=>{const el=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(node.id)}"]`);if(node.designOccurrence||node.templateVisual||isComponentVisual(node)||!el||inheritedLock(current.model,node.id)||getComputedStyle(el).visibility==='hidden'||!el.getClientRects().length)return false;const r=el.getBoundingClientRect();return r.left>=b.left&&r.right<=b.right&&r.top>=b.top&&r.bottom<=b.bottom;});selectRegion(items,current.model.orderedNodes,current.add);}return;}
    if (gesture?.pointer === event.pointerId) {const edit=release(gesture);commit(edit,edit.others);}
  }, { signal });
  for (const type of ['pointercancel', 'lostpointercapture'] as const) {
    viewport.addEventListener(type, event => {
      paths.onCancel(event);
      if(splitGesture?.pointer===event.pointerId)finishSplit(false);
      if(gridGesture?.pointer===event.pointerId)finishGrid(false);
      if(region?.pointer===event.pointerId)cancelRegion();
      if (gesture?.pointer === event.pointerId) cancel();
    }, { signal });
  }
  viewport.addEventListener('wheel', event => {
    if (gesture||region||gridGesture||splitGesture||paths.dragging) event.preventDefault();
  }, { capture: true, passive: false, signal });
  viewport.addEventListener('keydown', event => {
    if(paths.key(event)){paintOverlay();return;}
    if(event.target instanceof Element&&event.target.closest('[data-guide-id]'))return;
    if(event.key==='Escape'&&splitGesture){event.preventDefault();finishSplit(false);return;}
    if(event.key==='Escape'&&gridGesture){event.preventDefault();finishGrid(false);return;}
    if(event.key==='Escape'&&region){event.preventDefault();cancelRegion();return;}
    if (event.key === 'Escape' && gesture) {
      event.preventDefault();
      cancel();
      return;
    }
    const delta = arrows[event.key];
    if (gesture && delta) {
      event.preventDefault();
      return;
    }
    if (event.altKey || event.ctrlKey || event.metaKey || !selectedWrapper || !writable()) return;
    if (event.key === 'Delete') {
      event.preventDefault();
      if (!gesture && !isEditPending()) deleteSelected();
      return;
    }
    if (!delta) return;
    event.preventDefault();
    const ids=getContext().selectedIds??[],model=getModel();
    if(model&&ids.length>1){
      if(event.shiftKey)return;
      const edits=selectionRoots(model,ids).map(id=>{const wrapper=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(id)}"]`);return wrapper?begin(id,wrapper,null):null;});
      if(edits.some(e=>!e))return;const valid=edits.filter((e):e is Edit=>!!e);const first=valid[0];if(first){valid.forEach(e=>preview(e,...delta));commit(first,valid.slice(1));}return;
    }
    const selected=target(selectedWrapper.dataset.visualNode);
    if(event.shiftKey&&selected?.inStack)return;
    const edit = begin(selectedWrapper.dataset.visualNode, selectedWrapper, event.shiftKey?(delta[0]?'E':'S'):null);
    if (!edit) return;
    preview(edit, ...delta);
    resizeLabel=undefined;paintOverlay();commit(edit);
  }, { capture: true, signal });

  function cancelGesture(){paths.cancelGesture();cancel();cancelRegion();finishGrid(false);finishSplit(false);}
  return { sync, paintOverlay, cancelGesture,startPen:()=>{const result=paths.startPen();paintOverlay();return result;},exitPathEditor:()=>{paths.exit();paintOverlay();},pathAction:(action:import('./path-editor').PathEditingAction)=>{paths.action(action);paintOverlay();}, dispose() { cancelGesture(); paths.dispose(); listeners.abort(); selectionOverlay.dispose();marquee.remove();gridOverlay.remove();componentDropMarker.remove(); } };
}
