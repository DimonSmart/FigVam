import { describe, expect, it } from 'vitest';
import { offsetsForBounds, planConstraintChange, translateOffsets, toggleAnchorEdge } from '../src/canvas/parent-constraints';
import type { CanvasModel, CanvasNode, LayoutBox } from '../src/canvas/canvas-model';

const number=(value:number)=>({type:'number' as const,value});
const option=(value:string)=>({type:'enum' as const,value});
function fixture(){
  const parent:CanvasNode={id:'parent',parentId:'screen',kind:'Frame',properties:{layout:option('Horizontal'),paddingLeft:number(10),paddingRight:number(20),paddingTop:number(5),paddingBottom:number(15)}};
  const node:CanvasNode={id:'child',parentId:'parent',kind:'Button',properties:{widthMode:option('Fixed'),heightMode:option('Fixed')}};
  const boxes=new Map<string,LayoutBox>([['parent',{bounds:{x:20,y:30,width:200,height:100}}],['child',{bounds:{x:50,y:45,width:40,height:20}}]]);
  const model:CanvasModel={screen:'screen',revision:1,nodes:new Map([[parent.id,parent],[node.id,node]]),orderedNodes:[parent,node],boxes,kinds:new Map(),tokens:new Map()};
  return {model,node};
}
describe('parent constraints',()=>{
  it('toggles either edge independently for all four anchor modes',()=>{
    expect(toggleAnchorEdge('Start','Start')).toBe('Center');
    expect(toggleAnchorEdge('Start','End')).toBe('Stretch');
    expect(toggleAnchorEdge('End','Start')).toBe('Stretch');
    expect(toggleAnchorEdge('End','End')).toBe('Center');
    expect(toggleAnchorEdge('Center','Start')).toBe('Start');
    expect(toggleAnchorEdge('Center','End')).toBe('End');
    expect(toggleAnchorEdge('Stretch','Start')).toBe('End');
    expect(toggleAnchorEdge('Stretch','End')).toBe('Start');
  });
  it('converts from automatic placement using current padded geometry',()=>{
    const {model,node}=fixture();
    expect(planConstraintChange(model,node,'positionMode','Absolute')).toEqual({positionMode:option('Absolute'),x:number(20),y:number(10)});
  });
  it('converts anchors without moving the child',()=>{
    const {model,node}=fixture();node.properties.positionMode=option('Absolute');
    expect(planConstraintChange(model,node,'horizontalConstraint','End')).toEqual({horizontalConstraint:option('End'),x:number(110)});
    expect(planConstraintChange(model,node,'verticalConstraint','Center')).toEqual({verticalConstraint:option('Center'),y:number(-20)});
    expect(planConstraintChange(model,node,'horizontalConstraint','Stretch')).toEqual({horizontalConstraint:option('Stretch'),x:number(20),rightOffset:number(110)});
  });
  it('supports every horizontal and vertical anchor mode',()=>{
    const {model,node}=fixture();node.properties.positionMode=option('Absolute');
    for(const mode of ['Start','Center','End','Stretch'] as const){
      expect(planConstraintChange(model,node,'horizontalConstraint',mode)?.horizontalConstraint).toEqual(option(mode));
      expect(planConstraintChange(model,node,'verticalConstraint',mode)?.verticalConstraint).toEqual(option(mode));
    }
  });
  it('converts resized leading edges to anchor offsets without changing the opposite edge',()=>{
    const {model,node}=fixture();
    const bounds={x:60,y:50,width:30,height:15};
    expect(offsetsForBounds(model,node,bounds,true,'Start')).toEqual({x:number(30)});
    expect(offsetsForBounds(model,node,bounds,true,'End')).toEqual({x:number(110)});
    expect(offsetsForBounds(model,node,bounds,true,'Center')).toEqual({x:number(-40)});
    expect(offsetsForBounds(model,node,bounds,true,'Stretch')).toEqual({x:number(30),rightOffset:number(110)});
    expect(offsetsForBounds(model,node,bounds,false,'Stretch')).toEqual({y:number(15),bottomOffset:number(50)});
  });
  it('moves an end anchor and both stretch margins without changing constraints',()=>{
    const {model,node}=fixture();Object.assign(node.properties,{positionMode:option('Absolute'),horizontalConstraint:option('Stretch'),verticalConstraint:option('End')});
    expect(translateOffsets(model,node,5,7)).toEqual({x:number(25),rightOffset:number(105),y:number(43)});
  });
});
