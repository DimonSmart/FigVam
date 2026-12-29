import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ApiClient } from '../src/api/api-client';
import { createScreenModelReader } from '../src/canvas/screen-model-reader';
import type { Context } from '../src/canvas/screen-context';
import { createDesignPropertyPreview, isolateDrawing } from '../src/canvas/design-property-preview';

function setup() {
  vi.stubGlobal('document', { fonts: { add: vi.fn(), delete: vi.fn() } });
  let context: Context = { documentId: '11111111-1111-1111-1111-111111111111', revision: 7, navigationEpoch: 1,
    screen: { id: 'screen', dimensions: { width: 800, height: 600 } }, sourceNodes: [
      { id: 'node', parentId: 'screen', kind: 'Frame', childCount: 0, properties: { text: { type: 'string', value: 'Base' } } }
    ], tokens: [], variantId: null };
  let playground = false;
  const request = Object.assign(vi.fn<ApiClient>(), { readPng: vi.fn<ApiClient['readPng']>() });
  const abort = new AbortController(), reset = vi.fn();
  const reader = createScreenModelReader({ request, getContext: () => context, getActiveContext: () => context,
    documentSignal: () => abort.signal, isPlayground: () => playground, onResourceReset: reset });
  request.mockImplementation(async path => {
    const url = new URL(path, 'https://figvam.test'), revision = Number(url.searchParams.get('revision'));
    if (url.pathname.endsWith('/profile')) return { revision, kinds: [] };
    if (url.pathname.endsWith('/assets')) return { revision, assets: [], fonts: [] };
    if (url.pathname.endsWith('/variants')) return { revision, items: [{ overrides: [{ nodeId: 'node', property: 'text', value: { type: 'string', value: url.searchParams.get('variantId') } }] }] };
    if (url.pathname.endsWith('/layout')) return { documentId: context.documentId, screenId: 'screen', revision,
      total: 2, offset: 0, limit: 100, diagnostics: [], boxes: ['screen', 'node'].map(objectId => ({ objectId, bounds: { x: 0, y: 0, width: 10, height: 10 } })) };
    throw new Error('Unexpected request: ' + path);
  });
  return { reader, request, reset, abort, context: () => context, change: (next: Partial<Context>) => context = { ...context, ...next },
    enablePlayground: () => { playground = true; } };
}
afterEach(() => vi.unstubAllGlobals());

describe('screen model reader', () => {
  it('retains shared resources for node edits, clears them on navigation and cancels outstanding reads', async () => {
    const { reader, context, change, request, reset } = setup();
    expect(reader.refreshResources(context(), false)).toBe(true);
    const first = reader.readResources();
    expect(reader.readResources()).toBe(first);
    await first;
    const firstSignal = request.mock.calls[0]?.[2];
    change({ revision: 8 });
    expect(reader.refreshResources(context(), true)).toBe(false);
    expect(reader.readResources()).toBe(first);
    change({ navigationEpoch: 2 });
    expect(reader.refreshResources(context(), true)).toBe(true);
    expect(firstSignal?.aborted).toBe(true);
    expect(reader.readResources()).not.toBe(first);
    await reader.readResources();
    expect(reset).toHaveBeenCalledTimes(2);
  });
  it('rebases unaffected cached screens and consumes retained tab state once', () => {
    const { reader, context, change } = setup();
    const nodes = [{ id: 'node', parentId: 'screen', kind: 'Frame', childCount: 0, properties: {} }];
    reader.rememberSourceNodes(context().documentId, 'screen', 7, nodes);
    reader.rememberSourceNodes(context().documentId, 'other', 7, nodes);
    reader.advanceKnownRevision(7, 8, new Set(['other']));
    change({ revision: 8 });
    expect(reader.cachedSourceNodes(context().documentId, 'screen', 8)).toBe(nodes);
    expect(reader.cachedSourceNodes(context().documentId, 'other', 8)).toBeUndefined();
    expect(reader.retainDesignTabs(7, context())).toBe(true);
    expect(reader.retainDesignTabs(7, context())).toBe(false);
    change({ navigationEpoch: 2 });
    expect(reader.cachedSourceNodes(context().documentId, 'screen', 8)).toBeUndefined();
  });
  it('does not rebase a running playground', () => {
    const { reader, context, change, enablePlayground } = setup();
    reader.rememberSourceNodes(context().documentId, 'screen', 7, []);
    enablePlayground();
    reader.advanceKnownRevision(7, 8, new Set());
    change({ revision: 8 });
    expect(reader.retainDesignTabs(7, context())).toBe(false);
    expect(reader.cachedSourceNodes(context().documentId, 'screen', 8)).toBeUndefined();
  });
  it('reads inherited manual variant values and applies breakpoint overrides last', async () => {
    const { reader, change } = setup();
    change({ variantId: 'breakpoint', manualVariantId: 'manual', breakpointId: 'mobile' });
    const model = await reader.readDesignModel();
    expect(model.baseProperties.get('node')?.text).toEqual({ type: 'string', value: 'manual' });
    expect(model.nodes.get('node')?.properties.text).toEqual({ type: 'string', value: 'breakpoint' });
    expect(model.overridden.get('node')).toEqual(new Set(['text']));
  });
  it('rejects a response for an unexpected revision and evicts failed resource reads', async () => {
    const { reader, request, abort } = setup();
    request.mockResolvedValueOnce({ revision: 8 });
    await expect(reader.readPath('profile', {}, abort.signal)).rejects.toThrow();
    request.mockRejectedValueOnce(new Error('Unavailable'));
    await expect(reader.readResources()).rejects.toThrow('Unavailable');
    await expect(reader.readResources()).resolves.toMatchObject({ fontDiagnostics: [] });
  });
  it('keeps projected properties local to a variant without mutating its cached drawing', async () => {
    const { reader, context, change, abort } = setup();
    const original = await reader.readScreen('screen', {}, 'Light', abort.signal, 'base');
    const previews = createDesignPropertyPreview();
    const target = { documentId: context().documentId, screen: 'screen', variantId: 'mobile', nodeId: 'node' };
    previews.set(target, { text: { type: 'string', value: 'Changed' } });
    expect(previews.projected(original, context())).toBe(original);
    change({ variantId: 'mobile' });
    expect(previews.projected(original, context()).nodes.get('node')?.properties.text).toEqual({ type: 'string', value: 'Changed' });
    expect(original.nodes.get('node')?.properties.text).toEqual({ type: 'string', value: 'Base' });
    expect(isolateDrawing(original, 'node').orderedNodes.map(n => n.id)).toEqual(['node']);
    previews.set(target, {});
    expect(previews.projected(original, context())).toBe(original);
    expect(await reader.readScreen('screen', {}, 'Light', abort.signal, 'base')).toBe(original);
  });
});
