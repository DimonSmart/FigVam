import { describe, expect, it } from 'vitest';
import { availableHandles, resizeAxisAvailable, resizeBounds, type ResizeRequest, type ResizeHandle } from '../src/canvas/resize-geometry';

const b={x:100,y:100,width:200,height:80};
const range={min:0,max:1000};
const resize=(handle:ResizeHandle,dx:number,dy:number,overrides:Partial<ResizeRequest>={})=>resizeBounds({
  initialBounds:b,handle,deltaX:dx,deltaY:dy,preserveAspectRatio:false,resizeFromCenter:false,
  horizontal:range,vertical:range,capabilities:{horizontal:true,vertical:true},...overrides
});
describe('directional canvas resize',()=>{
  it.each([
    ['NW',{x:130,y:110,width:170,height:70}],['N',{x:100,y:110,width:200,height:70}],
    ['NE',{x:100,y:110,width:230,height:70}],['W',{x:130,y:100,width:170,height:80}],
    ['E',{x:100,y:100,width:230,height:80}],['SW',{x:130,y:100,width:170,height:90}],
    ['S',{x:100,y:100,width:200,height:90}],['SE',{x:100,y:100,width:230,height:90}]
  ] as const)('resizes %s around the opposite edge',(handle,expected)=>expect(resize(handle,30,10)).toEqual(expected));
  it('clamps before shifting the leading edge and never flips',()=>{
    expect(resize('NW',500,500,{horizontal:{min:30,max:300},vertical:{min:10,max:100}})).toEqual({x:270,y:170,width:30,height:10});
    expect(resize('W',-500,0,{horizontal:{min:30,max:220}})).toEqual({x:80,y:100,width:220,height:80});
    expect(resize('W',500,0)).toEqual({x:300,y:100,width:0,height:80});
  });
  it('keeps the center with Alt, including when constrained',()=>{
    expect(resize('W',20,0,{resizeFromCenter:true})).toEqual({x:120,y:100,width:160,height:80});
    expect(resize('NE',500,-500,{resizeFromCenter:true,preserveAspectRatio:true,horizontal:{min:0,max:250},vertical:{min:0,max:100}})).toEqual({x:75,y:90,width:250,height:100});
  });
  it('preserves ratio around a corner or the center of the opposite edge',()=>{
    expect(resize('NW',50,0,{preserveAspectRatio:true})).toEqual({x:150,y:120,width:150,height:60});
    expect(resize('E',50,0,{preserveAspectRatio:true})).toEqual({x:100,y:90,width:250,height:100});
    expect(resize('E',50,0,{preserveAspectRatio:true,resizeFromCenter:true})).toEqual({x:50,y:80,width:300,height:120});
    expect(resize('SE',500,0,{preserveAspectRatio:true,vertical:{min:0,max:100}})).toEqual({x:100,y:100,width:250,height:100});
  });
  it('gates handles independently and disables ratio on a single axis',()=>{
    expect(availableHandles({horizontal:true,vertical:false})).toEqual(['W','E']);
    expect(availableHandles({horizontal:false,vertical:true})).toEqual(['N','S']);
    expect(availableHandles({horizontal:false,vertical:false})).toEqual([]);
    expect(availableHandles({horizontal:true,vertical:true})).toHaveLength(8);
    expect(resize('NW',20,20,{capabilities:{horizontal:true,vertical:false},preserveAspectRatio:true})).toEqual({x:120,y:100,width:180,height:80});
  });
  it('does not edit token-bound dimensions or offsets and keeps flow and Stretch independent',()=>{
    const all={size:true,leading:true,trailing:true};
    for(const mode of ['Fixed','Content','Fill']){
      expect(resizeAxisAvailable(mode,false,false,all)).toBe(mode==='Fixed');
      expect(resizeAxisAvailable(mode,false,true,{...all,leading:false})).toBe(mode==='Fixed');
    }
    expect(resizeAxisAvailable('Fixed',false,false,{...all,size:false})).toBe(false);
    expect(resizeAxisAvailable('Fill',true,false,{...all,size:false})).toBe(true);
    expect(resizeAxisAvailable('Fixed',true,false,{...all,trailing:false})).toBe(false);
  });
  it('does not change zero or invalid displacement',()=>{
    expect(resize('NW',0,0)).toEqual(b);
    expect(resize('SE',NaN,2)).toEqual(b);
    expect(resize('SE',2,Infinity)).toEqual(b);
    expect(resize('SE',Number.MAX_VALUE,0,{resizeFromCenter:true,horizontal:{min:0,max:Infinity}})).toEqual(b);
  });
});
