import type { Bounds, CanvasModel, CanvasNode, NodeProperties } from './canvas-model';
import { resolvePropertyToken } from '../core/tokens/token-resolution';
import { gridValue } from './grid-edit';

export type Anchor = 'Start'|'End'|'Center'|'Stretch';
export type ConstraintField = 'positionMode'|'horizontalConstraint'|'verticalConstraint';

export function toggleAnchorEdge(mode:Anchor,edge:'Start'|'End'):Anchor {
  const start=(mode==='Start'||mode==='Stretch')!==(edge==='Start');
  const end=(mode==='End'||mode==='Stretch')!==(edge==='End');
  return start&&end?'Stretch':start?'Start':end?'End':'Center';
}
export const constraintFields:readonly ConstraintField[]=['positionMode','horizontalConstraint','verticalConstraint'];
const number=(value:number)=>({type:'number' as const,value});
const option=(value:string)=>({type:'enum' as const,value});

export function anchor(model:CanvasModel,node:CanvasNode,horizontal:boolean):Anchor {
  const value=gridValue(model,node,horizontal?'horizontalConstraint':'verticalConstraint');
  return value==='End'||value==='Center'||value==='Stretch'?value:'Start';
}
export function automaticParent(model:CanvasModel,node:CanvasNode):boolean {
  const parent=model.nodes.get(node.parentId);
  return !!parent&&parent.kind!=='Group'&&['Horizontal','Vertical','Grid','Split'].includes(String(gridValue(model,parent,'layout')));
}
export function positioned(model:CanvasModel,node:CanvasNode):boolean {
  return !automaticParent(model,node)||gridValue(model,node,'positionMode')==='Absolute';
}

function padding(model:CanvasModel,node:CanvasNode|undefined,name:string):number {
  if(!node||node.kind==='Group')return 0;
  const def=model.kinds.get(node.kind)?.properties[name];
  const value=node.properties[name]??def?.defaultValue;
  const resolved=value?.type==='token'&&def?resolvePropertyToken(value,model.tokens,model.theme??'Light',def).value:value;
  return resolved&&'value' in resolved&&typeof resolved.value==='number'?resolved.value:0;
}

export function offsetsForBounds(model:CanvasModel,node:CanvasNode,bounds:Bounds,horizontal:boolean,mode:Anchor):NodeProperties|null {
  const parent=model.nodes.get(node.parentId),box=model.boxes.get(node.parentId);
  if(!box)return null;
  const coordinate=horizontal?'x':'y',size=horizontal?'width':'height';
  const startPadding=padding(model,parent,horizontal?'paddingLeft':'paddingTop');
  const endPadding=padding(model,parent,horizontal?'paddingRight':'paddingBottom');
  const origin=box.bounds[coordinate]+(horizontal?box.originX??0:box.originY??0)+startPadding;
  const available=Math.max(0,box.bounds[size]-startPadding-endPadding);
  const leading=bounds[coordinate]-origin;
  const trailing=available-leading-bounds[size];
  const ownBox=model.boxes.get(node.id);
  const groupOrigin=node.kind==='Group'?(horizontal?ownBox?.originX??0:ownBox?.originY??0):0;
  const offset=mode==='Start'?leading+groupOrigin:mode==='End'?trailing:mode==='Center'?leading+bounds[size]/2-available/2:leading;
  return {[coordinate]:number(offset),...(mode==='Stretch'?{[horizontal?'rightOffset':'bottomOffset']:number(trailing)}:{})};
}

export function planConstraintChange(model:CanvasModel,node:CanvasNode,field:ConstraintField,value:string):NodeProperties|null {
  const bounds=model.boxes.get(node.id)?.bounds;
  const parent=model.nodes.get(node.parentId);
  if(gridValue(model,node,field)===value)return null;
  if(parent&&gridValue(model,parent,'layout')==='Split')return null;
  if(field==='positionMode'&&value==='Auto')return {positionMode:option('Auto')};
  if(field==='positionMode'&&value!=='Absolute')return null;
  if(field!=='positionMode'&&!positioned(model,node))return null;
  if(field!=='positionMode'&&!['Start','End','Center','Stretch'].includes(value))return null;
  if(field!=='positionMode'&&(node.kind==='Group'&&value==='Stretch'||parent?.kind==='Group'&&value!=='Start'))return null;
  // With diagnostics there is no reliable geometry to preserve. Permit resetting the
  // offending constraint to its default so the inspector can repair the document.
  if(!bounds)return value==='Start'?{[field]:option(value)}:null;
  const result:NodeProperties={[field]:option(value)};
  for(const horizontal of [true,false]){
    const name=horizontal?'horizontalConstraint':'verticalConstraint',size=horizontal?'width':'height';
    if(field!=='positionMode'&&field!==name)continue;
    const old=anchor(model,node,horizontal),next=field==='positionMode'?old:value as Anchor;
    const offsets=offsetsForBounds(model,node,bounds,horizontal,next);
    if(!offsets)return null;
    Object.assign(result,offsets);
    // Flow Fill has a different allocation when absolute; an axis leaving Stretch
    // needs its actual size instead of the dormant saved size.
    const mode=gridValue(model,node,size+'Mode');
    if(node.kind!=='Group'&&next!=='Stretch'&&
      (field==='positionMode'&&mode!=='Fixed'||field!=='positionMode'&&old==='Stretch')){
      result[size+'Mode']=option('Fixed');result[size]=number(bounds[size]);
    }
  }
  return result;
}

export function translateOffsets(model:CanvasModel,node:CanvasNode,dx:number,dy:number):NodeProperties|null {
  const box=model.boxes.get(node.id);
  if(!box)return null;
  const bounds={...box.bounds,x:box.bounds.x+dx,y:box.bounds.y+dy};
  const result:NodeProperties={};
  for(const [horizontal,delta] of [[true,dx],[false,dy]] as const){
    if(delta===0)continue;
    const mode=anchor(model,node,horizontal),coordinate=horizontal?'x':'y';
    if(mode==='Start'){
      // Existing free/Group coordinates are relative to the logical origin.
      const current=gridValue(model,node,coordinate);
      if(typeof current!=='number')return null;
      result[coordinate]=number(Math.round((current+delta)*1e6)/1e6);
    }else{
      const props=offsetsForBounds(model,node,bounds,horizontal,mode);
      if(!props)return null;
      Object.assign(result,props);
    }
  }
  return result;
}
