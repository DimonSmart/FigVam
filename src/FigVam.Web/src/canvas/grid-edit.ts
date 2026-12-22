import { authoredParent, isComponentVisual, type CanvasModel, type CanvasNode, type NodeProperties } from './canvas-model';
import { inheritedLock } from './visual-geometry';
import type { NodeEdit } from '../features/editor/node-command';

export type GridAxis = 'row' | 'column';
export type GridTrack = {mode:'Fixed'|'Content'|'Fill';value:number};
export type TrackChange = {kind:'insert'|'delete';index:number}|{kind:'set';index:number;track:GridTrack};
export function parseTracks(raw:unknown):GridTrack[]{
  if(typeof raw!=='string')return [];
  return raw.split(',').map(part=>{
    const [mode,value]=part.trim().split(':').map(p=>p.trim());
    if(mode==='Content')return {mode,value:0};
    if(mode==='Fixed'||mode==='Fill')return {mode,value:Number(value)};
    throw new Error('Invalid grid track');
  });
}
function decimal(value:number):string{
  const raw=String(value),[mantissa,exponent]=raw.split('e');
  if(exponent===undefined||mantissa===undefined)return raw;
  const [whole='',fraction='']=mantissa.split('.');
  const digits=whole+fraction,point=whole.length+Number(exponent);
  return point<=0?'0.'+'0'.repeat(-point)+digits:point>=digits.length?digits+'0'.repeat(point-digits.length):digits.slice(0,point)+'.'+digits.slice(point);
}
export function serializeTracks(tracks:readonly GridTrack[]):string{
  return tracks.map(t=>t.mode==='Content'?'Content':t.mode+':'+decimal(t.value)).join(', ');
}
export function gridValue(model:CanvasModel,node:CanvasNode,name:string):unknown{
  const v=node.properties[name]??model.kinds.get(node.kind)?.properties[name]?.defaultValue;
  return v&&'value' in v?v.value:undefined;
}
const names=(axis:GridAxis)=>axis==='row'?['gridRows','gridRow','gridRowSpan'] as const:['gridColumns','gridColumn','gridColumnSpan'] as const;
const num=(model:CanvasModel,node:CanvasNode,name:string,fallback:number)=>Number(gridValue(model,node,name)??fallback);
const number=(value:number)=>({type:'number' as const,value});
const set=(node:CanvasNode,properties:NodeProperties):NodeEdit=>({action:'set',nodeId:node.id,expectedParentId:authoredParent(node),properties});
function children(model:CanvasModel,parent:CanvasNode){return model.orderedNodes.filter(n=>n.parentId===parent.id&&!isComponentVisual(n)).map(n=>model.nodes.get(n.id)??n);}
function validTrack(t:GridTrack){return t.mode==='Content'||Number.isFinite(t.value)&&t.value<=1000000&&(t.mode==='Fill'?t.value>0:t.value>=0);}
export function gridTracks(model:CanvasModel,parent:CanvasNode,axis:GridAxis):GridTrack[]{
  return parseTracks(gridValue(model,parent,names(axis)[0]));
}
// Only constrained placement can fail: column-only and automatic children can
// always obtain additional implicit rows. Geometry remains server-authored.
function constrainedPlacementFits(model:CanvasModel,parent:CanvasNode,rows:number,columns:number,ops:readonly NodeEdit[]):boolean{
  const edits=new Map(ops.map(op=>[op.nodeId,op.properties]));
  const read=(child:CanvasNode,name:string,fallback:number)=>{
    const edited=edits.get(child.id)?.[name];
    return edited?.type==='number'?edited.value:num(model,child,name,fallback);
  };
  const geometry=model.boxes.get(parent.id);
  const items=children(model,parent).filter(child=>gridValue(model,child,'positionMode')!=='Absolute'&&(!geometry?.gridRowBounds||model.boxes.get(child.id)?.gridRow!==undefined))
    .map(child=>({row:read(child,'gridRow',0),column:read(child,'gridColumn',0),rs:read(child,'gridRowSpan',1),cs:read(child,'gridColumnSpan',1)}));
  if(items.some(i=>i.row>rows||i.column>columns||i.cs>columns||i.column>0&&i.column+i.cs-1>columns||i.rs<1||i.rs>128||i.cs<1||i.cs>128))return false;
  const occupied=new Set<number>();
  const free=(i:typeof items[number],column:number)=>{
    for(let r=i.row;r<i.row+i.rs;r++)for(let c=column;c<column+i.cs;c++)if(occupied.has(r*128+c-1))return false;
    return true;
  };
  const reserve=(i:typeof items[number],column:number)=>{
    for(let r=i.row;r<i.row+i.rs;r++)for(let c=column;c<column+i.cs;c++)occupied.add(r*128+c-1);
  };
  for(const i of items.filter(i=>i.row>0&&i.column>0)){
    if(!free(i,i.column))return false;
    reserve(i,i.column);
  }
  for(const i of items.filter(i=>i.row>0&&i.column===0)){
    let c=1;
    while(c+i.cs-1<=columns&&!free(i,c))c++;
    if(c+i.cs-1>columns)return false;
    reserve(i,c);
  }
  return true;
}
export function planTrackChange(model:CanvasModel,parent:CanvasNode,axis:GridAxis,change:TrackChange):NodeEdit[]|null{
  if(parent.designComponentOwnerId)return null;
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
    if(gridValue(model,child,'positionMode')==='Absolute'||geometry?.gridRowBounds&&model.boxes.get(child.id)?.gridRow===undefined)continue;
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
  const value=serializeTracks(tracks);
  if(value.length>4096||ops.length>=128)return null;
  const rows=axis==='row'?tracks.length:gridTracks(model,parent,'row').length;
  const columns=axis==='column'?tracks.length:gridTracks(model,parent,'column').length;
  if(!constrainedPlacementFits(model,parent,rows,columns,ops))return null;
  return [set(parent,{[property]:{type:'string',value}}),...ops];
}
export function planTrackResize(model:CanvasModel,parent:CanvasNode,axis:GridAxis,index:number,delta:number):NodeEdit[]|null{
  if(parent.designComponentOwnerId)return null;
  if(inheritedLock(model,parent.id)||!Number.isFinite(delta))return null;
  const tracks=gridTracks(model,parent,axis),original=serializeTracks(tracks),a=tracks[index],b=tracks[index+1];
  if(!a)return null;
  if(a.mode==='Fixed')a.value=Math.max(0,Math.min(1000000,a.value+delta));
  else if(a.mode==='Fill'&&b?.mode==='Fill'){
    const box=model.boxes.get(parent.id),bounds=axis==='row'?box?.gridRowBounds:box?.gridColumnBounds;
    const first=bounds?.[index],second=bounds?.[index+1];
    if(!first||!second)return null;
    const size=axis==='row'?first.height:first.width,other=axis==='row'?second.height:second.width;
    const shared=(axis==='row'?box?.gridRowFillResize:box?.gridColumnFillResize)?.[index];
    const total=shared??(gridValue(model,parent,axis==='row'?'heightMode':'widthMode')==='Content'?0:size+other),weight=a.value+b.value;
    if(total<=0||weight<=0)return null;
    const epsilon=Math.max(Number.MIN_VALUE,weight*Number.EPSILON);
    const min=Math.max(epsilon,weight-1000000),max=Math.min(1000000,weight-epsilon);
    if(min>=max)return null;
    a.value=Math.min(max,Math.max(min,a.value+delta/total*weight));
    b.value=weight-a.value;
  }else return null;
  if(!tracks.every(validTrack))return null;
  const value=serializeTracks(tracks);
  return value.length>4096?null:value===original?[]:[set(parent,{[names(axis)[0]]:{type:'string',value}})];
}
export function gridPlacementFits(model:CanvasModel,node:CanvasNode,properties:NodeProperties):boolean{
  const parent=model.nodes.get(node.parentId);
  if(!parent||gridValue(model,parent,'layout')!=='Grid'||gridValue(model,node,'positionMode')==='Absolute')return true;
  return constrainedPlacementFits(model,parent,gridTracks(model,parent,'row').length,gridTracks(model,parent,'column').length,[set(node,properties)]);
}
export function planGridDrop(model:CanvasModel,node:CanvasNode,row:number,column:number):NodeEdit[]|null{
  const parent=model.nodes.get(node.parentId);
  if(!parent||inheritedLock(model,node.id))return null;
  const box=model.boxes.get(parent.id);
  const columnSpan=num(model,node,'gridColumnSpan',1);
  const columns=box?.gridColumnBounds,rows=box?.gridRowBounds;
  if(!columns||!rows||row<1||column<1||row>rows.length||column+columnSpan-1>columns.length||row>128)return null;
  const ops:NodeEdit[]=[];
  const declared=gridTracks(model,parent,'row');
  if(row>declared.length){
    if(inheritedLock(model,parent.id))return null;
    while(declared.length<row)declared.push({mode:'Content',value:0});
    ops.push(set(parent,{gridRows:{type:'string',value:serializeTracks(declared)}}));
  }
  if(!ops.length&&num(model,node,'gridRow',0)===row&&num(model,node,'gridColumn',0)===column)return [];
  ops.push(set(node,{gridRow:number(row),gridColumn:number(column)}));
  return constrainedPlacementFits(model,parent,declared.length,columns.length,ops)?ops:null;
}
