import { describe,expect,it } from 'vitest';
import { quantizeRange,rangeAt } from '../src/canvas/range-interaction';

describe('normalized range gesture',()=>{
  it('uses the thumb-center interval at both horizontal endpoints',()=>{
    expect(rangeAt(10,0,100,20,false,0,10,0.5)).toBe(0);
    expect(rangeAt(50,0,100,20,false,0,10,0.5)).toBe(5);
    expect(rangeAt(90,0,100,20,false,0,10,0.5)).toBe(10);
  });
  it('inverts the vertical interval and does not divide by zero',()=>{
    expect(rangeAt(10,0,100,20,true,0,10,0.5)).toBe(10);
    expect(rangeAt(90,0,100,20,true,0,10,0.5)).toBe(0);
    expect(rangeAt(1,0,2,20,false,0,10,1)).toBeNull();
  });
  it('does not silently select an off-grid maximum',()=>{
    expect(quantizeRange(10,0,10,3)).toBe(9);
    expect(quantizeRange(0.3,0,0.3,0.1)).toBe(0.3);
    expect(quantizeRange(1,1,1,1)).toBeNull();
  });
});
