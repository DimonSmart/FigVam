import { describe, expect, it } from 'vitest';
import { designLayoutParameters, manualVariant, screenContextKey, toScreenContext, type Context } from '../src/canvas/screen-context';

const context: Context = { documentId: 'document', revision: 7, navigationEpoch: 1,
  screen: { id: 'screen', dimensions: { width: 800, height: 600 } }, sourceNodes: [], tokens: [], variantId: 'effective' };

describe('screen context', () => {
  it('distinguishes an omitted manual variant from an explicit base variant', () => {
    expect(manualVariant(context)).toBe('effective');
    expect(manualVariant({ ...context, manualVariantId: null })).toBeNull();
    expect(manualVariant({ ...context, manualVariantId: 'manual' })).toBe('manual');
  });
  it('keeps responsive and component authoring layout parameters separate from the manual variant', () => {
    expect(designLayoutParameters({ ...context, breakpointId: 'mobile', designWidth: 375 }, true))
      .toEqual({ breakpointId: 'mobile', designWidth: 375, designDataPreview: true });
    expect(designLayoutParameters({ ...context, authoringRoot: 'root', authoringVariant: 'state', authoringSample: 0 }, true))
      .toEqual({ authoringRootId: 'root', authoringVariantId: 'state', designSampleIndex: 0 });
    expect(designLayoutParameters(context, false)).toEqual({});
  });
  it('invalidates the screen key on layout and navigation changes, but not selection', () => {
    const key = screenContextKey(context);
    expect(screenContextKey({ ...context, selection: { id: 'node' } })).toBe(key);
    for (const change of [{ revision: 8 }, { navigationEpoch: 2 }, { variantId: 'other' }, { manualVariantId: 'manual' },
      { breakpointId: 'mobile' }, { designWidth: 375 }, { authoringRoot: 'root' }, { authoringVariant: 'state' }, { authoringSample: 0 }])
      expect(screenContextKey({ ...context, ...change })).not.toBe(key);
  });
  it('only admits complete revision-pinned contexts', () => {
    expect(toScreenContext(context)).toEqual(context);
    expect(toScreenContext({ ...context, sourceNodes: undefined })).toBeNull();
    expect(toScreenContext({ ...context, revision: 1.5 })).toBeNull();
    expect(toScreenContext({ ...context, documentId: null })).toBeNull();
  });
});
