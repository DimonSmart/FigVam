import { describe, expect, it } from 'vitest';
import { gridPlacementFits, parseTracks, planGridDrop, planTrackChange, planTrackResize, serializeTracks } from '../src/canvas/grid-edit';
import { planComponentPlacement } from '../src/canvas/component-placement';
import type { CanvasModel, CanvasNode, LayoutBox } from '../src/canvas/canvas-model';

const number=(value:number)=>({type:'number' as const,value});
const text=(value:string)=>({type:'string' as const,value});
const rect=(x:number,y:number,width:number,height:number)=>({x,y,width,height});
function fixture(){
  const parent:CanvasNode={id:'grid',parentId:'screen',kind:'Frame',canContainChildren:true,properties:{layout:{type:'enum',value:'Grid'},gridColumns:text('Fixed:40, Fill:1, Fill:2'),gridRows:text('Fixed:30, Content')}};
  const child:CanvasNode={id:'child',parentId:'grid',kind:'Frame',properties:{gridRow:number(1),gridColumn:number(2),gridColumnSpan:number(2)}};
  const other:CanvasNode={id:'other',parentId:'grid',kind:'Frame',properties:{}};
  const orderedNodes=[parent,child,other];
  const boxes=new Map<string,LayoutBox>([
    ['grid',{bounds:rect(0,0,180,90),gridColumnBounds:[rect(0,0,40,90),rect(40,0,40,90),rect(80,0,80,90)],gridRowBounds:[rect(0,0,160,30),rect(0,30,160,30),rect(0,60,160,30)]}],
    ['child',{bounds:rect(40,0,120,30),gridRow:1,gridColumn:2}],
    ['other',{bounds:rect(0,0,40,30),gridRow:1,gridColumn:1}]
  ]);
  const model:CanvasModel={screen:'screen',revision:4,nodes:new Map(orderedNodes.map(n=>[n.id,n])),orderedNodes,boxes,kinds:new Map(),tokens:new Map()};
  return {model,parent,child,other};
}
describe('Component placement in Grid',()=>{
  it('uses automatic coordinates and unit spans for explicit insertion in empty and partially filled grids',()=>{
    const {model,parent}=fixture();
    const expected={positionMode:{type:'enum',value:'Auto'},gridRow:number(0),gridColumn:number(0),gridRowSpan:number(1),gridColumnSpan:number(1)};
    expect(planComponentPlacement(model,parent.id)?.properties).toEqual(expected);
    const empty={...model,orderedNodes:[parent],nodes:new Map([[parent.id,parent]])};
    expect(planComponentPlacement(empty,parent.id)?.properties).toEqual(expected);
    expect(planComponentPlacement(empty,parent.id)?.position).toBe(0);
    expect(planComponentPlacement(model,parent.id)?.position).toBe(2);
  });
  it('uses one-based declared coordinates for drop and rejects occupied or implicit cells',()=>{
    const {model,parent}=fixture();
    expect(planComponentPlacement(model,parent.id,60,10)).toBeNull();
    expect(planComponentPlacement(model,parent.id,20,45)?.properties).toMatchObject({gridRow:number(2),gridColumn:number(1),gridRowSpan:number(1),gridColumnSpan:number(1)});
    expect(planComponentPlacement(model,parent.id,20,75)).toBeNull();
  });
});
describe('Grid editing',()=>{
  it('inserts before an anchored area or expands a span inside it atomically',()=>{
    const {model,parent}=fixture();
    const before=planTrackChange(model,parent,'column',{kind:'insert',index:1});
    expect(before?.[1]?.properties?.gridColumn).toEqual(number(3));
    const inside=planTrackChange(model,parent,'column',{kind:'insert',index:2});
    expect(inside?.[1]?.properties?.gridColumnSpan).toEqual(number(3));
    expect(planTrackChange(model,parent,'column',{kind:'delete',index:1})).toBeNull();
    expect(planTrackChange(model,parent,'column',{kind:'delete',index:0})?.[1]?.properties?.gridColumn).toEqual(number(1));
  });
  it('materializes implicit rows without changing earlier definitions',()=>{
    const {model,parent}=fixture();
    expect(planTrackChange(model,parent,'row',{kind:'set',index:2,track:{mode:'Fixed',value:25}})?.[0]?.properties?.gridRows)
      .toEqual(text('Fixed:30, Content, Fixed:25'));
  });
  it('resizes Fixed and adjacent Fill tracks without changing their modes',()=>{
    const {model,parent}=fixture();
    expect(planTrackResize(model,parent,'column',0,10)?.[0]?.properties?.gridColumns).toEqual(text('Fixed:50, Fill:1, Fill:2'));
    const resized=planTrackResize(model,parent,'column',1,20)?.[0]?.properties?.gridColumns;
    expect(resized).toEqual(text('Fixed:40, Fill:1.5, Fill:1.5'));
    expect(planTrackResize(model,parent,'column',2,10)).toBeNull();
    expect(planTrackResize(model,parent,'row',1,10)).toBeNull();
  });
  it('uses the authoritative shared weight allocation even in a Content grid',()=>{
    const {model,parent}=fixture();
    parent.properties.widthMode={type:'enum',value:'Content'};
    const geometry=model.boxes.get(parent.id)!;
    geometry.gridColumnFillResize=[0,60,0];
    const resized=planTrackResize(model,parent,'column',1,10)?.[0]?.properties?.gridColumns;
    expect(resized).toEqual(text('Fixed:40, Fill:1.5, Fill:1.5'));
    geometry.gridColumnFillResize=[0,0,0];
    expect(planTrackResize(model,parent,'column',1,10)).toBeNull();
  });
  it('rejects overlaps with explicit cells and allows automatic reflow',()=>{
    const {model,child,other}=fixture();
    expect(planGridDrop(model,other,1,2)).toBeNull();
    expect(gridPlacementFits(model,child,{gridColumnSpan:number(3)})).toBe(false);
    expect(planGridDrop(model,child,1,1)?.at(-1)?.properties).toEqual({gridRow:number(1),gridColumn:number(1)});
    const implicit=planGridDrop(model,child,3,1);
    expect(implicit?.[0]?.properties?.gridRows).toEqual(text('Fixed:30, Content, Content'));
    expect(implicit?.[1]?.properties).toEqual({gridRow:number(3),gridColumn:number(1)});
  });
  it('round-trips legal small weights without changing unrelated tracks',()=>{
    expect(serializeTracks(parseTracks('Fixed : 40, Fill:0.00000000001, Content'))).toBe('Fixed:40, Fill:0.00000000001, Content');
  });
});
