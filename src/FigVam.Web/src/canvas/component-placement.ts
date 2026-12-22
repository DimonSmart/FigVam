import { isComponentVisual, type Bounds, type CanvasModel, type CanvasNode, type NodeProperties } from './canvas-model';
import { gridTracks, gridValue } from './grid-edit';
import { inheritedLock } from './visual-geometry';
export interface ComponentPlacement { parentId:string; position:number; properties:NodeProperties; bounds:Bounds }
const num=(value:number)=>({type:'number' as const,value});
const auto={type:'enum' as const,value:'Auto'};
const contains=(bounds:Bounds,x:number,y:number)=>x>=bounds.x&&y>=bounds.y&&x<=bounds.x+bounds.width&&y<=bounds.y+bounds.height;
const children=(model:CanvasModel,parentId:string)=>model.orderedNodes.filter(n=>n.parentId===parentId&&!n.templateVisual&&!n.tabHeaderPanel&&!isComponentVisual(n));
const canContain=(model:CanvasModel,node:CanvasNode)=>!node.templateVisual&&!node.tabHeaderPanel&&!node.designComponentOwnerId&&!node.designOccurrence&&!node.designCollection&&!node.repeater&&
  (node.canContainChildren??model.kinds.get(node.kind)?.canContainChildren)===true&&!inheritedLock(model,node.id);
export function planComponentPlacement(model:CanvasModel,parentId:string,x?:number,y?:number):ComponentPlacement|null {
  const parent=model.nodes.get(parentId),bounds=model.boxes.get(parentId)?.bounds;
  if(!bounds||parentId!==model.screen&&(!parent||!canContain(model,parent)))return null;
  const items=children(model,parentId);
  let position=items.length;
  const layout=parent?gridValue(model,parent,'layout'):'Absolute';
  if(layout==='Split'||parent?.kind==='TabControl')return null;
  if(layout==='Grid'){
    if(x===undefined||y===undefined)return {parentId,position,properties:{positionMode:auto,gridRow:num(0),gridColumn:num(0),gridRowSpan:num(1),gridColumnSpan:num(1)},bounds};
    const box=model.boxes.get(parentId);
    const row=box?.gridRowBounds?.findIndex(b=>y>=b.y&&y<=b.y+b.height)??-1;
    const column=box?.gridColumnBounds?.findIndex(b=>x>=b.x&&x<=b.x+b.width)??-1;
    // Explicit addresses must refer to declared tracks. Auto insertion may create implicit rows.
    if(row<0||column<0||!parent||row>=gridTracks(model,parent,'row').length||column>=gridTracks(model,parent,'column').length)return null;
    const r=box?.gridRowBounds?.[row],col=box?.gridColumnBounds?.[column];
    if(!r||!col)return null;
    for(const node of items){
      const childBox=model.boxes.get(node.id);
      if(childBox?.gridRow===undefined||childBox.gridColumn===undefined)continue;
      const rs=Number(gridValue(model,node,'gridRowSpan')??1),cs=Number(gridValue(model,node,'gridColumnSpan')??1);
      if(row+1>=childBox.gridRow&&row+1<childBox.gridRow+rs&&column+1>=childBox.gridColumn&&column+1<childBox.gridColumn+cs)return null;
    }
    return {parentId,position,properties:{positionMode:auto,gridRow:num(row+1),gridColumn:num(column+1),gridRowSpan:num(1),gridColumnSpan:num(1)},
      bounds:{x:col.x,y:r.y,width:col.width,height:r.height}};
  }
  if(layout==='Horizontal'||layout==='Vertical'||layout==='Wrap'){
    if(x!==undefined&&y!==undefined){
      const horizontal=layout==='Horizontal';
      const wrap=layout==='Wrap'||gridValue(model,parent!,'layoutWrap')===true;
      const index=items.findIndex(node=>{
        const b=model.boxes.get(node.id)?.bounds;if(!b)return false;
        if(wrap&&horizontal)return y<b.y||(y<=b.y+b.height&&x<b.x+b.width/2);
        if(wrap&&layout==='Vertical')return x<b.x||(x<=b.x+b.width&&y<b.y+b.height/2);
        return horizontal?x<b.x+b.width/2:y<b.y+b.height/2;
      });
      if(index>=0)position=index;
    }
    const before=items[position]&&model.boxes.get(items[position]!.id)?.bounds;
    const marker=before?(layout==='Vertical'?{x:before.x,y:before.y,width:before.width,height:2}:{x:before.x,y:before.y,width:2,height:before.height}):bounds;
    return {parentId,position,properties:{positionMode:auto},bounds:marker};
  }
  const px=x===undefined?0:Math.max(0,x-bounds.x),py=y===undefined?0:Math.max(0,y-bounds.y);
  return {parentId,position,properties:{x:num(px),y:num(py),positionMode:{type:'enum',value:'Absolute'}},
    bounds:x===undefined||y===undefined?bounds:{x,y,width:8,height:8}};
}
export function planComponentDrop(model:CanvasModel,x:number,y:number):ComponentPlacement|null{
  const screen=model.boxes.get(model.screen)?.bounds;
  if(!screen||!contains(screen,x,y))return null;
  const hit=[...model.orderedNodes].reverse().find(node=>{
    const b=model.boxes.get(node.id);
    return b&&!node.templateVisual&&!node.tabHeaderPanel&&!isComponentVisual(node)&&contains(b.bounds,x,y)&&(!b.clip||contains(b.clip,x,y));
  });
  if(hit?.designOccurrence||hit?.designCollection||hit?.repeater)return null;
  for(let node=hit;node;node=model.nodes.get(node.parentId)){
    if(inheritedLock(model,node.id))return null;
    if(canContain(model,node))return planComponentPlacement(model,node.id,x,y);
  }
  return planComponentPlacement(model,model.screen,x,y);
}
