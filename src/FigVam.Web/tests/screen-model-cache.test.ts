import { describe, expect, it } from 'vitest';
import { ScreenModelCache } from '../src/canvas/screen-model-cache';
import type { ScreenSourceNode } from '../src/canvas/screen-source-nodes';

const source = (parentId: string): ScreenSourceNode[] => [
  { id: parentId + '-node', parentId, childCount: 0, kind: 'Frame', properties: {} }
];

describe('screen model cache', () => {
  it('reuses the same source nodes and matches Canvas parameters', () => {
    const cache = new ScreenModelCache<object>();
    const a = source('a'), layout = {};
    cache.setNodes('a', a);
    cache.setModel('a', 'Light', a, layout, 100);
    cache.setNodes('b', source('b'));
    expect(cache.getNodes('a')).toBe(a);
    expect(cache.getModel('a', 'Light')).toBe(layout);
    expect(cache.getModel('a', 'Dark')).toBeUndefined();
    cache.clear();
    expect(cache.getNodes('a')).toBeUndefined();
    expect(cache.getModel('a', 'Light')).toBeUndefined();
  });

  it('drops the least recently visited screen and all its models', () => {
    const cache = new ScreenModelCache<string>(2);
    const a = source('a'), b = source('b');
    cache.setNodes('a', a);
    cache.setNodes('b', b);
    cache.setModel('b', 'Light', b, 'b-light', 100);
    expect(cache.getNodes('a')).toBe(a);
    cache.setNodes('c', source('c'));
    expect(cache.getNodes('b')).toBeUndefined();
    expect(cache.getModel('b', 'Light')).toBeUndefined();
    cache.setNodes('b', source('b'));
    cache.setModel('b', 'Light', b, 'stale', 100);
    expect(cache.getModel('b', 'Light')).toBeUndefined();
  });

  it('invalidates affected screens and rebases unchanged models without losing their source identity', () => {
    const cache = new ScreenModelCache<{ revision: number; layout: object }>();
    const a = source('a'), b = source('b'), layout = {};
    cache.setNodes('a', a); cache.setNodes('b', b);
    cache.setModel('a', 'Light', a, { revision: 6, layout }, 100);
    cache.setModel('b', 'Light', b, { revision: 6, layout: {} }, 100);
    cache.advanceRevision(new Set(['b']), model => ({ ...model, revision: 7 }));
    expect(cache.getNodes('a')).toBe(a);
    expect(cache.getModel('a', 'Light')?.layout).toBe(layout);
    expect(cache.getModel('a', 'Light')?.revision).toBe(7);
    expect(cache.getNodes('b')).toBeUndefined();
    expect(cache.getModel('b', 'Light')).toBeUndefined();
  });

  it('retains an independent screen through consecutive changes and invalidates it when affected', () => {
    const cache = new ScreenModelCache<{ revision: number; layout: object }>();
    const a = source('a'), b = source('b'), layout = {};
    cache.setNodes('a', a);
    cache.setModel('a', 'tabs', a, { revision: 1, layout }, 100);
    cache.setNodes('b', b);
    for (const revision of [2, 3])
      cache.advanceRevision(new Set(['b']), model => ({ ...model, revision }));
    expect(cache.getNodes('a')).toBe(a);
    expect(cache.getModel('a', 'tabs')).toEqual({ revision: 3, layout });
    expect(cache.getModel('a', 'tabs')?.layout).toBe(layout);
    cache.advanceRevision(new Set(['a']), model => ({ ...model, revision: 4 }));
    expect(cache.getNodes('a')).toBeUndefined();
    expect(cache.getModel('a', 'tabs')).toBeUndefined();
  });

  it('bounds total estimated weight and leaves large screens usable without caching their model', () => {
    const cache = new ScreenModelCache<string>(8, 1024);
    const a = source('a'), b = source('b');
    cache.setNodes('a', a);
    cache.setModel('a', 'Light', a, 'a-light', 600);
    cache.setNodes('b', b);
    cache.setModel('b', 'Light', b, 'b-light', 600);
    expect(cache.getNodes('a')).toBeUndefined();
    cache.setModel('b', 'Dark', b, 'too large', 2000);
    expect(cache.getModel('b', 'Dark')).toBeUndefined();
    expect(cache.getModel('b', 'Light')).toBe('b-light');
    expect(cache.getNodes('b')).toBe(b);
  });
});
