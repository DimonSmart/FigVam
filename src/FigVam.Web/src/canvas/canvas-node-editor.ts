import { planComponentDrop, type ComponentPlacement } from './component-placement';
import { resolvePropertyToken } from '../core/tokens/token-resolution.js';
import { anchor, positioned, offsetsForBounds } from './parent-constraints';
import type { CanvasModel, CanvasNode, Bounds, PropertyDefinitions } from './canvas-model';
import { splitRatioAfterDelta } from './split-interaction';
import { planGridDrop, planTrackResize, gridTracks, gridValue, type GridAxis } from './grid-edit';
import type { NodeEdit } from '../features/editor/node-command';
import { prioritizedSnap, proportionalSize, selectionRoots, inheritedLock, type GridSettings } from './visual-geometry';

type Axis = keyof Bounds;
type Geometry = Partial<Record<Axis|'transformScale'|'rightOffset'|'bottomOffset', { type: 'number'; value: number }>>;
type GeometryStyle = 'left' | 'top' | 'width' | 'height';
interface GeometryCommand { nodeId: string; expectedParentId: string; expectedRevision: number; properties: Geometry }
interface NodeEditorOptions {
  element(id: string): HTMLElement;
  getContext(): { authoringRoot?:string|null;documentRole: string | null; revision: number | null; selection?: { id: string } | null;selectedIds?:readonly string[] };
  getModel(): CanvasModel | null;
  getScale(): number;
  getGrid(): GridSettings;
  selectLayer(node: CanvasNode, orderedNodes: CanvasNode[],mode?:'replace'|'toggle'|'preserve'): boolean | void;
  selectRegion(nodes:CanvasNode[],orderedNodes:CanvasNode[],add:boolean):void;
  editBatch(operations:NodeEdit[],revision:number,settle:(confirmed:boolean)=>void):boolean;
  editGeometry(command: GeometryCommand, settle: (confirmed: boolean) => void): boolean;
  isEditPending(): boolean;
  previewSplit?(id:string,ratio:number|null):void;
  setHint(hint:string):void;
  deleteSelected():void;
  editCollectionTemplate?(id:string):void;
  componentDrag?():string|null;
  insertComponent?(id:string,placement:ComponentPlacement,revision:number):boolean;
  finishComponentDrag?():void;
}
interface Target { model: CanvasModel; node: CanvasNode; bounds: Bounds; parentBounds: Bounds; definitions: PropertyDefinitions; inStack: boolean }
interface Edit extends Target {
  wrapper: HTMLElement; screenBounds:Bounds; matrix:DOMMatrixReadOnly; names: Axis[]; initial: Partial<Record<Axis, number>>; revision: number;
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
  element, getContext, getModel, getScale, getGrid, selectLayer, selectRegion, editGeometry, editBatch, isEditPending, previewSplit=()=>{}, setHint, deleteSelected, editCollectionTemplate=()=>{}, componentDrag=()=>null, insertComponent=()=>false, finishComponentDrag=()=>{}
}: NodeEditorOptions) {
  const listeners = new AbortController();
  const signal = listeners.signal;
  const viewport = element('viewport'), boundary = element('screen-boundary');
  const resizeHandle = document.createElement('span');
  resizeHandle.className = 'canvas-resize-handle';
  resizeHandle.title = 'Изменить размер (Shift — сохранить пропорции)';
  resizeHandle.setAttribute('aria-hidden', 'true');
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
      model.revision!==getContext().revision||inheritedLock(model,id))return;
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
      editBatch([{action:'set',nodeId:g.parent.id,expectedParentId:g.parent.parentId,
        properties:{splitRatio:{type:'number',value:g.ratio}}}],g.model.revision,()=>{});
  }
  const gridOverlay=document.createElement('div');gridOverlay.className='canvas-grid-overlay';
  const dropHighlight=document.createElement('div');dropHighlight.className='canvas-grid-drop';dropHighlight.hidden=true;
  function gridWrapper(id:string){return boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(id)}"]`);}
  function gridGeometry(model:CanvasModel,parent:CanvasNode){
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
        handle.title=axis==='row'?'Изменить размер строки':'Изменить размер столбца';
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
    if(!wrapper||!writable()||isEditPending()||model.revision!==getContext().revision)return false;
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
    if (!node || node.designOccurrence || inheritedLock(model,id)) return null;
    const definitions = model.kinds.get(node.kind)?.properties;
    const bounds = model.boxes.get(id)?.bounds, parentBounds = model.boxes.get(node.parentId)?.bounds;
    if (!definitions || !bounds || !parentBounds) return null;
    return { model, node, bounds, parentBounds, definitions, inStack: !positioned(model,node) };
  }

  function resizeAxis(selected:Target,horizontal:boolean) {
    if(!selected.inStack&&anchor(selected.model,selected.node,horizontal)==='Stretch')return true;
    const name=horizontal?'widthMode':'heightMode';
    const value=selected.node.properties[name]??selected.definitions[name]?.defaultValue;
    return !value||value.type==='enum'&&value.value==='Fixed';
  }
  function fixedSize(selected:Target) {
    return resizeAxis(selected,true)&&resizeAxis(selected,false);
  }
  function canResize(selected:Target){
    return fixedSize(selected)||!selected.inStack&&
      (anchor(selected.model,selected.node,true)==='Stretch'||anchor(selected.model,selected.node,false)==='Stretch');
  }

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
    setHint(stack ? 'Положение слоя задаёт стек. Изменить размер можно в инспекторе, порядок — в дереве слоёв.' : '');
    if (!selectedWrapper || !selected || (stack && selected.node.kind!=='Group') || !writable() || (getContext().selectedIds?.length??0)>1) {
      resizeHandle.remove();
      return;
    }
    selectedWrapper.dataset.canvasEditable = '';
    if (resizeHandle.parentElement !== selectedWrapper) selectedWrapper.append(resizeHandle);
    if(selected.node.kind!=='Group'&&!canResize(selected)){
      resizeHandle.remove();
      return;
    }
    const tokenSized = ['width', 'height'].filter(name =>
      selected.node.properties[name]?.type === 'token');
    resizeHandle.title = tokenSized.length
      ? 'Размер связан с токеном: ' + tokenSized.join(', ')
      : 'Изменить размер (Shift — сохранить пропорции)';
  }

  function begin(id: string | undefined, wrapper: HTMLElement, resize: boolean): Edit | null {
    const revision = getContext().revision;
    if (revision === null) return null;
    const selected = target(id);
    if (!selected || (selected.inStack && !(resize && selected.node.kind==='Group')) || !writable() || isEditPending()) return null;
    if(resize&&selected.node.kind!=='Group'&&!canResize(selected))return null;
    const names: Axis[] = resize ? ['width', 'height'] : ['x', 'y'];
    const initial: Edit['initial'] = {};
    for (const name of names) {
      if(resize && (selected.node.kind==='Group'||!resizeAxis(selected,name==='width')||anchor(selected.model,selected.node,name==='width')==='Stretch')){initial[name]=selected.bounds[name];continue;}
      const definition = selected.definitions[name];
      if (!definition) return null;
      const value = selected.node.properties[name] ?? definition.defaultValue;
      if(resize&&value?.type==='token')return null;
      const resolved = value?.type === 'token'
        ? resolvePropertyToken(value, selected.model.tokens, selected.model.theme ?? 'Light', definition)
        : { value, error: null };
      if (resolved.error || resolved.value?.type !== (value?.type === 'token' ? 'dimension' : 'number') || !('value' in resolved.value) || typeof resolved.value.value !== 'number') return null;
      initial[name] = resolved.value.value;
    }
    return {
      ...selected, wrapper,screenBounds:screenBounds(wrapper),matrix:localMatrix(wrapper,resize), names, initial, revision, properties: {},
      style: {...Object.fromEntries(names.map(name => [geometryStyles[name], wrapper.style[geometryStyles[name]]])),transform:wrapper.style.transform}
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
    for(const node of first.model.orderedNodes){if(excluded.has(node.id)||!parents.has(node.parentId))continue;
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
  function preview(edit: Edit, deltaX: number, deltaY: number, keepRatio=false, targets:ReturnType<typeof snapTargets>|null=null) {
    const resizing=edit.names.includes('width');
    const ratio=resizing&&(edit.node.kind==='Group'||fixedSize(edit))&&(keepRatio||edit.node.properties.aspectRatioLocked?.type==='boolean'&&edit.node.properties.aspectRatioLocked.value);
    [deltaX,deltaY]=transform(edit.matrix.inverse(),deltaX,deltaY);
    const width=edit.initial.width??0,height=edit.initial.height??0;
    if(resizing && edit.node.kind==='Group'){
      const scale=edit.node.properties.transformScale,rotation=edit.node.properties.rotation;
      const old=scale?.type==='number'?scale.value:1,angle=rotation?.type==='number'?rotation.value:0;
      const def=edit.definitions.transformScale;
      let delta=(width*deltaX+height*deltaY)/Math.max(width*width+height*height,1e-10);
      if(targets){
        const b=edit.screenBounds,[wx,wy]=transform(edit.matrix,width,0),[hx,hy]=transform(edit.matrix,0,height);
        const vx=wx+hx,vy=wy+hy,anchorX=b.x-Math.min(0,wx,hx,vx)+vx,anchorY=b.y-Math.min(0,wy,hy,vy)+vy;
        const sx=targets.find('x',[anchorX+vx*delta]),sy=targets.find('y',[anchorY+vy*delta]);
        const fx=sx&&Math.abs(vx)>1e-8?sx.delta/vx:null,fy=sy&&Math.abs(vy)>1e-8?sy.delta/vy:null;
        const useX=fx!==null&&(fy===null||sx!.priority<sy!.priority||sx!.priority===sy!.priority&&Math.abs(fx)<=Math.abs(fy)),f=useX?fx:fy;
        if(f!==null&&Math.hypot(vx*f,vy*f)<=targets.tolerance){delta+=f;guides(useX?sx?.guide:undefined,useX?undefined:sy?.guide);}
      }
      const value=Math.max(def?.minimum??0.000001,Math.min(def?.maximum??1e6,old*(1+delta)));
      edit.properties=value===old?{}:{transformScale:{type:'number',value}};
      edit.wrapper.style.transform=value===old?(edit.style.transform??''):`rotate(${angle}deg) scale(${value})`;
      return;
    }
    const range=(name:Axis)=>({min:edit.definitions[name]?.minimum??0,max:edit.definitions[name]?.maximum??Infinity});
    if(ratio){
      const size=proportionalSize(width,height,deltaX,deltaY,range('width'),range('height'));
      if(!size){restore(edit);edit.properties={};return;}
      deltaX=size[0]-width;deltaY=size[1]-height;
    }
    if(targets&&resizing){
      const b=edit.screenBounds;
      const [wx,wy]=transform(edit.matrix,width,0),[hx,hy]=transform(edit.matrix,0,height);
      const anchorX=b.x-Math.min(0,wx,hx,wx+hx)+wx+hx,anchorY=b.y-Math.min(0,wy,hy,wy+hy)+wy+hy;
      const [dx,dy]=transform(edit.matrix,deltaX,deltaY);
      const sx=targets.find('x',[anchorX+dx]),sy=targets.find('y',[anchorY+dy]);
      if(ratio){
        const [vx,vy]=transform(edit.matrix,width,height);
        const fx=sx&&Math.abs(vx)>1e-8?sx.delta/vx:null,fy=sy&&Math.abs(vy)>1e-8?sy.delta/vy:null;
        const useX=fx!==null&&(fy===null||(sx!.priority<sy!.priority||sx!.priority===sy!.priority&&Math.abs(fx)<=Math.abs(fy))),f=useX?fx:fy;
        if(f!==null&&Math.hypot(vx*f,vy*f)<=targets.tolerance){
          const size=proportionalSize(width,height,deltaX+width*f,deltaY+height*f,range('width'),range('height'));
          if(size&&Math.abs(size[0]-width-deltaX-width*f)<1e-6){deltaX=size[0]-width;deltaY=size[1]-height;guides(useX?sx?.guide:undefined,useX?undefined:sy?.guide);}
        }
      }else{
        [deltaX,deltaY]=transform(edit.matrix.inverse(),dx+(sx?.delta??0),dy+(sy?.delta??0));
        guides(sx?.guide,sy?.guide);
      }
    }
    edit.properties = {};
    for (const [index, name] of edit.names.entries()) {
      if(resizing&&!resizeAxis(edit,name==='width'))continue;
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
  }

  function commit(edit: Edit,others:Edit[]=[]) {
    if(others.length||(getContext().selectedIds?.length??0)>1){const edits=[edit,...others];const operations=edits.filter(e=>Object.keys(e.properties).length).map(e=>({action:'set' as const,nodeId:e.node.id,expectedParentId:e.node.parentId,properties:e.properties}));if(!operations.length)return;const settle=(confirmed:boolean)=>{if(!confirmed)edits.forEach(restore);};if(!editBatch(operations,edit.revision,settle))settle(false);return;}
    if (!Object.keys(edit.properties).length) return;
    const accepted = editGeometry({
      nodeId: edit.node.id, expectedParentId: edit.node.parentId,
      expectedRevision: edit.revision, properties: edit.properties
    }, confirmed => { if (!confirmed) restore(edit); });
    if (!accepted) restore(edit);
  }

  function release(edit: Gesture): Gesture {
    gesture = null;
    guides();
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
    if(!plan){componentDropMarker.hidden=true;setHint('Вставка в эту область недоступна.');return;}
    const b=plan.placement.bounds;
    const origin=viewport.getBoundingClientRect();
    Object.assign(componentDropMarker.style,{left:(plan.rect.left-origin.left+b.x*plan.scale)+'px',
      top:(plan.rect.top-origin.top+b.y*plan.scale)+'px',width:Math.max(3,b.width*plan.scale)+'px',height:Math.max(3,b.height*plan.scale)+'px'});
    componentDropMarker.hidden=false;
    setHint('Вставка: '+(plan.model.nodes.get(plan.placement.parentId)?.name||'Экран'));
  },{signal});
  viewport.addEventListener('dragleave',event=>{if(!(event.relatedTarget instanceof Node)||!viewport.contains(event.relatedTarget))clearComponentDrop();},{signal});
  viewport.addEventListener('drop',event=>{
    if(!componentDrag()||!event.dataTransfer?.types.includes('application/x-figvam-component'))return;
    event.preventDefault();const plan=componentDropPlan(event);
    clearComponentDrop();finishComponentDrag();
    if(!plan||!insertComponent(plan.id,plan.placement,plan.model.revision))setHint('Не удалось вставить компонент в выбранную область.');
  },{signal});
  window.addEventListener('dragend',()=>{if(!componentDropMarker.hidden)clearComponentDrop();finishComponentDrag();},{signal});
  function collectionTarget(element:Element|null){
    const model=getModel();
    if(!model||!element||!boundary.contains(element))return null;
    const wrapper=element.closest<HTMLElement>('[data-visual-node]');
    let node=wrapper?.dataset.visualNode?model.nodes.get(wrapper.dataset.visualNode):undefined;
    // Nested projected repeaters are not authored independently in this screen.
    if(!node?.designOccurrence&&!node?.designCollection)return null;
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
    const wrapper=document.elementFromPoint(event.clientX,event.clientY)?.closest<HTMLElement>('[data-visual-node]')??null;
    if(!wrapper||!boundary.contains(wrapper)||wrapper.hasAttribute('data-template-visual'))return;
    const path=groupPath(wrapper),index=path.findIndex(item=>item.dataset.visualNode===getContext().selection?.id);
    const next=target((path[Math.max(0,index-1)]??wrapper).dataset.visualNode);
    if(path.length>1&&next){event.preventDefault();selectLayer(next.node,next.model.orderedNodes,'replace');}
  },{signal});
  viewport.addEventListener('pointerdown', event => {
    if (!event.isPrimary || (event.button !== 0 && event.button !== 2) || event.altKey || event.target instanceof Element&&event.target.closest('[data-guide-id]')) return;
    const collection=collectionTarget(event.target instanceof Element?event.target:null);
    if(collection&&event.target!==resizeHandle&&event.target instanceof Element&&event.target.closest('[data-design-occurrence]')){
      event.preventDefault();event.stopPropagation();viewport.focus({preventScroll:true});
      selectLayer(collection.node,collection.model.orderedNodes,event.shiftKey||event.ctrlKey||event.metaKey?'toggle':'replace');return;
    }
    const splitter=event.target instanceof Element?event.target.closest<HTMLElement>('[data-splitter]'):null;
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
    let wrapper = event.target instanceof Element ? event.target.closest<HTMLElement>('[data-visual-node]') : null;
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
    wrapper=chain.find(item=>item.dataset.visualNode===active)??chain.at(-1)??wrapper;
    const id = wrapper.dataset.visualNode, selected = target(id);
    if (!selected || gesture) return;
    if(event.button===2){if(!(getContext().selectedIds??[]).includes(selected.node.id))selectLayer(selected.node,selected.model.orderedNodes,'replace');return;}
    const resize=event.target===resizeHandle;
    if(!resize&&(event.shiftKey||event.ctrlKey||event.metaKey)){selectLayer(selected.node,selected.model.orderedNodes,'toggle');return;}
    const ids=getContext().selectedIds??[];
    if (getContext().selection?.id !== id && selectLayer(selected.node, selected.model.orderedNodes,ids.includes(selected.node.id)?'preserve':'replace') === false) return;
    const gridParent=selected.model.nodes.get(selected.node.parentId);
    const cell=selected.model.boxes.get(selected.node.id);
    if(!resize&&gridParent&&cell?.gridRow!==undefined&&cell.gridColumn!==undefined&&(getContext().selectedIds?.length??0)<=1){
      startGrid(event,selected.model,gridParent,{kind:'drop',node:selected.node});return;
    }
    const roots=selectionRoots(selected.model,getContext().selectedIds??[selected.node.id]);
    const edits=roots.map(nodeId=>{const el=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(nodeId)}"]`);return el?begin(nodeId,el,resize):null;});
    if(edits.some(e=>!e))return;
    const edit=edits.find(e=>e?.node.id===id)??edits[0];
    if (!edit) return;
    const others=edits.filter((e):e is Edit=>!!e&&e!==edit);
    gesture = { ...edit, others, pointer: event.pointerId, x: event.clientX, y: event.clientY, scale: getScale(), moved: false, targets:collectTargets([edit,...others]) };
    viewport.setPointerCapture(event.pointerId);
  }, { capture: true, signal });

  function track(event: PointerEvent) {
    if(trackSplit(event)||trackGrid(event))return;
    if(region?.pointer===event.pointerId){const b=regionBounds(event),v=viewport.getBoundingClientRect();if(b){marquee.hidden=false;Object.assign(marquee.style,{left:b.left-v.left+'px',top:b.top-v.top+'px',width:b.right-b.left+'px',height:b.bottom-b.top+'px'});}return;}
    if (gesture?.pointer !== event.pointerId) return;
    if (gesture.scale !== getScale() || gesture.revision !== getContext().revision || gesture.model !== getModel()) {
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
    preview(gesture,deltaX,deltaY,event.shiftKey,snap&&gesture.names.includes('width')?snapTargets(gesture.targets):null);
    for(const edit of gesture.others)preview(edit,deltaX,deltaY);
  }

  viewport.addEventListener('pointermove', track, { signal });
  viewport.addEventListener('pointerup', event => {
    track(event);
    if(splitGesture?.pointer===event.pointerId){finishSplit(true);return;}
    if(gridGesture?.pointer===event.pointerId){finishGrid(true);return;}
    if(region?.pointer===event.pointerId){const current=region,b=regionBounds(event);cancelRegion();if(b&&current.model===getModel()&&current.scale===getScale()){const items=current.model.orderedNodes.filter(node=>{const el=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(node.id)}"]`);if(node.designOccurrence||node.templateVisual||!el||inheritedLock(current.model,node.id)||getComputedStyle(el).visibility==='hidden'||!el.getClientRects().length)return false;const r=el.getBoundingClientRect();return r.left>=b.left&&r.right<=b.right&&r.top>=b.top&&r.bottom<=b.bottom;});selectRegion(items,current.model.orderedNodes,current.add);}return;}
    if (gesture?.pointer === event.pointerId) {const edit=release(gesture);commit(edit,edit.others);}
  }, { signal });
  for (const type of ['pointercancel', 'lostpointercapture'] as const) {
    viewport.addEventListener(type, event => {
      if(splitGesture?.pointer===event.pointerId)finishSplit(false);
      if(gridGesture?.pointer===event.pointerId)finishGrid(false);
      if(region?.pointer===event.pointerId)cancelRegion();
      if (gesture?.pointer === event.pointerId) cancel();
    }, { signal });
  }
  viewport.addEventListener('wheel', event => {
    if (gesture||region||gridGesture||splitGesture) event.preventDefault();
  }, { capture: true, passive: false, signal });
  viewport.addEventListener('keydown', event => {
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
      if (!gesture && !isEditPending()) {const model=getModel(),ids=getContext().selectedIds??[];if(model&&ids.length>1){if(ids.some(id=>inheritedLock(model,id)))return;if(confirm('Удалить выбранные слои и их поддеревья?'))editBatch(selectionRoots(model,ids).map(nodeId=>({action:'delete',nodeId})),model.revision,()=>{});}else deleteSelected();}
      return;
    }
    if (!delta) return;
    event.preventDefault();
    const ids=getContext().selectedIds??[],model=getModel();
    if(model&&ids.length>1){
      if(event.shiftKey)return;
      const edits=selectionRoots(model,ids).map(id=>{const wrapper=boundary.querySelector<HTMLElement>(`[data-visual-node="${CSS.escape(id)}"]`);return wrapper?begin(id,wrapper,false):null;});
      if(edits.some(e=>!e))return;const valid=edits.filter((e):e is Edit=>!!e);const first=valid[0];if(first){valid.forEach(e=>preview(e,...delta));commit(first,valid.slice(1));}return;
    }
    const edit = begin(selectedWrapper.dataset.visualNode, selectedWrapper, event.shiftKey);
    if (!edit) return;
    preview(edit, ...delta);
    commit(edit);
  }, { capture: true, signal });

  return { sync, dispose() { cancel();cancelRegion();finishGrid(false);finishSplit(false); listeners.abort(); resizeHandle.remove();marquee.remove();gridOverlay.remove();componentDropMarker.remove(); } };
}
