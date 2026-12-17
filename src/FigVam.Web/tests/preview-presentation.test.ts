import { describe, expect, it } from 'vitest';
import { previewPresentation } from '../src/canvas/preview-presentation';

describe('Preview presentation modes', () => {
  const design = { width: 1440, height: 1080 };
  const available = { width: 1910, height: 617 };

  it('fits by height without shrinking the runtime viewport', () => {
    expect(previewPresentation('fit', design, available)).toEqual({ viewport: design, scale: 617 / 1080 });
  });
  it('fits by width and never upscales', () => {
    expect(previewPresentation('fit', design, { width: 720, height: 1000 })).toEqual({ viewport: design, scale: 0.5 });
    expect(previewPresentation('fit', design, { width: 2000, height: 2000 })).toEqual({ viewport: design, scale: 1 });
  });
  it('Actual size preserves the complete design at 100%', () => {
    expect(previewPresentation('actual', design, available)).toEqual({ viewport: design, scale: 1 });
  });
  it('Responsive uses the full available width and automatically limits height', () => {
    expect(previewPresentation('responsive', design, available)).toEqual({ viewport: { width: 1910, height: 617 }, scale: 1 });
    expect(previewPresentation('responsive', design, { width: 0, height: 800.9 })).toEqual({ viewport: { width: 1, height: 800 }, scale: 1 });
  });
  it('uses exact preset and custom widths independently of the host and design', () => {
    expect(previewPresentation('responsive', design, available, 390).viewport).toEqual({width:390,height:617});
    expect(previewPresentation('responsive', design, {width:900,height:700}, 1920).viewport).toEqual({width:1920,height:700});
    expect(previewPresentation('responsive', design, available, 613.6).viewport.width).toBe(614);
    expect(previewPresentation('responsive', design, available, 10001).viewport.width).toBe(10000);
    expect(previewPresentation('fit', design, available, 390).viewport).toEqual(design);
  });
});
