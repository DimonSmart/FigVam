import type { CanvasModel, CanvasNode, NodeProperties } from './canvas-model';
import { inheritedLock } from './visual-geometry';
import type { NodeEdit } from '../features/editor/node-command';

export type GridAxis = 'row' | 'column';
export type GridTrack = {mode:'Fixed'|'Content'|'Fill';value:number};
export type TrackChange = {kind:'insert'|'delete';index:number}|{kind:'set';index:number;track:GridTrack};
export function parseTracks(raw:unknown):GridTrack[]{
  if(typeof raw!=='string')return [];
  return raw.split(',').map(part=>{
    const [mode,value]=part.trim().split(':');
    if(mode==='Content')return {mode,value:0};
    if(mode==='Fixed'||mode==='Fill')return {mode,value:Number(value)};
    throw new Error('Invalid grid track');
  });
}
export function serializeTracks(tracks:readonly GridTrack[]):string{
  return tracks.map(t=>t.mode==='Content'?'Content':t.mode+':'+t.value.toFixed(8).replace(/\.?0+$/,'')).join(', ');
}
export function gridValue(model:CanvasModel,node:CanvasNode,name:string):unknown{
  const v=node.properties[name]??model.kinds.get(node.kind)?.properties[name]?.defaultValue;
  return v&&'value' in v?v.value:undefined;
}
const names=(axis:GridAxis)=>axis==='row'?['gridRows','gridRow','gridRowSpan'] as const:['gridColumns','gridColumn','gridColumnSpan'] as const;
const num=(model:CanvasModel,node:CanvasNode,name:string,fallback:number)=>Number(gridValue(model,node,name)??fallback);
const number=(value:number)=>({type:'number' as const,value});
const set=(node:CanvasNode,properties:NodeProperties):NodeEdit=>({action:'set',nodeId:node.id,expectedParentId:node.parentId,properties});
function children(model:CanvasModel,parent:CanvasNode){return model.orderedNodes.filter(n=>n.parentId===parent.id);}
function validTrack(t:GridTrack){return t.mode==='Content'||Number.isFinite(t.value)&&t.value<=1000000&&(t.mode==='Fill'?t.value>=0.00000001:t.value>=0);}
export function gridTracks(model:CanvasModel,parent:CanvasNode,axis:GridAxis):GridTrack[]{
  return parseTracks(gridValue(model,parent,names(axis)[0]));
}
export function planTrackChange(model:CanvasModel,parent:CanvasNode,axis:GridAxis,change:TrackChange):NodeEdit[]|null{
  if(inheritedLock(model,parent.id))return null;
  const [property,coordinate,span]=names(axis);
  const tracks=gridTracks(model,parent,axis);
  const index=change.index;
  if(!Number.isInteger(index)||index<0||index>=128||!tracks.length)return null;
  const geometry=model.boxes.get(parent.id);
  const visibleCount=(axis==='row'?geometry?.gridRowBounds:geometry?.gridColumnBounds)?.length??tracks.length;
  if(change.kind==='insert'?index>visibleCount:index>=visibleCount)return null;
  if(axis==='column'&&index>tracks.length)return null;
  const originalCount=tracks.length;
  const ops:NodeEdit[]=[];
  if(change.kind==='set'){
    if(!validTrack(change.track))return null;
    while(tracks.length<=index)tracks.push({mode:'Content',value:0});
    tracks[index]=change.track;
  }else if(change.kind==='insert'){
    while(tracks.length<index)tracks.push({mode:'Content',value:0});
    if(tracks.length>=128)return null;
    tracks.splice(index,0,{mode:'Content',value:0});
  }else{
    if(index>=originalCount||tracks.length===1)return null;
    tracks.splice(index,1);
  }
  for(const child of children(model,parent)){
    const start=num(model,child,coordinate,0),size=num(model,child,span,1);
    const properties:NodeProperties={};
    if(change.kind==='delete'){
      if(start>0&&index>=start-1&&index<start-1+size)return null;
      if(start>index+1)properties[coordinate]=number(start-1);
      if(axis==='column'&&size>tracks.length)return null;
    }else if(change.kind==='insert'&&start>0){
      if(index<start)properties[coordinate]=number(start+1);
      else if(index<start-1+size){
        if(size>=128)return null;
        properties[span]=number(size+1);
      }
    }
    if(Object.keys(properties).length){if(inheritedLock(model,child.id))return null;ops.push(set(child,properties));}
  }
  return [set(parent,{[property]:{type:'string',value:serializeTracks(tracks)}}),...ops];
}
export function planTrackResize(model:CanvasModel,parent:CanvasNode,axis:GridAxis,index:number,delta:number):NodeEdit[]|null{
  if(inheritedLock(model,parent.id)||!Number.isFinite(delta))return null;
  const tracks=gridTracks(model,parent,axis),a=tracks[index],b=tracks[index+1];
  if(!a)return null;
  if(a.mode==='Fixed')a.value=Math.max(0,Math.min(1000000,a.value+delta));
  else if(a.mode==='Fill'&&b?.mode==='Fill'){
    const box=model.boxes.get(parent.id),bounds=axis==='row'?box?.gridRowBounds:box?.gridColumnBounds;
    const first=bounds?.[index],second=bounds?.[index+1];
    if(!first||!second)return null;
    const size=axis==='row'?first.height:first.width,other=axis==='row'?second.height:second.width;
    const total=size+other,weight=a.value+b.value;
    if(total<=0||weight<=0.00000002)return null;
    const min=Math.max(0.00000001,weight-1000000),max=Math.min(1000000,weight-0.00000001);
    a.value=Math.min(max,Math.max(min,(size+delta)/total*weight));
    b.value=weight-a.value;
  }else return null;
  if(!tracks.every(validTrack))return null;
  return [set(parent,{[names(axis)[0]]:{type:'string',value:serializeTracks(tracks)}})];
}
export function planGridDrop(model:CanvasModel,node:CanvasNode,row:number,column:number):NodeEdit[]|null{
  const parent=model.nodes.get(node.parentId);
  if(!parent||inheritedLock(model,node.id))return null;
  const box=model.boxes.get(parent.id);
  const rowSpan=num(model,node,'gridRowSpan',1),columnSpan=num(model,node,'gridColumnSpan',1);
  const columns=box?.gridColumnBounds,rows=box?.gridRowBounds;
  if(!columns||!rows||row<1||column<1||row>rows.length||column+columnSpan-1>columns.length||row>128)return null;
  for(const other of children(model,parent)){
    if(other.id===node.id)continue;
    const b=model.boxes.get(other.id);
    // An actual occupied rectangle (including automatically placed children) is not a drop target.
    if(b?.gridRow===undefined||b.gridColumn===undefined)continue;
    if(row<b.gridRow+num(model,other,'gridRowSpan',1)&&b.gridRow<row+rowSpan&&
      column<b.gridColumn+num(model,other,'gridColumnSpan',1)&&b.gridColumn<column+columnSpan)return null;
  }
  const ops:NodeEdit[]=[];
  const declared=gridTracks(model,parent,'row');
  if(row>declared.length){
    if(inheritedLock(model,parent.id))return null;
    while(declared.length<row)declared.push({mode:'Content',value:0});
    ops.push(set(parent,{gridRows:{type:'string',value:serializeTracks(declared)}}));
  }
  return [...ops,set(node,{gridRow:number(row),gridColumn:number(column)})];
}
