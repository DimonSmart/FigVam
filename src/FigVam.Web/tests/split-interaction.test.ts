import { describe, expect, it } from 'vitest';
import { splitRatioAfterDelta } from '../src/canvas/split-interaction';
import type { LayoutBox } from '../src/canvas/canvas-model';

describe('splitter gesture', () => {
  const box: LayoutBox = {bounds:{x:0,y:0,width:206,height:100},
    splitActualRatio:0.4,splitAvailableLength:200,splitMinimumRatio:0.2,splitMaximumRatio:0.75};
  it('starts from the actual clamped geometry', () => {
    expect(splitRatioAfterDelta(box,20)).toBeCloseTo(0.5);
    expect(splitRatioAfterDelta(box,-1000)).toBe(0.2);
    expect(splitRatioAfterDelta(box,1000)).toBe(0.75);
  });
  it('rejects unusable geometry and invalid deltas', () => {
    expect(splitRatioAfterDelta({...box,splitAvailableLength:0},10)).toBeNull();
    expect(splitRatioAfterDelta(box,NaN)).toBeNull();
  });
});
