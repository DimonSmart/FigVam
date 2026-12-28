import {describe,expect,it} from 'vitest';
import {alignment,grouping,ungrouping,copyAppearance,pasteAppearance,pasteVariantAppearance,commonPropertyEligible,commonPropertyEdit} from '../src/features/editor/visual-tools';
import {selectionRoots,inheritedLock} from '../src/canvas/visual-geometry';
import type {CanvasModel,CanvasNode,CanvasKind,LayoutBox,NodeProperties} from '../src/canvas/canvas-model';

const number=(value:number)=>({type:'number' as const,value});
const bool=(value:boolean)=>({type:'boolean' as const,value});
const option=(value:string)=>({type:'enum' as const,value});
const make=(id:string,x:number,y:number,w:number,h:number,parentId='screen',properties:NodeProperties={},kind='Frame'):CanvasNode=>({id,parentId,kind,properties:{x:number(x),y:number(y),width:number(w),height:number(h),...properties}});
function model(nodes:CanvasNode[]):CanvasModel {
  const kinds=new Map<string,CanvasKind>([['Frame',{semanticRole:'Container',canContainChildren:true,previewEvents:[],properties:{
    width:{type:'number',minimum:1,maximum:1000},height:{type:'number',minimum:1,maximum:1000},x:{type:'number'},y:{type:'number'},
    layout:{type:'enum',defaultValue:option('Free')},rotation:{type:'number',defaultValue:number(0)},opacity:{type:'number',defaultValue:number(1)},
    backgroundColor:{type:'color',tokenType:'Color'},borderStyle:{type:'style'},text:{type:'string'},strokeWidth:{type:'number',maximum:100},
    layerBlur:{type:'number',defaultValue:number(0)},backgroundBlur:{type:'number',defaultValue:number(0)},
    blendMode:{type:'enum',defaultValue:option('Normal')},innerShadow:{type:'shadow',tokenType:'Shadow'}
  }}],['Icon',{semanticRole:'Icon',canContainChildren:false,previewEvents:[],properties:{strokeWidth:{type:'number',maximum:8}}}]]);
  const boxes=new Map<string,LayoutBox>([['screen',{bounds:{x:0,y:0,width:400,height:300}}]]);
  const value=(node:CanvasNode,key:string)=>{const p=node.properties[key];return p?.type==='number'?p.value:0;};
  for(const node of nodes)boxes.set(node.id,{bounds:{x:value(node,'x'),y:value(node,'y'),width:value(node,'width'),height:value(node,'height')}});
  return {screen:'screen',revision:5,nodes:new Map(nodes.map(n=>[n.id,n])),orderedNodes:nodes,kinds,boxes,tokens:new Map()};
}
describe('visual edit planning',()=>{
  it('moves only selection roots and detects a locked ancestor',()=>{
    const m=model([make('a',0,0,50,50,'screen',{editorLocked:bool(true)}),make('b',10,10,20,20,'a')]);
    expect(selectionRoots(m,['a','b','a'])).toEqual(['a']);expect(inheritedLock(m,'b')).toBe(true);
  });
  it('uses actual widths for equal gaps without moving extremes',()=>{
    const m=model([make('a',0,0,20,10),make('b',40,0,40,10),make('c',140,0,30,10)]);
    expect(alignment(m,['a','b','c'],'distributeX')).toEqual([{action:'set',nodeId:'b',expectedParentId:'screen',properties:{x:number(60)}}]);
  });
  it('aligns one element with its parent and includes rotated corners',()=>{
    const m=model([make('a',10,20,40,20,'screen',{rotation:number(90)})]);
    expect(alignment(m,['a'],'left')[0]?.properties?.x).toEqual(number(20));
    expect(alignment(m,['a'],'centerY')[0]?.properties?.y).toEqual(number(130));
  });
  it('aligns nodes across different rotated free parents in screen coordinates',()=>{
    const m=model([make('p',100,100,100,100,'screen',{rotation:number(90)}),make('a',120,120,20,20,'p'),make('b',0,0,20,20)]);
    // Child's transformed screen bounds begin at x=60, so left alignment changes its local y by +60.
    expect(alignment(m,['a','b'],'left')).toEqual([{action:'set',nodeId:'a',expectedParentId:'p',properties:{y:number(180)}}]);
  });
  it('groups overlapping noncontiguous siblings at one atomic server command',()=>{
    const m=model([make('a',10,20,30,40),make('b',20,20,40,40),make('c',25,25,10,10)]);
    expect(grouping(m,['c','a'],'group')).toEqual([{action:'group',nodeId:'group',nodeIds:['a','c'],parentId:'screen'}]);
  });
  it('allows grouping in automatic layout, but not aligning stack children',()=>{
    const m=model([make('p',0,0,200,100,'screen',{layout:option('Vertical')}),make('a',10,10,20,20,'p'),make('b',20,20,20,20,'p')]);
    expect(grouping(m,['a','b'],'group')).toEqual([{action:'group',nodeId:'group',nodeIds:['a','b'],parentId:'p'}]);
    expect(alignment(m,['a','b'],'left')).toEqual([]);
    expect(grouping(m,['p','a'],'group')).toEqual([]);
  });
  it('ungroups one structural group but not a Frame',()=>{
    const m=model([make('g',30,40,100,100,'screen',{},'Group'),make('nested',5,7,10,10,'g',{},'Group'),make('frame',0,0,20,20)]);
    expect(ungrouping(m,'g')).toEqual([{action:'ungroup',nodeId:'g',parentId:'screen'}]);
    expect(ungrouping(m,'frame')).toEqual([]);
  });
  it('copies portable graphic effects and compatible shadow references without moving the target',()=>{
    const shadow={type:'token' as const,tokenId:'shadow'};
    const m=model([make('a',10,10,30,40,'screen',{layerBlur:number(4),backgroundBlur:number(12),blendMode:option('Multiply'),innerShadow:shadow}),make('b',20,30,40,50)]);
    const ops=pasteAppearance(m,['b'],copyAppearance(m,'a'));
    const props=ops.find(op=>op.action==='set')?.properties;
    expect(props).toMatchObject({layerBlur:number(4),backgroundBlur:number(12),blendMode:option('Multiply'),innerShadow:shadow});
    expect(props?.x).toBeUndefined();expect(props?.width).toBeUndefined();
  });
  it('preserves token and style references but never transfers text or geometry',()=>{
    const token={type:'token' as const,tokenId:'color'},style={type:'style' as const,styleId:'border'};
    const m=model([make('a',10,10,10,10,'screen',{backgroundColor:token,borderStyle:style,text:{type:'string',value:'source'},strokeWidth:number(20)}),make('b',20,20,20,20),make('icon',30,30,10,10,'screen',{},'Icon')]);
    const clipboard=copyAppearance(m,'a');expect(clipboard.values).toMatchObject({backgroundColor:token,borderStyle:style});
    expect(clipboard.values.x).toBeUndefined();expect(clipboard.values.text).toBeUndefined();
    const ops=pasteAppearance(m,['b','icon'],clipboard);
    expect(ops.find(op=>op.nodeId==='b'&&op.action==='set')?.properties).toMatchObject({backgroundColor:token,borderStyle:style});
    expect(ops.some(op=>op.nodeId==='icon')).toBe(false);
  });
});

describe('common geometry',()=>{
  it('applies width independently, honoring each element ratio',()=>{
    const m=model([make('a',0,0,100,50,'screen',{aspectRatioLocked:bool(true)}),make('b',0,0,40,80)]);
    expect(commonPropertyEdit(m,['a','b'],'width',number(200))).toEqual([
      {action:'set',nodeId:'a',properties:{width:number(200),height:number(100)}},
      {action:'set',nodeId:'b',properties:{width:number(200)}}
    ]);
  });
  it('does not replace token sizes or edit coordinates in a stack',()=>{
    const m=model([make('p',0,0,200,100,'screen',{layout:option('Vertical')}),make('a',0,0,50,50,'p',{width:{type:'token',tokenId:'size'}})]);
    expect(commonPropertyEdit(m,['a'],'width',number(200))).toEqual([]);
    expect(commonPropertyEdit(m,['a'],'x',number(10))).toEqual([]);
    const a=m.nodes.get('a');if(a)expect(commonPropertyEligible(m,a,'height')).toBe(true);
  });
});

describe('variant appearance clipboard',()=>{
  it('sets compatible overrides and only removes overrides which can inherit an absent base value',()=>{
    const m=model([make('a',0,0,10,10,'screen',{backgroundColor:{type:'token',tokenId:'color'}}),make('b',20,20,20,20,'screen',{borderStyle:{type:'style',styleId:'base'}})]);
    const b=m.nodes.get('b');if(!b)throw new Error('missing node');
    const effective={...b,properties:{...b.properties,borderStyle:{type:'style' as const,styleId:'override'}}};
    const variant={...m,nodes:new Map([...m.nodes,['b',effective]])};
    const ops=pasteVariantAppearance(variant,['b'],copyAppearance(m,'a'),new Map([['b',new Set(['borderStyle'])]]),'screen','variant');
    expect(ops.some(op=>op.action==='remove')).toBe(false);
    expect(ops.find(op=>op.action==='set')).toMatchObject({screenId:'screen',variantId:'variant',properties:{backgroundColor:{type:'token',tokenId:'color'}}});
  });
});
